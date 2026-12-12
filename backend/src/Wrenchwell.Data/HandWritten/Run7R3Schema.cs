using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.import_batch.column_map (M079; ONB-R7-5, spec 3.1): the person's column mapping as JSON object text (jsonb)
    /// {"&lt;source header as written, trimmed&gt;": "&lt;template column name&gt;"}; null = no mapping. 1 to 100 pairs, keys and
    /// values strings of 1 to 100 characters (23514 <see cref="Run7OnboardingValues.ColumnMapShape"/>). Header names only, never
    /// cell values. Set in the upload INSERT and never changed afterwards (WW003, tg_import_batch_column_map_immutable): the one
    /// writer is the ImportService upload.
    /// </summary>
    public partial class ImportBatch
    {
        public string? ColumnMap { get; set; }
    }

    /// <summary>
    /// app.file_object.content_cleared_at (M082; Run 7 fix round 3 FR-R7-1): when the stored bytes were removed from the file
    /// store by the expired report export sweep; null = the content is in the store. The row, its metadata and its audit stay.
    /// Set once: once not null it never changes and never goes back to null
    /// (WW003 <see cref="Run7OnboardingValues.FileContentClearedOnce"/>).
    /// </summary>
    public partial class FileObject
    {
        public DateTimeOffset? ContentClearedAt { get; set; }

        /// <summary>
        /// app.file_object.content_removed_at (M083; Run 7 fix round 3 FR-R7-1 review item 4): when the stored bytes of a cleared
        /// file (<see cref="ContentClearedAt"/> set) were really removed from the file store; null = not yet removed or not
        /// cleared. Only with <see cref="ContentClearedAt"/> (23514 <see cref="Run7OnboardingValues.FileContentRemovedAfterCleared"/>).
        /// Set once: once not null it never changes and never goes back to null
        /// (WW003 <see cref="Run7OnboardingValues.FileContentRemovedOnce"/>). Pending rows: ix_file_object_content_to_remove.
        /// </summary>
        public DateTimeOffset? ContentRemovedAt { get; set; }
    }

    /// <summary>
    /// app.report_export_request (M080; ONB-R7-8, spec 3.5 and 4.4; retained, never deleted: WW002). One queued export of a
    /// catalog report (<see cref="ReportKind"/> catalog, <see cref="ReportCode"/>) or a saved report (saved,
    /// <see cref="SavedReportId"/>), exactly the reference of its kind (23514 <see cref="Run7OnboardingValues.ExportSource"/>).
    /// <see cref="RequestedBy"/> is the only person who may view, download or cancel it. <see cref="BackgroundJobId"/> is the
    /// background_job_record (job_kind report_export) queued with it, one request per job
    /// (23505 <see cref="Run7OnboardingValues.ExportJobUnique"/>). <see cref="Filter"/> is JSON object text (jsonb, the compiled
    /// filter summary, never rows, at most 16 384 bytes). <see cref="Status"/>: queued &gt; running | cancelled | failed;
    /// running &gt; ready | failed; ready &gt; expired; failed, cancelled and expired are final
    /// (WW001 <see cref="Run7OnboardingValues.ExportTransition"/> / <see cref="Run7OnboardingValues.ExportFinal"/>).
    /// <see cref="FailureCode"/> exactly for failed; <see cref="FileId"/> required for ready and absent for queued, running,
    /// failed and cancelled; <see cref="ExpiresAt"/> required for ready and expired. The requester, kind, report, filter, spec
    /// snapshot (M081), job, created_at and created_by are immutable (WW003).
    /// </summary>
    public partial class ReportExportRequest : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RequestedBy { get; set; }
        public string ReportKind { get; set; } = default!;
        public string? ReportCode { get; set; }
        public Guid? SavedReportId { get; set; }

        /// <summary>JSON object text (jsonb): the compiled filter summary values, never rows.</summary>
        public string Filter { get; set; } = "{}";

        /// <summary>
        /// JSON object text (jsonb, M081): the saved report spec as it stood when the export was queued; null for a catalog
        /// report. At most 40 960 bytes as jsonb text (23514 <see cref="Run7OnboardingValues.ExportSpecSize"/>). Immutable (WW003).
        /// </summary>
        public string? SpecSnapshot { get; set; }

        public string Status { get; set; } = Run7OnboardingValues.ExportQueued;
        public int? RowCount { get; set; }
        public Guid BackgroundJobId { get; set; }
        public string? FailureCode { get; set; }
        public Guid? FileId { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Run 7 R3 schema values (M079, M080): the CHECK value lists and constraint names. The same class (partial) carries the R3
    /// labels and first-steps values in HandWritten/Run7Onboarding.cs, so there is one Run7OnboardingValues.
    /// </summary>
    public static partial class Run7OnboardingValues
    {
        // M079: import_batch.column_map
        public const string ColumnMapShape = "ck_import_batch_column_map";

        // M080: report_export_request
        public const string ExportKindCatalog = "catalog";
        public const string ExportKindSaved = "saved";
        public static readonly IReadOnlyList<string> ExportKinds = [ExportKindCatalog, ExportKindSaved];

        public const string ExportQueued = "queued";
        public const string ExportRunning = "running";
        public const string ExportReady = "ready";
        public const string ExportFailed = "failed";
        public const string ExportCancelled = "cancelled";
        public const string ExportExpired = "expired";
        public static readonly IReadOnlyList<string> ExportStatuses = [ExportQueued, ExportRunning, ExportReady, ExportFailed, ExportCancelled, ExportExpired];

        /// <summary>The background_job_record.job_kind of a queued report export (job_kind has no CHECK, M007).</summary>
        public const string ExportJobKind = "report_export";

        /// <summary>The retention record type of a queued export (system-seed.json record_types; rule reporting.export export_retention_days).</summary>
        public const string ExportRecordType = "report_export";

        public const int ExportFilterMaxBytes = 16384;

        public const string ExportSource = "ck_report_export_request_source";
        public const string ExportFilterSize = "ck_report_export_request_filter_size";

        // M081: report_export_request.spec_snapshot
        public const int ExportSpecSnapshotMaxBytes = 40960;
        public const string ExportSpecSize = "ck_report_export_request_spec_size";
        public const string ExportFailure = "ck_report_export_request_failure";
        public const string ExportFile = "ck_report_export_request_file";
        public const string ExportExpires = "ck_report_export_request_expires";
        public const string ExportJobUnique = "ux_report_export_request_job";
        public const string ExportTransition = "ck_report_export_request_transition";
        public const string ExportFinal = "ck_report_export_request_final";

        // M082 (fix round 3 FR-R7-1): file_object.content_cleared_at is set once (WW003)
        public const string FileContentClearedOnce = "ck_file_object_content_cleared_once";

        // M083 (fix round 3 FR-R7-1 review item 4): file_object.content_removed_at is set once (WW003) and only with content_cleared_at (23514)
        public const string FileContentRemovedOnce = "ck_file_object_content_removed_once";
        public const string FileContentRemovedAfterCleared = "ck_file_object_content_removed_after_cleared";
        public const string FileContentToRemoveIndex = "ix_file_object_content_to_remove";
    }

    /// <summary>Run 7 R3: mapping of the M079 column and the M080 table; fix round 3: the M082 and M083 columns (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelRun7Onboarding
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ImportBatch>().Property(x => x.ColumnMap).HasColumnName("column_map").HasColumnType("jsonb");
            modelBuilder.Entity<FileObject>().Property(x => x.ContentClearedAt).HasColumnName("content_cleared_at").HasColumnType("timestamptz"); // M082
            modelBuilder.Entity<FileObject>().Property(x => x.ContentRemovedAt).HasColumnName("content_removed_at").HasColumnType("timestamptz"); // M083
            modelBuilder.Entity<ReportExportRequest>(e =>
            {
                e.ToTable("report_export_request", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.RequestedBy).HasColumnName("requested_by").HasColumnType("uuid");
                e.Property(x => x.ReportKind).HasColumnName("report_kind").HasColumnType("text");
                e.Property(x => x.ReportCode).HasColumnName("report_code").HasColumnType("text");
                e.Property(x => x.SavedReportId).HasColumnName("saved_report_id").HasColumnType("uuid");
                e.Property(x => x.Filter).HasColumnName("filter").HasColumnType("jsonb");
                e.Property(x => x.SpecSnapshot).HasColumnName("spec_snapshot").HasColumnType("jsonb");
                e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
                e.Property(x => x.RowCount).HasColumnName("row_count").HasColumnType("integer");
                e.Property(x => x.BackgroundJobId).HasColumnName("background_job_id").HasColumnType("uuid");
                e.Property(x => x.FailureCode).HasColumnName("failure_code").HasColumnType("text");
                e.Property(x => x.FileId).HasColumnName("file_id").HasColumnType("uuid");
                e.Property(x => x.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamptz");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
                e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.BackgroundJobId }).IsUnique().HasDatabaseName(Run7OnboardingValues.ExportJobUnique);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.RequestedBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<SavedReport>().WithMany().HasForeignKey(x => new { x.OrgId, x.SavedReportId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<BackgroundJobRecord>().WithMany().HasForeignKey(x => new { x.OrgId, x.BackgroundJobId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<FileObject>().WithMany().HasForeignKey(x => new { x.OrgId, x.FileId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
