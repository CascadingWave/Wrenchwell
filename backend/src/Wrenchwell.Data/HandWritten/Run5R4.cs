using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.count_sheet (M064; Run 5 D19, INV-28): <see cref="Number"/> ("CNT-") unique per organization; storeroom and its
    /// site snapshot; <see cref="Tier"/> A | B | C | adhoc; <see cref="PeriodKey"/> only on a tier sheet, unique per
    /// organization, storeroom and tier (<see cref="Run5R4Values.CountPeriodUnique"/>, the plan job's key); a tier sheet is
    /// always <see cref="Blind"/>. <see cref="State"/> follows the state table CN1 to CN8 exactly (WW001
    /// <see cref="Run5R4Values.CountTransition"/>; posted and cancelled final, <see cref="Run5R4Values.CountFinal"/>); the
    /// approver or rejecter counted no line (WW001 <see cref="Run5R4Values.CountApprover"/>). <see cref="PlannedBy"/> has no
    /// user key (the plan job names the system actor). Number, storeroom, site, tier, period, blind and planner immutable.
    /// </summary>
    public partial class CountSheet : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Number { get; set; } = default!;
        public Guid StoreroomId { get; set; }
        public Guid SiteId { get; set; }

        /// <summary>A, B, C or adhoc.</summary>
        public string Tier { get; set; } = default!;

        public string? PeriodKey { get; set; }
        public DateOnly ScheduledDate { get; set; }
        public bool Blind { get; set; } = true;
        public string State { get; set; } = Run5R4Values.CountPlanned;
        public Guid PlannedBy { get; set; }

        /// <summary>human or system.</summary>
        public string PlannedActorKind { get; set; } = "human";

        public DateTimeOffset? StartedAt { get; set; }
        public Guid? StartedBy { get; set; }
        public DateTimeOffset? SubmittedAt { get; set; }
        public Guid? SubmittedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public Guid? ApprovedBy { get; set; }

        /// <summary>The approver's note when an over-threshold recount is waived (only with an approval).</summary>
        public string? WaiveNote { get; set; }

        public DateTimeOffset? RejectedAt { get; set; }
        public Guid? RejectedBy { get; set; }
        public string? RejectedReason { get; set; }
        public DateTimeOffset? PostedAt { get; set; }
        public Guid? PostedBy { get; set; }
        public DateTimeOffset? CancelledAt { get; set; }
        public Guid? CancelledBy { get; set; }
        public string? CancelledReason { get; set; }
        public string? Note { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.count_line (M064): one line per sheet, part, bin and <see cref="Round"/> (1 the count, 2 the recount naming
    /// <see cref="RecountsLineId"/>). <see cref="SnapshotQuantity"/> is NEVER returned to a counter while the sheet is blind
    /// (K230). <see cref="CountedQuantity"/> &gt;= 0 with who and when together; <see cref="VarianceQuantity"/> = counted -
    /// expected (23514 <see cref="Run5R4Values.CountLineVariance"/>); <see cref="AdjustTransactionId"/> the posted ledger row
    /// (only for a non-zero variance; one line per ledger row). A count changes only while the sheet is in progress; a posted
    /// line never changes (WW001).
    /// </summary>
    public partial class CountLine : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SheetId { get; set; }
        public Guid PartId { get; set; }
        public Guid BinId { get; set; }
        public short Round { get; set; } = 1;
        public Guid? RecountsLineId { get; set; }
        public decimal SnapshotQuantity { get; set; }
        public decimal? CountedQuantity { get; set; }
        public Guid? CountedBy { get; set; }
        public DateTimeOffset? CountedAt { get; set; }
        public bool RecountRequested { get; set; }
        public decimal? ExpectedQuantity { get; set; }
        public decimal? VarianceQuantity { get; set; }
        public decimal? VarianceValueUsd { get; set; }
        public bool OverThreshold { get; set; }
        public Guid? AdjustTransactionId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.calibration_record (M065; D20, INV-30): <see cref="Number"/> ("CAL-", numbering kind calibration_record) unique
    /// per organization; the instrument asset; performed by a user or a provider (at least one); <see cref="Result"/> pass |
    /// fail | adjusted, server computed and equal to the live points at approval (WW001
    /// <see cref="Run5R4Values.CalibrationResult"/>); <see cref="NextDue"/> after performed_on, required on an approved pass or
    /// adjusted record. <see cref="State"/> draft | approved; the approver is neither the performer nor the recorder
    /// (created_by; 23514 <see cref="Run5R4Values.CalibrationApprover"/>). Approved = SEALED (WW001
    /// <see cref="Run5R4Values.CalibrationSealed"/>) except <see cref="FollowUpWorkOrderId"/>, settable once from null. A
    /// correction is a new record naming <see cref="CorrectsRecordId"/>.
    /// </summary>
    public partial class CalibrationRecord : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Number { get; set; } = default!;
        public Guid AssetId { get; set; }
        public DateOnly PerformedOn { get; set; }
        public Guid? PerformedByUserId { get; set; }
        public string? Provider { get; set; }
        public string StandardUsed { get; set; } = default!;
        public string? StandardCertificateRef { get; set; }
        public Guid? CertificateFileId { get; set; }

        /// <summary>pass, fail or adjusted.</summary>
        public string Result { get; set; } = default!;

        public DateOnly? NextDue { get; set; }
        public string State { get; set; } = Run5R4Values.CalibrationDraft;
        public Guid? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public Guid? CorrectsRecordId { get; set; }
        public Guid? FollowUpWorkOrderId { get; set; }
        public string? Note { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.calibration_point (M065): <see cref="PointNo"/> unique among live points of a record. In tolerance means
    /// nominal - minus &lt;= value &lt;= nominal + plus; <see cref="FoundInTolerance"/> and <see cref="LeftInTolerance"/> (null
    /// exactly when <see cref="AsLeftValue"/> is null) are written by the service and checked by the database. Removed (soft)
    /// in a draft edit. Added or changed only while the record is a draft (WW001 calibration_sealed).
    /// </summary>
    public partial class CalibrationPoint : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RecordId { get; set; }
        public int PointNo { get; set; }
        public decimal NominalValue { get; set; }
        public string Unit { get; set; } = default!;
        public decimal AsFoundValue { get; set; }
        public decimal? AsLeftValue { get; set; }
        public decimal TolerancePlus { get; set; }
        public decimal ToleranceMinus { get; set; }
        public bool FoundInTolerance { get; set; }
        public bool? LeftInTolerance { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>The constraint names and values of M064 to M066.</summary>
    public static class Run5R4Values
    {
        public const string CountNumberUnique = "uq_count_sheet_number";
        public const string CountPeriodUnique = "uq_count_sheet_period";
        public const string CountBlind = "ck_count_sheet_blind";
        public const string CountState = "ck_count_sheet_state";

        /// <summary>WW001 labels of tg_count_sheet_rules.</summary>
        public const string CountTransition = "ck_count_sheet_transition";
        public const string CountFinal = "ck_count_sheet_final";
        public const string CountApprover = "ck_count_sheet_approver";

        public const string CountLineRoundUnique = "uq_count_line_round";
        public const string CountLineCounted = "ck_count_line_counted";
        public const string CountLineRecount = "ck_count_line_recount";
        public const string CountLineVariance = "ck_count_line_variance";
        public const string CountLineAdjustUnique = "ux_count_line_adjust";

        /// <summary>WW001 labels of tg_count_line_rules.</summary>
        public const string CountLineInsert = "ck_count_line_insert";
        public const string CountLineCounting = "ck_count_line_counting";
        public const string CountLineFinal = "ck_count_line_final";
        public const string CountLinePosted = "ck_count_line_posted";

        public const string CalibrationNumberUnique = "uq_calibration_record_number";
        public const string CalibrationPerformer = "ck_calibration_record_performer";
        public const string CalibrationNextDue = "ck_calibration_record_next_due";
        public const string CalibrationApprover = "ck_calibration_record_approver";
        public const string CalibrationFollowUp = "ck_calibration_record_follow_up";
        public const string CalibrationFollowUpUnique = "ux_calibration_record_follow_up";

        /// <summary>WW001 labels: an approved record and its points are sealed; result and points checked at approval.</summary>
        public const string CalibrationSealed = "calibration_sealed";
        public const string CalibrationTransition = "ck_calibration_record_transition";
        public const string CalibrationPoints = "ck_calibration_record_points";
        public const string CalibrationResult = "ck_calibration_record_result";

        public const string CalibrationPointNoUnique = "ux_calibration_point_no";
        public const string CalibrationPointFound = "ck_calibration_point_found";
        public const string CalibrationPointLeft = "ck_calibration_point_left";

        public const string CountPlanned = "planned";
        public const string CountInProgress = "in_progress";
        public const string CountSubmitted = "submitted";
        public const string CountApproved = "approved";
        public const string CountRejected = "rejected";
        public const string CountPosted = "posted";
        public const string CountCancelled = "cancelled";
        public const string TierA = "A";
        public const string TierB = "B";
        public const string TierC = "C";
        public const string TierAdhoc = "adhoc";

        public const string CalibrationDraft = "draft";
        public const string CalibrationApproved = "approved";
        public const string ResultPass = "pass";
        public const string ResultFail = "fail";
        public const string ResultAdjusted = "adjusted";

        /// <summary>reminder_log.item_type values added by M066.</summary>
        public const string ReminderItemStockLot = "stock_lot";
        public const string ReminderItemCalibrationRecord = "calibration_record";

        /// <summary>numbering_sequence.applies_to and file_object.attached_to_type of a calibration record.</summary>
        public const string CalibrationRecordKind = "calibration_record";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M064 count tables and the M065 calibration tables (hand-written). Runs right after
    /// <see cref="HandWrittenModelRun5Purchasing"/>. Every numeric is decimal.
    /// </summary>
    public static class HandWrittenModelRun5R4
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
            Table<CountSheet>(modelBuilder, "count_sheet", e =>
            {
                e.Property(x => x.ScheduledDate).HasColumnType("date");
                e.Property(x => x.StartedAt).HasColumnType("timestamptz");
                e.Property(x => x.SubmittedAt).HasColumnType("timestamptz");
                e.Property(x => x.ApprovedAt).HasColumnType("timestamptz");
                e.Property(x => x.RejectedAt).HasColumnType("timestamptz");
                e.Property(x => x.PostedAt).HasColumnType("timestamptz");
                e.Property(x => x.CancelledAt).HasColumnType("timestamptz");
                e.HasIndex(x => new { x.OrgId, x.Number }).IsUnique().HasDatabaseName(Run5R4Values.CountNumberUnique);
                Fk<CountSheet, StockLocation>(e, nameof(CountSheet.StoreroomId));
                Fk<CountSheet, Site>(e, nameof(CountSheet.SiteId));
                Fk<CountSheet, AppUser>(e, nameof(CountSheet.StartedBy));
                Fk<CountSheet, AppUser>(e, nameof(CountSheet.SubmittedBy));
                Fk<CountSheet, AppUser>(e, nameof(CountSheet.ApprovedBy));
                Fk<CountSheet, AppUser>(e, nameof(CountSheet.RejectedBy));
                Fk<CountSheet, AppUser>(e, nameof(CountSheet.PostedBy));
                Fk<CountSheet, AppUser>(e, nameof(CountSheet.CancelledBy));
            });
            Table<CountLine>(modelBuilder, "count_line", e =>
            {
                e.Property(x => x.Round).HasColumnType("smallint");
                e.Property(x => x.SnapshotQuantity).HasColumnType("numeric(18,4)");
                e.Property(x => x.CountedQuantity).HasColumnType("numeric(18,4)");
                e.Property(x => x.CountedAt).HasColumnType("timestamptz");
                e.Property(x => x.ExpectedQuantity).HasColumnType("numeric(18,4)");
                e.Property(x => x.VarianceQuantity).HasColumnType("numeric(18,4)");
                e.Property(x => x.VarianceValueUsd).HasColumnType("numeric(14,2)");
                Fk<CountLine, CountSheet>(e, nameof(CountLine.SheetId));
                Fk<CountLine, Part>(e, nameof(CountLine.PartId));
                Fk<CountLine, StockLocation>(e, nameof(CountLine.BinId));
                Fk<CountLine, CountLine>(e, nameof(CountLine.RecountsLineId));
                Fk<CountLine, AppUser>(e, nameof(CountLine.CountedBy));
                Fk<CountLine, StockTransaction>(e, nameof(CountLine.AdjustTransactionId));
            });
            Table<CalibrationRecord>(modelBuilder, "calibration_record", e =>
            {
                e.Property(x => x.PerformedOn).HasColumnType("date");
                e.Property(x => x.NextDue).HasColumnType("date");
                e.Property(x => x.ApprovedAt).HasColumnType("timestamptz");
                e.HasIndex(x => new { x.OrgId, x.Number }).IsUnique().HasDatabaseName(Run5R4Values.CalibrationNumberUnique);
                Fk<CalibrationRecord, Asset>(e, nameof(CalibrationRecord.AssetId));
                Fk<CalibrationRecord, AppUser>(e, nameof(CalibrationRecord.PerformedByUserId));
                Fk<CalibrationRecord, FileObject>(e, nameof(CalibrationRecord.CertificateFileId));
                Fk<CalibrationRecord, AppUser>(e, nameof(CalibrationRecord.ApprovedBy));
                Fk<CalibrationRecord, CalibrationRecord>(e, nameof(CalibrationRecord.CorrectsRecordId));
                Fk<CalibrationRecord, WorkOrder>(e, nameof(CalibrationRecord.FollowUpWorkOrderId));
            });
            Table<CalibrationPoint>(modelBuilder, "calibration_point", e =>
            {
                e.Property(x => x.NominalValue).HasColumnType("numeric(18,6)");
                e.Property(x => x.AsFoundValue).HasColumnType("numeric(18,6)");
                e.Property(x => x.AsLeftValue).HasColumnType("numeric(18,6)");
                e.Property(x => x.TolerancePlus).HasColumnType("numeric(18,6)");
                e.Property(x => x.ToleranceMinus).HasColumnType("numeric(18,6)");
                e.Property(x => x.RemovedAt).HasColumnType("timestamptz");
                Fk<CalibrationPoint, CalibrationRecord>(e, nameof(CalibrationPoint.RecordId));
                Fk<CalibrationPoint, AppUser>(e, nameof(CalibrationPoint.RemovedBy));
            });
        }
    }
}
