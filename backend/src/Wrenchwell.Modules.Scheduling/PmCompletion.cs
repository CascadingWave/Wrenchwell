using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// The one PM cycle completion rule (Run 4 R3 PMS-12, spec 6.3 CY2, 7.5; extracted in R5 so the order flow and an inspection pass use the same
/// code, K79 "advances the PM instance through the existing PM completion rules"). An OPEN cycle becomes completed with the completion instant,
/// its site-local date, the finding, the grace and KPI definition version in force (snapshotted), lateness and the advance snapshot (K47; with
/// the nested children's progress, K85a); a CONSOLIDATED (nested) cycle advances its own instance unless it already moved on (replay). The
/// instance moves on per its mode, the meter states rebase (K57), and pminstance.completed is audited in the caller's transaction.
/// </summary>
internal static class PmCompletion
{
    internal static async Task<bool> CompleteCycleAsync(AppDbContext db, IAuditWriter audit, IClock clock, IReadOnlyList<PmKpiDefinitionVersion> versions, PmEngineRules engine,
        PmCycle c, DateTimeOffset occurredAt, string? finding, string? findingNote, Guid? workOrderId, string? workOrderNumber,
        IReadOnlyList<PmProgress.ChildSnapshot>? children, object? cause, CancellationToken ct)
    {
        var i = await db.Set<PmInstance>().SingleAsync(x => x.Id == c.InstanceId, ct);
        var p = await db.Set<PmSchedule>().AsNoTracking().SingleAsync(x => x.Id == c.PmScheduleId, ct);
        var local = SiteDateMath.ToSiteLocalDate(occurredAt, c.SiteTzId);
        var before = PmProgress.Of(i);
        bool? onTime = null;
        int? lateDays = null;
        if (c.Outcome == PmCycleOutcomes.Open)
        {
            var k = PmKpi.At(versions, local);
            var grace = c.Regulated ? k.GraceDaysRegulated : k.GraceDaysNonregulated;
            onTime = local <= c.DueLocalDate.AddDays(grace);
            lateDays = onTime.Value ? 0 : Math.Max(0, SiteDateMath.DaysBetween(c.DueLocalDate, local));
            c.Outcome = PmCycleOutcomes.Completed;
            c.CompletedAt = occurredAt;
            c.CompletedLocalDate = local;
            c.FindingLevel = finding;
            c.FindingNote = findingNote;
            c.GraceDaysApplied = grace;
            c.KpiDefinitionVersion = k.Version;
            c.LateDays = lateDays;
            // K47: the progress before this completion advanced it (restored when a non-regulated order is reopened); K85a: with the children's
            var meters = await db.Set<PmInstanceMeter>().AsNoTracking().Where(m => m.InstanceId == i.Id).ToListAsync(ct);
            c.AdvanceSnapshot = PmProgress.SnapshotJson(i, meters, children);
        }
        else if (i.LastDueLocalDate is { } last && last >= PmShared.AnchorOf(c))
        {
            return false; // a consolidated (nested) cycle whose instance already moved on: replay
        }

        var rule = await PmShared.RuleOfAsync(db, p, ct);
        PmProgress.Advance(i, p, rule, PmShared.AnchorOf(c), local);
        if (i.LastCompletionLocalDate is null || i.LastCompletionLocalDate <= local)
        {
            i.LastCompletionLocalDate = local;
            i.LastCompletionAt = occurredAt;
        }

        i.CycleCounter++;
        await db.SaveChangesAsync(ct);
        await PmMeters.RebaseAsync(db, i, completed: true, ct); // K57: count_from (actual reading or due value)
        i.OpenOrderCount = await PmProgress.OpenOrdersAsync(db, i.Id, ct);
        i.State = PmProgress.StateOf(i, p, SiteDateMath.Today(clock, i.SiteTzId), engine.GraceFor(p.Regulated), i.OpenOrderCount);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceCompleted, SchedulingEntityTypes.PmInstance, i.Id,
            new { next_due = before.NextDue, latest_allowed = before.LatestAllowed, effective_due = before.EffectiveDue, state = before.State },
            new
            {
                pm_schedule_id = p.Id, cycle_id = c.Id, work_order_id = workOrderId, work_order_number = workOrderNumber, completed_at = occurredAt, completed_local_date = local,
                site_tz_id = c.SiteTzId, due = c.DueLocalDate, finding, finding_note = findingNote, on_time = onTime, late_days = lateDays,
                kpi_definition_version = c.KpiDefinitionVersion, consolidated = c.Outcome == PmCycleOutcomes.Consolidated,
                next_due = i.NextDueLocalDate, latest_allowed = i.HardMaxDueLocalDate, effective_due = i.EffectiveDueLocalDate, state = i.State,
                meter_reading = i.LastCompletionReading, next_due_meter_value = i.NextDueMeterValue, cause,
            }, null, SiteId: i.SiteId), ct);
        return true;
    }
}
