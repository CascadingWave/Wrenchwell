using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.vendor (M062; Run 5 D14): <see cref="Name"/> 2 to 120, <see cref="NameKey"/> generated (lower case, trimmed, inner
    /// spaces collapsed; read-only) unique among ACTIVE vendors (<see cref="Run5PurchasingValues.VendorNameLiveUnique"/>,
    /// 23505). <see cref="Status"/> active | inactive; inactive exactly with <see cref="DeactivatedAt"/>,
    /// <see cref="DeactivatedBy"/> and <see cref="DeactivatedReason"/> (3 to 500), active with none of them (reactivation
    /// clears all three; 23514 <see cref="Run5PurchasingValues.VendorDeactivated"/>). Never deleted.
    /// </summary>
    public partial class Vendor : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Name { get; set; } = default!;
        public string NameKey { get; private set; } = default!;

        /// <summary>active or inactive.</summary>
        public string Status { get; set; } = Run5PurchasingValues.VendorActive;

        public string? PaymentTerms { get; set; }
        public string? TaxId { get; set; }
        public string? Notes { get; set; }
        public DateTimeOffset? DeactivatedAt { get; set; }
        public Guid? DeactivatedBy { get; set; }
        public string? DeactivatedReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.vendor_contact (M062): a person at a vendor. <see cref="Email"/> stored lower case with one "@"
    /// (<see cref="Run5PurchasingValues.ContactEmail"/>). One live primary contact per vendor
    /// (<see cref="Run5PurchasingValues.ContactPrimaryUnique"/>: clear the old primary first, same transaction). Removed
    /// (soft) with who and when; a removed contact is final (WW001). Never put email or phone in audit payloads or logs.
    /// </summary>
    public partial class VendorContact : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid VendorId { get; set; }
        public string Name { get; set; } = default!;
        public string? Role { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public bool IsPrimary { get; set; }
        public string? Notes { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.vendor_insurance_certificate (M062; D15): the stored file (<see cref="FileObjectId"/>, attached_to_type
    /// vendor_insurance_certificate) and dates of a certificate; <see cref="ExpiresOn"/> required and never before
    /// <see cref="EffectiveOn"/>. Never edited: only <see cref="SupersededAt"/> / <see cref="SupersededBy"/> are written,
    /// once (WW001, <see cref="Run5PurchasingValues.CertificateFrozen"/>). reminder_log.item_type
    /// vendor_insurance_certificate names this row.
    /// </summary>
    public partial class VendorInsuranceCertificate : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid VendorId { get; set; }
        public Guid FileObjectId { get; set; }
        public string? Insurer { get; set; }
        public string? PolicyNumber { get; set; }
        public DateOnly? EffectiveOn { get; set; }
        public DateOnly ExpiresOn { get; set; }
        public DateTimeOffset? SupersededAt { get; set; }
        public Guid? SupersededBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.part_vendor (M062; D14, F-20): a part bought from a vendor. One ACTIVE link per part and vendor
    /// (<see cref="Run5PurchasingValues.PartVendorLiveUnique"/>); one preferred ACTIVE link per part
    /// (<see cref="Run5PurchasingValues.PartVendorPreferredUnique"/>: clear the old preferred first, same transaction).
    /// Removal sets <see cref="Active"/> false with <see cref="RemovedAt"/> / <see cref="RemovedBy"/> and clears
    /// <see cref="Preferred"/>; a removed link is final (WW001; a re-link is a new row). Part and vendor immutable.
    /// </summary>
    public partial class PartVendor : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PartId { get; set; }
        public Guid VendorId { get; set; }
        public bool Preferred { get; set; }
        public int? LeadTimeDays { get; set; }
        public decimal? MinOrderQty { get; set; }
        public decimal? OrderMultiple { get; set; }
        public Guid? PurchaseUnitId { get; set; }
        public bool Active { get; set; } = true;
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.part_price (M062; D14, APPEND-ONLY: SELECT and INSERT only, any UPDATE is WW001): a price of a part at a vendor
    /// per purchase unit (null = base unit). <see cref="Source"/> receipt (names <see cref="ReceiptLineId"/>, one price per
    /// receipt line) | manual | import. The current price is the latest <see cref="EffectiveOn"/>, then latest
    /// <see cref="RecordedAt"/>. Set <see cref="CreatedBy"/> explicitly (no audit interface on append-only rows).
    /// </summary>
    public partial class PartPrice : ITenantOwned
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PartId { get; set; }
        public Guid VendorId { get; set; }
        public decimal UnitPriceUsd { get; set; }
        public Guid? PurchaseUnitId { get; set; }
        public DateOnly EffectiveOn { get; set; }

        /// <summary>receipt, manual or import.</summary>
        public string Source { get; set; } = default!;

        public Guid? ReceiptLineId { get; set; }
        public Guid RecordedBy { get; set; }
        public DateTimeOffset RecordedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// app.requisition (M063; D16): <see cref="Number"/> unique per organization. <see cref="Kind"/> standard | direct (a
    /// direct requisition names <see cref="WorkOrderId"/>); <see cref="Source"/> manual | reorder_draft; one OPEN reorder
    /// draft per site and vendor, a null vendor counting once (<see cref="Run5PurchasingValues.RequisitionReorderDraftUnique"/>).
    /// <see cref="State"/> draft | submitted | approved | rejected | changed | ordered | cancelled; the database checks the
    /// facts each state needs (<see cref="Run5PurchasingValues.RequisitionState"/>, <see cref="Run5PurchasingValues.RequisitionCancelled"/>)
    /// and that <see cref="ApprovedBy"/> is never <see cref="RequesterUserId"/> (<see cref="Run5PurchasingValues.RequisitionApprover"/>);
    /// transitions are the service's. <see cref="RequesterUserId"/> has no user key (a Worker draft names the system actor).
    /// Number, kind, source, site and copied-from immutable (WW003).
    /// </summary>
    public partial class Requisition : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Number { get; set; } = default!;
        public string Kind { get; set; } = Run5PurchasingValues.KindStandard;
        public string Source { get; set; } = Run5PurchasingValues.SourceManual;
        public string State { get; set; } = Run5PurchasingValues.StateDraft;
        public Guid RequesterUserId { get; set; }

        /// <summary>human or system.</summary>
        public string DraftedByActorKind { get; set; } = "human";

        public Guid SiteId { get; set; }
        public Guid? VendorId { get; set; }
        public Guid? WorkOrderId { get; set; }
        public DateOnly? RequiredBy { get; set; }
        public string? Justification { get; set; }
        public decimal TotalUsd { get; set; }
        public bool SplitFlag { get; set; }
        public int SplitSiblingCount { get; set; }
        public Guid? SplitAcknowledgedBy { get; set; }
        public string? InsuranceOverrideReason { get; set; }
        public string? RejectedReason { get; set; }
        public string? CancelledReason { get; set; }
        public DateTimeOffset? CancelledAt { get; set; }
        public Guid? CancelledBy { get; set; }
        public Guid? CopiedFromRequisitionId { get; set; }
        public DateTimeOffset? SubmittedAt { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTimeOffset? OrderedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.requisition_line (M063): <see cref="LineNo"/> unique among live lines; <see cref="PartId"/> null only on a direct
    /// requisition (WW001, <see cref="Run5PurchasingValues.RequisitionLinePart"/>); quantity in the purchase unit with
    /// <see cref="ConversionFactor"/> to base. A reorder-suggested line names its part and alone carries
    /// <see cref="ReorderEvidence"/> (JSON object text); one live suggested line per requisition, part and storeroom
    /// (<see cref="Run5PurchasingValues.RequisitionLineReorderUnique"/>). Removed (soft) with who and when; a removed line is
    /// final (WW001).
    /// </summary>
    public partial class RequisitionLine : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RequisitionId { get; set; }
        public int LineNo { get; set; }
        public Guid? PartId { get; set; }
        public string Description { get; set; } = default!;
        public decimal Quantity { get; set; }
        public Guid? PurchaseUnitId { get; set; }
        public decimal ConversionFactor { get; set; } = 1m;
        public string? UnitText { get; set; }
        public decimal? EstimatedUnitPriceUsd { get; set; }
        public decimal? LineTotalUsd { get; set; }
        public Guid? CategoryId { get; set; }
        public Guid? StoreroomId { get; set; }
        public DateOnly? NeededBy { get; set; }
        public bool SuggestedByReorder { get; set; }
        public string? ReorderEvidence { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public bool RemovedByApprover { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.requisition_decision (M063, APPEND-ONLY): approve | reject | change of one round; a reason except for approve;
    /// one decision of a kind per round and person (<see cref="Run5PurchasingValues.DecisionRoundUnique"/>: the idempotent
    /// approve). <see cref="LineChanges"/> is JSON array text. Set <see cref="CreatedBy"/> explicitly.
    /// </summary>
    public partial class RequisitionDecision : ITenantOwned
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RequisitionId { get; set; }
        public int RoundNo { get; set; }

        /// <summary>approve, reject or change.</summary>
        public string Decision { get; set; } = default!;

        public Guid DecidedBy { get; set; }
        public DateTimeOffset DecidedAt { get; set; }
        public string? Reason { get; set; }
        public decimal AmountUsd { get; set; }

        /// <summary>approve or administer.</summary>
        public string RequiredLevel { get; set; } = default!;

        public bool SplitAcknowledged { get; set; }
        public string? LineChanges { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// app.purchase_order (M063; D17): <see cref="Number"/> unique per organization. <see cref="State"/> draft | approved |
    /// sent | partially_received | received | closed | cancelled; the database checks the who-and-when each state needs
    /// (<see cref="Run5PurchasingValues.OrderState"/>); <see cref="SentMethod"/> printed | handed_over | emailed_outside. The
    /// ship-to storeroom belongs to <see cref="SiteId"/>. One live order per requisition, vendor and ship-to storeroom
    /// (<see cref="Run5PurchasingValues.OrderRequisitionGroupUnique"/>). Number, vendor, requisition, ship-to and site
    /// immutable (WW003).
    /// </summary>
    public partial class PurchaseOrder : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Number { get; set; } = default!;
        public string State { get; set; } = Run5PurchasingValues.StateDraft;
        public Guid VendorId { get; set; }
        public Guid RequisitionId { get; set; }
        public Guid ShipToStoreroomId { get; set; }
        public Guid SiteId { get; set; }
        public int RevisionNo { get; set; }
        public decimal? ApprovedTotalUsd { get; set; }
        public decimal TotalUsd { get; set; }
        public DateOnly? ExpectedDate { get; set; }
        public string? PaymentTermsSnapshot { get; set; }
        public string? Notes { get; set; }
        public string? InsuranceOverrideReason { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public DateTimeOffset? SentAt { get; set; }
        public Guid? SentBy { get; set; }
        public string? SentMethod { get; set; }
        public string? CancelReason { get; set; }
        public string? CloseNote { get; set; }
        public DateTimeOffset? ClosedAt { get; set; }
        public Guid? ClosedBy { get; set; }
        public DateTimeOffset? CancelledAt { get; set; }
        public Guid? CancelledBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.purchase_order_line (M063): <see cref="LineNo"/> unique per order, traced to <see cref="RequisitionLineId"/>;
    /// quantity ordered &gt; 0 in the purchase unit; <see cref="ReceivedQty"/> and <see cref="ShortClosedQty"/> &gt;= 0 (purchase
    /// unit); a short-close reason exactly when a quantity is short-closed (<see cref="Run5PurchasingValues.OrderLineShortClose"/>).
    /// </summary>
    public partial class PurchaseOrderLine : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PurchaseOrderId { get; set; }
        public int LineNo { get; set; }
        public Guid RequisitionLineId { get; set; }
        public Guid? PartId { get; set; }
        public string Description { get; set; } = default!;
        public decimal QuantityOrdered { get; set; }
        public Guid? PurchaseUnitId { get; set; }
        public decimal ConversionFactor { get; set; } = 1m;
        public decimal UnitPriceUsd { get; set; }
        public decimal AmountUsd { get; set; }
        public DateOnly? ExpectedDate { get; set; }
        public Guid? WorkOrderId { get; set; }
        public Guid? StoreroomId { get; set; }
        public decimal ReceivedQty { get; set; }
        public decimal ShortClosedQty { get; set; }
        public string? ShortCloseReason { get; set; }
        public bool Cancelled { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.purchase_order_revision (M063, APPEND-ONLY): <see cref="RevisionNo"/> unique per order, reason 3 to 500,
    /// <see cref="Before"/> / <see cref="After"/> JSON object text and the totals. Set <see cref="CreatedBy"/> explicitly.
    /// </summary>
    public partial class PurchaseOrderRevision : ITenantOwned
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PurchaseOrderId { get; set; }
        public int RevisionNo { get; set; }
        public string Reason { get; set; } = default!;
        public Guid ChangedBy { get; set; }
        public DateTimeOffset ChangedAt { get; set; }
        public string Before { get; set; } = "{}";
        public string After { get; set; } = "{}";
        public decimal TotalBeforeUsd { get; set; }
        public decimal TotalAfterUsd { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// app.purchase_order_send_record (M063, APPEND-ONLY): who recorded the send of which revision and how
    /// (printed | handed_over | emailed_outside); <see cref="Reference"/> is never an email address
    /// (<see cref="Run5PurchasingValues.SendRecordReference"/>). Wrenchwell sends nothing. Set <see cref="CreatedBy"/>
    /// explicitly.
    /// </summary>
    public partial class PurchaseOrderSendRecord : ITenantOwned
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PurchaseOrderId { get; set; }
        public int RevisionNo { get; set; }
        public string Method { get; set; } = default!;
        public string? Reference { get; set; }
        public Guid SentBy { get; set; }
        public DateTimeOffset SentAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// app.po_receipt (M063, APPEND-ONLY header): <see cref="Number"/> ("RCV-") unique per organization; standard (names
    /// <see cref="PurchaseOrderId"/>) or direct (names <see cref="RequisitionId"/>, no order); <see cref="SiteId"/> snapshot;
    /// <see cref="IdempotencyKey"/> (the X-Client-Operation-Id) unique per organization
    /// (<see cref="Run5PurchasingValues.ReceiptIdempotencyUnique"/>). Set <see cref="CreatedBy"/> explicitly.
    /// </summary>
    public partial class PoReceipt : ITenantOwned
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Number { get; set; } = default!;
        public string Kind { get; set; } = Run5PurchasingValues.KindStandard;
        public Guid? PurchaseOrderId { get; set; }
        public Guid? RequisitionId { get; set; }
        public Guid SiteId { get; set; }
        public Guid ReceivedBy { get; set; }
        public DateTimeOffset ReceivedAt { get; set; }
        public string? PackingSlipRef { get; set; }
        public string? Note { get; set; }
        public string IdempotencyKey { get; set; } = default!;
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// app.po_receipt_line (M063): <see cref="Kind"/> receive | return; <see cref="State"/> held | accepted | returned. A
    /// receive line is inserted held (with <see cref="HoldReason"/>, no ledger row) or accepted; a return to vendor is a NEW
    /// line of kind return, inserted returned, naming <see cref="ReturnsReceiptLineId"/> and <see cref="ReturnReason"/>. An
    /// accepted or returned line is frozen (WW001, <see cref="Run5PurchasingValues.ReceiptLineFinal"/>) except that
    /// <see cref="LedgerTransactionId"/> may be set once from null. Only a held line is decided, never by its receiver
    /// (created_by; <see cref="Run5PurchasingValues.ReceiptLineDecider"/>). Quantities and prices immutable (WW003).
    /// </summary>
    public partial class PoReceiptLine : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PoReceiptId { get; set; }
        public int LineNo { get; set; }
        public Guid? PurchaseOrderLineId { get; set; }
        public Guid? PartId { get; set; }

        /// <summary>receive or return.</summary>
        public string Kind { get; set; } = Run5PurchasingValues.LineReceive;

        public decimal Quantity { get; set; }
        public decimal ConversionFactor { get; set; } = 1m;
        public decimal BaseQuantity { get; set; }
        public decimal? ReceivedUnitPriceUsd { get; set; }
        public decimal? OrderedUnitPriceUsd { get; set; }
        public decimal? PriceVariancePct { get; set; }
        public bool OverReceipt { get; set; }

        /// <summary>held, accepted or returned.</summary>
        public string State { get; set; } = default!;

        /// <summary>over_receipt, price_variance or work_order_closed.</summary>
        public string? HoldReason { get; set; }

        public Guid? BinId { get; set; }
        public Guid? LedgerTransactionId { get; set; }
        public Guid? WorkOrderPartLineId { get; set; }
        public Guid? ReturnsReceiptLineId { get; set; }
        public Guid? DecidedBy { get; set; }
        public DateTimeOffset? DecidedAt { get; set; }
        public string? DecisionReason { get; set; }
        public string? ReturnReason { get; set; }

        /// <summary>M068 (review fix C5): the expiry date entered with the quantity; a held line keeps it until its approval posts the receive row.</summary>
        public DateOnly? ExpiresOn { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.reorder_heartbeat (M063): one row per organization (<see cref="Run5PurchasingValues.ReorderHeartbeatOrgUnique"/>,
    /// the INSERT ... ON CONFLICT target of the hourly reorder job). <see cref="LastResult"/> ok | failed | skipped; a failed
    /// run names <see cref="FailureCode"/>.
    /// </summary>
    public partial class ReorderHeartbeat : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public DateTimeOffset LastRunAt { get; set; }
        public string LastResult { get; set; } = "ok";
        public string? FailureCode { get; set; }
        public int DraftsCreated { get; set; }
        public string? WorkerInstance { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>The constraint names and values of M062 and M063.</summary>
    public static class Run5PurchasingValues
    {
        public const string VendorNameLiveUnique = "ux_vendor_name_live";
        public const string VendorDeactivated = "ck_vendor_deactivated";
        public const string ContactEmail = "ck_vendor_contact_email";
        public const string ContactPrimaryUnique = "ux_vendor_contact_primary";

        /// <summary>WW001: a removed contact is final.</summary>
        public const string ContactRemovedFinal = "ck_vendor_contact_removed_final";

        public const string CertificateDates = "ck_vendor_insurance_certificate_dates";

        /// <summary>WW001: a certificate is never edited; a supersede is final.</summary>
        public const string CertificateFrozen = "ck_vendor_insurance_certificate_frozen";

        public const string PartVendorLiveUnique = "ux_part_vendor_live";
        public const string PartVendorPreferredUnique = "ux_part_vendor_preferred";
        public const string PartVendorPreferredActive = "ck_part_vendor_preferred_active";

        /// <summary>WW001: a removed part vendor link is final.</summary>
        public const string PartVendorRemovedFinal = "ck_part_vendor_removed_final";

        public const string PriceSource = "ck_part_price_source";
        public const string PriceReceiptLineUnique = "ux_part_price_receipt_line";

        public const string RequisitionNumberUnique = "uq_requisition_number";
        public const string RequisitionReorderDraftUnique = "ux_requisition_reorder_draft";
        public const string RequisitionDirect = "ck_requisition_direct";
        public const string RequisitionApprover = "ck_requisition_approver";
        public const string RequisitionCancelled = "ck_requisition_cancelled";
        public const string RequisitionState = "ck_requisition_state";
        public const string RequisitionLineNoUnique = "ux_requisition_line_no";
        public const string RequisitionLineReorderUnique = "ux_requisition_line_reorder";

        /// <summary>WW001 labels of tg_requisition_line_rules.</summary>
        public const string RequisitionLinePart = "ck_requisition_line_part";
        public const string RequisitionLineRemovedFinal = "ck_requisition_line_removed_final";

        public const string DecisionReason = "ck_requisition_decision_reason";
        public const string DecisionRoundUnique = "uq_requisition_decision_round";

        public const string OrderNumberUnique = "uq_purchase_order_number";
        public const string OrderRequisitionGroupUnique = "ux_purchase_order_requisition_group";
        public const string OrderState = "ck_purchase_order_state";
        public const string OrderLineShortClose = "ck_purchase_order_line_short_close";
        public const string RevisionNoUnique = "uq_purchase_order_revision_no";
        public const string SendRecordReference = "ck_purchase_order_send_record_reference";

        public const string ReceiptNumberUnique = "uq_po_receipt_number";
        public const string ReceiptIdempotencyUnique = "uq_po_receipt_idempotency_key";
        public const string ReceiptKind = "ck_po_receipt_kind";
        public const string ReceiptLineReturn = "ck_po_receipt_line_return";
        public const string ReceiptLineHold = "ck_po_receipt_line_hold";
        public const string ReceiptLineDecided = "ck_po_receipt_line_decided";
        public const string ReceiptLineDecider = "ck_po_receipt_line_decider";
        public const string ReceiptLineLedgerUnique = "ux_po_receipt_line_ledger";

        /// <summary>WW001 labels of tg_po_receipt_line_rules.</summary>
        public const string ReceiptLineTransition = "ck_po_receipt_line_transition";
        public const string ReceiptLineFinal = "ck_po_receipt_line_final";

        public const string ReorderHeartbeatOrgUnique = "uq_reorder_heartbeat_org";

        /// <summary>reminder_log.item_type of an insurance certificate (M062).</summary>
        public const string ReminderItemVendorCertificate = "vendor_insurance_certificate";

        public const string VendorActive = "active";
        public const string VendorInactive = "inactive";
        public const string KindStandard = "standard";
        public const string KindDirect = "direct";
        public const string SourceManual = "manual";
        public const string SourceReorderDraft = "reorder_draft";

        /// <summary>requisition.state and purchase_order.state values.</summary>
        public const string StateDraft = "draft";
        public const string StateSubmitted = "submitted";
        public const string StateApproved = "approved";
        public const string StateRejected = "rejected";
        public const string StateChanged = "changed";
        public const string StateOrdered = "ordered";
        public const string StateCancelled = "cancelled";
        public const string StateSent = "sent";
        public const string StatePartiallyReceived = "partially_received";
        public const string StateReceived = "received";
        public const string StateClosed = "closed";

        public const string LineReceive = "receive";
        public const string LineReturn = "return";
        public const string LineHeld = "held";
        public const string LineAccepted = "accepted";
        public const string LineReturned = "returned";
        public const string HoldOverReceipt = "over_receipt";
        public const string HoldPriceVariance = "price_variance";
        public const string HoldWorkOrderClosed = "work_order_closed";
        public const string PriceSourceReceipt = "receipt";
        public const string PriceSourceManual = "manual";
        public const string PriceSourceImport = "import";
        public const string SendPrinted = "printed";
        public const string SendHandedOver = "handed_over";
        public const string SendEmailedOutside = "emailed_outside";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M062 vendor tables and the M063 purchasing tables (hand-written), plus the M062 vendor key of
    /// part_supplier_number. Runs right after <see cref="HandWrittenModelRun5InventoryR2"/>. Every numeric is decimal.
    /// </summary>
    public static class HandWrittenModelRun5Purchasing
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Table<T>(ModelBuilder modelBuilder, string table, Action<EntityTypeBuilder<T>>? extra = null)
            where T : class, ITenantOwned, IVersioned, IAuditColumns
        {
            modelBuilder.Entity<T>(e =>
            {
                e.ToTable(table, "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(T).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                extra?.Invoke(e);
            });
        }

        private static void AppendOnly<T>(ModelBuilder modelBuilder, string table, Action<EntityTypeBuilder<T>>? extra = null)
            where T : class, ITenantOwned
        {
            modelBuilder.Entity<T>(e =>
            {
                e.ToTable(table, "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(T).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                extra?.Invoke(e);
            });
        }

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            // M062
            Table<Vendor>(modelBuilder, "vendor", e =>
            {
                e.Property(x => x.NameKey).HasComputedColumnSql("lower(regexp_replace(btrim(name), '[[:space:]]+', ' ', 'g'))", stored: true);
                e.Property(x => x.DeactivatedAt).HasColumnType("timestamptz");
                Fk<Vendor, AppUser>(e, nameof(Vendor.DeactivatedBy));
            });
            Table<VendorContact>(modelBuilder, "vendor_contact", e =>
            {
                e.Property(x => x.RemovedAt).HasColumnType("timestamptz");
                Fk<VendorContact, Vendor>(e, nameof(VendorContact.VendorId));
                Fk<VendorContact, AppUser>(e, nameof(VendorContact.RemovedBy));
            });
            Table<VendorInsuranceCertificate>(modelBuilder, "vendor_insurance_certificate", e =>
            {
                e.Property(x => x.EffectiveOn).HasColumnType("date");
                e.Property(x => x.ExpiresOn).HasColumnType("date");
                e.Property(x => x.SupersededAt).HasColumnType("timestamptz");
                Fk<VendorInsuranceCertificate, Vendor>(e, nameof(VendorInsuranceCertificate.VendorId));
                Fk<VendorInsuranceCertificate, FileObject>(e, nameof(VendorInsuranceCertificate.FileObjectId));
                Fk<VendorInsuranceCertificate, AppUser>(e, nameof(VendorInsuranceCertificate.SupersededBy));
            });
            Table<PartVendor>(modelBuilder, "part_vendor", e =>
            {
                e.Property(x => x.MinOrderQty).HasColumnType("numeric(18,4)");
                e.Property(x => x.OrderMultiple).HasColumnType("numeric(18,4)");
                e.Property(x => x.RemovedAt).HasColumnType("timestamptz");
                Fk<PartVendor, Part>(e, nameof(PartVendor.PartId));
                Fk<PartVendor, Vendor>(e, nameof(PartVendor.VendorId));
                Fk<PartVendor, UnitOfMeasure>(e, nameof(PartVendor.PurchaseUnitId));
                Fk<PartVendor, AppUser>(e, nameof(PartVendor.RemovedBy));
            });
            AppendOnly<PartPrice>(modelBuilder, "part_price", e =>
            {
                e.Property(x => x.UnitPriceUsd).HasColumnType("numeric(14,4)");
                e.Property(x => x.EffectiveOn).HasColumnType("date");
                e.Property(x => x.RecordedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                Fk<PartPrice, Part>(e, nameof(PartPrice.PartId));
                Fk<PartPrice, Vendor>(e, nameof(PartPrice.VendorId));
                Fk<PartPrice, UnitOfMeasure>(e, nameof(PartPrice.PurchaseUnitId));
                Fk<PartPrice, PoReceiptLine>(e, nameof(PartPrice.ReceiptLineId));
            });
            modelBuilder.Entity<PartSupplierNumber>(e => Fk<PartSupplierNumber, Vendor>(e, nameof(PartSupplierNumber.VendorId)));

            // M063
            Table<Requisition>(modelBuilder, "requisition", e =>
            {
                e.Property(x => x.RequiredBy).HasColumnType("date");
                e.Property(x => x.TotalUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.CancelledAt).HasColumnType("timestamptz");
                e.Property(x => x.SubmittedAt).HasColumnType("timestamptz");
                e.Property(x => x.ApprovedAt).HasColumnType("timestamptz");
                e.Property(x => x.OrderedAt).HasColumnType("timestamptz");
                e.HasIndex(x => new { x.OrgId, x.Number }).IsUnique().HasDatabaseName(Run5PurchasingValues.RequisitionNumberUnique);
                Fk<Requisition, Site>(e, nameof(Requisition.SiteId));
                Fk<Requisition, Vendor>(e, nameof(Requisition.VendorId));
                Fk<Requisition, WorkOrder>(e, nameof(Requisition.WorkOrderId));
                Fk<Requisition, AppUser>(e, nameof(Requisition.SplitAcknowledgedBy));
                Fk<Requisition, AppUser>(e, nameof(Requisition.CancelledBy));
                Fk<Requisition, AppUser>(e, nameof(Requisition.ApprovedBy));
                Fk<Requisition, Requisition>(e, nameof(Requisition.CopiedFromRequisitionId));
            });
            Table<RequisitionLine>(modelBuilder, "requisition_line", e =>
            {
                e.Property(x => x.Quantity).HasColumnType("numeric(18,4)");
                e.Property(x => x.ConversionFactor).HasColumnType("numeric(18,6)");
                e.Property(x => x.EstimatedUnitPriceUsd).HasColumnType("numeric(14,4)");
                e.Property(x => x.LineTotalUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.NeededBy).HasColumnType("date");
                e.Property(x => x.ReorderEvidence).HasColumnType("jsonb");
                e.Property(x => x.RemovedAt).HasColumnType("timestamptz");
                Fk<RequisitionLine, Requisition>(e, nameof(RequisitionLine.RequisitionId));
                Fk<RequisitionLine, Part>(e, nameof(RequisitionLine.PartId));
                Fk<RequisitionLine, UnitOfMeasure>(e, nameof(RequisitionLine.PurchaseUnitId));
                Fk<RequisitionLine, ConfigListValue>(e, nameof(RequisitionLine.CategoryId));
                Fk<RequisitionLine, StockLocation>(e, nameof(RequisitionLine.StoreroomId));
                Fk<RequisitionLine, AppUser>(e, nameof(RequisitionLine.RemovedBy));
            });
            AppendOnly<RequisitionDecision>(modelBuilder, "requisition_decision", e =>
            {
                e.Property(x => x.DecidedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.AmountUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.LineChanges).HasColumnType("jsonb");
                Fk<RequisitionDecision, Requisition>(e, nameof(RequisitionDecision.RequisitionId));
                Fk<RequisitionDecision, AppUser>(e, nameof(RequisitionDecision.DecidedBy));
            });
            Table<PurchaseOrder>(modelBuilder, "purchase_order", e =>
            {
                e.Property(x => x.ApprovedTotalUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.TotalUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.ExpectedDate).HasColumnType("date");
                e.Property(x => x.ApprovedAt).HasColumnType("timestamptz");
                e.Property(x => x.SentAt).HasColumnType("timestamptz");
                e.Property(x => x.ClosedAt).HasColumnType("timestamptz");
                e.Property(x => x.CancelledAt).HasColumnType("timestamptz");
                e.HasIndex(x => new { x.OrgId, x.Number }).IsUnique().HasDatabaseName(Run5PurchasingValues.OrderNumberUnique);
                Fk<PurchaseOrder, Vendor>(e, nameof(PurchaseOrder.VendorId));
                Fk<PurchaseOrder, Requisition>(e, nameof(PurchaseOrder.RequisitionId));
                Fk<PurchaseOrder, Site>(e, nameof(PurchaseOrder.SiteId));
                Fk<PurchaseOrder, StockLocation>(e, nameof(PurchaseOrder.ShipToStoreroomId));
                Fk<PurchaseOrder, AppUser>(e, nameof(PurchaseOrder.ApprovedBy));
                Fk<PurchaseOrder, AppUser>(e, nameof(PurchaseOrder.SentBy));
                Fk<PurchaseOrder, AppUser>(e, nameof(PurchaseOrder.ClosedBy));
                Fk<PurchaseOrder, AppUser>(e, nameof(PurchaseOrder.CancelledBy));
            });
            Table<PurchaseOrderLine>(modelBuilder, "purchase_order_line", e =>
            {
                e.Property(x => x.QuantityOrdered).HasColumnType("numeric(18,4)");
                e.Property(x => x.ConversionFactor).HasColumnType("numeric(18,6)");
                e.Property(x => x.UnitPriceUsd).HasColumnType("numeric(14,4)");
                e.Property(x => x.AmountUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.ExpectedDate).HasColumnType("date");
                e.Property(x => x.ReceivedQty).HasColumnType("numeric(18,4)");
                e.Property(x => x.ShortClosedQty).HasColumnType("numeric(18,4)");
                Fk<PurchaseOrderLine, PurchaseOrder>(e, nameof(PurchaseOrderLine.PurchaseOrderId));
                Fk<PurchaseOrderLine, RequisitionLine>(e, nameof(PurchaseOrderLine.RequisitionLineId));
                Fk<PurchaseOrderLine, Part>(e, nameof(PurchaseOrderLine.PartId));
                Fk<PurchaseOrderLine, UnitOfMeasure>(e, nameof(PurchaseOrderLine.PurchaseUnitId));
                Fk<PurchaseOrderLine, WorkOrder>(e, nameof(PurchaseOrderLine.WorkOrderId));
                Fk<PurchaseOrderLine, StockLocation>(e, nameof(PurchaseOrderLine.StoreroomId));
            });
            AppendOnly<PurchaseOrderRevision>(modelBuilder, "purchase_order_revision", e =>
            {
                e.Property(x => x.ChangedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.Before).HasColumnType("jsonb");
                e.Property(x => x.After).HasColumnType("jsonb");
                e.Property(x => x.TotalBeforeUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.TotalAfterUsd).HasColumnType("numeric(14,2)");
                Fk<PurchaseOrderRevision, PurchaseOrder>(e, nameof(PurchaseOrderRevision.PurchaseOrderId));
                Fk<PurchaseOrderRevision, AppUser>(e, nameof(PurchaseOrderRevision.ChangedBy));
            });
            AppendOnly<PurchaseOrderSendRecord>(modelBuilder, "purchase_order_send_record", e =>
            {
                e.Property(x => x.SentAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                Fk<PurchaseOrderSendRecord, PurchaseOrder>(e, nameof(PurchaseOrderSendRecord.PurchaseOrderId));
                Fk<PurchaseOrderSendRecord, AppUser>(e, nameof(PurchaseOrderSendRecord.SentBy));
            });
            AppendOnly<PoReceipt>(modelBuilder, "po_receipt", e =>
            {
                e.Property(x => x.ReceivedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.HasIndex(x => new { x.OrgId, x.Number }).IsUnique().HasDatabaseName(Run5PurchasingValues.ReceiptNumberUnique);
                e.HasIndex(x => new { x.OrgId, x.IdempotencyKey }).IsUnique().HasDatabaseName(Run5PurchasingValues.ReceiptIdempotencyUnique);
                Fk<PoReceipt, PurchaseOrder>(e, nameof(PoReceipt.PurchaseOrderId));
                Fk<PoReceipt, Requisition>(e, nameof(PoReceipt.RequisitionId));
                Fk<PoReceipt, Site>(e, nameof(PoReceipt.SiteId));
                Fk<PoReceipt, AppUser>(e, nameof(PoReceipt.ReceivedBy));
            });
            Table<PoReceiptLine>(modelBuilder, "po_receipt_line", e =>
            {
                e.Property(x => x.Quantity).HasColumnType("numeric(18,4)");
                e.Property(x => x.ConversionFactor).HasColumnType("numeric(18,6)");
                e.Property(x => x.BaseQuantity).HasColumnType("numeric(18,4)");
                e.Property(x => x.ReceivedUnitPriceUsd).HasColumnType("numeric(14,4)");
                e.Property(x => x.OrderedUnitPriceUsd).HasColumnType("numeric(14,4)");
                e.Property(x => x.PriceVariancePct).HasColumnType("numeric(9,4)");
                e.Property(x => x.DecidedAt).HasColumnType("timestamptz");
                e.Property(x => x.ExpiresOn).HasColumnType("date");
                Fk<PoReceiptLine, PoReceipt>(e, nameof(PoReceiptLine.PoReceiptId));
                Fk<PoReceiptLine, PurchaseOrderLine>(e, nameof(PoReceiptLine.PurchaseOrderLineId));
                Fk<PoReceiptLine, Part>(e, nameof(PoReceiptLine.PartId));
                Fk<PoReceiptLine, StockLocation>(e, nameof(PoReceiptLine.BinId));
                Fk<PoReceiptLine, StockTransaction>(e, nameof(PoReceiptLine.LedgerTransactionId));
                Fk<PoReceiptLine, WorkOrderPartLine>(e, nameof(PoReceiptLine.WorkOrderPartLineId));
                Fk<PoReceiptLine, PoReceiptLine>(e, nameof(PoReceiptLine.ReturnsReceiptLineId));
                Fk<PoReceiptLine, AppUser>(e, nameof(PoReceiptLine.DecidedBy));
            });
            Table<ReorderHeartbeat>(modelBuilder, "reorder_heartbeat", e =>
            {
                e.Property(x => x.LastRunAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.HasIndex(x => x.OrgId).IsUnique().HasDatabaseName(Run5PurchasingValues.ReorderHeartbeatOrgUnique);
            });
        }
    }
}
