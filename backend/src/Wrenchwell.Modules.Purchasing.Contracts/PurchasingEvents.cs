namespace Wrenchwell.Modules.Purchasing.Contracts;

/// <summary>
/// Audit event names of the purchasing module (Functional Spec Purchasing v1 section 13; registry names, EXACT): three segments
/// module.entity.transition. The registry structural test reads this class: names unique, three segments, and every name written by
/// a source file of the module, except the names listed in <see cref="Later"/> until their round.
/// </summary>
public static class PurchasingEvents
{
    public const string VendorCreated = "purchasing.vendor.created";
    public const string VendorUpdated = "purchasing.vendor.updated";
    public const string VendorDeactivated = "purchasing.vendor.deactivated";
    public const string VendorInsuranceExpired = "purchasing.vendor.insurance_expired";

    public const string RequisitionCreated = "purchasing.requisition.created";
    public const string RequisitionSubmitted = "purchasing.requisition.submitted";
    public const string RequisitionApproved = "purchasing.requisition.approved";
    public const string RequisitionRejected = "purchasing.requisition.rejected";
    public const string RequisitionChanged = "purchasing.requisition.changed";
    public const string RequisitionOrdered = "purchasing.requisition.ordered";
    public const string RequisitionCancelled = "purchasing.requisition.cancelled";

    public const string OrderCreated = "purchasing.order.created";
    public const string OrderApproved = "purchasing.order.approved";
    public const string OrderSent = "purchasing.order.sent";
    public const string OrderRevised = "purchasing.order.revised";
    public const string OrderReceivedPartial = "purchasing.order.received_partial";
    public const string OrderReceived = "purchasing.order.received";
    public const string OrderClosed = "purchasing.order.closed";
    public const string OrderCancelled = "purchasing.order.cancelled";

    public const string ReceiptCreated = "purchasing.receipt.created";
    public const string ReceiptHeld = "purchasing.receipt.held";
    public const string ReceiptAccepted = "purchasing.receipt.accepted";
    public const string ReceiptReturned = "purchasing.receipt.returned";

    public const string ExportCreated = "purchasing.export.created";
    public const string ImportCommitted = "purchasing.import.committed";
    public const string PriceRecorded = "purchasing.price.recorded";

    // Run 16 R2 (INV-25, spec 6): vendor invoices, information only
    public const string InvoiceRecorded = "purchasing.invoice.recorded";
    public const string InvoiceDocumentAttached = "purchasing.invoice.document_attached";
    public const string InvoiceVoided = "purchasing.invoice.voided";

    /// <summary>Names declared for later rounds (vendor import is R4, INV-33); the "every name is written" check skips them.</summary>
    public static readonly IReadOnlyList<string> Later = []; // Run 5 R4: purchasing.import.committed is written by VendorImportTemplate

    public static readonly IReadOnlyList<string> All =
    [
        VendorCreated, VendorUpdated, VendorDeactivated, VendorInsuranceExpired,
        RequisitionCreated, RequisitionSubmitted, RequisitionApproved, RequisitionRejected, RequisitionChanged, RequisitionOrdered, RequisitionCancelled,
        OrderCreated, OrderApproved, OrderSent, OrderRevised, OrderReceivedPartial, OrderReceived, OrderClosed, OrderCancelled,
        ReceiptCreated, ReceiptHeld, ReceiptAccepted, ReceiptReturned,
        ExportCreated, ImportCommitted, PriceRecorded,
        InvoiceRecorded, InvoiceDocumentAttached, InvoiceVoided,
    ];
}

/// <summary>Audit entity types of the purchasing module (the audit screen's entity filter gains vendor, requisition, purchase_order, po_receipt).</summary>
public static class PurchasingEntityTypes
{
    public const string Vendor = "vendor";
    public const string VendorContact = "vendor_contact";
    public const string InsuranceCertificate = "vendor_insurance_certificate";
    public const string PartVendor = "part_vendor";
    public const string PartPrice = "part_price";
    public const string Requisition = "requisition";
    public const string PurchaseOrder = "purchase_order";
    public const string Receipt = "po_receipt";
    public const string ReceiptLine = "po_receipt_line";
    public const string Export = "export";
    public const string Invoice = "vendor_invoice"; // Run 16 R2
}

/// <summary>Kinds carried in event payloads (spec section 13).</summary>
public static class PurchasingEventKinds
{
    public const string Certificate = "certificate";

    // Run 6 CO-R6-7 item 4 (CSE-R5-47): the vendor field update kind and the preferred-link change value (were literals in VendorService)
    public const string Fields = "fields";
    public const string PreferredChange = "preferred";
    public const string Contact = "contact";
    public const string PartLink = "part_link";
    public const string Reactivated = "reactivated";
    public const string Resubmitted = "resubmitted";
    public const string ApproverChange = "approver_change";
    public const string EditAfterApproval = "edit_after_approval";
    public const string PoCancelled = "po_cancelled";
    public const string DirectRecorded = "direct_recorded";
    public const string ShortClose = "short_close";
    public const string HeldApproved = "held_approved";
    public const string HeldDeclined = "held_declined";
    public const string Rtv = "rtv";
    public const string Print = "print";
    public const string CsvPo = "csv_po";
}
