namespace Wrenchwell.Data.Entities
{
    /// <summary>M129 (SAF-64): the revision label and the date received of a safety data sheet.</summary>
    public partial class PartAttachment
    {
        public string? RevisionLabel { get; set; }

        public DateOnly? ReceivedOn { get; set; }
    }

    /// <summary>M129 (SAF-64 AC3): the location nodes where the chemical is used (same organization, checked by the service).</summary>
    public partial class Part
    {
        public Guid[] SdsUseAreaIds { get; set; } = [];
    }

    /// <summary>M129 (SAF-62 AC3, F914; SAF-07 AC3): the person's trigger code of a pack review task (write-once; its reason is the M118 trigger_reason).</summary>
    public partial class ReviewTask
    {
        public string? TriggerCode { get; set; }
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 12 R6: the M129 columns on existing entities (generated entities map columns explicitly, so the new ones are named here).</summary>
    internal static class HandWrittenModelRun12SafetyR6
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<PartAttachment>(e =>
            {
                e.Property(x => x.RevisionLabel).HasColumnName("revision_label").HasColumnType("text");
                e.Property(x => x.ReceivedOn).HasColumnName("received_on").HasColumnType("date");
            });
            modelBuilder.Entity<Part>(e => e.Property(x => x.SdsUseAreaIds).HasColumnName("sds_use_area_ids").HasColumnType("uuid[]"));
            modelBuilder.Entity<ReviewTask>(e => e.Property(x => x.TriggerCode).HasColumnName("trigger_code").HasColumnType("text"));
        }
    }
}
