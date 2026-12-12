namespace Wrenchwell.Data.Entities
{
    /// <summary>M211 (FL2, FL3, FL5): the class rules a pack ships (JSON object text: fleet_class, required_fields, protected_fields, action_verbs,
    /// disposal_reason_list, disposal_guards, meters), copied at switch-on and when a newer content version is pinned; null for a licensee class.</summary>
    public partial class AssetClass
    {
        public string? PackConfig { get; set; }
    }

    /// <summary>M211 (FL26, F1205): the placement stamp of a hold placed from a pack source (both null otherwise; never changed after the insert, WW003).</summary>
    public partial class Hold
    {
        /// <summary>The platform.pack_content_version the hold was placed under.</summary>
        public Guid? ContentVersionId { get; set; }

        /// <summary>JSON object text of the clearance rule copied at placement.</summary>
        public string? ClearanceRuleSnapshot { get; set; }
    }

    /// <summary>M211 (F1206): the stable code of a class meter (for example odometer, engine_hours); unique per asset; write-once (WW001).</summary>
    public partial class Meter
    {
        public string? Code { get; set; }
    }

    /// <summary>M211 (FL14, FLT-10-AC2): the template may ship without steps; starting from an empty template is refused (422 template_empty).</summary>
    public partial class ChecklistTemplate
    {
        public bool EmptyAllowed { get; set; }
    }

    /// <summary>
    /// app.asset_disposal_decision (M212, FL5, F1224): a person's decision about one blocker of an asset's disposal (a clock, an out-of-service
    /// episode or an out-of-service order); one per blocker; append-only (no UPDATE, no DELETE); decided_at is the database clock.
    /// </summary>
    public partial class AssetDisposalDecision : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        public Guid Id { get; set; }

        public Guid AssetId { get; set; }

        /// <summary>clock, out_of_service or out_of_service_order (<see cref="Run13FleetValues.BlockerKinds"/>).</summary>
        public string BlockerKind { get; set; } = default!;

        /// <summary>The clock instance, status episode or order the decision is about (no FK; kind-checked by the service).</summary>
        public Guid BlockerId { get; set; }

        /// <summary>closed_with_reason or ended_by_owner_change.</summary>
        public string Decision { get; set; } = default!;

        /// <summary>10 to 500 characters (trimmed).</summary>
        public string Reason { get; set; } = default!;

        public Guid DecidedBy { get; set; }

        /// <summary>The database clock of the insert (the default and the trigger set it when null).</summary>
        public DateTimeOffset? DecidedAt { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>Values and constraint names of M211 and M212 the services read.</summary>
    public static class Run13FleetValues
    {
        public const string BlockerClock = "clock";
        public const string BlockerOutOfService = "out_of_service";
        public const string BlockerOutOfServiceOrder = "out_of_service_order";
        public static readonly string[] BlockerKinds = [BlockerClock, BlockerOutOfService, BlockerOutOfServiceOrder];

        public const string DecisionClosedWithReason = "closed_with_reason";
        public const string DecisionEndedByOwnerChange = "ended_by_owner_change";
        public static readonly string[] Decisions = [DecisionClosedWithReason, DecisionEndedByOwnerChange];

        public const int ReasonMin = 10;
        public const int ReasonMax = 500;

        /// <summary>23505: one decision per blocker (409).</summary>
        public const string DecisionBlockerUnique = "uq_asset_disposal_decision_blocker";

        /// <summary>23505: one meter per asset and code.</summary>
        public const string MeterCodeUnique = "ux_meter_code";

        /// <summary>The meter code shape (ck_meter_code).</summary>
        public const string MeterCodePattern = "^[a-z][a-z0-9_]{0,59}$";

        /// <summary>The entity type of the decision audit event (assets.disposal.decision_recorded).</summary>
        public const string DecisionEntityType = "asset_disposal_decision";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 13 R1: the M211 columns on existing entities and the M212 table (hand-written). Every M212 property maps to the snake_case column of the same name.</summary>
    internal static class HandWrittenModelRun13FleetR1
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            // M211: generated entities (asset_class, meter) map columns explicitly; hold and checklist_template are mapped by name by their
            // hand-written table mappings, so only the column type is added for them (named again here for clarity)
            modelBuilder.Entity<AssetClass>(e => e.Property(x => x.PackConfig).HasColumnName("pack_config").HasColumnType("jsonb"));
            modelBuilder.Entity<Hold>(e =>
            {
                e.Property(x => x.ContentVersionId).HasColumnName("content_version_id").HasColumnType("uuid");
                e.Property(x => x.ClearanceRuleSnapshot).HasColumnName("clearance_rule_snapshot").HasColumnType("jsonb");
            });
            modelBuilder.Entity<Meter>(e => e.Property(x => x.Code).HasColumnName("code").HasColumnType("text"));
            modelBuilder.Entity<ChecklistTemplate>(e => e.Property(x => x.EmptyAllowed).HasColumnName("empty_allowed").HasColumnType("boolean"));

            // M212
            modelBuilder.Entity<AssetDisposalDecision>(e =>
            {
                e.ToTable("asset_disposal_decision", "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(AssetDisposalDecision).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.DecidedAt).HasColumnType("timestamptz").HasDefaultValueSql("clock_timestamp()");
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                // M243 (Run 14 R5) re-created the key under the same name with for_action: one decision per blocker and action
                e.HasIndex(x => new { x.OrgId, x.ForAction, x.BlockerKind, x.BlockerId }).IsUnique().HasDatabaseName(Run13FleetValues.DecisionBlockerUnique);
                Fk<AssetDisposalDecision, Asset>(e, nameof(AssetDisposalDecision.AssetId));
                Fk<AssetDisposalDecision, AppUser>(e, nameof(AssetDisposalDecision.DecidedBy));
            });
        }
    }
}
