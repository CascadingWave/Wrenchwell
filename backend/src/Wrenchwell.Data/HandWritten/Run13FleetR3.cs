namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// rules.retention_anchor_stamp (M217, FL6, FL36; FLT-21, FLT-22): the anchor of one clock slot of one record is present (anchor event and
    /// site-local anchor date). One per record type, record and slot; the identity never changes (WW003) and the anchor date only moves later
    /// (WW002); never deleted. The slot end date is the anchor date plus the period of the slot's applicable policy (not stored).
    /// </summary>
    public partial class RetentionAnchorStamp : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        public Guid Id { get; set; }

        public Guid RecordTypeId { get; set; }

        /// <summary>The record of that type (a core table row or a pack record; polymorphic key, no FK).</summary>
        public Guid RecordId { get; set; }

        /// <summary>1 or 2 (<see cref="Run13FleetR3Values.ClockSlots"/>).</summary>
        public short ClockSlot { get; set; }

        /// <summary>The anchor the policy names (for example closed, asset.disposed, pack_record.field:inspection_date), 1 to 200 characters.</summary>
        public string AnchorEvent { get; set; } = default!;

        /// <summary>The site-local date of the anchor.</summary>
        public DateOnly AnchorDate { get; set; }

        public DateTimeOffset StampedAt { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>M217 (FL6, FL36): the clock slot of a policy (1 or 2; every earlier row is 1) and its pack class filter (null: every record of the type).</summary>
    public partial class RetentionPolicy
    {
        public short ClockSlot { get; set; } = 1;

        /// <summary>A pack class code (for example vehicle): the policy applies only to records of assets of that class; 1 to 120 characters.</summary>
        public string? AppliesToClassCode { get; set; }
    }

    /// <summary>M218 (FLT-20, F1214): the pack flag code of a pack_flag target (set exactly on that type; never changed, WW003).</summary>
    public partial class PmTarget
    {
        public string? PackFlagCode { get; set; }
    }

    /// <summary>M218 (FLT-20, FLT-35, FLT-41; FL15): JSON array text of the record types whose signed record completes a cycle; null for a PM completed as before.</summary>
    public partial class PmSchedule
    {
        public string? CompletionSources { get; set; }
    }

    /// <summary>M218 (FLT-19, FL7): the value stamped at create for the type, and the pack class code the requirement is limited to (null: every order of the type).</summary>
    public partial class CustomFieldTypeRequirement
    {
        /// <summary>1 to 2000 characters.</summary>
        public string? DefaultValue { get; set; }

        /// <summary>1 to 120 characters (for example vehicle).</summary>
        public string? AssetClassCode { get; set; }
    }

    /// <summary>M218 (FLT-19, the M127 pattern): the code of the pack item the field was provisioned from (null for a licensee field); write-once (WW001).</summary>
    public partial class CustomFieldDefinition
    {
        public string? PackItemCode { get; set; }
    }

    /// <summary>M218 (F1205, FL26): the platform.pack_content_version of the template a clock was started from (null without a pack source); written at insert, never changed (WW003).</summary>
    public partial class WorkOrderClock
    {
        public Guid? ContentVersionId { get; set; }
    }

    /// <summary>Values and constraint names of M217 and M218 the services read.</summary>
    public static class Run13FleetR3Values
    {
        public const short SlotRecord = 1;
        public const short SlotSecond = 2;
        public static readonly short[] ClockSlots = [SlotRecord, SlotSecond];

        public const int AnchorEventMax = 200;
        public const int ClassCodeMax = 120;
        public const int PackFlagCodeMax = 60;
        public const int DefaultValueMax = 2000;

        /// <summary>The pm_target target type of a PM on the assets that carry a pack flag.</summary>
        public const string TargetPackFlag = "pack_flag";

        /// <summary>The derived validity derivation of a component set (earliest passing component date plus the rule's months).</summary>
        public const string DerivationEarliestComponent = "earliest_component_plus_months";

        /// <summary>
        /// 23505: one anchor stamp per record type, record and clock slot. Run 13 fix round 2 (nit, R3 review): a database backstop only; the slot
        /// pass runs inside RetentionService.RunEligibilityAsync under the organization's pass advisory lock, so two passes never race to stamp the
        /// same slot (nothing catches it: a 23505 here would fail the pass, it is not read as already stamped).
        /// </summary>
        public const string AnchorStampSlotUnique = "uq_retention_anchor_stamp_slot";

        /// <summary>WW002: an anchor date moved earlier.</summary>
        public const string AnchorStampForward = "ck_retention_anchor_stamp_forward";

        /// <summary>23505: one policy version per organization or platform, type, scope, clock slot and class filter.</summary>
        public const string PolicySlotVersionUnique = "uq_retention_policy_slot_version";

        /// <summary>23505: one live flag target per schedule, flag and site.</summary>
        public const string PmTargetPackFlagUnique = "ux_pm_target_pack_flag_live";

        /// <summary>23505: one custom field per organization, target and pack item code.</summary>
        public const string CustomFieldPackItemUnique = "ux_custom_field_definition_pack_item";

        /// <summary>The entity type of an anchor stamp (its audit event records.retentionstamp.anchored names the record, not the stamp).</summary>
        public const string AnchorStampEntityType = "retention_anchor_stamp";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 13 R3: the M217 table and the M217 / M218 columns on existing entities (hand-written). Every M217 table property maps to the snake_case column of the same name.</summary>
    internal static class HandWrittenModelRun13FleetR3
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        public static void Configure(ModelBuilder modelBuilder)
        {
            // M217: the anchor stamps
            modelBuilder.Entity<RetentionAnchorStamp>(e =>
            {
                e.ToTable("retention_anchor_stamp", "rules");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(RetentionAnchorStamp).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.ClockSlot).HasColumnType("smallint");
                e.Property(x => x.AnchorDate).HasColumnType("date");
                e.Property(x => x.StampedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.RecordTypeId, x.RecordId, x.ClockSlot }).IsUnique().HasDatabaseName(Run13FleetR3Values.AnchorStampSlotUnique);
                e.HasOne<RecordType>().WithMany().HasForeignKey(x => x.RecordTypeId).HasPrincipalKey(x => x.Id).OnDelete(DeleteBehavior.NoAction);
            });

            // M217: rules.retention_policy (generated mapping names every column explicitly, so the new columns are named here)
            modelBuilder.Entity<RetentionPolicy>(e =>
            {
                e.Property(x => x.ClockSlot).HasColumnName("clock_slot").HasColumnType("smallint");
                e.Property(x => x.AppliesToClassCode).HasColumnName("applies_to_class_code").HasColumnType("text");
            });

            // M218: pm_target and pm_schedule are mapped by name by their hand-written table mappings; the column types are named here for clarity
            modelBuilder.Entity<PmTarget>(e => e.Property(x => x.PackFlagCode).HasColumnName("pack_flag_code").HasColumnType("text"));
            modelBuilder.Entity<PmSchedule>(e => e.Property(x => x.CompletionSources).HasColumnName("completion_sources").HasColumnType("jsonb"));

            // M218: custom_field_type_requirement, custom_field_definition and work_order_clock map their columns explicitly
            modelBuilder.Entity<CustomFieldTypeRequirement>(e =>
            {
                e.Property(x => x.DefaultValue).HasColumnName("default_value").HasColumnType("text");
                e.Property(x => x.AssetClassCode).HasColumnName("asset_class_code").HasColumnType("text");
            });
            modelBuilder.Entity<CustomFieldDefinition>(e => e.Property(x => x.PackItemCode).HasColumnName("pack_item_code").HasColumnType("text"));
            modelBuilder.Entity<WorkOrderClock>(e => e.Property(x => x.ContentVersionId).HasColumnName("content_version_id").HasColumnType("uuid"));
        }
    }
}
