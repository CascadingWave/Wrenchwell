namespace Wrenchwell.Modules.Refrigerant.Contracts;

/// <summary>
/// Run 14 R4 (Functional Spec Refrigerant R4 section 7; REF-36 to REF-47): the refrigerant events of the round (the clocks.* events are Work's,
/// ClockEvents in Wrenchwell.Modules.Work.Contracts). Three segments; rows in docs/audit/event-catalog.md "Run 14 R4".
/// </summary>
public static class RefrigerantR4Events
{
    public const string ExceedanceCreated = "refrigerant.exceedance.created";
    public const string ConfirmTaskOpened = "refrigerant.exceedance.confirm_task_opened";
    public const string ConfirmDismissed = "refrigerant.exceedance.confirm_dismissed";
    public const string StartRecordChanged = "refrigerant.exceedance.start_record_changed";
    public const string DecisionRecorded = "refrigerant.exceedance.decision_recorded";
    public const string AdditionFlagged = "refrigerant.exceedance.addition_flagged";
    public const string FollowupPassed = "refrigerant.exceedance.followup_passed";
    public const string FollowupFailed = "refrigerant.exceedance.followup_failed";
    public const string OutcomeFailed = "refrigerant.exceedance.outcome_failed";
    public const string ActionRefused = "refrigerant.exceedance.action_refused";
    public const string PlanTriggerRecorded = "refrigerant.exceedance.plan_trigger_recorded";
    public const string RequestCreated = "refrigerant.extension.request_created";
    public const string DeliveryRecorded = "refrigerant.extension.delivery_recorded";
    public const string EstimateChanged = "refrigerant.extension.estimate_changed";
    public const string SubmissionRecorded = "refrigerant.extension.submission_recorded";
    public const string RestatementSwept = "refrigerant.exceedance.restatement_swept";

    public static readonly string[] All =
    [
        ExceedanceCreated, ConfirmTaskOpened, ConfirmDismissed, StartRecordChanged, DecisionRecorded, AdditionFlagged, FollowupPassed, FollowupFailed, OutcomeFailed, ActionRefused,
        PlanTriggerRecorded, RequestCreated, DeliveryRecorded, EstimateChanged, SubmissionRecorded, RestatementSwept,
    ];
}

/// <summary>Run 14 R4 (spec 2.1): the notification types of the round (pack content codes the module names).</summary>
public static class RefrigerantR4Notices
{
    public const string ExceedanceCreated = "ref_exceedance_created";
    public const string ConfirmExceedance = "ref_confirm_exceedance";
    public const string StartCorrected = "ref_clock_start_corrected";
    public const string UnderReview = "ref_clock_under_review";
    public const string OutcomeFailed = "ref_outcome_failed";
    public const string AddedBeforeTest = "ref_addition_before_test";
}

/// <summary>Run 14 R4 (spec 5): the refusal and warning codes of the round.</summary>
public static class RefrigerantR4Codes
{
    public const string RunNotExceeds = "run_not_exceeds";
    public const string RunNotFound = "run_not_found";
    public const string AlreadyDecided = "already_decided";
    public const string DecisionNotAllowed = "decision_not_allowed";
    public const string OpenDuplicate = "open_duplicate";
    public const string TemplateNotInPack = "template_not_in_pack";
    public const string TaskNotOpen = "task_not_open";
    public const string ConditionInvalid = "condition_invalid";
    public const string NotComponents = "condition_not_components";
    public const string OpenRequest = "open_request_for_condition";
    public const string LeaksUnresolved = "leaks_unresolved";
    public const string DuplicateSubmission = "duplicate_submission";
    public const string BeyondCap = "beyond_cap";
    public const string NoClockMoved = "no_clock_moved";
}

/// <summary>Run 14 R4 (spec 2.2, 2.3, H6): the content codes of the round's records, entries, decisions and work order templates (pack content).</summary>
public static class RefrigerantR4Values
{
    public const string ExceedanceType = "refrigerant_exceedance";
    public const string RequestType = "refrigerant_extension_request";
    public const string ConfirmTemplate = "ref.exceedance_confirm";
    public const string ConfirmClock = "ref.exceedance_confirm_window";

    public const string KindLeak = "leak";
    public const string KindInitialTest = "initial_test";
    public const string KindFollowupTest = "followup_test";
    public const string KindAdditionWarning = "addition_warning";
    public const string KindDecision = "decision";
    public const string KindOutcome = "outcome";
    public const string KindDelivery = "delivery";
    public const string KindEstimateChange = "estimate_change";
    public const string KindSubmission = "submission";
    public const string NotMovedLate = "late";
    public const string NotMovedNoWindow = "no_judging_window";

    public const string Held = "held";
    public const string Failed = "failed";
    public const string LeakIdentified = "identified";
    public const string LeakRepaired = "repaired";
    public const string LeakNotRepaired = "not_repaired";
    public const string WarningOpen = "open";
    public const string DecisionApproved = "approved";
    public const string DecisionRejected = "rejected";
    public const string AddedBeforeInitialTest = "added_before_initial_test";

    public const string ShutdownRequired = "shutdown_required";
    public const string ShutdownNotRequired = "shutdown_not_required";
    public const string StartRecordNotApplicable = "start_record_not_applicable";
    public const string StartRecordKeep = "start_record_keep";
    public const string StartRecordMove = "start_record_move";
    public static readonly string[] DecisionKinds = [ShutdownRequired, ShutdownNotRequired, StartRecordNotApplicable, StartRecordKeep, StartRecordMove];

    public const string ConditionComponents = "components_unavailable";
    public const string SubmissionRequest = "request";
    public const string SubmissionEstimateNotice = "estimate_notice";

    public const string LeakRepairTemplate = "ref_leak_repair";
    public const string LeakInspectionTemplate = "ref_leak_inspection";
    public const string InitialTestTemplate = "ref_initial_test";
    public const string FollowupTestTemplate = "ref_followup_test";

    /// <summary>The link role of each pack work order template on the exceedance record.</summary>
    public static readonly IReadOnlyDictionary<string, string> TemplateRoles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [LeakRepairTemplate] = "repair", [LeakInspectionTemplate] = "leak_inspection", [InitialTestTemplate] = "verification", [FollowupTestTemplate] = "verification",
    };

    public const string RoleRepair = "repair";
    public const string RoleExtensionRequest = "extension_request";

    public const string OutcomeOpen = "open";
    public const string OutcomeVerified = "verified";
    public const string OutcomeConfirmed = "confirmed";
    public const string OutcomePresumed = "presumed_repaired";
    public const string OutcomeFailed = "failed";
    public const string PersonOutcomeFailed = "failed";
    public const string PersonOutcomePresumed = "presumed_by_inspection";

    public const string NoEpaNotice = "no EPA notice recorded";
    public const string ToTheExtentNeeded = "to the extent needed";
    public const string TransactionNotStored = "transaction not stored";
}

/// <summary>
/// Run 14 R4 (spec 4.4, R2 port; REF-44-AC2): the date of the earliest held follow-up verification test of the appliance's current chain (the
/// rolling window resets from it), or null. R4 ships the real reader over the exceedance records.
/// </summary>
public interface IFollowUpTestDateSource
{
    Task<DateOnly?> LatestPassedFollowUpAsync(Guid applianceId, CancellationToken ct = default);
}

/// <summary>POST /refrigerant/exceedances (spec 5): a person creates (or confirms) the record of a root run's exceedance.</summary>
public sealed record CreateExceedance(Guid? ApplianceId, Guid? RootRunId, Guid? ConfirmTaskId);

public sealed record ExceedanceCreatedView(Guid ExceedanceId, Guid RepairWorkOrderId, IReadOnlyList<Guid> ClockIds, bool Replayed);

/// <summary>POST /refrigerant/exceedances/{id}/decisions.</summary>
public sealed record DecideExceedance(string? DecisionKind, string? Decision, string? Reason, IReadOnlyList<Guid>? ClockIds);

public sealed record ExceedanceDecisionView(Guid ExceedanceId, Guid EntryId, string DecisionKind, string Decision, IReadOnlyList<Guid> ClockIds);

/// <summary>POST /refrigerant/exceedances/{id}/work-orders.</summary>
public sealed record CreateExceedanceWorkOrder(string? TemplateCode, Guid? Id, Guid? LeakEntryId);

public sealed record ExceedanceWorkOrderView(Guid Id, Guid WorkOrderId, string Number, string TemplateCode, string Role, bool Replayed);

/// <summary>POST /refrigerant/confirm-tasks/{taskId}/dismiss.</summary>
public sealed record DismissConfirmTask(string? Reason);

public sealed record ConfirmTaskRow(Guid TaskId, Guid ApplianceId, string ApplianceName, Guid RunId, Guid RootRunId, Guid SiteId, string? OccurredOn, string Text, DateTimeOffset CreatedAt);

/// <summary>POST /refrigerant/exceedances/{id}/extension-requests.</summary>
public sealed record CreateExtensionRequest(string? Condition, DateOnly? EstimatedCompletionOn, string? Reasons);

public sealed record RecordDelivery(DateOnly? PromisedOn, DateOnly? DeliveredOn);

public sealed record RecordEstimateChange(DateOnly? NewEstimateOn, string? Reason);

public sealed record RecordSubmission(string? SubmissionKind, DateOnly? SubmittedOn, string? Channel, DateOnly? EpaNoticeOn, string? Note, DateOnly? EstimatedCompletionOn);

/// <summary>R4-3: <c>NotMovedReason</c> says why a submission did not move the due date (late, or no window clock to judge it: flagged for review).</summary>
public sealed record SubmissionResult(Guid RequestId, Guid EntryId, bool Late, bool MovedDue, DateOnly? NewDue, DateOnly? CapDate, string EpaNotice, string? NotMovedReason = null);

public sealed record CapLines(Guid RequestId, Guid EntryId, DateOnly Start, DateOnly SecondInput, string SecondInputBasis, DateOnly LengthDate, DateOnly? CapDate, DateOnly Applies,
    string Won, Guid? CapClockId);
