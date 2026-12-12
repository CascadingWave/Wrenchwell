using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.sync_quarantine_rate (M295; Run 18 Gate 4 review fix O3, F2024, RS identity): one counter row per mobile device for the
    /// quarantine intake's per-minute limit, shared by every API copy. Written only by MobileQuarantineService under a per-device advisory
    /// lock (raw SQL); never deleted.
    /// </summary>
    public partial class SyncQuarantineRate : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid DeviceId { get; set; }
        public DateTimeOffset WindowStart { get; set; }
        public int EnvelopeCount { get; set; }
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

    /// <summary>Mapping of the M295 table (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelRun18QuarantineRate
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<SyncQuarantineRate>(e =>
            {
                e.ToTable("sync_quarantine_rate", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("uuid");
                e.Property(x => x.WindowStart).HasColumnName("window_start").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.EnvelopeCount).HasColumnName("envelope_count").HasColumnType("integer");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
                e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.DeviceId }).IsUnique().HasDatabaseName("uq_sync_quarantine_rate_device");
                e.HasOne<MobileDevice>().WithMany().HasForeignKey(x => new { x.OrgId, x.DeviceId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
