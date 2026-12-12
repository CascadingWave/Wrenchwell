using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// Names of the configuration baseline lists the Work module reads (owning area <see cref="Area"/>; Functional Spec Work
    /// Orders v1 section 5). Lists are matched on the owning area and the normalized name, like every baseline list.
    /// </summary>
    public static class WorkOrderLists
    {
        /// <summary>The owning area of the work order lists (config_list.owning_area).</summary>
        public const string Area = "work_orders";

        /// <summary>Kind type: routine_pm, corrective, inspection, project, safety_critical.</summary>
        public const string Type = "Work order type";

        /// <summary>Kind priority: emergency, urgent, routine, low.</summary>
        public const string Priority = "Work order priority";

        /// <summary>Kind reason: parts, access, approval, vendor, shutdown_window, other.</summary>
        public const string HoldReason = "Hold reason";

        /// <summary>Kind reason: duplicate, no_longer_needed, entered_in_error, replaced, other.</summary>
        public const string CancelReason = "Cancel reason";

        /// <summary>Kind reason: over_budget, out_of_scope, not_safe, duplicate, other.</summary>
        public const string DeclineReason = "Decline reason";

        /// <summary>Kind category: contractor, rental, consumable_not_in_parts, travel, other (Run 3 R5a, M039 work_order_other_cost).</summary>
        public const string OtherCostCategory = "Other cost category";

        /// <summary>The system-defined reason code that requires free text (capped at 200 characters) and cannot be retired.</summary>
        public const string OtherCode = "other";

        /// <summary>The numbering sequence of work order numbers (numbering_sequence.applies_to, widened in M029).</summary>
        public const string NumberingAppliesTo = "work_order";
    }

    /// <summary>
    /// app.work_order (M030, Run 3 R1a; Functional Spec Work Orders v1 section 4.1): the work order header. Never deleted
    /// (tg_reject_delete WW002, no DELETE grant). <see cref="Number"/> and <see cref="QrCode"/> are unique per organization
    /// and immutable (WW003). tg_work_order_closed_freeze: once closed the row is sealed (WW001) except the reopen
    /// (<see cref="Status"/> to in_progress with <see cref="ReopenCount"/> + 1), and a regulated record cannot be reopened.
    /// </summary>
    public partial class WorkOrder : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>Human-readable number from the work_order numbering sequence ("WO-000001"); unique per organization, immutable.</summary>
        public string Number { get; set; } = default!;

        /// <summary>Provisional id kept as a searchable alias when a client supplied one (null in this release).</summary>
        public string? ProvisionalAlias { get; set; }

        /// <summary>3 to 200 characters.</summary>
        public string Title { get; set; } = default!;

        /// <summary>Optional, up to 4000 characters.</summary>
        public string? Description { get; set; }

        /// <summary>Derived from <see cref="LocationId"/> at creation (snapshot).</summary>
        public Guid SiteId { get; set; }

        public Guid LocationId { get; set; }

        /// <summary>A value of the "Work order type" list.</summary>
        public Guid TypeId { get; set; }

        /// <summary>routine, breakdown, safety_critical or regulated_inspection; snapshot of the type setting at creation.</summary>
        public string CloseoutLevel { get; set; } = default!;

        /// <summary>A value of the "Work order priority" list.</summary>
        public Guid PriorityId { get; set; }

        /// <summary>One of the 11 status codes (spec 6.1); default draft.</summary>
        public string Status { get; set; } = "draft";

        /// <summary>The status before the current hold (approved, planned, scheduled or in_progress); required while on_hold.</summary>
        public string? PriorStatus { get; set; }

        public bool SafetyFlag { get; set; }
        public Guid? SafetyFlagOverriddenBy { get; set; }

        /// <summary>Set together with <see cref="SafetyFlagOverriddenBy"/> (ck_work_order_safety_override); 1 to 1000 characters.</summary>
        public string? SafetyFlagOverrideReason { get; set; }

        public bool PlannedWork { get; set; }
        public bool? BrokeIntoSchedule { get; set; }

        /// <summary>request, manual, template, failed_step, pm, follow_up or import; default manual.</summary>
        public string Source { get; set; } = "manual";

        /// <summary>No foreign key yet (requests round).</summary>
        public Guid? RequestId { get; set; }

        /// <summary>The parent order of a follow-up (foreign key since M037).</summary>
        public Guid? ParentWorkOrderId { get; set; }

        /// <summary>The first failed step of the parent order a follow-up came from (M037: a step of the parent order).</summary>
        public Guid? ParentStepId { get; set; }

        /// <summary>M037 (Run 3 R4a, F60): the work order template the order was started from (source template); immutable.</summary>
        public Guid? WorkOrderTemplateId { get; set; }

        /// <summary>The PM schedule of a generated order (foreign key fk_work_order_pm_schedule_id since M047).</summary>
        public Guid? PmScheduleId { get; set; }

        public bool Generated { get; set; }
        public bool Imported { get; set; }
        public bool KpiExcluded { get; set; }
        public Guid? RequesterUserId { get; set; }

        /// <summary>No foreign key yet (request contacts arrive with the requests round).</summary>
        public Guid? RequesterContactId { get; set; }

        public Guid? ContactUserId { get; set; }
        public DateOnly? DueDate { get; set; }
        public DateTimeOffset? ScheduledStart { get; set; }
        public DateTimeOffset? ScheduledEnd { get; set; }
        public decimal? EstimatedHours { get; set; }

        /// <summary>USD.</summary>
        public decimal? EstimatedCost { get; set; }

        /// <summary>Opaque 12-character code for the QR deep link (never the number); unique per organization, immutable.</summary>
        public string QrCode { get; set; } = default!;

        public DateTimeOffset? FirstCompletedAt { get; set; }
        public DateTimeOffset? LastCompletedAt { get; set; }
        public DateTimeOffset? FirstClosedAt { get; set; }
        public DateTimeOffset? LastClosedAt { get; set; }
        public int ReopenCount { get; set; }
        public decimal? LaborCost { get; set; }
        public decimal? PartsCost { get; set; }
        public decimal? OtherCost { get; set; }
        public decimal? TotalCost { get; set; }
        public DateTimeOffset? CostFrozenAt { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>
    /// app.work_order_asset (M030; spec 4.2): one line per asset of an order. Unique per order by asset and by sequence.
    /// tg_work_order_child_sealed: no insert or update while the order is closed (WW001).
    /// </summary>
    public partial class WorkOrderAsset : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public Guid AssetId { get; set; }

        /// <summary>1-based order of the line on the work order.</summary>
        public int Sequence { get; set; }

        /// <summary>Asset tag or short code snapshot at the time of the work.</summary>
        public string? EquipmentIdentifier { get; set; }

        /// <summary>Whether the asset was safety-critical when the line was created.</summary>
        public bool AssetSafetySnapshot { get; set; }

        /// <summary>not_done, done, failed or not_applicable; null until recorded.</summary>
        public string? Outcome { get; set; }

        public DateTimeOffset? FailureOccurredAt { get; set; }
        public bool FailureTimeUnknown { get; set; }
        public string? Notes { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>
    /// app.work_order_status_event (M030; spec 4.2): one row per transition. Append-only: ww_app holds SELECT and INSERT
    /// only and tg_reject_update stops an update by any role (WW001).
    /// </summary>
    public partial class WorkOrderStatusEvent : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }

        /// <summary>Null for create and import.</summary>
        public string? FromStatus { get; set; }

        public string ToStatus { get; set; } = default!;

        /// <summary>The transition code (create, submit, approve, ... import).</summary>
        public string Transition { get; set; } = default!;

        /// <summary>When it happened (may be earlier than <see cref="RecordedAt"/> for a late entry).</summary>
        public DateTimeOffset OccurredAt { get; set; }

        /// <summary>Server clock when it was recorded.</summary>
        public DateTimeOffset RecordedAt { get; set; }

        public bool LateEntry { get; set; }

        /// <summary>Required when <see cref="LateEntry"/> (ck_work_order_status_event_late_reason).</summary>
        public string? LateReason { get; set; }

        /// <summary>A value of the Hold, Cancel or Decline reason list.</summary>
        public Guid? ReasonId { get; set; }

        /// <summary>Free text for the reason "other", up to 200 characters.</summary>
        public string? ReasonText { get; set; }

        /// <summary>Required when <see cref="ActorKind"/> is human.</summary>
        public Guid? ActorUserId { get; set; }

        /// <summary>human, import, rule or system; default human.</summary>
        public string ActorKind { get; set; } = "human";

        public string? Source { get; set; }
        public Guid? BulkOperationId { get; set; }
        public bool Exemption { get; set; }
        public Guid? SignatureId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>app.work_order_type_setting (M030; spec 5): the settings of one "Work order type" list value (unique per value).</summary>
    public partial class WorkOrderTypeSetting : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid TypeValueId { get; set; }

        /// <summary>routine, breakdown, safety_critical or regulated_inspection.</summary>
        public string CloseoutLevel { get; set; } = default!;

        public bool VerificationRequired { get; set; }
        public bool ApprovalRequired { get; set; }
        public bool PlannedDefault { get; set; }
        public bool Regulated { get; set; }

        /// <summary>
        /// M036 (Run 3 R3b, F48; spec 5, WOM-11): the qualification types required by orders of this type (default empty, no
        /// null element, at most 50). Array elements carry no foreign key: the service checks each id against the organization's
        /// qualification types. Qualification checks at assign and pick only warn (D6).
        /// </summary>
        public Guid[] RequiredQualificationTypeIds { get; set; } = [];

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>app.work_order_priority_setting (M030; spec 5): the settings of one "Work order priority" list value (unique per value).</summary>
    public partial class WorkOrderPrioritySetting : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PriorityValueId { get; set; }

        /// <summary>Null means no response target.</summary>
        public int? ResponseTargetMinutes { get; set; }

        /// <summary>wall or business.</summary>
        public string ClockBasis { get; set; } = "wall";

        /// <summary>notify_supervisor or escalate.</summary>
        public string BreachAction { get; set; } = "notify_supervisor";

        public bool Emergency { get; set; }

        /// <summary>1 = most urgent.</summary>
        public short Rank { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>app.work_order_status_setting (M030; spec 5): label and visibility of one of the 11 statuses (unique per status).</summary>
    public partial class WorkOrderStatusSetting : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Status { get; set; } = default!;
        public string Label { get; set; } = default!;
        public bool Hidden { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>
    /// app.work_order_clock (M030; spec 6.5): the response clock of an order, one per order. rule_type 'minutes' with
    /// <see cref="Parameters"/> (jsonb object: basis, target_minutes). Behaviour arrives in round R1b.
    /// </summary>
    public partial class WorkOrderClock : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>Run 9 R1b (M085, D4): null for a clock whose subject is not a work order (it then names its subject and its site).</summary>
        public Guid? WorkOrderId { get; set; }

        /// <summary>The priority whose target was snapshotted.</summary>
        public Guid? PriorityValueId { get; set; }

        public string RuleType { get; set; } = "minutes";

        /// <summary>jsonb object (ck_work_order_clock_parameters).</summary>
        public string Parameters { get; set; } = "{}";

        /// <summary>not_started, running, paused, stopped or breached.</summary>
        public string State { get; set; } = "not_started";

        public DateTimeOffset? StartedAt { get; set; }
        public DateTimeOffset? PausedAt { get; set; }
        public DateTimeOffset? ResumedAt { get; set; }

        /// <summary>Counted minutes before the current running segment.</summary>
        public decimal CountedMinutes { get; set; }

        public DateTimeOffset? StoppedAt { get; set; }
        public DateTimeOffset? ResponseMetAt { get; set; }
        public DateTimeOffset? BreachedAt { get; set; }

        /// <summary>True when the site had no business calendar and wall time was used.</summary>
        public bool CalendarFallback { get; set; }

        // ---- M046 (Run 4 R1a, PMS-21; Functional Spec Clocks v1 4.2 and 6.2): the deadline kind (rule_type "deadline"). A
        // response clock (rule_type "minutes") leaves every one of these null / defaulted (ck_work_order_clock_deadline). A
        // deadline clock names its template, version id and version number (one key, the version of THAT template with THAT
        // number), StartEventRef, StartedAt (the start instant), StartLocalDate, SiteTzId, DueLocalDate and DeadlineStatus.
        // Immutable once written: RuleType, ClockTemplateId, LinkIndex, ChainParentClockId, Regulated (tg_immutable_keys).

        public Guid? ClockTemplateId { get; set; }

        /// <summary>The version number in force for this clock (with <see cref="ClockTemplateVersionId"/>).</summary>
        public int? ClockTemplateVersion { get; set; }

        public Guid? ClockTemplateVersionId { get; set; }

        /// <summary>The start event (audit row id or a manual note), 1 to 200; part of the idempotent start key.</summary>
        public string? StartEventRef { get; set; }

        public DateOnly? StartLocalDate { get; set; }

        /// <summary>The site zone in force at the start (the clock keeps it, Clocks 7.3).</summary>
        public string? SiteTzId { get; set; }

        public DateOnly? SecondInputLocalDate { get; set; }
        public DateOnly? DueLocalDate { get; set; }
        public DateOnly? CapLocalDate { get; set; }

        /// <summary>jsonb: the ComputeDue explanation lines.</summary>
        public string? Explanation { get; set; }

        /// <summary>0 for the first clock of a chain (DC7).</summary>
        public int LinkIndex { get; set; }

        public Guid? ChainParentClockId { get; set; }

        /// <summary>Copied from the template at start.</summary>
        public bool Regulated { get; set; }

        /// <summary>running, extended, satisfied, breached, closed or transferred (deadline clocks only).</summary>
        public string? DeadlineStatus { get; set; }

        public DateTimeOffset? SatisfiedAt { get; set; }

        /// <summary>A value of the "Clock close reason" configuration list (closed requires this or <see cref="ClosedReasonText"/>).</summary>
        public Guid? ClosedReasonId { get; set; }

        public string? ClosedReasonText { get; set; }
        public int? LastWarnedThreshold { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M030 work order tables (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelWorkOrders
    {
        private static void Common<T>(EntityTypeBuilder<T> e, string table)
            where T : class, ITenantOwned, IVersioned, IAuditColumns
        {
            e.ToTable(table, "app");
            e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
            e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
            e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
        }

        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<WorkOrder>(e =>
            {
                Common(e, "work_order");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.Number).HasColumnName("number").HasColumnType("text");
                e.Property(x => x.ProvisionalAlias).HasColumnName("provisional_alias").HasColumnType("text");
                e.Property(x => x.Title).HasColumnName("title").HasColumnType("text");
                e.Property(x => x.Description).HasColumnName("description").HasColumnType("text");
                e.Property(x => x.SiteId).HasColumnName("site_id").HasColumnType("uuid");
                e.Property(x => x.LocationId).HasColumnName("location_id").HasColumnType("uuid");
                e.Property(x => x.TypeId).HasColumnName("type_id").HasColumnType("uuid");
                e.Property(x => x.CloseoutLevel).HasColumnName("closeout_level").HasColumnType("text");
                e.Property(x => x.PriorityId).HasColumnName("priority_id").HasColumnType("uuid");
                e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
                e.Property(x => x.PriorStatus).HasColumnName("prior_status").HasColumnType("text");
                e.Property(x => x.SafetyFlag).HasColumnName("safety_flag").HasColumnType("boolean");
                e.Property(x => x.SafetyFlagOverriddenBy).HasColumnName("safety_flag_overridden_by").HasColumnType("uuid");
                e.Property(x => x.SafetyFlagOverrideReason).HasColumnName("safety_flag_override_reason").HasColumnType("text");
                e.Property(x => x.PlannedWork).HasColumnName("planned_work").HasColumnType("boolean");
                e.Property(x => x.BrokeIntoSchedule).HasColumnName("broke_into_schedule").HasColumnType("boolean");
                e.Property(x => x.Source).HasColumnName("source").HasColumnType("text");
                e.Property(x => x.RequestId).HasColumnName("request_id").HasColumnType("uuid");
                e.Property(x => x.ParentWorkOrderId).HasColumnName("parent_work_order_id").HasColumnType("uuid");
                e.Property(x => x.ParentStepId).HasColumnName("parent_step_id").HasColumnType("uuid");
                e.Property(x => x.WorkOrderTemplateId).HasColumnName("work_order_template_id").HasColumnType("uuid"); // M037, F60
                e.Property(x => x.PmScheduleId).HasColumnName("pm_schedule_id").HasColumnType("uuid");
                e.Property(x => x.Generated).HasColumnName("generated").HasColumnType("boolean");
                e.Property(x => x.Imported).HasColumnName("imported").HasColumnType("boolean");
                e.Property(x => x.KpiExcluded).HasColumnName("kpi_excluded").HasColumnType("boolean");
                e.Property(x => x.RequesterUserId).HasColumnName("requester_user_id").HasColumnType("uuid");
                e.Property(x => x.RequesterContactId).HasColumnName("requester_contact_id").HasColumnType("uuid");
                e.Property(x => x.ContactUserId).HasColumnName("contact_user_id").HasColumnType("uuid");
                e.Property(x => x.DueDate).HasColumnName("due_date").HasColumnType("date");
                e.Property(x => x.ScheduledStart).HasColumnName("scheduled_start").HasColumnType("timestamptz");
                e.Property(x => x.ScheduledEnd).HasColumnName("scheduled_end").HasColumnType("timestamptz");
                e.Property(x => x.EstimatedHours).HasColumnName("estimated_hours").HasColumnType("numeric(9,2)");
                e.Property(x => x.EstimatedCost).HasColumnName("estimated_cost").HasColumnType("numeric(14,2)");
                e.Property(x => x.QrCode).HasColumnName("qr_code").HasColumnType("text");
                e.Property(x => x.FirstCompletedAt).HasColumnName("first_completed_at").HasColumnType("timestamptz");
                e.Property(x => x.LastCompletedAt).HasColumnName("last_completed_at").HasColumnType("timestamptz");
                e.Property(x => x.FirstClosedAt).HasColumnName("first_closed_at").HasColumnType("timestamptz");
                e.Property(x => x.LastClosedAt).HasColumnName("last_closed_at").HasColumnType("timestamptz");
                e.Property(x => x.ReopenCount).HasColumnName("reopen_count").HasColumnType("integer");
                e.Property(x => x.LaborCost).HasColumnName("labor_cost").HasColumnType("numeric(14,2)");
                e.Property(x => x.PartsCost).HasColumnName("parts_cost").HasColumnType("numeric(14,2)");
                e.Property(x => x.OtherCost).HasColumnName("other_cost").HasColumnType("numeric(14,2)");
                e.Property(x => x.TotalCost).HasColumnName("total_cost").HasColumnType("numeric(14,2)");
                e.Property(x => x.CostFrozenAt).HasColumnName("cost_frozen_at").HasColumnType("timestamptz");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.Number }).IsUnique().HasDatabaseName("uq_work_order_number");
                e.HasIndex(x => new { x.OrgId, x.QrCode }).IsUnique().HasDatabaseName("uq_work_order_qr_code");
                e.HasIndex(x => new { x.OrgId, x.Status }).HasDatabaseName("ix_work_order_status");
                e.HasIndex(x => new { x.OrgId, x.SiteId, x.Status }).HasDatabaseName("ix_work_order_site_status");
                e.HasOne<Site>().WithMany().HasForeignKey(x => new { x.OrgId, x.SiteId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<LocationNode>().WithMany().HasForeignKey(x => new { x.OrgId, x.LocationId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<ConfigListValue>().WithMany().HasForeignKey(x => new { x.OrgId, x.TypeId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<ConfigListValue>().WithMany().HasForeignKey(x => new { x.OrgId, x.PriorityId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.SafetyFlagOverriddenBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.RequesterUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.ContactUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<WorkOrderAsset>(e =>
            {
                Common(e, "work_order_asset");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.WorkOrderId).HasColumnName("work_order_id").HasColumnType("uuid");
                e.Property(x => x.AssetId).HasColumnName("asset_id").HasColumnType("uuid");
                e.Property(x => x.Sequence).HasColumnName("sequence").HasColumnType("integer");
                e.Property(x => x.EquipmentIdentifier).HasColumnName("equipment_identifier").HasColumnType("text");
                e.Property(x => x.AssetSafetySnapshot).HasColumnName("asset_safety_snapshot").HasColumnType("boolean");
                e.Property(x => x.Outcome).HasColumnName("outcome").HasColumnType("text");
                e.Property(x => x.FailureOccurredAt).HasColumnName("failure_occurred_at").HasColumnType("timestamptz");
                e.Property(x => x.FailureTimeUnknown).HasColumnName("failure_time_unknown").HasColumnType("boolean");
                e.Property(x => x.Notes).HasColumnName("notes").HasColumnType("text");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.WorkOrderId, x.AssetId }).IsUnique().HasDatabaseName("uq_work_order_asset_asset");
                e.HasIndex(x => new { x.OrgId, x.WorkOrderId, x.Sequence }).IsUnique().HasDatabaseName("uq_work_order_asset_sequence");
                e.HasOne<WorkOrder>().WithMany().HasForeignKey(x => new { x.OrgId, x.WorkOrderId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<Asset>().WithMany().HasForeignKey(x => new { x.OrgId, x.AssetId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<WorkOrderStatusEvent>(e =>
            {
                Common(e, "work_order_status_event");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.WorkOrderId).HasColumnName("work_order_id").HasColumnType("uuid");
                e.Property(x => x.FromStatus).HasColumnName("from_status").HasColumnType("text");
                e.Property(x => x.ToStatus).HasColumnName("to_status").HasColumnType("text");
                e.Property(x => x.Transition).HasColumnName("transition").HasColumnType("text");
                e.Property(x => x.OccurredAt).HasColumnName("occurred_at").HasColumnType("timestamptz");
                e.Property(x => x.RecordedAt).HasColumnName("recorded_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.LateEntry).HasColumnName("late_entry").HasColumnType("boolean");
                e.Property(x => x.LateReason).HasColumnName("late_reason").HasColumnType("text");
                e.Property(x => x.ReasonId).HasColumnName("reason_id").HasColumnType("uuid");
                e.Property(x => x.ReasonText).HasColumnName("reason_text").HasColumnType("text");
                e.Property(x => x.ActorUserId).HasColumnName("actor_user_id").HasColumnType("uuid");
                e.Property(x => x.ActorKind).HasColumnName("actor_kind").HasColumnType("text");
                e.Property(x => x.Source).HasColumnName("source").HasColumnType("text");
                e.Property(x => x.BulkOperationId).HasColumnName("bulk_operation_id").HasColumnType("uuid");
                e.Property(x => x.Exemption).HasColumnName("exemption").HasColumnType("boolean");
                e.Property(x => x.SignatureId).HasColumnName("signature_id").HasColumnType("uuid");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.WorkOrderId, x.RecordedAt }).IsDescending(false, false, true).HasDatabaseName("ix_work_order_status_event_order");
                e.HasOne<WorkOrder>().WithMany().HasForeignKey(x => new { x.OrgId, x.WorkOrderId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<ConfigListValue>().WithMany().HasForeignKey(x => new { x.OrgId, x.ReasonId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.ActorUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<WorkOrderTypeSetting>(e =>
            {
                Common(e, "work_order_type_setting");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.TypeValueId).HasColumnName("type_value_id").HasColumnType("uuid");
                e.Property(x => x.CloseoutLevel).HasColumnName("closeout_level").HasColumnType("text");
                e.Property(x => x.VerificationRequired).HasColumnName("verification_required").HasColumnType("boolean");
                e.Property(x => x.ApprovalRequired).HasColumnName("approval_required").HasColumnType("boolean");
                e.Property(x => x.PlannedDefault).HasColumnName("planned_default").HasColumnType("boolean");
                e.Property(x => x.Regulated).HasColumnName("regulated").HasColumnType("boolean");
                e.Property(x => x.RequiredQualificationTypeIds).HasColumnName("required_qualification_type_ids").HasColumnType("uuid[]"); // M036, F48
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.TypeValueId }).IsUnique().HasDatabaseName("uq_work_order_type_setting_value");
                e.HasOne<ConfigListValue>().WithMany().HasForeignKey(x => new { x.OrgId, x.TypeValueId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<WorkOrderPrioritySetting>(e =>
            {
                Common(e, "work_order_priority_setting");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.PriorityValueId).HasColumnName("priority_value_id").HasColumnType("uuid");
                e.Property(x => x.ResponseTargetMinutes).HasColumnName("response_target_minutes").HasColumnType("integer");
                e.Property(x => x.ClockBasis).HasColumnName("clock_basis").HasColumnType("text");
                e.Property(x => x.BreachAction).HasColumnName("breach_action").HasColumnType("text");
                e.Property(x => x.Emergency).HasColumnName("emergency").HasColumnType("boolean");
                e.Property(x => x.Rank).HasColumnName("rank").HasColumnType("smallint");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.PriorityValueId }).IsUnique().HasDatabaseName("uq_work_order_priority_setting_value");
                e.HasOne<ConfigListValue>().WithMany().HasForeignKey(x => new { x.OrgId, x.PriorityValueId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<WorkOrderStatusSetting>(e =>
            {
                Common(e, "work_order_status_setting");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
                e.Property(x => x.Label).HasColumnName("label").HasColumnType("text");
                e.Property(x => x.Hidden).HasColumnName("hidden").HasColumnType("boolean");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.Status }).IsUnique().HasDatabaseName("uq_work_order_status_setting_status");
            });

            modelBuilder.Entity<WorkOrderClock>(e =>
            {
                Common(e, "work_order_clock");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.WorkOrderId).HasColumnName("work_order_id").HasColumnType("uuid");
                e.Property(x => x.PriorityValueId).HasColumnName("priority_value_id").HasColumnType("uuid");
                e.Property(x => x.RuleType).HasColumnName("rule_type").HasColumnType("text");
                e.Property(x => x.Parameters).HasColumnName("parameters").HasColumnType("jsonb");
                e.Property(x => x.State).HasColumnName("state").HasColumnType("text");
                e.Property(x => x.StartedAt).HasColumnName("started_at").HasColumnType("timestamptz");
                e.Property(x => x.PausedAt).HasColumnName("paused_at").HasColumnType("timestamptz");
                e.Property(x => x.ResumedAt).HasColumnName("resumed_at").HasColumnType("timestamptz");
                e.Property(x => x.CountedMinutes).HasColumnName("counted_minutes").HasColumnType("numeric(12,2)");
                e.Property(x => x.StoppedAt).HasColumnName("stopped_at").HasColumnType("timestamptz");
                e.Property(x => x.ResponseMetAt).HasColumnName("response_met_at").HasColumnType("timestamptz");
                e.Property(x => x.BreachedAt).HasColumnName("breached_at").HasColumnType("timestamptz");
                e.Property(x => x.CalendarFallback).HasColumnName("calendar_fallback").HasColumnType("boolean");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                // M046 columns (the deadline kind)
                e.Property(x => x.ClockTemplateId).HasColumnName("clock_template_id").HasColumnType("uuid");
                e.Property(x => x.ClockTemplateVersion).HasColumnName("clock_template_version").HasColumnType("integer");
                e.Property(x => x.ClockTemplateVersionId).HasColumnName("clock_template_version_id").HasColumnType("uuid");
                e.Property(x => x.StartEventRef).HasColumnName("start_event_ref").HasColumnType("text");
                e.Property(x => x.StartLocalDate).HasColumnName("start_local_date").HasColumnType("date");
                e.Property(x => x.SiteTzId).HasColumnName("site_tz_id").HasColumnType("text");
                e.Property(x => x.SecondInputLocalDate).HasColumnName("second_input_local_date").HasColumnType("date");
                e.Property(x => x.DueLocalDate).HasColumnName("due_local_date").HasColumnType("date");
                e.Property(x => x.CapLocalDate).HasColumnName("cap_local_date").HasColumnType("date");
                e.Property(x => x.Explanation).HasColumnName("explanation").HasColumnType("jsonb");
                e.Property(x => x.LinkIndex).HasColumnName("link_index").HasColumnType("integer");
                e.Property(x => x.ChainParentClockId).HasColumnName("chain_parent_clock_id").HasColumnType("uuid");
                e.Property(x => x.Regulated).HasColumnName("regulated").HasColumnType("boolean");
                e.Property(x => x.DeadlineStatus).HasColumnName("deadline_status").HasColumnType("text");
                e.Property(x => x.SatisfiedAt).HasColumnName("satisfied_at").HasColumnType("timestamptz");
                e.Property(x => x.ClosedReasonId).HasColumnName("closed_reason_id").HasColumnType("uuid");
                e.Property(x => x.ClosedReasonText).HasColumnName("closed_reason_text").HasColumnType("text");
                e.Property(x => x.LastWarnedThreshold).HasColumnName("last_warned_threshold").HasColumnType("integer");
                // one response clock per order (M046 replaced uq_work_order_clock_order by this partial index); deadline clocks co-exist
                e.HasIndex(x => new { x.OrgId, x.WorkOrderId }).IsUnique().HasFilter("rule_type = 'minutes'").HasDatabaseName("ux_work_order_clock_response");
                e.HasOne<ClockTemplate>().WithMany().HasForeignKey(x => new { x.OrgId, x.ClockTemplateId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<ConfigListValue>().WithMany().HasForeignKey(x => new { x.OrgId, x.ClosedReasonId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<WorkOrder>().WithMany().HasForeignKey(x => new { x.OrgId, x.WorkOrderId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<ConfigListValue>().WithMany().HasForeignKey(x => new { x.OrgId, x.PriorityValueId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
