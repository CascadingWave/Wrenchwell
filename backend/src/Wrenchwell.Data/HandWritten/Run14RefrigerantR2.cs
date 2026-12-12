namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// M227 (REF-11, REF-12, REF-14; RC10, F1322): the R2 columns of app.refrigerant_transaction. The R1 configuration maps every property of
    /// this type to its snake_case column, so these are mapped there; the cylinder FK is configured in <see cref="HandWrittenModelRun14RefrigerantR2"/>.
    /// The row is still never updated: the values are written at insert. For a contractor row the technician is <see cref="PerformerName"/> (F1322).
    /// </summary>
    public partial class RefrigerantTransaction
    {
        /// <summary>The REQUESTED reason (<see cref="Run14RefrigerantR2Values.AdditionReasons"/> on an addition, <see cref="Run14RefrigerantR2Values.RemovalReasons"/>
        /// or none on a recovery, none on a disposal removal or a reversal). The effective code is a calculation input, never stored here.</summary>
        public string? ReasonCode { get; set; }

        /// <summary>3 to 500 characters; required on an addition whose code is not leak_service; on a reversal the reason, 10 to 500.</summary>
        public string? ReasonText { get; set; }

        /// <summary>Groups additions of one leak service event (REF-19), 1 to 80 characters; never on a reversal.</summary>
        public string? ServiceEventRef { get; set; }

        /// <summary>The source or destination cylinder (FK M231); a reversal repeats the original's.</summary>
        public Guid? CylinderId { get; set; }

        /// <summary>1 to 200 characters; required when <see cref="Source"/> is contractor.</summary>
        public string? ContractorCompany { get; set; }
    }

    /// <summary>
    /// app.refrigerant_transaction_addendum (M228; REF-11; F1322): one documentation event on a contractor transaction. Never updated or deleted
    /// (WW001). A corrected documentation names <see cref="SupersedesId"/>; the documentation state is derived from the head row, never stored.
    /// recorded_at is the database clock (set by the stamp trigger).
    /// </summary>
    public class RefrigerantTransactionAddendum : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7; the client may send it.</summary>
        public Guid Id { get; set; }

        /// <summary>The transaction's site.</summary>
        public Guid SiteId { get; set; }

        public Guid TransactionId { get; set; }

        /// <summary>contractor_documentation or note (<see cref="Run14RefrigerantR2Values.AddendumKinds"/>).</summary>
        public string Kind { get; set; } = default!;

        /// <summary>As stated on the document, 1 to 200 characters.</summary>
        public string? ContractorCompany { get; set; }

        /// <summary>The technician as stated on the document, 3 to 200 characters (F1322: R1's name for the person).</summary>
        public string? PerformerName { get; set; }

        /// <summary>As stated on the document, 1 to 100 characters.</summary>
        public string? CertificationType { get; set; }

        /// <summary>As stated on the document, 1 to 100 characters.</summary>
        public string? CertificationNumber { get; set; }

        /// <summary>The document register row of the attached copy.</summary>
        public Guid? DocumentId { get; set; }

        /// <summary>The site-local date the documentation was received.</summary>
        public DateOnly? ReceivedOn { get; set; }

        /// <summary>3 to 1000 characters; required on a note.</summary>
        public string? Note { get; set; }

        /// <summary>An earlier addendum of the same transaction and kind that this row corrects; one successor at most.</summary>
        public Guid? SupersedesId { get; set; }

        public DateTimeOffset OccurredAt { get; set; }

        /// <summary>The database clock (set by the stamp trigger).</summary>
        public DateTimeOffset? RecordedAt { get; set; }

        /// <summary>Always human.</summary>
        public string ActorKind { get; set; } = Run14RefrigerantValues.ActorHuman;

        /// <summary>The client operation id (idempotency), 8 to 100 characters.</summary>
        public string? OperationKey { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        /// <summary>The person who recorded the addendum.</summary>
        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.refrigerant_cylinder (M229; REF-15): one cylinder of one refrigerant type at its home site. Updatable only on the condition, size,
    /// tare, bin, status, retirement columns and notes (column-level grant); code, type, container class, site and created columns are
    /// immutable (WW003); active -> retired only, and a retired cylinder is frozen (WW003). Never deleted. Quantities are exact decimals.
    /// </summary>
    public class RefrigerantCylinder : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7; the client may send it.</summary>
        public Guid Id { get; set; }

        /// <summary>The home site (immutable).</summary>
        public Guid SiteId { get; set; }

        /// <summary>ID or lot number, 1 to 60 characters, unique per organization case-insensitive (immutable).</summary>
        public string CylinderCode { get; set; } = default!;

        /// <summary>1 to 60 characters (immutable).</summary>
        public string RefrigerantType { get; set; } = default!;

        /// <summary>virgin_purchased, recovered or reclaimed (<see cref="Run14RefrigerantR2Values.CylinderConditions"/>).</summary>
        public string Condition { get; set; } = default!;

        /// <summary>disposable or refillable (immutable; <see cref="Run14RefrigerantR2Values.ContainerClasses"/>).</summary>
        public string ContainerClass { get; set; } = default!;

        /// <summary>Nominal capacity in exact pounds, greater than zero.</summary>
        public decimal SizeLb { get; set; }

        public decimal? TareLb { get; set; }

        /// <summary>Optional stock bin (app.stock_location); no stock posting is made from the cylinder.</summary>
        public Guid? BinId { get; set; }

        /// <summary>active or retired.</summary>
        public string Status { get; set; } = Run14RefrigerantR2Values.CylinderActive;

        public DateTimeOffset? RetiredAt { get; set; }

        public Guid? RetiredBy { get; set; }

        /// <summary>10 to 500 characters; set exactly when retired.</summary>
        public string? RetiredReason { get; set; }

        /// <summary>1 to 1000 characters.</summary>
        public string? Notes { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.refrigerant_cylinder_event (M230; REF-15, REF-16; RC10): an append-only event of one cylinder. Never updated or deleted (WW001); a
    /// reversal repeats the kind, cylinder and quantities of the row it reverses. recorded_at and service_date are set by the stamp trigger.
    /// Quantities are exact decimals (numeric(18,4) pounds; never double or float).
    /// </summary>
    public class RefrigerantCylinderEvent : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7; the client may send it.</summary>
        public Guid Id { get; set; }

        /// <summary>The cylinder's site.</summary>
        public Guid SiteId { get; set; }

        public Guid CylinderId { get; set; }

        /// <summary><see cref="Run14RefrigerantR2Values.EventKinds"/>.</summary>
        public string EventKind { get; set; } = default!;

        public Guid? ReversesId { get; set; }

        public DateTimeOffset OccurredAt { get; set; }

        /// <summary>The site-local date of <see cref="OccurredAt"/> (set by the stamp trigger).</summary>
        public DateOnly? ServiceDate { get; set; }

        /// <summary>The IANA zone used.</summary>
        public string SiteTimeZone { get; set; } = default!;

        /// <summary>The database clock (set by the stamp trigger).</summary>
        public DateTimeOffset? RecordedAt { get; set; }

        public bool LateEntry { get; set; }

        /// <summary>3 to 500 characters when <see cref="LateEntry"/>.</summary>
        public string? LateReason { get; set; }

        /// <summary>receive: net pounds received; disposition: pounds leaving; greater than zero when set.</summary>
        public decimal? QuantityLb { get; set; }

        public decimal? GrossLb { get; set; }

        public decimal? TareLb { get; set; }

        /// <summary>Equals gross minus tare when all three are set.</summary>
        public decimal? NetLb { get; set; }

        /// <summary>weigh_out and weigh_in: the person holding the cylinder.</summary>
        public Guid? CustodyUserId { get; set; }

        public string? SupplierName { get; set; }

        public string? InvoiceRef { get; set; }

        /// <summary>Optional link to the INV receipt row; no posting is made from this table.</summary>
        public Guid? StockTransactionId { get; set; }

        /// <summary>count only: the snapshot at posting.</summary>
        public decimal? ExpectedNetLb { get; set; }

        public decimal? CountedNetLb { get; set; }

        /// <summary>count only: counted minus expected.</summary>
        public decimal? VarianceLb { get; set; }

        public decimal? ToleranceLb { get; set; }

        /// <summary>count only: abs(variance) greater than tolerance (strict).</summary>
        public bool? VarianceFlag { get; set; }

        /// <summary>variance_note: the count whose variance is explained.</summary>
        public Guid? VarianceOfId { get; set; }

        /// <summary><see cref="Run14RefrigerantR2Values.DispositionCodes"/>; disposition rows only.</summary>
        public string? DispositionCode { get; set; }

        public string? RecipientName { get; set; }

        public bool? RecipientIsReclaimer { get; set; }

        public DateOnly? DisposedOn { get; set; }

        public bool NoticeAcknowledged { get; set; }

        /// <summary>disposition: the recovery (recover or disposal_removal transaction) it concerns (FK M231).</summary>
        public Guid? RecoveryTransactionId { get; set; }

        /// <summary>3 to 1000 characters; on a reversal the reason (at least 10).</summary>
        public string? Note { get; set; }

        public Guid? PerformerUserId { get; set; }

        public string? PerformerName { get; set; }

        /// <summary>JSON object text: the performer's qualification stamp.</summary>
        public string? PerformerCert { get; set; }

        public Guid? SupervisorUserId { get; set; }

        /// <summary>JSON object text: the supervisor's qualification stamp.</summary>
        public string? SupervisorCert { get; set; }

        /// <summary>At most 20 flags.</summary>
        public string[] StampFlags { get; set; } = [];

        /// <summary>Always human.</summary>
        public string ActorKind { get; set; } = Run14RefrigerantValues.ActorHuman;

        public string? OperationKey { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>Values and constraint names of M227 to M231 the services read.</summary>
    public static class Run14RefrigerantR2Values
    {
        public const string ReasonLeakService = "leak_service";
        public const string ReasonNewInstallation = "new_installation";
        public const string ReasonPostRetrofit = "post_retrofit";
        public const string ReasonSeasonalVariance = "seasonal_variance";
        public const string ReasonOther = "other";
        public static readonly string[] AdditionReasons = [ReasonLeakService, ReasonNewInstallation, ReasonPostRetrofit, ReasonSeasonalVariance, ReasonOther];

        public const string ReasonSeasonalRemoval = "seasonal_removal";
        public const string ReasonLeakServiceRemoval = "leak_service_removal";
        public const string ReasonRetrofitRemoval = "retrofit_removal";
        public const string ReasonOtherRemoval = "other_removal";
        public static readonly string[] RemovalReasons = [ReasonSeasonalRemoval, ReasonLeakServiceRemoval, ReasonRetrofitRemoval, ReasonOtherRemoval];

        public const int ReasonTextMin = 3;
        public const int ReversalReasonMin = 10;
        public const int ReasonTextMax = 500;
        public const int ServiceEventRefMax = 80;
        public const int ContractorCompanyMax = 200;

        public const string AddendumContractorDocumentation = "contractor_documentation";
        public const string AddendumNote = "note";
        public static readonly string[] AddendumKinds = [AddendumContractorDocumentation, AddendumNote];
        public const int CertificationFieldMax = 100;
        public const int NoteMin = 3;
        public const int NoteMax = 1000;

        public const string CylinderActive = "active";
        public const string CylinderRetired = "retired";
        public static readonly string[] CylinderStatuses = [CylinderActive, CylinderRetired];
        public static readonly string[] CylinderConditions = ["virgin_purchased", "recovered", "reclaimed"];
        public static readonly string[] ContainerClasses = ["disposable", "refillable"];
        public const int CylinderCodeMax = 60;
        public const int RetiredReasonMin = 10;
        public const int RetiredReasonMax = 500;

        public const string EventReceive = "receive";
        public const string EventWeighOut = "weigh_out";
        public const string EventWeighIn = "weigh_in";
        public const string EventCount = "count";
        public const string EventDisposition = "disposition";
        public const string EventVarianceNote = "variance_note";
        public static readonly string[] EventKinds = [EventReceive, EventWeighOut, EventWeighIn, EventCount, EventDisposition, EventVarianceNote];

        public const string DispositionHeld = "held";
        public const string DispositionSold = "sold";
        public static readonly string[] DispositionCodes = [DispositionHeld, "returned_to_supplier", "sent_to_reclaimer", "destroyed", DispositionSold, "other"];
        public static readonly string[] DispositionsNamingRecipient = ["returned_to_supplier", "sent_to_reclaimer", DispositionSold];

        /// <summary>23514: the reason code, text or direction do not agree (M227, checked on new rows).</summary>
        public const string ReasonCheck = "ck_refrigerant_transaction_reason";

        /// <summary>23514: a contractor row without its company or technician.</summary>
        public const string ContractorCheck = "ck_refrigerant_transaction_contractor";

        /// <summary>23514: a reversal names another cylinder than the row it reverses.</summary>
        public const string ReversalCylinderCheck = "ck_refrigerant_transaction_reversal_cylinder";

        /// <summary>23514: the addendum's transaction is not a contractor row of its site, or is a reversal.</summary>
        public const string AddendumTransactionCheck = "ck_refrigerant_transaction_addendum_transaction";

        /// <summary>23505: an addendum already has a successor.</summary>
        public const string AddendumSupersedesUnique = "ux_refrigerant_transaction_addendum_supersedes";

        public const string AddendumOperationUnique = "ux_refrigerant_transaction_addendum_operation";

        /// <summary>23505: the cylinder code exists in the organization (409 cylinder_code_exists).</summary>
        public const string CylinderCodeUnique = "ux_refrigerant_cylinder_code";

        /// <summary>WW003: a cylinder not registered active, or a retired cylinder changed.</summary>
        public const string CylinderLifecycle = "ck_refrigerant_cylinder_lifecycle";

        /// <summary>23514: the event's cylinder is retired or of another site.</summary>
        public const string EventCylinderCheck = "ck_refrigerant_cylinder_event_cylinder";

        /// <summary>23514: an event reversal does not match the row it names, or names a reversal.</summary>
        public const string EventReversalCheck = "ck_refrigerant_cylinder_event_reversal";

        /// <summary>23505: an event is reversed at most once.</summary>
        public const string EventReversesUnique = "ux_refrigerant_cylinder_event_reverses";

        public const string EventOperationUnique = "ux_refrigerant_cylinder_event_operation";

        /// <summary>23514: the event's site time zone is unknown.</summary>
        public const string EventTimeZoneCheck = "ck_refrigerant_cylinder_event_site_time_zone";

        public const string AddendumEntityType = "refrigerant_transaction_addendum";
        public const string CylinderEntityType = "refrigerant_cylinder";
        public const string CylinderEventEntityType = "refrigerant_cylinder_event";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 14 R2: the M227 cylinder FK on refrigerant_transaction and the M228 to M230 tables (hand-written). Every property maps to the
    /// snake_case column of the same name.</summary>
    internal static class HandWrittenModelRun14RefrigerantR2
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        private static void Common<T>(EntityTypeBuilder<T> e, string table)
            where T : class
        {
            e.ToTable(table, "app");
            e.HasKey("OrgId", "Id");
            foreach (var p in typeof(T).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
            e.Property("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("now()");
            e.Property("UpdatedAt").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
            e.Property("RowVersion").IsConcurrencyToken();
        }

        public static void Configure(ModelBuilder modelBuilder)
        {
            // M227 and M231: the R1 configuration maps the new columns by name; the cylinder FK
            modelBuilder.Entity<RefrigerantTransaction>(e => Fk<RefrigerantTransaction, RefrigerantCylinder>(e, nameof(RefrigerantTransaction.CylinderId)));

            // M228
            modelBuilder.Entity<RefrigerantTransactionAddendum>(e =>
            {
                Common(e, "refrigerant_transaction_addendum");
                e.Property(x => x.ReceivedOn).HasColumnType("date");
                e.Property(x => x.OccurredAt).HasColumnType("timestamptz");
                e.Property(x => x.RecordedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.HasIndex(x => new { x.OrgId, x.OperationKey }).IsUnique().HasDatabaseName(Run14RefrigerantR2Values.AddendumOperationUnique).HasFilter("operation_key IS NOT NULL");
                e.HasIndex(x => new { x.OrgId, x.SupersedesId }).IsUnique().HasDatabaseName(Run14RefrigerantR2Values.AddendumSupersedesUnique).HasFilter("supersedes_id IS NOT NULL");
                Fk<RefrigerantTransactionAddendum, Site>(e, nameof(RefrigerantTransactionAddendum.SiteId));
                Fk<RefrigerantTransactionAddendum, RefrigerantTransaction>(e, nameof(RefrigerantTransactionAddendum.TransactionId));
                Fk<RefrigerantTransactionAddendum, Document>(e, nameof(RefrigerantTransactionAddendum.DocumentId));
                // the self keys (supersedes_id here, reverses_id and variance_of_id on the event) are database FKs only, as R1's reverses_id
            });

            // M229
            modelBuilder.Entity<RefrigerantCylinder>(e =>
            {
                Common(e, "refrigerant_cylinder");
                e.Property(x => x.SizeLb).HasColumnType("numeric(18,4)");
                e.Property(x => x.TareLb).HasColumnType("numeric(18,4)");
                e.Property(x => x.RetiredAt).HasColumnType("timestamptz");
                Fk<RefrigerantCylinder, Site>(e, nameof(RefrigerantCylinder.SiteId));
                Fk<RefrigerantCylinder, StockLocation>(e, nameof(RefrigerantCylinder.BinId));
                Fk<RefrigerantCylinder, AppUser>(e, nameof(RefrigerantCylinder.RetiredBy));
            });

            // M230 (and the M231 recovery transaction FK)
            modelBuilder.Entity<RefrigerantCylinderEvent>(e =>
            {
                Common(e, "refrigerant_cylinder_event");
                e.Property(x => x.OccurredAt).HasColumnType("timestamptz");
                e.Property(x => x.ServiceDate).HasColumnType("date").ValueGeneratedOnAdd();
                e.Property(x => x.RecordedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.DisposedOn).HasColumnType("date");
                e.Property(x => x.QuantityLb).HasColumnType("numeric(18,4)");
                e.Property(x => x.GrossLb).HasColumnType("numeric(18,4)");
                e.Property(x => x.TareLb).HasColumnType("numeric(18,4)");
                e.Property(x => x.NetLb).HasColumnType("numeric(18,4)");
                e.Property(x => x.ExpectedNetLb).HasColumnType("numeric(18,4)");
                e.Property(x => x.CountedNetLb).HasColumnType("numeric(18,4)");
                e.Property(x => x.VarianceLb).HasColumnType("numeric(18,4)");
                e.Property(x => x.ToleranceLb).HasColumnType("numeric(18,4)");
                e.Property(x => x.PerformerCert).HasColumnType("jsonb");
                e.Property(x => x.SupervisorCert).HasColumnType("jsonb");
                e.Property(x => x.StampFlags).HasColumnType("text[]");
                e.HasIndex(x => new { x.OrgId, x.OperationKey }).IsUnique().HasDatabaseName(Run14RefrigerantR2Values.EventOperationUnique).HasFilter("operation_key IS NOT NULL");
                e.HasIndex(x => new { x.OrgId, x.ReversesId }).IsUnique().HasDatabaseName(Run14RefrigerantR2Values.EventReversesUnique).HasFilter("reverses_id IS NOT NULL");
                Fk<RefrigerantCylinderEvent, Site>(e, nameof(RefrigerantCylinderEvent.SiteId));
                Fk<RefrigerantCylinderEvent, RefrigerantCylinder>(e, nameof(RefrigerantCylinderEvent.CylinderId));
                Fk<RefrigerantCylinderEvent, AppUser>(e, nameof(RefrigerantCylinderEvent.CustodyUserId));
                Fk<RefrigerantCylinderEvent, StockTransaction>(e, nameof(RefrigerantCylinderEvent.StockTransactionId));
                Fk<RefrigerantCylinderEvent, RefrigerantTransaction>(e, nameof(RefrigerantCylinderEvent.RecoveryTransactionId));
                Fk<RefrigerantCylinderEvent, AppUser>(e, nameof(RefrigerantCylinderEvent.PerformerUserId));
                Fk<RefrigerantCylinderEvent, AppUser>(e, nameof(RefrigerantCylinderEvent.SupervisorUserId));
            });
        }
    }
}
