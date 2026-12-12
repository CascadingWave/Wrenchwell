using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 15 R6 (FDA-25; spec Pack D R6 4.7; PD26, RC2, RC3, RC6): the completion of a calibration PM by an approved calibration record, through the
/// one PM completion rule (PmCompletion.CompleteCycleAsync) as the signed-record completion does (PmRecordCompletion): the open cycle of the
/// instance (else one opened at the instance's due) completes as of the record's site-local performed date; the PM engine then recomputes the
/// due (its hard maximum and escalation apply unchanged). Keyed by (instance, record) through scheduling.pmcycle.completed_by_record, so a replay
/// completes nothing. A record with no matching PM completes nothing (no error). Generic: no pack, kind or flag literal beyond the closed kinds.
/// </summary>
public sealed class PmCalibrationCompletion(AppDbContext db, IAuditWriter audit, IClock clock, RuleLookup rules, INumberingService numbering, ILogger<PmCalibrationCompletion> log)
    : IPmCalibrationCompletion
{
    private const string CycleSource = "manual";
    private const string RecordType = "calibration_record";
    private static readonly TimeOnly Noon = new(12, 0);

    public async Task EnsureCycleForInstrumentAsync(Guid assetId, string recordKind, Guid? sourceWorkOrderId, CancellationToken ct = default)
    {
        if (sourceWorkOrderId is not { } wo) return;
        var cycle = await (from c in db.Set<PmCycle>().AsNoTracking()
                           join i in db.Set<PmInstance>().AsNoTracking() on c.InstanceId equals i.Id
                           join p in db.Set<PmSchedule>().AsNoTracking() on c.PmScheduleId equals p.Id
                           where c.WorkOrderId == wo
                           select new { i.AssetId, p.CompletesCalibrationKind }).FirstOrDefaultAsync(ct);
        if (cycle is null) return; // not a PM cycle order: the job is any order of the instrument
        if (cycle.AssetId != assetId || cycle.CompletesCalibrationKind != recordKind)
        {
            throw new CodedException(422, PmCalibrationCodes.CycleNotForInstrument,
                "The calibration job named is a scheduled cycle of another instrument or of another kind of record; record this calibration on its own instrument's job.",
                new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["sourceWorkOrderId"] = ["Choose this instrument's calibration job."] } });
        }
    }

    public async Task<Guid?> CompleteAsync(Guid assetId, string recordKind, DateOnly performedOn, Guid approverUserId, Guid calibrationRecordId, Guid? sourceWorkOrderId,
        CancellationToken ct = default)
    {
        await EnsureCycleForInstrumentAsync(assetId, recordKind, sourceWorkOrderId, ct);
        var pms = await db.Set<PmSchedule>().AsNoTracking().Where(p => p.State == PmStates.Active && p.CompletesCalibrationKind == recordKind).ToListAsync(ct);
        if (sourceWorkOrderId is { } wo)
        {
            var only = await db.Set<PmCycle>().AsNoTracking().Where(c => c.WorkOrderId == wo).Select(c => (Guid?)c.PmScheduleId).FirstOrDefaultAsync(ct);
            if (only is { } pmId) pms = [.. pms.Where(p => p.Id == pmId)];
        }

        Guid? first = null;
        foreach (var p in pms.OrderBy(p => p.Number, StringComparer.Ordinal))
        {
            var instance = await db.Set<PmInstance>().SingleOrDefaultAsync(i => i.PmScheduleId == p.Id && i.AssetId == assetId && i.State != PmInstanceStates.Retired, ct);
            if (instance is null) continue;
            var cycleId = await CompleteOneAsync(p, instance, performedOn, approverUserId, calibrationRecordId, recordKind, ct);
            first ??= cycleId;
        }

        return first;
    }

    private async Task<Guid?> CompleteOneAsync(PmSchedule p, PmInstance i, DateOnly local, Guid approver, Guid recordId, string recordKind, CancellationToken ct)
    {
        // keyed by (instance, record): a replay completes nothing (the record cannot be approved twice either; the unique pm_cycle_id backs it)
        var done = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM audit.audit_event WHERE action = {FleetMaintenanceEvents.CompletedByRecord}
                             AND new_value ->> 'instance_id' = {i.Id.ToString()} AND new_value ->> 'calibration_record_id' = {recordId.ToString()}) AS "Value"
            """).SingleAsync(ct);
        if (done) return null;
        if (local > SiteDateMath.Today(clock, i.SiteTzId))
        {
            throw new CodedException(422, PmRecordCompletionCodes.PerformedInFuture,
                $"The performed date {local:yyyy-MM-dd} is after today at the site; correct it before the record is approved.");
        }

        var cycle = await db.Set<PmCycle>().AsNoTracking().Where(c => c.InstanceId == i.Id && c.Outcome == PmCycleOutcomes.Open).OrderBy(c => c.DueLocalDate).FirstOrDefaultAsync(ct)
                    ?? await OpenCycleAsync(p, i, approver, ct);
        if (cycle is null) return null;
        if (p.Regulatory && !await db.Set<InspectionInstance>().AnyAsync(x => x.PmCycleId == cycle.Id, ct))
            await InspectionShared.CreateInstanceAsync(db, audit, numbering, rules, p, i, cycle.Id, cycle.DueLocalDate, i.HardMaxDueLocalDate, cycle.WorkOrderId, null, ct);
        var at = SiteDateMath.ResolveLocalTime(local, Noon, i.SiteTzId);
        var versions = await PmKpi.EnsureAsync(db, rules, approver, ct);
        var engine = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
        var tracked = await db.Set<PmCycle>().SingleAsync(c => c.Id == cycle.Id, ct);
        await PmCompletion.CompleteCycleAsync(db, audit, clock, versions, engine, tracked, at, Wrenchwell.Modules.Work.Contracts.PmFindings.Nothing, null, tracked.WorkOrderId, null, null,
            new { calibration_record_id = recordId, record_kind = recordKind, cause = "record_approved" }, ct);
        var instance = await db.Set<PmInstance>().AsNoTracking().SingleAsync(x => x.Id == i.Id, ct);
        await audit.WriteAsync(new AuditEntry(FleetMaintenanceEvents.CompletedByRecord, RecordType, recordId, null,
            new
            {
                pm_schedule_id = p.Id, instance_id = i.Id, cycle_id = cycle.Id, calibration_record_id = recordId, record_type = RecordType, record_kind = recordKind,
                performed_on = local, next_due = instance.NextDueLocalDate, latest_allowed = instance.HardMaxDueLocalDate, cause = "record_approved",
            }, null, SiteId: i.SiteId), ct);
        return cycle.Id;
    }

    /// <summary>A cycle at the instance's due (no order) when none is open: the approved record is the completion of the due cycle (as PmRecordCompletion).</summary>
    private async Task<PmCycle?> OpenCycleAsync(PmSchedule p, PmInstance i, Guid me, CancellationToken ct)
    {
        if ((i.EffectiveDueLocalDate ?? i.NextDueLocalDate) is not { } due) return null;
        var id = Ids.New();
        var key = PmShared.Key(due);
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
}
