namespace Wrenchwell.Modules.Work.Contracts;

// Run 4 R6a (Functional Spec Planning v1 sections 6.3, 12; fork K102): the schedule command of Modules.Scheduling reaches the order through this
// port (the module-reference rule: Scheduling never references Work types). The Run 3 state table stays the owner of the status step: WO7
// schedule from Approved or Planned, WO8 unschedule from Scheduled, with their workorders.workorder.scheduled / unscheduled events; a move of an
// order already Scheduled (or In progress, On hold) changes only its window. The assignee goes through the Run 3 assignment path
// (workorders.assignment.* events). Scheduling has already checked scope, scheduling.move and the guards; the port does not check them again.

/// <summary>
/// Schedule an order: <see cref="Start"/> and <see cref="End"/> (scheduled_end = start + duration, D15); <see cref="AssigneeUserId"/> /
/// <see cref="AssigneeTeamId"/> replace the live assignee of the same kind (null = assignment unchanged).
/// </summary>
public sealed record ApplySchedule(Guid WorkOrderId, DateTimeOffset Start, DateTimeOffset End, Guid? AssigneeUserId, Guid? AssigneeTeamId, string? ReasonText);

/// <summary>
/// The order after the port: its status, row version and whether the Run 3 status step ran. R6b (K119): <see cref="ReadinessForceCleared"/> is true when a reschedule cleared the order's force-ready override.
/// <see cref="QualificationWarnings"/> are the WOM-11 warning codes recorded on a new person assignment row (K125; warning only).
/// </summary>
public sealed record AppliedSchedule(Guid WorkOrderId, string Status, int RowVersion, bool Transitioned, bool ReadinessForceCleared = false,
    IReadOnlyList<string>? QualificationWarnings = null);

public interface IWorkOrderSchedulePort
{
    Task<AppliedSchedule> ScheduleAsync(ApplySchedule request, CancellationToken ct = default);

    /// <summary>WO8: the order leaves Scheduled (start and end cleared).</summary>
    Task<AppliedSchedule> UnscheduleAsync(Guid workOrderId, string? reasonText, CancellationToken ct = default);

    /// <summary>K105 / FZ3: the derived break-in (work_order.broke_into_schedule = true); the planner override route keeps work_orders.override (K110).</summary>
    Task MarkBrokeInAsync(Guid workOrderId, CancellationToken ct = default);
}
