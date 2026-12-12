namespace Wrenchwell.Modules.Inventory.Contracts;

/// <summary>Run 5 R4 error codes of counts (INV-28, CN1-CN8) and calibration (INV-30, CL1-CL3); r4_design.md K227-K231, K241.</summary>
public static class InventoryR4Errors
{
    public const string CountMissing = "count_missing";
    public const string CountInvalidTransition = "count_invalid_transition";
    public const string ApproverIsCounter = "approver_is_counter";
    public const string RecountRequired = "recount_required";
    public const string NotAnInstrument = "not_an_instrument";
    public const string PointRequired = "point_required";
    public const string ToleranceRequired = "tolerance_required";
    public const string NextDueRequired = "next_due_required";
    public const string PerformedOnInFuture = "performed_on_in_future";
    public const string CertificateRequired = "certificate_required";
    public const string ApproverIsPerformer = "approver_is_performer";
    public const string CalibrationSealed = "calibration_sealed";
    public const string CalibrationInvalidTransition = "calibration_invalid_transition";

    // Gate 4 (K251, K257, K258)
    public const string ReverseThroughDocument = "reverse_through_document";
    public const string StoreroomOtherSite = "storeroom_other_site";
    public const string CalibrationNotRecorder = "calibration_not_recorder";
    public const string ReservedInOtherStoreroom = "reserved_in_other_storeroom";
    public const string NextDueNotAllowedOnFail = "next_due_not_allowed_on_fail";
}

/// <summary>Rule data names of Run 5 R4 (system-seed.json rule_sets inventory.count, inventory.calibration, inventory.expiry, inventory.retention).</summary>
public static class InventoryR4Rules
{
    public const string CountSet = "inventory.count";
    public const string VariancePercent = "variance_percent";
    public const string VarianceValueUsd = "variance_value_usd";
    public const string TierCadence = "tier_cadence";
    public const string RecountOverThreshold = "recount_over_threshold";
    public const string CalibrationSet = "inventory.calibration";
    public const string WarnDays = "warn_days";
    public const string WarnDaysList = "warn_days_list";
    public const string CertificateRequired = "certificate_required";
    public const string FollowUpPriority = "followup_priority";
    public const string ExpirySet = "inventory.expiry";
}

/// <summary>Notification type codes of Run 5 R4 (system-seed.json notification_types; placeholders in the templates).</summary>
public static class InventoryNotices
{
    public const string CountDue = "inventory.count_due";
    public const string CalibrationDue = "inventory.calibration_due";
    public const string StockExpiring = "inventory.stock_expiring";
    public const string ReservationAged = "inventory.reservation_aged";
    public const string TransferAged = "inventory.transfer_aged";
    public const string BalanceMismatch = "inventory.balance_mismatch";
}

/// <summary>The derived calibration status of a measuring instrument (INV-30, spec 12): never words like compliant or certified.</summary>
public static class CalibrationStatuses
{
    public const string Current = "current";
    public const string DueSoon = "due_soon";
    public const string Overdue = "overdue";
    public const string Never = "never";

    public static readonly IReadOnlyList<string> All = [Current, DueSoon, Overdue, Never];
}

/// <summary>
/// The calibration status of instruments for the asset side (Run 5 R4, K227): the asset detail shows the measuring instrument flag and this
/// status. Implemented by the inventory module (CalibrationService); read-only.
/// </summary>
public interface IInstrumentCalibration
{
    /// <summary>The status per asset id that is a measuring instrument (assets that are not instruments are left out).</summary>
    Task<IReadOnlyDictionary<Guid, string>> StatusAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken ct = default);

    /// <summary>
    /// Run 15 R6 (FDA-28; spec Pack D R6 4.10): the facts the calibration return gate decides on (the instrument flag, the profile's return rule at
    /// the instrument's site, the latest approved record of either kind, the latest passing approval, the open out-of-service episode and its
    /// machine reason). Read only; never locks the record.
    /// </summary>
    Task<ReturnCalibrationFacts> ReturnFactsAsync(Guid assetId, CancellationToken ct = default);
}
