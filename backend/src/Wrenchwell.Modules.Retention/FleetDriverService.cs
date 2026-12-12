using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R2 (Pack B Fleet, DVIR; FLT-23, 24, 25, 26, 27, 30, 31, 33, 34; FL8 to FL13; contract 1 to 9): the driver vehicle inspection report.
/// The driver (the Operator and Driver role, never widened: checklists.execute at the vehicle's site) acts only through this service: the start
/// read, the post (create, entries, work orders, holds, links and the driver's own signature in ONE transaction, the record locked in signed),
/// the day list, the limited report view and the review of the next driver; the shop lists and certifies (pack_records.view and sign plus the
/// certifier template). Everything Fleet decides is read from the layout and the pack data of the record type (dvir): the groups (the starter
/// check template's step codes), review first, the occurrence, the hold reason, the work order type and mode, the settings; nothing branches on
/// the pack id. A vehicle, report or site the caller cannot reach (another organization, another site, the pack off) is the unknown 404.
/// </summary>
public sealed class FleetDriverService(
    AppDbContext db, IAuditWriter audit, IActorContext actor, IClock clock, IAccessEvaluator access, PackRecordService records, RecordSignatureService signatures,
    CertificationService certifications, RecordSigningCore core, PackPinSigning pins, RecordsSideEffects side, PackTypeCatalog catalog, PackRecordAccess packAccess,
    ICheckHolds holds, IDefectWorkOrders orders, IAudienceNotifier notices, Wrenchwell.Modules.Identity.Contracts.IBadgePinCheck badgePins,
    Part11SignerChecks part11Checks, IPolicyAckGate policyAcks) : IPackRecordIntakeHandler
{
    /// <summary>The record type of the report (FL1, F1212): the one code this service is keyed by.</summary>
    public const string RecordTypeCode = "dvir";

    public const string VehicleEntity = "Vehicle";
    public const string ReportEntity = "DVIR report";
    public const string SiteEntity = "Site";

    private const string DefectKind = "defect";
    private const string GroupKind = "group_result";
    private const string ReviewKind = "driver_review";
    private const string CheckDefects = "defects_found";
    private const string CheckNoDefect = "no_defect";
    private const string SourceDriver = "driver";
    private const string SourceReportedBy = "reported_by";
    private const string DefectOpen = "open";
    private const string HeldPrefix = "Held: ";
    private const string HoldTargetAsset = "asset";

    /// <summary>Run 13 R5 FLT-59: the layout key naming the notice type of a pending certification.</summary>
    private const string PendingNoticeKey = "pending_certification_notice";

    /// <summary>Run 13 R5 FLT-60: the layout key naming the notice type of an offline-unverified report.</summary>
    private const string OfflineNoticeKey = "offline_unverified_notice";
    private const int DriverSlot = 1;
    private const int MineMax = 50;
    private const int ShopMax = 200;
    private const int ShopPages = 10; // Run 13 Gate 4 (relay nit 7): the pages the shop list reads to fill ShopMax visible reports

    private EffectiveAccess? _me;

    string IPackRecordIntakeHandler.RecordTypeCode => RecordTypeCode;

    string IPackRecordIntakeHandler.CreateRoute => CreateRouteText; // Run 13 Gate 4 (CS13-15): the driver route

    /// <summary>Run 13 Gate 4 code review round 2 (CR2-5): the driver route, also registered in PackRecordIntakeRoutes (FleetR2Registration).</summary>
    public const string CreateRouteText = "POST /api/v1/fleet/dvir";

    // ------------------------------------------------------------------------------------------------ start (FLT-24 AC1, FLT-30 AC4, FLT-31 AC1)

    public async Task<DvirStart> StartAsync(Guid assetId, CancellationToken ct = default)
    {
        var v = await VehicleAsync(assetId, ct);
        var now = clock.UtcNow;
        var open = await holds.OpenAsync(v.Asset.Id, ct);
        var holdViews = await HoldViewsAsync(open, now, ct);
        var last = await LastReportAsync(v.Asset.Id, ct);
        DvirLastReport? lastView = null;
        var reviewRequired = false;
        if (last is not null)
        {
            var certs = await CertificationsOfAsync(last.Id, ct);
            lastView = new DvirLastReport(last.Id, last.OccurredAt, Field(last, "check_kind") ?? CheckNoDefect, certs);
            reviewRequired = certs.Count > 0 && !await db.Set<PackRecordEntry>().AsNoTracking()
                .AnyAsync(e => e.PackRecordId == last.Id && e.EntryKind == ReviewKind && e.ActorUserId == actor.ActorId, ct);
        }

        var noDefect = v.Layout.Json["no_defect_setting"] is JsonValue nd && nd.TryGetValue<string>(out var ndKey) ? (await SettingAsync(v, ndKey, ct)).Bool : true;
        int? margin = v.Layout.Occurrence is { } occ ? (occ.MarginSetting is { } mk ? (await SettingAsync(v, mk, ct)).Int : null) ?? occ.LateMarginMinutes : null;
        var reportedBy = await OpenReportedByAsync(v.Asset.Id, ct);
        var pinHelp = await badgePins.LockedAsync(actor.ActorId, ct) ? PackPinCodes.AskAdministrator : null;
        var groupViews = await GroupsAsync(v, ct);
        return new DvirStart(new DvirVehicle(v.Asset.Id, v.Asset.Name, v.Asset.Tag), holdViews, lastView, reviewRequired, noDefect, margin, groupViews,
            new DvirReportedByOthers(reportedBy.Count), pinHelp, v.Layout.Occurrence?.FutureToleranceMinutes, groupViews.FirstOrDefault()?.StarterLabel);
    }

    // ------------------------------------------------------------------------------------------------ post (FLT-23, 25, 26, 27, 30, 33)

    public async Task<DvirPosted> PostAsync(PostDvir body, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        var v = await VehicleAsync(body.AssetId, ct);
        // reports of one vehicle are serialized on its row (the holds placed below take the same lock), before anything is read or written
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.asset WHERE id = {v.Asset.Id} FOR UPDATE", ct);
        var now = clock.UtcNow;
        var groups = await GroupsAsync(v, ct);
        var defects = body.Defects ?? [];
        var kind = Clean(body.CheckKind) ?? (defects.Count == 0 ? CheckNoDefect : CheckDefects);
        if (kind is not (CheckDefects or CheckNoDefect)) throw new ValidationException("checkKind", "Choose defects_found or no_defect.");
        if (kind == CheckNoDefect && defects.Count > 0) throw new ValidationException("defects", "A report with no defect lists no defect.");
        if (kind == CheckDefects && defects.Count == 0) throw new ValidationException("defects", "List the defects found, or report no defect.");
        var checkedDefects = await CheckDefectsAsync(v, groups, defects, ct);
        // Run 13 fix round 1 (3d): a group marked defect names its defect: a group result defect with no defect entry of that group is refused
        for (var i = 0; i < (body.Groups?.Count ?? 0); i++)
        {
            if (Clean(body.Groups![i].Result) == DefectKind && Clean(body.Groups[i].GroupCode) is var groupCode && checkedDefects.All(d => d.GroupCode != groupCode))
                throw new ValidationException($"groups[{i}].result", "A group marked defect lists its defect. Add the defect, or mark the group ok.");
        }

        // FLT-25 AC2 / FLT-30 AC1, AC4: a report without a defect needs the site setting on and a vehicle with no open hold (read fail-closed)
        if (kind == CheckNoDefect)
        {
            if (v.Layout.Json["no_defect_setting"] is JsonValue nd && nd.TryGetValue<string>(out var ndKey) && !(await SettingAsync(v, ndKey, ct)).Bool)
                throw new CodedException(409, DvirCodes.NoDefectCheckOff, "A report with no defect is not used at this site. Report each defect found, or call the shop.");
            if (v.Layout.RefuseWhenHold) await EnsureNotHeldAsync(v, now, ct);
        }

        // Run 13 Gate 4 (relay nit 7, CS13-26): one instant for the report: the occurred-at it stores is the capture the offline verdict judges
        var occurred = (body.OccurredAt ?? body.ClientCapturedAt)?.ToUniversalTime() ?? now;
        // Run 13 Gate 4 code review round 1 (CR1-1): the capture the offline verdict judges and the bounds below check is ONE instant, the
        // device's capture time (clientCapturedAt), else the report's occurred-at; a replay whose occurredAt differs from its capture is judged
        // at the capture it was bounded against (never at occurredAt, which could make a stale or post-hold report read as fresh)
        var captured = body.ClientCapturedAt?.ToUniversalTime() ?? occurred;
        // Run 13 Gate 4 (CS13-26, ruling F1294): the device's instants are bounded by the server's: a capture or a hold check after the server's now
        // (plus the layout's future tolerance), or a hold check after the capture, says nothing true about the hold status at the capture: 422
        // before the PIN is checked or anything is written
        var tolerance = TimeSpan.FromMinutes(v.Layout.Occurrence?.FutureToleranceMinutes ?? 0);
        if (body.ClientCapturedAt is not null && captured > now + tolerance)
            throw new ValidationException("clientCapturedAt", "The capture time is after the server's time.");
        if (body.HoldCheckAsOf is { } checkRaw)
        {
            var check = checkRaw.ToUniversalTime();
            if (check > now + tolerance) throw new ValidationException("holdCheckAsOf", "The hold check time is after the server's time.");
            if (check > captured) throw new ValidationException("holdCheckAsOf", "The hold check time is after the capture time.");
        }

        // FL8 / contract 8: the signer's own PIN on a shared device, verified BEFORE anything is written (a wrong PIN counts toward the badge lockout)
        var verified = await VerifySignerAsync(v.Type, v.Site, v.Asset.Id, body.Signature?.Pin, body.Signature?.Confirm, ct);
        var late = await LateAsync(v, occurred, now, ct);
        var ranBefore = late ? await ReadingsAfterAsync(v.Asset.Id, occurred, now, ct) : [];
        var fields = new Dictionary<string, JsonElement>
        {
            ["vehicle"] = Str(v.Asset.Id.ToString()), ["driver"] = Str(actor.ActorId.ToString()), ["occurred_at"] = Str(Iso(occurred)), ["check_kind"] = Str(kind),
            ["source"] = Str(SourceDriver), ["used_before_report"] = Str(ranBefore.Count > 0 ? "true" : "false"),
        };
        if (Clean(body.LateReason) is { } lateReason) fields["late_reason"] = Str(lateReason);
        if (Clean(body.MeterReading) is { } meter) fields["meter_reading"] = Str(meter);
        if (await CoupledUnitsAsync(v.Asset.Id, v.Site, now, ct) is { Length: > 0 } units) fields["coupled_units"] = Str(units);

        // Run 13 R5 FLT-60 (FL24): the server's own offline verdict, stored with the row (a client's flag is never read)
        var verdict = await OfflineVerdictAsync(v, body, captured, now, ct); // CR1-1: the capture bounded above
        // Run 15 R6 (F1693): the report's writes (its creation audit rows lock the audit chain head) start here: a refusal of its slot signature
        // rolls them back to this mark before the signature's required refusal row is written (the request fails; nothing of the report is kept)
        var marked = await side.MarkSigningAsync(ct);
        var made = await records.CreateInternalAsync(new CreatePackRecord(RecordTypeCode, v.Site, v.Asset.Id, null, $"DVIR {v.Asset.Tag} {Iso(occurred)}", fields), ct,
            r => (r.OfflineUnverified, r.ClientHoldAsOf) = (verdict?.Flagged ?? false, verdict?.AsOf));
        var row = made.Row;
        var offline = verdict?.Flagged ?? false;
        if (offline)
        {
            await audit.WriteAsync(new AuditEntry(DvirEvents.OfflineFlagged, PackRecordEntityTypes.Record, row.Id, null,
                new
                {
                    pack_record_id = row.Id, asset_id = v.Asset.Id, hold_check_as_of = verdict!.AsOf, captured_at = verdict.CapturedAt, received_at = now,
                    limit_minutes = verdict.LimitMinutes, reason = verdict.Reason,
                }, null, SiteId: v.Site), ct);
        }
        var outcome = await WriteDefectsAsync(v, row, made.Layout!, groups, checkedDefects, body.Groups, occurred, ct);
        // FLT-34 AC3: the driver's report links the open reported-by reports of the vehicle
        foreach (var other in await OpenReportedByAsync(v.Asset.Id, ct))
            await PackRecordLinkService.InsertAsync(db, audit, row, v.Type.Code, Run12SafetyValues.LinkPackRecord, other, null, null, ct);
        var meaning = await SlotMeaningAsync(v.Type, DriverSlot, ct);
        var signed = await signatures.SignInternalAsync(row.Id, new SignRecordSlot(DriverSlot, row.RecordVersion, meaning, null, null, Pin: body.Signature?.Pin), verified, ct);
        await side.ReleaseSigningAsync(marked, ct);
        // FLT-23 AC1: the report's own signature event (the record signed by its driver), beside the slot's records.signature.signed
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.SignatureSigned, PackRecordEntityTypes.Signature, signed.Id, null,
            new
            {
                pack_record_id = row.Id, record_type = v.Type.Code, record_version = signed.RecordVersion, signer_user_id = signed.SignerUserId, meaning, level = signed.Level,
                auth_method = signed.AuthMethod, slot_no = DriverSlot,
            }, null, SiteId: v.Site), ct);

        var defectIds = outcome.Defects.Select(d => d.Id).ToArray();
        await audit.WriteAsync(new AuditEntry(DvirEvents.Reported, PackRecordEntityTypes.Record, row.Id, null,
            new
            {
                pack_record_id = row.Id, record_type = v.Type.Code, asset_id = v.Asset.Id, driver_user_id = actor.ActorId, occurred_at = occurred, recorded_at = made.RecordedAt,
                check_kind = kind, defects_found = defectIds.Length, defect_entry_ids = defectIds, hold_ids = outcome.Holds, work_order_ids = outcome.Orders.Select(o => o.Id).ToArray(),
                late_entry = late, used_before_report = ranBefore.Count > 0,
                groups = (body.Groups ?? []).Select(g => new { group_code = g.GroupCode, result = g.Result }).ToArray(),
            }, null, SiteId: v.Site), ct);
        if (late)
        {
            await audit.WriteAsync(new AuditEntry(DvirEvents.LateEntered, PackRecordEntityTypes.Record, row.Id, null,
                new { pack_record_id = row.Id, occurred_at = occurred, recorded_at = made.RecordedAt, late_reason = Field(row, "late_reason") }, Field(row, "late_reason"), SiteId: v.Site), ct);
        }

        if (ranBefore.Count > 0)
        {
            await audit.WriteAsync(new AuditEntry(DvirEvents.LateAfterUseFlagged, PackRecordEntityTypes.Record, row.Id, null,
                new { pack_record_id = row.Id, asset_id = v.Asset.Id, occurred_at = occurred, basis = "meter_reading", meter_reading_ids = ranBefore.ToArray() }, null, SiteId: v.Site), ct);
        }

        // Run 13 R5 FLT-59-AC1: the defect notice names the vehicle and the defect groups, never the defect free text
        var groupsText = string.Join(", ", outcome.Defects.Select(d => d.GroupCode).Distinct(StringComparer.Ordinal));
        var data = new Dictionary<string, string>
        {
            ["subject"] = $"DVIR {v.Asset.Tag}", ["body"] = $"{v.Asset.Tag} {v.Asset.Name}: {defectIds.Length} defect(s) reported" + (groupsText.Length > 0 ? $" ({groupsText})." : "."),
        };
        var sent = new List<AudienceSent>();
        if (defectIds.Length > 0)
        {
            sent.Add(await notices.SendAsync(DefectNotice(v), v.Site, data, PackRecordEntityTypes.Record, row.Id, $"dvir-defect:{row.Id:N}", [actor.ActorId], ct));
            // Run 13 R5 FLT-59-AC2, AC3: the certifier is told a certification is pending (the layout names the notice type); the text says when no
            // escalation time is set (the pack ships none; a person sets the rule)
            if (LayoutNotice(v.Layout, PendingNoticeKey) is { } pending)
            {
                var ruled = await db.Set<EscalationRule>().AsNoTracking().AnyAsync(r => r.Active && db.Set<NotificationType>().Any(t => t.Id == r.NotificationTypeId && t.Code == pending), ct);
                sent.Add(await notices.SendAsync(pending, v.Site, new Dictionary<string, string>
                {
                    ["subject"] = $"Certification pending: {v.Asset.Tag}",
                    ["body"] = $"{v.Asset.Tag} {v.Asset.Name}: {defectIds.Length} defect(s) await a certification." + (ruled ? string.Empty : " No escalation time set."),
                }, PackRecordEntityTypes.Record, row.Id, $"dvir-pending:{row.Id:N}", [actor.ActorId], ct));
            }
        }

        if (ranBefore.Count > 0 || (late && outcome.Holds.Count > 0))
        {
            sent.Add(await notices.SendAsync(LateAfterUseNotice(v), v.Site,
                new Dictionary<string, string> { ["subject"] = $"Late DVIR {v.Asset.Tag}", ["body"] = $"{v.Asset.Tag} ran before its report was entered." },
                PackRecordEntityTypes.Record, row.Id, $"dvir-late:{row.Id:N}", [actor.ActorId], ct));
        }

        // Run 13 R5 FLT-60-AC1: an offline-unverified report tells the shop lead (the layout names the notice type)
        if (offline && LayoutNotice(v.Layout, OfflineNoticeKey) is { } offlineNotice)
        {
            sent.Add(await notices.SendAsync(offlineNotice, v.Site,
                new Dictionary<string, string>
                {
                    ["subject"] = $"Offline DVIR to check: {v.Asset.Tag}",
                    ["body"] = $"{v.Asset.Tag}: a report made offline used a hold status that may be out of date. Confirm the vehicle in person.",
                },
                PackRecordEntityTypes.Record, row.Id, $"dvir-offline:{row.Id:N}", [actor.ActorId], ct));
        }

        // Run 13 R5 FLT-59 (contract 6): one records.packnotice.sent row of the notices this report raised
        await notices.LogSentAsync(sent, v.Site, PackRecordEntityTypes.Record, row.Id, ct);

        var locked = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == row.Id).Select(r => r.Status).SingleAsync(ct);
        return new DvirPosted(row.Id, locked, occurred, made.RecordedAt, late, ranBefore.Count > 0, kind, outcome.Defects, [.. outcome.Holds.Select(h => new DvirRef(h))],
            [.. outcome.Orders.Select(o => new DvirOrderRef(o.Id, o.Number))], DvirCodes.NextAnotherVehicle, offline);
    }

    // ------------------------------------------------------------------------------------------------ offline verdict (FLT-60, FL24)

    /// <summary>
    /// Run 13 R5 FLT-60-AC1, AC6: when the device sent holdCheckAsOf, the server decides from its own clock and hold history whether the report was
    /// made on a stale hold cache (capture minus holdCheckAsOf over the organization's staleness limit) or after a hold it could not know of (a hold
    /// of the vehicle started after holdCheckAsOf, up to the receipt); the record keeps the device's instant and the verdict, and a flagged report
    /// writes records.packrecord.offline_flagged. A web entry (no holdCheckAsOf) is never flagged; a capture without a hold check is flagged
    /// hold_check_missing only when it was received more than the staleness limit after the capture (F1296).
    /// </summary>
    private sealed record OfflineVerdict(bool Flagged, DateTimeOffset? AsOf, DateTimeOffset CapturedAt, int LimitMinutes, string Reason);

    private async Task<OfflineVerdict?> OfflineVerdictAsync(Vehicle v, PostDvir body, DateTimeOffset captured, DateTimeOffset now, CancellationToken ct)
    {
        // Run 13 Gate 4 (relay nit 7; code review round 1, CR1-1): the capture judged is the one PostAsync bounded (clientCapturedAt, else the
        // report's occurred-at), never a second reading of the body
        var limit = (int)((await OrgRuleSettings.CurrentAsync(db, Wrenchwell.Modules.Assets.Contracts.HoldStatusValues.RuleSet,
                               Wrenchwell.Modules.Assets.Contracts.HoldStatusValues.StalenessKey, ct))?.ValueNumber
                           ?? throw new InvalidOperationException("The hold status staleness limit has no value (system seed missing?)."));
        // Run 13 Gate 4 (CS13-26, ruling F1294): a replay that carries its capture time but no hold check is not a web entry: the hold status at the
        // capture is unknown, so it is flagged (reason hold_check_missing) and audited as every other offline flag.
        // Run 13 Gate 4 code review round 2 (CR2-1, ruling F1296 refining F1294): only when the receipt is more than the staleness limit after the
        // capture (the same limit the offline rule applies to a hold check); an online submit whose capture is close to now is not flagged
        if (body.HoldCheckAsOf is not { } asOfRaw)
            return body.ClientCapturedAt is not null && now - captured > TimeSpan.FromMinutes(limit)
                ? new OfflineVerdict(true, null, captured, limit, "hold_check_missing")
                : null;
        var asOf = asOfRaw.ToUniversalTime();
        var starts = await db.Set<Hold>().AsNoTracking().Where(h => h.TargetKind == HoldTargetAsset && h.TargetId == v.Asset.Id).Select(h => h.StartedAt).ToListAsync(ct);
        var flagged = PackOfflineHoldRule.Unverified(captured, asOf, limit, now, starts);
        var reason = captured - asOf > TimeSpan.FromMinutes(limit) ? "stale_hold_cache" : "hold_started_after_check";
        return new OfflineVerdict(flagged, asOf, captured, limit, reason);
    }

    private static string? LayoutNotice(PackLayout? layout, string key) => layout?.Json[key] is JsonValue jv && jv.TryGetValue<string>(out var code) && code.Length > 0 ? code : null;

    // ------------------------------------------------------------------------------------------------ the day list and the limited view (FLT-33, FLT-31)

    public async Task<IReadOnlyList<DvirMineItem>> MineAsync(Guid? siteId, DateOnly? date, IReadOnlyCollection<string> queryKeys, CancellationToken ct = default)
    {
        // FLT-33 AC3: the list is the caller's own (no user parameter exists)
        if (queryKeys.Any(k => !string.Equals(k, "siteId", StringComparison.OrdinalIgnoreCase) && !string.Equals(k, "date", StringComparison.OrdinalIgnoreCase)))
            throw new ValidationException("query", "The list shows your own reports; it takes siteId and date only.");
        // Run 13 R3 (Developer, live E2E of R2): a badge driver's session lists no sites (no sites.view), so the screen sends no siteId; the
        // list then takes the one site where the caller may execute checklists and the report type's pack is on (several: the site is required)
        siteId ??= await OnlyDriverSiteAsync(ct);
        if (siteId is not { } site || !await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == site, ct) || !(await MeAsync(ct)).HasForSite(Areas.Checklists, Actions.Execute, site))
            throw new NotFoundException(SiteEntity);
        var type = await TypeOrNullAsync(site, ct) ?? throw new NotFoundException(SiteEntity);
        var day = date ?? await R5Reads.LocalDateAsync(db, site, clock.UtcNow, ct);
        var me = actor.ActorId;
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT p.id AS "Value" FROM app.pack_record p JOIN app.site s ON s.org_id = p.org_id AND s.id = p.site_id
            WHERE p.record_type_id = {type.Id} AND p.site_id = {site} AND p.created_by = {me} AND p.occurred_at IS NOT NULL
              AND (p.occurred_at AT TIME ZONE s.time_zone)::date = {day}
            ORDER BY p.occurred_at, p.created_at, p.id LIMIT {MineMax}
            """).ToListAsync(ct);
        var rows = await db.Set<PackRecord>().AsNoTracking().Where(r => ids.Contains(r.Id)).ToListAsync(ct);
        var names = await AssetNamesAsync(rows.Select(r => r.AssetId), ct);
        var result = new List<DvirMineItem>();
        foreach (var r in ids.Select(id => rows.First(x => x.Id == id)))
        {
            var defectIds = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == r.Id && e.EntryKind == DefectKind).Select(e => e.Id).ToListAsync(ct);
            var active = defectIds.Count == 0 ? 0 : (await holds.OfSourcesAsync(defectIds, ct)).Count(h => h.State != "cleared");
            result.Add(new DvirMineItem(r.Id, r.AssetId ?? Guid.Empty, names.GetValueOrDefault(r.AssetId ?? Guid.Empty, string.Empty), r.OccurredAt, r.CreatedAt,
                Field(r, "check_kind") ?? CheckNoDefect, defectIds.Count, active, r.LateEntry));
        }

        return result;
    }

    public async Task<DvirReportView> ReportAsync(Guid id, CancellationToken ct = default)
    {
        // the shop (pack_records.view at the report's site) reads every report of the site in full; a driver the limited view
        var shop = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == id).Select(r => (Guid?)r.SiteId).SingleOrDefaultAsync(ct) is { } site
                   && await packAccess.HasAsync(Actions.View, site, ct) && await TypeOrNullAsync(site, ct) is { } t
                   && await db.Set<PackRecord>().AsNoTracking().AnyAsync(r => r.Id == id && r.RecordTypeId == t.Id, ct);
        // Run 13 R5 FX13-3 R2 (Developer ruling): the shop read goes through the records' visibility (PackRecordService.VisibleAsync: a record type
        // hidden from the caller by a visibility rule, an external or sign-only scope); a hidden report is the unknown 404 (or the driver's own view)
        PackRecord? visible = null;
        if (shop)
        {
            try
            {
                visible = (await records.VisibleAsync(id, track: false, ct, requirePackOn: false)).Row;
            }
            catch (NotFoundException)
            {
                visible = null;
            }
        }

        // a report the shop may not read (a visibility rule on its type, an external or sign-only scope) is the unknown 404 for a shop reader,
        // never the driver's limited view of it
        if (shop && visible is null) throw new NotFoundException(ReportEntity);
        var row = visible ?? (await DriverReportAsync(id, ct)).Row;
        return await ReportViewAsync(row, ct);
    }

    // ------------------------------------------------------------------------------------------------ the driver review (FLT-31)

    public async Task<DvirRef> ReviewAsync(Guid id, PostDvirReview body, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        var (row, type) = await DriverReportAsync(id, ct);
        var status = Clean(body.Status);
        var kind = PackLayout.Of(type, row.LayoutVersion)?.Entry(ReviewKind) ?? throw new NotFoundException(ReportEntity);
        if (status is null || !kind.Statuses.Any(s => s.Code == status)) throw new ValidationException("status", $"Choose {string.Join(" or ", kind.Statuses.Select(s => s.Code))}.");
        var defectIds = (body.DefectEntryIds ?? []).Distinct().Order().ToList();
        var defects = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id && e.EntryKind == DefectKind).ToListAsync(ct);
        if (defectIds.Any(d => defects.All(e => e.Id != d))) throw new ValidationException("defectEntryIds", "Choose defects of this report.");
        var notInCombination = kind.Statuses.FirstOrDefault(s => s.Code == status).Code == "unit_not_in_combination";
        if (notInCombination && defectIds.Count == 0) throw new ValidationException("defectEntryIds", "Choose the defects of the unit that is not in this combination.");
        var pin = Clean(body.Pin) ?? Clean(body.Signature?.Pin);
        var verified = await VerifySignerAsync(type, row.SiteId, row.Id, pin, body.Signature?.Confirm, ct);
        // Run 15 G4 (CSE-1, CSE-3; PD13, PD14, PD19): the one shared signer check and the written policy at the review's level, before anything
        // is written and before the ceremony; a refusal writes its required records.signature.refused row in its own unit (F1620)
        var level = await records.LevelNowAsync(type.Id, row.SiteId, ct);
        try
        {
            await part11Checks.EnsureSignerAsync(level, row.SiteId, ct);
            if (await policyAcks.RefusalAsync(actor.ActorId, row.SiteId, level, ct) is { } policyRefusal) throw policyRefusal;
        }
        catch (CodedException ex) when (ex.Code is not null)
        {
            await pins.RefusedAsync(row.Id, type.Code, ex.Code, row.SiteId, ct);
            throw;
        }

        // one review per driver and scope; two at once are serialized on the record row
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
        var scope = defectIds.Count == 0 ? "report" : string.Join(",", defectIds);
        var mine = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id && e.EntryKind == ReviewKind && e.ActorUserId == actor.ActorId).ToListAsync(ct);
        if (mine.Any(e => (Read(e).GetValueOrDefault("scope") ?? "report") == scope))
            throw new CodedException(409, DvirCodes.ReviewAlready, "You have already reviewed this report.");
        if (notInCombination)
        {
            var today = await R5Reads.LocalDateAsync(db, row.SiteId, clock.UtcNow, ct);
            foreach (var d in defects.Where(e => defectIds.Contains(e.Id)))
            {
                if (Guid.TryParse(Read(d).GetValueOrDefault("unit_asset_id"), out var unit) && row.AssetId is { } vehicle && await CoupledOnAsync(vehicle, unit, today, ct))
                    throw new CodedException(422, DvirCodes.UnitInCombination, "This unit is in the vehicle's combination today; it cannot be marked as not in this combination.");
            }
        }

        // Run 13 fix round 1 (R2 review nit, ReviewAsync): the signer is verified (PIN above, else the session's ceremony) BEFORE the review entry is written
        var checkedBy = verified ?? await core.VerifyAsync(type.Id, level, PackRecordEntityTypes.Record, row.Id, row.SiteId,
            await records.SiteTodayAsync(row.SiteId, ct), null, null, await core.SessionAsync(ct), ct);
        var now = clock.UtcNow;
        var seq = (await db.Set<PackRecordEntry>().Where(e => e.PackRecordId == row.Id).MaxAsync(e => (int?)e.Seq, ct) ?? 0) + 1;
        var entry = new PackRecordEntry
        {
            Id = Ids.New(), PackRecordId = row.Id, EntryKind = ReviewKind, Seq = seq, Status = status,
            Fields = PackRecordFields.Write(new Dictionary<string, string?> { ["defect_entry_ids"] = defectIds.Count == 0 ? null : scope, ["scope"] = scope }),
            PostLock = true, ActorUserId = actor.ActorId, OccurredAt = now,
        };
        db.Add(entry);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.EntryAdded, PackRecordR12EntityTypes.Entry, entry.Id, null,
            new { pack_record_id = row.Id, record_type = type.Code, entry_kind = ReviewKind, seq, status, occurred_at = now, post_lock = true }, null, SiteId: row.SiteId), ct);
        var signature = await EntrySignatureAsync(row, type, entry, await SlotMeaningAsync(type, 2, ct, ReviewKind), checkedBy, ct);
        await audit.WriteAsync(new AuditEntry(DvirEvents.DriverReviewed, PackRecordEntityTypes.Record, row.Id, null,
            new { pack_record_id = row.Id, entry_id = entry.Id, driver_user_id = actor.ActorId, status, defect_entry_ids = defectIds, signature_id = signature.Id, recorded_at = now },
            null, SiteId: row.SiteId), ct);
        // F1221: a held-then-certified defect's hold records the review acknowledgment
        foreach (var h in await holds.OfSourcesAsync(defects.Select(d => d.Id).ToList(), ct))
            if (h.State == "cleared") await holds.AcknowledgeReviewAsync(h.Id, ct);
        return new DvirRef(entry.Id);
    }

    // ------------------------------------------------------------------------------------------------ the shop list (FLT-26 AC6, FLT-27 AC4, FLT-29 AC1)

    public async Task<IReadOnlyList<DvirShopItem>> ShopListAsync(Guid? siteId, bool? lateEntry, CancellationToken ct = default)
    {
        if (siteId is not { } site || !await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == site, ct) || !await packAccess.HasAsync(Actions.View, site, ct))
            throw new NotFoundException(SiteEntity);
        var type = await TypeOrNullAsync(site, ct) ?? throw new NotFoundException(SiteEntity);
        var q = db.Set<PackRecord>().AsNoTracking().Where(r => r.RecordTypeId == type.Id && r.SiteId == site);
        if (lateEntry is { } l) q = q.Where(r => r.LateEntry == l);
        // Run 13 R5 FX13-3 R2: a report whose type is hidden from the caller is not listed (the records' visibility); fields hidden from the caller
        // are not shown (the hidden-field mask of the type). Run 13 Gate 4 (relay nit 7): the visibility filter runs before the ShopMax cut (a
        // sign-only account sees its assigned reports only), page by page, up to ShopMax visible reports (at most ShopPages pages read)
        var newest = new List<PackRecord>();
        for (var page = 0; newest.Count < ShopMax && page < ShopPages; page++)
        {
            var batch = await q.OrderByDescending(r => r.OccurredAt).ThenByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Skip(page * ShopMax).Take(ShopMax).ToListAsync(ct);
            var visible = await records.VisibleIdsAsync([.. batch.Select(r => r.Id)], ct);
            newest.AddRange(batch.Where(r => visible.Contains(r.Id)));
            if (batch.Count < ShopMax) break;
        }

        // Run 13 R5 FLT-60-AC4: the newest reports, listed in event order (occurred-at, then the server's recorded-at)
        var rows = newest.Take(ShopMax).OrderBy(r => r.OccurredAt ?? r.CreatedAt).ThenBy(r => r.CreatedAt).ToList();
        var names = await AssetNamesAsync(rows.Select(r => r.AssetId), ct);
        var result = new List<DvirShopItem>();
        foreach (var r in rows)
        {
            var defects = await DefectViewsAsync(r, ct);
            var tag = r.AssetId is { } aid ? await db.Set<Asset>().AsNoTracking().Where(a => a.Id == aid).Select(a => a.Tag).SingleOrDefaultAsync(ct) : null;
            var driver = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == r.CreatedBy).Select(u => u.FullName).SingleOrDefaultAsync(ct);
            var outstanding = defects.Any(d => d.Status != DefectOpen)
                              && !await db.Set<PackRecordEntry>().AsNoTracking().AnyAsync(e => e.PackRecordId == r.Id && e.EntryKind == ReviewKind, ct);
            result.Add(new DvirShopItem(r.Id, r.AssetId ?? Guid.Empty, names.GetValueOrDefault(r.AssetId ?? Guid.Empty, string.Empty), r.OccurredAt, r.LateEntry,
                Field(r, "check_kind") ?? CheckNoDefect, Field(r, "source") ?? SourceDriver, defects.Any(d => d.Status == DefectOpen),
                defects.Any(d => d.AwaitingSecondCertifier), defects.Any(d => d.ReviewFirst), defects, tag, driver, defects.Count, outstanding, r.CreatedAt, r.OfflineUnverified));
        }

        return result;
    }

    // ------------------------------------------------------------------------------------------------ certification (FLT-28, FLT-29; contract 4)

    public async Task<DvirCertified> CertifyAsync(Guid id, PostDvirCertification body, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        // Run 13 R5 FLT-54-AC1 / AC6: the person-only gate of the regulated DVIR comes first, so a non-person certify answers 403
        // regulated_action_person_only with its one records.regulatedaction.refused row (a failed refusal row fails the call); the signer check stays
        await records.RegulatedActorRecordAsync(id, RegulatedActorGate.ActionSign, ct);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        HumanSigner.Ensure(actor.ActorKind);
        PackRecord row;
        RecordType type;
        try
        {
            (row, type) = await records.VisibleAsync(id, track: false, ct);
        }
        catch (NotFoundException)
        {
            throw new NotFoundException(ReportEntity);
        }

        if (type.Code != RecordTypeCode) throw new NotFoundException(ReportEntity);
        await records.EnsureAsync(Actions.Sign, row.SiteId, ct);
        var defects = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id && e.EntryKind == DefectKind).OrderBy(e => e.Seq).ToListAsync(ct);
        var defectHolds = await holds.OfSourcesAsync(defects.Select(d => d.Id).ToList(), ct);
        var certType = defectHolds.Select(h => h.PackCode).FirstOrDefault() is not null
            ? await CertTypeOfAsync(defectHolds[0], row.SiteId, ct)
            : null;
        if (certType is null) throw new CodedException(409, PackCertificationCodes.Separation, "This report has no defect awaiting a certification.");
        var (typeCode, item) = certType.Value;
        // contract 4 (F1218): pack_records.sign at the site AND an active instance of a role template the certification type lists
        var templates = Strings(item["certifier_role_templates"]);
        if (templates.Count > 0 && !await packAccess.HoldsTemplateAsync(templates, row.SiteId, clock.UtcNow, ct))
            throw new ForbiddenException("Certifying these repairs needs the certifier role at this site.");

        var outcome = Clean(body.Outcome);
        if (outcome is null || !CertificationValues.Outcomes.Contains(outcome)) throw new ValidationException("outcome", "Choose certified, repair_unnecessary or not_certified.");
        var scope = Clean(body.Scope) ?? "defect";
        var chosen = scope == "report" && (body.DefectEntryIds is null || body.DefectEntryIds.Count == 0)
            ? defects.Where(d => d.Status == DefectOpen).ToList()
            : defects.Where(d => (body.DefectEntryIds ?? []).Contains(d.Id)).ToList();
        if (chosen.Count == 0 || (body.DefectEntryIds ?? []).Any(d => defects.All(e => e.Id != d))) throw new ValidationException("defectEntryIds", "Choose defects of this report.");
        var reason = Clean(body.Reason);
        if (Strings(item["reason_required_outcomes"]).Contains(outcome) && (reason is null || reason.Length < 3))
            throw new CodedException(422, PackCertificationCodes.ReasonRequired, "Say why no repair is needed (3 to 2000 characters).", new Dictionary<string, object?> { ["field"] = "reason" });
        if (reason is { Length: > 2000 }) throw new ValidationException("reason", "Keep the reason to 2000 characters.");
        var overrideReason = Clean(body.OverrideReason);

        if (body.SupersedesId is not null && item["irreversible"] is JsonValue irr && irr.TryGetValue<bool>(out var irreversible) && irreversible)
            await RefuseAsync(row, PackCertificationCodes.Irreversible, 409, PackCertificationCodes.IrreversibleText, "irreversible", ct);

        // the holds of the chosen defects, locked in id order: one certification clears a hold once (a second at the same moment: 409 hold_already_cleared)
        var chosenHolds = defectHolds.Where(h => h.SourceRefId is { } s && chosen.Any(c => c.Id == s)).ToList();
        var lockedHolds = await holds.LockAsync([.. chosenHolds.Select(h => h.Id)], ct);
        // Run 13 fix round 1 (3f): a chosen defect whose hold is not found is a conflict (409), never an unhandled error
        if (chosen.Any(c => lockedHolds.All(h => h.SourceRefId != c.Id)))
            throw new ConflictException("A chosen defect has no hold awaiting its certification.");
        if (lockedHolds.Any(h => h.State == "cleared")) throw new CodedException(409, Wrenchwell.Modules.Assets.Contracts.AssetR5Codes.AlreadyCleared, "A hold of these defects is already cleared.");
        var chosenNow = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => chosen.Select(c => c.Id).Contains(e.Id)).ToListAsync(ct);
        if (chosenNow.Any(e => e.Status != DefectOpen)) throw new CodedException(409, Wrenchwell.Modules.Assets.Contracts.AssetR5Codes.AlreadyCleared, "A defect of these is already certified.");

        // separation (FL12, FL35): never the reporting driver; the repairing technician on a safety-critical vehicle only with the approver verb
        var me = actor.ActorId;
        var separation = item["separation"] as JsonObject;
        var reporter = row.CreatedBy == me || Field(row, "driver") == me.ToString() || Field(row, "reported_by") == me.ToString();
        if (reporter && separation?["reporter_never"] is JsonValue rn && rn.TryGetValue<bool>(out var never) && never)
            await RefuseAsync(row, PackCertificationCodes.Separation, 403, "The person who reported a defect never certifies it.", "separation:reporter", ct);

        var orderIds = chosen.Select(c => Guid.TryParse(Read(c).GetValueOrDefault("work_order_ref"), out var w) ? w : Guid.Empty).Where(w => w != Guid.Empty).Distinct().ToList();
        // Run 13 fix round 1 (3c): the linked work order is the defect's own (work_order_ref); a client-supplied id is only accepted when it is one of them
        if (body.WorkOrderId is { } named && !orderIds.Contains(named))
            throw new ValidationException("workOrderId", "Choose the work order of these defects.");
        if (Strings(item["completed_work_order_outcomes"]).Contains(outcome))
        {
            // Run 13 fix round 1 (3c): an outcome that needs a completed work order is refused when the defects name no work order at all
            if (orderIds.Count == 0)
                await RefuseAsync(row, PackCertificationCodes.WorkOrderNotCompleted, 409, "These defects have no work order; a repair is certified once its work order is completed.",
                    "work_order_not_completed", ct);
            var states = await orders.StatesAsync(orderIds, ct);
            if (states.FirstOrDefault(s => !CompletedStatuses.Contains(s.Status)) is { Id: var openId } open && openId != Guid.Empty)
                await RefuseAsync(row, PackCertificationCodes.WorkOrderNotCompleted, 409,
                    $"Work order {open.Number} is {open.Status}; a repair is certified once its work order is completed.", "work_order_not_completed", ct,
                    new Dictionary<string, object?> { ["workOrderId"] = open.Id, ["workOrderNumber"] = open.Number, ["workOrderStatus"] = open.Status });
        }

        var overridden = new List<string>();
        var asset = row.AssetId is { } aid ? await db.Set<Asset>().AsNoTracking().Where(a => a.Id == aid).Select(a => new { a.SafetyCritical }).SingleOrDefaultAsync(ct) : null;
        if (orderIds.Count > 0 && (await orders.DoersAsync(orderIds, ct)).Contains(me))
        {
            var approverVerb = (string?)separation?["repairer_safety_critical_verb"];
            var overrideMin = (int?)separation?["repairer_override_min"] ?? 0;
            if (asset?.SafetyCritical == true)
            {
                var ok = approverVerb is { } av && av.Split('.') is [var area, var verb] && (await MeAsync(ct)).HasForSite(area, verb, row.SiteId);
                if (!ok) await RefuseAsync(row, PackCertificationCodes.Separation, 403, "The technician who repaired a safety-critical vehicle does not certify the repair.", "separation:repairer", ct);
            }
            else if (overrideReason is null || overrideReason.Length < overrideMin)
            {
                await RefuseAsync(row, PackCertificationCodes.Separation, 403,
                    $"The technician who did the repair certifies it only with a reason of at least {overrideMin} characters.", "separation:repairer", ct);
            }
            else
            {
                overridden.Add("repairer");
            }
        }

        // the second person (FL12): repair_unnecessary on a review-first group needs a second certifier unless the small-fleet exception is used
        var second = item["second_certifier"] as JsonObject;
        var secondOn = second is not null && Strings(second["outcomes"]).Contains(outcome) && ((string?)second["setting"] is not { } sk || (await SettingAsync(row, type, sk, ct)).Bool);
        var small = item["small_fleet"] as JsonObject;
        var smallOn = small is not null && (string?)small["setting"] is { } smk && (await SettingAsync(row, type, smk, ct)).Bool;
        var plans = new List<(PackRecordEntry Defect, OpenAssetHold Hold, bool Clears, bool Exception)>();
        foreach (var d in chosen)
        {
            var hold = lockedHolds.First(h => h.SourceRefId == d.Id); // present for every chosen defect (checked above, fix 3f)
            var needsSecond = secondOn && (!(second!["review_first_only"] is JsonValue rf && rf.TryGetValue<bool>(out var only) && only) || Read(d).GetValueOrDefault("review_first") == "true");
            if (!needsSecond)
            {
                plans.Add((d, hold, outcome != "not_certified", false));
                continue;
            }

            var earlier = await db.Set<Certification>().AsNoTracking().Where(c => c.SubjectType == "hold" && c.SubjectId == hold.Id && c.Outcome == outcome).Select(c => c.CertifierUserId)
                .ToListAsync(ct);
            if (earlier.Contains(me))
                await RefuseAsync(row, PackCertificationCodes.Separation, 409, "You certified this defect already; a second person confirms it.", "separation:first_certifier", ct);
            if (earlier.Count > 0)
            {
                plans.Add((d, hold, true, false));
                continue;
            }

            var exceptionMin = (int?)small?["override_min"] ?? 0;
            var useException = smallOn && overrideReason is { } ex && ex.Length >= exceptionMin;
            plans.Add((d, hold, useException, useException));
        }

        if (plans.Any(p => p.Exception)) overridden.Add("second_certifier");
        var checkedBy = await certifications.VerifyForPolicyAsync(row.Id, row.SiteId, null, null, ct);
        var result = new List<DvirCertifiedItem>();
        var statusBy = item["entry_status_by_outcome"] as JsonObject;
        foreach (var (d, hold, clears, exception) in plans)
        {
            var linked = Guid.TryParse(Read(d).GetValueOrDefault("work_order_ref"), out var w) ? w : (Guid?)null; // fix 3c: the defect's own order, never the client's
            var cert = await certifications.CreateForPolicyAsync(typeCode, outcome, "hold", hold.Id, row.SiteId, reason, linked, checkedBy, ct);
            if (clears)
            {
                await holds.ClearByCertificationAsync(hold.Id, cert.Id, ct);
                if ((string?)statusBy?[outcome] is { } toStatus) await MoveDefectAsync(d, toStatus, reason ?? outcome, ct);
            }

            await audit.WriteAsync(new AuditEntry(DvirEvents.DefectCertified, PackRecordR12EntityTypes.Entry, d.Id, null,
                new
                {
                    pack_record_id = row.Id, defect_entry_id = d.Id, hold_id = hold.Id, certification_id = cert.Id, outcome, cleared = clears, small_fleet_exception = exception,
                    awaiting_second_certifier = !clears && outcome != "not_certified", linked_work_order_id = linked, group_code = Read(d).GetValueOrDefault("group_code"),
                }, reason, SiteId: row.SiteId), ct);
            result.Add(new DvirCertifiedItem(cert.Id, hold.Id, d.Id, outcome, clears));
        }

        if (overridden.Count > 0)
        {
            await audit.WriteAsync(new AuditEntry(RecordSigningEvents.SeparationOverridden, PackRecordEntityTypes.Record, row.Id, null,
                new { pack_record_id = row.Id, excluded = overridden, certification_ids = result.Select(r => r.Id).ToArray(), signer_user_id = me }, overrideReason, SiteId: row.SiteId), ct);
        }

        // Run 13 R5 FLT-59-AC2: the certification acknowledges the report's pending-certification notices (and their escalation copies), so the
        // escalation stops; records.packnotice.acknowledged on the report (acknowledged by the system, source certification)
        // Run 13 Gate 4 (relay item 4): not while a defect of this certification still awaits its second certifier (the first of two required
        // certifications leaves the notices open, so the escalation still runs until the second person certifies)
        var awaitingSecond = plans.Any(p => !p.Clears && outcome != "not_certified");
        if (result.Count > 0 && !awaitingSecond && LayoutNotice(PackLayout.Of(type, row.LayoutVersion), PendingNoticeKey) is { } pendingType)
        {
            var pendingId = await db.Set<NotificationType>().AsNoTracking().Where(t => t.Code == pendingType).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct);
            var open = pendingId is { } pid
                ? await db.Set<Notification>().Where(n => n.NotificationTypeId == pid && n.SubjectRecordId == row.Id && n.AcknowledgedAt == null).ToListAsync(ct)
                : [];
            if (open.Count > 0)
            {
                var at = clock.UtcNow;
                foreach (var n in open) n.AcknowledgedAt = at;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(DvirEvents.PackNoticeAcknowledged, PackRecordEntityTypes.Record, row.Id, null,
                    new
                    {
                        pack_record_id = row.Id, notice_code = pendingType, notification_count = open.Count, acknowledged_by = "system", source = "certification",
                        certification_ids = result.Select(r => r.Id).ToArray(),
                    }, null, SiteId: row.SiteId), ct);
            }
        }

        if (plans.Any(p => p.Exception) && (string?)small?["notice"] is { } notice)
        {
            await notices.NotifyAudienceAsync(notice, row.SiteId,
                new Dictionary<string, string> { ["subject"] = "Small-fleet exception used", ["body"] = "One certifier cleared a hold under the small-fleet exception." },
                PackRecordEntityTypes.Record, row.Id, $"dvir-exception:{result[0].Id:N}", [me], ct);
        }

        return new DvirCertified(result);
    }

    private static readonly string[] CompletedStatuses = ["completed", "verified", "closed"];

    /// <summary>A certification refusal: records.dvir.certification_refused (the code, never a typed value) in a unit of its own, then the refusal.</summary>
    private async Task RefuseAsync(PackRecord row, string code, int status, string text, string reason, CancellationToken ct, Dictionary<string, object?>? extensions = null)
    {
        await side.AuditAsync(new AuditEntry(DvirEvents.CertificationRefused, PackRecordEntityTypes.Record, row.Id, null,
            new { pack_record_id = row.Id, code, reason, certifier_user_id = actor.ActorId, actor_kind = ActorKinds.ToDb(actor.ActorKind) }, null, SiteId: row.SiteId), ct);
        throw new CodedException(status, code, text, extensions);
    }

    private async Task MoveDefectAsync(PackRecordEntry d, string toStatus, string reason, CancellationToken ct)
    {
        var tracked = await db.Set<PackRecordEntry>().SingleAsync(e => e.Id == d.Id, ct);
        var old = tracked.Status;
        tracked.Status = toStatus;
        tracked.StatusChangedBy = actor.ActorId;
        tracked.StatusReason = reason.Length > 500 ? reason[..500] : reason.Length < 3 ? "certified" : reason;
        tracked.StatusChangedAt = await DbClock.NowAsync(db, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.EntryStatusChanged, PackRecordR12EntityTypes.Entry, d.Id, new { status = old },
            new { pack_record_id = d.PackRecordId, entry_kind = d.EntryKind, seq = d.Seq, status = toStatus }, tracked.StatusReason), ct);
    }

    // ------------------------------------------------------------------------------------------------ request intake (FLT-34; IPackRecordIntakeHandler)

    async Task<Guid> IPackRecordIntakeHandler.CreateFromRequestAsync(RequestRecordIntakeRequest request, string status, CancellationToken ct)
    {
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        var v = await VehicleForIntakeAsync(request.AssetId, request.SiteId, ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.asset WHERE id = {v.Asset.Id} FOR UPDATE", ct);
        var groups = await GroupsAsync(v, ct);
        var other = (string?)v.Layout.Json["defect_groups"]?["other_group"];
        var inputs = request.Defects.Select(d => new DvirDefectInput(groups.Any(g => g.Code == d.GroupCode) ? d.GroupCode : other ?? d.GroupCode, d.Item,
            string.IsNullOrWhiteSpace(d.Description) ? request.Description : d.Description, null, null)).ToList();
        var checkedDefects = await CheckDefectsAsync(v, groups, inputs, ct);
        var now = clock.UtcNow;
        var occurred = request.SubmittedAt.ToUniversalTime() > now ? now : request.SubmittedAt.ToUniversalTime();
        var late = await LateAsync(v, occurred, now, ct);
        // Run 13 fix round 1 (3b): reported_by is the requester (a signed-in requester), else the converting actor; the converter stays blocked through created_by
        var reportedBy = request.ReportedBy ?? actor.ActorId;
        var fields = new Dictionary<string, JsonElement>
        {
            ["vehicle"] = Str(v.Asset.Id.ToString()), ["occurred_at"] = Str(Iso(occurred)), ["check_kind"] = Str(CheckDefects), ["source"] = Str(SourceReportedBy),
            ["reported_by"] = Str(reportedBy.ToString()), ["used_before_report"] = Str("false"),
        };
        if (late) fields["late_reason"] = Str($"Recorded from request {request.ReferenceCode}");
        var made = await records.CreateInternalAsync(new CreatePackRecord(RecordTypeCode, v.Site, v.Asset.Id, null, $"Reported defect {v.Asset.Tag} ({request.ReferenceCode})", fields), ct);
        var outcome = await WriteDefectsAsync(v, made.Row, made.Layout!, groups, checkedDefects, null, occurred, ct);
        await records.CloseInternalAsync(made.Row, made.Type, status, ct);
        await audit.WriteAsync(new AuditEntry(DvirEvents.ReportedByRecorded, PackRecordEntityTypes.Record, made.Row.Id, null,
            new
            {
                pack_record_id = made.Row.Id, request_id = request.RequestId, reference_code = request.ReferenceCode, asset_id = v.Asset.Id, reported_by = reportedBy,
                defect_entry_ids = outcome.Defects.Select(d => d.Id).ToArray(), hold_ids = outcome.Holds, work_order_ids = outcome.Orders.Select(o => o.Id).ToArray(), status,
            }, null, SiteId: v.Site), ct);
        await notices.NotifyAudienceAsync(DefectNotice(v), v.Site,
            new Dictionary<string, string> { ["subject"] = $"Defect reported on {v.Asset.Tag}", ["body"] = $"{v.Asset.Tag} {v.Asset.Name}: a defect was reported by request." },
            PackRecordEntityTypes.Record, made.Row.Id, $"dvir-defect:{made.Row.Id:N}", [actor.ActorId], ct);
        return made.Row.Id;
    }

    // ------------------------------------------------------------------------------------------------ the shared writes

    private sealed record Written(List<DvirDefectView> Defects, List<Guid> Holds, List<GeneratedWorkOrder> Orders);

    private sealed record CheckedDefect(Guid Id, string GroupCode, string GroupLabel, string Item, string Description, Guid? Unit, Guid? Photo, bool ReviewFirst);

    /// <summary>The defects checked against the groups of the pack data (an "other" defect needs its description); review first from the group data.</summary>
    private async Task<List<CheckedDefect>> CheckDefectsAsync(Vehicle v, IReadOnlyList<DvirGroupView> groups, IReadOnlyList<DvirDefectInput> defects, CancellationToken ct)
    {
        var other = (string?)v.Layout.Json["defect_groups"]?["other_group"];
        var result = new List<CheckedDefect>();
        for (var i = 0; i < defects.Count; i++)
        {
            var d = defects[i];
            var code = Clean(d.GroupCode);
            var group = groups.FirstOrDefault(g => g.Code == code) ?? throw new ValidationException($"defects[{i}].groupCode", "Choose a group of the list.");
            var description = Clean(d.Description);
            if (description is null && code == other)
                throw new CodedException(422, DvirCodes.OtherDescriptionRequired, "Describe the other defect.", new Dictionary<string, object?> { ["field"] = $"defects[{i}].description" });
            if (description is { Length: > 1000 }) throw new ValidationException($"defects[{i}].description", "Keep the description to 1000 characters.");
            var item = Clean(d.Item) ?? group.Label;
            if (item.Length > 200) throw new ValidationException($"defects[{i}].item", "Keep the item to 200 characters.");
            if (d.UnitAssetId is { } unit && !await db.Set<Asset>().AsNoTracking().AnyAsync(a => a.Id == unit, ct))
                throw new ValidationException($"defects[{i}].unitAssetId", "Choose a unit of the organization.");
            if (d.PhotoFileId is { } photo && !await PhotoAcceptableAsync(photo, ct))
                throw new ValidationException($"defects[{i}].photoFileId", "Use a photo you uploaded that is not attached to another record and has passed its safety check.");
            result.Add(new CheckedDefect(Ids.New(), group.Code, group.Label, item, description ?? group.Label, d.UnitAssetId, d.PhotoFileId, group.ReviewFirst));
        }

        return result;
    }

    /// <summary>
    /// Run 17 R4 (S17-16): a DVIR defect photo is a file of the caller's own upload (created by the caller), attached to no other record, and
    /// not held (scan pending or infected). No route uploads a DVIR photo yet, so an attachment to the DVIR itself cannot be demanded.
    /// </summary>
    /// <summary>Run 17 final review (FR-5): the attachment type a DVIR defect photo takes once accepted (the record is a pack record).</summary>
    private const string PackRecordAttachment = "pack_record";

    private async Task<bool> PhotoAcceptableAsync(Guid photo, CancellationToken ct)
    {
        var f = await db.Set<FileObject>().AsNoTracking().Where(o => o.Id == photo)
            .Select(o => new { o.CreatedBy, o.AttachedToType, o.ScanStatus }).SingleOrDefaultAsync(ct);
        return f is not null && f.CreatedBy == actor.ActorId && f.AttachedToType is null && !Wrenchwell.Modules.Files.Contracts.FileScan.IsHeld(f.ScanStatus);
    }

    /// <summary>
    /// FLT-27 / FLT-30: the work order(s) of the defects (one per report or one per defect, the site setting), the group results, the defect
    /// entries (each naming its work order), one hold per defect (source defect_report, never downtime) and the record's work order links.
    /// </summary>
    private async Task<Written> WriteDefectsAsync(Vehicle v, PackRecord row, PackLayout layout, IReadOnlyList<DvirGroupView> groups, List<CheckedDefect> defects,
        IReadOnlyList<DvirGroupInput>? results, DateTimeOffset occurred, CancellationToken ct)
    {
        // Run 17 final review (FR-5): an accepted defect photo is attached to this DVIR record, so the same file cannot back another report
        // (PhotoAcceptableAsync refuses an attached file); saved with the record's other writes
        var photos = defects.Where(d => d.Photo is not null).Select(d => d.Photo!.Value).Distinct().ToList();
        if (photos.Count > 0)
        {
            foreach (var file in await db.Set<FileObject>().Where(f => photos.Contains(f.Id)).ToListAsync(ct))
            {
                file.AttachedToType = PackRecordAttachment;
                file.AttachedToId = row.Id;
            }
        }

        var orderSpec = layout.Json["defect_work_order"] as JsonObject;
        var template = (string?)layout.Json["defect_groups"]?["checklist_template"];
        var mode = (string?)orderSpec?["mode_setting"] is { } modeKey ? (await SettingAsync(v, modeKey, ct)).Text : null;
        var made = new List<GeneratedWorkOrder>();
        var orderOf = new Dictionary<Guid, GeneratedWorkOrder>();
        if (defects.Count > 0 && orderSpec is not null)
        {
            var typeCode = (string?)orderSpec["type_code"] ?? "corrective";
            var priority = (string?)orderSpec["priority_code"];
            var batches = mode == "per_defect" ? defects.Select(d => new List<CheckedDefect> { d }).ToList() : [defects];
            foreach (var batch in batches)
            {
                var title = batch.Count == 1 ? $"DVIR defect {v.Asset.Tag}: {batch[0].GroupLabel}" : $"DVIR defects {v.Asset.Tag} ({batch.Count})";
                var description = string.Join("; ", batch.Select(d => $"{d.GroupLabel}: {d.Item} - {d.Description}"));
                var order = await orders.CreateFromDefectsAsync(new DefectWorkOrderRequest(Ids.New(), title, description, v.Asset.Id, typeCode, priority, template,
                    [.. batch.GroupBy(d => d.GroupCode).Select(g => new DefectOrderStep(g.Key, $"{g.First().GroupLabel}: {string.Join("; ", g.Select(d => d.Item))}"))]), ct);
                made.Add(order);
                foreach (var d in batch) orderOf[d.Id] = order;
            }
        }

        var seq = 0;
        foreach (var g in results ?? [])
        {
            if (Clean(g.GroupCode) is not { } code || groups.All(x => x.Code != code)) continue;
            var result = defects.Any(d => d.GroupCode == code) ? "defect" : (Clean(g.Result) == "defect" ? "defect" : "ok");
            db.Add(new PackRecordEntry
            {
                Id = Ids.New(), PackRecordId = row.Id, EntryKind = GroupKind, Seq = ++seq, Status = "recorded",
                Fields = PackRecordFields.Write(new Dictionary<string, string?> { ["group_code"] = code, ["result"] = result }), PostLock = false, ActorUserId = actor.ActorId, OccurredAt = occurred,
            });
        }

        var views = new List<DvirDefectView>();
        foreach (var d in defects)
        {
            var order = orderOf.GetValueOrDefault(d.Id);
            db.Add(new PackRecordEntry
            {
                Id = d.Id, PackRecordId = row.Id, EntryKind = DefectKind, Seq = ++seq, Status = DefectOpen, PostLock = true, ActorUserId = actor.ActorId, OccurredAt = occurred,
                Fields = PackRecordFields.Write(new Dictionary<string, string?>
                {
                    ["group_code"] = d.GroupCode, ["item"] = d.Item, ["description"] = d.Description, ["unit_asset_id"] = d.Unit?.ToString(), ["photo_file_id"] = d.Photo?.ToString(),
                    ["review_first"] = d.ReviewFirst ? "true" : "false", ["work_order_ref"] = order?.Id.ToString(),
                }),
            });
            views.Add(new DvirDefectView(d.Id, d.GroupCode, d.Item, d.Description, d.ReviewFirst, DefectOpen, order?.Id, d.Unit));
        }

        await db.SaveChangesAsync(ct);
        foreach (var d in defects)
        {
            await audit.WriteAsync(new AuditEntry(PackRecordR12Events.EntryAdded, PackRecordR12EntityTypes.Entry, d.Id, null,
                new { pack_record_id = row.Id, record_type = v.Type.Code, entry_kind = DefectKind, status = DefectOpen, group_code = d.GroupCode, review_first = d.ReviewFirst, post_lock = true },
                null, SiteId: v.Site), ct);
        }

        foreach (var order in made)
        {
            await PackRecordLinkService.InsertAsync(db, audit, row, v.Type.Code, Run12SafetyValues.LinkWorkOrder, order.Id, null, null, ct);
            var covered = defects.Where(d => orderOf.GetValueOrDefault(d.Id)?.Id == order.Id).Select(d => d.Id).ToArray();
            await audit.WriteAsync(new AuditEntry(DvirEvents.DefectWorkOrderCreated, "work_order", order.Id, null,
                new { pack_record_id = row.Id, work_order_id = order.Id, number = order.Number, defect_entry_ids = covered, mode = mode ?? "per_report" }, null, SiteId: v.Site), ct);
        }

        var holdIds = new List<Guid>();
        var reason = (string?)layout.Json["defect_hold"]?["reason_code"];
        var source = (string?)layout.Json["defect_hold"]?["source"] ?? "defect_report";
        if (reason is not null)
        {
            foreach (var d in defects)
                holdIds.Add(await holds.PlaceByCheckAsync(new PlaceCheckHold(v.Asset.Id, reason, source, d.Id, Bound($"{d.GroupLabel}: {d.Description}", 1000)), ct));
        }

        return new Written(views, holdIds, made);
    }

    /// <summary>The signature of a driver review entry (FLT-31 AC1): record_signature with the entry id and no slot, the review meaning, the record's hash.</summary>
    private async Task<RecordSignature> EntrySignatureAsync(PackRecord row, RecordType type, PackRecordEntry entry, string meaning, RecordSigningCore.Checked checkedBy, CancellationToken ct)
    {
        var current = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == row.Id, ct);
        var content = EntrySignedContent(current, type, entry);
        HumanSigner.Ensure(actor.ActorKind);
        var signature = new RecordSignature
        {
            // Run 15 R1 (REC-02, REC-05): the content version of the owning pack and the meaning label read in this request
            MeaningLabel = await SignatureSnapshots.MeaningLabelAsync(db, meaning, ct), ContentVersionId = await SignatureSnapshots.PackVersionAsync(db, type.PackCode, row.SiteId, clock.UtcNow, ct),
            Id = Ids.New(), PackRecordId = row.Id, SubjectKind = R3Values.SubjectPackRecord, RecordVersion = current.RecordVersion, SignerUserId = checkedBy.Result.SignerUserId,
            SignerNamePrinted = checkedBy.Result.SignerName, Meaning = meaning, SignedAt = await DbClock.NowAsync(db, ct), Level = checkedBy.Result.Level,
            AuthMethod = checkedBy.Result.AuthMethod, RecordHash = SignaturePolicy.RecordHash(content), HashAlg = Run9RecordValues.HashAlg, SignedContent = content.GetRawText(),
            ActorKind = Run9RecordValues.HumanActor, SessionId = checkedBy.Result.SessionId, EntryId = entry.Id,
        };
        db.Add(signature);
        await db.SaveChangesAsync(ct);
        await core.MarkFirstSignedAsync(checkedBy.Session.Id, checkedBy.Result.AuthMethod, ct);
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.Signed, PackRecordEntityTypes.Signature, signature.Id, null,
            new
            {
                pack_record_id = row.Id, entry_id = entry.Id, record_type = type.Code, record_version = current.RecordVersion, signer_user_id = signature.SignerUserId, meaning,
                meaning_label = signature.MeaningLabel, content_version = await RecordSigningCore.ContentVersionAuditAsync(db, signature.ContentVersionId, ct), level = signature.Level, auth_method = signature.AuthMethod, device_class = checkedBy.Result.DeviceClass, session_id = signature.SessionId, hash_alg = signature.HashAlg,
                record_hash = Convert.ToHexStringLower(signature.RecordHash),
            }, null, SiteId: row.SiteId, Signature: RecordSigningCore.AuditFields(signature)), ct);
        return signature;
    }

    /// <summary>Run 15 R1 (REC-10): the content of a driver review entry signature (the one builder; the verifier rebuilds it live from it).</summary>
    internal static JsonElement EntrySignedContent(PackRecord current, RecordType type, PackRecordEntry entry) =>
        JsonSerializer.SerializeToElement(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["entry_id"] = entry.Id, ["entry_kind"] = entry.EntryKind, ["pack_record_id"] = current.Id, ["record"] = PackRecordService.SignedContent(current, type), ["status"] = entry.Status,
        });

    // ------------------------------------------------------------------------------------------------ reads and checks

    private sealed record Vehicle(Asset Asset, Guid Site, RecordType Type, PackLayout Layout, JsonObject? Content);

    /// <summary>The one site where the caller holds checklists.execute and the report type is in force (null when none); several: 422 on siteId.</summary>
    private async Task<Guid?> OnlyDriverSiteAsync(CancellationToken ct)
    {
        var set = (await MeAsync(ct)).SitesFor($"{Areas.Checklists}.{Actions.Execute}");
        if (set is null) return null;
        var candidates = set.AllSites ? await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct) : [.. set.SiteIds];
        var found = new List<Guid>();
        foreach (var id in candidates)
            if (await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == id, ct) && await TypeOrNullAsync(id, ct) is not null) found.Add(id);
        return found.Count switch
        {
            0 => null,
            1 => found[0],
            _ => throw new ValidationException("siteId", "Choose the site of the reports."),
        };
    }

    private async Task<EffectiveAccess> MeAsync(CancellationToken ct) => _me ??= await access.ForUserAsync(actor.ActorId, null, ct);

    /// <summary>The vehicle the driver may report on: visible (RLS), checklists.execute at its site, the report type's pack on there and the class the pack's intake names.</summary>
    private async Task<Vehicle> VehicleAsync(Guid? assetId, CancellationToken ct)
    {
        if (assetId is not { } id) throw new NotFoundException(VehicleEntity);
        var site = await R5Reads.SiteOfAssetAsync(db, id, ct) ?? throw new NotFoundException(VehicleEntity);
        if (!(await MeAsync(ct)).HasForSite(Areas.Checklists, Actions.Execute, site)) throw new NotFoundException(VehicleEntity);
        return await VehicleForIntakeAsync(id, site, ct);
    }

    private async Task<Vehicle> VehicleForIntakeAsync(Guid assetId, Guid site, CancellationToken ct)
    {
        var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == assetId, ct) ?? throw new NotFoundException(VehicleEntity);
        var type = await TypeOrNullAsync(site, ct) ?? throw new NotFoundException(VehicleEntity);
        var content = type.PackCode is { } pack ? await PackSettingReads.ContentAsync(db, pack, site, ct) : null;
        var today = await R5Reads.LocalDateAsync(db, site, clock.UtcNow, ct);
        var layout = PackLayout.Of(type, LayoutVersionResolver.InForce(PackRecordFields.LayoutVersions(type), today) ?? type.CurrentLayoutVersion) ?? throw new NotFoundException(VehicleEntity);
        // the class the pack's request intake target of this record type names (pack data): another class has no report
        var classCode = (content?["request_intake_targets"] as JsonArray ?? []).OfType<JsonObject>().Where(t => (string?)t["record_type"] == type.Code)
            .Select(t => (string?)t["applies_to_class"]).FirstOrDefault();
        if (classCode is not null && !await db.Set<AssetClass>().AsNoTracking().AnyAsync(c => c.Id == asset.AssetClassId && c.PackItemCode == classCode, ct))
            throw new NotFoundException(VehicleEntity);
        return new Vehicle(asset, site, type, layout, content);
    }

    private async Task<RecordType?> TypeOrNullAsync(Guid site, CancellationToken ct)
    {
        try
        {
            return await catalog.ByCodeAsync(RecordTypeCode, site, ct);
        }
        catch (NotFoundException)
        {
            return null;
        }
    }

    /// <summary>A report the driver may read and review: own, or the vehicle's last report, at a site where the driver holds checklists.execute and the pack is on.</summary>
    private async Task<(PackRecord Row, RecordType Type)> DriverReportAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(ReportEntity);
        var type = await TypeOrNullAsync(row.SiteId, ct);
        if (type is null || type.Id != row.RecordTypeId || !(await MeAsync(ct)).HasForSite(Areas.Checklists, Actions.Execute, row.SiteId)) throw new NotFoundException(ReportEntity);
        // own, the vehicle's last report, or a report with defects (the next driver reviews them, FLT-31 AC2); never another driver's older report without defects
        if (row.CreatedBy != actor.ActorId && (row.AssetId is not { } asset || (await LastReportAsync(asset, ct))?.Id != row.Id)
            && !await db.Set<PackRecordEntry>().AsNoTracking().AnyAsync(e => e.PackRecordId == row.Id && e.EntryKind == DefectKind, ct))
            throw new NotFoundException(ReportEntity);
        return (row, type);
    }

    private async Task<PackRecord?> LastReportAsync(Guid assetId, CancellationToken ct) =>
        await (from r in db.Set<PackRecord>().AsNoTracking()
               join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
               where r.AssetId == assetId && t.Code == RecordTypeCode
               orderby r.OccurredAt descending, r.CreatedAt descending, r.Id descending
               select r).FirstOrDefaultAsync(ct);

    /// <summary>The reported-by reports of the vehicle with an open defect (FLT-34 AC3).</summary>
    private async Task<List<Guid>> OpenReportedByAsync(Guid assetId, CancellationToken ct)
    {
        var rows = await (from r in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                          where r.AssetId == assetId && t.Code == RecordTypeCode
                                && db.Set<PackRecordEntry>().Any(e => e.PackRecordId == r.Id && e.EntryKind == DefectKind && e.Status == DefectOpen)
                          select r).ToListAsync(ct);
        return [.. rows.Where(r => Field(r, "source") == SourceReportedBy).Select(r => r.Id)];
    }

    /// <summary>The report's groups: the steps of the check template the layout names (pack data), with the file's starter label and review first.</summary>
    private Task<IReadOnlyList<DvirGroupView>> GroupsAsync(Vehicle v, CancellationToken ct)
    {
        var spec = v.Layout.Json["defect_groups"] as JsonObject;
        var templateCode = (string?)spec?["checklist_template"];
        var reviewFirst = Strings(spec?["review_first"]);
        var template = (v.Content?["checklist_templates"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(t => (string?)t["code"] == templateCode);
        var label = (string?)template?["starter_label"] ?? (string?)v.Content?["starterLabel"] ?? PackManifestValidator.StarterLabel;
        IReadOnlyList<DvirGroupView> groups = [.. (template?["steps"] as JsonArray ?? []).OfType<JsonObject>().Where(s => (string?)s["code"] is not null)
            .Select(s => new DvirGroupView((string)s["code"]!, (string?)s["label"] ?? (string)s["code"]!, label, reviewFirst.Contains((string)s["code"]!)))];
        return Task.FromResult(groups);
    }

    private async Task<IReadOnlyList<DvirHoldView>> HoldViewsAsync(IReadOnlyList<OpenAssetHold> open, DateTimeOffset now, CancellationToken ct)
    {
        var result = new List<DvirHoldView>();
        foreach (var h in open)
        {
            string? contact = null;
            if (h.ContactSettingKey is { } key && h.PackCode is { } pack) contact = (await PackSettingReads.NowAsync(db, pack, h.SiteId, key, now, ct)).Text is { Length: > 0 } t ? t : null;
            result.Add(new DvirHoldView(h.Id, h.State, h.ReasonLabel, h.ReasonNote, h.StartedAt, contact));
        }

        return result;
    }

    /// <summary>FLT-30 AC1, AC4: a report without a defect on a held vehicle is refused with the banner, the reason and who to call; an unreadable hold status refuses it (503).</summary>
    private async Task EnsureNotHeldAsync(Vehicle v, DateTimeOffset now, CancellationToken ct)
    {
        IReadOnlyList<OpenAssetHold> open;
        try
        {
            open = await holds.OpenAsync(v.Asset.Id, ct);
        }
        catch (Exception e) when (e is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege } || e.InnerException is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege })
        {
            throw new CodedException(503, DvirCodes.HoldUnverified, "The hold status of this vehicle cannot be checked now. Do not use the vehicle; try again or call the shop.");
        }

        if (open.Count == 0) return;
        var views = await HoldViewsAsync(open, now, ct);
        var first = open[0];
        var banner = first.Banner ?? "Held";
        var contact = views.Select(x => x.ContactText).FirstOrDefault(x => x is not null);
        // Run 13 R5 FLT-60-AC2 (contract 7, SA-61): the refusal opens with the entry's sentence, built from the hold's banner (pack data):
        // "Held: defect awaiting certification" reads "This vehicle is held: defect awaiting certification."
        var lead = banner.StartsWith(HeldPrefix, StringComparison.Ordinal) ? "This vehicle is held: " + banner[HeldPrefix.Length..].TrimEnd('.') : banner;
        var text = $"{lead}. The vehicle is on hold: {first.ReasonLabel}{(first.ReasonNote is { } n ? " (" + n + ")" : string.Empty)}."
                   + (contact is null ? string.Empty : $" Who to call: {contact}.");
        throw new CodedException(409, DvirCodes.VehicleHeld, text,
            new Dictionary<string, object?> { ["banner"] = banner, ["contactText"] = contact, ["holds"] = views.Select(x => new { x.Id, reason = x.Reason, x.StartedAt }).ToArray() });
    }

    /// <summary>The PIN of the signer on a slot that allows it (refusal audited, nothing written yet); null when the ordinary ceremony applies.</summary>
    private async Task<RecordSigningCore.Checked?> VerifySignerAsync(RecordType type, Guid site, Guid subjectId, string? pin, bool? confirm, CancellationToken ct)
    {
        var session = await core.SessionAsync(ct);
        var allowPin = await pins.AllowPinAsync(type, DriverSlot, site, ct);
        var level = await records.LevelNowAsync(type.Id, site, ct);
        try
        {
            var byPin = await pins.VerifyAsync(allowPin, level, pin, session, site, ct);
            // Run 13 fix round 1 (F1275): a personal (password) session signs by confirming; a badge session signs with its PIN
            if (byPin is null && !session.Shared && confirm != true)
                throw new CodedException(422, DvirCodes.SignatureConfirmRequired, "Confirm that you sign this report as yourself.");
            return byPin;
        }
        // Run 15 G4 (CSE-2): the PIN path's pre-check refusals (open signing lock, credential block) are written the same way (required)
        catch (CodedException e) when (e.Code is PackPinCodes.PinRequired or PackPinCodes.PinInvalid or PackPinCodes.PinNotAllowed
                                           or Wrenchwell.Modules.Identity.Contracts.CredentialR3Codes.SigningDisabled
                                           or Wrenchwell.Modules.Identity.Contracts.SigningR2Codes.CredentialResetPending)
        {
            await pins.RefusedAsync(subjectId, type.Code, e.Code!, site, ct);
            throw;
        }
    }

    /// <summary>Whether a record occurred at <paramref name="occurred"/> and entered now is late (the layout's margin, or the site setting it names).</summary>
    private async Task<bool> LateAsync(Vehicle v, DateTimeOffset occurred, DateTimeOffset now, CancellationToken ct)
    {
        if (v.Layout.Occurrence is not { } occ) return false;
        int? margin = occ.MarginSetting is { } key ? (await SettingAsync(v, key, ct)).Int : null;
        margin ??= occ.LateMarginMinutes;
        return margin is { } m && PackOccurrenceRule.IsLate(occurred, now, m);
    }

    /// <summary>FLT-26 AC4: the meter readings of the vehicle observed after the check and before the report (the vehicle ran before the report).</summary>
    private async Task<List<Guid>> ReadingsAfterAsync(Guid assetId, DateTimeOffset occurred, DateTimeOffset now, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value" FROM app.meter_reading r JOIN app.meter m ON m.org_id = r.org_id AND m.id = r.meter_id
            WHERE m.asset_id = {assetId} AND r.observed_at > {occurred} AND r.observed_at <= {now} ORDER BY r.observed_at, r.id
            """).ToListAsync(ct);

    /// <summary>The units coupled to the vehicle on the site-local date (asset_coupling as-of), as ids.</summary>
    private async Task<string?> CoupledUnitsAsync(Guid assetId, Guid site, DateTimeOffset now, CancellationToken ct)
    {
        var today = await R5Reads.LocalDateAsync(db, site, now, ct);
        var units = await db.Database.SqlQuery<Guid>($"""
            SELECT CASE WHEN c.asset_lo_id = {assetId} THEN c.asset_hi_id ELSE c.asset_lo_id END AS "Value" FROM app.asset_coupling c
            WHERE (c.asset_lo_id = {assetId} OR c.asset_hi_id = {assetId}) AND c.started_on <= {today} AND (c.ended_on IS NULL OR c.ended_on > {today})
            """).ToListAsync(ct);
        var text = string.Join(",", units);
        return text.Length is 0 or > 400 ? null : text;
    }

    private async Task<bool> CoupledOnAsync(Guid vehicle, Guid unit, DateOnly day, CancellationToken ct) =>
        await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM app.asset_coupling c
            WHERE ((c.asset_lo_id = {vehicle} AND c.asset_hi_id = {unit}) OR (c.asset_lo_id = {unit} AND c.asset_hi_id = {vehicle}))
              AND c.started_on <= {day} AND (c.ended_on IS NULL OR c.ended_on > {day})
            """).AnyAsync(ct);

    private Task<PackSettingReads.SettingValue> SettingAsync(Vehicle v, string key, CancellationToken ct) =>
        PackSettingReads.NowAsync(db, v.Type.PackCode!, v.Site, key, clock.UtcNow, ct, v.Content);

    private Task<PackSettingReads.SettingValue> SettingAsync(PackRecord row, RecordType type, string key, CancellationToken ct) =>
        PackSettingReads.NowAsync(db, type.PackCode!, row.SiteId, key, clock.UtcNow, ct);

    private string DefectNotice(Vehicle v) => NoticeCode(v, 0);

    private string LateAfterUseNotice(Vehicle v) => NoticeCode(v, 1);

    /// <summary>The pack's notification types in their file order (defect, late after use, small-fleet exception): the codes are pack data.</summary>
    private static string NoticeCode(Vehicle v, int index) =>
        (v.Content?["notification_types"] as JsonArray ?? []).OfType<JsonObject>().Select(n => (string?)n["code"]).ElementAtOrDefault(index) ?? string.Empty;

    private async Task<string> SlotMeaningAsync(RecordType type, int slotNo, CancellationToken ct, string? fallback = null) =>
        await db.Set<SignatureSlotRule>().AsNoTracking().Where(r => r.RecordTypeId == type.Id && r.SlotNo == slotNo && r.EffectiveTo == null).Select(r => r.MeaningCode)
            .FirstOrDefaultAsync(ct) ?? fallback ?? string.Empty;

    private async Task<(string Code, JsonObject Item)?> CertTypeOfAsync(OpenAssetHold hold, Guid site, CancellationToken ct)
    {
        var snapshot = await db.Set<Hold>().AsNoTracking().Where(h => h.Id == hold.Id).Select(h => h.ClearanceRuleSnapshot).SingleOrDefaultAsync(ct);
        var code = snapshot is { Length: > 0 } s && JsonNode.Parse(s) is JsonObject o ? (string?)o["certification_type_code"] : null;
        if (code is null) return null;
        var item = await PackSettingReads.CertificationTypeAsync(db, code, site, ct);
        return item is null ? null : (code, item);
    }

    /// <summary>The certifications of the holds of a report's defects (FLT-31 AC1: the start read shows them).</summary>
    private async Task<IReadOnlyList<DvirCertificationView>> CertificationsOfAsync(Guid recordId, CancellationToken ct)
    {
        var defectIds = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == recordId && e.EntryKind == DefectKind).Select(e => e.Id).ToListAsync(ct);
        if (defectIds.Count == 0) return [];
        var holdRows = await holds.OfSourcesAsync(defectIds, ct);
        var holdIds = holdRows.Select(h => h.Id).ToList();
        var certs = await db.Set<Certification>().AsNoTracking().Where(c => c.SubjectType == "hold" && holdIds.Contains(c.SubjectId)).OrderBy(c => c.CertifiedAt).ToListAsync(ct);
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => certs.Select(c => c.CertifierUserId).Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. certs.Select(c => new DvirCertificationView(c.Id, c.SubjectId, holdRows.FirstOrDefault(h => h.Id == c.SubjectId)?.SourceRefId, c.Outcome, c.CertifierUserId,
            names.GetValueOrDefault(c.CertifierUserId), c.CertifiedAt))];
    }

    private async Task<List<DvirDefectView>> DefectViewsAsync(PackRecord r, CancellationToken ct)
    {
        var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == r.Id && e.EntryKind == DefectKind).OrderBy(e => e.Seq).ToListAsync(ct);
        if (entries.Count == 0) return [];
        var holdRows = await holds.OfSourcesAsync([.. entries.Select(e => e.Id)], ct);
        var holdIds = holdRows.Select(h => h.Id).ToList();
        var certified = await db.Set<Certification>().AsNoTracking().Where(c => c.SubjectType == "hold" && holdIds.Contains(c.SubjectId) && c.Outcome != "not_certified")
            .Select(c => c.SubjectId).ToListAsync(ct);
        var orderIds = entries.Select(e => Guid.TryParse(Read(e).GetValueOrDefault("work_order_ref"), out var o) ? o : Guid.Empty).Where(o => o != Guid.Empty).ToList();
        var orderStates = (await orders.StatesAsync(orderIds, ct)).ToDictionary(o => o.Id);
        return [.. entries.Select(e =>
        {
            var f = Read(e);
            var hold = holdRows.FirstOrDefault(h => h.SourceRefId == e.Id);
            var awaiting = e.Status == DefectOpen && hold is not null && hold.State != "cleared" && certified.Contains(hold.Id);
            return new DvirDefectView(e.Id, f.GetValueOrDefault("group_code") ?? string.Empty, f.GetValueOrDefault("item"), f.GetValueOrDefault("description"),
                f.GetValueOrDefault("review_first") == "true", e.Status, Guid.TryParse(f.GetValueOrDefault("work_order_ref"), out var w) ? w : null,
                Guid.TryParse(f.GetValueOrDefault("unit_asset_id"), out var u) ? u : null, awaiting,
                w != Guid.Empty && orderStates.TryGetValue(w, out var os) ? os.Number : null, w != Guid.Empty && orderStates.TryGetValue(w, out var os2) ? os2.Status : null);
        })];
    }

    private async Task<DvirReportView> ReportViewAsync(PackRecord row, CancellationToken ct)
    {
        var name = row.AssetId is { } a ? await db.Set<Asset>().AsNoTracking().Where(x => x.Id == a).Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
        var reviews = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id && e.EntryKind == ReviewKind).OrderBy(e => e.Seq).ToListAsync(ct);
        var people = reviews.Select(e => e.ActorUserId).Append(row.CreatedBy).Distinct().ToList();
        var peopleNames = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var site = await db.Set<Site>().AsNoTracking().Where(s => s.Id == row.SiteId).Select(s => new { s.TimeZone }).SingleOrDefaultAsync(ct);
        var tag = row.AssetId is { } ta ? await db.Set<Asset>().AsNoTracking().Where(x => x.Id == ta).Select(x => x.Tag).SingleOrDefaultAsync(ct) : null;
        return new DvirReportView(row.Id, row.AssetId ?? Guid.Empty, name ?? string.Empty, row.Status, row.OccurredAt, row.CreatedAt, Field(row, "check_kind") ?? CheckNoDefect, row.LateEntry,
            Field(row, "source") ?? SourceDriver, await DefectViewsAsync(row, ct), await CertificationsOfAsync(row.Id, ct),
            [.. reviews.Select(e => new DvirReviewView(e.Id, e.ActorUserId, e.Status, e.RecordedAt ?? e.OccurredAt,
                [.. (Read(e).GetValueOrDefault("defect_entry_ids") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)],
                peopleNames.GetValueOrDefault(e.ActorUserId)))], row.SiteId, site?.TimeZone, tag, peopleNames.GetValueOrDefault(row.CreatedBy));
    }

    private async Task<Dictionary<Guid, string>> AssetNamesAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.OfType<Guid>().Distinct().ToList();
        return await db.Set<Asset>().AsNoTracking().Where(a => list.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
    }

    private static Dictionary<string, string?> Read(PackRecordEntry e) => PackRecordFields.Read(e.Fields);

    private static string? Field(PackRecord r, string code) => PackRecordFields.Read(r.Fields).GetValueOrDefault(code);

    private static IReadOnlyList<string> Strings(JsonNode? node) =>
        node is JsonArray a ? [.. a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>()] : [];

    private static JsonElement Str(string value) => JsonSerializer.SerializeToElement(value);

    private static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Bound(string s, int max) => s.Length > max ? s[..max] : s;

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// Run 13 R2 (FL11): the record a request becomes for one record type (keyed by the record type code of the pack's request_intake_targets);
/// <see cref="FleetDriverService"/> is the one implementation (the reported-by DVIR).
/// </summary>
public interface IPackRecordIntakeHandler
{
    string RecordTypeCode { get; }

    /// <summary>Run 13 Gate 4 (CS13-15, F1293): the route that creates records of the type (the generic POST /pack-records refuses them).</summary>
    string CreateRoute { get; }

    Task<Guid> CreateFromRequestAsync(RequestRecordIntakeRequest request, string status, CancellationToken ct);
}
