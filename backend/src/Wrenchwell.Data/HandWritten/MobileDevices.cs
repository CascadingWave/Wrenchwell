using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.mobile_device (M200, Run 8 MR8-04 / PLT-62): one row per app install. Retained: revoked, never deleted.
    /// secret_hash is the sha256 of the device secret (shown once at registration; authenticates only quarantine intake
    /// and the wipe/status poll) and is retired (nulled) at status 'wiped'. It is excluded column-level from the tenant
    /// export (D36, MR8-08).
    /// </summary>
    public partial class MobileDevice : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid InstallId { get; set; }
        public byte[]? SecretHash { get; set; }
        public Guid RegisteredByUserId { get; set; }

        /// <summary>ios | android | web.</summary>
        public string Platform { get; set; } = default!;
        public string? DeviceName { get; set; }
        public string? OsVersion { get; set; }
        public string? AppVersion { get; set; }
        public string? Build { get; set; }

        /// <summary>personal | workstation (set by an Administrator, DR-7).</summary>
        public string Mode { get; set; } = "personal";

        /// <summary>active | revoked | wipe_requested | wipe_acknowledged | wiped.</summary>
        public string Status { get; set; } = "active";
        public DateTimeOffset? LastSeenAt { get; set; }
        public DateTimeOffset? LastSyncAt { get; set; }
        public int LastUnsyncedCount { get; set; }

        /// <summary>M208 (Run 8 W5a, K8-101 (5)): device reports that said the local store was damaged, and the last one's time.</summary>
        public int StoreDamagedCount { get; set; }
        public DateTimeOffset? LastStoreDamagedAt { get; set; }
        public DateTimeOffset? RevokedAt { get; set; }
        public Guid? RevokedBy { get; set; }
        public string? RevokedReason { get; set; }
        public DateTimeOffset? WipeRequestedAt { get; set; }
        public Guid? WipeRequestedBy { get; set; }
        public int? WipeFinalSyncWindowS { get; set; }

        /// <summary>When the real device secret was issued (shown once, R8-40); null until the register call.</summary>
        public DateTimeOffset? SecretIssuedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.mobile_refresh_token (M200, Run 8 MR8-05, D2): rotating device-bound refresh token, sha256 only. Operational:
    /// purged 400 days after expiry or revoke by app.purge_mobile_refresh_tokens (SECURITY DEFINER; ww_app has no
    /// DELETE). Excluded table-level from the tenant export (D36).
    /// </summary>
    public partial class MobileRefreshToken : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SessionId { get; set; }
        public Guid DeviceId { get; set; }
        public Guid FamilyId { get; set; }
        public byte[] TokenHash { get; set; } = default!;
        public DateTimeOffset IssuedAt { get; set; }
        public DateTimeOffset ExpiresAt { get; set; }
        public DateTimeOffset? RotatedAt { get; set; }
        public DateTimeOffset? RevokedAt { get; set; }
        public bool ReuseDetected { get; set; }

        /// <summary>The successor pair, Data Protection encrypted with a 10 s lifetime (rotation grace, Addendum 3.6).</summary>
        public byte[]? GraceResponseEnc { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.session.mobile_device_id (M200): the device of a kind 'mobile' session; null on every other kind.</summary>
    public partial class Session
    {
        public Guid? MobileDeviceId { get; set; }

        /// <summary>sha256 of the mobile access token (M200, D2): set only on kind 'mobile'; rotates at every refresh.</summary>
        public byte[]? AccessTokenHash { get; set; }

        /// <summary>Expiry of the current mobile access token (15 minutes from issue or refresh).</summary>
        public DateTimeOffset? AccessExpiresAt { get; set; }
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M200 tables and columns (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelMobile
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<MobileDevice>(e =>
            {
                e.ToTable("mobile_device", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.InstallId).HasColumnName("install_id").HasColumnType("uuid");
                e.Property(x => x.SecretHash).HasColumnName("secret_hash").HasColumnType("bytea");
                e.Property(x => x.RegisteredByUserId).HasColumnName("registered_by_user_id").HasColumnType("uuid");
                e.Property(x => x.Platform).HasColumnName("platform").HasColumnType("text");
                e.Property(x => x.DeviceName).HasColumnName("device_name").HasColumnType("text");
                e.Property(x => x.OsVersion).HasColumnName("os_version").HasColumnType("text");
                e.Property(x => x.AppVersion).HasColumnName("app_version").HasColumnType("text");
                e.Property(x => x.Build).HasColumnName("build").HasColumnType("text");
                e.Property(x => x.Mode).HasColumnName("mode").HasColumnType("text");
                e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
                e.Property(x => x.LastSeenAt).HasColumnName("last_seen_at").HasColumnType("timestamptz");
                e.Property(x => x.LastSyncAt).HasColumnName("last_sync_at").HasColumnType("timestamptz");
                e.Property(x => x.LastUnsyncedCount).HasColumnName("last_unsynced_count").HasColumnType("integer");
                e.Property(x => x.StoreDamagedCount).HasColumnName("store_damaged_count").HasColumnType("integer"); // M208
                e.Property(x => x.LastStoreDamagedAt).HasColumnName("last_store_damaged_at").HasColumnType("timestamptz"); // M208
                e.Property(x => x.RevokedAt).HasColumnName("revoked_at").HasColumnType("timestamptz");
                e.Property(x => x.RevokedBy).HasColumnName("revoked_by").HasColumnType("uuid");
                e.Property(x => x.RevokedReason).HasColumnName("revoked_reason").HasColumnType("text");
                e.Property(x => x.WipeRequestedAt).HasColumnName("wipe_requested_at").HasColumnType("timestamptz");
                e.Property(x => x.WipeRequestedBy).HasColumnName("wipe_requested_by").HasColumnType("uuid");
                e.Property(x => x.WipeFinalSyncWindowS).HasColumnName("wipe_final_sync_window_s").HasColumnType("integer");
                e.Property(x => x.SecretIssuedAt).HasColumnName("secret_issued_at").HasColumnType("timestamptz");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
                e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.RegisteredByUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<MobileRefreshToken>(e =>
            {
                e.ToTable("mobile_refresh_token", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.SessionId).HasColumnName("session_id").HasColumnType("uuid");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("uuid");
                e.Property(x => x.FamilyId).HasColumnName("family_id").HasColumnType("uuid");
                e.Property(x => x.TokenHash).HasColumnName("token_hash").HasColumnType("bytea");
                e.Property(x => x.IssuedAt).HasColumnName("issued_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamptz");
                e.Property(x => x.RotatedAt).HasColumnName("rotated_at").HasColumnType("timestamptz");
                e.Property(x => x.RevokedAt).HasColumnName("revoked_at").HasColumnType("timestamptz");
                e.Property(x => x.ReuseDetected).HasColumnName("reuse_detected").HasColumnType("boolean");
                e.Property(x => x.GraceResponseEnc).HasColumnName("grace_response_enc").HasColumnType("bytea");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
                e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
                e.HasOne<Session>().WithMany().HasForeignKey(x => new { x.OrgId, x.SessionId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<MobileDevice>().WithMany().HasForeignKey(x => new { x.OrgId, x.DeviceId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<Session>().Property(x => x.MobileDeviceId).HasColumnName("mobile_device_id").HasColumnType("uuid");
            modelBuilder.Entity<Session>().Property(x => x.AccessTokenHash).HasColumnName("access_token_hash").HasColumnType("bytea");
            modelBuilder.Entity<Session>().Property(x => x.AccessExpiresAt).HasColumnName("access_expires_at").HasColumnType("timestamptz");
        }
    }
}
