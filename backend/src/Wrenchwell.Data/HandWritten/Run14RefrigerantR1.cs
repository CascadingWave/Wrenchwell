namespace Wrenchwell.Data.Entities
{
    /// <summary>M224 (RR1, F1351): the platform.pack that provisioned the class (null for a licensee class); passed to IPackActivityGuard by a pack-owned service.</summary>
    public partial class AssetClass
    {
        public Guid? PackId { get; set; }
    }

    /// <summary>M225 (REF-03, RR14, RC6): the provisional state of a review-task clock. The flag never changes; the state moves only
    /// provisional -> converted or provisional -> voided, once, and the decision is written once (tg_a_work_order_clock_provisional_guard, WW003).</summary>
    public partial class WorkOrderClock
    {
        /// <summary>The clock was started provisional (true for life).</summary>
        public bool Provisional { get; set; }

        /// <summary>provisional, converted or voided (<see cref="Run14RefrigerantValues.ProvisionalStates"/>); set exactly when <see cref="Provisional"/>.</summary>
        public string? ProvisionalState { get; set; }

        public Guid? ProvisionalDecidedBy { get; set; }

        /// <summary>The database clock of the decision.</summary>
        public DateTimeOffset? ProvisionalDecidedAt { get; set; }

        /// <summary>10 to 500 characters (trimmed); mandatory with a decision.</summary>
        public string? ProvisionalDecisionReason { get; set; }
    }

    /// <summary>
    /// app.refrigerant_transaction (M226; REF-09, REF-10; RR5, RC10): a pack-own append-only record of refrigerant added to, recovered from or
    /// removed for disposal from one appliance circuit. Never updated or deleted (WW001). Quantities are exact decimals (numeric(18,4) pounds;
    /// never double or float). recorded_at and service_date are set by the stamp trigger whatever the client sends (reload the row after the
    /// insert to read service_date when a value was sent).
    /// </summary>
    public partial class RefrigerantTransaction : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7; the client may send it (offline, REF-72).</summary>
        public Guid Id { get; set; }

        public Guid SiteId { get; set; }

        public Guid ApplianceAssetId { get; set; }

        /// <summary>add, recover or disposal_removal (<see cref="Run14RefrigerantValues.Directions"/>).</summary>
        public string Direction { get; set; } = default!;

        public DateTimeOffset OccurredAt { get; set; }

        public bool OccurredTimeKnown { get; set; } = true;

        /// <summary>The site-local date of <see cref="OccurredAt"/> in <see cref="SiteTimeZone"/> (set by the stamp trigger).</summary>
        public DateOnly? ServiceDate { get; set; }

        /// <summary>The IANA zone used (RR13).</summary>
        public string SiteTimeZone { get; set; } = default!;

        /// <summary>The database clock (set by the stamp trigger).</summary>
        public DateTimeOffset? RecordedAt { get; set; }

        public bool LateEntry { get; set; }

        /// <summary>3 to 500 characters (trimmed) when <see cref="LateEntry"/>.</summary>
        public string? LateReason { get; set; }

        /// <summary>1 to 60 characters.</summary>
        public string RefrigerantType { get; set; } = default!;

        /// <summary>Exact pounds, greater than zero.</summary>
        public decimal QuantityLb { get; set; }

        public decimal? EnteredPounds { get; set; }

        public decimal? EnteredOunces { get; set; }

        /// <summary>The full charge in force on the service date; null is unknown (never zero, REF-05).</summary>
        public decimal? FullChargeLb { get; set; }

        public Guid? FullChargeHistoryId { get; set; }

        /// <summary>JSON object text; every value a JSON string.</summary>
        public string ApplianceSnapshot { get; set; } = "{}";

        /// <summary>JSON array text of at most 40 objects ([{part, service}]).</summary>
        public string PartsServiced { get; set; } = "[]";

        public Guid? PerformerUserId { get; set; }

        /// <summary>3 to 200 characters, for a person with no account.</summary>
        public string? PerformerName { get; set; }

        /// <summary>JSON object text: the performer's qualification stamp.</summary>
        public string? PerformerCert { get; set; }

        public Guid? SupervisorUserId { get; set; }

        /// <summary>JSON object text: the supervisor's qualification stamp.</summary>
        public string? SupervisorCert { get; set; }

        /// <summary>At most 20 flags.</summary>
        public string[] StampFlags { get; set; } = [];

        public Guid? WorkOrderId { get; set; }

        public Guid? ReversesId { get; set; }

        public Guid? CorrectsId { get; set; }

        /// <summary>own, contractor or import (<see cref="Run14RefrigerantValues.Sources"/>).</summary>
        public string Source { get; set; } = Run14RefrigerantValues.SourceOwn;

        /// <summary>Always human.</summary>
        public string ActorKind { get; set; } = Run14RefrigerantValues.ActorHuman;

        /// <summary>The client operation id (idempotency), 8 to 100 characters.</summary>
        public string? OperationKey { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>Values and constraint names of M224 to M226 the services read.</summary>
    public static class Run14RefrigerantValues
    {
        public const string ProvisionalStateProvisional = "provisional";
        public const string ProvisionalStateConverted = "converted";
        public const string ProvisionalStateVoided = "voided";
        public static readonly string[] ProvisionalStates = [ProvisionalStateProvisional, ProvisionalStateConverted, ProvisionalStateVoided];

        public const int ProvisionalReasonMin = 10;
        public const int ProvisionalReasonMax = 500;

        public const string DirectionAdd = "add";
        public const string DirectionRecover = "recover";
        public const string DirectionDisposalRemoval = "disposal_removal";
        public static readonly string[] Directions = [DirectionAdd, DirectionRecover, DirectionDisposalRemoval];

        public const string SourceOwn = "own";
        public const string SourceContractor = "contractor";
        public const string SourceImport = "import";
        public static readonly string[] Sources = [SourceOwn, SourceContractor, SourceImport];

        public const string ActorHuman = "human";

        public const int LateReasonMin = 3;
        public const int LateReasonMax = 500;
        public const int RefrigerantTypeMax = 60;
        public const int PerformerNameMin = 3;
        public const int PerformerNameMax = 200;
        public const int OperationKeyMin = 8;
        public const int OperationKeyMax = 100;
        public const int PartsServicedMax = 40;
        public const int StampFlagsMax = 20;

        /// <summary>One ounce in pounds (exact).</summary>
        public const decimal PoundsPerOunce = 0.0625m;

        /// <summary>23505: one row per client operation (replay returns the first row).</summary>
        public const string OperationUnique = "ux_refrigerant_transaction_operation";

        /// <summary>23505: a row is reversed at most once.</summary>
        public const string ReversesUnique = "ux_refrigerant_transaction_reverses";

        /// <summary>23514: a reversal does not match the row it names, or names a reversal.</summary>
        public const string ReversalCheck = "ck_refrigerant_transaction_reversal";

        /// <summary>23514: the site time zone is unknown.</summary>
        public const string TimeZoneCheck = "ck_refrigerant_transaction_site_time_zone";

        /// <summary>WW003: the provisional flag, state transition or decision of a clock was changed.</summary>
        public const string ProvisionalGuard = "ck_work_order_clock_provisional_guard";

        /// <summary>The entity type of the transaction audit events.</summary>
        public const string TransactionEntityType = "refrigerant_transaction";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 14 R1: the M224 and M225 columns on existing entities and the M226 table (hand-written). Every M226 property maps to the snake_case column of the same name.</summary>
    internal static class HandWrittenModelRun14RefrigerantR1
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            // M224 and M225: asset_class and work_order_clock map their columns explicitly
            modelBuilder.Entity<AssetClass>(e => e.Property(x => x.PackId).HasColumnName("pack_id").HasColumnType("uuid"));
            modelBuilder.Entity<WorkOrderClock>(e =>
            {
                e.Property(x => x.Provisional).HasColumnName("provisional").HasColumnType("boolean");
                e.Property(x => x.ProvisionalState).HasColumnName("provisional_state").HasColumnType("text");
                e.Property(x => x.ProvisionalDecidedBy).HasColumnName("provisional_decided_by").HasColumnType("uuid");
                e.Property(x => x.ProvisionalDecidedAt).HasColumnName("provisional_decided_at").HasColumnType("timestamptz");
                e.Property(x => x.ProvisionalDecisionReason).HasColumnName("provisional_decision_reason").HasColumnType("text");
            });

            // M226
            modelBuilder.Entity<RefrigerantTransaction>(e =>
            {
                e.ToTable("refrigerant_transaction", "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(RefrigerantTransaction).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.OccurredAt).HasColumnType("timestamptz");
                e.Property(x => x.ServiceDate).HasColumnType("date").ValueGeneratedOnAdd();
                e.Property(x => x.RecordedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.QuantityLb).HasColumnType("numeric(18,4)");
                e.Property(x => x.EnteredPounds).HasColumnType("numeric(18,4)");
                e.Property(x => x.EnteredOunces).HasColumnType("numeric(18,4)");
                e.Property(x => x.FullChargeLb).HasColumnType("numeric(18,4)");
                e.Property(x => x.ApplianceSnapshot).HasColumnType("jsonb");
                e.Property(x => x.PartsServiced).HasColumnType("jsonb");
                e.Property(x => x.PerformerCert).HasColumnType("jsonb");
                e.Property(x => x.SupervisorCert).HasColumnType("jsonb");
                e.Property(x => x.StampFlags).HasColumnType("text[]");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.OperationKey }).IsUnique().HasDatabaseName(Run14RefrigerantValues.OperationUnique).HasFilter("operation_key IS NOT NULL");
                e.HasIndex(x => new { x.OrgId, x.ReversesId }).IsUnique().HasDatabaseName(Run14RefrigerantValues.ReversesUnique).HasFilter("reverses_id IS NOT NULL");
                Fk<RefrigerantTransaction, Site>(e, nameof(RefrigerantTransaction.SiteId));
                Fk<RefrigerantTransaction, Asset>(e, nameof(RefrigerantTransaction.ApplianceAssetId));
                Fk<RefrigerantTransaction, AttributeValueHistory>(e, nameof(RefrigerantTransaction.FullChargeHistoryId));
                Fk<RefrigerantTransaction, AppUser>(e, nameof(RefrigerantTransaction.PerformerUserId));
                Fk<RefrigerantTransaction, AppUser>(e, nameof(RefrigerantTransaction.SupervisorUserId));
                Fk<RefrigerantTransaction, WorkOrder>(e, nameof(RefrigerantTransaction.WorkOrderId));
            });
        }
    }
}
