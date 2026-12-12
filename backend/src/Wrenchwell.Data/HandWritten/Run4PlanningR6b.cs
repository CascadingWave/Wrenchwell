using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// M054 (Run 4 R6b; Planning spec 7.8, forks K119 and K121) additions to app.work_order: the readiness override ("force
    /// ready"). The three columns are null or set together (<see cref="Run4PlanningR6bValues.ReadinessForcedShape"/>); a
    /// second force overwrites them. Clearing them on a reschedule and refusing a force over a not_ok permit are service
    /// rules. Sealed with the order once it is Closed (tg_work_order_closed_freeze compares the whole row).
    /// </summary>
    public partial class WorkOrder
    {
        /// <summary>When the order was forced ready (set with <see cref="ReadinessForcedBy"/> and <see cref="ReadinessForcedReason"/>).</summary>
        public DateTimeOffset? ReadinessForcedAt { get; set; }

        /// <summary>The user of the organization who forced the order ready (fk_work_order_readiness_forced_by).</summary>
        public Guid? ReadinessForcedBy { get; set; }

        /// <summary>Why the order was forced ready: 1 to 500 characters, not blank.</summary>
        public string? ReadinessForcedReason { get; set; }
    }

    /// <summary>
    /// M054 (Run 4 R6b; Planning spec 7.6, forks K119 and K126, ruling R-P4) addition to app.qualification: the person's
    /// primary craft. At most one primary qualification per person (<see cref="Run4PlanningR6bValues.QualificationPrimaryUnique"/>,
    /// 23505); moving the primary clears the old flag first. Independent of <see cref="Status"/>.
    /// </summary>
    public partial class Qualification
    {
        /// <summary>True for the person's primary craft (default false).</summary>
        public bool IsPrimary { get; set; }
    }

    /// <summary>The constraint and index names of M054.</summary>
    public static class Run4PlanningR6bValues
    {
        /// <summary>readiness_forced_at, readiness_forced_by and readiness_forced_reason null or set together (23514).</summary>
        public const string ReadinessForcedShape = "ck_work_order_readiness_forced";

        /// <summary>The forcing user is a user of the organization (23503).</summary>
        public const string ReadinessForcedByKey = "fk_work_order_readiness_forced_by";

        /// <summary>Longest readiness_forced_reason accepted by the column CHECK (characters).</summary>
        public const int ReadinessForcedReasonMax = 500;

        /// <summary>At most one primary qualification per person (23505).</summary>
        public const string QualificationPrimaryUnique = "ux_qualification_primary";
    }

    /// <summary>EF mapping of the M054 columns of app.work_order and app.qualification (hand-written).</summary>
    public static class HandWrittenModelRun4PlanningR6b
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<WorkOrder>(e =>
            {
                e.Property(x => x.ReadinessForcedAt).HasColumnName("readiness_forced_at").HasColumnType("timestamptz");
                e.Property(x => x.ReadinessForcedBy).HasColumnName("readiness_forced_by").HasColumnType("uuid");
                e.Property(x => x.ReadinessForcedReason).HasColumnName("readiness_forced_reason").HasColumnType("text");
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.ReadinessForcedBy })
                    .HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<Qualification>(e =>
            {
                e.Property(x => x.IsPrimary).HasColumnName("is_primary").HasColumnType("boolean");
                // a named index, so EF keeps it apart from the (org_id, user_id) index of the person foreign key
                e.HasIndex(x => new { x.OrgId, x.UserId }, Run4PlanningR6bValues.QualificationPrimaryUnique).IsUnique().HasFilter("is_primary");
            });
        }
    }
}
