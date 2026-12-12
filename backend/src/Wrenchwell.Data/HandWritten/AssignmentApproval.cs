using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.work_order_assignment (M036, Run 3 R3b fork F47; Functional Spec Work Orders v1 section 6.2): one assignee of a work
    /// order, a person (<see cref="AssigneeUserId"/>) or a team (<see cref="AssigneeTeamId"/>), exactly one. <see cref="State"/>
    /// active, released or superseded; the "inactive assignee" state is stored active with <see cref="AssigneeInactiveAt"/> set
    /// by the job (AS5). <see cref="Origin"/> assign, pick or start (pick and start are always a person). The pick race (AS2):
    /// ux_work_order_assignment_pick allows one active picked row per order (a row flagged inactive no longer counts), so the
    /// second simultaneous pick fails with 23505; one active row per order and person, and per order and team. A released or
    /// superseded row never changes again (WW001). Never deleted (WW002, no DELETE grant); no insert or update while the order
    /// is closed (tg_work_order_child_sealed, WW001).
    /// </summary>
    public partial class WorkOrderAssignment : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public Guid? AssigneeUserId { get; set; }
        public Guid? AssigneeTeamId { get; set; }

        /// <summary>active (default), released or superseded (<see cref="WorkOrderAssignmentValues"/>).</summary>
        public string State { get; set; } = WorkOrderAssignmentValues.Active;

        /// <summary>assign (default), pick or start.</summary>
        public string Origin { get; set; } = WorkOrderAssignmentValues.OriginAssign;

        public Guid AssignedBy { get; set; }
        public DateTimeOffset AssignedAt { get; set; }

        /// <summary>Set by the job when the assigned person is deactivated (AS5); persons only.</summary>
        public DateTimeOffset? AssigneeInactiveAt { get; set; }

        public DateTimeOffset? ReleasedAt { get; set; }
        public Guid? ReleasedBy { get; set; }
        public DateTimeOffset? SupersededAt { get; set; }
        public Guid? SupersededBy { get; set; }

        /// <summary>The qualification warning codes shown at assign or pick (WOM-11; at most 20, immutable).</summary>
        public string[] WarningCodes { get; set; } = [];

        /// <summary>The reason given when proceeding with warnings (1 to 500 characters, immutable).</summary>
        public string? WarningOverrideReason { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>The CHECK values of app.work_order_assignment (M036).</summary>
    public static class WorkOrderAssignmentValues
    {
        public const string Active = "active";
        public const string Released = "released";
        public const string Superseded = "superseded";
        public const string OriginAssign = "assign";
        public const string OriginPick = "pick";
        public const string OriginStart = "start";

        /// <summary>The unique index that refuses the second simultaneous pick (23505; the service answers 409 wo_already_taken).</summary>
        public const string PickIndex = "ux_work_order_assignment_pick";
    }

    /// <summary>
    /// app.work_order_approval (M036, Run 3 R3b fork F49; Functional Spec Work Orders v1 section 6.3): one approval round of a
    /// work order (<see cref="Round"/> unique per order; AP7 opens round n + 1 naming <see cref="PreviousApprovalId"/>). The
    /// snapshots (type_required, threshold, estimate, in USD; null = none) and <see cref="DueBy"/> (exempt states only) are
    /// immutable. One open round per order (pending, exempt_pending or exempt_lapsed). A decided row (approved, declined,
    /// exempt_approved, superseded) never changes again, and the state moves only along AP2, AP3, AP5, AP6 (WW001).
    /// <see cref="DecidedBy"/> is the real person; <see cref="DecidedForUserId"/> the delegator whose approve right was used.
    /// A decline needs <see cref="Reason"/> or <see cref="DeclineReasonId"/>. Never deleted (WW002, no DELETE grant).
    /// </summary>
    public partial class WorkOrderApproval : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public int Round { get; set; } = 1;

        /// <summary>pending (default), approved, declined, exempt_pending, exempt_approved, exempt_lapsed or superseded.</summary>
        public string State { get; set; } = WorkOrderApprovalValues.Pending;

        /// <summary>The order's type was marked approval_required when the round was requested.</summary>
        public bool TypeRequired { get; set; }

        /// <summary>The threshold (USD) that applied at the request; null = no threshold.</summary>
        public decimal? ThresholdSnapshot { get; set; }

        /// <summary>The order's estimated cost (USD) at the request; null = none.</summary>
        public decimal? EstimateSnapshot { get; set; }

        public Guid? PreviousApprovalId { get; set; }
        public DateTimeOffset RequestedAt { get; set; }

        /// <summary>The end of the after-the-fact approval window (exempt states only).</summary>
        public DateTimeOffset? DueBy { get; set; }

        public Guid? DecidedBy { get; set; }
        public Guid? DecidedForUserId { get; set; }
        public DateTimeOffset? DecidedAt { get; set; }

        /// <summary>A value of the work order Decline reason list (declined only).</summary>
        public Guid? DeclineReasonId { get; set; }

        /// <summary>1 to 1000 characters.</summary>
        public string? Reason { get; set; }

        public DateTimeOffset? LapsedAt { get; set; }
        public DateTimeOffset? SupersededAt { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>The CHECK values of app.work_order_approval (M036).</summary>
    public static class WorkOrderApprovalValues
    {
        public const string Pending = "pending";
        public const string Approved = "approved";
        public const string Declined = "declined";
        public const string ExemptPending = "exempt_pending";
        public const string ExemptApproved = "exempt_approved";
        public const string ExemptLapsed = "exempt_lapsed";
        public const string Superseded = "superseded";

        /// <summary>The states of an open round (ux_work_order_approval_open: one per order).</summary>
        public static readonly IReadOnlyList<string> Open = [Pending, ExemptPending, ExemptLapsed];
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M036 tables (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelAssignmentApproval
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
            modelBuilder.Entity<WorkOrderAssignment>(e =>
            {
                Common(e, "work_order_assignment");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.WorkOrderId).HasColumnName("work_order_id").HasColumnType("uuid");
                e.Property(x => x.AssigneeUserId).HasColumnName("assignee_user_id").HasColumnType("uuid");
                e.Property(x => x.AssigneeTeamId).HasColumnName("assignee_team_id").HasColumnType("uuid");
                e.Property(x => x.State).HasColumnName("state").HasColumnType("text");
                e.Property(x => x.Origin).HasColumnName("origin").HasColumnType("text");
                e.Property(x => x.AssignedBy).HasColumnName("assigned_by").HasColumnType("uuid");
                e.Property(x => x.AssignedAt).HasColumnName("assigned_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.AssigneeInactiveAt).HasColumnName("assignee_inactive_at").HasColumnType("timestamptz");
                e.Property(x => x.ReleasedAt).HasColumnName("released_at").HasColumnType("timestamptz");
                e.Property(x => x.ReleasedBy).HasColumnName("released_by").HasColumnType("uuid");
                e.Property(x => x.SupersededAt).HasColumnName("superseded_at").HasColumnType("timestamptz");
                e.Property(x => x.SupersededBy).HasColumnName("superseded_by").HasColumnType("uuid");
                e.Property(x => x.WarningCodes).HasColumnName("warning_codes").HasColumnType("text[]");
                e.Property(x => x.WarningOverrideReason).HasColumnName("warning_override_reason").HasColumnType("text");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.WorkOrderId, x.State }).HasDatabaseName("ix_work_order_assignment_work_order_id");
                e.HasOne<WorkOrder>().WithMany().HasForeignKey(x => new { x.OrgId, x.WorkOrderId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.AssigneeUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<Team>().WithMany().HasForeignKey(x => new { x.OrgId, x.AssigneeTeamId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.AssignedBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.ReleasedBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.SupersededBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<WorkOrderApproval>(e =>
            {
                Common(e, "work_order_approval");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.WorkOrderId).HasColumnName("work_order_id").HasColumnType("uuid");
                e.Property(x => x.Round).HasColumnName("round").HasColumnType("integer");
                e.Property(x => x.State).HasColumnName("state").HasColumnType("text");
                e.Property(x => x.TypeRequired).HasColumnName("type_required").HasColumnType("boolean");
                e.Property(x => x.ThresholdSnapshot).HasColumnName("threshold_snapshot").HasColumnType("numeric(14,2)");
                e.Property(x => x.EstimateSnapshot).HasColumnName("estimate_snapshot").HasColumnType("numeric(14,2)");
                e.Property(x => x.PreviousApprovalId).HasColumnName("previous_approval_id").HasColumnType("uuid");
                e.Property(x => x.RequestedAt).HasColumnName("requested_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.DueBy).HasColumnName("due_by").HasColumnType("timestamptz");
                e.Property(x => x.DecidedBy).HasColumnName("decided_by").HasColumnType("uuid");
                e.Property(x => x.DecidedForUserId).HasColumnName("decided_for_user_id").HasColumnType("uuid");
                e.Property(x => x.DecidedAt).HasColumnName("decided_at").HasColumnType("timestamptz");
                e.Property(x => x.DeclineReasonId).HasColumnName("decline_reason_id").HasColumnType("uuid");
                e.Property(x => x.Reason).HasColumnName("reason").HasColumnType("text");
                e.Property(x => x.LapsedAt).HasColumnName("lapsed_at").HasColumnType("timestamptz");
                e.Property(x => x.SupersededAt).HasColumnName("superseded_at").HasColumnType("timestamptz");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.WorkOrderId, x.Round }).IsUnique().HasDatabaseName("uq_work_order_approval_round");
                e.HasOne<WorkOrder>().WithMany().HasForeignKey(x => new { x.OrgId, x.WorkOrderId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<WorkOrderApproval>().WithMany().HasForeignKey(x => new { x.OrgId, x.PreviousApprovalId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.DecidedBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.DecidedForUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<ConfigListValue>().WithMany().HasForeignKey(x => new { x.OrgId, x.DeclineReasonId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
