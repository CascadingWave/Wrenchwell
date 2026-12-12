using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    // Run 9 R6, M100 (PEN-41 to PEN-47, AM-18, AM-24, RS-19; D18, D19, D28 to D30; forks K704 to K716): asset couplings, derived valid-through
    // dates, checklist attach by pack flag and limit sets, the instrument of a reading, part flag checks and their warnings, timed entry plans
    // and entries.

    /// <summary>app.asset_coupling (M100, PEN-41): an effective-dated link of two assets (stored once, lower id first); ended, never deleted.</summary>
    public partial class AssetCoupling : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid AssetLoId { get; set; }
        public Guid AssetHiId { get; set; }
        public DateOnly StartedOn { get; set; }
        public DateOnly? EndedOn { get; set; }
        public Guid? CouplingKindValueId { get; set; }
        public string? Note { get; set; }
        public Guid? EndedBy { get; set; }
        public string? EndReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.derived_validity (M100, PEN-42, D30): a valid-through date derived from a record; frozen, superseded by a new row.</summary>
    public partial class DerivedValidity : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid AssetId { get; set; }
        public Guid SiteId { get; set; }
        public string RecordType { get; set; } = default!;
        public string SeriesKey { get; set; } = default!;
        public string SourceKind { get; set; } = default!;
        public Guid RecordId { get; set; }
        public string DerivationCode { get; set; } = default!;
        public DateOnly PerformedOn { get; set; }
        public DateOnly ValidThrough { get; set; }

        /// <summary>JSON object text of the rule inputs used (months, days, rule set version).</summary>
        public string RuleInputs { get; set; } = "{}";

        public string State { get; set; } = R6Values.ValidityCurrent;
        public Guid? SupersededById { get; set; }
        public DateTimeOffset? SupersededAt { get; set; }
        public DateTimeOffset DerivedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.checklist_limit_set (M100, PEN-44): numeric limits for a limit key from an asset class or a pack; a change is a new row.</summary>
    public partial class ChecklistLimitSet : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string SourceKind { get; set; } = default!;
        public Guid? AssetClassId { get; set; }
        public string? PackCode { get; set; }
        public string LimitKey { get; set; } = default!;
        public decimal? MinValue { get; set; }
        public decimal? MaxValue { get; set; }
        public Guid? UnitValueId { get; set; }
        public DateOnly EffectiveFrom { get; set; }
        public string? Citation { get; set; }
        public Guid? ReplacesId { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetireReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.part_flag_check (M100, PEN-46): a pack's part attribute check against a flagged asset or storeroom (warn, never stop).</summary>
    public partial class PartFlagCheck : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string PackCode { get; set; } = default!;
        public string PartAttribute { get; set; } = default!;
        public bool RequiredValue { get; set; }
        public string TargetFlagCode { get; set; } = default!;
        public string AppliesTo { get; set; } = default!;
        public string[] OnEvents { get; set; } = [];
        public string Message { get; set; } = default!;
        public bool Active { get; set; } = true;
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetireReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.part_check_warning (M100, PEN-46, append-only): a warning a person acknowledged with a reason on one movement.</summary>
    public partial class PartCheckWarning : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid CheckId { get; set; }
        public Guid PartId { get; set; }
        public string Event { get; set; } = default!;
        public string TargetKind { get; set; } = default!;
        public Guid TargetId { get; set; }
        public Guid SiteId { get; set; }
        public Guid? WorkOrderId { get; set; }
        public string MovementKind { get; set; } = default!;
        public string Message { get; set; } = default!;
        public string Reason { get; set; } = default!;
        public Guid AcknowledgedBy { get; set; }
        public DateTimeOffset AcknowledgedAt { get; set; }
        public string ClientOperationId { get; set; } = default!;
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.timed_entry_plan (M100, PEN-47): a repeating entry plan inside one record (a work order or a pack record; K712).</summary>
    public partial class TimedEntryPlan : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string ParentKind { get; set; } = default!;
        public Guid ParentId { get; set; }
        public Guid? WorkOrderId { get; set; }
        public Guid? PackRecordId { get; set; }
        public Guid SiteId { get; set; }
        public string PlanKey { get; set; } = default!;
        public DateTimeOffset StartedAt { get; set; }
        public int IntervalMinutes { get; set; }
        public int SlotCount { get; set; }
        public int GraceMinutes { get; set; }
        public Guid? RemindUserId { get; set; }
        public string State { get; set; } = R6Values.PlanRunning;
        public DateTimeOffset? EndedAt { get; set; }
        public Guid? EndedBy { get; set; }
        public string? EndReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.record_timed_entry (M100, PEN-47, append-only): one entry of a plan (a slot's primary entry or an addendum after close).</summary>
    public partial class RecordTimedEntry : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PlanId { get; set; }
        public int? SlotNo { get; set; }
        public DateTimeOffset? DueAt { get; set; }
        public DateTimeOffset OccurredAt { get; set; }
        public DateTimeOffset RecordedAt { get; set; }
        public string Timeliness { get; set; } = default!;
        public bool IsAddendum { get; set; }
        public string? AddendumReason { get; set; }
        public string? Note { get; set; }
        public Guid RecordedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>PEN-43 (M100): a template attachment rule naming a pack flag definition (target kind pack_flag).</summary>
    public partial class ChecklistTemplateAttachment
    {
        public Guid? PackFlagDefinitionId { get; set; }
    }

    /// <summary>PEN-44 (M100): the limit key of a number step and what an out-of-range reading does.</summary>
    public partial class ChecklistTemplateStep
    {
        public string? LimitKey { get; set; }
        public string OnOutOfRange { get; set; } = R6Values.RangeNone;
    }

    /// <summary>PEN-44, PEN-45 (M100): the limit snapshot (immutable) and the instrument of a reading (result-side).</summary>
    public partial class WorkOrderStep
    {
        public string? LimitKey { get; set; }
        public string OnOutOfRange { get; set; } = R6Values.RangeNone;
        public Guid? InstrumentAssetId { get; set; }
        public string? InstrumentReason { get; set; }
    }

    /// <summary>PEN-45 (M100): the instrument of an inspection reading (insert-only, copied from the step at completion).</summary>
    public partial class InspectionReading
    {
        public Guid? InstrumentAssetId { get; set; }
        public string? InstrumentReason { get; set; }
    }

    /// <summary>RS-19, AM-18 (M100): food grade, a plain part attribute (null = not recorded).</summary>
    public partial class Part
    {
        public bool? FoodGrade { get; set; }
    }

    /// <summary>The R6 database vocabularies (M100 CHECKs).</summary>
    public static class R6Values
    {
        public const string ValidityCurrent = "current";
        public const string ValiditySuperseded = "superseded";
        public const string SourcePackRecord = "pack_record";
        public const string SourceInspection = "inspection_instance";
        public const string RangeNone = "none";
        public const string RangeNotify = "notify";
        public const string RangeFollowUp = "follow_up";
        public const string RangeFollowUpAndNotify = "follow_up_and_notify";
        public const string RangeOutOfService = "out_of_service"; // Run 12 R4 (SAF-05-AC3, M124): the follow-up and the asset out of service
        public static readonly string[] RangeActions = [RangeNone, RangeNotify, RangeFollowUp, RangeFollowUpAndNotify, RangeOutOfService];
        public const string LimitSourceClass = "asset_class";
        public const string LimitSourcePack = "pack";
        public const string AttributeFoodGrade = "food_grade";
        public const string AppliesAsset = "asset";
        public const string AppliesStoreroom = "storeroom";
        public const string EventIssue = "issue";
        public const string EventReceipt = "receipt";
        public const string MovementIssue = "work_order_issue";
        public const string MovementStockReceive = "stock_receive";
        public const string MovementPurchaseReceipt = "purchase_receipt";
        public const string MovementTransferReceive = "transfer_receive";
        public const string ParentWorkOrder = "work_order";
        public const string ParentPackRecord = "pack_record";
        public const string PlanRunning = "running";
        public const string PlanCompleted = "completed";
        public const string PlanEndedEarly = "ended_early";
        public const string PlanEnded = "ended";
        public const string OnTime = "on_time";
        public const string Late = "late";
        public const string CouplingOverlapTrigger = "ctrg_asset_coupling_no_overlap";
        public const string TimedSlotUnique = "ux_record_timed_entry_slot";
        public const string TimedPlanRunningUnique = "ux_timed_entry_plan_running";
        public const string LimitLiveUnique = "ux_checklist_limit_set_live";
        public const string ValidityCurrentUnique = "ux_derived_validity_current";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M100 tables and columns (hand-written). Every property maps to the snake_case column of the same name.</summary>
    public static class HandWrittenModelRun9R6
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

        public static void Configure(ModelBuilder modelBuilder)
        {
            Table<AssetCoupling>(modelBuilder, "asset_coupling");
            Table<DerivedValidity>(modelBuilder, "derived_validity", e =>
            {
                e.Property(x => x.RuleInputs).HasColumnType("jsonb");
                e.Property(x => x.State).HasDefaultValue(R6Values.ValidityCurrent);
                e.Property(x => x.DerivedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
            });
            Table<ChecklistLimitSet>(modelBuilder, "checklist_limit_set");
            Table<PartFlagCheck>(modelBuilder, "part_flag_check", e =>
            {
                e.Property(x => x.OnEvents).HasColumnType("text[]");
                e.Property(x => x.Active).HasDefaultValue(true);
            });
            Table<PartCheckWarning>(modelBuilder, "part_check_warning");
            Table<TimedEntryPlan>(modelBuilder, "timed_entry_plan", e => e.Property(x => x.State).HasDefaultValue(R6Values.PlanRunning));
            Table<RecordTimedEntry>(modelBuilder, "record_timed_entry");
            modelBuilder.Entity<ChecklistTemplateAttachment>(e => e.Property(x => x.PackFlagDefinitionId).HasColumnName("pack_flag_definition_id").HasColumnType("uuid"));
            modelBuilder.Entity<ChecklistTemplateStep>(e =>
            {
                e.Property(x => x.LimitKey).HasColumnName("limit_key").HasColumnType("text");
                e.Property(x => x.OnOutOfRange).HasColumnName("on_out_of_range").HasColumnType("text").HasDefaultValue(R6Values.RangeNone);
            });
            modelBuilder.Entity<WorkOrderStep>(e =>
            {
                e.Property(x => x.LimitKey).HasColumnName("limit_key").HasColumnType("text");
                e.Property(x => x.OnOutOfRange).HasColumnName("on_out_of_range").HasColumnType("text").HasDefaultValue(R6Values.RangeNone);
                e.Property(x => x.InstrumentAssetId).HasColumnName("instrument_asset_id").HasColumnType("uuid");
                e.Property(x => x.InstrumentReason).HasColumnName("instrument_reason").HasColumnType("text");
            });
            modelBuilder.Entity<InspectionReading>(e =>
            {
                e.Property(x => x.InstrumentAssetId).HasColumnName("instrument_asset_id").HasColumnType("uuid");
                e.Property(x => x.InstrumentReason).HasColumnName("instrument_reason").HasColumnType("text");
            });
            modelBuilder.Entity<Part>(e => e.Property(x => x.FoodGrade).HasColumnName("food_grade").HasColumnType("boolean"));
        }
    }
}
