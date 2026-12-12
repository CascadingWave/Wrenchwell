using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.part_alternate (M061; Run 5 D8, INV-02): <see cref="AlternatePartId"/> may replace <see cref="PartId"/>
    /// (<see cref="Direction"/> one_way) or each may replace the other (both). Never the part itself (23514,
    /// <see cref="Run5InventoryR2Values.AlternateSelf"/>); one LIVE row per unordered pair
    /// (<see cref="Run5InventoryR2Values.AlternateLiveUnique"/>, 23505). Approved exactly with who and when; an approval is
    /// never withdrawn or rewritten and a removed row is final (WW001). Part ids immutable (WW003). Never deleted.
    /// </summary>
    public partial class PartAlternate : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PartId { get; set; }
        public Guid AlternatePartId { get; set; }

        /// <summary>one_way or both.</summary>
        public string Direction { get; set; } = Run5InventoryR2Values.AlternateOneWay;

        public bool Approved { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public string? Note { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.part_class_suitability (M061; D9, INV-03): the part is (or is not) <see cref="Suitable"/> for an asset class. One
    /// LIVE row per part and class (<see cref="Run5InventoryR2Values.SuitabilityLiveUnique"/>); a clear sets
    /// <see cref="RemovedAt"/> / <see cref="RemovedBy"/> together (a later PUT may revive the row). The class hierarchy is
    /// app.asset_class.parent_class_id (M008).
    /// </summary>
    public partial class PartClassSuitability : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PartId { get; set; }
        public Guid AssetClassId { get; set; }
        public bool Suitable { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.part_attachment (M061; D9, INV-04): a stored file of a part, <see cref="Kind"/> photo | sds | other.
    /// <see cref="IsPrimary"/> only on a photo, one live primary photo per part
    /// (<see cref="Run5InventoryR2Values.AttachmentPrimaryPhotoUnique"/>); superseded (who and when together) only on an SDS,
    /// one live current SDS per part (<see cref="Run5InventoryR2Values.AttachmentCurrentSdsUnique"/>): supersede the old SDS
    /// before inserting the new one in the same transaction. A removed row is final and a supersede is never undone (WW001).
    /// Part, file and kind immutable (WW003).
    /// </summary>
    public partial class PartAttachment : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PartId { get; set; }
        public Guid FileObjectId { get; set; }

        /// <summary>photo, sds or other.</summary>
        public string Kind { get; set; } = default!;

        public string? Title { get; set; }
        public bool IsPrimary { get; set; }
        public DateTimeOffset? SupersededAt { get; set; }
        public Guid? SupersededBy { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.stock_transfer (M061; D13, INV-13): <see cref="Number"/> ("TRF-" + 6 digits) unique per organization; from and to
    /// storeroom (never the same) with their site snapshots (keyed against the storeroom's site). <see cref="State"/> draft >
    /// in_transit | cancelled, in_transit > received | cancelled; received and cancelled are final; the destination changes
    /// only while draft (all WW001, labelled). The shipped / received / cancelled who-and-when follow the state (23514,
    /// <see cref="Run5InventoryR2Values.TransferState"/>). Number and source immutable (WW003). Never deleted.
    /// </summary>
    public partial class StockTransfer : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Number { get; set; } = default!;
        public Guid FromStoreroomId { get; set; }
        public Guid ToStoreroomId { get; set; }
        public Guid FromSiteId { get; set; }
        public Guid ToSiteId { get; set; }

        /// <summary>draft, in_transit, received or cancelled.</summary>
        public string State { get; set; } = Run5InventoryR2Values.TransferDraft;

        public string? Reference { get; set; }
        public string? Note { get; set; }
        public DateTimeOffset? ShippedAt { get; set; }
        public Guid? ShippedBy { get; set; }
        public DateTimeOffset? ReceivedAt { get; set; }
        public Guid? ReceivedBy { get; set; }
        public DateTimeOffset? CancelledAt { get; set; }
        public Guid? CancelledBy { get; set; }
        public string? CancelReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.stock_transfer_line (M061): a part moved from a bin to a bin (never the same bin). <see cref="QuantityShipped"/>
    /// &gt; 0 (base unit); <see cref="QuantityReceived"/> 0 to shipped; a shortfall reason exactly when less was received than
    /// shipped (<see cref="Run5InventoryR2Values.TransferLineShortfall"/>). One LIVE line per transfer, part and source bin
    /// (<see cref="Run5InventoryR2Values.TransferLineLiveUnique"/>); a draft line is taken off by
    /// <see cref="RemovedAt"/> / <see cref="RemovedBy"/> (no DELETE). Added, and part / bins / quantity shipped / removal
    /// changed, only while the transfer is a draft (WW001, <see cref="Run5InventoryR2Values.TransferLineDraft"/>).
    /// </summary>
    public partial class StockTransferLine : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid TransferId { get; set; }
        public Guid PartId { get; set; }
        public Guid FromBinId { get; set; }
        public Guid ToBinId { get; set; }
        public decimal QuantityShipped { get; set; }
        public decimal? QuantityReceived { get; set; }
        public Guid? ShortfallReasonCodeId { get; set; }
        public Guid? OutTransactionId { get; set; }
        public Guid? InTransactionId { get; set; }
        public decimal? UnitCostUsd { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.part_line_review (M061; A1, APPEND-ONLY): the review decision of a work order part line, <see cref="Outcome"/>
    /// linked | created (with <see cref="PartId"/>) or dismissed (with <see cref="Reason"/>, no part). ww_app holds SELECT
    /// and INSERT only (UPDATE WW001, DELETE WW002). Not sealed with the order: on a closed or imported order this row is the
    /// record and the line itself is not updated. No updated_* or row_version columns, so not <see cref="IAuditColumns"/>:
    /// the writer sets <see cref="CreatedBy"/> itself.
    /// </summary>
    public partial class PartLineReview : ITenantOwned
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderPartLineId { get; set; }

        /// <summary>linked, created or dismissed.</summary>
        public string Outcome { get; set; } = default!;

        public Guid? PartId { get; set; }
        public string? Reason { get; set; }
        public Guid DecidedBy { get; set; }
        public DateTimeOffset DecidedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// M061 additions to app.work_order_part_line (D12, WOM-21, INV-15, INV-17): unit and storeroom, reserve requested,
    /// substitution reason (only on a substituted line) and approval (who and when together), review state none | open |
    /// linked | created | dismissed (default none: an older flagged line with 'none' reads as open), the review decision
    /// who and when exactly when decided, review reason and line cost. A line of a closed or imported order is sealed for
    /// every column (tg_work_order_child_sealed): record the review in <see cref="PartLineReview"/> instead.
    /// </summary>
    public partial class WorkOrderPartLine
    {
        public Guid? UnitId { get; set; }
        public Guid? StoreroomId { get; set; }
        public bool ReserveRequested { get; set; }
        public string? SubstitutionReason { get; set; }
        public Guid? SubstitutionApprovedBy { get; set; }
        public DateTimeOffset? SubstitutionApprovedAt { get; set; }
        public string ReviewState { get; set; } = Run5InventoryR2Values.ReviewNone;
        public Guid? ReviewDecidedBy { get; set; }
        public DateTimeOffset? ReviewDecidedAt { get; set; }
        public string? ReviewReason { get; set; }
        public decimal? LineCostUsd { get; set; }
    }

    /// <summary>M061 addition to app.pm_part_line (D18, PMS-17): the unit of the catalogue line.</summary>
    public partial class PmPartLine
    {
        public Guid? UnitId { get; set; }
    }

    /// <summary>
    /// M061 additions to app.stock_reservation (D10): released who and when (together, only when released,
    /// <see cref="Run5InventoryR2Values.ReservationReleasedAt"/>), when flagged aged (required while flagged_aged), and the
    /// work order and PM cycle served.
    /// </summary>
    public partial class StockReservation
    {
        public Guid? ReleasedBy { get; set; }
        public DateTimeOffset? ReleasedAt { get; set; }
        public DateTimeOffset? FlaggedAgedAt { get; set; }
        public Guid? WorkOrderId { get; set; }
        public Guid? PmCycleId { get; set; }
    }

    /// <summary>The constraint names and values of M061.</summary>
    public static class Run5InventoryR2Values
    {
        public const string AlternateSelf = "ck_part_alternate_self";
        public const string AlternateLiveUnique = "ux_part_alternate_live";

        /// <summary>WW001: an approval is never withdrawn or changed.</summary>
        public const string AlternateApprovalFinal = "ck_part_alternate_approval_final";

        public const string SuitabilityLiveUnique = "ux_part_class_suitability_live";
        public const string AttachmentCurrentSdsUnique = "ux_part_attachment_current_sds";
        public const string AttachmentPrimaryPhotoUnique = "ux_part_attachment_primary_photo";
        public const string AttachmentPrimary = "ck_part_attachment_primary";
        public const string AttachmentSuperseded = "ck_part_attachment_superseded";

        /// <summary>WW001: a superseded SDS stays superseded.</summary>
        public const string AttachmentSupersedeFinal = "ck_part_attachment_supersede_final";

        public const string TransferNumberUnique = "uq_stock_transfer_number";
        public const string TransferStorerooms = "ck_stock_transfer_storerooms";
        public const string TransferState = "ck_stock_transfer_state";

        /// <summary>WW001 labels of tg_stock_transfer_rules.</summary>
        public const string TransferTransition = "ck_stock_transfer_transition";
        public const string TransferFinal = "ck_stock_transfer_final";
        public const string TransferDestination = "ck_stock_transfer_destination";
        public const string TransferStoreroom = "ck_stock_transfer_storeroom";

        public const string TransferLineLiveUnique = "ux_stock_transfer_line_live";
        public const string TransferLineBins = "ck_stock_transfer_line_bins";
        public const string TransferLineReceived = "ck_stock_transfer_line_received";
        public const string TransferLineShortfall = "ck_stock_transfer_line_shortfall";

        /// <summary>WW001: lines change only while the transfer is a draft.</summary>
        public const string TransferLineDraft = "ck_stock_transfer_line_draft";

        public const string PartLineReviewState = "ck_work_order_part_line_review_state";
        public const string PartLineReviewDecided = "ck_work_order_part_line_review_decided";
        public const string PartLineSubstitution = "ck_work_order_part_line_substitution";
        public const string PartLineReviewOutcome = "ck_part_line_review_outcome";
        public const string ReservationReleasedAt = "ck_stock_reservation_released_at";
        public const string ReservationFlaggedAged = "ck_stock_reservation_flagged_aged";

        public const string AlternateOneWay = "one_way";
        public const string AlternateBoth = "both";
        public const string AttachmentPhoto = "photo";
        public const string AttachmentSds = "sds";
        public const string AttachmentOther = "other";
        public const string TransferDraft = "draft";
        public const string TransferInTransit = "in_transit";
        public const string TransferReceived = "received";
        public const string TransferCancelled = "cancelled";

        /// <summary>work_order_part_line.review_state values.</summary>
        public const string ReviewNone = "none";
        public const string ReviewOpen = "open";
        public const string ReviewLinked = "linked";
        public const string ReviewCreated = "created";
        public const string ReviewDismissed = "dismissed";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M061 inventory context tables and the M061 columns on work_order_part_line, pm_part_line and
    /// stock_reservation (hand-written). Runs right after <see cref="HandWrittenModelRun5Inventory"/>. Every numeric is
    /// decimal.
    /// </summary>
    public static class HandWrittenModelRun5InventoryR2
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

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            Table<PartAlternate>(modelBuilder, "part_alternate", e =>
            {
                e.Property(x => x.ApprovedAt).HasColumnType("timestamptz");
                e.Property(x => x.RemovedAt).HasColumnType("timestamptz");
                Fk<PartAlternate, Part>(e, nameof(PartAlternate.PartId));
                Fk<PartAlternate, Part>(e, nameof(PartAlternate.AlternatePartId));
                Fk<PartAlternate, AppUser>(e, nameof(PartAlternate.ApprovedBy));
                Fk<PartAlternate, AppUser>(e, nameof(PartAlternate.RemovedBy));
            });
            Table<PartClassSuitability>(modelBuilder, "part_class_suitability", e =>
            {
                e.Property(x => x.RemovedAt).HasColumnType("timestamptz");
                Fk<PartClassSuitability, Part>(e, nameof(PartClassSuitability.PartId));
                Fk<PartClassSuitability, AssetClass>(e, nameof(PartClassSuitability.AssetClassId));
                Fk<PartClassSuitability, AppUser>(e, nameof(PartClassSuitability.RemovedBy));
            });
            Table<PartAttachment>(modelBuilder, "part_attachment", e =>
            {
                e.Property(x => x.SupersededAt).HasColumnType("timestamptz");
                e.Property(x => x.RemovedAt).HasColumnType("timestamptz");
                Fk<PartAttachment, Part>(e, nameof(PartAttachment.PartId));
                Fk<PartAttachment, FileObject>(e, nameof(PartAttachment.FileObjectId));
                Fk<PartAttachment, AppUser>(e, nameof(PartAttachment.SupersededBy));
                Fk<PartAttachment, AppUser>(e, nameof(PartAttachment.RemovedBy));
            });
            Table<StockTransfer>(modelBuilder, "stock_transfer", e =>
            {
                e.Property(x => x.ShippedAt).HasColumnType("timestamptz");
                e.Property(x => x.ReceivedAt).HasColumnType("timestamptz");
                e.Property(x => x.CancelledAt).HasColumnType("timestamptz");
                e.HasIndex(x => new { x.OrgId, x.Number }).IsUnique().HasDatabaseName(Run5InventoryR2Values.TransferNumberUnique);
                Fk<StockTransfer, StockLocation>(e, nameof(StockTransfer.FromStoreroomId));
                Fk<StockTransfer, StockLocation>(e, nameof(StockTransfer.ToStoreroomId));
                Fk<StockTransfer, Site>(e, nameof(StockTransfer.FromSiteId));
                Fk<StockTransfer, Site>(e, nameof(StockTransfer.ToSiteId));
                Fk<StockTransfer, AppUser>(e, nameof(StockTransfer.ShippedBy));
                Fk<StockTransfer, AppUser>(e, nameof(StockTransfer.ReceivedBy));
                Fk<StockTransfer, AppUser>(e, nameof(StockTransfer.CancelledBy));
            });
            Table<StockTransferLine>(modelBuilder, "stock_transfer_line", e =>
            {
                e.Property(x => x.QuantityShipped).HasColumnType("numeric(18,4)");
                e.Property(x => x.QuantityReceived).HasColumnType("numeric(18,4)");
                e.Property(x => x.UnitCostUsd).HasColumnType("numeric(14,4)");
                e.Property(x => x.RemovedAt).HasColumnType("timestamptz");
                Fk<StockTransferLine, StockTransfer>(e, nameof(StockTransferLine.TransferId));
                Fk<StockTransferLine, Part>(e, nameof(StockTransferLine.PartId));
                Fk<StockTransferLine, StockLocation>(e, nameof(StockTransferLine.FromBinId));
                Fk<StockTransferLine, StockLocation>(e, nameof(StockTransferLine.ToBinId));
                Fk<StockTransferLine, ConfigListValue>(e, nameof(StockTransferLine.ShortfallReasonCodeId));
                Fk<StockTransferLine, StockTransaction>(e, nameof(StockTransferLine.OutTransactionId));
                Fk<StockTransferLine, StockTransaction>(e, nameof(StockTransferLine.InTransactionId));
                Fk<StockTransferLine, AppUser>(e, nameof(StockTransferLine.RemovedBy));
            });
            modelBuilder.Entity<PartLineReview>(e =>
            {
                e.ToTable("part_line_review", "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(PartLineReview).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.DecidedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                Fk<PartLineReview, WorkOrderPartLine>(e, nameof(PartLineReview.WorkOrderPartLineId));
                Fk<PartLineReview, Part>(e, nameof(PartLineReview.PartId));
                Fk<PartLineReview, AppUser>(e, nameof(PartLineReview.DecidedBy));
            });

            // M061: columns on existing tables
            modelBuilder.Entity<WorkOrderPartLine>(e =>
            {
                e.Property(x => x.UnitId).HasColumnName("unit_id").HasColumnType("uuid");
                e.Property(x => x.StoreroomId).HasColumnName("storeroom_id").HasColumnType("uuid");
                e.Property(x => x.ReserveRequested).HasColumnName("reserve_requested").HasColumnType("boolean");
                e.Property(x => x.SubstitutionReason).HasColumnName("substitution_reason");
                e.Property(x => x.SubstitutionApprovedBy).HasColumnName("substitution_approved_by").HasColumnType("uuid");
                e.Property(x => x.SubstitutionApprovedAt).HasColumnName("substitution_approved_at").HasColumnType("timestamptz");
                e.Property(x => x.ReviewState).HasColumnName("review_state");
                e.Property(x => x.ReviewDecidedBy).HasColumnName("review_decided_by").HasColumnType("uuid");
                e.Property(x => x.ReviewDecidedAt).HasColumnName("review_decided_at").HasColumnType("timestamptz");
                e.Property(x => x.ReviewReason).HasColumnName("review_reason");
                e.Property(x => x.LineCostUsd).HasColumnName("line_cost_usd").HasColumnType("numeric(14,2)");
                Fk<WorkOrderPartLine, UnitOfMeasure>(e, nameof(WorkOrderPartLine.UnitId));
                Fk<WorkOrderPartLine, StockLocation>(e, nameof(WorkOrderPartLine.StoreroomId));
                Fk<WorkOrderPartLine, AppUser>(e, nameof(WorkOrderPartLine.SubstitutionApprovedBy));
                Fk<WorkOrderPartLine, AppUser>(e, nameof(WorkOrderPartLine.ReviewDecidedBy));
            });
            modelBuilder.Entity<PmPartLine>(e =>
            {
                e.Property(x => x.UnitId).HasColumnName("unit_id").HasColumnType("uuid");
                Fk<PmPartLine, UnitOfMeasure>(e, nameof(PmPartLine.UnitId));
            });
            modelBuilder.Entity<StockReservation>(e =>
            {
                e.Property(x => x.ReleasedBy).HasColumnName("released_by").HasColumnType("uuid");
                e.Property(x => x.ReleasedAt).HasColumnName("released_at").HasColumnType("timestamptz");
                e.Property(x => x.FlaggedAgedAt).HasColumnName("flagged_aged_at").HasColumnType("timestamptz");
                e.Property(x => x.WorkOrderId).HasColumnName("work_order_id").HasColumnType("uuid");
                e.Property(x => x.PmCycleId).HasColumnName("pm_cycle_id").HasColumnType("uuid");
                Fk<StockReservation, AppUser>(e, nameof(StockReservation.ReleasedBy));
                Fk<StockReservation, WorkOrder>(e, nameof(StockReservation.WorkOrderId));
                Fk<StockReservation, PmCycle>(e, nameof(StockReservation.PmCycleId));
            });
        }
    }
}
