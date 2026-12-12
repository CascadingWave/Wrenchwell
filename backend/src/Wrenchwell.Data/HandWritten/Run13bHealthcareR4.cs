using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>M263 (Run 13b R4, HCF-40, F1516): the job's progress while it builds (a JSON object written by the job and read by the
    /// export and packet status reads); null when the job reports none. A JSON object when set (ck_background_job_record_progress,
    /// 23514). Updatable through the build: tg_immutable_keys on the table guards id and org_id only.</summary>
    public partial class BackgroundJobRecord
    {
        public string? Progress { get; set; }
    }

    internal static class HandWrittenModelRun13bHealthcareR4
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<BackgroundJobRecord>(e => e.Property(x => x.Progress).HasColumnName("progress").HasColumnType("jsonb"));
        }
    }
}
