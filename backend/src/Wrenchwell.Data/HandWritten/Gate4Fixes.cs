using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// M057 (Run 4 Gate 4, G4-A1) addition to app.pm_schedule: every person who changed a protected attribute of the PM while it was a
    /// Draft. A regulated Draft is activated only by an approver who is neither its author nor one of them (pm_separation_of_duties).
    /// No null element (ck_pm_schedule_protected_editors); append-only (tg_pm_schedule_protected_editors, WW001).
    /// </summary>
    public partial class PmSchedule
    {
        public Guid[] ProtectedEditors { get; set; } = [];
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M057 columns (Run 4 Gate 4 fixes; hand-written).</summary>
    public static class HandWrittenModelGate4Fixes
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<PmSchedule>(e => e.Property(x => x.ProtectedEditors).HasColumnName("protected_editors").HasColumnType("uuid[]"));
        }
    }
}
