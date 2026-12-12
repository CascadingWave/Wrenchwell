namespace Wrenchwell.Modules.Purchasing.Contracts;

/// <summary>Stable error codes of the purchasing module (Functional Spec Purchasing v1 sections 4.5, 5.8, 6.8, 7.8, 17).</summary>
public static class PurchasingErrors
{
    public const string OperationIdRequired = "operation_id_required";
    // vendors
    public const string VendorNameTaken = "vendor_name_taken";
    public const string VendorHasOpenOrders = "vendor_has_open_orders";
    public const string VendorInactive = "vendor_inactive";
    public const string VendorInsuranceExpired = "vendor_insurance_expired";
    public const string InsuranceReasonRequired = "insurance_reason_required";
    public const string VendorNotInState = "vendor_not_in_state";
    public const string PartLinkExists = "part_link_exists";
    public const string DuplicateNameWarning = "vendor_name_similar";
    // requisitions
    public const string RequisitionNotInState = "requisition_not_in_state";
    public const string SelfApproval = "requisition_self_approval";
    public const string EditorCannotApprove = "editor_cannot_approve"; // K255
    public const string PoCreatorCannotApprove = "po_creator_cannot_approve"; // K256
    public const string VendorMismatch = "vendor_mismatch"; // K254
    public const string HeldExceedsOpen = "held_exceeds_open_quantity"; // CSE-R5-10
    public const string RequesterCannotDecide = "requester_cannot_decide"; // CSE-R5-27
    public const string OperationIdReused = "operation_id_reused"; // CSE-R5-28
    public const string StaleAmount = "requisition_stale_amount";
    public const string HasLiveOrder = "requisition_has_live_order";
    public const string WorkOrderClosed = "wo_closed_use_addendum";
    public const string PartRetired = "part_retired";
    public const string NoConversion = "no_conversion";
    public const string SplitAcknowledgementRequired = "split_acknowledgement_required";
    public const string NeedsAdminister = "requisition_needs_administer";
    public const string NoLines = "requisition_no_lines";
    public const string DirectOneLine = "direct_one_line";
    public const string RequisitionExists = "requisition_exists";
    // purchase orders
    public const string PoNotInState = "po_not_in_state";
    public const string PoNotSent = "po_not_sent";
    public const string PoClosed = "po_closed";
    public const string ExceedsApproval = "exceeds_requisition_approval";
    public const string RevisionBelowReceived = "revision_below_received";
    public const string PoHasReceipts = "po_has_receipts";
    public const string PoHasHeldLines = "po_has_held_lines";
    public const string PrintNotAvailable = "po_print_not_available";
    // receiving
    public const string ReceiverConflict = "receiver_conflict";
    public const string InsufficientStock = "insufficient_stock";
    public const string ReceiptLineNotHeld = "receipt_line_not_held";
    public const string ReceiptLineNotAccepted = "receipt_line_not_accepted";
    public const string ReturnExceedsAccepted = "return_exceeds_accepted";
    public const string BinClosed = "bin_closed";
    public const string UseAddendum = "use_addendum";
    public const string NothingToReceive = "nothing_to_receive";
    public const string ReasonRequired = "reason_required";
    // vendor invoices (Run 16 R2, INV-25; spec section 5)
    public const string InvoiceNumberTaken = "invoice_number_taken";
    public const string InvoicePoState = "invoice_po_state";
    public const string InvoiceDocumentExists = "invoice_document_exists";
    public const string InvoiceVoided = "invoice_voided";
    public const string InvoiceAlreadyVoided = "invoice_already_voided";
    public const string InvoiceNotVisible = "invoice_not_visible";
    public const string InvoiceFormAmbiguous = "invoice_form_ambiguous";
    public const string InvoiceLineNotOnOrder = "invoice_line_not_on_order";
}

/// <summary>Duty-separation reason codes on every decision view (computed by the server for the caller; r3_design.md section 3).</summary>
public static class DecisionReasons
{
    public const string RequesterCannotApprove = "requester_cannot_approve";
    public const string MissingApprovePermission = "missing_approve_permission";
    public const string NeedsAdminister = "needs_administer";
    public const string NotSubmitted = "not_submitted";
    public const string ReceiverCannotDecide = "receiver_cannot_decide";
    public const string NotHeld = "not_held";
    public const string EditorCannotApprove = "editor_cannot_approve"; // K255: drafted, edited, submitted or changed it
    public const string RequesterCannotDecide = "requester_cannot_decide"; // CSE-R5-27: the requisition's requester on a held receipt line
    public const string AmountUnavailable = "amount_unavailable"; // Run 6 CO-R6-7 item 7: Approve must send the amount, which the caller does not see
}

/// <summary>Required approval levels (spec 5.3).</summary>
public static class ApprovalLevels
{
    public const string Approve = "approve";
    public const string Administer = "administer";

    public static int Rank(string? level) => level == Administer ? 2 : level == Approve ? 1 : 0;
}

/// <summary>Rule data names of the purchasing module (system-seed.json rule_sets; orchestrator defaults, to confirm).</summary>
public static class PurchasingRules
{
    public const string ApprovalSet = "purchasing.approval";
    public const string ApprovalRows = "rows";
    public const string ApprovalAlwaysRequired = "approval_always_required";
    public const string SplitWindowHours = "split_window_hours";

    public const string ReceivingSet = "purchasing.receiving";
    public const string OverReceiptTolerancePct = "over_receipt_tolerance_pct";
    public const string PriceVarianceTolerancePct = "price_variance_tolerance_pct";

    public const string PoSet = "purchasing.po";
    public const string OverApprovalTolerancePct = "over_approval_tolerance_pct";

    public const string VendorSet = "purchasing.vendor";
    public const string BlockExpiredInsurance = "block_expired_insurance";
    public const string InsuranceReminderDays = "insurance_reminder_days";
}

/// <summary>Notification type codes of the purchasing module (users only; seeded in system-seed.json).</summary>
public static class PurchasingNotificationTypes
{
    public const string RequisitionSubmitted = "purchasing.requisition_submitted";
    public const string RequisitionDecided = "purchasing.requisition_decided";
    public const string ReceiptHeld = "purchasing.receipt_held";
    public const string InsuranceExpiring = "purchasing.insurance_expiring";

    // Run 6 R3a (CSE-R5-48): LowStock removed with the dead PurchasingNotices.LowStockAsync; the reorder job raises inventory.low_stock itself
    // (ReorderService.LowStockNotice), and the seeded notification type stays.
}

public static class VendorStates
{
    public const string Active = "active";
    public const string Inactive = "inactive";

    public static readonly IReadOnlyList<PurchasingTransitionRow> Rows =
    [
        new("VN1", "create", [], Active, "purchasing.create (all sites)", PurchasingEvents.VendorCreated),
        new("VN2", "edit", [Active, Inactive], null, "purchasing.edit (all sites)", PurchasingEvents.VendorUpdated),
        new("VN3", "deactivate", [Active], Inactive, "purchasing.administer (all sites); reason; no open purchase order", PurchasingEvents.VendorDeactivated),
        new("VN4", "reactivate", [Inactive], Active, "purchasing.administer (all sites)", PurchasingEvents.VendorUpdated),
        new("VN5", "insurance_expired", [Active, Inactive], null, "system (reminder job); once per certificate", PurchasingEvents.VendorInsuranceExpired),
    ];
}

/// <summary>Insurance status of a vendor, computed from the newest live certificate by expiry (spec 4.1).</summary>
public static class InsuranceStatuses
{
    public const string Current = "current";
    public const string Expired = "expired";
    public const string Superseded = "superseded";
    public const string None = "none";
}

public sealed record PurchasingTransitionRow(string Id, string Transition, IReadOnlyList<string> From, string? To, string Who, string Event);

/// <summary>Requisition lifecycle (spec 5.2, RQ1-RQ12). Ordered is left only by RQ10 (a purchase order cancelled, F-18).</summary>
public static class RequisitionStates
{
    public const string Draft = "draft";
    public const string Submitted = "submitted";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Changed = "changed";
    public const string Ordered = "ordered";
    public const string Cancelled = "cancelled";

    public const string KindStandard = "standard";
    public const string KindDirect = "direct";
    public const string SourceManual = "manual";
    public const string SourceReorderDraft = "reorder_draft";

    /// <summary>States whose lines count as open requisition quantity for reorder (Approved only while not on a purchase order).</summary>
    public static readonly IReadOnlyList<string> Open = [Draft, Submitted, Changed, Approved];

    /// <summary>States a split check counts (spec 5.5).</summary>
    public static readonly IReadOnlyList<string> SplitCounted = [Submitted, Approved, Changed, Ordered];

    public static readonly IReadOnlyList<PurchasingTransitionRow> Rows =
    [
        new("RQ1", "create", [], Draft, "purchasing.create at the site; reorder job (system)", PurchasingEvents.RequisitionCreated),
        new("RQ2", "edit", [Draft], Draft, "requester or purchasing.edit", "none (row_version)"),
        new("RQ3", "submit", [Draft], Submitted, "purchasing.create; the submitter becomes the requester", PurchasingEvents.RequisitionSubmitted),
        new("RQ4", "approve", [Submitted], Approved, "purchasing.approve at the site (administer per rule); not the requester", PurchasingEvents.RequisitionApproved),
        new("RQ5", "reject", [Submitted], Rejected, "purchasing.approve; reason", PurchasingEvents.RequisitionRejected),
        new("RQ6", "change", [Submitted], Changed, "purchasing.approve; reason; quantities and line removal only", PurchasingEvents.RequisitionChanged),
        new("RQ7", "resubmit", [Changed], Submitted, "requester or purchasing.edit; RQ3 guards", PurchasingEvents.RequisitionSubmitted),
        new("RQ8", "edit_after_approval", [Approved], Submitted, "requester or purchasing.edit; no line on a purchase order", PurchasingEvents.RequisitionChanged),
        new("RQ9", "convert", [Approved], Ordered, "purchasing.order; every line on a live purchase order", PurchasingEvents.RequisitionOrdered),
        new("RQ10", "po_cancelled", [Ordered], Approved, "system, when its purchase order is cancelled", PurchasingEvents.RequisitionChanged),
        new("RQ11", "record_purchase", [Approved], Ordered, "purchasing.order; kind direct", PurchasingEvents.RequisitionOrdered),
        new("RQ12", "cancel", [Draft, Submitted, Approved, Changed], Cancelled, "requester, purchasing.edit or administer; reason; no live order", PurchasingEvents.RequisitionCancelled),
    ];
}

/// <summary>Purchase order lifecycle (spec 6.2, PO1-PO10; the increase-approval sub-flow is deferred, r3_design.md section 0).</summary>
public static class PurchaseOrderStates
{
    public const string Draft = "draft";
    public const string Approved = "approved";
    public const string Sent = "sent";
    public const string PartiallyReceived = "partially_received";
    public const string Received = "received";
    public const string Closed = "closed";
    public const string Cancelled = "cancelled";

    /// <summary>States whose open quantity counts as on order (r3_design.md section 2).</summary>
    public static readonly IReadOnlyList<string> OnOrder = [Approved, Sent, PartiallyReceived];

    /// <summary>States in which a vendor is "in use" (VN3 refuses deactivation).</summary>
    public static readonly IReadOnlyList<string> Open = [Draft, Approved, Sent, PartiallyReceived];

    /// <summary>States the print view is available in (spec 6.6).</summary>
    public static readonly IReadOnlyList<string> Printable = [Approved, Sent, PartiallyReceived, Received];

    public static readonly IReadOnlyList<PurchasingTransitionRow> Rows =
    [
        new("PO1", "create", [], Draft, "purchasing.order at the ship-to site; requisition Approved", PurchasingEvents.OrderCreated),
        new("PO2", "edit", [Draft], Draft, "purchasing.order; quantity within the approved, total within the approval", "none (row_version)"),
        new("PO3", "approve", [Draft], Approved, "purchasing.order; total within the approved total x (1 + tolerance)", PurchasingEvents.OrderApproved),
        new("PO4", "send", [Approved], Sent, "purchasing.order; recorded only, the product sends nothing", PurchasingEvents.OrderSent),
        new("PO5", "revise", [Sent, PartiallyReceived], null, "purchasing.order; reason; not below received + short-closed; within the approval", PurchasingEvents.OrderRevised),
        new("PO6", "received_partial", [Sent, PartiallyReceived, Received], PartiallyReceived, "system (receipt)", PurchasingEvents.OrderReceivedPartial),
        new("PO7", "received", [Sent, PartiallyReceived], Received, "system (receipt); every open quantity 0 and no Held line", PurchasingEvents.OrderReceived),
        new("PO8", "close", [Received], Closed, "purchasing.order; no Held line", PurchasingEvents.OrderClosed),
        new("PO9", "cancel", [Draft, Approved, Sent], Cancelled, "purchasing.order; reason; no receipt", PurchasingEvents.OrderCancelled),
        new("PO10", "short_close", [Sent, PartiallyReceived], null, "purchasing.order; reason; open quantity only", PurchasingEvents.OrderRevised),
    ];
}

/// <summary>Receipt line lifecycle (spec 7.2, RL1-RL5): Held &gt; Accepted | Returned; an accepted line is frozen (a return is a new line).</summary>
public static class ReceiptLineStates
{
    public const string Held = "held";
    public const string Accepted = "accepted";
    public const string Returned = "returned";

    public const string KindReceive = "receive";
    public const string KindReturn = "return";
    public const string ReceiptStandard = "standard";
    public const string ReceiptDirect = "direct";

    public const string HoldOverReceipt = "over_receipt";
    public const string HoldPriceVariance = "price_variance";
    public const string HoldWorkOrderClosed = "work_order_closed";

    public static readonly IReadOnlyList<PurchasingTransitionRow> Rows =
    [
        new("RL1", "receive", [], Accepted, "purchasing.receive at the ship-to site; within tolerance; ledger posted in the same transaction", PurchasingEvents.ReceiptAccepted),
        new("RL2", "hold", [], Held, "purchasing.receive; beyond tolerance (excess or price variance); posts nothing", PurchasingEvents.ReceiptHeld),
        new("RL3", "approve_held", [Held], Accepted, "purchasing.approve, not the receiver; reason; posts the ledger row then", PurchasingEvents.ReceiptAccepted),
        new("RL4", "decline_held", [Held], Returned, "purchasing.approve, not the receiver; reason; no ledger effect", PurchasingEvents.ReceiptReturned),
        new("RL5", "return_to_vendor", [Accepted], Returned, "purchasing.receive; a new return line; compensating ledger row", PurchasingEvents.ReceiptReturned),
    ];
}

/// <summary>Send methods of a recorded send (spec 6.6; the product sends nothing).</summary>
public static class SendMethods
{
    public const string Printed = "printed";
    public const string HandedOver = "handed_over";
    public const string EmailedOutside = "emailed_outside";

    public static readonly IReadOnlyList<string> All = [Printed, HandedOver, EmailedOutside];
}

public static class PriceSources
{
    public const string Receipt = "receipt";
    public const string Manual = "manual";
    public const string Import = "import";
}
