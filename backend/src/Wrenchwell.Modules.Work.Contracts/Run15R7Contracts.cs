namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>
/// Run 15 R7 (FDA-35; spec Pack D R7 4.5; RC8, Ruling R7-5): told when a failure is recorded on an asset: a FAILURE work order created for it
/// (<see cref="WorkOrderFailures.IsFailureOrder"/>), a checklist step newly failed, an inspection failed. Called by core in the creating
/// transaction, each observer inside its own savepoint: an observer that throws is rolled back to the savepoint and logged, and the order, step
/// or inspection is never blocked (D4). A pack module registers one; core names no pack.
/// </summary>
public interface IWorkOrderFailureObserver
{
    Task FailureAsync(WorkOrderFailureEvent e, CancellationToken ct = default);
}

/// <summary>
/// A failure on an asset: the source kind (work_order, work_order_step, inspection), its id and the order's or step's label. F1701: the ORIGIN
/// names the failure event the source belongs to (a follow-up order made from a failed step names that step, one made from a failed inspection
/// names the inspection, one made from another order names that order); without one the source is its own origin. An observer that tells
/// people keys its notice on the asset and the origin, so one failure event gives one notice.
/// </summary>
public sealed record WorkOrderFailureEvent(Guid AssetId, Guid SiteId, string SourceKind, Guid SourceId, string Label, string? OriginKind = null, Guid? OriginId = null)
{
    /// <summary>The kind of the failure event this source belongs to (the source itself when no origin is named).</summary>
    public string EventKind => OriginId is null ? SourceKind : OriginKind ?? SourceKind;

    /// <summary>The id of the failure event this source belongs to (the source itself when no origin is named).</summary>
    public Guid EventId => OriginId ?? SourceId;
}

/// <summary>Run 15 R7 (FDA-35): the source kinds of a <see cref="WorkOrderFailureEvent"/>.</summary>
public static class WorkOrderFailureSources
{
    public const string WorkOrder = "work_order";
    public const string Step = "work_order_step";
    public const string Inspection = "inspection";
}

/// <summary>Run 15 R7 (FDA-35, spec 4.5 (a), O3): the failure-order classification.</summary>
public static class WorkOrderFailures
{
    /// <summary>
    /// A failure order: one whose source is failed_step, follow_up or calibration, or whose closeout level is breakdown. Nothing else (a manual,
    /// PM, request, template, import or rule order at any other level is not a failure).
    /// </summary>
    public static bool IsFailureOrder(string? source, string? closeoutLevel) =>
        source is WorkOrderSources.FailedStep or WorkOrderSources.FollowUp or WorkOrderSources.Calibration || closeoutLevel == CloseoutLevels.Breakdown;
}

/// <summary>
/// Run 15 R7 (FDA-33; spec 4.3): told when a reading step newly names an instrument (or its reason changed), in the recording transaction,
/// after the workorders.reading.instrument_named row. A pack module decides whether anyone is told; a notice failure never blocks the reading.
/// </summary>
public interface IStepInstrumentObserver
{
    Task InstrumentNamedAsync(StepInstrumentNamed e, CancellationToken ct = default);
}

/// <summary>The reading's order, site and step, the instrument, its calibration status and whether it is out of service. The person's reason is never passed.</summary>
public sealed record StepInstrumentNamed(Guid WorkOrderId, string WorkOrderNumber, Guid SiteId, Guid StepId, string StepLabel, Guid InstrumentAssetId, string InstrumentTag,
    string CalibrationStatus, bool OutOfService);

/// <summary>Run 15 R7 (FDA-36; spec 4.6): a review task as a record module sees it (its template's completion rule and role template included).</summary>
public sealed record ReviewTaskFacts(Guid Id, Guid SiteId, string TemplateCode, string? PackCode, string SubjectKind, Guid? SubjectId, string State, bool CompleteByRecord,
    string? AssigneeRoleTemplate);

/// <summary>Run 15 R7 (FDA-36; spec 4.6): the review task reads and claim a record module needs (the record route of a complete-by-record task).</summary>
public interface IReviewTaskRecordPort
{
    /// <summary>The task under RLS, or null (another organization's or unknown).</summary>
    Task<ReviewTaskFacts?> FactsAsync(Guid taskId, CancellationToken ct = default);

    /// <summary>Whether the caller holds the task's review role (or role template) at the task's site (the same holder check as claim and complete).</summary>
    Task<bool> IsHolderAsync(Guid taskId, CancellationToken ct = default);

    /// <summary>Claims the open task for the caller (a no-op when the caller holds the claim already; 409 when someone else does).</summary>
    Task ClaimAsync(Guid taskId, CancellationToken ct = default);
}
