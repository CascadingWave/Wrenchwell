using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>M261 (Run 13b R3, HCF-44, SA-10): a number reading outside its limit (the licensee limit set by limit_key, or the step's own
    /// min and max) needs a note before it is stored. False by default (the built behaviour). A number step only
    /// (ck_checklist_template_step_note_required, 23514); frozen with a published version (WW001) like every step column.</summary>
    public partial class ChecklistTemplateStep
    {
        public bool NoteRequiredOnRange { get; set; }
    }

    /// <summary>M262 (Run 13b R3, HCF-46): a category that safety flags its requests (<see cref="SetsSafetyFlag"/>, ORed into the request's
    /// flag) and raises their urgency to at least <see cref="UrgencyFloor"/> (low, normal or urgent; never lowers it;
    /// ck_request_category_urgency_floor, 23514). <see cref="PackItemCode"/> is the request_categories item a switched-on pack provisioned
    /// the category from (1 to 120 characters; null for a licensee category), unique per organization when set
    /// (ux_request_category_pack_item, 23505), written at insert only.</summary>
    public partial class RequestCategory
    {
        public bool SetsSafetyFlag { get; set; }

        public string? UrgencyFloor { get; set; }

        public string? PackItemCode { get; set; }
    }

    internal static class HandWrittenModelRun13bHealthcareR3
    {
        /// <summary>The partial unique index of M262 on (org_id, pack_item_code).</summary>
        public const string RequestCategoryPackItemUnique = "ux_request_category_pack_item";

        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ChecklistTemplateStep>(e => e.Property(x => x.NoteRequiredOnRange).HasColumnName("note_required_on_range").HasColumnType("boolean"));
            modelBuilder.Entity<RequestCategory>(e =>
            {
                e.Property(x => x.SetsSafetyFlag).HasColumnName("sets_safety_flag").HasColumnType("boolean");
                e.Property(x => x.UrgencyFloor).HasColumnName("urgency_floor").HasColumnType("text");
                e.Property(x => x.PackItemCode).HasColumnName("pack_item_code").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.PackItemCode }).IsUnique().HasDatabaseName(RequestCategoryPackItemUnique).HasFilter("pack_item_code IS NOT NULL");
            });
        }
    }
}
