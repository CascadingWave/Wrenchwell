using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Automation.Contracts;

/// <summary>One entry of the trigger registry: the event code, its words, whether the job host synthesises it, and the record it is about.</summary>
/// Run 14 R7 (REF-70, F1466): <paramref name="NotifyOnly"/> marks a trigger whose rules may hold notify actions only (refused 422 at save otherwise).
public sealed record TriggerEventInfo(string Code, string Label, bool Synthetic, string SubjectType, bool NotifyOnly = false);

/// <summary>
/// The ONE registry of trigger events (Run 4 R7; Functional Spec Automation v1 section 6.3, Addendum D14, fork K133). Every non-synthetic entry
/// is an audit event that an existing module already writes in the same transaction as its state change (the engine reads the audit stream
/// since its cursor), named through that module's constant; a structural test asserts each one exists outside the Automation module. The
/// synthetic events are produced by the job host in site-local time, once per (record, threshold, local date) with a deterministic id.
/// Omitted, with reason (K133 gap list): meters.reading.threshold_crossed (no meter threshold-crossing source exists on disk; the PM meter
/// triggers evaluate readings inside the PM generator and write no crossing event) and parts or stock events (Run 5).
/// </summary>
public static class AutomationTriggerEvents
{
    public const string WorkOrderCreated = WorkOrderEvents.Created;
    public const string WorkOrderApproved = WorkOrderEvents.Approved;
    public const string WorkOrderCompleted = WorkOrderEvents.Completed;
    public const string WorkOrderHeld = WorkOrderEvents.Held;
    public const string ChecklistStepFailed = ChecklistEvents.StepFailed;
    public const string AssetStatusChanged = "asset.status_changed";
    public const string InspectionFailed = SchedulingEvents.InspectionFailed;
    public const string PmCycleMissed = SchedulingEvents.CycleMissed;
    public const string ScheduleFreezeBreakIn = SchedulingEvents.ScheduleFreezeBreakIn;
    public const string RequestConverted = RequestEvents.Converted;

    public const string SyntheticOverdue = "synthetic.workorder.overdue";
    public const string SyntheticOnHoldAge = "synthetic.workorder.on_hold_age";
    public const string SyntheticRepeatFailure = "synthetic.workorder.repeat_failure";
    public const string SyntheticDowntime = "synthetic.asset.downtime_over_threshold";

    /// <summary>Run 14 R7 (REF-70-AC1, F1466): an overdue regulated review-task clock (synthesised by the engine; notify only, subject a clock).</summary>
    public const string RegulatedClockOverdue = RegulatedClockTriggers.Overdue;

    /// <summary>The subject kinds a trigger can be about (the audit entity type of the event row).</summary>
    public const string SubjectWorkOrder = "work_order";
    public const string SubjectAsset = "asset";
    public const string SubjectInspection = "inspection_instance";
    public const string SubjectPmCycle = "pm_cycle";

    /// <summary>Run 14 R7: a deadline clock (the evaluator knows no facts of it, so it is a regulated record there: notify only, fail closed).</summary>
    public const string SubjectClock = WorkEntityTypes.Clock;

    /// <summary>
    /// Gate 4 G4-B10: the ONE mapping from the audit row's entity type to the subject type the evaluator's facts switch reads. The scheduling
    /// module audits inspections as "inspection" and PM cycles as "pmcycle"; every other entity type passes through unchanged (an entity type the
    /// evaluator does not know is treated as regulated there: fail closed).
    /// </summary>
    public static string SubjectTypeOf(string auditEntityType) => auditEntityType switch
    {
        SchedulingEntityTypes.Inspection => SubjectInspection,
        SchedulingEntityTypes.PmCycle => SubjectPmCycle,
        _ => auditEntityType,
    };

    /// <summary>The registry in the order the form lists it.</summary>
    public static readonly IReadOnlyList<TriggerEventInfo> All =
    [
        new(WorkOrderCreated, "Work order created", false, SubjectWorkOrder),
        new(WorkOrderApproved, "Work order approved", false, SubjectWorkOrder),
        new(WorkOrderCompleted, "Work order completed", false, SubjectWorkOrder),
        new(WorkOrderHeld, "Work order put on hold", false, SubjectWorkOrder),
        new(ChecklistStepFailed, "Checklist step failed", false, SubjectWorkOrder),
        new(AssetStatusChanged, "Asset status changed", false, SubjectAsset),
        new(InspectionFailed, "Inspection failed", false, SubjectInspection),
        new(PmCycleMissed, "PM cycle missed", false, SubjectPmCycle),
        new(ScheduleFreezeBreakIn, "Work broke into a frozen week", false, SubjectWorkOrder),
        new(RequestConverted, "Request converted to a work order", false, "work_request"),
        new(SyntheticOverdue, "Work order overdue", true, SubjectWorkOrder),
        new(SyntheticOnHoldAge, "Work order on hold too long", true, SubjectWorkOrder),
        new(SyntheticRepeatFailure, "Repeat failure on the same asset", true, SubjectWorkOrder),
        new(SyntheticDowntime, "Asset down longer than the threshold", true, SubjectAsset),
        new(RegulatedClockOverdue, "Refrigerant clock overdue (notify only)", true, SubjectClock, NotifyOnly: true),
    ];

    public static TriggerEventInfo? Find(string? code) => code is null ? null : All.FirstOrDefault(e => e.Code == code);

    public static bool IsAuditEvent(string code) => All.Any(e => e.Code == code && !e.Synthetic);

    public static IReadOnlyList<string> AuditCodes => [.. All.Where(e => !e.Synthetic).Select(e => e.Code)];
}
