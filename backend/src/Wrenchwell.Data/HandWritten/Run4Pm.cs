using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.pm_schedule (M047, Run 4 R2; Functional Spec Preventive Maintenance v1 sections 4.1 and 6.1; Addendum D1, D5, D6,
    /// D10, D11, D12): the PM definition. <see cref="Number"/> unique per organization (<see cref="Run4PmValues.NumberUnique"/>)
    /// and immutable (WW003). <see cref="Name"/> unique among non-retired schedules, case-insensitive
    /// (<see cref="Run4PmValues.NameLiveUnique"/>). <see cref="State"/> moves only along spec 6.1 (WW001); a Retired schedule
    /// is frozen (WW001). <see cref="SuspendCause"/> is set exactly while suspended. A regulated PM carries hard max (value and
    /// unit), source citation and interval effective date, open_order_policy create_new and missed_cycle_policy
    /// immediate_overdue (23514). <see cref="LeadTimeDays"/> and <see cref="EarlyCompletionRule"/> have no database default
    /// (rule data; the service writes them). <see cref="ChecklistTemplateVersion"/> is a real version_no of
    /// <see cref="ChecklistTemplateId"/>. Retired fields are set exactly when retired. <see cref="Version"/> never goes down.
    /// Never deleted (WW002).
    /// </summary>
    public partial class PmSchedule : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Number { get; set; } = default!;
        public string Name { get; set; } = default!;
        public string? Description { get; set; }

        /// <summary>draft, active, suspended or retired.</summary>
        public string State { get; set; } = "draft";

        /// <summary>manual, asset_out_of_service, asset_retired or asset_transferred; set exactly while suspended.</summary>
        public string? SuspendCause { get; set; }

        /// <summary>A value of the list "PM suspend reason" (spec 4.1).</summary>
        public Guid? SuspendReasonId { get; set; }

        public string? SuspendReasonText { get; set; }
        public DateOnly? SuspendUntil { get; set; }

        /// <summary>maintenance, inspection_periodic, inspection_preuse or route.</summary>
        public string Kind { get; set; } = "maintenance";

        public string? Authority { get; set; }
        public string? RequirementText { get; set; }
        public bool Regulated { get; set; }
        public bool Regulatory { get; set; }
        public int? HardMaxValue { get; set; }

        /// <summary>days, weeks, months or years.</summary>
        public string? HardMaxUnit { get; set; }

        public int? EarliestAllowedValue { get; set; }
        public string? EarliestAllowedUnit { get; set; }
        public string? SourceCitation { get; set; }
        public DateOnly? IntervalEffectiveDate { get; set; }

        /// <summary>block (default) or warn.</summary>
        public string HardMaxAction { get; set; } = "block";

        public string? ProcedureRevision { get; set; }
        public Guid? ChecklistTemplateId { get; set; }
        public int? ChecklistTemplateVersion { get; set; }
        public Guid? WorkOrderTemplateId { get; set; }
        public Guid WorkOrderTypeId { get; set; }
        public Guid PriorityId { get; set; }
        public decimal? EstimatedHours { get; set; }
        public Guid? AssigneeTeamId { get; set; }

        /// <summary>0 to 365; no database default (rule scheduling.pm.lead_time_default_days).</summary>
        public int LeadTimeDays { get; set; }

        /// <summary>follow_type (default) or approve.</summary>
        public string AutoApprove { get; set; } = "follow_type";

        public bool ModeFloating { get; set; }

        /// <summary>from_previous_due or reset_from_completion; no database default.</summary>
        public string EarlyCompletionRule { get; set; } = default!;

        /// <summary>create_new (default) or consolidate (non-regulated only).</summary>
        public string OpenOrderPolicy { get; set; } = "create_new";

        /// <summary>smallint[]: months 1 to 12 (no nulls, at least one), or null for all year.</summary>
        public short[]? SeasonMonths { get; set; }

        public DateOnly? ActiveFrom { get; set; }
        public DateOnly? ActiveTo { get; set; }

        /// <summary>latest_only (default) or immediate_overdue (required for regulated).</summary>
        public string MissedCyclePolicy { get; set; } = "latest_only";

        /// <summary>M048 (PLN-08 AC2): forward (default), back or none; how a non-regulated PM due on an excluded day moves (a regulated PM is only ever pulled earlier, by the service).</summary>
        public string ExclusionRoll { get; set; } = "forward";

        public Guid? ParentPmScheduleId { get; set; }
        public int Version { get; set; } = 1;
        public string? CreatedActorKind { get; set; }
        public Guid? ImportBatchId { get; set; }
        public DateTimeOffset? ActivatedAt { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetireReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.pm_schedule_version (M047; spec 4.2, PMS-13): one immutable snapshot per version (unique per schedule,
    /// <see cref="Run4PmValues.VersionUnique"/>). APPEND-ONLY: ww_app may only SELECT and INSERT (an UPDATE is 42501; for a
    /// role with the grant, WW001). <see cref="ApprovedBy"/> and <see cref="ApprovedAt"/> together; the approver is never the
    /// proposer (23514). <see cref="Snapshot"/> is a jsonb object.
    /// </summary>
    public partial class PmScheduleVersion : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PmScheduleId { get; set; }
        public int Version { get; set; }
        public DateOnly EffectiveDate { get; set; }
        public string Snapshot { get; set; } = "{}";
        public Guid ProposedBy { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public string? Reason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.pm_change_proposal (M047; spec 6.4, PMS-13, D6): a protected change. <see cref="State"/> proposed, then once
    /// approved or rejected (with <see cref="DecidedBy"/>, never the proposer, and <see cref="DecidedAt"/>; rejected also
    /// <see cref="DecisionReason"/>) or withdrawn (DecidedAt only). Only the decision columns change, once (WW001 / WW003).
    /// One proposed row per schedule (<see cref="Run4PmValues.OpenProposalUnique"/>). Snapshots are jsonb objects;
    /// <see cref="ChangedAttributes"/> has at least one entry.
    /// </summary>
    public partial class PmChangeProposal : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PmScheduleId { get; set; }

        /// <summary>proposed, approved, rejected or withdrawn.</summary>
        public string State { get; set; } = "proposed";

        public int BaseVersion { get; set; }
        public Guid ProposedBy { get; set; }
        public DateTimeOffset ProposedAt { get; set; }
        public string Reason { get; set; } = default!;
        public DateOnly? EffectiveDate { get; set; }
        public string CurrentSnapshot { get; set; } = "{}";
        public string ProposedSnapshot { get; set; } = "{}";
        public string[] ChangedAttributes { get; set; } = [];
        public Guid? DecidedBy { get; set; }
        public DateTimeOffset? DecidedAt { get; set; }
        public string? DecisionReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.pm_trigger (M047; spec 4.2 and 5): kind calendar, meter or event (immutable); <see cref="Params"/> a jsonb object
    /// validated per kind by the service. Removal = <see cref="Active"/> false + <see cref="RemovedAt"/> + <see cref="RemovedBy"/>
    /// (23514 otherwise); never deleted.
    /// </summary>
    public partial class PmTrigger : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PmScheduleId { get; set; }
        public string Kind { get; set; } = default!;
        public int Sequence { get; set; }
        public string Params { get; set; } = "{}";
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
    /// app.pm_target (M047; spec 4.2, PMS-01, PMS-09): <see cref="TargetType"/> asset, asset_class or location with exactly the
    /// matching reference set; <see cref="SiteId"/> required. One live target per (schedule, type, reference, site)
    /// (<see cref="Run4PmValues.LiveTargetUnique"/>). Removal = <see cref="RemovedAt"/> + <see cref="RemovedBy"/>. The schedule,
    /// type, references and site are immutable (WW003).
    /// </summary>
    public partial class PmTarget : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PmScheduleId { get; set; }
        public string TargetType { get; set; } = default!;
        public Guid? AssetId { get; set; }
        public Guid? AssetClassId { get; set; }
        public Guid? LocationId { get; set; }
        public Guid SiteId { get; set; }
        public int Sequence { get; set; }
        public Guid? StopChecklistTemplateId { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.pm_instance (M047; spec 4.2 and 6.2, D1): one per schedule and target asset (<see cref="Run4PmValues.InstanceUnique"/>).
    /// <see cref="State"/> waiting, due_soon, generated, overdue, suspended or retired. <see cref="SiteTzId"/> is the zone in
    /// force when next due was last computed. The schedule and the asset are immutable (WW003).
    /// </summary>
    public partial class PmInstance : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PmScheduleId { get; set; }
        public Guid AssetId { get; set; }
        public string State { get; set; } = "waiting";
        public DateOnly? LastCompletionLocalDate { get; set; }
        public DateTimeOffset? LastCompletionAt { get; set; }
        public decimal? LastCompletionReading { get; set; }
        public DateOnly? LastDueLocalDate { get; set; }
        public DateOnly? NextDueLocalDate { get; set; }
        public decimal? NextDueMeterValue { get; set; }
        public DateOnly? HardMaxDueLocalDate { get; set; }
        public DateOnly? EffectiveDueLocalDate { get; set; }
        public int CycleCounter { get; set; }
        public int OpenOrderCount { get; set; }
        public Guid SiteId { get; set; }
        public string SiteTzId { get; set; } = default!;
        public DateOnly ActivatedLocalDate { get; set; }
        public DateTimeOffset? RebasedAt { get; set; }
        public DateTimeOffset? SuspendedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.pm_cycle (M047; spec 4.2 and 6.3, D3, D10, D11): one row per instance per cycle, the compliance fact table.
    /// <see cref="Run4PmValues.CycleKeyUnique"/> (org_id, instance_id, cycle_key) is the generator's ON CONFLICT target.
    /// <see cref="InstanceId"/> names an instance of <see cref="PmScheduleId"/>. <see cref="Regulated"/> has no default
    /// (copied from the schedule). Once <see cref="Outcome"/> is final (not open) the row is frozen (WW001); instance,
    /// schedule, cycle key, trigger kind and regulated are immutable (WW003). <see cref="FiredBy"/> lists trigger ids.
    /// </summary>
    public partial class PmCycle : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid InstanceId { get; set; }
        public Guid PmScheduleId { get; set; }
        public string CycleKey { get; set; } = default!;

        /// <summary>calendar, meter, event, hard_max or manual.</summary>
        public string TriggerKind { get; set; } = default!;

        public Guid[] FiredBy { get; set; } = [];
        public DateOnly DueLocalDate { get; set; }
        public DateOnly? HardMaxLocalDate { get; set; }
        public DateTimeOffset? GeneratedAt { get; set; }
        public DateOnly? GeneratedLocalDate { get; set; }
        public Guid? WorkOrderId { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public DateOnly? CompletedLocalDate { get; set; }

        /// <summary>open, completed, skipped, cancelled, consolidated, suppressed, missed or suspended_excluded.</summary>
        public string Outcome { get; set; } = "open";

        public Guid? ConsolidatedIntoCycleId { get; set; }
        public bool Regulated { get; set; }
        public bool PlannedFlag { get; set; } = true;
        public bool FrozenFlag { get; set; }
        public bool BreakInFlag { get; set; }

        /// <summary>nothing, minor or major; null until closeout.</summary>
        public string? FindingLevel { get; set; }

        public int? GraceDaysApplied { get; set; }
        public int? KpiDefinitionVersion { get; set; }
        public string SiteTzId { get; set; } = default!;
        public int RescheduleCount { get; set; }
        public int? LateDays { get; set; }

        /// <summary>sweep (default), manual or catch_up.</summary>
        public string Source { get; set; } = "sweep";

        /// <summary>M048 (PMS-12 AC4/AC5): requested, approved or rejected; null when no skip was asked. Needs <see cref="SkipRequestedBy"/> and <see cref="SkipReason"/>; a pending request carries no decision.</summary>
        public string? SkipState { get; set; }

        public string? SkipReason { get; set; }
        public Guid? SkipRequestedBy { get; set; }
        public DateTimeOffset? SkipRequestedAt { get; set; }

        /// <summary>Never the requester (ck_pm_cycle_skip_not_requester); set with <see cref="SkipDecidedAt"/>.</summary>
        public Guid? SkipDecidedBy { get; set; }

        public DateTimeOffset? SkipDecidedAt { get; set; }
        public string? SkipDecisionReason { get; set; }

        /// <summary>M048 (PLN-08 AC2): the due date before a calendar exclusion moved it (required when <see cref="ExclusionMoved"/>).</summary>
        public DateOnly? OriginalDueLocalDate { get; set; }

        public bool ExclusionMoved { get; set; }
        public bool FallsOnClosedDay { get; set; }

        /// <summary>M048 (PMS-16): the note with the finding, 1 to 2000 characters.</summary>
        public string? FindingNote { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>M047 addition to app.work_order: the PM cycle of a generated order (set at INSERT only, immutable, WW003; needs pm_schedule_id).</summary>
    public partial class WorkOrder
    {
        /// <summary>A cycle of the order's PM schedule (fk_work_order_pm_cycle_id); written at INSERT only.</summary>
        public Guid? PmCycleId { get; set; }
    }

    /// <summary>The constraint names of M047.</summary>
    public static class Run4PmValues
    {
        /// <summary>PM number unique per organization (23505).</summary>
        public const string NumberUnique = "uq_pm_schedule_number";

        /// <summary>PM name unique among non-retired schedules, case-insensitive (23505).</summary>
        public const string NameLiveUnique = "ux_pm_schedule_name_live";

        /// <summary>Version number unique per schedule (23505).</summary>
        public const string VersionUnique = "uq_pm_schedule_version_version";

        /// <summary>One proposed change per schedule (23505).</summary>
        public const string OpenProposalUnique = "ux_pm_change_proposal_open";

        /// <summary>One live target per schedule, type, reference and site (23505).</summary>
        public const string LiveTargetUnique = "ux_pm_target_live";

        /// <summary>One instance per schedule and asset (23505).</summary>
        public const string InstanceUnique = "uq_pm_instance_asset";

        /// <summary>D3: one cycle per instance and cycle key; INSERT ... ON CONFLICT ON CONSTRAINT uq_pm_cycle_instance_key DO NOTHING.</summary>
        public const string CycleKeyUnique = "uq_pm_cycle_instance_key";

        /// <summary>A regulated PM carries hard max, citation and interval effective date (23514).</summary>
        public const string RegulatedShape = "ck_pm_schedule_regulated";

        /// <summary>The numbering sequence of PM numbers (applies_to).</summary>
        public const string NumberingAppliesTo = "pm_schedule";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M047 tables and the work_order PM cycle column (hand-written). Every property maps to the snake_case
    /// column of the same name; the key is (org_id, id); row_version is the concurrency token; created_at, updated_at and
    /// proposed_at take the database default when left unset; jsonb columns map to strings. Composite keys that carry the
    /// schedule (cycle of an instance of the schedule, order of a cycle of its schedule) are not mapped beyond (org_id, x).
    /// </summary>
    public static class HandWrittenModelRun4Pm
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
            Table<PmSchedule>(modelBuilder, "pm_schedule", e =>
            {
                e.Property(x => x.SeasonMonths).HasColumnType("smallint[]");
                e.Property(x => x.EstimatedHours).HasColumnType("numeric(9,2)");
                e.HasIndex(x => new { x.OrgId, x.Number }).IsUnique().HasDatabaseName(Run4PmValues.NumberUnique);
                Fk<PmSchedule, ConfigListValue>(e, nameof(PmSchedule.SuspendReasonId));
                Fk<PmSchedule, ChecklistTemplate>(e, nameof(PmSchedule.ChecklistTemplateId));
                Fk<PmSchedule, WorkOrderTemplate>(e, nameof(PmSchedule.WorkOrderTemplateId));
                Fk<PmSchedule, ConfigListValue>(e, nameof(PmSchedule.WorkOrderTypeId));
                Fk<PmSchedule, ConfigListValue>(e, nameof(PmSchedule.PriorityId));
                Fk<PmSchedule, Team>(e, nameof(PmSchedule.AssigneeTeamId));
                Fk<PmSchedule, PmSchedule>(e, nameof(PmSchedule.ParentPmScheduleId));
                Fk<PmSchedule, AppUser>(e, nameof(PmSchedule.RetiredBy));
            });
            Table<PmScheduleVersion>(modelBuilder, "pm_schedule_version", e =>
            {
                e.Property(x => x.Snapshot).HasColumnType("jsonb");
                e.HasIndex(x => new { x.OrgId, x.PmScheduleId, x.Version }).IsUnique().HasDatabaseName(Run4PmValues.VersionUnique);
                Fk<PmScheduleVersion, PmSchedule>(e, nameof(PmScheduleVersion.PmScheduleId));
                Fk<PmScheduleVersion, AppUser>(e, nameof(PmScheduleVersion.ProposedBy));
                Fk<PmScheduleVersion, AppUser>(e, nameof(PmScheduleVersion.ApprovedBy));
            });
            Table<PmChangeProposal>(modelBuilder, "pm_change_proposal", e =>
            {
                e.Property(x => x.CurrentSnapshot).HasColumnType("jsonb");
                e.Property(x => x.ProposedSnapshot).HasColumnType("jsonb");
                e.Property(x => x.ChangedAttributes).HasColumnType("text[]");
                e.Property(x => x.ProposedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                Fk<PmChangeProposal, PmSchedule>(e, nameof(PmChangeProposal.PmScheduleId));
                Fk<PmChangeProposal, AppUser>(e, nameof(PmChangeProposal.ProposedBy));
                Fk<PmChangeProposal, AppUser>(e, nameof(PmChangeProposal.DecidedBy));
            });
            Table<PmTrigger>(modelBuilder, "pm_trigger", e =>
            {
                e.Property(x => x.Params).HasColumnType("jsonb");
                Fk<PmTrigger, PmSchedule>(e, nameof(PmTrigger.PmScheduleId));
                Fk<PmTrigger, AppUser>(e, nameof(PmTrigger.RemovedBy));
            });
            Table<PmTarget>(modelBuilder, "pm_target", e =>
            {
                Fk<PmTarget, PmSchedule>(e, nameof(PmTarget.PmScheduleId));
                Fk<PmTarget, Asset>(e, nameof(PmTarget.AssetId));
                Fk<PmTarget, AssetClass>(e, nameof(PmTarget.AssetClassId));
                Fk<PmTarget, LocationNode>(e, nameof(PmTarget.LocationId));
                Fk<PmTarget, Site>(e, nameof(PmTarget.SiteId));
                Fk<PmTarget, ChecklistTemplate>(e, nameof(PmTarget.StopChecklistTemplateId));
                Fk<PmTarget, AppUser>(e, nameof(PmTarget.RemovedBy));
            });
            Table<PmInstance>(modelBuilder, "pm_instance", e =>
            {
                e.Property(x => x.LastCompletionReading).HasColumnType("numeric");
                e.Property(x => x.NextDueMeterValue).HasColumnType("numeric");
                e.HasIndex(x => new { x.OrgId, x.PmScheduleId, x.AssetId }).IsUnique().HasDatabaseName(Run4PmValues.InstanceUnique);
                Fk<PmInstance, PmSchedule>(e, nameof(PmInstance.PmScheduleId));
                Fk<PmInstance, Asset>(e, nameof(PmInstance.AssetId));
                Fk<PmInstance, Site>(e, nameof(PmInstance.SiteId));
            });
            Table<PmCycle>(modelBuilder, "pm_cycle", e =>
            {
                e.Property(x => x.FiredBy).HasColumnType("uuid[]");
                e.HasIndex(x => new { x.OrgId, x.InstanceId, x.CycleKey }).IsUnique().HasDatabaseName(Run4PmValues.CycleKeyUnique);
                Fk<PmCycle, PmSchedule>(e, nameof(PmCycle.PmScheduleId));
                Fk<PmCycle, PmInstance>(e, nameof(PmCycle.InstanceId));
                Fk<PmCycle, WorkOrder>(e, nameof(PmCycle.WorkOrderId));
                Fk<PmCycle, PmCycle>(e, nameof(PmCycle.ConsolidatedIntoCycleId));
                Fk<PmCycle, AppUser>(e, nameof(PmCycle.SkipRequestedBy)); // M048
                Fk<PmCycle, AppUser>(e, nameof(PmCycle.SkipDecidedBy)); // M048
            });
            modelBuilder.Entity<WorkOrder>(e =>
            {
                e.Property(x => x.PmCycleId).HasColumnName("pm_cycle_id").HasColumnType("uuid");
                Fk<WorkOrder, PmSchedule>(e, nameof(WorkOrder.PmScheduleId));
                Fk<WorkOrder, PmCycle>(e, nameof(WorkOrder.PmCycleId));
            });
        }
    }
}
