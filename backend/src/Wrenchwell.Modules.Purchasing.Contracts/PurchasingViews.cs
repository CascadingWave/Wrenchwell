using System.Text.Json;

namespace Wrenchwell.Modules.Purchasing.Contracts;

// ------------------------------------------------------------------ vendors (spec 4)

public sealed record VendorBody(string? Name, string? PaymentTerms, string? TaxId, string? Notes, bool? AcknowledgeSimilarName, int? RowVersion);

public sealed record ReasonBody(string? Reason);

public sealed record ContactBody(string? Name, string? Role, string? Email, string? Phone, bool? IsPrimary, string? Notes);

public sealed record CertificateFields(string? Insurer, string? PolicyNumber, DateOnly? EffectiveOn, DateOnly? ExpiresOn);

public sealed record PartLinkBody(Guid PartId, int? LeadTimeDays, decimal? MinOrderQty, decimal? OrderMultiple, Guid? PurchaseUnitId, bool? Preferred);

public sealed record PriceBody(Guid PartId, decimal UnitPriceUsd, DateOnly? EffectiveOn, Guid? PurchaseUnitId);

public sealed record VendorListRow(Guid Id, string Name, string Status, string InsuranceStatus, DateOnly? InsuranceExpiresOn, string? PrimaryContactName, int PartCount,
    int OpenOrderCount);

public sealed record VendorContactView(Guid Id, string Name, string? Role, string? Email, string? Phone, bool IsPrimary, string? Notes);

public sealed record CertificateView(Guid Id, Guid FileId, string? FileName, string? Insurer, string? PolicyNumber, DateOnly? EffectiveOn, DateOnly ExpiresOn, string Status);

public sealed record PartLinkView(Guid Id, Guid PartId, string PartNumber, string PartDescription, Guid VendorId, string VendorName, string VendorStatus, bool Preferred,
    int? LeadTimeDays, decimal? MinOrderQty, decimal? OrderMultiple, Guid? PurchaseUnitId, string? PurchaseUnitCode, bool Active, decimal? CurrentPriceUsd,
    DateOnly? PriceEffectiveOn);

public sealed record PriceView(Guid Id, Guid PartId, string PartNumber, Guid VendorId, string VendorName, decimal UnitPriceUsd, Guid? PurchaseUnitId, DateOnly EffectiveOn,
    string Source, Guid? ReceiptLineId, DateTimeOffset RecordedAt, string? RecordedByName);

public sealed record OrderRef(Guid Id, string Number, string State);

public sealed record VendorView(Guid Id, string Name, string Status, string? PaymentTerms,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? TaxId, string? Notes, DateTimeOffset? DeactivatedAt, string? DeactivationReason,
    string InsuranceStatus, DateOnly? InsuranceExpiresOn, IReadOnlyList<VendorContactView> Contacts, IReadOnlyList<CertificateView> Certificates,
    IReadOnlyList<PartLinkView> Parts, IReadOnlyList<OrderRef> OpenOrders, int OpenRequisitions, IReadOnlyList<string> SimilarNames, int RowVersion);

// ------------------------------------------------------------------ requisitions (spec 5)

public sealed record RequisitionLineBody(Guid? LineId, Guid? PartId, string? Description, decimal Quantity, Guid? PurchaseUnitId, string? UnitText,
    decimal? EstimatedUnitPriceUsd, Guid? CategoryId, Guid? StoreroomId, DateOnly? NeededBy);

public sealed record RequisitionBody(string? Kind, Guid SiteId, Guid? VendorId, Guid? WorkOrderId, DateOnly? RequiredBy, string? Justification,
    IReadOnlyList<RequisitionLineBody>? Lines, int? RowVersion);

public sealed record SubmitBody(string? InsuranceOverrideReason);

public sealed record ApproveBody(bool? SplitAcknowledged, int? RowVersion, decimal? AmountUsd, string? InsuranceOverrideReason);

public sealed record ChangeLineBody(Guid LineId, decimal? Quantity, bool? Remove);

public sealed record ChangeBody(string? Reason, IReadOnlyList<ChangeLineBody>? Lines, int? RowVersion);

public sealed record RecordPurchaseBody(Guid? VendorId, string? VendorName, decimal Quantity, decimal UnitPriceUsd, DateOnly? PurchasedOn, string? Reference,
    string? InsuranceOverrideReason = null);

public sealed record CreateOrdersBody(Guid? VendorId, string? InsuranceOverrideReason);

/// <summary>K250: amounts (the split total, line estimates, totals, decision amounts) are omitted for a caller who may not see requisition prices.</summary>
public sealed record SplitView(int Count, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? TotalUsd, bool AcknowledgeRequired);

/// <summary>Computed by the server for the CALLER (duty separation is never a client decision).</summary>
public sealed record DecisionView(bool CanDecide, string? ReasonCode, string RequiredLevel, SplitView Split);

public sealed record RequisitionLineView(Guid Id, int LineNo, Guid? PartId, string? PartNumber, string Description, decimal Quantity, Guid? PurchaseUnitId,
    string? PurchaseUnitCode, decimal ConversionFactor, string? UnitText, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? EstimatedUnitPriceUsd, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? LineTotalUsd, Guid? CategoryId, Guid? StoreroomId,
    string? StoreroomCode, DateOnly? NeededBy, bool SuggestedByReorder, JsonElement? ReorderEvidence, bool Removed, bool RemovedByApprover, Guid? OrderedPoLineId,
    string? OrderedPoNumber);

public sealed record RequisitionDecisionRow(int RoundNo, string Decision, Guid DecidedBy, string? DecidedByName, DateTimeOffset DecidedAt, string? Reason, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? AmountUsd,
    string RequiredLevel, bool SplitAcknowledged);

public sealed record RequisitionView(Guid Id, string Number, string Kind, string Source, string State, Guid SiteId, string? SiteName, Guid RequesterUserId,
    string? RequesterName, string DraftedByActorKind, Guid? VendorId, string? VendorName, string? VendorInsuranceStatus, Guid? WorkOrderId, string? WorkOrderNumber,
    DateOnly? RequiredBy, string? Justification, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? TotalUsd, bool SplitFlag, int SplitSiblingCount, string? InsuranceOverrideReason, string? RejectedReason,
    string? CancelledReason, Guid? CopiedFromRequisitionId, DateTimeOffset CreatedAt, DateTimeOffset? SubmittedAt, DateTimeOffset? ApprovedAt, string? ApprovedByName,
    DateTimeOffset? OrderedAt, IReadOnlyList<RequisitionLineView> Lines, IReadOnlyList<RequisitionDecisionRow> Decisions, IReadOnlyList<OrderRef> Orders,
    int LinesOrdered, DecisionView Decision, IReadOnlyList<string> AllowedActions, int RowVersion,
    // Run 6 CO-R6-7 item 7: why Approve is disabled even though the caller may decide (amount_unavailable: the amount Approve must send is not
    // shown to the caller); null when Approve can be sent
    string? ApproveBlockedReason = null);

public sealed record RequisitionListRow(Guid Id, string Number, string Kind, string Source, string State, Guid RequesterUserId, string? RequesterName, Guid SiteId,
    string? SiteName, Guid? VendorId, string? VendorName, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? TotalUsd, int LineCount, bool SplitFlag, DateTimeOffset CreatedAt, DateTimeOffset? SubmittedAt, int AgeDays);

// ------------------------------------------------------------------ purchase orders (spec 6)

public sealed record PoLineEdit(Guid LineId, decimal? Quantity, decimal? UnitPriceUsd, DateOnly? ExpectedDate);

public sealed record PoEditBody(DateOnly? ExpectedDate, string? Notes, IReadOnlyList<PoLineEdit>? Lines, int? RowVersion);

public sealed record PoApproveBody(string? InsuranceOverrideReason, int? RowVersion);

public sealed record PoSendBody(string? Method, string? Reference, string? InsuranceOverrideReason);

public sealed record PoReviseBody(string? Reason, IReadOnlyList<PoLineEdit>? Lines, int? RowVersion);

public sealed record ShortCloseBody(Guid LineId, string? Reason);

public sealed record CloseBody(string? Note);

public sealed record PoLineView(Guid Id, int LineNo, Guid? RequisitionLineId, Guid? PartId, string? PartNumber, string? VendorPartNumber, string Description,
    decimal QuantityOrdered, Guid? PurchaseUnitId, string? PurchaseUnitCode, decimal ConversionFactor, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? UnitPriceUsd, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? AmountUsd, DateOnly? ExpectedDate,
    Guid? WorkOrderId, Guid? StoreroomId, decimal ReceivedQty, decimal ShortClosedQty, string? ShortCloseReason, decimal OpenQty, decimal HeldQty, bool Cancelled);

/// <summary>S1 (K250): the totals are omitted and Before / After carry no price keys for a caller without order prices.</summary>
public sealed record PoRevisionView(int RevisionNo, string Reason, string? ChangedByName, DateTimeOffset ChangedAt, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? TotalBeforeUsd, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? TotalAfterUsd,
    JsonElement? Before, JsonElement? After);

public sealed record PoSendView(int RevisionNo, string Method, string? Reference, string? SentByName, DateTimeOffset SentAt);

public sealed record PurchaseOrderView(Guid Id, string Number, string State, Guid VendorId, string VendorName, string VendorInsuranceStatus, Guid RequisitionId,
    string RequisitionNumber, Guid ShipToStoreroomId, string ShipToStoreroomCode, Guid SiteId, string? SiteName, int RevisionNo, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? ApprovedTotalUsd, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? TotalUsd,
    DateOnly? ExpectedDate, string? PaymentTermsSnapshot, string? Notes, string? InsuranceOverrideReason, string? ApprovedByName, DateTimeOffset? ApprovedAt,
    DateTimeOffset? SentAt, string? SentMethod, bool UnsentRevision, string? CancelReason, string? CloseNote, DateTimeOffset? ClosedAt, DateTimeOffset? CancelledAt,
    IReadOnlyList<PoLineView> Lines, IReadOnlyList<PoRevisionView> Revisions, IReadOnlyList<PoSendView> Sends, IReadOnlyList<ReceiptListRow> Receipts,
    IReadOnlyList<string> AllowedActions, IReadOnlyDictionary<string, string> BlockedReasons, int RowVersion)
{
    /// <summary>Run 16 R2 (INV-25b): the invoice status of the order, information only; null for a caller without order prices (RS2).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public InvoiceSummaryView? InvoiceSummary { get; init; }
}

public sealed record PurchaseOrderListRow(Guid Id, string Number, string State, Guid VendorId, string VendorName, Guid SiteId, string? SiteName, string ShipToStoreroomCode,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? TotalUsd, DateOnly? ExpectedDate, bool Overdue, string RequisitionNumber, DateTimeOffset CreatedAt)
{
    /// <summary>Run 16 R2 (INV-25b): none, recorded or differs; only for a caller who sees the order's prices.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? InvoiceStatus { get; init; }
}

/// <summary>The print view (spec 6.6): a self-contained HTML document; prices only for holders of purchasing.order.</summary>
public sealed record PrintDocument(string ContentType, string Content);

/// <summary>The answer of POST /purchasing/requisitions/{id}/orders: the live orders of the requisition (a replay answers the same body).</summary>
public sealed record CreatedOrders(IReadOnlyList<PurchaseOrderView> Orders);

// ------------------------------------------------------------------ receiving (spec 7)

public sealed record ReceiptLineBody(Guid PoLineId, decimal Quantity, decimal? UnitPriceUsd, Guid? BinId, DateOnly? ExpiresOn);

public sealed record ReceiptBody(string? PackingSlipRef, string? Note, IReadOnlyList<ReceiptLineBody>? Lines,
    string? WarningReason = null); // Run 9 R6 (PEN-46-AC2): the reason to go ahead despite a part check warning

public sealed record ReturnBody(decimal Quantity, string? Reason);

/// <summary>
/// The caller's decision on a receipt line; <paramref name="RequiredLevel"/> (Run 6 CO-R6-7 item 2) is the approval level a held line's
/// value needs (approve or administer, from the purchasing.approval rows); null when the line is not held.
/// </summary>
public sealed record ReceiptLineDecision(bool CanDecide, string? ReasonCode, string? RequiredLevel = null);

public sealed record ReceiptLineView(Guid Id, int LineNo, Guid? PoLineId, Guid? PartId, string? PartNumber, string? Description, string Kind, decimal Quantity,
    decimal ConversionFactor, decimal BaseQuantity, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? ReceivedUnitPriceUsd, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? OrderedUnitPriceUsd, decimal? PriceVariancePct, bool OverReceipt, string State,
    string? HoldReason, Guid? BinId, string? BinCode, Guid? LedgerTransactionId, Guid? ReturnsReceiptLineId, string? DecidedByName, DateTimeOffset? DecidedAt,
    string? DecisionReason, string? ReturnReason, decimal ReturnableQty, ReceiptLineDecision Decision);

public sealed record ReceiptView(Guid Id, string Number, string Kind, Guid? PurchaseOrderId, string? PurchaseOrderNumber, string? PurchaseOrderState, Guid? RequisitionId,
    string? VendorName, Guid SiteId, Guid ReceivedBy, string? ReceivedByName, DateTimeOffset ReceivedAt, string? PackingSlipRef, string? Note,
    IReadOnlyList<ReceiptLineView> Lines);

public sealed record ReceiptListRow(Guid Id, string Number, string Kind, Guid? PurchaseOrderId, string? PurchaseOrderNumber, string? VendorName, Guid SiteId,
    string? ReceivedByName, DateTimeOffset ReceivedAt, int LineCount, int HeldCount, string? PackingSlipRef);

public sealed record HeldLineRow(Guid ReceiptId, string ReceiptNumber, Guid? PurchaseOrderId, string? PurchaseOrderNumber, string? VendorName, string? ReceivedByName,
    DateTimeOffset ReceivedAt, ReceiptLineView Line);

// ------------------------------------------------------------------ Run 16 R2 (INV-25): vendor invoices, light (information only)

/// <summary>Invoice status values on a purchase order (spec 4.3): computed on read, never stored.</summary>
public static class InvoiceStatuses
{
    public const string None = "none";
    public const string Recorded = "recorded";
    public const string Differs = "differs";
}

/// <summary>Invoice states and line kinds (spec 3.1, 3.2).</summary>
public static class InvoiceStates
{
    public const string Recorded = "recorded";
    public const string Voided = "voided";
    public const string KindGoods = "goods";
    public const string KindFreight = "freight";
    public const string KindTax = "tax";
    public const string KindOther = "other";
    public static readonly IReadOnlyList<string> Kinds = [KindGoods, KindFreight, KindTax, KindOther];
}

/// <summary>One invoice line of the record body: kind, description, amount; optional order line and quantity (information only).</summary>
public sealed record InvoiceLineBody(string? Kind, string? Description, decimal? AmountUsd, Guid? PurchaseOrderLineId = null, decimal? Quantity = null);

/// <summary>POST /purchasing/orders/{id}/invoices: EITHER lines OR the amount-only form (amountUsd plus optional taxUsd); no total, no currency.</summary>
public sealed record RecordInvoiceBody(string? InvoiceNumber, DateOnly? InvoiceDate, DateOnly? ReceivedOn = null, DateOnly? DueDate = null, string? Note = null,
    IReadOnlyList<InvoiceLineBody>? Lines = null, decimal? AmountUsd = null, decimal? TaxUsd = null);

public sealed record VoidInvoiceBody(string? Reason);

public sealed record InvoiceLineView(Guid Id, int LineNo, string Kind, string Description, Guid? PurchaseOrderLineId, decimal? Quantity, decimal AmountUsd);

/// <summary>The invoice status of an order (spec 4.3): goods invoiced against the received value (accepted receive lines minus returns), no tolerance.</summary>
public sealed record InvoiceSummaryView(string Status, int Count, decimal GoodsInvoicedUsd, decimal OtherInvoicedUsd, decimal TaxInvoicedUsd, decimal TotalInvoicedUsd,
    decimal ReceivedValueUsd, decimal DifferenceUsd, decimal? DifferencePct);

public sealed record VendorInvoiceView(Guid Id, Guid PurchaseOrderId, string PurchaseOrderNumber, Guid VendorId, string VendorName, string InvoiceNumber, DateOnly InvoiceDate,
    DateOnly? ReceivedOn, DateOnly? DueDate, decimal GoodsTotalUsd, decimal OtherTotalUsd, decimal TaxTotalUsd, decimal TotalUsd, string? Note, string State,
    bool HasDocument, string? DocumentName, DateTimeOffset RecordedAt, Guid RecordedBy, string? RecordedByName, DateTimeOffset? VoidedAt, Guid? VoidedBy, string? VoidedByName,
    string? VoidReason, IReadOnlyList<InvoiceLineView> Lines, InvoiceSummaryView Summary, int RowVersion);

public sealed record InvoiceListRow(Guid Id, Guid PurchaseOrderId, string PurchaseOrderNumber, Guid VendorId, string VendorName, Guid SiteId, string InvoiceNumber,
    DateOnly InvoiceDate, DateOnly? DueDate, decimal TaxTotalUsd, decimal TotalUsd, string State, bool HasDocument, DateTimeOffset RecordedAt);

public sealed record InvoicePage(IReadOnlyList<InvoiceListRow> Items, int Page, int PageSize, int Total);
