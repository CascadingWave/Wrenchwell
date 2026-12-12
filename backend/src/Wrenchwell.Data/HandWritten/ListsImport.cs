using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// M043 (Run 3 R7a) additions to app.work_order: the broke-into-schedule override (F128, WOM-07 AC4) and the historical
    /// import's duplicate key (F130, WOM-44; Functional Spec Work Orders v1 section 7.11).
    /// </summary>
    public partial class WorkOrder
    {
        /// <summary>Why <see cref="BrokeIntoSchedule"/> was overridden (1 to 1000 characters). Set together with
        /// <see cref="BrokeInOverriddenBy"/> and <see cref="BrokeInOverriddenAt"/> (ck_work_order_broke_in_override); an
        /// override always leaves a value in <see cref="BrokeIntoSchedule"/> (true or false, never "Not evaluated").
        /// Sealed with the order once it is Closed.</summary>
        public string? BrokeInOverrideReason { get; set; }

        /// <summary>The user of the organization who overrode <see cref="BrokeIntoSchedule"/>.</summary>
        public Guid? BrokeInOverriddenBy { get; set; }

        public DateTimeOffset? BrokeInOverriddenAt { get; set; }

        /// <summary>The historical import's duplicate key: 1 to 100 characters without leading or trailing blanks, only on an
        /// imported order (ck_work_order_legacy_number), unique per organization where set (ux_work_order_legacy_number;
        /// 23505 on a duplicate).</summary>
        public string? LegacyNumber { get; set; }
    }

    /// <summary>M043 constraint and index names the services map (Run 3 R7a).</summary>
    public static class ListsImportValues
    {
        public const string LegacyNumberUnique = "ux_work_order_legacy_number";
        public const string ImportedShape = "ck_work_order_imported";
        public const string BrokeInOverrideShape = "ck_work_order_broke_in_override";
    }

    /// <summary>EF mapping of the M043 columns of app.work_order.</summary>
    public static class HandWrittenModelListsImport
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<WorkOrder>(e =>
            {
                e.Property(x => x.BrokeInOverrideReason).HasColumnName("broke_in_override_reason").HasColumnType("text");
                e.Property(x => x.BrokeInOverriddenBy).HasColumnName("broke_in_overridden_by").HasColumnType("uuid");
                e.Property(x => x.BrokeInOverriddenAt).HasColumnName("broke_in_overridden_at").HasColumnType("timestamptz");
                e.Property(x => x.LegacyNumber).HasColumnName("legacy_number").HasColumnType("text");
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.BrokeInOverriddenBy })
                    .HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
