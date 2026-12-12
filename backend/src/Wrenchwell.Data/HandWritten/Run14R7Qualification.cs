using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>M252 (FX14-5, K12, F505): true for a requirement row the pack provisioner inserted; immutable once written (WW003). The F505 rule
    /// (a pack requirement blocks only when checked at signing alone) and the QualificationRequirementRepair job read it.</summary>
    public partial class QualificationRequirement
    {
        public bool PackProvisioned { get; set; }
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Run 14 R7 (H31): the model of M252 (qualification_requirement.pack_provisioned).</summary>
    internal static class HandWrittenModelRun14R7Qualification
    {
        public static void Configure(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<QualificationRequirement>(e => e.Property(x => x.PackProvisioned).HasColumnName("pack_provisioned").HasColumnType("boolean")); // the CLR default false is the database default
    }
}
