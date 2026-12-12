using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.person_preference (M025, change run UX1): one saved setting of one person (menu, view options, recents, saved
    /// filters). Row-level security shows a row only to its own person (app.org_id and app.user_id); never deleted.
    /// </summary>
    public partial class PersonPreference : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid UserId { get; set; }
        public string PrefKey { get; set; } = default!;

        /// <summary>The value as JSON text (jsonb column, at most 16 KB).</summary>
        public string Value { get; set; } = default!;
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.tenant_configuration.import_draft_days (M025): days an unfinished import draft is kept (1 to 365).</summary>
    public partial class TenantConfiguration
    {
        public int ImportDraftDays { get; set; } = 30;
    }

    /// <summary>app.import_batch discard stamp (M025): set together with status 'discarded'.</summary>
    public partial class ImportBatch
    {
        public DateTimeOffset? DiscardedAt { get; set; }
        public Guid? DiscardedBy { get; set; }
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M025 table and columns (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelUx1
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<PersonPreference>(e =>
            {
                e.ToTable("person_preference", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid");
                e.Property(x => x.PrefKey).HasColumnName("pref_key").HasColumnType("text");
                e.Property(x => x.Value).HasColumnName("value").HasColumnType("jsonb");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
                e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.UserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<TenantConfiguration>().Property(x => x.ImportDraftDays).HasColumnName("import_draft_days").HasColumnType("integer");
            modelBuilder.Entity<ImportBatch>(e =>
            {
                e.Property(x => x.DiscardedAt).HasColumnName("discarded_at").HasColumnType("timestamptz");
                e.Property(x => x.DiscardedBy).HasColumnName("discarded_by").HasColumnType("uuid");
            });
        }
    }
}
