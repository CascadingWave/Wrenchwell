namespace Wrenchwell.Data.Entities
{
    /// <summary>M130 (SAF-65 AC3, AC5): the detail reads of a record of this type by anyone but its creator are audited (records.packrecord.viewed).</summary>
    public partial class RecordType
    {
        public bool AuditReads { get; set; }
    }

    /// <summary>
    /// M130 (F907, F538): a visible_only rule may name a role template (every role instantiated from it, app.role.template_code) instead of one
    /// role (write-once); owner_visible lets the creator of a record read, list and search their own records of the type.
    /// </summary>
    public partial class VisibilityRule
    {
        public string? RoleTemplateCode { get; set; }

        public bool OwnerVisible { get; set; }
    }

    /// <summary>M130 (F908, S33): the stable code of a list a pack ships (unique per organization when set; write-once).</summary>
    public partial class ConfigList
    {
        public string? Code { get; set; }
    }

    /// <summary>M130 (SAF-67, F530): the incident a person converted the request to (status converted_to_incident).</summary>
    public partial class WorkRequest
    {
        public Guid? ConvertedPackRecordId { get; set; }
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 12 R6 part B: the M130 columns on existing entities (generated and hand-written entities map columns explicitly, so the new ones are named here).</summary>
    internal static class HandWrittenModelRun12SafetyR6b
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<RecordType>(e => e.Property(x => x.AuditReads).HasColumnName("audit_reads").HasColumnType("boolean"));
            modelBuilder.Entity<VisibilityRule>(e =>
            {
                e.Property(x => x.RoleTemplateCode).HasColumnName("role_template_code").HasColumnType("text");
                e.Property(x => x.OwnerVisible).HasColumnName("owner_visible").HasColumnType("boolean");
            });
            modelBuilder.Entity<ConfigList>(e => e.Property(x => x.Code).HasColumnName("code").HasColumnType("text"));
            modelBuilder.Entity<WorkRequest>(e => e.Property(x => x.ConvertedPackRecordId).HasColumnName("converted_pack_record_id").HasColumnType("uuid"));
        }
    }
}
