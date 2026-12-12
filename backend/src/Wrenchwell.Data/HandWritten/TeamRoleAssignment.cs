using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>app.team_role_assignment (M024, round R6, PLT-18 AC4): a dated, site-scoped role grant to a team.</summary>
    public partial class TeamRoleAssignment : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid TeamId { get; set; }
        public Guid RoleId { get; set; }
        public Guid SiteScopeId { get; set; }
        public DateTimeOffset EffectiveFrom { get; set; }
        public DateTimeOffset? EffectiveTo { get; set; }
        public Guid GrantedBy { get; set; }
        public string GrantReason { get; set; } = default!;
        public Guid? RevokedBy { get; set; }
        public string? RevokeReason { get; set; }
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

    /// <summary>Mapping of the M024 table (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelR6
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<TeamRoleAssignment>(e =>
            {
                e.ToTable("team_role_assignment", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.TeamId).HasColumnName("team_id").HasColumnType("uuid");
                e.Property(x => x.RoleId).HasColumnName("role_id").HasColumnType("uuid");
                e.Property(x => x.SiteScopeId).HasColumnName("site_scope_id").HasColumnType("uuid");
                e.Property(x => x.EffectiveFrom).HasColumnName("effective_from").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.EffectiveTo).HasColumnName("effective_to").HasColumnType("timestamptz");
                e.Property(x => x.GrantedBy).HasColumnName("granted_by").HasColumnType("uuid");
                e.Property(x => x.GrantReason).HasColumnName("grant_reason").HasColumnType("text");
                e.Property(x => x.RevokedBy).HasColumnName("revoked_by").HasColumnType("uuid");
                e.Property(x => x.RevokeReason).HasColumnName("revoke_reason").HasColumnType("text");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
                e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
                e.HasOne<Team>().WithMany().HasForeignKey(x => new { x.OrgId, x.TeamId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<Role>().WithMany().HasForeignKey(x => new { x.OrgId, x.RoleId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<SiteScope>().WithMany().HasForeignKey(x => new { x.OrgId, x.SiteScopeId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
