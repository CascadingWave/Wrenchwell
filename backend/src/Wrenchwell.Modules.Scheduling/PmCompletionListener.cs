using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R3 (PMS-12, PMS-11 AC1, PMS-16, PLN-14; spec 6.2 IN5, 6.3 CY2/CY4, 7.5): follows the orders of PM cycles in the transaction of the
/// order's own status step. Complete: the open cycle(s) of the order become completed (idempotent per order id) with the completion
/// instant, its site-local date, the finding, the grace and KPI definition version in force (snapshotted: a later version never rewrites
/// it), lateness; each instance moves on per its mode (a nested child's consolidated cycle advances its own instance). Cancel: the open
/// cycle becomes cancelled; a non-regulated instance moves on, a regulated one is NOT advanced (it stays overdue, CY4).
/// Run 4 R4: the completion writes the pre-completion progress (advance_snapshot) and rebases the meter states (K57 count_from); a reopen
/// of a NON-regulated order puts the cycle back to open and restores the progress, a regulated one only records the reopen (K47, RS); the
/// cancel cause is written with the outcome (K48); a converted (retired) cycle is ignored; a corrected completion instant filed by addendum
/// recomputes the next due of the latest completed cycle (K50); the parts port hears the release of the order (K51).
/// Review fix round 1: a closeout return is handled as a reopen (F1); a decline of a generated order as a cancel with cause order_declined (F2).
/// </summary>
public sealed class PmCompletionListener(AppDbContext db, IAuditWriter audit, IActorContext actor, RuleLookup rules, IClock clock, IPmPartsEvents parts, PmCycleCauseScope causes,
    ILogger<PmCompletionListener> log)
    : IWorkOrderTransitionListener
{
    public async Task OnTransitionAsync(WorkOrderTransitionEvent e, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.PmCycleId is null) return;
        switch (e.Transition)
        {
            case WorkOrderTransitions.Complete:
                await CompleteAsync(e, ct);
                break;
            case WorkOrderTransitions.Cancel:
            case WorkOrderTransitions.Decline: // review fix round 1 (F2): a declined generated order is cancelled through the same path (cause order_declined)
                await CancelAsync(e, ct);
                break;
            case WorkOrderTransitions.Reopen:
            case WorkOrderTransitions.Return: // review fix round 1 (F1): the closeout return (Completed -> In progress) restores like a reopen
                await ReopenAsync(e, ct);
                break;
            case WorkOrderCompletionCorrection.Transition:
                await CorrectAsync(e, ct);
                break;
        }
    }

    private Guid Me => actor.ActorId == Guid.Empty ? SystemActor.Id : actor.ActorId;

    private Task<List<PmCycle>> CyclesAsync(WorkOrderTransitionEvent e, CancellationToken ct) =>
        db.Set<PmCycle>().Where(c => c.WorkOrderId == e.WorkOrderId || c.Id == e.PmCycleId).OrderBy(c => c.DueLocalDate).ToListAsync(ct);

    private async Task CompleteAsync(WorkOrderTransitionEvent e, CancellationToken ct)
    {
        var cycles = await CyclesAsync(e, ct);
        if (!cycles.Any(c => c.Outcome == PmCycleOutcomes.Open || c.Outcome == PmCycleOutcomes.Consolidated))
        {
            // K47 regulated (RS): the first completion stands; K48: a converted cycle is not advanced (the instance is retired anyway)
            if (cycles.Count > 0) log.LogInformation("PM order {WorkOrderId} completed again; its cycle keeps its recorded outcome", e.WorkOrderId);
            return;
        }

        var versions = await PmKpi.EnsureAsync(db, rules, actor.ActorId, ct);
        var engine = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
        // K85a: the nested children of each open cycle, snapshotted BEFORE anything advances (written into the parent's advance_snapshot;
        // the consolidated child cycle itself is frozen, tg_pm_cycle_frozen rule f, so the restore point lives on the parent)
        var children = new Dictionary<Guid, List<PmProgress.ChildSnapshot>>();
        foreach (var child in cycles.Where(c => c.Outcome == PmCycleOutcomes.Consolidated && c.WorkOrderId == e.WorkOrderId && c.ConsolidatedIntoCycleId is not null))
        {
            var ci = await db.Set<PmInstance>().AsNoTracking().SingleAsync(x => x.Id == child.InstanceId, ct);
            if (ci.LastDueLocalDate is { } done && done >= PmShared.AnchorOf(child)) continue;
            var meters = await db.Set<PmInstanceMeter>().AsNoTracking().Where(m => m.InstanceId == ci.Id).ToListAsync(ct);
            if (!children.TryGetValue(child.ConsolidatedIntoCycleId!.Value, out var list)) children[child.ConsolidatedIntoCycleId.Value] = list = [];
            list.Add(new PmProgress.ChildSnapshot(ci.Id, PmProgress.AdvanceOf(ci, meters)));
        }

        foreach (var c in cycles)
        {
            var linked = c.WorkOrderId == e.WorkOrderId;
            if (!(c.Outcome == PmCycleOutcomes.Open || (c.Outcome == PmCycleOutcomes.Consolidated && linked))) continue;
            await PmCompletion.CompleteCycleAsync(db, audit, clock, versions, engine, c, e.OccurredAt, e.Finding, e.FindingNote, e.WorkOrderId, e.Number,
                children.GetValueOrDefault(c.Id), null, ct);
        }
    }

    private async Task CancelAsync(WorkOrderTransitionEvent e, CancellationToken ct)
    {
        var declined = e.Transition == WorkOrderTransitions.Decline;
        var cause = causes.Take(e.WorkOrderId) ?? (declined ? PmCancelCauses.OrderDeclined : PmCancelCauses.OrderCancelled);
        var said = declined ? "order declined" : "order cancelled";
        var cycles = (await CyclesAsync(e, ct)).Where(c => c.Outcome == PmCycleOutcomes.Open).ToList();
        if (cycles.Count == 0) return;
        var versions = await PmKpi.EnsureAsync(db, rules, actor.ActorId, ct);
        var engine = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
        foreach (var c in cycles)
        {
            var i = await db.Set<PmInstance>().SingleAsync(x => x.Id == c.InstanceId, ct);
            var p = await db.Set<PmSchedule>().AsNoTracking().SingleAsync(x => x.Id == c.PmScheduleId, ct);
            var today = SiteDateMath.Today(clock, i.SiteTzId);
            var k = PmKpi.At(versions, today);
            var before = PmProgress.Of(i);
            c.Outcome = PmCycleOutcomes.Cancelled;
            c.CancelCause = cause; // K48: written with the outcome (a cancelled cycle is frozen afterwards)
            c.GraceDaysApplied = c.Regulated ? k.GraceDaysRegulated : k.GraceDaysNonregulated;
            c.KpiDefinitionVersion = k.Version;
            // CY4: a regulated instance is never advanced by a cancel (it stays overdue and escalates); a non-regulated one moves on
            if (!c.Regulated) PmProgress.Advance(i, p, await PmShared.RuleOfAsync(db, p, ct), PmShared.AnchorOf(c), null);
            await db.SaveChangesAsync(ct);
            if (!c.Regulated && c.TriggerKind == PmTriggerKinds.Meter) await PmMeters.RebaseAsync(db, i, completed: false, ct);
            i.OpenOrderCount = await PmProgress.OpenOrdersAsync(db, i.Id, ct);
            i.State = PmProgress.StateOf(i, p, today, engine.GraceFor(p.Regulated), i.OpenOrderCount);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceRebased, SchedulingEntityTypes.PmInstance, i.Id,
                new { next_due = before.NextDue, latest_allowed = before.LatestAllowed, effective_due = before.EffectiveDue, state = before.State },
                new
                {
                    pm_schedule_id = p.Id, cycle_id = c.Id, outcome = c.Outcome, cancel_cause = c.CancelCause, work_order_id = e.WorkOrderId, work_order_number = e.Number,
                    advanced = !c.Regulated, next_due = i.NextDueLocalDate, latest_allowed = i.HardMaxDueLocalDate, effective_due = i.EffectiveDueLocalDate, state = i.State,
                    cause = c.Regulated ? said + "; a regulated PM is not advanced" : said,
                }, e.ReasonText, SiteId: i.SiteId), ct);
            if (c.WorkOrderId == e.WorkOrderId)
            {
                await parts.OrderReleasedAsync(new PmOrderReleased(c.OrgId, p.Id, i.Id, c.Id, e.WorkOrderId, "cancelled"), ct); // K51 (a skip releases as "skipped"; a decline as "cancelled")
            }
        }
    }

    /// <summary>
    /// K47 / spec 14 E22: NON-regulated: the completed cycle goes back to open (reopen_count + 1, last_reopened_at) and the instance progress
    /// is restored from the cycle's advance_snapshot (a re-completion advances again). REGULATED (RS): the completed cycle stays completed (its
    /// completion stands); only the reopen is recorded on it; the instance is not rolled back.
    /// Review fix round 1 (F1): the closeout return (WO13, Completed -> In progress) takes the same path with causes order_returned /
    /// order_returned_regulated_kept (reopen_count and last_reopened_at count every way back, as the M049 frozen-cycle trigger requires).
    /// </summary>
    private async Task ReopenAsync(WorkOrderTransitionEvent e, CancellationToken ct)
    {
        var returned = e.Transition == WorkOrderTransitions.Return;
        var cycles = await db.Set<PmCycle>().Where(c => c.WorkOrderId == e.WorkOrderId && c.Outcome == PmCycleOutcomes.Completed).ToListAsync(ct);
        if (cycles.Count == 0)
        {
            log.LogInformation("PM order {WorkOrderId} {Step}; no completed cycle follows it", e.WorkOrderId, returned ? "returned" : "reopened");
            return;
        }

        var engine = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
        var now = clock.UtcNow;
        foreach (var c in cycles)
        {
            var i = await db.Set<PmInstance>().SingleAsync(x => x.Id == c.InstanceId, ct);
            var p = await db.Set<PmSchedule>().AsNoTracking().SingleAsync(x => x.Id == c.PmScheduleId, ct);
            var before = PmProgress.Of(i);
            var snapshot = PmProgress.ParseSnapshot(c.AdvanceSnapshot);
            c.ReopenCount++;
            c.LastReopenedAt = now;
            string cause;
            if (c.Regulated)
            {
                cause = returned ? "order_returned_regulated_kept" : "order_reopened_regulated_kept";
                await db.SaveChangesAsync(ct);
            }
            else
            {
                cause = returned ? "order_returned" : "order_reopened";
                c.Outcome = PmCycleOutcomes.Open;
                c.CompletedAt = null;
                c.CompletedLocalDate = null;
                c.FindingLevel = null;
                c.FindingNote = null;
                c.LateDays = null;
                c.GraceDaysApplied = null;
                c.KpiDefinitionVersion = null;
                if (snapshot is not null) PmProgress.Restore(i, snapshot); // a cycle completed before M049 has no snapshot: the progress stays
                await db.SaveChangesAsync(ct);
                var states = await db.Set<PmInstanceMeter>().Where(m => m.InstanceId == i.Id).ToListAsync(ct);
                foreach (var m in snapshot?.Meters ?? [])
                {
                    if (states.SingleOrDefault(s => s.Id == m.Id && s.EpochNo == m.EpochNo) is not { } s) continue;
                    s.BaselineValue = m.BaselineValue;
                    s.NextDueValue = m.NextDueValue;
                }

                i.OpenOrderCount = await PmProgress.OpenOrdersAsync(db, i.Id, ct);
                i.State = PmProgress.StateOf(i, p, SiteDateMath.Today(clock, i.SiteTzId), engine.GraceFor(p.Regulated), i.OpenOrderCount);
                await db.SaveChangesAsync(ct);
                await RestoreChildrenAsync(e, c, snapshot, engine, cause, ct); // K85a
            }

            await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceRebased, SchedulingEntityTypes.PmInstance, i.Id,
                new { next_due = before.NextDue, latest_allowed = before.LatestAllowed, effective_due = before.EffectiveDue, state = before.State, cycle_outcome = PmCycleOutcomes.Completed },
                new
                {
                    pm_schedule_id = p.Id, cycle_id = c.Id, work_order_id = e.WorkOrderId, work_order_number = e.Number, cycle_outcome = c.Outcome, reopen_count = c.ReopenCount,
                    next_due = i.NextDueLocalDate, latest_allowed = i.HardMaxDueLocalDate, effective_due = i.EffectiveDueLocalDate, state = i.State, cause,
                }, e.ReasonText, SiteId: i.SiteId), ct);
        }
    }

    /// <summary>
    /// R5 (K85a, K47): a nested child absorbed into the reopened parent order goes back with it: each child instance completed with the parent
    /// is restored from the snapshot kept in the parent's advance_snapshot (nested is never regulated). The child's consolidated cycle stays
    /// consolidated (frozen, tg_pm_cycle_frozen rule f; no M052 needed): a re-completion of the parent order advances the child again through
    /// it, because the restored instance is no longer past its anchor. Audited rebased with cause order_reopened on the child instance.
    /// </summary>
    private async Task RestoreChildrenAsync(WorkOrderTransitionEvent e, PmCycle parent, PmProgress.AdvanceSnapshot? snapshot, PmEngineRules engine, string cause, CancellationToken ct)
    {
        foreach (var child in snapshot?.Children ?? [])
        {
            var ci = await db.Set<PmInstance>().SingleOrDefaultAsync(x => x.Id == child.InstanceId, ct);
            if (ci is null) continue;
            var cp = await db.Set<PmSchedule>().AsNoTracking().SingleAsync(x => x.Id == ci.PmScheduleId, ct);
            if (cp.Regulated) continue;
            var before = PmProgress.Of(ci);
            PmProgress.Restore(ci, child.Snapshot);
            await db.SaveChangesAsync(ct);
            var states = await db.Set<PmInstanceMeter>().Where(m => m.InstanceId == ci.Id).ToListAsync(ct);
            foreach (var m in child.Snapshot.Meters ?? [])
            {
                if (states.SingleOrDefault(s => s.Id == m.Id && s.EpochNo == m.EpochNo) is not { } s) continue;
                s.BaselineValue = m.BaselineValue;
                s.NextDueValue = m.NextDueValue;
            }

            ci.OpenOrderCount = await PmProgress.OpenOrdersAsync(db, ci.Id, ct);
            ci.State = PmProgress.StateOf(ci, cp, SiteDateMath.Today(clock, ci.SiteTzId), engine.GraceFor(cp.Regulated), ci.OpenOrderCount);
            ci.RebasedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceRebased, SchedulingEntityTypes.PmInstance, ci.Id,
                new { next_due = before.NextDue, latest_allowed = before.LatestAllowed, effective_due = before.EffectiveDue, state = before.State },
                new
                {
                    pm_schedule_id = cp.Id, parent_cycle_id = parent.Id, work_order_id = e.WorkOrderId, work_order_number = e.Number, nested = true,
                    next_due = ci.NextDueLocalDate, latest_allowed = ci.HardMaxDueLocalDate, effective_due = ci.EffectiveDueLocalDate, state = ci.State, cause,
                }, e.ReasonText, SiteId: ci.SiteId), ct);
        }
    }

    /// <summary>
    /// K50 / PMS-12 AC6: a corrected completion instant (addendum on the closed order). The cycle keeps its original completed_local_date and
    /// records the corrected date with one more element in corrections[] (append-only). When the cycle is the instance's latest completed
    /// cycle, the next due and latest allowed date are recomputed from the corrected date per mode (fixed keeps its anchor, floating counts
    /// from the corrected date, a regulated early completion keeps the previous due for the target) and audited rebased (completion_corrected).
    /// </summary>
    private async Task CorrectAsync(WorkOrderTransitionEvent e, CancellationToken ct)
    {
        var cycles = await db.Set<PmCycle>().Where(c => c.WorkOrderId == e.WorkOrderId && c.Outcome == PmCycleOutcomes.Completed).ToListAsync(ct);
        foreach (var c in cycles)
        {
            var corrected = SiteDateMath.ToSiteLocalDate(e.OccurredAt, c.SiteTzId);
            var history = JsonNode.Parse(c.Corrections) as JsonArray ?? [];
            history.Add(new JsonObject
            {
                ["corrected_local_date"] = PmShared.Key(corrected), ["corrected_at"] = e.OccurredAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["previous_local_date"] = PmShared.Key(c.CorrectedCompletedLocalDate ?? c.CompletedLocalDate ?? corrected), ["recorded_by"] = Me.ToString(),
                ["recorded_at"] = clock.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture), ["reason"] = e.ReasonText is { Length: > 0 } ? "addendum" : null,
            });
            c.Corrections = history.ToJsonString();
            c.CorrectedCompletedLocalDate = corrected;
            await db.SaveChangesAsync(ct);

            var i = await db.Set<PmInstance>().SingleAsync(x => x.Id == c.InstanceId, ct);
            var latest = await db.Set<PmCycle>().AsNoTracking().Where(x => x.InstanceId == i.Id && x.Outcome == PmCycleOutcomes.Completed)
                .OrderByDescending(x => x.OriginalDueLocalDate ?? x.DueLocalDate).ThenByDescending(x => x.CompletedAt).Select(x => x.Id).FirstOrDefaultAsync(ct);
            if (latest != c.Id || i.LastDueLocalDate != PmShared.AnchorOf(c))
            {
                log.LogInformation("PM cycle {CycleId} completion corrected; not the instance's latest completion, the next due is unchanged", c.Id);
                continue;
            }

            var p = await db.Set<PmSchedule>().AsNoTracking().SingleAsync(x => x.Id == c.PmScheduleId, ct);
            var before = PmProgress.Of(i);
            var rule = await PmShared.RuleOfAsync(db, p, ct);
            i.LastCompletionLocalDate = corrected;
            i.LastCompletionAt = e.OccurredAt;
            if (rule.Rule.Triggers.Count > 0 || rule.Rule.HardMax is not null) PmProgress.Recompute(i, p, rule, PmShared.AnchorOf(c), corrected);
            var engine = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
            i.State = PmProgress.StateOf(i, p, SiteDateMath.Today(clock, i.SiteTzId), engine.GraceFor(p.Regulated), i.OpenOrderCount);
            i.RebasedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceRebased, SchedulingEntityTypes.PmInstance, i.Id,
                new { next_due = before.NextDue, latest_allowed = before.LatestAllowed, effective_due = before.EffectiveDue, state = before.State, completed_local_date = c.CompletedLocalDate },
                new
                {
                    pm_schedule_id = p.Id, cycle_id = c.Id, work_order_id = e.WorkOrderId, work_order_number = e.Number, corrected_completed_local_date = corrected,
                    next_due = i.NextDueLocalDate, latest_allowed = i.HardMaxDueLocalDate, effective_due = i.EffectiveDueLocalDate, state = i.State, cause = "completion_corrected",
                }, e.ReasonText, SiteId: i.SiteId), ct);
            if (before.NextDue != i.NextDueLocalDate)
            {
                await parts.PmRescheduledAsync(new PmRescheduled(c.OrgId, p.Id, i.Id, before.NextDue, i.NextDueLocalDate, "completion_corrected"), ct); // K51
            }
        }
    }
}
