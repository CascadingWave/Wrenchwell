using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.time_entry (M039, Run 3 R5a fork F68; Functional Spec Work Orders v1 section 6.4; WOM-17, MOB-09): one person's
    /// time on one order. <see cref="EntryKind"/> timer (inserted running with <see cref="StartedAt"/>, then stopped with
    /// <see cref="EndedAt"/>, <see cref="StopRecordedAt"/> and <see cref="DurationMinutes"/>) or manual (inserted stopped with
    /// <see cref="DurationMinutes"/>). <see cref="RoleId"/> is the person's role at the time and <see cref="RateSnapshotUsd"/>
    /// the hourly rate of that role at the time with <see cref="LaborRateId"/> (both null = "Rate missing", never 0).
    /// <see cref="OccurredAt"/> is user-entered, <see cref="RecordedAt"/> the server clock (database default, never edited).
    /// One running timer per user (<see cref="ExecutionDataValues.RunningIndex"/>). A stopped entry never changes
    /// (tg_time_entry_frozen, WW001): a fix is a <see cref="TimeEntryCorrection"/>. The identity columns are immutable
    /// (WW003). Sealed when the order is closed (WW001). Never deleted (WW002).
    /// </summary>
    public partial class TimeEntry : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public Guid UserId { get; set; }
        public Guid? RoleId { get; set; }
        public string EntryKind { get; set; } = ExecutionDataValues.KindTimer;
        public string State { get; set; } = ExecutionDataValues.Running;
        public DateTimeOffset? StartedAt { get; set; }
        public DateTimeOffset? EndedAt { get; set; }
        public int? DurationMinutes { get; set; }
        public DateTimeOffset OccurredAt { get; set; }
        public DateTimeOffset RecordedAt { get; set; }
        public DateTimeOffset? StopRecordedAt { get; set; }
        public bool LateEntry { get; set; }
        public string? LateReason { get; set; }
        public Guid? LaborRateId { get; set; }
        public decimal? RateSnapshotUsd { get; set; }
        public string? Note { get; set; }
        public Guid EnteredBy { get; set; }

        /// <summary>When the owner was told once that this running timer passed the rule workorders.time timer_max_hours.</summary>
        public DateTimeOffset? LimitNotifiedAt { get; set; }

        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.time_entry_correction (M039, F68; spec 6.4 TE4 and TE5; MOB-09): append-only (no UPDATE grant,
    /// tg_reject_update). <see cref="Kind"/> request ("Ask for a fix": the owner's <see cref="Reason"/>, no values) or
    /// correction (<see cref="OriginalValues"/> and <see cref="NewValues"/>, JSON objects, with the reason). The entry's
    /// shown state (correction requested, corrected) is derived from these rows; the entry itself never changes. Names an
    /// entry of its own order only. Sealed when the order is closed.
    /// </summary>
    public partial class TimeEntryCorrection : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public Guid TimeEntryId { get; set; }
        public string Kind { get; set; } = ExecutionDataValues.CorrectionRequest;
        public string Reason { get; set; } = "";
        public string? OriginalValues { get; set; }
        public string? NewValues { get; set; }
        public Guid ActorUserId { get; set; }
        public DateTimeOffset OccurredAt { get; set; }
        public DateTimeOffset RecordedAt { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.labor_rate (M039, F68; spec 5 "Labor rate", none seeded): the rate of a role in USD per hour from
    /// <see cref="EffectiveFrom"/>. The role, rate and date are immutable (WW003); a wrong rate is deactivated
    /// (<see cref="Active"/> false) and entered again. One active rate per role and date. Not a work order child.
    /// </summary>
    public partial class LaborRate : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RoleId { get; set; }
        public decimal RatePerHourUsd { get; set; }
        public DateOnly EffectiveFrom { get; set; }
        public bool Active { get; set; } = true;
        public string? Note { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_part_line (M039, F70; spec 4.2; D15 placeholder; WOM-21, WOM-22): a part listed on the order for the
    /// record. <see cref="UnitCostUsd"/> null = "Not available" (never 0). <see cref="NonCatalogue"/> always carries
    /// <see cref="ReviewFlag"/>. No stock, reservation or availability column by design. Sealed when the order is closed.
    /// </summary>
    public partial class WorkOrderPartLine : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public Guid? WorkOrderAssetId { get; set; }
        public string? ItemRef { get; set; }
        public string Description { get; set; } = "";
        public decimal Quantity { get; set; }
        public string? Unit { get; set; }
        public decimal? UnitCostUsd { get; set; }
        public bool NonCatalogue { get; set; }
        public bool ReviewFlag { get; set; }
        public string State { get; set; } = ExecutionDataValues.PartPlanned;
        public string Source { get; set; } = ExecutionDataValues.PartSourceEntered;
        public Guid EnteredBy { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_other_cost (M039, F70; spec 4.2): a cost line that is neither labor nor parts. <see cref="CategoryId"/>
    /// is a value of the config list "Other cost category" (<see cref="WorkOrderLists.OtherCostCategory"/>). Sealed when
    /// the order is closed.
    /// </summary>
    public partial class WorkOrderOtherCost : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public string Description { get; set; } = "";
        public Guid CategoryId { get; set; }
        public decimal AmountUsd { get; set; }
        public DateTimeOffset OccurredAt { get; set; }
        public DateTimeOffset RecordedAt { get; set; }
        public bool LateEntry { get; set; }
        public string? LateReason { get; set; }
        public Guid EnteredBy { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.asset_status_event.source and work_order_id (M039, F69; D14): <see cref="Source"/> null on every row written
    /// before M039 (read as manual); a work order downtime row has source work_order and <see cref="WorkOrderId"/>, and the
    /// asset is a line of that order (fk_asset_status_event_work_order_asset). Append-only as before.
    /// </summary>
    public partial class AssetStatusEvent
    {
        public string? Source { get; set; }
        public Guid? WorkOrderId { get; set; }
    }

    /// <summary>
    /// app.work_order_asset removal (M039, F72; WOM-08 AC3): a removed line is kept with <see cref="RemovedAt"/>,
    /// <see cref="RemovedBy"/> and <see cref="RemovalReason"/> (all three or none). The asset stays unique per order
    /// (uq_work_order_asset_asset), so adding the same asset back restores this line (the three columns set to null).
    /// </summary>
    public partial class WorkOrderAsset
    {
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public string? RemovalReason { get; set; }
    }

    /// <summary>The CHECK values and key names of the M039 tables and columns.</summary>
    public static class ExecutionDataValues
    {
        public const string KindTimer = "timer";
        public const string KindManual = "manual";

        public const string Running = "running";
        public const string Stopped = "stopped";

        public const string CorrectionRequest = "request";
        public const string CorrectionFiled = "correction";

        public const string PartPlanned = "planned";
        public const string PartUsed = "used";

        /// <summary>M043 (F129, WOM-21 AC2): a planned line released when its order is cancelled.</summary>
        public const string PartNotUsed = "not_used";
        public const string PartSourceEntered = "entered";

        /// <summary>app.asset_status_event.source values (null = a row written before M039, read as manual).</summary>
        public const string SourceManual = "manual";
        public const string SourceWorkOrder = "work_order";
        public const string SourceOutOfService = "out_of_service";
        public const string SourceImport = "import";

        /// <summary>The unique index a service maps to a 409 answer (a second running timer for the same person).</summary>
        public const string RunningIndex = "ux_time_entry_running";

        /// <summary>The unique index of an active labor rate per role and effective date.</summary>
        public const string LaborRateIndex = "ux_labor_rate_role_from";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M039 tables and columns (hand-written, never in the generated files). Every property maps to the
    /// snake_case column of the same name; the key is (org_id, id); row_version is the concurrency token; created_at and
    /// updated_at take the database default. Also maps app.asset_status_event.source and work_order_id and the removal
    /// columns of app.work_order_asset.
    /// </summary>
    public static class HandWrittenModelExecutionData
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
            Table<LaborRate>(modelBuilder, "labor_rate", e =>
            {
                e.Property(x => x.RatePerHourUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.EffectiveFrom).HasColumnType("date");
                Fk<LaborRate, Role>(e, nameof(LaborRate.RoleId));
            });
            Table<TimeEntry>(modelBuilder, "time_entry", e =>
            {
                e.Property(x => x.RateSnapshotUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.RecordedAt).HasDefaultValueSql("now()");
                Fk<TimeEntry, WorkOrder>(e, nameof(TimeEntry.WorkOrderId));
                Fk<TimeEntry, AppUser>(e, nameof(TimeEntry.UserId));
                Fk<TimeEntry, Role>(e, nameof(TimeEntry.RoleId));
                Fk<TimeEntry, LaborRate>(e, nameof(TimeEntry.LaborRateId));
                Fk<TimeEntry, AppUser>(e, nameof(TimeEntry.EnteredBy));
            });
            Table<TimeEntryCorrection>(modelBuilder, "time_entry_correction", e =>
            {
                e.Property(x => x.OriginalValues).HasColumnType("jsonb");
                e.Property(x => x.NewValues).HasColumnType("jsonb");
                e.Property(x => x.OccurredAt).HasDefaultValueSql("now()");
                e.Property(x => x.RecordedAt).HasDefaultValueSql("now()");
                Fk<TimeEntryCorrection, WorkOrder>(e, nameof(TimeEntryCorrection.WorkOrderId));
                Fk<TimeEntryCorrection, TimeEntry>(e, nameof(TimeEntryCorrection.TimeEntryId));
                Fk<TimeEntryCorrection, AppUser>(e, nameof(TimeEntryCorrection.ActorUserId));
            });
            Table<WorkOrderPartLine>(modelBuilder, "work_order_part_line", e =>
            {
                e.Property(x => x.Quantity).HasColumnType("numeric(14,3)");
                e.Property(x => x.UnitCostUsd).HasColumnType("numeric(14,2)");
                Fk<WorkOrderPartLine, WorkOrder>(e, nameof(WorkOrderPartLine.WorkOrderId));
                Fk<WorkOrderPartLine, WorkOrderAsset>(e, nameof(WorkOrderPartLine.WorkOrderAssetId));
                Fk<WorkOrderPartLine, AppUser>(e, nameof(WorkOrderPartLine.EnteredBy));
            });
            Table<WorkOrderOtherCost>(modelBuilder, "work_order_other_cost", e =>
            {
                e.Property(x => x.AmountUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.RecordedAt).HasDefaultValueSql("now()");
                Fk<WorkOrderOtherCost, WorkOrder>(e, nameof(WorkOrderOtherCost.WorkOrderId));
                Fk<WorkOrderOtherCost, ConfigListValue>(e, nameof(WorkOrderOtherCost.CategoryId));
                Fk<WorkOrderOtherCost, AppUser>(e, nameof(WorkOrderOtherCost.EnteredBy));
            });

            // F69: the source and order of an asset status event
            modelBuilder.Entity<AssetStatusEvent>(e =>
            {
                e.Property(x => x.Source).HasColumnName("source").HasColumnType("text");
                e.Property(x => x.WorkOrderId).HasColumnName("work_order_id").HasColumnType("uuid");
                Fk<AssetStatusEvent, WorkOrder>(e, nameof(AssetStatusEvent.WorkOrderId));
            });

            // F72: the removal of an asset line
            modelBuilder.Entity<WorkOrderAsset>(e =>
            {
                e.Property(x => x.RemovedAt).HasColumnName("removed_at").HasColumnType("timestamptz");
                e.Property(x => x.RemovedBy).HasColumnName("removed_by").HasColumnType("uuid");
                e.Property(x => x.RemovalReason).HasColumnName("removal_reason").HasColumnType("text");
                Fk<WorkOrderAsset, AppUser>(e, nameof(WorkOrderAsset.RemovedBy));
            });
        }
    }
}
