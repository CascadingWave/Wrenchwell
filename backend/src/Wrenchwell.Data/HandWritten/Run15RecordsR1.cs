namespace Wrenchwell.Data.Entities
{
    /// <summary>M264 (Run 15 R1; REC-02, REC-05, REC-08): the pack content version in force for the signer's organization and the meaning
    /// label as shown to the signer. Written at insert only (the table is frozen, M089 tg_a_record_signature_frozen); null on rows signed
    /// before M264 (never backfilled). The label is 1 to 200 characters after trimming when set (ck_record_signature_meaning_label).</summary>
    public partial class RecordSignature
    {
        /// <summary>FK platform.pack_content_version (id); derived from the caller organization's own switch pin, never from input.</summary>
        public Guid? ContentVersionId { get; set; }

        public string? MeaningLabel { get; set; }
    }

    /// <summary>M264 (Run 15 R1; REC-02): the pack content version in force when the work-order signature was made; written at insert only
    /// (M044 tg_signature_frozen refuses an update of every column outside the SG2 supersede set). Null on rows signed before M264.</summary>
    public partial class Signature
    {
        /// <summary>FK platform.pack_content_version (id).</summary>
        public Guid? ContentVersionId { get; set; }
    }

    /// <summary>
    /// app.signature_verification_run (M265; REC-12, PD17): one bulk verify of both signature stores of one organization. Never updated or
    /// deleted (WW001). Ids, codes and counts only. Retention: record type signature_verification_run, kept with the audit trail (purge false).
    /// </summary>
    public class SignatureVerificationRun : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        public DateTimeOffset StartedAt { get; set; }

        /// <summary>Not before <see cref="StartedAt"/>.</summary>
        public DateTimeOffset FinishedAt { get; set; }

        /// <summary><see cref="Run15RecordsR1Values.Triggers"/>.</summary>
        public string Trigger { get; set; } = default!;

        public int CheckedCount { get; set; }

        /// <summary>Verified and mismatched rows are disjoint subsets of the checked rows.</summary>
        public int VerifiedCount { get; set; }

        /// <summary>jsonb object: counts by result and by store.</summary>
        public string Counts { get; set; } = "{}";

        /// <summary>jsonb object: counts by hash_alg identifier.</summary>
        public string HashAlgCounts { get; set; } = "{}";

        public int MismatchCount { get; set; }

        /// <summary>jsonb object {store, kind, signature_id, record_id, signer_user_id, signed_at, result}; present exactly when <see cref="MismatchCount"/> &gt; 0.</summary>
        public string? FirstMismatch { get; set; }

        /// <summary>jsonb array of at most 50 objects of the <see cref="FirstMismatch"/> shape, never more than <see cref="MismatchCount"/>.</summary>
        public string Mismatches { get; set; } = "[]";

        /// <summary>The person on a manual run (required then); null for the system job.</summary>
        public Guid? RunBy { get; set; }

        /// <summary>An audit_event actor kind (user, service_account, system_job, operator, ai).</summary>
        public string ActorKind { get; set; } = default!;

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>Values of M264 and M265 the services read.</summary>
    public static class Run15RecordsR1Values
    {
        public const string TriggerJob = "job";
        public const string TriggerManual = "manual";
        public const string TriggerRestore = "restore";
        public const string TriggerSelfCheck = "self_check";
        public static readonly IReadOnlyList<string> Triggers = [TriggerJob, TriggerManual, TriggerRestore, TriggerSelfCheck];

        /// <summary>The most mismatch items one run row stores (ck on mismatches).</summary>
        public const int MaxStoredMismatches = 50;

        /// <summary>The meaning label bounds of app.record_signature (after trimming).</summary>
        public const int MeaningLabelMax = 200;

        public const string RecordType = "signature_verification_run";
        public const string VerifiedAllEvent = "records.signature.verifiedall";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 15 R1: the M264 signature columns and the M265 table (hand-written). Every property maps to the snake_case column of
    /// the same name.</summary>
    internal static class HandWrittenModelRun15RecordsR1
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        public static void Configure(ModelBuilder modelBuilder)
        {
            // M264
            modelBuilder.Entity<RecordSignature>(e =>
            {
                e.Property(x => x.ContentVersionId).HasColumnName("content_version_id").HasColumnType("uuid");
                e.Property(x => x.MeaningLabel).HasColumnName("meaning_label").HasColumnType("text");
                e.HasOne<PackContentVersion>().WithMany().HasForeignKey(x => x.ContentVersionId).HasPrincipalKey(x => x.Id).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<Signature>(e =>
            {
                e.Property(x => x.ContentVersionId).HasColumnName("content_version_id").HasColumnType("uuid");
                e.HasOne<PackContentVersion>().WithMany().HasForeignKey(x => x.ContentVersionId).HasPrincipalKey(x => x.Id).OnDelete(DeleteBehavior.NoAction);
            });

            // M265
            modelBuilder.Entity<SignatureVerificationRun>(e =>
            {
                e.ToTable("signature_verification_run", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                foreach (var p in typeof(SignatureVerificationRun).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.StartedAt).HasColumnType("timestamptz");
                e.Property(x => x.FinishedAt).HasColumnType("timestamptz");
                e.Property(x => x.Counts).HasColumnType("jsonb");
                e.Property(x => x.HashAlgCounts).HasColumnType("jsonb");
                e.Property(x => x.FirstMismatch).HasColumnType("jsonb");
                e.Property(x => x.Mismatches).HasColumnType("jsonb");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.FinishedAt }).HasDatabaseName("ix_signature_verification_run_finished_at");
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.RunBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
