namespace Wrenchwell.Modules.Scheduling.Contracts;

// Run 4 R5 (WOM-50, PMS-23, PMS-24, PMS-22; Functional Spec Inspections v1; forks K79-K87 in dev_scratch\briefs\r5_forks.md).

public static class InspectionStates
{
    public const string Due = "due";
    public const string Scheduled = "scheduled";
    public const string Performed = "performed";
    public const string Passed = "passed";
    public const string Failed = "failed";
    public const string Sealed = "sealed";
    public static readonly string[] All = [Due, Scheduled, Performed, Passed, Failed, Sealed];
}

public static class InspectionTiers
{
    public const string Periodic = "periodic";
    public const string Preuse = "preuse";
}

public static class InspectionSources
{
    public const string Generated = "generated";
    public const string Entered = "entered";
    public const string PreuseSubmission = "preuse_submission";
}

public static class InspectionAddendumKinds
{
    public const string CertificateAttached = "certificate_attached";
    public const string Correction = "correction";
    public const string Note = "note";
}

public static class InspectionActions
{
    // K88: InspectionView.AllowedActions codes
    public const string RecordResult = "record_result";
    public const string Addendum = "addendum";
    public const string Correction = "correction";
    public const string Schedule = "schedule";
    public const string Seal = "seal"; // K97: two-person seal
}

public static class InspectionCodes
{
    public const string InvalidTransition = "ins_invalid_transition";
    public const string SeparationOfDuties = "ins_separation_of_duties";
}

/// <summary>One row of scr-ins-tracker-list (Tracker tab). Overdue, Expiring and Expired are derived flags, never states.</summary>
public sealed record InspectionListItem(Guid Id, string Number, string Tier, string State, Guid? PmScheduleId, string? PmNumber, string? RequirementName, string? Authority,
    Guid? AssetId, string? AssetLabel, Guid? LocationId, string? LocationName, Guid SiteId, string SiteTzId, DateOnly? DueLocalDate, DateOnly? HardMaxLocalDate,
    DateOnly? PerformedLocalDate, string? Result, DateOnly? CertificateExpiryLocalDate, DateOnly? ValidThroughLocalDate, bool Overdue, bool Expiring, bool Expired,
    string Source)
{
    /// <summary>Run 14 R5 (REF-50-AC1): the PM instance of the row's cycle (null for an ad hoc inspection).</summary>
    public Guid? PmInstanceId { get; init; }
}

/// <summary>Count tiles: due within 30/60/90 days and certificates expiring within 30/60/90 days (site-local dates), with the formula text.</summary>
public sealed record InspectionTiles(int Due30, int Due60, int Due90, int Expiring30, int Expiring60, int Expiring90, string FormulaText);

public sealed record InspectionList(IReadOnlyList<InspectionListItem> Items, InspectionTiles Tiles);

public sealed record InspectionAddendumView(Guid Id, string Kind, DateOnly? EffectiveLocalDate, string? Reason, Guid? FileId, string? FileName, Guid ActorId, string? ActorName,
    DateTimeOffset RecordedAt, System.Text.Json.Nodes.JsonObject? Before, System.Text.Json.Nodes.JsonObject? After);

/// <summary>scr-ins-tracker-detail.</summary>
public sealed record InspectionView(
    Guid Id, string Number, string Tier, string State, string Source, Guid? PmScheduleId, string? PmNumber, string? RequirementName, int? RequirementVersion, string? Authority,
    string? RequirementText, string? Citation, bool CertificateRequired, Guid? AssetId, string? AssetLabel, Guid? LocationId, string? LocationName, Guid SiteId, string SiteTzId,
    Guid? PmCycleId, Guid? WorkOrderId, string? WorkOrderNumber, DateOnly? DueLocalDate, DateOnly? HardMaxLocalDate, DateTimeOffset? ScheduledStart, DateTimeOffset? ScheduledEnd,
    DateOnly? PerformedLocalDate, DateTimeOffset? PerformedAt, string? PerformedByKind, Guid? InspectorUserId, string? InspectorName, string? InspectorCompany,
    string? InspectorQualificationRef, string? Result, string? CertificateNumber, Guid? CertificateFileId, string? CertificateFileName, DateOnly? CertificateExpiryLocalDate,
    DateOnly? ValidThroughLocalDate, DateOnly? NextDueLocalDate, bool ExpiresBeforeNextDue, DateTimeOffset? SealedAt, Guid? SealedBy, string? FindingLevel, string? FailFinding,
    Guid? FollowUpWorkOrderId, string? FollowUpWorkOrderNumber, Guid? RetestInstanceId, bool OutOfServiceRequested, bool Overdue, bool Expired, DateTimeOffset? ExpiredAt,
    int RemindersSent, IReadOnlyList<InspectionAddendumView> Addenda, IReadOnlyList<string> AllowedActions, int RowVersion,
    Guid? RecordedBy = null, string? RecordedByName = null); // K88: the person who recorded the result (separation of duties for corrections)

/// <summary>ins-result (IS4 + IS5/IS6 or IS7 in one submit). Result has no default; fail needs FindingLevel (minor|major) and FindingNote.</summary>
public sealed record RecordInspectionResult(DateOnly? PerformedLocalDate, string? PerformedByKind, Guid? InspectorUserId, string? InspectorName, string? InspectorCompany,
    string? InspectorQualificationRef, string? Result, string? CertificateNumber, DateOnly? CertificateExpiryLocalDate, Guid? CertificateFileId, string? FindingLevel,
    string? FindingNote, bool? OutOfServiceRequested, string? Note, string? Reason, int? RowVersion);

public sealed record InspectionAddendumInput(string? Kind, DateOnly? EffectiveLocalDate, string? Reason, Guid? FileId, System.Text.Json.Nodes.JsonObject? After);

/// <summary>Add existing certificate (spec 4.3): Passed, source entered, no PM link; asset or location required. G4-A4 (K97): a DIFFERENT person with scheduling.approve seals it.</summary>
public sealed record ExistingCertificateInput(Guid? AssetId, Guid? LocationId, string? RequirementName, string? Authority, DateOnly? PerformedLocalDate, string? InspectorName,
    string? InspectorCompany, string? CertificateNumber, DateOnly? CertificateExpiryLocalDate, Guid? CertificateFileId, string? Note);

/// <summary>K97: the second person's seal of a Passed instance.</summary>
public sealed record SealInspection(int? RowVersion);

public sealed record ScheduleInspection(DateTimeOffset? ScheduledStart, DateTimeOffset? ScheduledEnd, string? Reason);

/// <summary>One row of the Pre-use checks tab: a check due today or a recent day (Not done = missed).</summary>
public sealed record PreuseCheckDue(Guid CycleId, Guid PmScheduleId, string PmNumber, string PmName, Guid AssetId, string? AssetLabel, Guid SiteId, string SiteTzId,
    DateOnly DayLocalDate, string Status, Guid? SubmissionId, Guid? DefectWorkOrderId, string? DefectWorkOrderNumber); // Status: due | done | not_done | defect

public sealed record PreuseResultLine(Guid? StepId, string? Label, string? Result, string? Note); // result pass | fail | na

/// <param name="OccurredAt">Run 8 W5b (K8-102): when the check was done on the device; earlier than the late-entry margin needs LateReason.</param>
public sealed record SubmitPreuseCheck(IReadOnlyList<PreuseResultLine>? Results, DateTimeOffset? ClientTime, string? DeviceId, DateTimeOffset? OccurredAt = null,
    string? LateReason = null);

public sealed record PreuseCheckStep(Guid StepId, int Sequence, string Label, bool Safety);

/// <summary>The pre-use submit screen (scr-chk-inspection-record layout): the steps of the PM's checklist and, once submitted, the frozen record.</summary>
public sealed record PreuseCheckView(Guid CycleId, string PmNumber, string PmName, Guid AssetId, string? AssetLabel, Guid SiteId, string SiteTzId, DateOnly DayLocalDate,
    IReadOnlyList<PreuseCheckStep> Steps, Guid? SubmissionId, Guid? SubmittedBy, string? SubmittedByName, DateTimeOffset? SubmittedAt, bool? AllPass,
    IReadOnlyList<PreuseResultLine>? Results, Guid? DefectWorkOrderId, string? DefectWorkOrderNumber, Guid? InspectionId = null, // K98
    bool LateEntry = false, string? LateReason = null, DateTimeOffset? OccurredAt = null); // Run 8 W5b (K8-102, M209)

/// <summary>A route stop (pm_target with sequence; K82): an asset or a location, with the stop's checklist template.</summary>
public sealed record PmRouteStopInput(Guid? AssetId, Guid? LocationId, Guid? ChecklistTemplateId, int? Sequence);

public sealed record PmRouteStopView(Guid TargetId, int Sequence, Guid? AssetId, string? AssetLabel, Guid? LocationId, string? LocationName, Guid? ChecklistTemplateId,
    string? ChecklistTemplateName, bool AssetRetired);

public interface IInspectionService
{
    Task<InspectionList> ListAsync(string? tab, string? state, string? authority, string? tier, Guid? assetId, int? dueWithin, int? expiringWithin, CancellationToken ct = default);
    Task<InspectionView> GetAsync(Guid id, CancellationToken ct = default);
    Task<InspectionView> RecordResultAsync(Guid id, RecordInspectionResult request, CancellationToken ct = default);
    Task<InspectionView> AddAddendumAsync(Guid id, InspectionAddendumInput request, CancellationToken ct = default);
    Task<InspectionView> ScheduleAsync(Guid id, ScheduleInspection request, CancellationToken ct = default);
    Task<InspectionView> AddExistingAsync(ExistingCertificateInput request, CancellationToken ct = default);
    /// <summary>The web pre-use list (GET /scheduling/inspections/preuse): the caller's scheduling.view sites only.</summary>
    Task<IReadOnlyList<PreuseCheckDue>> PreuseAsync(CancellationToken ct = default);

    /// <summary>Run 8 K8-58/K8-61 (4): the device list (GET /mobile/preuse) - the UNION of the caller's scheduling.view and checklists.execute sites.</summary>
    Task<IReadOnlyList<PreuseCheckDue>> DevicePreuseAsync(CancellationToken ct = default);
    Task<PreuseCheckView> PreuseCheckAsync(Guid cycleId, CancellationToken ct = default);
    Task<PreuseCheckView> SubmitPreuseAsync(Guid cycleId, SubmitPreuseCheck request, CancellationToken ct = default);
    Task<InspectionView> SealAsync(Guid id, SealInspection request, CancellationToken ct = default);
}
