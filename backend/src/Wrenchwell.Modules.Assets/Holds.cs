using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 9 R5 light holds (PEN-37, AM-06, PEN-31-AC9; D17, K535, A13; contract R5Support T8). A hold on an asset or a location node (a portion
/// of a building is a child node) is its own record: it never changes the asset's status and writes no status event, so it is no downtime
/// unless a person marks it as downtime (a read-side interval). Restore moves it to "restored, awaiting sign-off" when a clearance rule of the
/// record type hold is in force for its reason (pack content, the reason code is the rule's template code), otherwise it is cleared at once.
/// Clear (assets.approve, K535) needs an effective certification of the hold with a passing outcome, or an override reason where the rule
/// allows one; the hold row is locked first, so a double click clears once. A cleared hold is frozen (WW001). A person acknowledges a hold's
/// review once (PEN-31-AC9). Every change is audited in its transaction; another site's or organization's hold answers the unknown-id 404.
/// </summary>
public sealed class HoldService(AppDbContext db, IAuditWriter audit, AssetAccess access, IActorContext actor, IClock clock, IRetentionStamper retention,
    IRecordVisibility visibility) : ICheckHolds
{
    public const string ReasonList = "hold reason";
    public const string ClearedStatus = "cleared";
    private const string Entity = "Hold";
    private static readonly string[] PassingOutcomes = ["certified", "repair_unnecessary"];

    private bool IsPerson => actor.ActorKind == ActorKind.User;

    private Guid Me => IsPerson ? actor.ActorId : SystemActor.Id;

    /// <summary>POST /holds: a hold on an asset (assets.edit at its site) or a location node (locations.edit); audited assets.hold.placed.</summary>
    public async Task<HoldDetailView> PlaceAsync(PlaceHold req, CancellationToken ct = default) => await ViewAsync(await PlaceCoreAsync(req, byCheck: false, null, ct), ct);

    /// <summary>
    /// Run 13 R2 (FL12, FLT-30 AC2; ICheckHolds): the hold a check places (a DVIR defect): a person only (403 otherwise), no assets.edit asked
    /// (the caller decided its own permission), the reason by its code in the hold reason list, never downtime; otherwise the R5 placement.
    /// </summary>
    public async Task<Guid> PlaceByCheckAsync(PlaceCheckHold req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) throw new CodedException(403, RegulatedActorGuard.Code, RegulatedActorGuard.Message);
        var reasonId = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                              join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                              where v.Code == req.ReasonCode && v.Active && l.NameNormalized == ReasonList
                              select (Guid?)v.Id).FirstOrDefaultAsync(ct)
                       ?? throw new InvalidOperationException($"The hold reason {req.ReasonCode} is not in the hold reason list (the pack's clearance rule adds it at switch-on).");
        var hold = await PlaceCoreAsync(new PlaceHold(R5Values.SubjectAsset, req.AssetId, reasonId, req.Note, req.Source, req.SourceRefId, null, false), byCheck: true, req, ct);
        return hold.Id;
    }

    private async Task<Hold> PlaceCoreAsync(PlaceHold req, bool byCheck, PlaceCheckHold? check, CancellationToken ct)
    {
        var kind = AssetRecordGuard.Clean(req.TargetKind);
        var errors = new Dictionary<string, string[]>();
        if (kind is not (R5Values.SubjectAsset or R5Values.SubjectLocation)) errors["targetKind"] = ["Choose asset or location_node."];
        if (req.TargetId is null) errors["targetId"] = ["Choose what is on hold."];
        if (req.ReasonValueId is null) errors["reasonValueId"] = ["Choose the reason for the hold."];
        var note = AssetRecordGuard.Clean(req.ReasonNote);
        if (note is { Length: > 1000 }) errors["reasonNote"] = ["Keep the note to 1000 characters."];
        var source = AssetRecordGuard.Clean(req.Source) ?? R5Values.SourceManual;
        if (!R5Values.HoldSources.Contains(source)) errors["source"] = ["Choose manual, inspection, work_order, request or defect_report."];
        if (errors.Count > 0) throw new ValidationException(errors);

        Guid site;
        if (byCheck)
        {
            site = await R5Reads.SiteOfAssetAsync(db, req.TargetId!.Value, ct) ?? throw new CodedException(404, AssetR5Codes.HoldTargetNotFound, "The asset or location to hold was not found.");
        }
        else
        {
            site = await TargetSiteAsync(kind!, req.TargetId!.Value, ct);
            var area = kind == R5Values.SubjectAsset ? Areas.Assets : Areas.Locations;
            await access.EnsureAsync(area, Actions.Edit, site, "You cannot place holds at this site.", ct);
        }
        if (kind == R5Values.SubjectAsset)
        {
            // Run 13 R1 (FLT-17 AC6): the asset row lock the dispose takes serializes a hold placed at the same moment; a disposed asset takes no hold
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.asset WHERE id = {req.TargetId!.Value} FOR UPDATE", ct);
            if (await db.Set<Asset>().AsNoTracking().Where(a => a.Id == req.TargetId!.Value).Select(a => a.Status).SingleOrDefaultAsync(ct) == AssetStatuses.Disposed)
                throw new ConflictException("This asset is disposed; a disposed asset takes no hold.");
        }
        var reason = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                            join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                            where v.Id == req.ReasonValueId && v.Active && l.NameNormalized == ReasonList
                            select new { v.Id, v.Code, v.Label }).SingleOrDefaultAsync(ct)
                     ?? throw new ValidationException("reasonValueId", "Choose a reason from the hold reason list.");
        var now = clock.UtcNow;
        var hold = new Hold
        {
            Id = Ids.New(), TargetKind = kind!, TargetId = req.TargetId!.Value, SiteId = site, ReasonValueId = reason.Id, ReasonCode = reason.Code, ReasonNote = note, Source = source,
            SourceRefId = req.SourceRefId, ExpectedEndOn = req.ExpectedEndOn, CountsAsDowntime = req.CountsAsDowntime ?? false, State = R5Values.HoldActive, StartedAt = now,
        };
        // Run 13 R1 (FL26, FLT-09 AC3, F1205): the hold keeps the clearance rule in force at placement and the pack content version that rule came
        // from; a later content version never changes an open hold (written at insert: the M211 stamp is immutable)
        if (await RuleAsync(hold, now, ct) is { } placedRule)
        {
            var allowOverride = placedRule.AllowOverride;
            var certTypeId = placedRule.CertificationTypeId;
            var certTypeCode = placedRule.CertificationTypeCode;
            bool? clearOnCertification = null;
            string? contactSettingKey = null;
            string? banner = null;
            if (placedRule.PackCode is { } rulePack)
            {
                var today = await R5Reads.LocalDateAsync(db, site, now, ct);
                // Run 13 fix round 1 (2b): the version pinned at the pack's switch-on at the hold's site (else at the organization), never a later
                // version loaded without a re-switch (PackContentPins.SwitchedOn); with no pin at either scope, the version in force by effective date
                var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == rulePack).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
                Guid? pinScope = packId is { } pid && await db.Set<PackSwitch>().AsNoTracking()
                    .AnyAsync(s => s.PackId == pid && s.SiteId == site && s.State == "on" && s.EffectiveTo == null && s.ContentVersionId != null, ct) ? site : null;
                var inForce = packId is not { } packKey ? null
                    : await PackContentPins.SwitchedOn(db, packKey, pinScope).Where(v => v.EffectiveFrom <= today).Select(v => new { v.Id, v.Content }).FirstOrDefaultAsync(ct);
                hold.ContentVersionId = inForce?.Id;
                // the rule as that content version states it (the organization rule rows are materialized at switch-on only)
                if (inForce?.Content is { } text && System.Text.Json.Nodes.JsonNode.Parse(text) is System.Text.Json.Nodes.JsonObject content
                    && content["status_clearance_rules"] is System.Text.Json.Nodes.JsonArray rules
                    && rules.OfType<System.Text.Json.Nodes.JsonObject>().FirstOrDefault(r => (string?)r["record_type"] == AssetR5EntityTypes.Hold
                        && (string?)r["status_code"] == ClearedStatus && (string?)r["template_code"] == hold.ReasonCode) is { } stated)
                {
                    allowOverride = (bool?)stated["allow_override"] ?? allowOverride;
                    // Run 13 R2 (FL12, FLT-28, FLT-30): the rule's clear-on-certification, who-to-call setting and banner (pack data), stamped with the hold
                    clearOnCertification = (bool?)stated["clear_on_certification"];
                    contactSettingKey = (string?)stated["contact_setting_key"];
                    banner = (string?)stated["banner"];
                    if ((string?)stated["certification_type"] is { } code && code != certTypeCode)
                    {
                        var list = R3Values.CertificationTypeList.ToLowerInvariant();
                        var id = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                                        join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                                        where l.NameNormalized == list && v.Code == code
                                        select (Guid?)v.Id).FirstOrDefaultAsync(ct);
                        if (id is { } found)
                        {
                            certTypeId = found;
                            certTypeCode = code;
                        }
                    }
                }
            }

            hold.ClearanceRuleSnapshot = System.Text.Json.JsonSerializer.Serialize(new
            {
                rule_id = placedRule.Id, pack_code = placedRule.PackCode, certification_type_id = certTypeId,
                certification_type_code = certTypeCode, template_code = placedRule.TemplateCode, allow_override = allowOverride,
                effective_from = placedRule.EffectiveFrom, clear_on_certification = clearOnCertification, contact_setting_key = contactSettingKey, banner,
            });
        }

        db.Add(hold);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.HoldPlaced, AssetR5EntityTypes.Hold, hold.Id, null, new
        {
            target_kind = hold.TargetKind, target_id = hold.TargetId, reason_code = hold.ReasonCode, reason = reason.Label, reason_note = note, source, source_ref_id = hold.SourceRefId,
            expected_end_on = hold.ExpectedEndOn, counts_as_downtime = hold.CountsAsDowntime, started_at = now, content_version_id = hold.ContentVersionId,
        }, note, site), ct);
        return hold;
    }

    // ------------------------------------------------------------------------------------------------ Run 13 R2 (ICheckHolds)

    public async Task<IReadOnlyList<OpenAssetHold>> LockAsync(IReadOnlyCollection<Guid> holdIds, CancellationToken ct = default)
    {
        var ids = holdIds.Distinct().Order().ToArray();
        foreach (var id in ids) await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM app.hold WHERE id = {id} FOR UPDATE", ct);
        var rows = await db.Set<Hold>().AsNoTracking().Where(h => ids.Contains(h.Id)).ToListAsync(ct);
        return await OpenViewsAsync(rows, ct);
    }

    /// <summary>Run 13 R2 (FLT-28 AC2, AC3): an open hold cleared by a passing certification of it in the certifier's transaction (clear_on_certification).</summary>
    public async Task ClearByCertificationAsync(Guid holdId, Guid certificationId, CancellationToken ct = default)
    {
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) throw new CodedException(403, RegulatedActorGuard.Code, RegulatedActorGuard.Message);
        var hold = await db.Set<Hold>().SingleOrDefaultAsync(h => h.Id == holdId, ct) ?? throw new NotFoundException(Entity);
        await LockAsync(hold, ct);
        if (hold.State == R5Values.HoldCleared) throw new CodedException(409, AssetR5Codes.AlreadyCleared, "This hold is already cleared.");
        // the certification is the sign-off of the repair: the hold counts as restored at the certification (ck_hold_state_stamps)
        if (hold.RestoredAt is null)
        {
            hold.RestoredAt = clock.UtcNow;
            hold.RestoredBy = Me;
        }

        hold.ClearCertificationId = certificationId;
        await ClearedAsync(hold, AssetR5Events.HoldCleared, null, null, ct);
    }

    public async Task<IReadOnlyList<OpenAssetHold>> OpenAsync(Guid assetId, CancellationToken ct = default)
    {
        var rows = await db.Set<Hold>().AsNoTracking().Where(h => h.TargetKind == R5Values.SubjectAsset && h.TargetId == assetId && h.State != R5Values.HoldCleared)
            .OrderBy(h => h.StartedAt).ThenBy(h => h.Id).ToListAsync(ct);
        return await OpenViewsAsync(rows, ct);
    }

    public async Task<IReadOnlyList<OpenAssetHold>> OfSourcesAsync(IReadOnlyCollection<Guid> sourceRefIds, CancellationToken ct = default)
    {
        var ids = sourceRefIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var rows = await db.Set<Hold>().AsNoTracking().Where(h => h.SourceRefId != null && ids.Contains(h.SourceRefId.Value)).OrderBy(h => h.StartedAt).ThenBy(h => h.Id).ToListAsync(ct);
        return await OpenViewsAsync(rows, ct);
    }

    public async Task AcknowledgeReviewAsync(Guid holdId, CancellationToken ct = default)
    {
        if (!IsPerson) throw new CodedException(403, AssetR5Codes.PersonOnly, "Only a person acknowledges a hold review.");
        var hold = await db.Set<Hold>().AsNoTracking().SingleOrDefaultAsync(h => h.Id == holdId, ct) ?? throw new NotFoundException(Entity);
        if (await db.Set<HoldAcknowledgment>().AsNoTracking().AnyAsync(a => a.HoldId == hold.Id && a.UserId == actor.ActorId, ct)) return;
        var ack = new HoldAcknowledgment { Id = Ids.New(), HoldId = hold.Id, UserId = actor.ActorId, AcknowledgedAt = await DbClock.NowAsync(db, ct) };
        db.Add(ack);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.HoldReviewAcknowledged, AssetR5EntityTypes.Hold, hold.Id, null,
            new { acknowledgment_id = ack.Id, user_id = ack.UserId, acknowledged_at = ack.AcknowledgedAt, state = hold.State }, SiteId: hold.SiteId), ct);
    }

    private async Task<IReadOnlyList<OpenAssetHold>> OpenViewsAsync(List<Hold> rows, CancellationToken ct)
    {
        var labels = await ReasonLabelsAsync(rows, ct);
        return [.. rows.Select(h =>
        {
            var snap = h.ClearanceRuleSnapshot is { Length: > 0 } json ? System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject : null;
            return new OpenAssetHold(h.Id, h.State, h.ReasonCode, labels.GetValueOrDefault(h.ReasonValueId, h.ReasonCode), h.ReasonNote, h.StartedAt, h.Source, h.SourceRefId,
                (string?)snap?["pack_code"], (string?)snap?["contact_setting_key"], (string?)snap?["banner"], h.SiteId);
        })];
    }

    public async Task<HoldDetailView> GetAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await VisibleAsync(id, track: false, ct), ct);

    /// <summary>GET /holds?state=&amp;siteId=: the holds of the caller's sites (assets.view), newest first, with their age in minutes.</summary>
    public async Task<HoldListView> ListAsync(string? state, Guid? siteId, CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Areas.Assets, Actions.View, ct);
        if (sites is { Count: 0 } || await ExternalAsync(ct) || await HoldsHiddenAsync(ct)) return new HoldListView([]); // Run 9 Gate 4 V6 (K717)
        var q = db.Set<Hold>().AsNoTracking();
        if (sites is not null) q = q.Where(h => sites.Contains(h.SiteId));
        if (siteId is { } s) q = q.Where(h => h.SiteId == s);
        if (AssetRecordGuard.Clean(state) is { } st) q = q.Where(h => h.State == st);
        var rows = await q.OrderByDescending(h => h.StartedAt).Take(500).ToListAsync(ct);
        var labels = await ReasonLabelsAsync(rows, ct);
        var targets = await TargetLabelsAsync(rows, ct);
        var now = clock.UtcNow;
        return new HoldListView([.. rows.Select(h => new HoldListItem(h.Id, h.State, h.TargetKind, h.TargetId, targets.GetValueOrDefault(h.TargetId), h.SiteId,
            labels.GetValueOrDefault(h.ReasonValueId, h.ReasonCode), h.ReasonNote, h.StartedAt, h.RestoredAt, h.ClearedAt, h.CountsAsDowntime, AgeMinutes(h, now)))]);
    }

    /// <summary>PUT /holds/{id}: mark or unmark as downtime (assets.hold.downtime_marked), the expected end and the note (assets.hold.updated).</summary>
    public async Task<HoldDetailView> UpdateAsync(Guid id, UpdateHold req, CancellationToken ct = default)
    {
        var hold = await VisibleAsync(id, track: true, ct);
        await EnsureEditAsync(hold, ct);
        if (hold.State == R5Values.HoldCleared) throw new CodedException(409, AssetR5Codes.AlreadyCleared, "This hold is cleared and no longer changes.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != hold.RowVersion) throw new ConcurrencyException(await ViewAsync(hold, ct));
        // R5-FIX R5-5: only the fields present in the body change (an absent or null member keeps the stored value; an empty reasonNote clears the note)
        var note = req.ReasonNote is null ? hold.ReasonNote : AssetRecordGuard.Clean(req.ReasonNote);
        if (note is { Length: > 1000 }) throw new ValidationException("reasonNote", "Keep the note to 1000 characters.");
        var expectedEnd = req.ExpectedEndOn ?? hold.ExpectedEndOn;
        var downtime = req.CountsAsDowntime ?? hold.CountsAsDowntime;
        var marked = downtime != hold.CountsAsDowntime;
        var edited = note != hold.ReasonNote || expectedEnd != hold.ExpectedEndOn;
        if (!marked && !edited) return await ViewAsync(hold, ct);
        var before = new { counts_as_downtime = hold.CountsAsDowntime, expected_end_on = hold.ExpectedEndOn, reason_note = hold.ReasonNote };
        hold.CountsAsDowntime = downtime;
        hold.ExpectedEndOn = expectedEnd;
        hold.ReasonNote = note;
        await db.SaveChangesAsync(ct);
        if (marked)
        {
            await audit.WriteAsync(new AuditEntry(AssetR5Events.HoldDowntimeMarked, AssetR5EntityTypes.Hold, hold.Id, new { counts_as_downtime = before.counts_as_downtime },
                new { counts_as_downtime = downtime, target_kind = hold.TargetKind, target_id = hold.TargetId, started_at = hold.StartedAt }, SiteId: hold.SiteId,
                FieldName: "counts_as_downtime"), ct);
        }

        if (edited)
        {
            await audit.WriteAsync(new AuditEntry(AssetR5Events.HoldUpdated, AssetR5EntityTypes.Hold, hold.Id, before,
                new { expected_end_on = hold.ExpectedEndOn, reason_note = hold.ReasonNote }, SiteId: hold.SiteId), ct);
        }

        return await ViewAsync(hold, ct);
    }

    /// <summary>
    /// POST /holds/{id}/restore: the target is back in use. With a clearance rule in force for the reason the hold awaits its sign-off
    /// (restored_awaiting_signoff); without one it is cleared in the same step. Audited assets.hold.restored (and assets.hold.cleared).
    /// </summary>
    public async Task<HoldDetailView> RestoreAsync(Guid id, CancellationToken ct = default)
    {
        // Run 13 R5 FLT-55-AC2: restoring a hold is a person's act like the sign-off (a rule, an import or a system path never lifts a hold)
        if (!IsPerson) throw new CodedException(403, AssetR5Codes.PersonOnly, "Only a person restores a hold.");
        var hold = await VisibleAsync(id, track: true, ct);
        await EnsureEditAsync(hold, ct);
        await LockAsync(hold, ct);
        if (hold.State == R5Values.HoldCleared) throw new CodedException(409, AssetR5Codes.AlreadyCleared, "This hold is already cleared.");
        if (hold.State != R5Values.HoldActive) throw new CodedException(409, AssetR5Codes.HoldNotActive, "This hold is already restored and awaits its sign-off.");
        var now = clock.UtcNow;
        var rule = await PlacedRuleAsync(hold, now, ct);
        // Run 9 Gate 4 S3 (K760, NOT converted, disclosed): restored_at stays on the host clock. The hold timeline (started_at, the age and the
        // downtime derivation, the hold-status delta) is read against the host clock, so a database-clock restored_at alone mixes the two clocks
        // (R5HoldTests PEN37_AC4/AC5 and R7HoldStatusTests PEN53_AC2 broke when it was converted); it needs a ruling on the whole hold timeline
        hold.State = rule is null ? R5Values.HoldCleared : R5Values.HoldRestored;
        hold.RestoredAt = now;
        hold.RestoredBy = Me;
        if (rule is null)
        {
            hold.ClearedAt = await DbClock.NowAsync(db, ct); // K742 (G1): the immediate clear at restore carries the database clock
            hold.ClearedBy = Me;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.HoldRestored, AssetR5EntityTypes.Hold, hold.Id, new { state = R5Values.HoldActive },
            new { state = rule is null ? R5Values.HoldRestored : hold.State, restored_at = now, clearance_rule_id = rule?.Id, target_kind = hold.TargetKind, target_id = hold.TargetId },
            SiteId: hold.SiteId, FieldName: "state"), ct);
        if (rule is null) await ClearedAsync(hold, AssetR5Events.HoldCleared, null, "No clearance rule applies to the reason; cleared at the restore", ct);
        return await ViewAsync(hold, ct);
    }

    /// <summary>
    /// POST /holds/{id}/clear (assets.approve, K535): clears a restored hold with an effective certification of the hold (outcome certified or
    /// repair unnecessary) of the rule's certification type, or with an override reason where the rule allows one. Two clears at once: one wins,
    /// the other 409 hold_already_cleared.
    /// </summary>
    public async Task<HoldDetailView> ClearAsync(Guid id, ClearHold req, CancellationToken ct = default)
    {
        if (!IsPerson) throw new CodedException(403, AssetR5Codes.PersonOnly, "Only a person clears a hold.");
        var hold = await VisibleAsync(id, track: true, ct);
        await access.EnsureAsync(Areas.Assets, Actions.Approve, hold.SiteId, "You cannot sign off holds at this site.", ct);
        await LockAsync(hold, ct);
        if (hold.State == R5Values.HoldCleared) throw new CodedException(409, AssetR5Codes.AlreadyCleared, "This hold is already cleared.");
        if (hold.State != R5Values.HoldRestored) throw new CodedException(409, AssetR5Codes.NotRestored, "Restore the hold first; a hold is signed off after it is restored.");
        var now = clock.UtcNow;
        var rule = await PlacedRuleAsync(hold, now, ct);
        if (rule is null)
        {
            await ClearedAsync(hold, AssetR5Events.HoldCleared, null, "The clearance rule no longer applies", ct, now);
            return await ViewAsync(hold, ct);
        }

        if (req.CertificationId is { } certId)
        {
            var cert = await db.Set<Certification>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == certId && c.SubjectType == AssetR5EntityTypes.Hold && c.SubjectId == hold.Id, ct);
            var effective = await db.Set<Certification>().AsNoTracking()
                .Where(c => c.SubjectType == AssetR5EntityTypes.Hold && c.SubjectId == hold.Id && c.CertificationTypeId == rule.CertificationTypeId)
                .OrderByDescending(c => c.CertifiedAt).ThenByDescending(c => c.CreatedAt).FirstOrDefaultAsync(ct);
            if (cert is not null && effective is not null && cert.Id == effective.Id && PassingOutcomes.Contains(cert.Outcome))
            {
                hold.ClearCertificationId = cert.Id;
                await ClearedAsync(hold, AssetR5Events.HoldCleared, null, null, ct, now);
                return await ViewAsync(hold, ct);
            }
        }

        var overrideReason = AssetRecordGuard.Clean(req.OverrideReason);
        if (overrideReason is not null)
        {
            if (!rule.AllowOverride)
                throw new CodedException(409, AssetR5Codes.OverrideNotAllowed, "This hold needs its certification; the clearance rule allows no override.");
            if (overrideReason.Length is < 3 or > 1000) throw new ValidationException("overrideReason", "Give the override reason in 3 to 1000 characters.");
            hold.OverrideReason = overrideReason;
            await ClearedAsync(hold, AssetR5Events.HoldClearedWithOverride, overrideReason, overrideReason, ct, now);
            return await ViewAsync(hold, ct);
        }

        throw new CodedException(409, AssetR5Codes.CertificationRequired,
            "This hold is cleared with a passing certification of the hold" + (rule.AllowOverride ? ", or an override reason." : "."));
    }

    /// <summary>POST /holds/{id}/acknowledge: a person acknowledges the hold's review, once (a repeat answers the same row); audited assets.hold.review_acknowledged.</summary>
    public async Task<HoldAcknowledgmentView> AcknowledgeAsync(Guid id, CancellationToken ct = default)
    {
        if (!IsPerson) throw new CodedException(403, AssetR5Codes.PersonOnly, "Only a person acknowledges a hold review.");
        var hold = await VisibleAsync(id, track: false, ct);
        var existing = await db.Set<HoldAcknowledgment>().AsNoTracking().SingleOrDefaultAsync(a => a.HoldId == hold.Id && a.UserId == actor.ActorId, ct);
        if (existing is not null) return new HoldAcknowledgmentView(existing.Id, existing.HoldId, existing.UserId, existing.AcknowledgedAt);
        // Run 9 Gate 4 S3 (K760): the acknowledgment's time of record is the database clock
        var ack = new HoldAcknowledgment { Id = Ids.New(), HoldId = hold.Id, UserId = actor.ActorId, AcknowledgedAt = await DbClock.NowAsync(db, ct) };
        db.Add(ack);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            var row = await db.Set<HoldAcknowledgment>().AsNoTracking().SingleAsync(a => a.HoldId == hold.Id && a.UserId == actor.ActorId, ct);
            return new HoldAcknowledgmentView(row.Id, row.HoldId, row.UserId, row.AcknowledgedAt);
        }

        await audit.WriteAsync(new AuditEntry(AssetR5Events.HoldReviewAcknowledged, AssetR5EntityTypes.Hold, hold.Id, null,
            new { acknowledgment_id = ack.Id, user_id = ack.UserId, acknowledged_at = ack.AcknowledgedAt, state = hold.State }, SiteId: hold.SiteId), ct);
        return new HoldAcknowledgmentView(ack.Id, ack.HoldId, ack.UserId, ack.AcknowledgedAt);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private async Task ClearedAsync(Hold hold, string action, string? overrideReason, string? auditReason, CancellationToken ct, DateTimeOffset? at = null)
    {
        var now = at ?? clock.UtcNow;
        if (hold.State != R5Values.HoldCleared)
        {
            hold.State = R5Values.HoldCleared;
            hold.ClearedAt = await DbClock.NowAsync(db, ct); // K742 (G1): cleared_at is the database clock (certified, override and rule-gone clears alike)
            hold.ClearedBy = Me;
            await db.SaveChangesAsync(ct);
        }

        var clearedAt = hold.ClearedAt ?? now;
        await retention.StampAsync(AssetR5EntityTypes.Hold, hold.Id, now, ct); // the retention anchor is unchanged by K742 (disclosed fork K748)
        await audit.WriteAsync(new AuditEntry(action, AssetR5EntityTypes.Hold, hold.Id, new { state = R5Values.HoldRestored },
            new { state = R5Values.HoldCleared, cleared_at = clearedAt, certification_id = hold.ClearCertificationId, override_reason = overrideReason, target_kind = hold.TargetKind, target_id = hold.TargetId },
            auditReason, hold.SiteId, "state"), ct);
    }

    /// <summary>Two restores or clears of one hold are serialized on its row (the second sees the first's result).</summary>
    private async Task LockAsync(Hold hold, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM app.hold WHERE id = {hold.Id} FOR UPDATE", ct);
        await db.Entry(hold).ReloadAsync(ct);
    }

    /// <summary>
    /// Run 13 R1 (FL26, FLT-09 AC3): the rule that decides the hold's clearance: the snapshot taken at placement when there is one, else (holds
    /// placed before M211) the live rule in force.
    /// </summary>
    private async Task<StatusClearanceRule?> PlacedRuleAsync(Hold hold, DateTimeOffset now, CancellationToken ct)
    {
        if (hold.ClearanceRuleSnapshot is not { Length: > 0 } json || System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject o)
            return await RuleAsync(hold, now, ct);
        return new StatusClearanceRule
        {
            Id = (Guid)o["rule_id"]!, PackCode = (string?)o["pack_code"], CertificationTypeId = (Guid)o["certification_type_id"]!,
            CertificationTypeCode = (string?)o["certification_type_code"] ?? string.Empty, TemplateCode = (string?)o["template_code"], AllowOverride = (bool?)o["allow_override"] ?? false,
            StatusCode = ClearedStatus,
        };
    }

    /// <summary>The clearance rule in force for the hold's reason (record type hold, status cleared, template code = the reason code), or null.</summary>
    private async Task<StatusClearanceRule?> RuleAsync(Hold hold, DateTimeOffset now, CancellationToken ct)
    {
        var today = await R5Reads.LocalDateAsync(db, hold.SiteId, now, ct);
        return await (from r in db.Set<StatusClearanceRule>().AsNoTracking()
                      join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                      where t.Code == AssetR5EntityTypes.Hold && r.StatusCode == ClearedStatus && r.TemplateCode == hold.ReasonCode
                            && r.EffectiveFrom <= today && (r.EffectiveTo == null || r.EffectiveTo > today)
                      orderby r.EffectiveFrom descending
                      select r).FirstOrDefaultAsync(ct);
    }

    private async Task EnsureEditAsync(Hold hold, CancellationToken ct)
    {
        var area = hold.TargetKind == R5Values.SubjectAsset ? Areas.Assets : Areas.Locations;
        await access.EnsureAsync(area, Actions.Edit, hold.SiteId, "You cannot change holds at this site.", ct);
    }

    /// <summary>The hold if the caller holds assets.view at its site (an external account sees none); else the unknown-id 404.</summary>
    private async Task<Hold> VisibleAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<Hold>() : db.Set<Hold>().AsNoTracking();
        var hold = await q.SingleOrDefaultAsync(h => h.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (!await access.HasForSiteAsync(Areas.Assets, Actions.View, hold.SiteId, ct) || await ExternalAsync(ct) || await HoldsHiddenAsync(ct)) throw new NotFoundException(Entity);
        return hold;
    }

    /// <summary>Run 9 Gate 4 V6 (K717): the hold rule (record type hold hidden from every role of the person) hides every hold, as on /hold-status.</summary>
    private async Task<bool> HoldsHiddenAsync(CancellationToken ct) => (await visibility.HiddenTypesAsync(ct)).Contains(AssetR5EntityTypes.Hold);

    /// <summary>Run 9 R5 (the R3/R4 S1 scoping): a person holding an external account (sign-only or external read) reads no holds.</summary>
    private async Task<bool> ExternalAsync(CancellationToken ct) =>
        IsPerson && await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct);

    /// <summary>The site of the target the caller can see; another site's, another organization's or an unknown target: 404 hold_target_not_found.</summary>
    private async Task<Guid> TargetSiteAsync(string kind, Guid target, CancellationToken ct)
    {
        var site = kind == R5Values.SubjectAsset ? await R5Reads.SiteOfAssetAsync(db, target, ct) : await R5Reads.SiteOfLocationAsync(db, target, ct);
        var area = kind == R5Values.SubjectAsset ? Areas.Assets : Areas.Locations;
        if (site is not { } s || !await access.HasForSiteAsync(area, Actions.View, s, ct))
            throw new CodedException(404, AssetR5Codes.HoldTargetNotFound, "The asset or location to hold was not found.");
        return s;
    }

    private static int AgeMinutes(Hold h, DateTimeOffset now)
    {
        var from = h.State == R5Values.HoldRestored ? h.RestoredAt ?? h.StartedAt : h.StartedAt;
        var to = h.State == R5Values.HoldCleared ? h.ClearedAt ?? now : now;
        return (int)Math.Max(0, Math.Floor((to - from).TotalMinutes));
    }

    private async Task<Dictionary<Guid, string>> ReasonLabelsAsync(IEnumerable<Hold> holds, CancellationToken ct)
    {
        var ids = holds.Select(h => h.ReasonValueId).Distinct().ToList();
        return await db.Set<ConfigListValue>().AsNoTracking().Where(v => ids.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
    }

    private async Task<Dictionary<Guid, string>> TargetLabelsAsync(IReadOnlyCollection<Hold> holds, CancellationToken ct)
    {
        var assetIds = holds.Where(h => h.TargetKind == R5Values.SubjectAsset).Select(h => h.TargetId).Distinct().ToList();
        var locationIds = holds.Where(h => h.TargetKind == R5Values.SubjectLocation).Select(h => h.TargetId).Distinct().ToList();
        var labels = new Dictionary<Guid, string>();
        foreach (var a in await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).Select(a => new { a.Id, a.Tag, a.Name }).ToListAsync(ct)) labels[a.Id] = $"{a.Tag} {a.Name}";
        foreach (var n in await db.Set<LocationNode>().AsNoTracking().Where(n => locationIds.Contains(n.Id)).Select(n => new { n.Id, n.Name }).ToListAsync(ct)) labels[n.Id] = n.Name;
        return labels;
    }

    private async Task<HoldDetailView> ViewAsync(Hold h, CancellationToken ct)
    {
        var label = (await ReasonLabelsAsync([h], ct)).GetValueOrDefault(h.ReasonValueId, h.ReasonCode);
        var target = (await TargetLabelsAsync([h], ct)).GetValueOrDefault(h.TargetId);
        var names = await AssetRecordGuard.NamesAsync(db, new[] { (Guid?)h.CreatedBy, h.RestoredBy, h.ClearedBy }.Where(x => x != null).Select(x => x!.Value), ct);
        var now = clock.UtcNow;
        var rule = h.State == R5Values.HoldCleared ? null : await RuleAsync(h, now, ct);
        var acks = await db.Set<HoldAcknowledgment>().AsNoTracking().CountAsync(a => a.HoldId == h.Id, ct);
        return new HoldDetailView(h.Id, h.State, h.TargetKind, h.TargetId, target, h.SiteId, h.ReasonValueId, h.ReasonCode, label, h.ReasonNote, h.Source, h.SourceRefId, h.ExpectedEndOn,
            h.CountsAsDowntime, h.StartedAt, names.GetValueOrDefault(h.CreatedBy), h.RestoredAt, h.RestoredBy is { } rb ? names.GetValueOrDefault(rb) : null, h.ClearedAt,
            h.ClearedBy is { } cb ? names.GetValueOrDefault(cb) : null, h.ClearCertificationId, h.OverrideReason, rule is not null, rule?.AllowOverride ?? false, AgeMinutes(h, now), acks,
            h.RowVersion);
    }
}
