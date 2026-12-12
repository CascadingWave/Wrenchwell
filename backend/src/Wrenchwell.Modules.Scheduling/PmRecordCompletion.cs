using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 13 R3 (FL15, FLT-20, FLT-35, FLT-37 AC4, FLT-39 AC2, FLT-40 AC5; contract 6; spec 3.2): the completion of a PM cycle by a signed record.
/// When a pack record closes by its final signature (the lock, in the signature's transaction) and an active PM's completion_sources (pack data)
/// name its record type, the instance of that PM for the record's asset completes its open cycle (one is opened at the instance's due when none
/// is) through the one PM completion rule, as of the source's performed date: the field it names (a date, or the site-local date of a
/// datetime), or with the guard all_components_pass the earliest passing date of the record's component set, which must pass entirely. Keyed by
/// (instance, original record): a replay or a second follow-up of a completed set completes nothing. The tracker instance of the cycle is sealed
/// by the record (performed, passed, the signer). scheduling.pmcycle.completed_by_record in the same transaction (an audit failure rolls the
/// signature back). Generic: no pack, record type or field code is named here.
/// </summary>
public sealed class PmRecordCompletion(AppDbContext db, IAuditWriter audit, IClock clock, RuleLookup rules, INumberingService numbering, ILogger<PmRecordCompletion> log)
    : IPackRecordLifecycle
{
    private const string CycleSource = "manual";

    /// <summary>
    /// Run 13 Gate 4 (CS13-11; Tier 1 candidate: the maximum inspection interval): a vehicle correction (FLT-58) of a signed record moves the PM
    /// completion it made to the effective vehicle. Each standing completion of the record on another vehicle is moved off (that instance's
    /// progress restored from the cycle's advance snapshot when the cycle is still its latest completion; the regulated cycle stays completed, as
    /// M049 requires, and records the move as one correction element), then the effective vehicle's PM is completed as at the signature.
    /// </summary>
    public async Task FieldAmendedAsync(Guid packRecordId, string fieldCode, CancellationToken ct = default)
    {
        if (!string.Equals(fieldCode, PackRecordVehicles.Field, StringComparison.Ordinal))
        {
            await RefuseFuturePerformedAsync(packRecordId, fieldCode, ct);
            return;
        }
        var row = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == packRecordId, ct);
        if (row is not { LockedAt: not null }) return;
        var effective = await PackRecordVehicles.EffectiveAsync(db, row.Id, row.AssetId, ct);
        foreach (var made in await StandingAsync(row.Id, ct))
        {
            var i = await db.Set<PmInstance>().SingleOrDefaultAsync(x => x.Id == made.InstanceId, ct);
            if (i is null || i.AssetId == effective) continue;
            await MoveOffAsync(i, made, row.Id, effective, ct);
        }

        await ClosedAsync(packRecordId, ct); // the effective vehicle's PM (an instance this record already completed completes nothing again)
    }

    /// <summary>
    /// Run 13 Gate 4 code review round 2 (CR2-4; follows CS13-10; Tier 1 candidate: the maximum inspection interval): an addendum that moves the
    /// performed date (the performed_field an active PM's completion source names for the record's type) after the site's today is refused at
    /// the addendum write, 422 pm_performed_date_in_future, as the final signature is (the addendum's transaction rolls back: nothing written).
    /// So the effective performed date of a signed record is never in the future, and a later vehicle correction (which re-runs the completion)
    /// is never refused for a date reason. Generic: no pack, record type or field code is named here.
    /// </summary>
    private async Task RefuseFuturePerformedAsync(Guid packRecordId, string fieldCode, CancellationToken ct)
    {
        var row = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == packRecordId, ct);
        if (row is not { LockedAt: not null }) return;
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        var pms = await db.Set<PmSchedule>().AsNoTracking().Where(p => p.State == PmStates.Active && p.CompletionSources != null).ToListAsync(ct);
        if (!pms.Any(p => SourceOf(p, type.Code)?.PerformedField == fieldCode)) return;
        // the value this addendum wrote (the latest field addendum of the field; its new value is JSON text, or null when cleared)
        var latest = await db.Set<PackRecordAddendum>().AsNoTracking().Where(a => a.PackRecordId == row.Id && a.FieldCode == fieldCode)
            .OrderByDescending(a => a.Seq).Select(a => a.NewValue).FirstOrDefaultAsync(ct);
        if (latest is null) return;
        using var doc = JsonDocument.Parse(latest);
        if (doc.RootElement.ValueKind != JsonValueKind.String) return;
        var zone = await db.Database.SqlQuery<string>($"SELECT time_zone AS \"Value\" FROM app.site WHERE id = {row.SiteId}").SingleAsync(ct);
        var json = JsonSerializer.Serialize(new Dictionary<string, string?> { [fieldCode] = doc.RootElement.GetString() });
        if (PerformedOf(json, fieldCode, zone) is not { } local || local <= SiteDateMath.Today(clock, zone)) return;
        throw new CodedException(422, Wrenchwell.Modules.Scheduling.Contracts.PmRecordCompletionCodes.PerformedInFuture,
            $"The performed date {local:yyyy-MM-dd} is after today at the site; a correction cannot move it into the future.",
            new Dictionary<string, object?>
            {
                ["field"] = fieldCode,
                ["errors"] = new Dictionary<string, string[]> { [fieldCode] = ["The date cannot be in the future."] },
            });
    }

    private sealed record Made(Guid InstanceId, Guid CycleId, Guid RootRecordId);

    private sealed record MadeRow(string Action, string? InstanceId, string? CycleId, string? RootRecordId);

    /// <summary>The completions this record made that no correction has moved off (completed_by_record rows less completion_moved rows).</summary>
    private async Task<List<Made>> StandingAsync(Guid recordId, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<MadeRow>($"""
            SELECT action AS "Action", new_value ->> 'instance_id' AS "InstanceId", new_value ->> 'cycle_id' AS "CycleId", new_value ->> 'root_record_id' AS "RootRecordId"
            FROM audit.audit_event
            WHERE action IN ({Wrenchwell.Modules.Scheduling.Contracts.FleetMaintenanceEvents.CompletedByRecord}, {Wrenchwell.Modules.Scheduling.Contracts.FleetMaintenanceEvents.CompletionMoved})
              AND entity_type = 'pack_record' AND entity_id = {recordId}
            ORDER BY occurred_at, id
            """).ToListAsync(ct);
        var standing = new List<Made>();
        foreach (var r in rows)
        {
            if (!Guid.TryParse(r.InstanceId, out var inst) || !Guid.TryParse(r.CycleId, out var cyc) || !Guid.TryParse(r.RootRecordId, out var root)) continue;
            if (r.Action == Wrenchwell.Modules.Scheduling.Contracts.FleetMaintenanceEvents.CompletedByRecord) standing.Add(new Made(inst, cyc, root));
            else standing.RemoveAll(m => m.InstanceId == inst && m.CycleId == cyc);
        }

        return standing;
    }

    private async Task MoveOffAsync(PmInstance i, Made made, Guid recordId, Guid? effective, CancellationToken ct)
    {
        var c = await db.Set<PmCycle>().SingleAsync(x => x.Id == made.CycleId, ct);
        var p = await db.Set<PmSchedule>().AsNoTracking().SingleAsync(x => x.Id == c.PmScheduleId, ct);
        var before = PmProgress.Of(i);
        var latest = await db.Set<PmCycle>().AsNoTracking().Where(x => x.InstanceId == i.Id && x.Outcome == PmCycleOutcomes.Completed)
            .OrderByDescending(x => x.OriginalDueLocalDate ?? x.DueLocalDate).ThenByDescending(x => x.CompletedAt).Select(x => x.Id).FirstOrDefaultAsync(ct);
        var restored = false;
        if (latest == c.Id && PmProgress.ParseSnapshot(c.AdvanceSnapshot) is { } snapshot)
        {
            PmProgress.Restore(i, snapshot);
            var engine = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
            i.State = PmProgress.StateOf(i, p, SiteDateMath.Today(clock, i.SiteTzId), engine.GraceFor(p.Regulated), i.OpenOrderCount);
            i.RebasedAt = clock.UtcNow;
            restored = true;
        }

        var history = JsonNode.Parse(c.Corrections) as JsonArray ?? [];
        history.Add(new JsonObject
        {
            ["kind"] = "vehicle_corrected", ["pack_record_id"] = recordId.ToString(), ["moved_to_asset_id"] = effective?.ToString(),
            ["recorded_at"] = clock.UtcNow.ToString("O", CultureInfo.InvariantCulture), ["reason"] = "addendum",
        });
        c.Corrections = history.ToJsonString();
        await db.SaveChangesAsync(ct);
        if (restored)
        {
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceRebased, SchedulingEntityTypes.PmInstance, i.Id,
                new { next_due = before.NextDue, latest_allowed = before.LatestAllowed, effective_due = before.EffectiveDue, state = before.State },
                new
                {
                    pm_schedule_id = p.Id, cycle_id = c.Id, next_due = i.NextDueLocalDate, latest_allowed = i.HardMaxDueLocalDate, effective_due = i.EffectiveDueLocalDate,
                    state = i.State, cause = "vehicle_corrected",
                }, null, SiteId: i.SiteId), ct);
        }

        await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Scheduling.Contracts.FleetMaintenanceEvents.CompletionMoved, "pack_record", recordId, null,
            new { pm_schedule_id = p.Id, instance_id = i.Id, cycle_id = c.Id, root_record_id = made.RootRecordId, from_asset_id = i.AssetId, to_asset_id = effective, progress_restored = restored },
            null, SiteId: i.SiteId), ct);
    }

    public async Task ClosedAsync(Guid packRecordId, CancellationToken ct = default)
    {
        var row = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == packRecordId, ct);
        if (row is not { LockedAt: not null }) return; // only a final signature completes a cycle
        // Run 13 Gate 4 (CS13-11): the record's effective vehicle (FLT-58: the latest vehicle correction, else asset_id), as ValidityDeriver reads it
        if (await PackRecordVehicles.EffectiveAsync(db, row.Id, row.AssetId, ct) is not { } assetId) return;
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        var pms = await db.Set<PmSchedule>().AsNoTracking().Where(p => p.State == PmStates.Active && p.CompletionSources != null).ToListAsync(ct);
        foreach (var p in pms)
        {
            if (SourceOf(p, type.Code) is not { } source) continue;
            var instance = await db.Set<PmInstance>().SingleOrDefaultAsync(i => i.PmScheduleId == p.Id && i.AssetId == assetId && i.State != PmInstanceStates.Retired, ct);
            if (instance is null) continue;
            await CompleteAsync(p, instance, row, type, source, ct);
        }
    }

    internal static PmCompletionSource? SourceOf(PmSchedule p, string typeCode)
    {
        if (p.CompletionSources is null || JsonNode.Parse(p.CompletionSources) is not JsonArray a) return null;
        return a.OfType<JsonObject>().Where(s => (string?)s["record_type"] == typeCode)
            .Select(s => new PmCompletionSource(typeCode, (string?)s["performed_field"], (string?)s["guard"])).FirstOrDefault();
    }

    private async Task CompleteAsync(PmSchedule p, PmInstance i, PackRecord row, RecordType type, PmCompletionSource source, CancellationToken ct)
    {
        Guid key = row.Id;
        DateOnly? performed;
        if (source.Guard == PmCompletionGuards.AllComponentsPass)
        {
            if (PackComponentSets.ConfigOf(type, row.LayoutVersion) is not { } cfg) return;
            key = await PackComponentSets.RootOfAsync(db, row.Id, cfg, ct);
            var set = await PackComponentSets.SetAsync(db, key, cfg, ct, include: row.Id);
            if (!set.AllPass) return; // FL16: a failed component never completes the PM (the report is locked, the failure orders follow)
            performed = set.EarliestPassDate;
        }
        else
        {
            performed = PerformedOf(row.Fields, source.PerformedField, i.SiteTzId);
        }

        if (performed is not { } local) return;
        // Run 13 Gate 4 (CS13-10; Tier 1 candidate: the maximum inspection interval): a performed date after the site's today completes nothing until
        // that date, so the final signature is refused (422, nothing written: the signature's transaction rolls back); the date is corrected first
        if (local > SiteDateMath.Today(clock, i.SiteTzId))
        {
            throw new CodedException(422, Wrenchwell.Modules.Scheduling.Contracts.PmRecordCompletionCodes.PerformedInFuture,
                $"The performed date {local:yyyy-MM-dd} is after today at the site; correct it before the record is signed.",
                new Dictionary<string, object?>
                {
                    ["field"] = source.PerformedField,
                    ["errors"] = new Dictionary<string, string[]> { [source.PerformedField ?? "performed"] = ["The date cannot be in the future."] },
                });
        }

        // keyed by (instance, original record): a replay completes nothing; Run 13 Gate 4 (CS13-11): a completion a vehicle correction moved off no longer counts
        var done = await db.Database.SqlQuery<bool>($"""
            SELECT (SELECT count(*) FROM audit.audit_event WHERE action = {Wrenchwell.Modules.Scheduling.Contracts.FleetMaintenanceEvents.CompletedByRecord}
                      AND new_value ->> 'instance_id' = {i.Id.ToString()} AND new_value ->> 'root_record_id' = {key.ToString()})
                 > (SELECT count(*) FROM audit.audit_event WHERE action = {Wrenchwell.Modules.Scheduling.Contracts.FleetMaintenanceEvents.CompletionMoved}
                      AND new_value ->> 'instance_id' = {i.Id.ToString()} AND new_value ->> 'root_record_id' = {key.ToString()}) AS "Value"
            """).SingleAsync(ct);
        if (done) return;

        var me = await SignerAsync(row.Id, ct);
        var cycle = await db.Set<PmCycle>().Where(c => c.InstanceId == i.Id && c.Outcome == PmCycleOutcomes.Open).OrderBy(c => c.DueLocalDate).FirstOrDefaultAsync(ct)
                    ?? await OpenCycleAsync(p, i, me, ct);
        if (cycle is null) return;
        if (p.Regulatory && !await db.Set<InspectionInstance>().AnyAsync(x => x.PmCycleId == cycle.Id, ct))
            await InspectionShared.CreateInstanceAsync(db, audit, numbering, rules, p, i, cycle.Id, cycle.DueLocalDate, i.HardMaxDueLocalDate, cycle.WorkOrderId, null, ct);
        var at = SiteDateMath.ResolveLocalTime(local, new TimeOnly(12, 0), i.SiteTzId);
        var versions = await PmKpi.EnsureAsync(db, rules, me, ct);
        var engine = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
        var tracked = await db.Set<PmCycle>().SingleAsync(c => c.Id == cycle.Id, ct);
        await PmCompletion.CompleteCycleAsync(db, audit, clock, versions, engine, tracked, at, Wrenchwell.Modules.Work.Contracts.PmFindings.Nothing, null, tracked.WorkOrderId, null, null,
            new { pack_record_id = row.Id, root_record_id = key, record_type = type.Code, cause = "record_signed" }, ct);
        // Run 14 R5 (G10, REF-50-AC1): a PM whose instances activate on their own attribute date counts from each asset's activation and
        // completion, not from the definition's shared switch-on anchor: a calendar target left on or before the completion (the shared anchor
        // lagging behind a per-asset date) gives way to the latest allowed date counted from that completion, so a completed item is never overdue
        if (await PmShared.ActivationAttributeAsync(db, p, ct) is not null)
        {
            var moved = await db.Set<PmInstance>().SingleAsync(x => x.Id == i.Id, ct);
            if (moved.HardMaxDueLocalDate is { } latest && (moved.NextDueLocalDate is not { } next || next <= local))
            {
                moved.NextDueLocalDate = latest;
                moved.EffectiveDueLocalDate = latest;
                moved.State = PmProgress.StateOf(moved, p, SiteDateMath.ToSiteLocalDate(clock.UtcNow, moved.SiteTzId), 0, 0);
                await db.SaveChangesAsync(ct);
            }
        }

        var instance = await db.Set<PmInstance>().AsNoTracking().SingleAsync(x => x.Id == i.Id, ct);
        var tracker = await SealTrackerAsync(cycle.Id, local, at, me, instance, ct);
        await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Scheduling.Contracts.FleetMaintenanceEvents.CompletedByRecord, "pack_record", row.Id, null,
            new
            {
                pm_schedule_id = p.Id, instance_id = i.Id, cycle_id = cycle.Id, root_record_id = key, record_type = type.Code, performed_on = local,
                next_due = instance.NextDueLocalDate, latest_allowed = instance.HardMaxDueLocalDate, inspection_instance_id = tracker,
            }, null, SiteId: i.SiteId), ct);
    }

    private static DateOnly? PerformedOf(string json, string? field, string zone)
    {
        if (field is null) return null;
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty(field, out var v) || v.ValueKind != JsonValueKind.String || v.GetString() is not { Length: > 0 } s) return null;
        if (DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? SiteDateMath.ToSiteLocalDate(at, zone) : null;
    }

    private async Task<Guid> SignerAsync(Guid recordId, CancellationToken ct) =>
        await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId == recordId).OrderByDescending(s => s.SignedAt).Select(s => (Guid?)s.SignerUserId)
            .FirstOrDefaultAsync(ct) ?? SystemActor.Id;

    /// <summary>A cycle at the instance's due (no order) when none is open: the record is the completion of the due cycle.</summary>
    private async Task<PmCycle?> OpenCycleAsync(PmSchedule p, PmInstance i, Guid me, CancellationToken ct)
    {
        if ((i.EffectiveDueLocalDate ?? i.NextDueLocalDate) is not { } due) return null;
        var id = Ids.New();
        var key = PmShared.Key(due);
        // Run 13 Gate 4 (CS13-11): the due's key may be held by a completed cycle whose completion a vehicle correction moved off: a numbered key
        var held = await db.Set<PmCycle>().AsNoTracking().CountAsync(c => c.InstanceId == i.Id && c.CycleKey.StartsWith(key) && c.Outcome == PmCycleOutcomes.Completed, ct);
        if (held > 0) key = $"{key}#{held}";
        Guid[] fired = [];
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, fired_by, due_local_date, hard_max_local_date, generated_at,
                                      generated_local_date, work_order_id, outcome, consolidated_into_cycle_id, regulated, planned_flag, break_in_flag, site_tz_id, source,
                                      original_due_local_date, exclusion_moved, falls_on_closed_day, created_by, updated_by)
            VALUES ({i.OrgId}, {id}, {i.Id}, {p.Id}, {key}, {PmTriggerKinds.Calendar}, {fired}, {due}, {i.HardMaxDueLocalDate}, {(DateTimeOffset?)null}, {(DateOnly?)null},
                    {(Guid?)null}, {PmCycleOutcomes.Open}, {(Guid?)null}, {p.Regulated}, true, false, {i.SiteTzId}, {CycleSource}, {(DateOnly?)null}, false, false, {me}, {me})
            ON CONFLICT ON CONSTRAINT uq_pm_cycle_instance_key DO NOTHING
            """, ct);
        return await db.Set<PmCycle>().AsNoTracking().SingleOrDefaultAsync(c => c.InstanceId == i.Id && c.CycleKey == key && c.Outcome == PmCycleOutcomes.Open, ct);
    }

    /// <summary>The tracker instance of the cycle mirrors the record: performed, passed and sealed by the signer (never a second person's seal).</summary>
    private async Task<Guid?> SealTrackerAsync(Guid cycleId, DateOnly performed, DateTimeOffset at, Guid signer, PmInstance i, CancellationToken ct)
    {
        var x = await db.Set<InspectionInstance>().SingleOrDefaultAsync(t => t.PmCycleId == cycleId, ct);
        if (x is null || x.State is InspectionStates.Sealed or InspectionStates.Failed) return x?.Id;
        var now = clock.UtcNow;
        x.PerformedLocalDate = performed;
        x.PerformedAt = at;
        x.PerformedByKind = "internal";
        x.InspectorUserId = signer == SystemActor.Id ? null : signer;
        x.InspectorName = signer == SystemActor.Id ? "Recorded by the signed record" : null;
        x.Result = "pass";
        x.ResultRecordedBy = signer;
        x.ResultRecordedAt = now;
        x.ValidThroughLocalDate = i.HardMaxDueLocalDate;
        x.NextDueLocalDate = i.NextDueLocalDate;
        x.State = InspectionStates.Sealed;
        x.SealedAt = now;
        x.SealedBy = signer;
        await db.SaveChangesAsync(ct);
        return x.Id;
    }
}
