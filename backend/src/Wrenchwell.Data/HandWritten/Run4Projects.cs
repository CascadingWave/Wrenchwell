using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.project (M056; Projects spec 5.1, D23, fork K147). <see cref="Code"/> (numbering sequence project, default "PRJ-" +
    /// 4 digits) is unique per organization and immutable (WW003); <see cref="Name"/> 3 to 120, unique among the organization's
    /// non-cancelled projects ignoring case (<see cref="Run4ProjectsValues.NameUnique"/>, 23505). <see cref="SiteIds"/> at least
    /// one, each a site of the organization, listed once (23503 <see cref="Run4ProjectsValues.SitesKey"/> / 23514
    /// <see cref="Run4ProjectsValues.SitesCheck"/>); a site leaves the list only while no member order sits at it
    /// (<see cref="Run4ProjectsValues.SitesMembers"/>, WW001). <see cref="State"/> draft | active | on_hold | closed | cancelled
    /// (tg_a_project_state, WW001; spec 6.1): inserted draft; draft to active or cancelled; active to on_hold, closed or
    /// cancelled; on_hold to active, closed or cancelled; closed and cancelled are terminal and content-frozen.
    /// <see cref="ActivatedAt"/> is written by the first activation only; <see cref="HoldReason"/> by a hold only (required while
    /// On hold, kept after a resume); <see cref="CancelReason"/> exactly when cancelled; <see cref="ClosedAt"/>,
    /// <see cref="ClosedBy"/> and <see cref="OpenOrdersAtClose"/> exactly when closed. Roll-ups and progress are never stored
    /// (D23). No DELETE grant (WW002); retained, never purged (record type project).
    /// </summary>
    public partial class Project : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Code { get; set; } = default!;
        public string Name { get; set; } = default!;
        public string? Description { get; set; }
        public Guid OwnerUserId { get; set; }
        public Guid[] SiteIds { get; set; } = [];
        public DateOnly? PlannedStart { get; set; }
        public DateOnly? PlannedEnd { get; set; }
        public decimal? PlannedBudgetCost { get; set; }
        public decimal? PlannedHours { get; set; }
        public string? BudgetRef { get; set; }
        public string State { get; set; } = Run4ProjectsValues.Draft;
        public string? HoldReason { get; set; }
        public string? CancelReason { get; set; }
        public DateTimeOffset? ActivatedAt { get; set; }
        public DateTimeOffset? ClosedAt { get; set; }
        public Guid? ClosedBy { get; set; }
        public int? OpenOrdersAtClose { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// M056 (Run 4 R8; Projects spec 5.2, K147) addition to app.work_order: the project the order belongs to (one project per
    /// order; fk_work_order_project_id, same organization). Mutable (membership: link, unlink, move = unlink then link) and
    /// guarded by tg_work_order_project (WW001, labelled): <see cref="Run4ProjectsValues.WorkOrderOrderState"/>,
    /// <see cref="Run4ProjectsValues.WorkOrderProjectState"/>, <see cref="Run4ProjectsValues.WorkOrderSite"/>,
    /// <see cref="Run4ProjectsValues.WorkOrderParent"/>. Sealed with the order once it is Closed or imported
    /// (tg_work_order_closed_freeze compares the whole row).
    /// </summary>
    public partial class WorkOrder
    {
        public Guid? ProjectId { get; set; }
    }

    /// <summary>The constraint names and values of M056.</summary>
    public static class Run4ProjectsValues
    {
        /// <summary>numbering_sequence.applies_to of the project code.</summary>
        public const string NumberingAppliesTo = "project";

        /// <summary>The retention record type of a project (retained, purge not supported).</summary>
        public const string RecordType = "project";

        public const string CodeUnique = "uq_project_code";
        public const string NameUnique = "ux_project_name_live";
        public const string SitesCheck = "ck_project_sites";
        public const string PlannedDates = "ck_project_planned_dates";

        /// <summary>The label of the "site of the project is not a site of the organization" error (23503, raised by tg_a_project_state).</summary>
        public const string SitesKey = "fk_project_site_ids";

        /// <summary>A removed site still has member orders (WW001; spec PJ2 / E17).</summary>
        public const string SitesMembers = "ck_project_sites_members";

        public const string WorkOrderProjectKey = "fk_work_order_project_id";

        /// <summary>The order is Closed, Cancelled, Declined or imported and cannot join or leave a project (WW001; spec 5.2, E7).</summary>
        public const string WorkOrderOrderState = "ck_work_order_project_order_state";

        /// <summary>The project takes no new member (not Draft or Active) or, on leaving, is Closed or Cancelled (WW001; MB1, MB2, E11).</summary>
        public const string WorkOrderProjectState = "ck_work_order_project_state";

        /// <summary>The order's site is not one of the project's sites (WW001; MB1, E6).</summary>
        public const string WorkOrderSite = "ck_work_order_project_site";

        /// <summary>The order's parent, or one of its follow-ups, is in a different project (WW001; K147, WOM-61-AC2; the service answers 422).</summary>
        public const string WorkOrderParent = "ck_work_order_project_parent";

        public const string Draft = "draft";
        public const string Active = "active";
        public const string OnHold = "on_hold";
        public const string Closed = "closed";
        public const string Cancelled = "cancelled";

        /// <summary>Every state the CHECK accepts.</summary>
        public static readonly string[] States = [Draft, Active, OnHold, Closed, Cancelled];

        public const int NameMin = 3;
        public const int NameMax = 120;
        public const int DescriptionMax = 2000;
        public const int BudgetRefMax = 60;
        public const int ReasonMax = 200;
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M056 project table and the work_order membership column (hand-written).</summary>
    public static class HandWrittenModelRun4Projects
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Project>(e =>
            {
                e.ToTable("project", "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(Project).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.Property(x => x.SiteIds).HasColumnType("uuid[]");
                e.Property(x => x.PlannedStart).HasColumnType("date");
                e.Property(x => x.PlannedEnd).HasColumnType("date");
                e.Property(x => x.PlannedBudgetCost).HasColumnType("numeric(14,2)");
                e.Property(x => x.PlannedHours).HasColumnType("numeric(10,2)");
                e.HasIndex(x => new { x.OrgId, x.Code }).IsUnique().HasDatabaseName(Run4ProjectsValues.CodeUnique);
                Fk(e, nameof(Project.OwnerUserId));
                Fk(e, nameof(Project.ClosedBy));
            });
            modelBuilder.Entity<WorkOrder>(e =>
            {
                e.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid");
                e.HasOne<Project>().WithMany().HasForeignKey(x => new { x.OrgId, x.ProjectId })
                    .HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }

        private static void Fk(EntityTypeBuilder<Project> e, string column) =>
            e.HasOne<AppUser>().WithMany().HasForeignKey("OrgId", column).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);
    }
}
