using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.intake_link_qr_once (M294; Run 18 R1, E1c FX18-2; F1955/F1974, RS secrets): the link token of a link just created or rotated,
    /// sealed with the Data Protection key ring (never plain), kept for 10 minutes (expires_at, set by the database) so the one GET /qr
    /// that follows can be answered by any API copy. Taken once (qr_token_sealed cleared, taken_at stamped) by a single UPDATE.
    /// Never deleted; left out of the tenant export (a credential).
    /// </summary>
    public partial class IntakeLinkQrOnce : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid LinkId { get; set; }

        /// <summary>The token sealed with the key ring purpose <c>Wrenchwell.IntakeLinkQrOnce</c>; null once taken or cleared.</summary>
        public byte[]? QrTokenSealed { get; set; }

        /// <summary>DB clock: insert time plus 10 minutes (tg_a_intake_link_qr_once_stamp).</summary>
        public DateTimeOffset ExpiresAt { get; set; }

        public DateTimeOffset? TakenAt { get; set; }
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

    /// <summary>Mapping of the M294 table (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelRun18IntakeQr
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<IntakeLinkQrOnce>(e =>
            {
                e.ToTable("intake_link_qr_once", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.LinkId).HasColumnName("link_id").HasColumnType("uuid");
                e.Property(x => x.QrTokenSealed).HasColumnName("qr_token_sealed").HasColumnType("bytea");
                // the DB clock: never sent by EF (the insert trigger sets it whatever the caller sent)
                e.Property(x => x.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAdd();
                e.Property(x => x.TakenAt).HasColumnName("taken_at").HasColumnType("timestamptz");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
                e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.LinkId }).IsUnique().HasDatabaseName("uq_intake_link_qr_once_link");
                e.HasOne<IntakeLink>().WithMany().HasForeignKey(x => new { x.OrgId, x.LinkId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
