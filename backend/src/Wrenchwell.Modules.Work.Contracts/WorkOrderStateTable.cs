namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>The 11 work order status codes (Functional Spec Work Orders v1 section 6.1; CHECK-constrained in app.work_order).</summary>
public static class WorkOrderStatuses
{
    public const string Draft = "draft";
    public const string PendingApproval = "pending_approval";
    public const string Approved = "approved";
    public const string Planned = "planned";
    public const string Scheduled = "scheduled";
    public const string InProgress = "in_progress";
    public const string OnHold = "on_hold";
    public const string Completed = "completed";
    public const string Closed = "closed";
    public const string Cancelled = "cancelled";
    public const string Declined = "declined";

    /// <summary>In lifecycle order (the order screens list them in).</summary>
    public static readonly string[] All = [Draft, PendingApproval, Approved, Planned, Scheduled, InProgress, OnHold, Completed, Closed, Cancelled, Declined];

    /// <summary>A sealed order takes no office edits (closed: addenda only; cancelled and declined are terminal).</summary>
    public static bool IsSealed(string status) => status is Closed or Cancelled or Declined;
}

/// <summary>The transition codes of spec 6.1 (WO1 to WO17).</summary>
public static class WorkOrderTransitions
{
    public const string Create = "create";
    public const string Submit = "submit";
    public const string Approve = "approve";
    public const string Decline = "decline";
    public const string Plan = "plan";
    public const string Schedule = "schedule";
    public const string Unschedule = "unschedule";
    public const string Start = "start";
    public const string Hold = "hold";
    public const string Release = "release";
    public const string Complete = "complete";
    public const string Return = "return";
    public const string Close = "close";
    public const string Reopen = "reopen";
    public const string Cancel = "cancel";
    public const string Import = "import";

    /// <summary>The transitions the R1a endpoint executes; return, close, reopen (Closeout rounds) and import (import round) answer 409.</summary>
    public static readonly string[] ExecutedInR1a = [Submit, Approve, Decline, Plan, Schedule, Unschedule, Start, Hold, Release, Complete, Cancel];
}

/// <summary>The four fixed closeout levels (decision D1; codes fixed, labels editable).</summary>
public static class CloseoutLevels
{
    public const string Routine = "routine";
    public const string Breakdown = "breakdown";
    public const string SafetyCritical = "safety_critical";
    public const string RegulatedInspection = "regulated_inspection";

    public static readonly string[] All = [Routine, Breakdown, SafetyCritical, RegulatedInspection];
}

/// <summary>
/// One row of the state table: the transition, the statuses it leaves from (empty for create and import), the status it
/// lands on (null for release, which returns to the stored prior status) and its audit event.
/// </summary>
public sealed record WorkOrderTransition(string Transition, IReadOnlyList<string> From, string? To, string Event);

/// <summary>
/// The pure work order state table (spec 6.1, the accepted A9 matrix; UI Standard section 11). No guard, permission or
/// configuration lives here: the service applies those. Any pair not in the table is refused (409 wo_invalid_transition).
/// </summary>
public static class WorkOrderStateTable
{
    private static readonly string[] Open =
    [
        WorkOrderStatuses.Draft, WorkOrderStatuses.PendingApproval, WorkOrderStatuses.Approved, WorkOrderStatuses.Planned, WorkOrderStatuses.Scheduled,
        WorkOrderStatuses.InProgress, WorkOrderStatuses.OnHold,
    ];

    public static IReadOnlyList<WorkOrderTransition> Rows { get; } =
    [
        new(WorkOrderTransitions.Create, [], WorkOrderStatuses.Draft, WorkOrderEvents.Created), // WO1
        new(WorkOrderTransitions.Submit, [WorkOrderStatuses.Draft], WorkOrderStatuses.PendingApproval, WorkOrderEvents.Submitted), // WO2
        new(WorkOrderTransitions.Approve, [WorkOrderStatuses.Draft, WorkOrderStatuses.PendingApproval], WorkOrderStatuses.Approved, WorkOrderEvents.Approved), // WO3, WO4, WO18
        new(WorkOrderTransitions.Decline, [WorkOrderStatuses.PendingApproval], WorkOrderStatuses.Declined, WorkOrderEvents.Declined), // WO5
        new(WorkOrderTransitions.Plan, [WorkOrderStatuses.Approved], WorkOrderStatuses.Planned, WorkOrderEvents.Planned), // WO6
        new(WorkOrderTransitions.Schedule, [WorkOrderStatuses.Approved, WorkOrderStatuses.Planned], WorkOrderStatuses.Scheduled, WorkOrderEvents.Scheduled), // WO7
        new(WorkOrderTransitions.Unschedule, [WorkOrderStatuses.Scheduled], WorkOrderStatuses.Planned, WorkOrderEvents.Unscheduled), // WO8
        new(WorkOrderTransitions.Start, [WorkOrderStatuses.Approved, WorkOrderStatuses.Planned, WorkOrderStatuses.Scheduled], WorkOrderStatuses.InProgress, WorkOrderEvents.Started), // WO9
        new(WorkOrderTransitions.Hold, [WorkOrderStatuses.Approved, WorkOrderStatuses.Planned, WorkOrderStatuses.Scheduled, WorkOrderStatuses.InProgress], WorkOrderStatuses.OnHold, WorkOrderEvents.Held), // WO10
        new(WorkOrderTransitions.Release, [WorkOrderStatuses.OnHold], null, WorkOrderEvents.Released), // WO11: back to the prior status
        new(WorkOrderTransitions.Complete, [WorkOrderStatuses.InProgress], WorkOrderStatuses.Completed, WorkOrderEvents.Completed), // WO12
        new(WorkOrderTransitions.Return, [WorkOrderStatuses.Completed], WorkOrderStatuses.InProgress, WorkOrderEvents.Returned), // WO13
        new(WorkOrderTransitions.Close, [WorkOrderStatuses.Completed], WorkOrderStatuses.Closed, WorkOrderEvents.Closed), // WO14
        new(WorkOrderTransitions.Reopen, [WorkOrderStatuses.Closed], WorkOrderStatuses.InProgress, WorkOrderEvents.Reopened), // WO15
        new(WorkOrderTransitions.Cancel, Open, WorkOrderStatuses.Cancelled, WorkOrderEvents.Cancelled), // WO16
        new(WorkOrderTransitions.Import, [], WorkOrderStatuses.Closed, WorkOrderEvents.Imported), // WO17
        new(WorkOrderTransitions.Import, [], WorkOrderStatuses.Cancelled, WorkOrderEvents.Imported), // WO17
    ];

    /// <summary>
    /// Whether <paramref name="transition"/> may leave <paramref name="from"/>; <paramref name="to"/> is the target, null for
    /// release (the stored prior status). Unknown or empty codes are refused, never thrown. Codes are case-sensitive.
    /// </summary>
    public static bool TryGet(string from, string transition, out string? to)
    {
        foreach (var r in Rows)
        {
            if (r.Transition == transition && r.From.Contains(from))
            {
                to = r.To;
                return true;
            }
        }

        to = null;
        return false;
    }

    /// <summary>The transitions that may leave the status (none for closed except reopen; none for cancelled and declined).</summary>
    public static IReadOnlyList<string> AllowedFrom(string status) =>
        [.. Rows.Where(r => r.From.Contains(status)).Select(r => r.Transition).Distinct()];

    /// <summary>The audit event of a transition code (null when the code is unknown).</summary>
    public static string? EventOf(string transition) => Rows.FirstOrDefault(r => r.Transition == transition)?.Event;
}

/// <summary>
/// The work order audit event catalog (three segments workorders.entity.transition, UI Standard section 11; fork F10:
/// spec names win over entry names, so "released", never "resumed").
/// </summary>
public static class WorkOrderEvents
{
    public const string Created = "workorders.workorder.created";
    public const string Submitted = "workorders.workorder.submitted";
    public const string Approved = "workorders.workorder.approved";
    public const string Declined = "workorders.workorder.declined";
    public const string Planned = "workorders.workorder.planned";
    public const string Scheduled = "workorders.workorder.scheduled";
    public const string Unscheduled = "workorders.workorder.unscheduled";
    public const string Started = "workorders.workorder.started";
    public const string Held = "workorders.workorder.held";
    public const string Released = "workorders.workorder.released";
    public const string Completed = "workorders.workorder.completed";
    public const string Returned = "workorders.workorder.returned";
    public const string Closed = "workorders.workorder.closed";
    public const string Reopened = "workorders.workorder.reopened";
    public const string Cancelled = "workorders.workorder.cancelled";
    public const string Imported = "workorders.workorder.imported";
    public const string Exported = "workorders.workorder.exported"; // R7a F124: the list CSV (filter summary and row count, never the rows)
    public const string Printed = "workorders.workorder.printed"; // R7a F125: the print view was opened (the R6 gap)
    public const string AccessRefused = "workorders.workorder.access_refused"; // R7a F127: a QR link opened without work_orders.view
    public const string ModeChangeRefused = "workorders.workorder.mode_change_refused"; // Run 4 R1b CO-2 AC4 (I-6): a lower mode after the start was refused (RS: new name)
    public const string BrokeInOverridden = "workorders.workorder.broke_in_overridden"; // R7a F128: old, new, reason, user
    public const string ImportCompleted = "workorders.import.completed"; // R7a F130: one per committed historical import (counts, file name)
    public const string FieldChanged = "workorders.workorder.field_changed";
    public const string SafetyFlagged = "workorders.workorder.safety_flagged";
    public const string SafetyOverride = "workorders.workorder.safety_override";
    public const string FollowUpCreated = "workorders.workorder.follow_up_created"; // R4a F57: on the child order made from a failed step
    public const string TypeCreated = "workorders.type.created";
    public const string TypeUpdated = "workorders.type.updated";
    public const string StatusHidden = "workorders.status.hidden";
    public const string StatusShown = "workorders.status.shown";
    public const string StatusRelabelled = "workorders.status.relabelled";
    public const string ReasonCreated = "workorders.reason.created";
    public const string ReasonRetired = "workorders.reason.retired";

    // R1b response clock (spec 6.5 CL1 to CL5): written on the clock row (entity work_order_clock), in the same transaction as the order's transition
    public const string ClockStarted = "workorders.clock.started";
    public const string ClockPaused = "workorders.clock.paused";
    public const string ClockResumed = "workorders.clock.resumed";
    public const string ClockStopped = "workorders.clock.stopped";
    public const string ClockBreached = "workorders.clock.breached";
    public const string ClockEscalationFallback = "workorders.escalation.fallback"; // Gate 4 CSE-12: an unset named-role setting fell back (its own name: the workorders.clock.* family is closed, Run 4 R1b)
    public const string ClockRetargeted = "workorders.clock.retargeted"; // R7a F126a: a priority change recalculated a running target (old and new target)

    // R1b priority settings (scr-wom-priority-list)
    public const string PriorityUpdated = "workorders.priority.updated";

    // R2b WOM-40 (F38): the custom fields a work order type requires at create, start or closeout
    public const string CustomFieldRequirementUpdated = "workorders.customfield.requirement_updated";

    // R3b WOM-09 / WOM-11 (spec 6.2 AS1-AS5): written on the assignment row (entity work_order_assignment), so the order keeps
    // exactly one workorders.workorder.* event per step
    public const string AssignmentAssigned = "workorders.assignment.assigned";
    public const string AssignmentPicked = "workorders.assignment.picked";
    public const string AssignmentReleased = "workorders.assignment.released";
    public const string AssignmentReassigned = "workorders.assignment.reassigned";
    public const string AssignmentAssigneeDeactivated = "workorders.assignment.assignee_deactivated";

    // R3b WOM-34 (spec 6.3 AP1-AP7): written on the approval row (entity work_order_approval)
    public const string ApprovalRequested = "workorders.approval.requested";
    public const string ApprovalApproved = "workorders.approval.approved";
    public const string ApprovalDeclined = "workorders.approval.declined";
    public const string ApprovalExempted = "workorders.approval.exempted";
    public const string ApprovalLapsed = "workorders.approval.lapsed";
}

/// <summary>Stable refusal codes (top-level "code" of the problem body).</summary>
public static class WorkOrderCodes
{
    public const string InvalidTransition = "wo_invalid_transition";
    public const string Sealed = "wo_sealed";
    public const string ReasonRequired = "reason_required";
    public const string ReasonInvalid = "reason_invalid";
    public const string ReasonTextRequired = "reason_text_required";
    public const string ApprovalNotRequired = "approval_not_required";
    public const string ApprovalRequired = "approval_required";
    public const string ScheduledStartRequired = "scheduled_start_required";
    public const string ScheduleUsePlanning = "schedule_use_planning"; // Gate 4 G4-C1: PM orders and freeze-rule sites schedule through planning
    public const string LateReasonRequired = "late_reason_required";
    public const string OccurredInFuture = "occurred_in_future";
    public const string ClientIdConflict = "client_id_conflict";
    public const string InvalidId = "invalid_id";
    public const string SafetyOverrideSelf = "safety_override_self";
    public const string ModeSetAtStart = "wo_mode_set_at_start"; // Run 4 R1b CO-2 (I-6)
    public const string StatusNeeded = "status_needed";
    public const string ReasonSystem = "reason_system";

    // R2b WOM-40 (F38)
    public const string CustomFieldRequired = "custom_field_required";
    public const string CustomFieldRequiredAtStart = "custom_field_required_at_start";
    public const string CustomFieldInvalid = "custom_field_invalid";

    // R3b WOM-09, WOM-11, WOM-34 (F47-F49)
    public const string AlreadyTaken = "wo_already_taken";
    public const string NotInQueue = "wo_not_in_queue";
    public const string InProgress = "wo_in_progress";
    public const string AssignmentNotActive = "assignment_not_active";
    public const string Forbidden = "forbidden";
    public const string QualificationWarning = "qualification_warning";
    public const string StartNeedsAssignee = "wo_start_not_assignee";
    public const string ReapprovalPending = "reapproval_pending";
    public const string ReapprovalDeclined = "reapproval_declined";
    public const string ExemptionNotConfigured = "exemption_not_configured";
    public const string ExemptionNotEmergency = "exemption_not_emergency";
    public const string ApproveOwnOrder = "approve_own_order";
    public const string NoOpenApproval = "no_open_approval";
}

/// <summary>The audit entity types of the Work module.</summary>
public static class WorkEntityTypes
{
    public const string WorkOrder = "work_order";
    public const string Type = "work_order_type";
    public const string StatusSetting = "work_order_status_setting";
    public const string Reason = "work_order_reason";
    public const string Clock = "work_order_clock";
    public const string ClockExtension = "work_order_clock_extension"; // Run 7 CO-R7-13 (CSE-R6-30): extension rows, forward only
    public const string ClockCorrection = "work_order_clock_correction"; // Run 7 CO-R7-13 (CSE-R6-30): correction rows, forward only
    public const string Priority = "work_order_priority";
    public const string CustomFieldRequirement = "custom_field_type_requirement";
    public const string Assignment = "work_order_assignment"; // R3b
    public const string Approval = "work_order_approval"; // R3b
}
