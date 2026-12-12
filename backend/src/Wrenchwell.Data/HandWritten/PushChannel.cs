using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.push_registration (M203, Run 8 MR8-20 / MOB-14): one device push token per (device, provider) at a time.
    /// TokenEnc is the provider token as Data Protection ciphertext only (never plaintext, never logged). Invalidation
    /// (InvalidAt) is final and never deletes; rows leave only through app.purge_push_registrations (SECURITY DEFINER,
    /// default 90 days after invalidation, R8-47; ww_app has no DELETE). Excluded table-level from the tenant export (D36).
    /// </summary>
    public partial class PushRegistration : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid UserId { get; set; }
        public Guid DeviceId { get; set; }

        /// <summary>fake | expo | fcm_apns | cw_relay.</summary>
        public string Provider { get; set; } = default!;
        public byte[] TokenEnc { get; set; } = default!;

        /// <summary>ios | android | web.</summary>
        public string Platform { get; set; } = default!;
        public DateTimeOffset RegisteredAt { get; set; }
        public DateTimeOffset? LastOkAt { get; set; }
        public DateTimeOffset? InvalidAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.push_provider_setting (M203, Run 8 MR8-20; D17, D35, D36, R8-45): one row per version, versioned by supersede.
    /// A version is in force once approved and not superseded; an ENABLING version must be approved by a second person
    /// (ck_push_provider_setting_second_person). The setting values of a version never change; approval, supersede and
    /// the hosted exception acknowledgement are write-once. Retained (never deleted); excluded from the tenant export
    /// (the credential, D36).
    /// </summary>
    public partial class PushProviderSetting : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public int Version { get; set; }

        /// <summary>fake | expo | fcm_apns | cw_relay.</summary>
        public string Provider { get; set; } = default!;

        /// <summary>The provider credential as Data Protection ciphertext; null for the in-process fake.</summary>
        public byte[]? CredentialEnc { get; set; }

        /// <summary>minimal | wo_number (D17).</summary>
        public string PayloadMode { get; set; } = "minimal";
        public bool Enabled { get; set; }

        /// <summary>Fixed true by CHECK: push always respects quiet hours (emergency types override, service rule).</summary>
        public bool QuietHoursRespected { get; set; } = true;
        public bool BadgeCountEnabled { get; set; }
        public Guid? HostedExceptionAcknowledgedBy { get; set; }
        public DateTimeOffset? HostedExceptionAcknowledgedAt { get; set; }
        public Guid ProposedBy { get; set; }
        public DateTimeOffset ProposedAt { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public DateTimeOffset? SupersededAt { get; set; }
        public Guid? SupersededBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.outbox_message.push_number (M203, D17): the work order number of a push in payload_mode wo_number;
    /// null on every in-app and email row (ck_outbox_message_push_number), 1..40 characters when set.</summary>
    public partial class OutboxMessage
    {
        public string? PushNumber { get; set; }
    }

    /// <summary>app.sync_quarantine_item.author_verified (M205, K8-66 S4): true when the recorded author held a session on
    /// the device (or the row was recorded as the device owner); false when the claimed author could not be verified and
    /// the device owner was recorded instead. Set once at intake (immutable, WW003).</summary>
    public partial class SyncQuarantineItem
    {
        public bool AuthorVerified { get; set; } = true;

        /// <summary>app.sync_quarantine_item.replayed (M210, K8-136 F2): the accept's replay outcome - true = replayed through the owning
        /// service, false = reviewed only (re-entered by an administrator); null while held or rejected.</summary>
        public bool? Replayed { get; set; }
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M203 tables and app.outbox_message.push_number (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelPush
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<PushRegistration>(e =>
            {
                e.ToTable("push_registration", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("uuid");
                e.Property(x => x.Provider).HasColumnName("provider").HasColumnType("text");
                e.Property(x => x.TokenEnc).HasColumnName("token_enc").HasColumnType("bytea");
                e.Property(x => x.Platform).HasColumnName("platform").HasColumnType("text");
                e.Property(x => x.RegisteredAt).HasColumnName("registered_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.LastOkAt).HasColumnName("last_ok_at").HasColumnType("timestamptz");
                e.Property(x => x.InvalidAt).HasColumnName("invalid_at").HasColumnType("timestamptz");
                MapAudit(e);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.UserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<MobileDevice>().WithMany().HasForeignKey(x => new { x.OrgId, x.DeviceId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<PushProviderSetting>(e =>
            {
                e.ToTable("push_provider_setting", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.Version).HasColumnName("version").HasColumnType("integer");
                e.Property(x => x.Provider).HasColumnName("provider").HasColumnType("text");
                e.Property(x => x.CredentialEnc).HasColumnName("credential_enc").HasColumnType("bytea");
                e.Property(x => x.PayloadMode).HasColumnName("payload_mode").HasColumnType("text");
                e.Property(x => x.Enabled).HasColumnName("enabled").HasColumnType("boolean");
                e.Property(x => x.QuietHoursRespected).HasColumnName("quiet_hours_respected").HasColumnType("boolean");
                e.Property(x => x.BadgeCountEnabled).HasColumnName("badge_count_enabled").HasColumnType("boolean");
                e.Property(x => x.HostedExceptionAcknowledgedBy).HasColumnName("hosted_exception_acknowledged_by").HasColumnType("uuid");
                e.Property(x => x.HostedExceptionAcknowledgedAt).HasColumnName("hosted_exception_acknowledged_at").HasColumnType("timestamptz");
                e.Property(x => x.ProposedBy).HasColumnName("proposed_by").HasColumnType("uuid");
                e.Property(x => x.ProposedAt).HasColumnName("proposed_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.ApprovedBy).HasColumnName("approved_by").HasColumnType("uuid");
                e.Property(x => x.ApprovedAt).HasColumnName("approved_at").HasColumnType("timestamptz");
                e.Property(x => x.SupersededAt).HasColumnName("superseded_at").HasColumnType("timestamptz");
                e.Property(x => x.SupersededBy).HasColumnName("superseded_by").HasColumnType("uuid");
                MapAudit(e);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.ProposedBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<OutboxMessage>().Property(x => x.PushNumber).HasColumnName("push_number").HasColumnType("text");
            modelBuilder.Entity<SyncQuarantineItem>().Property(x => x.AuthorVerified).HasColumnName("author_verified").HasColumnType("boolean");
            modelBuilder.Entity<SyncQuarantineItem>().Property(x => x.Replayed).HasColumnName("replayed").HasColumnType("boolean"); // M210, K8-136 F2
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
