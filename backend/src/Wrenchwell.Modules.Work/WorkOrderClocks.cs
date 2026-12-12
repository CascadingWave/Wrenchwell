using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using CS = Wrenchwell.Modules.Work.Contracts.ResponseClockStates;
using T = Wrenchwell.Modules.Work.Contracts.WorkOrderTransitions;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The response clock of a work order (Run 3 R1b, WOM-06; WorkOrders spec 6.5; D13). One row per order in
/// app.work_order_clock, written by the order's own create or transition in the same request transaction, with one audit
/// event on the clock row (entity work_order_clock, entity id = clock id), so the order itself keeps exactly one
/// workorders.workorder.* event per step. The target, basis and breach action come from the priority setting
/// (rule data, never literals) and the target is snapshotted at start in parameters.target_minutes: a later settings
/// change never alters a started clock. Business basis counts through <see cref="IBusinessClock"/>; a site with no
/// calendar falls back to wall time (calendar_fallback). The arithmetic is the pure <see cref="ResponseClock"/>.
/// </summary>
public sealed class WorkOrderClocks(AppDbContext db, IAuditWriter audit, IBusinessClock business, IClock clock, ILogger<WorkOrderClocks> log, DeadlineClocks deadlines)
{
    // Run 4 R1a (M046): work_order_clock also holds deadline clocks (rule_type deadline); the response clock reads only its own row
    private const string ResponseRuleType = "minutes";
    private const string BasisKey = "basis";
    private const string TargetKey = "target_minutes";
    private const string ActionKey = "breach_action";

    // ------------------------------------------------------------------------------------------------ hooks

    /// <summary>CL1 at creation: starts when no approval applies and the priority has a target.</summary>
    public async Task OnCreatedAsync(WorkOrder w, bool approvalApplies, DateTimeOffset at, CancellationToken ct)
    {
        if (ResponseClock.StartsOn(T.Create, approvalApplies)) await StartAsync(w, at, ct);
    }

    /// <summary>
    /// The clock side of a transition: approve starts it when approval applies (CL1); hold pauses a running clock (CL2,
    /// with the hold reason); release resumes a paused one (CL3); the first start (In progress), a cancel and a decline
    /// stop it (CL4; the start records response_met_at). Any other step leaves it alone.
    /// </summary>
    public async Task OnTransitionAsync(WorkOrder w, string transition, bool approvalApplies, ConfigListValue? reason, string? reasonText, DateTimeOffset at, CancellationToken ct)
    {
        switch (transition)
        {
            case T.Approve:
                // R7a F126b: approve starts the clock whenever the order has none yet (the type's approval setting may have changed
                // between create and approve); a clock started at create is never restarted
                var hasClock = await db.Set<WorkOrderClock>().AnyAsync(c => c.WorkOrderId == w.Id && c.RuleType == ResponseRuleType && c.State != CS.NotStarted, ct);
                if (ResponseClock.StartsNow(T.Approve, approvalApplies, hasClock)) await StartAsync(w, at, ct);
                break;
            case T.Hold:
                await ChangeAsync(w, at, WorkOrderEvents.ClockPaused, (s, count) => ResponseClock.Pause(s, at, count), reason, reasonText, false, ct);
                break;
            case T.Release:
                await ChangeAsync(w, at, WorkOrderEvents.ClockResumed, (s, _) => ResponseClock.Resume(s, at), null, null, false, ct);
                break;
            case T.Start:
                await ChangeAsync(w, at, WorkOrderEvents.ClockStopped, (s, count) => ResponseClock.Stop(s, at, count), null, null, true, ct);
                break;
            case T.Close:
                await deadlines.OnOrderClosedAsync(w, at, ct); // Run 4 R1b DC6/DC7: deadline clocks are satisfied by the close (the response clock stopped at start)
                break;
            case T.Cancel or T.Decline:
                await ChangeAsync(w, at, WorkOrderEvents.ClockStopped, (s, count) => ResponseClock.Stop(s, at, count), reason, reasonText, false, ct);
                await deadlines.OnOrderCancelledAsync(w, transition, at, ct); // review fix round 1 (F3): the open deadline clocks close with the order
                break;
        }
    }

    /// <summary>
    /// R7a F126a (spec 6.5): after the order's priority changed, a running or paused clock takes the new priority's target and keeps
    /// its counted time (remaining = new target - elapsed). A stopped or breached clock, a clock not started yet, or a new priority with
    /// no target is left as it is. Audited workorders.clock.retargeted on the clock row with the old and the new target (and logged).
    /// </summary>
    public async Task RetargetAsync(WorkOrder w, CancellationToken ct)
    {
        var row = await db.Set<WorkOrderClock>().SingleOrDefaultAsync(c => c.WorkOrderId == w.Id && c.RuleType == ResponseRuleType, ct);
        if (row is null || ToState(row) is not { } before) return;
        var setting = await db.Set<WorkOrderPrioritySetting>().AsNoTracking().SingleOrDefaultAsync(s => s.PriorityValueId == w.PriorityId, ct);
        var after = ResponseClock.Retarget(before, setting?.ResponseTargetMinutes);
        if (ReferenceEquals(after, before) || after.TargetMinutes == before.TargetMinutes) return;
        var oldPriority = row.PriorityValueId;
        var node = JsonNode.Parse(string.IsNullOrWhiteSpace(row.Parameters) ? "{}" : row.Parameters) as JsonObject ?? new JsonObject();
        node[TargetKey] = after.TargetMinutes;
        row.Parameters = node.ToJsonString();
        row.PriorityValueId = w.PriorityId;
        await db.SaveChangesAsync(ct);
        var count = await CounterAsync(w.SiteId, after.Basis, ct);
        var now = clock.UtcNow;
        var elapsed = Math.Round(ResponseClock.ElapsedMinutes(after, now, count), 2);
        var payload = new Dictionary<string, object?>
        {
            ["work_order_id"] = w.Id, ["number"] = w.Number, ["state"] = after.State, ["priority_id"] = w.PriorityId, ["target_minutes"] = after.TargetMinutes,
            ["elapsed_minutes"] = elapsed, ["remaining_minutes"] = Math.Round(ResponseClock.RemainingMinutes(after, now, count), 2), ["basis"] = after.Basis,
        };
        if (BulkOperationId is { } op) payload[WorkOrderService.BulkPayloadKey] = op;
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockRetargeted, WorkEntityTypes.Clock, row.Id,
            new { priority_id = oldPriority, target_minutes = before.TargetMinutes }, payload, "Priority changed: target recalculated from the elapsed counted time", SiteId: w.SiteId), ct);
        log.LogInformation("Work order {WorkOrderId} response clock retargeted {OldTarget} -> {NewTarget} minutes ({Elapsed} counted)", w.Id, before.TargetMinutes, after.TargetMinutes, elapsed);
    }

    /// <summary>R7a F123: the bulk run's id, carried on the retargeted event like the order's own events.</summary>
    internal Guid? BulkOperationId { get; set; }

    // ------------------------------------------------------------------------------------------------ view

    /// <summary>The clock as the work order view shows it, counted at the server's now.</summary>
    /// <summary>Run 4 R1b (scr-clk-wo-panel): the response clock and the deadline clocks of a visible order (the deadline read applies the site, 404).</summary>
    public async Task<WorkOrderClocksView> PanelAsync(Guid workOrderId, CancellationToken ct)
    {
        var list = await deadlines.ListAsync(workOrderId, ct);
        var w = await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == workOrderId, ct);
        return new WorkOrderClocksView(await ViewAsync(w, ct), list);
    }

    public async Task<WorkOrderClockView> ViewAsync(WorkOrder w, CancellationToken ct)
    {
        var row = await db.Set<WorkOrderClock>().AsNoTracking().SingleOrDefaultAsync(c => c.WorkOrderId == w.Id && c.RuleType == ResponseRuleType, ct);
        if (row is null || ToState(row) is not { } s) return WorkOrderClockView.None;
        var count = await CounterAsync(w.SiteId, s.Basis, ct);
        var remaining = s.State == CS.Breached ? 0m : Math.Round(ResponseClock.RemainingMinutes(s, clock.UtcNow, count), 2);
        return new WorkOrderClockView(s.State, s.StartedAt, s.TargetMinutes, remaining, s.BreachedAt, s.Basis, row.CalendarFallback, row.ResponseMetAt);
    }

    // ------------------------------------------------------------------------------------------------ the row

    private async Task StartAsync(WorkOrder w, DateTimeOffset at, CancellationToken ct)
    {
        var row = await db.Set<WorkOrderClock>().SingleOrDefaultAsync(c => c.WorkOrderId == w.Id && c.RuleType == ResponseRuleType, ct);
        if (row is not null && row.State != CS.NotStarted) return; // started once; never restarted
        var setting = await db.Set<WorkOrderPrioritySetting>().AsNoTracking().SingleOrDefaultAsync(s => s.PriorityValueId == w.PriorityId, ct);
        if (setting?.ResponseTargetMinutes is not { } target) return; // no target, no clock (spec 6.5 CL1 guard)
        var state = ResponseClock.Start(at, target, setting.ClockBasis)!;
        var fallback = setting.ClockBasis == ClockBases.Business && await business.CounterAsync(w.SiteId, ct) is null;

        if (row is null)
        {
            row = new WorkOrderClock { Id = Ids.New(), WorkOrderId = w.Id };
            db.Add(row);
        }

        row.PriorityValueId = w.PriorityId;
        row.RuleType = "minutes";
        row.Parameters = new JsonObject { [BasisKey] = setting.ClockBasis, [TargetKey] = target, [ActionKey] = setting.BreachAction }.ToJsonString();
        row.CalendarFallback = fallback;
        Apply(row, state);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockStarted, WorkEntityTypes.Clock, row.Id, new { state = CS.NotStarted },
            new
            {
                work_order_id = w.Id, number = w.Number, state = row.State, started_at = row.StartedAt, priority_id = w.PriorityId, target_minutes = target,
                basis = setting.ClockBasis, calendar_fallback = fallback, breach_action = setting.BreachAction,
            }, SiteId: w.SiteId), ct);
    }

    private async Task ChangeAsync(WorkOrder w, DateTimeOffset at, string action, Func<ResponseClockState, Func<DateTimeOffset, DateTimeOffset, decimal>?, ResponseClockState> step,
        ConfigListValue? reason, string? reasonText, bool responseMet, CancellationToken ct)
    {
        var row = await db.Set<WorkOrderClock>().SingleOrDefaultAsync(c => c.WorkOrderId == w.Id && c.RuleType == ResponseRuleType, ct);
        if (row is null || ToState(row) is not { } before) return;
        var after = step(before, await CounterAsync(w.SiteId, before.Basis, ct));
        if (after == before) return; // nothing to do (for example a hold after the clock stopped)
        var oldState = row.State;
        Apply(row, after);
        if (responseMet && row.ResponseMetAt is null && after.StoppedAt is not null) row.ResponseMetAt = after.StoppedAt;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(action, WorkEntityTypes.Clock, row.Id, new { state = oldState, counted_minutes = before.CountedMinutes },
            new
            {
                work_order_id = w.Id, number = w.Number, state = row.State, counted_minutes = row.CountedMinutes, target_minutes = after.TargetMinutes, basis = after.Basis,
                paused_at = row.State == CS.Paused ? row.PausedAt : null, resumed_at = action == WorkOrderEvents.ClockResumed ? row.ResumedAt : null,
                stopped_at = row.StoppedAt, response_met_at = row.ResponseMetAt, reason_id = reason?.Id, reason_code = reason?.Code, reason_text = reasonText,
            }, reasonText ?? reason?.Label, SiteId: w.SiteId), ct);
    }

    /// <summary>The counter of a basis at a site: null = wall minutes (wall basis, or business with no calendar).</summary>
    internal async Task<Func<DateTimeOffset, DateTimeOffset, decimal>?> CounterAsync(Guid siteId, string basis, CancellationToken ct) =>
        basis == ClockBases.Business ? await business.CounterAsync(siteId, ct) : null;

    /// <summary>The row as clock state; null when not started.</summary>
    internal static ResponseClockState? ToState(WorkOrderClock r)
    {
        if (r.State == CS.NotStarted || r.StartedAt is not { } started) return null;
        var p = Parameters(r);
        var running = r.State == CS.Running || (r.State == CS.Breached && r.StoppedAt is null);
        return new ResponseClockState(r.State, started, p.Target, p.Basis, r.CountedMinutes, running ? r.ResumedAt ?? started : null,
            r.State == CS.Paused ? r.PausedAt : null, r.StoppedAt, r.BreachedAt);
    }

    internal static void Apply(WorkOrderClock r, ResponseClockState s)
    {
        if (r.State == CS.Paused && s.State == CS.Running) r.ResumedAt = s.RunningSince; // CL3
        if (r.State == CS.NotStarted) r.ResumedAt = null;
        r.State = s.State;
        r.StartedAt = s.StartedAt;
        r.CountedMinutes = Math.Round(s.CountedMinutes, 2);
        r.PausedAt = s.PausedAt ?? r.PausedAt; // the last pause stays on the row after a resume
        r.StoppedAt = s.StoppedAt;
        r.BreachedAt = s.BreachedAt;
    }

    internal static (int Target, string Basis, string? Action) Parameters(WorkOrderClock r)
    {
        var node = JsonNode.Parse(string.IsNullOrWhiteSpace(r.Parameters) ? "{}" : r.Parameters) as JsonObject ?? new JsonObject();
        var target = node[TargetKey] is JsonValue t && t.TryGetValue<int>(out var v) ? v : throw new InvalidOperationException("The clock has no target snapshot.");
        var basis = node[BasisKey]?.GetValue<string>() ?? ClockBases.Wall;
        return (target, basis, node[ActionKey]?.GetValue<string>());
    }
}
