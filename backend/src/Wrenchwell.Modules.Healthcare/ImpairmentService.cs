using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Healthcare.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Healthcare;

/// <summary>
/// Run 13b R2 (HCF-19 to HCF-26, HCF-28, HCF-29; spec R2 4; HR5 to HR15, RC5, RC6): the fire protection impairment chain over the generic pack
/// record (hcf_impairment), its review-task clock (healthcare.impairment_limit, the ONE owner of the limit value), its entries (response,
/// restoration), the timed fire watch plan and the restoration sign-off. Every write is a person's (403 regulated_action_person_only otherwise,
/// audited in its own unit) and audited in its own transaction; a record outside the caller's sites, of another organization or of a pack that
/// is off answers the unknown-id 404. The limit is judged on the STORED instants, strictly more than, in exact seconds (RC5); display minutes
/// truncate. The product records and reminds; it never states that a response or a restoration is adequate.
/// </summary>
/// <remarks>Lifecycle (state table, spec 3.2): open --restoration--> restored --final signature (slot 1, repairer excluded)--> closed. A
/// response is an entry in open or restored (a second one supersedes the first). A closed record takes addenda only.</remarks>
public sealed class ImpairmentService(
    AppDbContext db, HealthcareAccess access, IAuditWriter audit, IClock clock, IKeyedPackRecords keyed, IReviewClockStarter clocks, ISubjectClocks subjectClocks,
    ITimedEntryPlans plans, IPackRecordRepairers repairers, IAccessEvaluator evaluator, IRefusalAudit refusals, RemoteSignContext remote)
{
    private const int ReasonMin = 10;
    private const int ReasonMax = 500;
    private const int RemoteReasonMin = 10;
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5); // the occurrence tolerance of the layout, a clock-skew allowance (not a rule)

    // ------------------------------------------------------------------------------------------------ open

    public async Task<ImpairmentView> OpenAsync(OpenImpairment req, CancellationToken ct = default) => await OpenCoreAsync(req, null, null, ct);

    internal async Task<ImpairmentView> OpenCoreAsync(OpenImpairment req, string? promptSource, string? sourceRefOverride, CancellationToken ct) =>
        (await OpenWithFlagAsync(req, promptSource, sourceRefOverride, ct)).View;

    /// <summary>The open, with whether this call created the record (a double tap answers the same record, created false).</summary>
    internal async Task<(ImpairmentView View, bool Created)> OpenWithFlagAsync(OpenImpairment req, string? promptSource, string? sourceRefOverride, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (req.SystemAssetId is null && req.AssetId is not null) req = req with { SystemAssetId = req.AssetId }; // the generic name of the system asset
        await access.EnsurePersonAsync("impairment.open", req.SiteId ?? Guid.Empty, ct);
        if (req.SiteId is not { } siteId) throw new ValidationException("siteId", "Choose the site of the impairment.");
        await access.EnsureVisibleAsync(siteId, ct);
        await access.EnsureVerbAsync(Actions.Create, siteId, ct);
        RefuseDerived(req.Fields);
        if (req.LocationNodeId is not { } location) throw new ValidationException("locationNodeId", "Choose the building or the portion affected.");
        if (!await access.InSiteAsync(location, siteId, ct)) throw new ValidationException("locationNodeId", "Choose a location of this site.");
        string? systemLabel = Clean(req.SystemLabel);
        if (req.SystemAssetId is { } systemAsset)
        {
            var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == systemAsset, ct) ?? throw new NotFoundException("Asset");
            if (!await access.InSiteAsync(asset.LocationId, siteId, ct)) throw new ValidationException("systemAssetId", "Choose a system asset of this site.");
            if (!await LifeSafetySystemAsync(systemAsset, ct))
                throw new CodedException(422, HcfR2Errors.NotLifeSafetySystem, "The system must be an asset of a life-safety class or carry the life-safety flag.",
                    new Dictionary<string, object?> { ["field"] = "systemAssetId" });
        }
        else if (systemLabel is null) throw new ValidationException("system_label", "Name the system when it is not an asset.");

        var reason = Clean(req.Reason);
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax) throw new ValidationException("reason", $"Say why the system is shut down, in {ReasonMin} to {ReasonMax} characters.");
        if (req.StartAt is not { } startAt) throw new ValidationException("startAt", "Enter when the system was shut down.");
        var now = clock.UtcNow;
        EnsureCaptured(req.ClientCapturedAt, now);
        // review fix (FX2-A): the shutdown instant is the person's entered time: never in the future (clock-skew tolerance), and a back-dated
        // entry beyond the late margin needs its reason (the same rule as the response and the restoration)
        if (startAt.ToUniversalTime() > now + FutureTolerance) throw new ValidationException("startAt", "The shutdown time is in the future.");
        var lateReason = await LateAsync(siteId, startAt.ToUniversalTime(), now, req.LateReason, ct);
        var limit = await LimitHoursAsync(ct);
        var zone = await access.ZoneAsync(siteId, ct);
        var (internalHours, internalReason, internalRow) = await InternalLimitAsync(siteId, zone, now, ct);
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["start_at"] = Iso(startAt), ["late_reason"] = lateReason, ["reason"] = reason, ["system_label"] = systemLabel,
            ["limit_hours_applied"] = limit.ToString(CultureInfo.InvariantCulture), ["internal_limit_hours"] = internalHours?.ToString(CultureInfo.InvariantCulture),
            ["internal_limit_reason"] = internalReason, ["internal_limit_setting_id"] = internalRow?.ToString("D"), ["prompt_source"] = promptSource,
            ["client_captured_at"] = req.ClientCapturedAt is { } cap ? Iso(cap) : null,
        };
        var key = sourceRefOverride ?? Clean(req.ClientRecordKey) ?? "impairment:" + Ids.New().ToString("N"); // spec 4.1: the client key itself, else unkeyed
        var title = "Impairment: " + (systemLabel ?? await AssetLabelAsync(req.SystemAssetId!.Value, ct));
        var made = await keyed.GetOrCreateAsync(new KeyedPackRecordRequest(HcfR2Codes.Impairment, siteId, req.SystemAssetId, Trim(title, 200), fields, key)
            { LocationNodeId = location }, ct);
        if (made.Created)
        {
            // the limit clock from the person's entered instant (a start in the past starts breached, as the Fleet rule); one per record (start key)
            var startLocal = SiteDateMath.ToSiteLocalDate(startAt, zone);
            await clocks.StartAsync(new ReviewClockStart(HcfR2Codes.LimitClock, "pack_record", made.Id, siteId, startAt.ToUniversalTime(), startLocal, zone, $"hcf_impairment:{made.Id:D}"), ct);
            await audit.WriteAsync(new AuditEntry(HcfR2Events.Opened, "pack_record", made.Id, null,
                new { record_type = HcfR2Codes.Impairment, site_id = siteId, location_node_id = location, system_asset_id = req.SystemAssetId, start_at = startAt, limit_hours = limit,
                      internal_limit_hours = internalHours, prompt_source = promptSource, client_captured_at = req.ClientCapturedAt }, null, SiteId: siteId), ct);
        }

        return (await GetAsync(made.Id, ct), made.Created);
    }

    // ------------------------------------------------------------------------------------------------ read

    public async Task<ImpairmentView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        await access.EnsureReadableAsync(row.SiteId, ct);
        return await ViewAsync(row, ct);
    }

    public async Task<ImpairmentElapsedView> ElapsedAsync(Guid id, CancellationToken ct = default)
    {
        var v = await GetAsync(id, ct);
        return new ImpairmentElapsedView(v.Id, v.ElapsedSeconds, v.ElapsedMinutes, v.OverLimit, v.LimitHours, v.RestoredAt is null);
    }

    internal async Task<ImpairmentView> ViewAsync(PackRecord row, CancellationToken ct)
    {
        var f = await PackRecordVehicles.EffectiveFieldsAsync(db, row.Id, row.Fields, ct);
        var start = Instant(f.GetValueOrDefault("start_at")) ?? row.OccurredAt ?? row.CreatedAt;
        var restored = Instant(f.GetValueOrDefault("restored_at"));
        var limit = Int(f.GetValueOrDefault("limit_hours_applied")) ?? await LimitHoursAsync(ct);
        var now = clock.UtcNow;
        var e = WithStoredOverLimit(ImpairmentElapsedMath.Compute(start, restored, now, limit), f);
        var internalHours = Int(f.GetValueOrDefault("internal_limit_hours"));
        var internalPassed = internalHours is { } ih && e.ElapsedSeconds > (long)ih * 3600;
        var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(x => x.PackRecordId == row.Id).OrderBy(x => x.Seq).ToListAsync(ct);
        var response = entries.LastOrDefault(x => x.EntryKind == HcfR2Codes.EntryResponse && x.Status == "recorded");
        var responseValue = response is null ? (restored is not null && !e.OverLimit ? HcfR2Codes.DerivedNotRequired : null)
            : Json(response.Fields).GetValueOrDefault("choice");
        var noResponse = e.OverLimit && response is null;
        var plan = await db.Set<TimedEntryPlan>().AsNoTracking().Where(p => p.ParentKind == "pack_record" && p.ParentId == row.Id && p.PlanKey == HcfR2Codes.FireWatchPlanKey)
            .OrderByDescending(p => p.StartedAt).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        var clockRow = await (from t in db.Set<ReviewTask>().AsNoTracking()
                              join c in db.Set<WorkOrderClock>().AsNoTracking() on t.Id equals c.SubjectId
                              where t.SubjectKind == "pack_record" && t.SubjectId == row.Id
                              select new { c.Id, c.DeadlineStatus }).FirstOrDefaultAsync(ct);
        return new ImpairmentView(row.Id, row.Title, row.Status, row.SiteId, row.LocationNodeId, row.AssetId, f, start, restored, e.ElapsedSeconds, e.ElapsedMinutes, e.OverLimit,
            limit, internalHours, internalPassed, responseValue, noResponse, row.LateEntry, row.LateReason, row.CreatedAt,
            [.. entries.Select(x => new ImpairmentEntryView(x.Id, x.EntryKind, x.Status, x.OccurredAt, x.ActorUserId, Json(x.Fields), x.RefEntryId))],
            plan, clockRow?.Id, clockRow?.DeadlineStatus, NotDeliveredOffline(start, limit, row.CreatedAt), row.RecordVersion)
        {
            EarlyWarningSet = await SettingNamedAsync(row.SiteId, "healthcare.warn_lead_hours", ct), WarningRolesNamed = await SettingNamedAsync(row.SiteId, "healthcare.warn_roles", ct),
            EscalationRolesNamed = await SettingNamedAsync(row.SiteId, "healthcare.escalation_roles", ct),
        };
    }

    /// <summary>HR15 (HCF-29): the breach instant that fell between the entered start and the record's server recording (the clock did not exist then).</summary>
    private static List<string> NotDeliveredOffline(DateTimeOffset start, int limitHours, DateTimeOffset recordedAt)
    {
        var list = new List<string>();
        if (start.AddHours(limitHours) < recordedAt) list.Add("limit_passed_before_recorded");
        return list;
    }

    // ------------------------------------------------------------------------------------------------ response (HCF-22)

    public async Task<ImpairmentView> RespondAsync(Guid id, RecordImpairmentResponse req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("impairment.response", id, ct);
        var row = await WritableAsync(id, ct);
        if (row.Status is not (HcfR2Codes.StatusOpen or HcfR2Codes.StatusRestored)) throw WrongStatus("A response is recorded on an open or restored impairment.");
        RefuseDerived(req.Fields);
        var choice = Clean(req.Choice);
        if (choice is null || !HcfR2Codes.Choices.Contains(choice))
            throw new ValidationException("choice", "Choose Building or portion evacuated, or Fire watch established.");
        if (req.DecidedBy is not { } decidedBy || !await ActiveUserAsync(decidedBy, ct)) throw new ValidationException("decided_by", "Name the person who decided.");
        if (req.CarriedOutBy is not { } carriedBy || !await ActiveUserAsync(carriedBy, ct)) throw new ValidationException("carried_out_by", "Name the person who carried it out.");
        var now = clock.UtcNow;
        EnsureCaptured(req.ClientCapturedAt, now);
        var at = (req.OccurredAt ?? now).ToUniversalTime();
        var fields = await FieldsAsync(row, ct);
        EnsureOccurred(at, now, fields);
        var late = await LateAsync(row.SiteId, at, now, req.LateReason, ct);
        row = await LockedAsync(row.Id, r => r.Status is HcfR2Codes.StatusOpen or HcfR2Codes.StatusRestored, "A response is recorded on an open or restored impairment.", ct); // F1
        var previous = await db.Set<PackRecordEntry>().AsNoTracking()
            .Where(e => e.PackRecordId == row.Id && e.EntryKind == HcfR2Codes.EntryResponse && e.Status == "recorded").OrderByDescending(e => e.Seq).FirstOrDefaultAsync(ct);
        // HCF-22-AC4: a correction supersedes, never edits: it names the response it replaces (when sent, it must be the current one) and says why
        var correction = Clean(req.Reason);
        if (req.RefEntryId is { } refId && (previous is null || previous.Id != refId))
            throw new CodedException(409, HcfR2Errors.WrongStatus, "That response is not the current one: reload and correct the current response.");
        // final-head review F2 (HCF-22-AC4): a second response always names the response it replaces and says why
        if (previous is not null && req.RefEntryId is null)
            throw new ValidationException("refEntryId", "A response is already recorded: name the response you are correcting and say why.");
        if (previous is not null && (correction is null || correction.Length < 3 || correction.Length > ReasonMax))
            throw new ValidationException("reason", $"Say why the response is corrected, in 3 to {ReasonMax} characters.");
        var entryId = await keyed.AddEntryAsync(row.Id, HcfR2Codes.EntryResponse, "recorded", new Dictionary<string, string?>
        {
            ["choice"] = choice, ["decided_by"] = decidedBy.ToString("D"), ["carried_out_by"] = carriedBy.ToString("D"), ["late_reason"] = late,
            ["client_captured_at"] = req.ClientCapturedAt is { } cap ? Iso(cap) : null, ["late_entry"] = late is null ? "false" : "true",
        }, at, previous?.Id, ct);
        if (previous is not null)
        {
            await keyed.SetEntryStatusAsync(row.Id, previous.Id, "superseded", correction ?? "Superseded by a later response.", ct);
            await audit.WriteAsync(new AuditEntry(HcfR2Events.ResponseSuperseded, "pack_record", row.Id, new { entry_id = previous.Id }, new { entry_id = entryId }, null, SiteId: row.SiteId), ct);
        }

        await keyed.SetFieldAsync(row.Id, "response_value", choice, "The recorded response (derived).", ct);
        await audit.WriteAsync(new AuditEntry(HcfR2Events.ResponseRecorded, "pack_record", row.Id, null,
            new { entry_id = entryId, choice, decided_by = decidedBy, carried_out_by = carriedBy, occurred_at = at }, null, SiteId: row.SiteId), ct);
        // HR11 (HCF-23): a fire watch starts its timed plan in the same request when the licensee set an interval; never an invented interval
        if (choice == HcfR2Codes.ChoiceFireWatch && await IntervalAsync(row.SiteId, ct) is { } interval && await RunningPlanAsync(row.Id, ct) is null)
            await StartPlanAsync(row, at, interval, carriedBy, ct);
        if (choice == HcfR2Codes.ChoiceEvacuated && await RunningPlanAsync(row.Id, ct) is { } running) await EndPlanAsync(row, running, "evacuated", ct); // the end reason code
        return await GetAsync(row.Id, ct);
    }

    // ------------------------------------------------------------------------------------------------ restoration (HCF-24, HCF-25)

    public async Task<ImpairmentView> RestoreAsync(Guid id, RecordImpairmentRestoration req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("impairment.restoration", id, ct);
        var row = await WritableAsync(id, ct);
        var now = clock.UtcNow;
        EnsureCaptured(req.ClientCapturedAt, now);
        RefuseDerived(req.Fields);
        if ((req.RestoredAt ?? req.OccurredAt) is not { } restoredAt) throw new ValidationException("restoredAt", "Enter when the system was restored.");
        var at = restoredAt.ToUniversalTime();
        await LockAsync(row.Id, ct);
        row = await RowAsync(id, ct); // the winner of two restorations at once is read after the lock
        var existing = await db.Set<PackRecordEntry>().AsNoTracking()
            .Where(e => e.PackRecordId == row.Id && e.EntryKind == HcfR2Codes.EntryRestoration && e.Status == "recorded").Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        if (existing is { } winner)
            throw new CodedException(409, HcfR2Errors.RestorationExists, "A restoration is already recorded on this impairment.", new Dictionary<string, object?> { ["entryId"] = winner });
        if (row.Status != HcfR2Codes.StatusOpen) throw WrongStatus("Only an open impairment is restored.");
        var fields = await FieldsAsync(row, ct);
        EnsureOccurred(at, now, fields);
        var late = await LateAsync(row.SiteId, at, now, req.LateReason, ct);
        var entryId = await keyed.AddEntryAsync(row.Id, HcfR2Codes.EntryRestoration, "recorded", new Dictionary<string, string?>
        {
            ["test_note"] = Clean(req.TestNote), ["late_reason"] = late, ["late_entry"] = late is null ? "false" : "true",
            ["client_captured_at"] = req.ClientCapturedAt is { } cap ? Iso(cap) : null,
        }, at, null, ct);
        var start = Instant(fields.GetValueOrDefault("start_at"))!.Value;
        var limit = Int(fields.GetValueOrDefault("limit_hours_applied")) ?? await LimitHoursAsync(ct);
        var e = ImpairmentElapsedMath.Compute(start, at, at, limit);
        // Gate 4 fix (CSE-6, RS): a limit clock already BREACHED (the sweep passed the limit before this entry was made) stays breached: a
        // back-dated restoration never turns it into satisfied on time, and the record reads over the limit (the breach stands; a person decides
        // the review task, F1564)
        var clockId = await ClockIdAsync(row.Id, ct);
        var breached = clockId is { } cid && await db.Set<WorkOrderClock>().AsNoTracking().AnyAsync(c => c.Id == cid && c.DeadlineStatus == DeadlineStatuses.Breached, ct);
        if (breached) e = e with { OverLimit = true };
        var internalHours = Int(fields.GetValueOrDefault("internal_limit_hours"));
        await keyed.SetFieldAsync(row.Id, "restored_at", Iso(at), "The restoration entry (derived).", ct);
        await keyed.SetFieldAsync(row.Id, "elapsed_seconds", e.ElapsedSeconds.ToString(CultureInfo.InvariantCulture), "Elapsed from the stored instants (impairment_elapsed v1).", ct);
        await keyed.SetFieldAsync(row.Id, "over_limit", e.OverLimit ? "true" : "false", "More than the limit, judged on the stored instants (derived).", ct);
        await keyed.SetFieldAsync(row.Id, "limit_passed_no_response", e.OverLimit && !await HasResponseAsync(row.Id, ct) ? "true" : "false", "Derived at restoration.", ct);
        if (internalHours is { } ih)
            await keyed.SetFieldAsync(row.Id, "internal_limit_passed", e.ElapsedSeconds > (long)ih * 3600 ? "true" : "false", "Derived at restoration.", ct);
        await keyed.SetStatusAsync(row.Id, HcfR2Codes.StatusRestored, "Restoration recorded.", ct);
        // the clock is satisfied only by a restoration within the limit (judged on the stored instants); one over the limit is left to breach
        // at the sweep (its breach and escalation stand: the limit was passed)
        if (!e.OverLimit && clockId is { } satisfyId)
            await subjectClocks.SatisfyAtAsync(satisfyId, "completed", "The system was restored within the limit.", at, ct); // D1: at the entered instant
        if (await RunningPlanAsync(row.Id, ct) is { } plan) await EndPlanAsync(row, plan, "restored", ct); // the end reason code (HCF-23-AC4)
        await audit.WriteAsync(new AuditEntry(HcfR2Events.RestorationRecorded, "pack_record", row.Id, null,
            new { entry_id = entryId, restored_at = at, elapsed_seconds = e.ElapsedSeconds, over_limit = e.OverLimit, limit_hours = limit }, null, SiteId: row.SiteId), ct);
        return await GetAsync(row.Id, ct);
    }

    // ------------------------------------------------------------------------------------------------ remote sign-off (HCF-24-AC3, RC6)

    /// <summary>
    /// The checks of the on-call remote path BEFORE the slot signature (the caller then signs slot 1 through the generic signing service):
    /// a person with healthcare.verify_remote at the site; never the repairer (403 separation_of_duties, audited); refused 409
    /// verifier_available when another eligible signer exists (an active holder of healthcare.sign at the site who is not a repairer); a
    /// method of the remote method list, a reason, and an instant between the restoration and now.
    /// </summary>
    public async Task<int> PrepareRemoteSignAsync(Guid id, RemoteImpairmentSign req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("impairment.sign_remote", id, ct);
        var row = await RowAsync(id, ct);
        await access.EnsureVisibleAsync(row.SiteId, ct);
        await access.EnsureVerbAsync(Actions.VerifyRemote, row.SiteId, ct);
        if (row.Status != HcfR2Codes.StatusRestored) throw WrongStatus("The sign-off follows the restoration.");
        if (await repairers.IsRepairerAsync(row.Id, access.ActorId, ct))
        {
            await refusals.WriteAsync(new AuditEntry(HcfR2Events.SignRefused, "pack_record", row.Id, null, new { path = "remote", code = HcfR2Errors.SeparationOfDuties }, null, SiteId: row.SiteId), ct); // own unit (D2)
            throw new CodedException(403, HcfR2Errors.SeparationOfDuties, "The person who did the repair cannot verify the restoration, remotely or not.");
        }

        var method = Clean(req.Method);
        if (method is null || !await RemoteMethodAsync(method, ct)) throw new ValidationException("method", "Choose how the remote verification was done.");
        var reason = Clean(req.Reason);
        if (reason is null || reason.Length < RemoteReasonMin || reason.Length > ReasonMax) throw new ValidationException("reason", $"Say why it is verified remotely, in {RemoteReasonMin} to {ReasonMax} characters.");
        var restoredAt = Instant((await FieldsAsync(row, ct)).GetValueOrDefault("restored_at"));
        var now = clock.UtcNow;
        if (req.At is not { } at || (restoredAt is { } r && at < r) || at > now + FutureTolerance)
            throw new ValidationException("at", "Enter when it was verified: after the restoration and not in the future.");
        if (await OtherEligibleSignerAsync(row, ct))
        {
            await refusals.WriteAsync(new AuditEntry(HcfR2Events.SignRefused, "pack_record", row.Id, null, new { path = "remote", code = HcfR2Errors.VerifierAvailable }, null, SiteId: row.SiteId), ct); // own unit (D2)
            throw new CodedException(409, HcfR2Errors.VerifierAvailable, "Another person at the site can sign the verification in person; the remote path is for a shift with no one else.");
        }

        return row.RecordVersion;
    }

    /// <summary>D3: the remote path marks this request before the slot signature; the final-sign rules write restoration_signed with the mode.</summary>
    public void MarkRemote(RemoteImpairmentSign req)
    {
        ArgumentNullException.ThrowIfNull(req);
        remote.Method = Clean(req.Method);
        remote.Reason = Clean(req.Reason);
        remote.At = req.At;
    }

    /// <summary>The PD3 remote method list of the work order verification (one list, reused): an active value by code, label or id.</summary>
    private async Task<bool> RemoteMethodAsync(string method, CancellationToken ct)
    {
        var values = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                            join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                            where l.NameNormalized == "remote verification method" && v.Active
                            select new { v.Id, v.Code, v.Label }).ToListAsync(ct);
        return values.Any(v => string.Equals(v.Code, method, StringComparison.OrdinalIgnoreCase) || string.Equals(v.Label, method, StringComparison.OrdinalIgnoreCase)
                               || v.Id.ToString() == method);
    }

    private async Task<bool> OtherEligibleSignerAsync(PackRecord row, CancellationToken ct)
    {
        var now = clock.UtcNow;
        // review fix (FX2 nit): only people with a role assignment in force are evaluated (not every active user)
        var candidates = await (from u in db.Set<AppUser>().AsNoTracking()
                                where u.Status == "active" && u.Id != SystemActor.Id && u.Id != access.ActorId
                                      && db.Set<RoleAssignment>().Any(ra => ra.UserId == u.Id && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now))
                                select u.Id).ToListAsync(ct);
        foreach (var user in candidates)
        {
            if (!await UserHasAsync(user, Actions.Sign, row.SiteId, ct)) continue;
            if (!await repairers.IsRepairerAsync(row.Id, user, ct)) return true;
        }

        return false;
    }

    // ------------------------------------------------------------------------------------------------ fire watch (HCF-23, F1511)

    public async Task<TimedPlanView> StartFireWatchAsync(Guid id, CancellationToken ct = default)
    {
        await access.EnsurePersonAsync("impairment.fire_watch", id, ct);
        var row = await WritableAsync(id, ct);
        row = await LockedAsync(row.Id, r => r.Status == HcfR2Codes.StatusOpen, "A fire watch runs on an open impairment.", ct); // F1
        if (await IntervalAsync(row.SiteId, ct) is not { } interval)
            throw new CodedException(422, HcfR2Errors.NoInterval, "No fire watch reminder interval is set by your organization; record the log as free entries.");
        // HCF-23 O3: one running plan at a time; renew ends it and starts the next
        if (await RunningPlanAsync(row.Id, ct) is { } running)
            throw new CodedException(409, HcfR2Errors.WrongStatus, "A fire watch is already running on this impairment: renew it or end it.",
                new Dictionary<string, object?> { ["planId"] = running });
        return await StartPlanAsync(row, clock.UtcNow, interval, access.ActorId, ct);
    }

    public async Task<TimedEntryView> FireWatchEntryAsync(Guid id, FireWatchEntryRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("impairment.fire_watch_entry", id, ct);
        var row = await WritableAsync(id, ct);
        EnsureCaptured(req.ClientCapturedAt, clock.UtcNow);
        row = await SealedLockedAsync(row.Id, ct); // F1: sealed after the lock is refused; the running plan below is the status check
        var plan = await RunningPlanAsync(row.Id, ct) ?? throw new CodedException(409, "timed_plan_not_running", "No fire watch plan is running on this impairment.");
        var entry = await plans.RecordAsync("pack_record", row.Id, plan, new RecordTimedEntryRequest(req.SlotNo, req.OccurredAt, req.Note, req.Area), ct);
        await audit.WriteAsync(new AuditEntry(HcfR2Events.FireWatchEntry, "pack_record", row.Id, null, new { plan_id = plan, entry_id = entry.Id, slot_no = entry.SlotNo, area = Clean(req.Area) },
            null, SiteId: row.SiteId), ct);
        return entry;
    }

    public async Task<TimedEntryView> FireWatchAddendumAsync(Guid id, FireWatchAddendumRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("impairment.fire_watch_addendum", id, ct);
        var row = await RowAsync(id, ct);
        await access.EnsureReadableAsync(row.SiteId, ct);
        await access.EnsureVerbAsync(Actions.Create, row.SiteId, ct);
        var plan = await db.Set<TimedEntryPlan>().AsNoTracking().Where(p => p.ParentKind == "pack_record" && p.ParentId == row.Id && p.PlanKey == HcfR2Codes.FireWatchPlanKey)
            .OrderByDescending(p => p.StartedAt).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Plan");
        var addendum = new AddTimedAddendum(req.SlotNo, req.OccurredAt, req.Note, req.Reason);
        // HCF-23-AC2: the record layout says whether an entry takes an addendum while the impairment is open (addenda_while_open, pack data)
        return await AddendaWhileOpenAsync(row, ct)
            ? await plans.AddendumWhileOpenAsync("pack_record", row.Id, plan, addendum, ct)
            : await plans.AddendumAsync("pack_record", row.Id, plan, addendum, ct);
    }

    private async Task<bool> AddendaWhileOpenAsync(PackRecord row, CancellationToken ct)
    {
        var layouts = await db.Set<RecordType>().AsNoTracking().Where(t => t.Id == row.RecordTypeId).Select(t => t.Layouts).SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(layouts) || JsonNode.Parse(layouts) is not JsonArray all) return false;
        var layout = all.OfType<JsonObject>().FirstOrDefault(x => (int?)x["layout_version"] == row.LayoutVersion);
        return layout?["addenda_while_open"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    }

    public async Task<TimedPlanView> EndFireWatchAsync(Guid id, FireWatchEndRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("impairment.fire_watch_end", id, ct);
        var row = await WritableAsync(id, ct);
        row = await SealedLockedAsync(row.Id, ct); // F1: the running plan below is the status check
        var plan = await RunningPlanAsync(row.Id, ct) ?? throw new CodedException(409, "timed_plan_not_running", "No fire watch plan is running on this impairment.");
        return await EndPlanAsync(row, plan, Clean(req.Reason) ?? "Ended by a person.", ct);
    }

    /// <summary>F1511: a fire watch longer than the plan's slots: the running plan ends and a new one starts now with the interval in force (both audited).</summary>
    public async Task<TimedPlanView> RenewFireWatchAsync(Guid id, CancellationToken ct = default)
    {
        await access.EnsurePersonAsync("impairment.fire_watch_renew", id, ct);
        var row = await WritableAsync(id, ct);
        if (row.Status != HcfR2Codes.StatusOpen) throw WrongStatus("A fire watch runs on an open impairment.");
        var interval = await IntervalAsync(row.SiteId, ct) ?? throw new CodedException(422, HcfR2Errors.NoInterval, "No fire watch reminder interval is set by your organization.");
        if (await RunningPlanAsync(row.Id, ct) is { } running) await EndPlanAsync(row, running, "renewed", ct); // the end reason code
        return await StartPlanAsync(row, clock.UtcNow, interval, access.ActorId, ct);
    }

    private async Task<TimedPlanView> StartPlanAsync(PackRecord row, DateTimeOffset startedAt, int interval, Guid remind, CancellationToken ct)
    {
        var plan = await plans.StartAsync("pack_record", row.Id, new StartTimedPlan(HcfR2Codes.FireWatchPlanKey, startedAt, interval, TimedEntryPlanLimits.SlotsMax, 0, remind), ct);
        await audit.WriteAsync(new AuditEntry(HcfR2Events.FireWatchStarted, "pack_record", row.Id, null, new { plan_id = plan.Id, interval_minutes = interval, started_at = startedAt }, null,
            SiteId: row.SiteId), ct);
        return plan;
    }

    private async Task<TimedPlanView> EndPlanAsync(PackRecord row, Guid plan, string reason, CancellationToken ct)
    {
        var ended = await plans.EndAsync("pack_record", row.Id, plan, new EndTimedPlan(reason), ct);
        await audit.WriteAsync(new AuditEntry(HcfR2Events.FireWatchEnded, "pack_record", row.Id, null, new { plan_id = plan }, reason, SiteId: row.SiteId), ct);
        return ended;
    }

    private Task<Guid?> RunningPlanAsync(Guid recordId, CancellationToken ct) =>
        db.Set<TimedEntryPlan>().AsNoTracking().Where(p => p.ParentKind == "pack_record" && p.ParentId == recordId && p.PlanKey == HcfR2Codes.FireWatchPlanKey && p.State == "running")
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);

    // ------------------------------------------------------------------------------------------------ support

    private async Task<PackRecord> RowAsync(Guid id, CancellationToken ct) =>
        await (from r in db.Set<PackRecord>().AsNoTracking()
               join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
               where r.Id == id && t.Code == HcfR2Codes.Impairment
               select r).SingleOrDefaultAsync(ct) ?? throw new NotFoundException(HealthcareAccess.Entity);

    /// <summary>A record the caller may write: visible, the pack on at its site, healthcare.create there, not closed.</summary>
    private async Task<PackRecord> WritableAsync(Guid id, CancellationToken ct)
    {
        var row = await RowAsync(id, ct);
        await access.EnsureVisibleAsync(row.SiteId, ct);
        await access.EnsureVerbAsync(Actions.Create, row.SiteId, ct);
        if (row.ClosedAt is not null) throw new CodedException(409, "record_sealed", "This impairment is closed: add an addendum instead.");
        return row;
    }

    /// <summary>
    /// Final-head review F1 (a compliance seal): the record LOCKED, then re-read and its seal and status checked again, so a write racing a
    /// close (or a restoration) never lands on a sealed record (the RestoreAsync pattern).
    /// </summary>
    private async Task<PackRecord> LockedAsync(Guid id, Func<PackRecord, bool> statusOk, string statusMessage, CancellationToken ct)
    {
        var row = await SealedLockedAsync(id, ct);
        if (!statusOk(row)) throw WrongStatus(statusMessage);
        return row;
    }

    /// <summary>The seal only (FX5 review nit): the record locked and re-read, refused when closed; the caller's own check follows the lock.</summary>
    private async Task<PackRecord> SealedLockedAsync(Guid id, CancellationToken ct)
    {
        await LockAsync(id, ct);
        var row = await RowAsync(id, ct);
        if (row.ClosedAt is not null) throw new CodedException(409, "record_sealed", "This impairment is closed: add an addendum instead.");
        return row;
    }

    private async Task<Dictionary<string, string?>> FieldsAsync(PackRecord row, CancellationToken ct) => await PackRecordVehicles.EffectiveFieldsAsync(db, row.Id, row.Fields, ct);

    private Task LockAsync(Guid id, CancellationToken ct) => db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {id} FOR UPDATE", ct);

    private Task<bool> HasResponseAsync(Guid recordId, CancellationToken ct) =>
        db.Set<PackRecordEntry>().AsNoTracking().AnyAsync(e => e.PackRecordId == recordId && e.EntryKind == HcfR2Codes.EntryResponse && e.Status == "recorded", ct);

    private async Task<Guid?> ClockIdAsync(Guid recordId, CancellationToken ct) =>
        await (from t in db.Set<ReviewTask>().AsNoTracking()
               join c in db.Set<WorkOrderClock>().AsNoTracking() on t.Id equals c.SubjectId
               where t.SubjectKind == "pack_record" && t.SubjectId == recordId
               select (Guid?)c.Id).FirstOrDefaultAsync(ct);

    /// <summary>HR6 (one owner): the value of the organization's materialized limit clock template version in force (the pack provisioned it).</summary>
    private async Task<int> LimitHoursAsync(CancellationToken ct)
    {
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == access.PackCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        var length = await (from t in db.Set<ClockTemplate>().AsNoTracking()
                            join v in db.Set<ClockTemplateVersion>().AsNoTracking() on t.Id equals v.TemplateId
                            where t.Code == HcfR2Codes.LimitClock && t.PackId == packId && v.Version == t.CurrentVersion
                            select (int?)v.Length).FirstOrDefaultAsync(ct);
        return length ?? throw new CodedException(409, "limit_clock_missing", "The pack's impairment limit clock is not provisioned for your organization.");
    }

    /// <summary>HR7: the protected internal limit in force (approved by a second administrator) with its reason and row, snapshotted on the record.</summary>
    private async Task<(int? Hours, string? Reason, Guid? Row)> InternalLimitAsync(Guid siteId, string zone, DateTimeOffset now, CancellationToken ct)
    {
        var value = await PackSettingReads.ResolveAsync(db, access.PackCode, siteId, HcfR2Codes.SettingInternalLimit, SiteDateMath.ToSiteLocalDate(now, zone), ct);
        var text = value.Text ?? value.Int?.ToString(CultureInfo.InvariantCulture);
        if (!int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var hours) || hours <= 0) return (null, null, null);
        string? reason = null;
        if (value.RowId is { } row) reason = await db.Set<PackSiteSetting>().AsNoTracking().Where(s => s.Id == row).Select(s => s.Reason).SingleOrDefaultAsync(ct);
        return (hours, reason, value.RowId);
    }

    /// <summary>Whether a list setting names anything at the site today (a fact for the clock panel; nothing is invented when it is empty).</summary>
    private async Task<bool> SettingNamedAsync(Guid siteId, string key, CancellationToken ct)
    {
        var zone = await access.ZoneAsync(siteId, ct);
        var value = (await PackSettingReads.ResolveAsync(db, access.PackCode, siteId, key, SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone), ct)).Value;
        return value is JsonArray a ? a.Count > 0 : value is JsonValue v && v.TryGetValue<string>(out var t) && !string.IsNullOrWhiteSpace(t);
    }

    private async Task<int?> IntervalAsync(Guid siteId, CancellationToken ct)
    {
        var zone = await access.ZoneAsync(siteId, ct);
        var value = await PackSettingReads.ResolveAsync(db, access.PackCode, siteId, HcfR2Codes.SettingFireWatchInterval, SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone), ct);
        var text = value.Text ?? value.Int?.ToString(CultureInfo.InvariantCulture);
        return int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var m) && m is >= TimedEntryPlanLimits.IntervalMin and <= TimedEntryPlanLimits.IntervalMax ? m : null;
    }

    private const int LateReasonMin = 3;

    /// <summary>
    /// Gate 4 fix (CSE-6): the over-limit figure on every read is the one computed from the stored instants, OR the stored over_limit when it is
    /// true (set at restoration when the limit clock had already breached), so a back-dated restoration never reads as within the limit.
    /// </summary>
    internal static ImpairmentElapsedMath.Elapsed WithStoredOverLimit(ImpairmentElapsedMath.Elapsed e, IReadOnlyDictionary<string, string?> fields) =>
        !e.OverLimit && fields.GetValueOrDefault("over_limit") == "true" ? e with { OverLimit = true } : e;

    /// <summary>An entry made later than the late margin after its occurred-at needs a reason (422 late_reason_required); returns the reason.</summary>
    private async Task<string?> LateAsync(Guid siteId, DateTimeOffset occurredAt, DateTimeOffset now, string? lateReason, CancellationToken ct)
    {
        var zone = await access.ZoneAsync(siteId, ct);
        var margin = (await PackSettingReads.ResolveAsync(db, access.PackCode, siteId, HcfR2Codes.SettingLateMargin, SiteDateMath.ToSiteLocalDate(now, zone), ct)).Int ?? 0;
        // Gate 4 fix (CSE-13): the margin is the pack setting (default 60 in the pack, data); an unresolved setting fails closed (margin 0: a reason
        // is needed), never a code literal; a reason is at least LateReasonMin characters
        var reason = Clean(lateReason);
        var isLate = now - occurredAt > TimeSpan.FromMinutes(margin);
        if (isLate && reason is not null && reason.Length < LateReasonMin)
            throw new CodedException(422, HcfR2Errors.LateReasonRequired, $"Say why in at least {LateReasonMin} characters.", new Dictionary<string, object?> { ["field"] = "lateReason" });
        if (!isLate) return null; // review fix (G4 r2): an entry on time stores no late reason
        if (reason is null)
            throw new CodedException(422, HcfR2Errors.LateReasonRequired, "This is entered late: say why.", new Dictionary<string, object?> { ["field"] = "lateReason" });
        return reason;
    }

    private static void EnsureCaptured(DateTimeOffset? capturedAt, DateTimeOffset now)
    {
        if (capturedAt is { } c && c.ToUniversalTime() > now + FutureTolerance)
            throw new CodedException(422, HcfR2Errors.CapturedInFuture, "The device time is in the future.", new Dictionary<string, object?> { ["field"] = "clientCapturedAt" });
    }

    private static void EnsureOccurred(DateTimeOffset at, DateTimeOffset now, IReadOnlyDictionary<string, string?> fields)
    {
        if (at > now + FutureTolerance) throw new ValidationException("occurredAt", "The time is in the future.");
        if (Instant(fields.GetValueOrDefault("start_at")) is { } start && at < start) throw new ValidationException("occurredAt", "The time is before the system was shut down.");
    }

    private static void RefuseDerived(IReadOnlyDictionary<string, System.Text.Json.JsonElement>? fields)
    {
        if (fields?.Keys.FirstOrDefault(k => HcfR2Codes.Derived.Contains(k)) is { } derived)
            throw new CodedException(422, HcfR2Errors.DerivedField, $"{derived} is derived by the product and cannot be sent.", new Dictionary<string, object?> { ["field"] = derived });
    }

    private async Task<bool> LifeSafetySystemAsync(Guid assetId, CancellationToken ct)
    {
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == access.PackCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (packId is null) return false;
        if (await (from x in db.Set<Asset>().AsNoTracking() join cl in db.Set<AssetClass>().AsNoTracking() on x.AssetClassId equals cl.Id
                   where x.Id == assetId && cl.PackId == packId select x.Id).AnyAsync(ct)) return true;
        return await (from f in db.Set<AssetPackFlag>().AsNoTracking() join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                      where f.AssetId == assetId && f.ClearedAt == null && d.PackId == packId select f.Id).AnyAsync(ct);
    }

    private async Task<string> AssetLabelAsync(Guid assetId, CancellationToken ct) =>
        await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => a.Tag + " " + a.Name).SingleOrDefaultAsync(ct) ?? "system";

    private Task<bool> ActiveUserAsync(Guid id, CancellationToken ct) => db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == id && u.Status == "active", ct);

    private async Task<bool> UserHasAsync(Guid user, string verb, Guid siteId, CancellationToken ct) =>
        (await evaluator.ForUserAsync(user, null, ct)).HasForSite(Areas.Healthcare, verb, siteId);

    private static CodedException WrongStatus(string text) => new(409, HcfR2Errors.WrongStatus, text);

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];

    internal static string Iso(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    internal static DateTimeOffset? Instant(string? v) =>
        v is not null && DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at.ToUniversalTime() : null;

    /// <summary>A stored fields object as text values (a string stays a string; anything else is its JSON text).</summary>
    internal static Dictionary<string, string?> Json(string? json)
    {
        var d = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(json) || JsonNode.Parse(json) is not JsonObject o) return d;
        foreach (var p in o) d[p.Key] = p.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : p.Value?.ToJsonString();
        return d;
    }

    internal static int? Int(string? v) => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

}
