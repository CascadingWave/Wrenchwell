namespace Wrenchwell.Modules.Inventory.Contracts;

/// <summary>Stable error codes of the inventory module (Functional Spec Inventory v1 sections 4.4, 5.8, 6, 7.8, 14).</summary>
public static class InventoryErrors
{
    /// <summary>Run 16 R1 (INV-14): a costing method other than average or fifo (422).</summary>
    public const string CostingMethodInvalid = "costing_method_invalid";

    /// <summary>Run 16 R1 (INV-14c, SA5): cost layers asked without work_orders.view_costs (403).</summary>
    public const string CostsNotVisible = "costs_not_visible";

    /// <summary>Run 16 R1 (spec 9.2): a FIFO layer check failed under a concurrent change; the caller retries (409).</summary>
    public const string StockChangedRetry = "stock_changed_retry";

    /// <summary>Run 9 R2 (PEN-18): an unknown pack transaction type code, a type of a pack that is off, or a bin outside the caller's sites (404, one body).</summary>
    public const string TransactionTypeUnknown = "transaction_type_unknown";

    /// <summary>Run 9 R2 (PEN-18-AC3): the posting's type does not allow a reversal (409).</summary>
    public const string ReversalNotAllowed = "reversal_not_allowed";

    /// <summary>Run 9 R2 (PEN-18): the movement route does not match the type's base kind, or the quantity's sign does not match the kind (422).</summary>
    public const string TransactionTypeMismatch = "transaction_type_mismatch";

    /// <summary>Run 9 R2 (PEN-18, D9, D30): a typed posting by AI, an import or a service account (403).</summary>
    public const string PersonOnly = "transaction_type_person_only";

    public const string OperationIdRequired = "operation_id_required";

    /// <summary>Run 7 CO-R7-17 (R4-7): a costed work order part line scrap leg with no paired return in the same operation, 409; nothing is booked.</summary>
    public const string ScrapRestoreMissing = "scrap_restore_missing";
    public const string CodeTaken = "code_taken";
    public const string ScaleExceeded = "scale_exceeded";
    public const string ScaleLoweredInUse = "scale_lowered_in_use";
    public const string FactorNotPositive = "factor_not_positive";
    public const string ConversionNotExact = "conversion_not_exact";
    public const string ConversionSameAsBase = "conversion_same_as_base";
    public const string ConversionUnitInUse = "conversion_unit_in_use";
    public const string ConversionInUse = "conversion_in_use";
    public const string UnitNotAllowedForPart = "unit_not_allowed_for_part";
    public const string PartNumberTaken = "part_number_taken";
    public const string PartNumberFrozen = "part_number_frozen_by_history";
    public const string UnitFrozen = "unit_frozen_by_history";
    public const string BaseUnitInactive = "base_unit_inactive";
    public const string MaxBelowMin = "max_below_min";
    public const string CriticalityReasonRequired = "criticality_reason_required";
    public const string PartHasStock = "part_has_stock";
    public const string PartRetired = "part_retired";
    public const string PartInvalidTransition = "part_invalid_transition";
    public const string LocationClosed = "location_closed";
    public const string LocationNotEmpty = "location_not_empty";
    public const string HasOpenReservations = "has_open_reservations";
    public const string StoreroomHasOpenBins = "storeroom_has_open_bins";
    public const string ReasonRequired = "reason_required";
    public const string QuantityNotPositive = "quantity_not_positive";
    public const string InsufficientStock = "insufficient_stock";
    public const string NegativeStockNotAllowed = "negative_stock_not_allowed";
    public const string OverrideNotPermitted = "override_not_permitted";
    public const string AlreadyReversed = "already_reversed";
    public const string CannotReverseReversal = "cannot_reverse_reversal";
    public const string UseReturnToVendor = "use_return_to_vendor";
    public const string NothingSelected = "nothing_selected";
    public const string FormatNotFound = "format_not_found";
    public const string DraftNotPending = "draft_not_pending";
    // Run 5 R2
    public const string ReservedForOtherOrders = "reserved_for_other_orders";
    public const string StoreroomRequired = "storeroom_required";
    public const string PartNotSuitable = "part_not_suitable_for_class";
    public const string QuantityExceedsLine = "quantity_exceeds_line";
    public const string ReturnExceedsIssued = "return_exceeds_issued";
    public const string AlternateNotApproved = "alternate_not_approved";
    public const string AlternateSelf = "alternate_self";
    public const string AlternatePairExists = "alternate_pair_exists";
    public const string PartlineInvalidTransition = "partline_invalid_transition";
    public const string OrderNotOpen = "order_not_open";
    public const string ApprovalByRequester = "approval_by_requester";
    public const string TransferInvalidTransition = "transfer_invalid_transition";
    public const string TransferEmpty = "transfer_empty";
    public const string SameBin = "same_bin";
    public const string OverReceiptNotAllowed = "over_receipt_not_allowed";
    public const string ShortfallReasonRequired = "shortfall_reason_required";
}

/// <summary>Part lifecycle (spec 5.3, PT1-PT5): Active &gt; Retired &gt; Active. No terminal state, no delete.</summary>
public static class PartStates
{
    public const string Active = "active";
    public const string Retired = "retired";
    public const string Retire = "retire";
    public const string Reactivate = "reactivate";

    public static readonly IReadOnlyList<PartTransitionRow> Rows =
    [
        new("PT1", "create", [], Active, "inventory.create (all sites)", InventoryEvents.PartCreated),
        new("PT2", "edit", [Active], Active, "inventory.edit (all sites)", InventoryEvents.PartUpdated),
        new("PT3", "override_criticality", [Active, Retired], null, "inventory.edit (all sites)", InventoryEvents.PartCriticalityOverridden),
        new("PT4", Retire, [Active], Retired, "inventory.edit (all sites); refused with stock on hand", InventoryEvents.PartRetired),
        new("PT5", Reactivate, [Retired], Active, "inventory.edit (all sites); number not held by a live part", InventoryEvents.PartReactivated),
    ];
}

public sealed record PartTransitionRow(string Id, string Transition, IReadOnlyList<string> From, string? To, string Who, string Event);

/// <summary>Stock location lifecycle (spec 6, SL1-SL3): Active &gt; Closed (terminal; a closed location is never reopened, A6).</summary>
public static class LocationStates
{
    public const string Active = "active";
    public const string Closed = "closed";
    public const string Storeroom = "storeroom";
    public const string Bin = "bin";

    public static readonly IReadOnlyList<PartTransitionRow> Rows =
    [
        new("SL1", "create", [], Active, "inventory.create at the site", InventoryEvents.LocationCreated),
        new("SL2", "edit", [Active], Active, "inventory.edit at the site", InventoryEvents.LocationUpdated),
        new("SL3", "close", [Active], Closed, "inventory.edit at the site; bin empty, no open reservation; storeroom: every bin closed", InventoryEvents.LocationClosed),
    ];
}

/// <summary>Ledger kinds (spec 7.1, A8: no ninth kind; a reversal is an adjust row with reverses_transaction_id).</summary>
public static class LedgerKinds
{
    public const string Receive = "receive";
    public const string Issue = "issue";
    public const string Return = "return";
    public const string Scrap = "scrap";
    public const string Adjust = "adjust";
    public const string TransferOut = "transfer_out";
    public const string TransferIn = "transfer_in";
    public const string Opening = "opening";

    public static bool IsIncrease(string kind) => kind is Receive or Return or TransferIn or Opening;
    public static bool IsDecrease(string kind) => kind is Issue or Scrap or TransferOut;
}

public static class LedgerSources
{
    public const string WorkOrderPartLine = "work_order_part_line";
    public const string PoReceiptLine = "po_receipt_line";
    public const string CountLine = "count_line";
    public const string TransferLine = "transfer_line";
    public const string ImportBatch = "import_batch";
    public const string Manual = "manual";
}

public static class LedgerActorKinds
{
    public const string Human = "human";
    public const string Import = "import";
    public const string Rule = "rule";
    public const string System = "system";
    public const string Sync = "sync";
}

/// <summary>Criticality and count bands A/B/C (D7, A2, A4).</summary>
public static class CriticalityBands
{
    public const string A = "A";
    public const string B = "B";
    public const string C = "C";

    public static bool IsBand(string? s) => s is A or B or C;

    /// <summary>The highest (A best) of the bands; null when none.</summary>
    public static string? Highest(IEnumerable<string?> bands) => bands.Where(IsBand).OrderBy(b => b, StringComparer.Ordinal).FirstOrDefault();
}

/// <summary>Rule data names of the inventory module (system-seed.json rule_sets; orchestrator defaults, to confirm).</summary>
public static class InventoryRules
{
    public const string StockSet = "inventory.stock";
    public const string AllowNegativeStock = "allow_negative_stock";
    /// <summary>Run 16 R1 (INV-14, F1802): text average | fifo, written only into organization versions (absent = average); the cut-over table is the truth.</summary>
    public const string CostingMethod = "costing_method";
    public const string AllowInexactConversion = "allow_inexact_conversion";
    public const string DefaultBinCode = "default_bin_code";
    public const string ReservationAgingDays = "reservation_aging_days";
    public const string InTransitAgingDays = "in_transit_aging_days";
    public const string CountTierSet = "inventory.count_tier";
    public const string BandARanks = "band_a_ranks";
    public const string BandBRanks = "band_b_ranks";
    public const string SafetyCriticalBand = "safety_critical_band";
    public const string DefaultBand = "default_band";
}

/// <summary>Numbering kinds added by Run 5 (M059 widens app.numbering_sequence.applies_to).</summary>
public static class InventoryNumbering
{
    public const string PartCode = "part_code";
    public const string BinCode = "bin_code";
    public const string Transfer = "transfer";
    public const string CountSheet = "count_sheet";
    public const string Requisition = "requisition";
    public const string PurchaseOrder = "purchase_order";
    public const string Receipt = "receipt";

    /// <summary>Run 5 R4 (K227; M065): calibration record number "CAL-".</summary>
    public const string CalibrationRecord = "calibration_record";
}

/// <summary>One ledger posting (spec 7.1). Quantity is in the entered unit; the service converts it to the base unit exactly.</summary>
public sealed record StockPost(
    string Kind,
    Guid PartId,
    Guid BinId,
    decimal Quantity,
    Guid? UnitId,
    string SourceType,
    Guid? SourceId = null,
    decimal? UnitCostUsd = null,
    Guid? ReasonCodeId = null,
    string? ReasonText = null,
    Guid? WorkOrderId = null,
    Guid? AssetId = null,
    Guid? ReversesTransactionId = null,
    Guid? ReturnOfTransactionId = null,
    DateOnly? ExpiresOn = null,
    Guid? ImportBatchId = null,
    string? OverrideReason = null,
    string ActorKind = LedgerActorKinds.Human,
    Guid? ReservationLineId = null,
    Guid? PackTransactionTypeId = null);

/// <summary>The result of a posting: the ledger row and the bin balance after it (cost fields only when the caller may see costs).</summary>
public sealed record StockPostResult(Guid Id, string Kind, Guid PartId, Guid BinId, decimal QuantityBase, decimal BalanceAfter, bool NegativeOverride,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? UnitCostUsd);

/// <summary>
/// The stock seam (Inventory.Contracts; D5, D18): every quantity change goes through it, inside the caller's unit of work, under the
/// lock order of spec 7.7 (advisory lock part+storeroom, balance rows, part cost). Writers: the stock screens (R1), work order parts (R2),
/// transfers (R2), receiving (R3), counts and imports (R4). <paramref name="operationKey"/> is the request's X-Client-Operation-Id;
/// each row of one operation is keyed operationKey:seq so a replay posts nothing twice.
/// </summary>
public interface IStockService
{
    Task<StockPostResult> PostAsync(StockPost post, string operationKey, int seq = 1, CancellationToken ct = default);
}

/// <summary>A catalogue part as other modules see it.</summary>
public sealed record PartRef(Guid Id, string PartNumber, string Description, string Status, bool Hazardous, string ShortCode, Guid BaseUnitId);

public interface IPartCatalog
{
    Task<PartRef?> FindAsync(Guid partId, CancellationToken ct = default);

    /// <summary>Recomputes the derived criticality of the parts after a bill-of-materials change (D7), in the caller's unit of work.</summary>
    Task RecomputeCriticalityAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct = default);
}

/// <summary>On order per part and storeroom (spec 7.2; implemented by Purchasing in R3; zero until then).</summary>
public interface IOnOrderSource
{
    Task<IReadOnlyDictionary<(Guid PartId, Guid StoreroomId), decimal>> OnOrderAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct = default);

    /// <summary>Run 5 R4 (K237, INV-16): the earliest expected date of the open on-order quantity per part and storeroom (none when no date is known).</summary>
    Task<IReadOnlyDictionary<(Guid PartId, Guid StoreroomId), DateOnly>> ExpectedAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<(Guid, Guid), DateOnly>>(new Dictionary<(Guid, Guid), DateOnly>());
}

public sealed class NoOnOrder : IOnOrderSource
{
    public Task<IReadOnlyDictionary<(Guid PartId, Guid StoreroomId), decimal>> OnOrderAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<(Guid, Guid), decimal>>(new Dictionary<(Guid, Guid), decimal>());
}

// ------------------------------------------------------------------ Run 5 R2 seams (r2_design.md section 2)

/// <summary>Reservation reasons (spec 8.4).</summary>
public static class ReservationReasons
{
    public const string OrderCancelled = "order_cancelled";
    public const string OrderClosed = "order_closed";
    public const string PmSkipped = "pm_skipped";
    public const string PmSuspended = "pm_suspended";
    public const string PmRetired = "pm_retired";
    public const string Substituted = "substituted";
    public const string NotUsed = "not_used";
    public const string Manual = "manual";
}

public static class ReservationStates
{
    public const string Active = "active";
    public const string Fulfilled = "fulfilled";
    public const string Released = "released";
    public const string FlaggedAged = "flagged_aged";
}

/// <summary>The outcome of reserving a line: what was held now and what is still missing (backorder), both in base units.</summary>
public sealed record ReservationOutcome(decimal ReservedBase, decimal BackorderBase, decimal HeldBase);

/// <summary>Reservations of work order part lines (D10, spec 8): held per storeroom, never below zero available, released with a reason.</summary>
public interface IStockReservations
{
    /// <summary>Reserves min(need, available) for a catalogue line in its storeroom (the order site's default storeroom when none), in the caller's unit of work.</summary>
    Task<ReservationOutcome> ReserveForLineAsync(Guid lineId, CancellationToken ct = default);

    Task<int> ReleaseForLineAsync(Guid lineId, string reason, CancellationToken ct = default);

    Task<int> ReleaseForOrderAsync(Guid workOrderId, string reason, CancellationToken ct = default);

    /// <summary>Marks the line's active reservations fulfilled by an issue of <paramref name="issuedBase"/> (oldest first).</summary>
    Task FulfilAsync(Guid lineId, decimal issuedBase, CancellationToken ct = default);

    Task<decimal> HeldForLineAsync(Guid lineId, CancellationToken ct = default);
}

/// <summary>Availability of a part at a site; <see cref="OnOrderExpected"/> (Run 5 R4, K237) the earliest expected date of what is on order, null when none.</summary>
public sealed record PartAvailabilityRow(Guid PartId, decimal OnHand, decimal Reserved, decimal Available, decimal OnOrder, decimal InTransit, DateOnly? OnOrderExpected = null);

/// <summary>One work order's parts readiness (PLN-06): state ok | not_ok | unknown | not_applicable and the reason text.</summary>
public sealed record PartsReadiness(string State, string Reason);

/// <summary>Availability per part at a site (INV-16, spec 20) and the parts readiness of work orders (PLN-06).</summary>
public interface IPartsAvailability
{
    Task<IReadOnlyList<PartAvailabilityRow>> ForPartsAsync(Guid siteId, IReadOnlyCollection<Guid> partIds, CancellationToken ct = default);

    Task<IReadOnlyDictionary<Guid, PartsReadiness>> ReadinessAsync(IReadOnlyCollection<Guid> workOrderIds, CancellationToken ct = default);
}

/// <summary>Suitability and alternates as the work order side needs them (INV-02, INV-03).</summary>
public interface IPartRules
{
    /// <summary>Null when the part may be used on every one of the asset classes; else the refusal text naming the first class that is not allowed.</summary>
    Task<string?> SuitabilityRefusalAsync(Guid partId, IReadOnlyCollection<(Guid AssetClassId, string AssetLabel)> assets, CancellationToken ct = default);

    /// <summary>Whether <paramref name="alternatePartId"/> may replace <paramref name="partId"/>, and whether that pair is approved.</summary>
    Task<(bool Exists, bool Approved)> AlternateAsync(Guid partId, Guid alternatePartId, CancellationToken ct = default);

    /// <summary>The part's hazardous flag and its current safety data sheet attachment id (null when none on file).</summary>
    Task<(bool Hazardous, Guid? CurrentSdsId)> HazardAsync(Guid partId, CancellationToken ct = default);
}

// ------------------------------------------------------------------ Run 5 R3 seams (r3_design.md section 2)

/// <summary>Base quantity on open requisition lines (Draft, Submitted, Changed, Approved and not yet on a purchase order) per part and storeroom.</summary>
public interface IOpenRequisitionLines
{
    Task<IReadOnlyDictionary<(Guid PartId, Guid StoreroomId), decimal>> OpenAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct = default);
}

/// <summary>The preferred active vendor of a part (D14): lead time, order quantities and the purchase unit factor.</summary>
public sealed record PreferredVendorRef(Guid VendorId, string VendorName, int? LeadTimeDays, decimal? MinOrderQty, decimal? OrderMultiple, Guid? PurchaseUnitId, decimal Factor);

public interface IPreferredVendor
{
    Task<IReadOnlyDictionary<Guid, PreferredVendorRef>> ForPartsAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct = default);
}

/// <summary>One line the reorder side asks for (base units) with the evidence shown to the requester and approver.</summary>
public sealed record ReorderDraftLine(Guid PartId, Guid StoreroomId, decimal BaseQuantity, object Evidence);

/// <summary>Reorder drafts (INV-20, D15, F-06): one open auto draft requisition per (site, preferred vendor); never submits, approves or orders.</summary>
public interface IRequisitionDrafts
{
    Task<(Guid RequisitionId, string Number, bool Created)> UpsertReorderDraftAsync(Guid siteId, Guid? vendorId, IReadOnlyList<ReorderDraftLine> lines, bool system,
        CancellationToken ct = default);
}

/// <summary>A direct purchase posted as cost to one work order (INV-18): a part line of source direct, state used, with its actual cost; no stock movement.</summary>
public interface IDirectPurchaseCost
{
    Task<Guid> AddDirectCostAsync(Guid workOrderId, string description, decimal quantity, string? unit, decimal unitCostUsd, Guid? partId, CancellationToken ct = default);
}

/// <summary>A computed reorder suggestion (never stored, D15).</summary>
public sealed record ReorderSuggestion(Guid PartId, string PartNumber, string Description, Guid StoreroomId, string StoreroomCode, Guid SiteId, decimal OnHand, decimal Reserved,
    decimal Available, decimal OnOrder, decimal InTransit, decimal OpenRequisition, decimal? Min, decimal? Max, decimal? ReorderPoint, decimal? SuggestedBase,
    decimal? SuggestedPurchase, Guid? VendorId, string? VendorName, bool Triggered, IReadOnlyList<string> Reasons);

public interface IReorderSuggestions
{
    Task<IReadOnlyList<ReorderSuggestion>> SuggestAsync(Guid? siteId, Guid? storeroomId, Guid? vendorId, bool triggeredOnly, CancellationToken ct = default);
}

public sealed class NoOpenRequisitionLines : IOpenRequisitionLines
{
    public Task<IReadOnlyDictionary<(Guid PartId, Guid StoreroomId), decimal>> OpenAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<(Guid, Guid), decimal>>(new Dictionary<(Guid, Guid), decimal>());
}

/// <summary>Run 16 R1 (INV-14; RE1): the costing methods. The method in force is the latest app.costing_cutover row of the organization; none = average.</summary>
public static class CostingMethods
{
    public const string Average = "average";
    public const string Fifo = "fifo";
    public static bool IsKnown(string? m) => m is Average or Fifo;
}
