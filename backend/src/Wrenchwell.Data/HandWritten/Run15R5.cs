using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>M272 (Run 15 R5, FDA-07, FDA-11): a skip of this step notifies the step's notify roles once (false by default, the built
    /// behaviour). Written by the pack checklist provisioner from the step content key notify_on_skip or by the licensee on a draft;
    /// frozen with a published version (WW001) like every step column.</summary>
    public partial class ChecklistTemplateStep
    {
        public bool NotifyOnSkip { get; set; }
    }

    /// <summary>M272 (Run 15 R5): notify_on_skip copied from the template step at materialization (snapshot; immutable through
    /// tg_immutable_keys, WW001 on any change).</summary>
    public partial class WorkOrderStep
    {
        public bool NotifyOnSkip { get; set; }
    }

    /// <summary>M273 (Run 15 R5, FDA-10): <see cref="NoticeTypeCode"/> is the notification type a stored warning of this check is sent as
    /// (null = no notice; ck_part_flag_check_notice_type_code, 23514); <see cref="PackItemCode"/> is the part_checks item a switched-on pack
    /// provisioned the check from (1 to 120 characters, null for a licensee check; ck_part_flag_check_pack_item_code, 23514), unique per
    /// organization and pack when set (ux_part_flag_check_pack_item, 23505), written at insert only.</summary>
    public partial class PartFlagCheck
    {
        public string? NoticeTypeCode { get; set; }

        public string? PackItemCode { get; set; }
    }

    /// <summary>Names of M272 and M273 the services read.</summary>
    public static class Run15R5Values
    {
        /// <summary>The partial unique index of M273 on (org_id, pack_code, pack_item_code).</summary>
        public const string PartFlagCheckPackItemUnique = "ux_part_flag_check_pack_item";

        public const string PartFlagCheckNoticeTypeCheck = "ck_part_flag_check_notice_type_code";

        public const string PartFlagCheckPackItemCheck = "ck_part_flag_check_pack_item_code";
    }

    internal static class HandWrittenModelRun15R5
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ChecklistTemplateStep>(e => e.Property(x => x.NotifyOnSkip).HasColumnName("notify_on_skip").HasColumnType("boolean"));
            modelBuilder.Entity<WorkOrderStep>(e => e.Property(x => x.NotifyOnSkip).HasColumnName("notify_on_skip").HasColumnType("boolean"));
            // the Run 9 R6 table mapping maps every PartFlagCheck property by its snake_case name; types and the index are stated here
            modelBuilder.Entity<PartFlagCheck>(e =>
            {
                e.Property(x => x.NoticeTypeCode).HasColumnName("notice_type_code").HasColumnType("text");
                e.Property(x => x.PackItemCode).HasColumnName("pack_item_code").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.PackCode, x.PackItemCode }).IsUnique().HasDatabaseName(Run15R5Values.PartFlagCheckPackItemUnique).HasFilter("pack_item_code IS NOT NULL");
            });
        }
    }
}
