namespace Wrenchwell.Modules.Scheduling.Contracts;

// ---------- Run 13 R3 (Pack B Fleet: FLT-20, FLT-35, FLT-41, FLT-42; Functional Spec Fleet R3 sections 3.2, 3.5, 4, 7; contract 1, 2, 6, 8).
// Generic: no pack, record type or flag code is named here; the pack's pm_definitions and the class pack_config carry the data. ----------

/// <summary>The audit events of the round the Scheduling module owns (contract 2; each a backticked row of docs/audit/event-catalog.md).</summary>
public static class FleetMaintenanceEvents
{
    /// <summary>The generation pass created a PM instance for an asset matched by a pack_flag target (FLT-20 AC4), once per instance.</summary>
    public const string FlagTargetApplied = "scheduling.pminstance.flag_target_applied";

    /// <summary>A signed record of a type the PM's completion_sources name completed its cycle (FL15), keyed by (instance, record).</summary>
    public const string CompletedByRecord = "scheduling.pmcycle.completed_by_record";

    /// <summary>
    /// Run 13 Gate 4 (CS13-11): a vehicle correction (FLT-58) moved a record's completion off the vehicle first named: that instance's progress is
    /// restored from the cycle's advance snapshot (the regulated completion itself stands, with one correction element), then the effective vehicle's
    /// PM is completed by the record.
    /// </summary>
    public const string CompletionMoved = "scheduling.pmcycle.completion_moved";
}

/// <summary>
/// Run 15 R6 (FDA-25; spec Pack D R6 4.7; PD26, RC2): a calibration PM completes from the approved calibration record (the PM is the schedule, the
/// approved record is the completion). Called by the calibration approval inside its transaction for a pass or adjusted record: each active PM
/// whose completes_calibration_kind is the record's kind and that has a live instance for the instrument completes its open cycle (or one opened at
/// the instance's due) as of the record's performed date (site-local); keyed by (instance, record), so a replay completes nothing. When the
/// record names its calibration job (a PM cycle's work order), only that cycle's PM counts and it must be for this instrument and kind (422
/// pm_cycle_not_for_instrument). Answers the first cycle completed (null: none). Generic: no pack is named.
/// </summary>
public interface IPmCalibrationCompletion
{
    Task<Guid?> CompleteAsync(Guid assetId, string recordKind, DateOnly performedOn, Guid approverUserId, Guid calibrationRecordId, Guid? sourceWorkOrderId,
        CancellationToken ct = default);

    /// <summary>422 pm_cycle_not_for_instrument when <paramref name="sourceWorkOrderId"/> is a PM cycle order of another instrument or another kind (checked at record time too).</summary>
    Task EnsureCycleForInstrumentAsync(Guid assetId, string recordKind, Guid? sourceWorkOrderId, CancellationToken ct = default);
}

/// <summary>Run 15 R6 (FDA-25) refusal code of a calibration record naming another instrument's PM cycle order.</summary>
public static class PmCalibrationCodes
{
    public const string CycleNotForInstrument = "pm_cycle_not_for_instrument";
}

/// <summary>Run 13 Gate 4 (CS13-10): the refusal codes of a PM completed by a signed record.</summary>
public static class PmRecordCompletionCodes
{
    /// <summary>422: the record's performed date is after the site's today, so it completes nothing; the date is corrected before the final signature.</summary>
    public const string PerformedInFuture = "pm_performed_date_in_future";
}

/// <summary>The refusal codes of the round (Scheduling).</summary>
public static class SchedulingR3Codes
{
    /// <summary>409: the core tracker seal of a PM completed by a signed record (completion_sources): the signature advances it (FL15).</summary>
    public const string PmCompletionByRecord = "pm_completion_by_record";
}

/// <summary>
/// One overdue regulated item of an asset (FL19, FLT-42; seam P9): kind pm (a regulated PM instance whose effective due is before today, site-local)
/// or clock (a regulated clock on the asset in breach); the due date, the hard maximum, the days overdue and whether the hard maximum has passed.
/// </summary>
public sealed record OverdueRegulatedItem(string Kind, string Name, DateOnly DueLocalDate, DateOnly? HardMaxLocalDate, int DaysOverdue, Guid RefId, bool PastHardMax)
{
    /// <summary>Run 13b R3 (HCF-50-AC2): overdue (the default), or open for a running clock a record's governance lists with list_open.</summary>
    public string State { get; init; } = "overdue";
}

/// <summary>The item kinds of <see cref="OverdueRegulatedItem"/>.</summary>
public static class OverdueRegulatedKinds
{
    public const string Pm = "pm";
    public const string Clock = "clock";
}

/// <summary>Run 13 R3 (FL19): the overdue regulated items of an asset, evaluated now (the return-to-service gate and the closeout view read it).</summary>
public interface IOverdueRegulatedReader
{
    Task<IReadOnlyList<OverdueRegulatedItem>> ForAssetAsync(Guid assetId, CancellationToken ct = default);
}

/// <summary>A completion source of a PM (app.pm_schedule.completion_sources item): the record type, the field of its performed date and the guard.</summary>
public sealed record PmCompletionSource(string RecordType, string? PerformedField, string? Guard);

/// <summary>The guards a completion source may name.</summary>
public static class PmCompletionGuards
{
    /// <summary>Every component of the record's latest set passes (the layout's component_set).</summary>
    public const string AllComponentsPass = "all_components_pass";
}
