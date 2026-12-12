namespace Wrenchwell.Modules.Inventory.Contracts;

/// <summary>
/// Run 5 audit event names of the inventory module: three segments module.entity.transition (UI Standard section 11; registry
/// stage3_registry.md plus Addendum A1). The registry structural test reads this class: names unique, three segments, and every
/// name written by a source file of the module, except the names of later rounds listed in <see cref="Later"/> until their round.
/// </summary>
public static class InventoryEvents
{
    public const string UnitCreated = "inventory.unit.created";
    public const string UnitUpdated = "inventory.unit.updated";
    public const string UnitScaleRaised = "inventory.unit.scale_raised"; // Run 14 R1 (spec 2.7): a seeded unit raised to its baseline scale
    public const string ConversionAdded = "inventory.conversion.added";
    public const string PartCreated = "inventory.part.created";
    public const string PartUpdated = "inventory.part.updated";
    public const string PartRetired = "inventory.part.retired";
    public const string PartReactivated = "inventory.part.reactivated";
    public const string PartCriticalityOverridden = "inventory.part.criticality_overridden";
    public const string LocationCreated = "inventory.location.created";
    public const string LocationUpdated = "inventory.location.updated";
    public const string LocationClosed = "inventory.location.closed";
    public const string StockReceived = "inventory.stock.received";
    public const string StockIssued = "inventory.stock.issued";
    public const string StockReturned = "inventory.stock.returned";
    public const string StockScrapped = "inventory.stock.scrapped";
    public const string StockAdjusted = "inventory.stock.adjusted";
    public const string StockOpened = "inventory.stock.opened";
    public const string StockReversed = "inventory.stock.reversed";

    /// <summary>Run 9 R2 (PEN-18): a ledger row posted under a pack transaction type (its reversal stays inventory.stock.reversed).</summary>
    public const string PackPosted = "inventory.stock.packposted";

    /// <summary>Run 12 R6 (SAF-64): a safety data sheet read (panel, part or area list), written before the bytes are served.</summary>
    public const string SdsOpened = "inventory.sds.opened";

    /// <summary>Run 12 R6 (SAF-64 AC3): an area's chemical list printed.</summary>
    public const string SdsListPrinted = "inventory.sds.list_printed";

    /// <summary>Run 12 R6 (SAF-64): a sheet's revision label or date received, or a part's use areas, changed.</summary>
    public const string SdsUpdated = "inventory.sds.updated";
    public const string StockOverride = "inventory.stock.override";
    public const string StockSubstituted = "inventory.stock.substituted";
    public const string SettingsDrafted = "inventory.settings.drafted";
    public const string SettingsApproved = "inventory.settings.approved";
    /// <summary>Gate 4 CSE-R5-36: a pending settings draft withdrawn because a newer draft replaced it.</summary>
    public const string SettingsWithdrawn = "inventory.settings.withdrawn";

    /// <summary>Run 16 R1 (INV-14; RE1, RE2): the costing method changed at the approval of a settings draft (one app.costing_cutover row, same transaction).</summary>
    public const string CostingCutover = "inventory.costing.cutover";
    public const string ExportCreated = "inventory.export.created";

    // later rounds (R2-R4): declared now so every name of the run lives in one class
    public const string AlternateAdded = "inventory.alternate.added";
    public const string AlternateApproved = "inventory.alternate.approved";
    public const string AlternateRemoved = "inventory.alternate.removed";
    public const string SuitabilitySet = "inventory.suitability.set";
    public const string SuitabilityCleared = "inventory.suitability.cleared";
    public const string AttachmentAdded = "inventory.attachment.added";
    public const string AttachmentRemoved = "inventory.attachment.removed";
    public const string ReservationCreated = "inventory.reservation.created";
    public const string ReservationFulfilled = "inventory.reservation.fulfilled";
    public const string ReservationReleased = "inventory.reservation.released";
    public const string ReservationFlaggedAged = "inventory.reservation.flagged_aged";
    public const string TransferCreated = "inventory.transfer.created";
    public const string TransferShipped = "inventory.transfer.shipped";
    public const string TransferReceived = "inventory.transfer.received";
    public const string TransferCancelled = "inventory.transfer.cancelled";
    public const string CountPlanned = "inventory.count.planned";
    public const string CountStarted = "inventory.count.started";
    public const string CountSubmitted = "inventory.count.submitted";
    public const string CountApproved = "inventory.count.approved";
    public const string CountRejected = "inventory.count.rejected";
    public const string CountPosted = "inventory.count.posted";
    public const string CountCancelled = "inventory.count.cancelled";
    public const string CountVarianceApproved = "inventory.count.variance_approved";
    /// <summary>Gate 4 CSE-R5-14: one count entry (or re-entry) of a line, with who entered it and the figure before.</summary>
    public const string CountLineCounted = "inventory.count.line_counted";
    public const string CalibrationRecorded = "inventory.calibration.recorded";
    public const string CalibrationApproved = "inventory.calibration.approved";

    /// <summary>Run 15 R6 (FDA-28, PD26): the approval of an out-of-tolerance record set the instrument out of service and told the profile's audience, in the approving transaction.</summary>
    public const string CalibrationOutOfServiceSet = "inventory.calibration.out_of_service_set";

    /// <summary>Run 15 R7 (FDA-32): a person sent an instrument to a vendor (out of service, reason key at_vendor); once per episode.</summary>
    public const string CalibrationSentOut = "inventory.calibration.sent_out";
    public const string ReviewLinked = "inventory.review.linked";
    public const string ReviewCreated = "inventory.review.created";
    public const string ReviewDismissed = "inventory.review.dismissed";
    public const string ReviewDecided = "inventory.review.decided";
    public const string ImportCommitted = "inventory.import.committed";
    public const string ReorderDrafted = "inventory.reorder.drafted";

    /// <summary>
    /// Names declared for later rounds; the "every name is written" check skips them until their round takes them out of here. Run 5 R4
    /// emptied it: every name above is written by product code (StockOpened by the ledger, ReorderDrafted by the reorder sweep, the count and
    /// calibration names by CountService / CalibrationService, ReservationFlaggedAged by the daily sweep, ImportCommitted by the inventory
    /// import templates).
    /// </summary>
    public static readonly IReadOnlyList<string> Later = [];
}

/// <summary>Audit entity types of the inventory module.</summary>
public static class InventoryEntityTypes
{
    public const string Unit = "unit_of_measure";
    public const string Part = "part";
    public const string Conversion = "part_uom_conversion";
    public const string SupplierNumber = "part_supplier_number";
    public const string StoreroomSetting = "part_storeroom_setting";
    public const string Location = "stock_location";
    public const string Transaction = "stock_transaction";
    public const string Reservation = "stock_reservation";
    public const string Settings = "rule_set";
    public const string CountSheet = "count_sheet";
    public const string CountLine = "count_line";
    public const string CalibrationRecord = "calibration_record";

    /// <summary>Run 16 R1 (INV-14): app.costing_cutover.</summary>
    public const string CostingCutover = "costing_cutover";
}
