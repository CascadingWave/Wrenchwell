namespace Wrenchwell.Modules.Work.Contracts;

// Run 9 R1b (PEN-10, K509): review task templates and review tasks with a due clock. The constants (ReviewEvents, ReviewTaskStates,
// ReviewCodes) live in ClockRun9Contracts.cs.

/// <summary>The review subject kinds (M086 ck_review_task_template_subject_kinds) and the batch kind of a task.</summary>
public static class ReviewSubjectKinds
{
    public const string WorkOrder = "work_order";
    public const string CalcRun = "calc_run";
    public const string Asset = "asset";
    public const string Location = "location";
    public const string PackRecord = "pack_record";
    public const string Batch = "batch";

    /// <summary>Run 15 R7 (FDA-36, M280, P7, P19): an approved calibration record (the pack loader accepts it once it is in <see cref="All"/>).</summary>
    public const string CalibrationRecord = "calibration_record";

    public static readonly string[] All = [WorkOrder, CalcRun, Asset, Location, PackRecord, CalibrationRecord];
}

/// <summary>The list filters of GET /reviews/tasks (an unknown value is refused 422, never read as "all").</summary>
public static class ReviewTaskFilters
{
    public const string Open = "open";
    public const string Late = "late";
    public const string Done = "done";
    public const string Cancelled = "cancelled";
    public static readonly string[] All = [Open, Late, Done, Cancelled];
}

public static class ReviewTemplateStates
{
    public const string Active = "active";
    public const string Retired = "retired";
}

public static class ReviewEntityTypes
{
    public const string Template = "review_task_template";
    public const string Task = "review_task";
}

/// <summary>POST /reviews/templates (reviews.administer).</summary>
public sealed record SaveReviewTemplate(
    string? Code, string? Name, Guid? AssigneeRoleId, string? ClockTemplateCode, IReadOnlyList<string>? SubjectKinds, bool? BatchAllowed, bool? SignatureRequired,
    int? JustificationMinLength, string? CreateOnEventCode, string? PackCode = null);

public sealed record RetireReviewTemplate(string? Reason);

public sealed record ReviewTemplateView(
    Guid Id, string Code, string Name, int Version, Guid? AssigneeRoleId, string? AssigneeRoleName, string ClockTemplateCode, IReadOnlyList<string> SubjectKinds,
    bool BatchAllowed, bool SignatureRequired, int JustificationMinLength, string? CreateOnEventCode, string? PackCode, string Status, DateTimeOffset? RetiredAt,
    string? RetireReason, DateTimeOffset CreatedAt, int RowVersion, string? AssigneeRoleTemplate = null, bool RenewsOnComplete = false);

/// <summary>POST /reviews/tasks (reviews.create): a record (subject kind and id) or a batch (reference and items), not both.</summary>
/// <remarks>Run 12 R6 (SAF-62 AC3, F914): the template may be named by its code (templateCode; with templateId both must name the same template);
/// a template whose pack item lists trigger_codes needs triggerCode (one of them) and a reason of 10 to 500 characters.</remarks>
public sealed record CreateReviewTask(Guid? TemplateId, Guid? SiteId, string? SubjectKind, Guid? SubjectId, string? BatchRef, IReadOnlyList<string>? BatchItems,
    string? TemplateCode = null, string? TriggerCode = null, string? Reason = null);

public sealed record CompleteReviewTask(string? Outcome);

public sealed record CancelReviewTask(string? Reason);

/// <summary>POST /reviews/tasks/{id}/extensions (reviews.approve): the clock extension shape.</summary>
public sealed record RequestReviewExtension(DateOnly? NewDueLocalDate, string? Reason, DateTimeOffset? NewDueAt = null);

/// <summary>POST /reviews/tasks/{id}/extensions/{extId}/decide (reviews.administer): another person than the requester.</summary>
public sealed record DecideReviewExtension(bool? Approve, string? Reason);

public sealed record ReviewExtensionView(Guid Id, Guid TaskId, Guid ClockId, string Status, DateOnly NewDueLocalDate, DateTimeOffset? NewDueAt, string Reason, Guid RequestedBy,
    DateTimeOffset RequestedAt, Guid? DecidedBy, DateTimeOffset? DecidedAt);

public sealed record ReviewTaskView(
    Guid Id, Guid TemplateId, string TemplateCode, string TemplateName, Guid SiteId, string SubjectKind, Guid? SubjectId, string? BatchRef, IReadOnlyList<string>? BatchItems,
    Guid? AssigneeRoleId, string? AssigneeRoleName, string State, bool Late, Guid? ClockId, DateOnly? DueLocalDate, DateTimeOffset? DueAt, string? ClockStatus,
    Guid? ClaimedBy, DateTimeOffset? ClaimedAt, string? Outcome, Guid? CompletedBy, DateTimeOffset? CompletedAt, string? CancelReason, string? SourceEventRef,
    DateTimeOffset CreatedAt, Guid CreatedBy, int RowVersion, string? AssigneeRoleTemplate = null, Guid? AssigneeUserId = null, string? TriggeredByEvent = null,
    Guid? TriggeredByRef = null, string? RecordLabel = null, // Run 12 R5b (O-1): a pack_record subject's title, else null
    string? TriggerCode = null, string? TriggerReason = null); // Run 12 R6 (SAF-62 AC3, SAF-07 AC3): the person's trigger and reason, or the follow-up's rule value
