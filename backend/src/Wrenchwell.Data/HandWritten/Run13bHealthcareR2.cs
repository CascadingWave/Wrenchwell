using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>M257 (Run 13b R2, HCF-20, HCF-21; HR6, HR9): a clock template version that breaches strictly after its due (now &gt; due; the
    /// others keep now &gt;= due), and the pack setting keys its warning leads and its warning and escalation recipients are read from (null: the
    /// version's own columns and the area's holders, as before). Frozen with the version.</summary>
    public partial class ClockTemplateVersion
    {
        public bool BreachStrict { get; set; }

        public string? WarnLeadSetting { get; set; }

        public string? RecipientSetting { get; set; }

        public string? EscalationRecipientSetting { get; set; }
    }

    /// <summary>M259 (Run 13b R2, HCF-23): the area a fire watch entry covers (free text, at most 120); written at insert, never changed (append-only table).</summary>
    public partial class RecordTimedEntry
    {
        public string? Area { get; set; }
    }

    internal static class HandWrittenModelRun13bHealthcareR2
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ClockTemplateVersion>(e =>
            {
                e.Property(x => x.BreachStrict).HasColumnName("breach_strict").HasColumnType("boolean");
                e.Property(x => x.WarnLeadSetting).HasColumnName("warn_lead_setting").HasColumnType("text");
                e.Property(x => x.RecipientSetting).HasColumnName("recipient_setting").HasColumnType("text");
                e.Property(x => x.EscalationRecipientSetting).HasColumnName("escalation_recipient_setting").HasColumnType("text");
            });
            modelBuilder.Entity<RecordTimedEntry>(e => e.Property(x => x.Area).HasColumnName("area").HasColumnType("text"));
        }
    }
}
