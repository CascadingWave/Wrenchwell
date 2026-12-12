using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.inspection_instance (M051; WOM-50, PMS-22, PMS-23; Inspections spec 4.1 and 5.1, fork K79): one tracker item.
    /// <see cref="State"/> due, scheduled, performed, passed, failed or sealed (tg_a_inspection_instance_state, WW001: due to
    /// scheduled, scheduled to due, due or scheduled to performed, performed to passed or failed, passed to sealed; the result
    /// submit may also write the final state directly from due, scheduled or performed). Sealed and failed are final and
    /// content-frozen (tg_inspection_sealed_freeze, WW001): only <see cref="ExpiredAt"/> (set once), <see cref="NextDueLocalDate"/>,
    /// <see cref="ReminderDays"/>, the row version bookkeeping and, on a failed instance, <see cref="FollowUpWorkOrderId"/> once
    /// (null to a value) may change. The PM link is null exactly for <see cref="Source"/> entered (inserted sealed); every other
    /// instance is inserted due or scheduled. One instance per cycle (<see cref="Run4InspectionValues.InstanceCycleUnique"/>).
    /// Number, tier, source, PM link, asset, location, site, requirement snapshot and retest link are immutable (WW003).
    /// No DELETE grant (WW002).
    /// </summary>
    public partial class InspectionInstance : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>"INS-000123" (numbering sequence inspection_instance); unique per organization.</summary>
        public string Number { get; set; } = default!;

        /// <summary>periodic or preuse.</summary>
        public string Tier { get; set; } = default!;

        /// <summary>generated, entered or preuse_submission.</summary>
        public string Source { get; set; } = default!;

        public string State { get; set; } = "due";

        public Guid? PmScheduleId { get; set; }
        public Guid? PmInstanceId { get; set; }
        public Guid? PmCycleId { get; set; }

        /// <summary>Exactly one of <see cref="AssetId"/> and <see cref="LocationId"/> (building-level items have a location).</summary>
        public Guid? AssetId { get; set; }

        public Guid? LocationId { get; set; }
        public Guid SiteId { get; set; }

        /// <summary>The generated order (periodic); mutable while open.</summary>
        public Guid? WorkOrderId { get; set; }

        /// <summary>Snapshot of the PM schedule version at generation (in-flight instances keep it).</summary>
        public int? RequirementVersion { get; set; }

        /// <summary>1 to 200 characters: the PM name at generation, or the name entered with an existing certificate.</summary>
        public string? RequirementName { get; set; }

        public string? Authority { get; set; }
        public string? RequirementText { get; set; }
        public string? Citation { get; set; }

        /// <summary>Required unless entered (ck_inspection_instance_due).</summary>
        public DateOnly? DueLocalDate { get; set; }

        public DateOnly? HardMaxLocalDate { get; set; }

        /// <summary>Required while Scheduled; an end needs a start and does not precede it.</summary>
        public DateTimeOffset? ScheduledStart { get; set; }

        public DateTimeOffset? ScheduledEnd { get; set; }

        /// <summary>1 to 1000: the reason for a move past the hard maximum.</summary>
        public string? ScheduleReason { get; set; }

        /// <summary>Set exactly from Performed on.</summary>
        public DateOnly? PerformedLocalDate { get; set; }

        public DateTimeOffset? PerformedAt { get; set; }

        /// <summary>internal or contractor (a contractor needs <see cref="InspectorCompany"/>).</summary>
        public string? PerformedByKind { get; set; }

        public Guid? InspectorUserId { get; set; }
        public string? InspectorName { get; set; }
        public string? InspectorCompany { get; set; }
        public string? InspectorQualificationRef { get; set; }

        /// <summary>pass or fail; null exactly while due, scheduled or performed.</summary>
        public string? Result { get; set; }

        /// <summary>Who recorded the result and when (server); set exactly when <see cref="Result"/> is (the correction separation of duties reads it).</summary>
        public Guid? ResultRecordedBy { get; set; }

        public DateTimeOffset? ResultRecordedAt { get; set; }

        /// <summary>1 to 1000: the planner's reason when the result is recorded while the linked order is not completed.</summary>
        public string? ResultReason { get; set; }

        /// <summary>1 to 2000.</summary>
        public string? Note { get; set; }

        public string? CertificateNumber { get; set; }
        public Guid? CertificateFileId { get; set; }
        public DateOnly? CertificateExpiryLocalDate { get; set; }

        /// <summary>Derived by the service: the earlier of the certificate expiry and the performed date plus the hard maximum.</summary>
        public DateOnly? ValidThroughLocalDate { get; set; }

        public DateOnly? NextDueLocalDate { get; set; }

        /// <summary>Reminder thresholds copied from rule data scheduling.inspections at generation (no nulls, each &gt;= 0).</summary>
        public int[] ReminderDays { get; set; } = [];

        public DateTimeOffset? SealedAt { get; set; }
        public Guid? SealedBy { get; set; }

        /// <summary>minor or major, exactly when failed (with <see cref="FailFinding"/>).</summary>
        public string? FindingLevel { get; set; }

        public string? FailFinding { get; set; }
        public Guid? FollowUpWorkOrderId { get; set; }
        public bool OutOfServiceRequested { get; set; }

        /// <summary>The failed instance this one retests (at most one retest per instance).</summary>
        public Guid? RetestOfInstanceId { get; set; }

        /// <summary>IS9: set once by the expiry sweep on a passed or sealed instance.</summary>
        public DateTimeOffset? ExpiredAt { get; set; }

        public string SiteTzId { get; set; } = default!;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.inspection_addendum (M051; spec 4.2, K79): append-only (no UPDATE grant; tg_reject_update, WW001). <see cref="Kind"/>
    /// certificate_attached (needs <see cref="FileId"/>), correction (needs <see cref="After"/>) or note. <see cref="Before"/> and
    /// <see cref="After"/> are jsonb objects. <see cref="ActorId"/> recorded it at <see cref="RecordedAt"/> (server).
    /// </summary>
    public partial class InspectionAddendum : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid InstanceId { get; set; }
        public string Kind { get; set; } = default!;
        public DateOnly EffectiveLocalDate { get; set; }
        public string? Before { get; set; }
        public string? After { get; set; }

        /// <summary>1 to 1000, required.</summary>
        public string Reason { get; set; } = default!;

        public Guid? FileId { get; set; }
        public Guid ActorId { get; set; }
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
    /// app.inspection_preuse_check (M051; K81, spec 6.2): one submitted pre-use check per pre-use day cycle
    /// (<see cref="Run4InspectionValues.PreuseCycleUnique"/>). Regulated and frozen on insert (tg_a_inspection_preuse_check_frozen,
    /// WW001): the only change is linking <see cref="DefectWorkOrderId"/> once (null to a value) on a submission that is not all
    /// pass. <see cref="Results"/> is a jsonb array of {stepId, label, result pass|fail|na, note}, at least one line.
    /// <see cref="SubmittedAt"/> is server time (default now()); device time in <see cref="ClientTime"/>.
    /// </summary>
    public partial class InspectionPreuseCheck : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PmScheduleId { get; set; }
        public Guid PmCycleId { get; set; }
        public Guid AssetId { get; set; }
        public Guid SiteId { get; set; }
        public string SiteTzId { get; set; } = default!;
        public Guid SubmittedBy { get; set; }
        public DateTimeOffset SubmittedAt { get; set; }
        public string Results { get; set; } = "[]";
        public bool AllPass { get; set; }
        public Guid? DefectWorkOrderId { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }

        /// <summary>M209 (Run 8 W5b, K8-102): when the check was done (null = at submitted_at), the late flag and the reason.</summary>
        public DateTimeOffset? OccurredAt { get; set; }
        public bool LateEntry { get; set; }
        public string? LateReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>M051 addition to app.pm_schedule (K79, IS5): a certificate number and expiry are required on pass. Protected attribute (C# list).</summary>
    public partial class PmSchedule
    {
        public bool CertificateRequired { get; set; }
    }

    /// <summary>
    /// M051 addition to app.pm_target (K82, spec 6.3): target_type "stop" is a route stop, an asset (<see cref="PmTarget.AssetId"/>) or
    /// a location (<see cref="StopLocationId"/>), sequence &gt;= 1, with its stop checklist (stops only). Immutable (WW003).
    /// </summary>
    public partial class PmTarget
    {
        public Guid? StopLocationId { get; set; }
    }

    /// <summary>
    /// M051 addition to app.work_order_asset (K82): the reason a route stop was skipped (1 to 500; outcome not_applicable). Written
    /// once while the order is open (not completed, closed, cancelled or declined) and never changed or cleared
    /// (tg_work_order_asset_skip, WW001).
    /// </summary>
    public partial class WorkOrderAsset
    {
        public string? SkipReason { get; set; }
    }

    /// <summary>The constraint names and values of M051.</summary>
    public static class Run4InspectionValues
    {
        /// <summary>Inspection number unique per organization (23505).</summary>
        public const string NumberUnique = "uq_inspection_instance_number";

        /// <summary>One instance per PM cycle (23505).</summary>
        public const string InstanceCycleUnique = "ux_inspection_instance_cycle";

        /// <summary>At most one retest per failed instance (23505).</summary>
        public const string RetestUnique = "ux_inspection_instance_retest_of";

        /// <summary>One pre-use submission per cycle (23505; double tap).</summary>
        public const string PreuseCycleUnique = "uq_inspection_preuse_check_cycle";

        /// <summary>numbering_sequence.applies_to of the inspection number.</summary>
        public const string NumberingAppliesTo = "inspection_instance";

        /// <summary>pm_cycle.source of a retest cycle (cycle key "retest:&lt;instance id&gt;").</summary>
        public const string CycleSourceRetest = "retest";

        /// <summary>pm_target.target_type of a route stop.</summary>
        public const string TargetTypeStop = "stop";

        /// <summary>data_quality_item.kind of an outlier meter reading (K85b).</summary>
        public const string DataQualityMeterOutlier = "meter_outlier";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M051 tables and the M051 columns on pm_schedule, pm_target and work_order_asset (hand-written). Runs after
    /// <see cref="HandWrittenModelRun4Pm"/>, whose reflection mapping already gives the pm_schedule / pm_target partial-class
    /// properties their snake_case columns; work_order_asset is mapped explicitly (<see cref="HandWrittenModelWorkOrders"/>), so
    /// skip_reason is named here.
    /// </summary>
    public static class HandWrittenModelRun4Inspections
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
            Table<InspectionInstance>(modelBuilder, "inspection_instance", e =>
            {
                e.Property(x => x.ReminderDays).HasColumnType("integer[]");
                e.HasIndex(x => new { x.OrgId, x.Number }).IsUnique().HasDatabaseName(Run4InspectionValues.NumberUnique);
                Fk<InspectionInstance, PmSchedule>(e, nameof(InspectionInstance.PmScheduleId));
                Fk<InspectionInstance, PmInstance>(e, nameof(InspectionInstance.PmInstanceId));
                Fk<InspectionInstance, PmCycle>(e, nameof(InspectionInstance.PmCycleId));
                Fk<InspectionInstance, Asset>(e, nameof(InspectionInstance.AssetId));
                Fk<InspectionInstance, LocationNode>(e, nameof(InspectionInstance.LocationId));
                Fk<InspectionInstance, Site>(e, nameof(InspectionInstance.SiteId));
                Fk<InspectionInstance, WorkOrder>(e, nameof(InspectionInstance.WorkOrderId));
                Fk<InspectionInstance, AppUser>(e, nameof(InspectionInstance.InspectorUserId));
                Fk<InspectionInstance, AppUser>(e, nameof(InspectionInstance.ResultRecordedBy));
                Fk<InspectionInstance, FileObject>(e, nameof(InspectionInstance.CertificateFileId));
                Fk<InspectionInstance, AppUser>(e, nameof(InspectionInstance.SealedBy));
                Fk<InspectionInstance, WorkOrder>(e, nameof(InspectionInstance.FollowUpWorkOrderId));
                Fk<InspectionInstance, InspectionInstance>(e, nameof(InspectionInstance.RetestOfInstanceId));
            });
            Table<InspectionAddendum>(modelBuilder, "inspection_addendum", e =>
            {
                e.Property(x => x.Before).HasColumnType("jsonb");
                e.Property(x => x.After).HasColumnType("jsonb");
                e.Property(x => x.RecordedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                Fk<InspectionAddendum, InspectionInstance>(e, nameof(InspectionAddendum.InstanceId));
                Fk<InspectionAddendum, FileObject>(e, nameof(InspectionAddendum.FileId));
                Fk<InspectionAddendum, AppUser>(e, nameof(InspectionAddendum.ActorId));
            });
            Table<InspectionPreuseCheck>(modelBuilder, "inspection_preuse_check", e =>
            {
                e.Property(x => x.Results).HasColumnType("jsonb");
                e.Property(x => x.SubmittedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.OccurredAt).HasColumnName("occurred_at").HasColumnType("timestamptz"); // M209
                e.Property(x => x.LateEntry).HasColumnName("late_entry").HasColumnType("boolean"); // M209
                e.Property(x => x.LateReason).HasColumnName("late_reason").HasColumnType("text"); // M209
                e.HasIndex(x => new { x.OrgId, x.PmCycleId }).IsUnique().HasDatabaseName(Run4InspectionValues.PreuseCycleUnique);
                Fk<InspectionPreuseCheck, PmSchedule>(e, nameof(InspectionPreuseCheck.PmScheduleId));
                Fk<InspectionPreuseCheck, PmCycle>(e, nameof(InspectionPreuseCheck.PmCycleId));
                Fk<InspectionPreuseCheck, Asset>(e, nameof(InspectionPreuseCheck.AssetId));
                Fk<InspectionPreuseCheck, Site>(e, nameof(InspectionPreuseCheck.SiteId));
                Fk<InspectionPreuseCheck, AppUser>(e, nameof(InspectionPreuseCheck.SubmittedBy));
                Fk<InspectionPreuseCheck, WorkOrder>(e, nameof(InspectionPreuseCheck.DefectWorkOrderId));
            });

            modelBuilder.Entity<PmTarget>(e => Fk<PmTarget, LocationNode>(e, nameof(PmTarget.StopLocationId)));
            modelBuilder.Entity<WorkOrderAsset>(e => e.Property(x => x.SkipReason).HasColumnName("skip_reason").HasColumnType("text"));
        }
    }
}
