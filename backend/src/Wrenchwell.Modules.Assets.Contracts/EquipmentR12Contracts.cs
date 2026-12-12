namespace Wrenchwell.Modules.Assets.Contracts;

// Run 12 R4 (equipment: SAF-57 to SAF-61, SAF-05; Functional Spec Safety R4 sections 3 to 5, 7; Addendum S19, S38; forks F528, F529). The
// internal out-of-service path, the return-to-service gate and the events of the round. Generic: no pack code, class, template or flag code.

/// <summary>Run 12 R4 events (spec 7; module.entity.transition).</summary>
public static class AssetR12Events
{
    /// <summary>An out-of-service episode started by a check (source preuse, inspection or step_limit), in the check's transaction (F528).</summary>
    public const string OutOfServiceSetByCheck = "assets.outofservice.set_by_check";

    /// <summary>A person moved the asset to standby or mothballed with its idle date (SAF-60).</summary>
    public const string IdleRecorded = "assets.status.idle_recorded";

    /// <summary>A return to service refused by the gate (missing tier, confirmation or qualification), in a unit of its own (SAF-60, SAF-61).</summary>
    public const string ReturnToServiceRefused = "assets.returntoservice.refused";

    /// <summary>A return to service the gate let through, in the status change's transaction (SAF-60, SAF-61).</summary>
    public const string ReturnToServiceGatePassed = "assets.returntoservice.gate_passed";

    /// <summary>A person recorded that the asset was altered (SAF-59-AC3; event code asset_altered).</summary>
    public const string AlteredRecorded = "assets.asset.altered_recorded";

    /// <summary>The legacy two-segment create event (Run 1), the audit action of the event code asset_created.</summary>
    public const string AssetCreated = "asset.created";
}

/// <summary>An out-of-service episode started by a check: the asset, the source, the defect or follow-up order, the reason and the failed item.</summary>
public sealed record OutOfServiceByCheck(Guid AssetId, string Source, Guid? WorkOrderId, string Reason, string? ItemLabel)
{
    /// <summary>Run 15 R6 (FDA-28, M277): the machine reason of the episode (^[a-z][a-z0-9_]{0,39}$; out_of_calibration, R7's at_vendor), stored on the status event.</summary>
    public string? ReasonKey { get; init; }

    /// <summary>
    /// Run 15 R6 (FDA-28, RC7): the instant of the episode when the caller's own act is its cause (the calibration approval instant), so the
    /// return gate can tell a record approved at the episode's start; never before the asset's latest status event. Null: now.
    /// </summary>
    public DateTimeOffset? EffectiveAt { get; init; }
}

/// <summary>Started false when the asset was already out of service (no second episode, no event).</summary>
public sealed record OutOfServiceByCheckResult(bool Started, Guid? EventId);

/// <summary>
/// F528: the internal out-of-service entry point used by a failed pre-use item, an inspection finding and a step limit. It needs no work order
/// right (the caller's check already authorized the person); the actor is the person submitting the check; person only (S27). Written in the
/// caller's transaction with assets.outofservice.set_by_check; an asset already out of service gets no second episode.
/// </summary>
public interface IOutOfServiceService
{
    Task<OutOfServiceByCheckResult> SetByCheckAsync(OutOfServiceByCheck request, CancellationToken ct = default);

    /// <summary>Locks the asset row for the rest of the transaction (a check and a return of the same asset never interleave, SAF-58-AC5) and answers its status.</summary>
    Task<string?> LockStatusAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>The open out-of-service episode of the asset (its reason and since), or null when the asset is not out of service.</summary>
    Task<(string? Reason, DateTimeOffset Since)?> OpenEpisodeAsync(Guid assetId, CancellationToken ct = default);
}

/// <summary>One present tier inspection of the readiness list.</summary>
public sealed record ReadinessTier(string Tier, Guid InspectionId, DateOnly PerformedOn);

/// <summary>One confirmation item of the readiness list.</summary>
public sealed record ReadinessConfirmation(string Label, bool Passed);

/// <summary>GET /assets/{id}/return-readiness (SAF-60, SAF-61).</summary>
public sealed record ReturnReadinessView(Guid AssetId, string Status, DateOnly? IdleSince, IReadOnlyList<string> RequiredTiers, IReadOnlyList<ReadinessTier> PresentTiers,
    IReadOnlyList<string> MissingTiers, IReadOnlyList<ReadinessConfirmation> Confirmations, IReadOnlyList<string> MissingConfirmations, bool Ready,
    IReadOnlyList<Wrenchwell.Modules.Scheduling.Contracts.OverdueRegulatedItem>? OverdueRegulated = null); // Run 13 R3 (FLT-42, FL19): evaluated now

/// <summary>A return to service from a work order: the asset, the order, the signer and the order's doer set (step recorders, time entries, assignees).</summary>
public sealed record WorkOrderReturnFacts(Guid AssetId, Guid WorkOrderId, Guid SignerUserId, IReadOnlyCollection<Guid> Doers, Guid? SiteId);

/// <summary>
/// Run 12 R6 cluster H (fixitems_r4b R4 delta 3): one decided work-order return (<see cref="IReturnToServiceGate.DecideWorkOrderReturnAsync"/>),
/// answered later with <see cref="IReturnToServiceGate.AnswerWorkOrderReturnAsync"/> so the gate decides each asset once. A null
/// <see cref="Decision"/> means the gate asks nothing for the asset; <see cref="RefusalText"/> is the refusal's words when it does not pass.
/// </summary>
public sealed record WorkOrderReturnDecision(WorkOrderReturnFacts Facts, ReturnGateDecision? Decision, Guid? SiteId, string? RefusalText)
{
    public bool Passes => Decision is null || Decision.Passed;
}

/// <summary>
/// S38 / F529: the generic return-to-service gate (rule set driven). Out of standby or mothballed: the idle tiers; from a work order: the
/// confirmation items of the order and the designated qualification (requirement rows with enforcement block at signing on the asset's class
/// or flags) of every doer and the signer. A refusal is 409 with the code of <see cref="EquipmentR12Codes"/> and one
/// assets.returntoservice.refused row in its own unit; a pass writes assets.returntoservice.gate_passed in the caller's transaction.
/// </summary>
public interface IReturnToServiceGate
{
    Task<ReturnReadinessView> ReadinessAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>The return of an idle asset (standby or mothballed to in service) through the asset status path.</summary>
    Task EnsureIdleReturnAsync(Guid assetId, Guid? siteId, CancellationToken ct = default);

    /// <summary>Run 13 R4 (FLT-48-AC2): refuses 409 official_order_open while an order record of a type the class lists in return_blocking_record_types is open.</summary>
    Task EnsureNoOpenOrderAsync(Guid assetId, Guid? siteId, CancellationToken ct = default);

    /// <summary>
    /// Run 15 R6 (FDA-28; spec Pack D R6 4.10; F1616): asked straight after <see cref="EnsureNoOpenOrderAsync"/> on every return path (five). An
    /// instrument whose calibration profile says a return needs a pass is refused 409 return_requires_calibration (one
    /// assets.returntoservice.refused row in its own unit, no override) when a registered IReturnCalibrationRule refuses it. Reads facts without
    /// locking the record; nothing is written on a pass.
    /// </summary>
    Task EnsureCalibrationPassedAsync(Guid assetId, Guid? siteId, CancellationToken ct = default);

    /// <summary>The return of an out-of-service asset from its work order (CloseoutService.ReturnToServiceAsync, and from Run 12 R4c the
    /// verify-and-close, remote verify and self-certification returns of CloseoutService.ReturnEpisodesAsync).</summary>
    Task EnsureWorkOrderReturnAsync(WorkOrderReturnFacts facts, CancellationToken ct = default);

    /// <summary>
    /// Run 12 R4c (D-5): the same decision as <see cref="EnsureWorkOrderReturnAsync"/> without writing anything (true when it passes or the
    /// gate asks nothing). A closeout returning several assets checks every one first, so a refusal row (its own unit) is never written
    /// while the caller already holds a gate_passed row in its transaction.
    /// </summary>
    Task<bool> WorkOrderReturnPassesAsync(WorkOrderReturnFacts facts, CancellationToken ct = default);

    /// <summary>Run 12 R6 cluster H (R4 delta 3): the decision of a work-order return, nothing written (decided once per asset).</summary>
    Task<WorkOrderReturnDecision> DecideWorkOrderReturnAsync(WorkOrderReturnFacts facts, CancellationToken ct = default);

    /// <summary>
    /// Run 12 R6 cluster H (R4 delta 3): answers a decision of <see cref="DecideWorkOrderReturnAsync"/> exactly as
    /// <see cref="EnsureWorkOrderReturnAsync"/> would (a refusal: its row in its own unit and the 409; a pass: gate_passed in the caller's unit;
    /// nothing asked: nothing).
    /// </summary>
    Task AnswerWorkOrderReturnAsync(WorkOrderReturnDecision decided, CancellationToken ct = default);

    /// <summary>SAF-59-AC3: true while an initial-tier inspection of the asset is open (the asset page's "Initial inspection pending"; never a block, S38).</summary>
    Task<bool> InitialInspectionPendingAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>
    /// Run 13 R3 (FL19, FLT-42): the return to service of an asset whose class pack data names return_with_overdue, with the overdue regulated
    /// items evaluated at submit, decided BEFORE the caller writes anything: none passes; a flag of block_flags on the asset refuses 409
    /// return_blocked_overdue_regulated (no override, its refusal row in a unit of its own); otherwise the reason (reason_min to reason_max
    /// characters) is required (409 overdue_regulated_reason_required, nothing written). A class without the data asks nothing (null).
    /// </summary>
    Task<OverdueReturnDecision?> DecideOverdueAsync(Guid assetId, Guid? siteId, string? reason, string path, Guid? workOrderId, CancellationToken ct = default) =>
        Task.FromResult<OverdueReturnDecision?>(null);

    /// <summary>Run 13 R3 (FL19): a warned return, answered after the caller's status change: assets.returntoservice.warned and the class's notice, in the caller's unit.</summary>
    Task AnswerOverdueAsync(OverdueReturnDecision? decision, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>POST /assets/{id}/altered (SAF-59-AC3): the site-local date of the alteration and a note.</summary>
public sealed record RecordAssetAltered(DateOnly? AlteredOn, string? Note);
