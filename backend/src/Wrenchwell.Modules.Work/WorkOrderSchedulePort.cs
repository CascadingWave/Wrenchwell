using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using A = Wrenchwell.Modules.Work.Contracts.WorkOrderAssignmentStates;
using R = Wrenchwell.Modules.Work.Contracts.WorkOrderAssignmentRules;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;
using T = Wrenchwell.Modules.Work.Contracts.WorkOrderTransitions;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 4 R6a (Planning spec 6.3, 12; K102): the schedule port of Modules.Scheduling. The status step is the Run 3 one (WO7 schedule from
/// Approved or Planned, WO8 unschedule from Scheduled) through <see cref="CommitTransitionAsync"/>, so the order keeps its status event, its
/// workorders.workorder.scheduled / unscheduled audit event, the clock side, the listeners and the status notices; a move of an order that is
/// already Scheduled, In progress or On hold changes only its window (no second status event; the decision is scheduling.schedulechange.moved).
/// scheduled_end = start + duration is written here (spec 6.3: the NET-NEW scheduled_end write path, CHECK end >= start of M030). The assignee
/// goes through the Run 3 assignment rows (AS1 guards; a different live person or crew is superseded, workorders.assignment.* events and the
/// Run 3 assignment notice). Scope, scheduling.move and the planning guards are the caller's (checked before the port is called).
/// </summary>
public sealed partial class WorkOrderService : IWorkOrderSchedulePort
{
    private static readonly string[] WindowOnlyStatuses = [S.Scheduled, S.InProgress, S.OnHold];

    async Task<AppliedSchedule> IWorkOrderSchedulePort.ScheduleAsync(ApplySchedule request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var w = await db.Set<WorkOrder>().SingleOrDefaultAsync(x => x.Id == request.WorkOrderId, ct) ?? throw new NotFoundException(Entity);
        if (request.End < request.Start) throw new ValidationException("durationHours", "The end cannot be before the start.");
        // Run 9 R4-FIX3 R9-F17: the block check of the assignment path (409 qualification_required) runs before anything is written, so a
        // refused assignee leaves the order unscheduled and writes no assignment row
        if (request.AssigneeUserId is { } assignee && (w.Status is S.Approved or S.Planned || WindowOnlyStatuses.Contains(w.Status)))
            await EnsureScheduledAssigneeNotBlockedAsync(w, assignee, ct);
        var transitioned = false;
        // R6b (K119): a reschedule (an order already on the schedule moved to another start) clears the force-ready override; the
        // first scheduling of a forced order keeps it. Written with the window, so the order's row version moves once.
        var forceCleared = w.ScheduledStart is { } was && was != request.Start && w.ReadinessForcedAt is not null;
        if (forceCleared)
        {
            w.ReadinessForcedAt = null;
            w.ReadinessForcedBy = null;
            w.ReadinessForcedReason = null;
        }

        if (w.Status is S.Approved or S.Planned)
        {
            var rulesNow = await RulesOfAsync(w, ct);
            var now = clock.UtcNow;
            w.ScheduledEnd = request.End;
            await CommitTransitionAsync(w, T.Schedule, S.Scheduled, await TimingAsync(null, null, now, ct), now, null, null, rulesNow.ApprovalApplies, false, ct,
                request.Start);
            transitioned = true;
        }
        else if (WindowOnlyStatuses.Contains(w.Status))
        {
            w.ScheduledStart = request.Start;
            w.ScheduledEnd = request.End;
            await db.SaveChangesAsync(ct);
        }
        else
        {
            throw new CodedException(409, "wo_not_schedulable", "This work order cannot be scheduled in its current status.");
        }

        var warned = await ScheduleAssigneeAsync(w, request.AssigneeUserId, request.AssigneeTeamId, ct);
        log.LogInformation("Work order {WorkOrderId} scheduled (status step {Transitioned})", w.Id, transitioned);
        return new AppliedSchedule(w.Id, w.Status, w.RowVersion, transitioned, forceCleared, warned);
    }

    async Task<AppliedSchedule> IWorkOrderSchedulePort.UnscheduleAsync(Guid workOrderId, string? reasonText, CancellationToken ct)
    {
        var w = await db.Set<WorkOrder>().SingleOrDefaultAsync(x => x.Id == workOrderId, ct) ?? throw new NotFoundException(Entity);
        if (w.Status == S.Scheduled)
        {
            var rulesNow = await RulesOfAsync(w, ct);
            var now = clock.UtcNow;
            await CommitTransitionAsync(w, T.Unschedule, S.Planned, await TimingAsync(null, null, now, ct), now, null, Clean(reasonText), rulesNow.ApprovalApplies, false, ct);
            return new AppliedSchedule(w.Id, w.Status, w.RowVersion, true);
        }

        if (w.Status is S.Approved or S.Planned && w.ScheduledStart is not null)
        {
            w.ScheduledStart = null;
            w.ScheduledEnd = null;
            await db.SaveChangesAsync(ct);
            return new AppliedSchedule(w.Id, w.Status, w.RowVersion, false);
        }

        throw new CodedException(409, "wo_not_schedulable", "Only a scheduled work order that has not started can be taken off the schedule.");
    }

    async Task IWorkOrderSchedulePort.MarkBrokeInAsync(Guid workOrderId, CancellationToken ct)
    {
        var w = await db.Set<WorkOrder>().SingleOrDefaultAsync(x => x.Id == workOrderId, ct) ?? throw new NotFoundException(Entity);
        if (w.BrokeIntoSchedule == true) return;
        w.BrokeIntoSchedule = true;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The scheduled assignee through the Run 3 rows: a person (or crew) already live stays; otherwise the AS1 guards apply (422 with the refusal
    /// code), every other live row of the same kind is superseded and a new row is assigned (workorders.assignment.reassigned when one was
    /// replaced, else .assigned). Qualification warnings are shown by the preview and never block here (D6: a warning, not a block); R6b
    /// (K125, PLN-15 AC2): a new person row records the WOM-11 warning codes of the order's required qualifications (returned).
    /// </summary>
    private async Task<IReadOnlyList<string>> ScheduleAssigneeAsync(WorkOrder w, Guid? user, Guid? team, CancellationToken ct)
    {
        IReadOnlyList<string> warned = [];
        if (user is null && team is null) return warned;
        if (R.AssignRefusal(w.Status) is { } sealedCode) throw new CodedException(409, sealedCode, "This work order is closed, cancelled or declined and cannot be assigned.");
        var rows = await db.Set<WorkOrderAssignment>().Where(a => a.WorkOrderId == w.Id && a.State == A.Active).ToListAsync(ct);
        var live = rows.Select(Snapshot).Where(R.IsLive).ToList();
        if (user is { } u && !live.Any(r => r.UserId == u))
        {
            if (await PersonRefusalAsync(w, u, live, ct) is { } refusal) throw new CodedException(422, refusal.Code, refusal.Message, new Dictionary<string, object?> { ["field"] = "assigneeUserId" });
            var required = await RequiredQualificationsAsync(w, ct);
            List<AssignmentWarning> warnings = required.None ? [] : Warnings(await CheckRequiredAsync(u, required, ct));
            var row = await ReplaceAssigneeAsync(w, rows.Where(r => r.AssigneeUserId != null).ToList(), u, null, ct, warnings);
            warned = row.WarningCodes;
        }

        if (team is { } t && !live.Any(r => r.TeamId == t))
        {
            if (await TeamRefusalAsync(w, t, live, ct) is { } refusal) throw new CodedException(422, refusal.Code, refusal.Message, new Dictionary<string, object?> { ["field"] = "assigneeTeamId" });
            await ReplaceAssigneeAsync(w, rows.Where(r => r.AssigneeTeamId != null).ToList(), null, t, ct);
        }

        return warned;
    }

    /// <summary>
    /// Run 9 R4-FIX3 R9-F17: a person not already live on the order is refused (409 qualification_required) when a block requirement row of the
    /// order names a qualification type they lack, exactly as the assignment path refuses it (the R4-FIX2 R4-2 helpers; warn rows still only warn).
    /// </summary>
    private async Task EnsureScheduledAssigneeNotBlockedAsync(WorkOrder w, Guid user, CancellationToken ct)
    {
        if ((await SnapshotsAsync(w.Id, ct)).Any(r => R.IsLive(r) && r.UserId == user)) return; // stays, as ScheduleAssigneeAsync keeps a live person
        var required = await RequiredQualificationsAsync(w, ct);
        if (required.Blocks.Count == 0 || required.Types.Count == 0) return;
        EnsureNotBlocked(Warnings(await CheckRequiredAsync(user, required, ct)), required.Blocks);
    }

    private async Task<WorkOrderAssignment> ReplaceAssigneeAsync(WorkOrder w, List<WorkOrderAssignment> replaced, Guid? user, Guid? team, CancellationToken ct,
        IReadOnlyList<AssignmentWarning>? warnings = null)
    {
        foreach (var old in replaced)
        {
            old.State = A.Superseded;
            old.SupersededAt = clock.UtcNow;
            old.SupersededBy = ActorUserId;
        }

        if (replaced.Count > 0) await db.SaveChangesAsync(ct);
        var row = NewRow(w.Id, user, team, WorkOrderAssignmentValues.OriginAssign, warnings ?? [], null);
        db.Add(row);
        await SaveAssignmentsAsync(ct);
        var first = replaced.FirstOrDefault();
        await AssignmentAuditAsync(first is null ? WorkOrderEvents.AssignmentAssigned : WorkOrderEvents.AssignmentReassigned, row, w,
            first is null ? null : new { assignment_id = first.Id, assignee_user_id = first.AssigneeUserId, assignee_team_id = first.AssigneeTeamId, state = A.Active }, null, ct);
        await NotifyAssigneeAsync(w, row, "Assigned to you", ct);
        return row;
    }
}
