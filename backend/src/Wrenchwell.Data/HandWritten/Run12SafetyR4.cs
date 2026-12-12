namespace Wrenchwell.Data.Entities
{
    /// <summary>M124 (S38, SAF-36): the evaluation cap of a type (pack data with its source); M125: the expiry reminder lead of the type (pack data).</summary>
    public partial class QualificationType
    {
        public int? MaxValidityMonths { get; set; }

        public string? MaxValidityCitation { get; set; }

        public int? ExpiryWarnLeadDays { get; set; }
    }

    /// <summary>M124 (SAF-36): the date of the evaluation the cap counts from.</summary>
    public partial class Qualification
    {
        public DateOnly? EvaluatedOn { get; set; }
    }

    /// <summary>M124 (SAF-59, SAF-60): the inspection tier of a template (initial, frequent, periodic).</summary>
    public partial class ChecklistTemplate
    {
        public string? InspectionTier { get; set; }
    }

    /// <summary>M124 (SAF-60): the site-local date the asset became idle (a move to standby or mothballed only).</summary>
    public partial class AssetStatusEvent
    {
        public DateOnly? IdleSince { get; set; }
    }

    /// <summary>M127 (fixitems_r4 6): the code of the pack asset class item this class was materialized from (the stable link; null for a licensee class).</summary>
    public partial class AssetClass
    {
        public string? PackItemCode { get; set; }
    }

    /// <summary>M127 (fixitems_r4 4): the code of the pack checklist template item this template was materialized from (null for a licensee template).</summary>
    public partial class ChecklistTemplate
    {
        public string? PackItemCode { get; set; }
    }

    /// <summary>M128 (fixitems_r4b cluster-F 3, F888): the stable code of the pack step this template step was materialized from (null for a licensee step).</summary>
    public partial class ChecklistTemplateStep
    {
        public string? PackStepCode { get; set; }
    }

    /// <summary>M128 (F888): the pack step code copied from the template step at materialization (snapshot, immutable).</summary>
    public partial class WorkOrderStep
    {
        public string? PackStepCode { get; set; }
    }

    /// <summary>M124 (SAF-05): the inspection basis of the PM and its note (operating experience).</summary>
    public partial class PmSchedule
    {
        public string? BasisKind { get; set; }

        public string? BasisNote { get; set; }
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 12 R4: the M124, M125, M127 and M128 columns on existing entities (generated entities map columns explicitly, so the new ones are named here).</summary>
    internal static class HandWrittenModelRun12SafetyR4
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<QualificationType>(e =>
            {
                e.Property(x => x.MaxValidityMonths).HasColumnName("max_validity_months").HasColumnType("integer");
                e.Property(x => x.MaxValidityCitation).HasColumnName("max_validity_citation").HasColumnType("text");
                e.Property(x => x.ExpiryWarnLeadDays).HasColumnName("expiry_warn_lead_days").HasColumnType("integer");
            });
            modelBuilder.Entity<Qualification>(e => e.Property(x => x.EvaluatedOn).HasColumnName("evaluated_on").HasColumnType("date"));
            modelBuilder.Entity<ChecklistTemplate>(e =>
            {
                e.Property(x => x.InspectionTier).HasColumnName("inspection_tier").HasColumnType("text");
                e.Property(x => x.PackItemCode).HasColumnName("pack_item_code").HasColumnType("text"); // M127
            });
            modelBuilder.Entity<AssetClass>(e => e.Property(x => x.PackItemCode).HasColumnName("pack_item_code").HasColumnType("text")); // M127
            modelBuilder.Entity<AssetStatusEvent>(e => e.Property(x => x.IdleSince).HasColumnName("idle_since").HasColumnType("date"));
            modelBuilder.Entity<ChecklistTemplateStep>(e => e.Property(x => x.PackStepCode).HasColumnName("pack_step_code").HasColumnType("text")); // M128
            modelBuilder.Entity<WorkOrderStep>(e => e.Property(x => x.PackStepCode).HasColumnName("pack_step_code").HasColumnType("text")); // M128
            modelBuilder.Entity<PmSchedule>(e =>
            {
                e.Property(x => x.BasisKind).HasColumnName("basis_kind").HasColumnType("text");
                e.Property(x => x.BasisNote).HasColumnName("basis_note").HasColumnType("text");
            });
        }
    }
}
