using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>app.mobile_sync_state (M201, MR8-12): the opaque download cursor per device and collection (D8).</summary>
    public partial class MobileSyncState : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid DeviceId { get; set; }
        public string Collection { get; set; } = default!;
        public string? Cursor { get; set; }
        public DateTimeOffset? LastSuccessAt { get; set; }
        public int? LastRowCount { get; set; }
        public int? HorizonDaysApplied { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.mobile_sync_run (M201, MR8-12; APPEND-ONLY, D34): one row per finished sync report, counts only, never
    /// content. The app role holds INSERT and SELECT only; rows leave through app.purge_mobile_sync_runs (D35).
    /// </summary>
    public partial class MobileSyncRun : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid DeviceId { get; set; }
        public Guid UserId { get; set; }
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
        public int AppliedCount { get; set; }
        public int ConflictCount { get; set; }
        public int RejectedCount { get; set; }
        public int QuarantinedCount { get; set; }
        public int WithdrawnCount { get; set; }
        public int UnsyncedAfter { get; set; }
        public string? AppVersion { get; set; }

        /// <summary>completed | partial | failed.</summary>
        public string Result { get; set; } = default!;
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.sync_quarantine_item (M201, MR8-15, D13): the held envelope of an operation from a deactivated user,
    /// revoked device or lost authority. RETAINED: held items are accepted or rejected with a reason, never purged;
    /// the item's author may not decide it (service rule).
    /// </summary>
    public partial class SyncQuarantineItem : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid DeviceId { get; set; }
        public Guid UserId { get; set; }
        public string ClientOperationId { get; set; } = default!;

        /// <summary>time_entry | step_result | reading | note | photo | safety_ack | signature | closeout | transition | stock_issue | other.</summary>
        public string OpKind { get; set; } = default!;
        public string Method { get; set; } = default!;
        public string Path { get; set; } = default!;

        /// <summary>The replayable body (jsonb, capped 256 KB by CHECK; file bytes are never accepted at intake, R8-17).</summary>
        public string? Body { get; set; }
        public DateTimeOffset? OccurredAt { get; set; }
        public DateTimeOffset? ClientTime { get; set; }

        /// <summary>user_deactivated | device_revoked | forbidden | out_of_scope | auth_lost.</summary>
        public string ReasonCode { get; set; } = default!;

        /// <summary>held | accepted | rejected.</summary>
        public string Status { get; set; } = "held";
        public Guid? DecidedBy { get; set; }
        public DateTimeOffset? DecidedAt { get; set; }
        public string? DecisionReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.sync_conflict (M201, MOB-09-R8, D11): device value versus server value, resolved by a planner. RETAINED.</summary>
    public partial class SyncConflict : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string RecordType { get; set; } = default!;
        public Guid RecordId { get; set; }
        public string Field { get; set; } = default!;
        public string? DeviceValue { get; set; }
        public string? ServerValue { get; set; }
        public Guid RaisedByUserId { get; set; }
        public Guid DeviceId { get; set; }

        /// <summary>open | resolved_server | resolved_device | resolved_merged.</summary>
        public string Status { get; set; } = "open";
        public Guid? ResolvedBy { get; set; }
        public DateTimeOffset? ResolvedAt { get; set; }
        public string? ResolutionReason { get; set; }

        /// <summary>M207 (Run 8 W4a, K8-96): the technician's Keep mine reason, set once at raise.</summary>
        public string? DeviceReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.offline_document_mark (M202, MR8-14): marks an asset document OR a part attachment (exactly one) for
    /// offline download. RETAINED: retired, never deleted; one live mark per target.
    /// </summary>
    public partial class OfflineDocumentMark : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid? DocumentId { get; set; }
        public Guid? PartAttachmentId { get; set; }
        public Guid MarkedBy { get; set; }
        public DateTimeOffset MarkedAt { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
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

    /// <summary>Mapping of the M201 and M202 tables (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelMobileSync
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<MobileSyncState>(e =>
            {
                e.ToTable("mobile_sync_state", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("uuid");
                e.Property(x => x.Collection).HasColumnName("collection").HasColumnType("text");
                e.Property(x => x.Cursor).HasColumnName("cursor").HasColumnType("text");
                e.Property(x => x.LastSuccessAt).HasColumnName("last_success_at").HasColumnType("timestamptz");
                e.Property(x => x.LastRowCount).HasColumnName("last_row_count").HasColumnType("integer");
                e.Property(x => x.HorizonDaysApplied).HasColumnName("horizon_days_applied").HasColumnType("integer");
                MapAudit(e);
                e.HasOne<MobileDevice>().WithMany().HasForeignKey(x => new { x.OrgId, x.DeviceId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<MobileSyncRun>(e =>
            {
                e.ToTable("mobile_sync_run", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("uuid");
                e.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid");
                e.Property(x => x.StartedAt).HasColumnName("started_at").HasColumnType("timestamptz");
                e.Property(x => x.FinishedAt).HasColumnName("finished_at").HasColumnType("timestamptz");
                e.Property(x => x.AppliedCount).HasColumnName("applied_count").HasColumnType("integer");
                e.Property(x => x.ConflictCount).HasColumnName("conflict_count").HasColumnType("integer");
                e.Property(x => x.RejectedCount).HasColumnName("rejected_count").HasColumnType("integer");
                e.Property(x => x.QuarantinedCount).HasColumnName("quarantined_count").HasColumnType("integer");
                e.Property(x => x.WithdrawnCount).HasColumnName("withdrawn_count").HasColumnType("integer");
                e.Property(x => x.UnsyncedAfter).HasColumnName("unsynced_after").HasColumnType("integer");
                e.Property(x => x.AppVersion).HasColumnName("app_version").HasColumnType("text");
                e.Property(x => x.Result).HasColumnName("result").HasColumnType("text");
                MapAudit(e);
                e.HasOne<MobileDevice>().WithMany().HasForeignKey(x => new { x.OrgId, x.DeviceId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.UserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<SyncQuarantineItem>(e =>
            {
                e.ToTable("sync_quarantine_item", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("uuid");
                e.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid");
                e.Property(x => x.ClientOperationId).HasColumnName("client_operation_id").HasColumnType("text");
                e.Property(x => x.OpKind).HasColumnName("op_kind").HasColumnType("text");
                e.Property(x => x.Method).HasColumnName("method").HasColumnType("text");
                e.Property(x => x.Path).HasColumnName("path").HasColumnType("text");
                e.Property(x => x.Body).HasColumnName("body").HasColumnType("jsonb");
                e.Property(x => x.OccurredAt).HasColumnName("occurred_at").HasColumnType("timestamptz");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.ReasonCode).HasColumnName("reason_code").HasColumnType("text");
                e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
                e.Property(x => x.DecidedBy).HasColumnName("decided_by").HasColumnType("uuid");
                e.Property(x => x.DecidedAt).HasColumnName("decided_at").HasColumnType("timestamptz");
                e.Property(x => x.DecisionReason).HasColumnName("decision_reason").HasColumnType("text");
                MapAudit(e);
                e.HasOne<MobileDevice>().WithMany().HasForeignKey(x => new { x.OrgId, x.DeviceId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.UserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<SyncConflict>(e =>
            {
                e.ToTable("sync_conflict", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.RecordType).HasColumnName("record_type").HasColumnType("text");
                e.Property(x => x.RecordId).HasColumnName("record_id").HasColumnType("uuid");
                e.Property(x => x.Field).HasColumnName("field").HasColumnType("text");
                e.Property(x => x.DeviceValue).HasColumnName("device_value").HasColumnType("jsonb");
                e.Property(x => x.ServerValue).HasColumnName("server_value").HasColumnType("jsonb");
                e.Property(x => x.RaisedByUserId).HasColumnName("raised_by_user_id").HasColumnType("uuid");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("uuid");
                e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
                e.Property(x => x.ResolvedBy).HasColumnName("resolved_by").HasColumnType("uuid");
                e.Property(x => x.ResolvedAt).HasColumnName("resolved_at").HasColumnType("timestamptz");
                e.Property(x => x.ResolutionReason).HasColumnName("resolution_reason").HasColumnType("text");
                e.Property(x => x.DeviceReason).HasColumnName("device_reason").HasColumnType("text"); // M207
                MapAudit(e);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.RaisedByUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<MobileDevice>().WithMany().HasForeignKey(x => new { x.OrgId, x.DeviceId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<OfflineDocumentMark>(e =>
            {
                e.ToTable("offline_document_mark", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.DocumentId).HasColumnName("document_id").HasColumnType("uuid");
                e.Property(x => x.PartAttachmentId).HasColumnName("part_attachment_id").HasColumnType("uuid");
                e.Property(x => x.MarkedBy).HasColumnName("marked_by").HasColumnType("uuid");
                e.Property(x => x.MarkedAt).HasColumnName("marked_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.RetiredAt).HasColumnName("retired_at").HasColumnType("timestamptz");
                e.Property(x => x.RetiredBy).HasColumnName("retired_by").HasColumnType("uuid");
                MapAudit(e);
            });
        }

        private static void MapAudit<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> e)
            where T : class, IAuditColumns, IVersioned
        {
            // string-based property access: an interface-typed member expression does not bind to the entity's CLR property
            e.Property<DateTimeOffset>(nameof(IAuditColumns.CreatedAt)).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
            e.Property<Guid>(nameof(IAuditColumns.CreatedBy)).HasColumnName("created_by").HasColumnType("uuid");
            e.Property<DateTimeOffset>(nameof(IAuditColumns.UpdatedAt)).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
            e.Property<Guid>(nameof(IAuditColumns.UpdatedBy)).HasColumnName("updated_by").HasColumnType("uuid");
            e.Property<int>(nameof(IVersioned.RowVersion)).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
        }
    }
}
