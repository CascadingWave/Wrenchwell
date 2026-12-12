using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.request_category (M034, Run 3 R2b; fork F33; Functional Spec Requests v1 section 14): a request category of the
    /// organization. Never deleted (WW002): retired by <see cref="Active"/> false. <see cref="SystemCode"/> "other" marks the
    /// locked seed ("Other"): unique per organization, immutable (WW003) and never inactive (ck_request_category_system_active,
    /// 23514; the API answers 409 category_system first). The name is unique among active categories (ux_request_category_name_active,
    /// case and outer spaces ignored). <see cref="CurrentVersion"/> names one of the category's own versions through the
    /// DEFERRABLE key fk_request_category_current_version (checked at commit): add the category and its version 1 in the same
    /// SaveChanges (or the same transaction), and move the pointer in the transaction that adds the new version.
    /// </summary>
    public partial class RequestCategory : ITenantOwned, IVersioned, IAuditColumns
    {
        /// <summary>The system code of the locked "Other" seed.</summary>
        public const string OtherCode = "other";

        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>1 to 100 characters.</summary>
        public string Name { get; set; } = default!;

        /// <summary>"other" for the locked seed, else null.</summary>
        public string? SystemCode { get; set; }

        public bool Active { get; set; } = true;

        /// <summary>Optional team suggested for the category (display and routing hint; routing itself is the rules and site queue).</summary>
        public Guid? DefaultTeamId { get; set; }

        /// <summary>0 or more; lists order by it, then name.</summary>
        public int SortOrder { get; set; }

        /// <summary>The current form version (request_category_version.version of this category).</summary>
        public int CurrentVersion { get; set; } = 1;

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>
    /// app.request_category_version (M034; F33, WRQ-11 AC4): one form version of a category, unique per (category, version).
    /// Append-only: ww_app holds SELECT and INSERT only and tg_reject_update stops an update by any role (WW001); editing the
    /// fields writes the next version. <see cref="Fields"/> is a jsonb array of
    /// {key, label, type (text|number|date|pick|checkbox|yesno), required, options[], visibleToAnonymous} (ck_request_category_version_fields:
    /// an array; the item shape is the service's).
    /// </summary>
    public partial class RequestCategoryVersion : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid CategoryId { get; set; }

        /// <summary>1, 2, ... per category.</summary>
        public int Version { get; set; }

        /// <summary>jsonb array (default empty).</summary>
        public string Fields { get; set; } = "[]";

        /// <summary>Optional change note, 1 to 500 characters.</summary>
        public string? Note { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>
    /// app.request_routing_rule (M034; F34, WRQ-10): category and/or location subtree of one site -> team
    /// (ck_request_routing_rule_match: at least one of <see cref="CategoryId"/> and <see cref="LocationId"/>; the site-wide route
    /// is <see cref="RequestSiteQueue"/>). One active rule per (site, category, location) (ux_request_routing_rule_active, NULLS
    /// NOT DISTINCT; 23505 on a second). Retired by <see cref="Active"/> false with <see cref="RetiredAt"/> set
    /// (ck_request_routing_rule_retired), never deleted (WW002). <see cref="SiteId"/> is immutable (WW003).
    /// </summary>
    public partial class RequestRoutingRule : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }
        public Guid? CategoryId { get; set; }

        /// <summary>Root of the location subtree the rule matches.</summary>
        public Guid? LocationId { get; set; }

        public Guid TeamId { get; set; }
        public bool Active { get; set; } = true;
        public DateTimeOffset? RetiredAt { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>
    /// app.request_site_queue (M034; F34): the default queue (team) of one site, unique per site (uq_request_site_queue_site).
    /// Changed by updating <see cref="TeamId"/>; never deleted (WW002). <see cref="SiteId"/> is immutable (WW003).
    /// </summary>
    public partial class RequestSiteQueue : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }
        public Guid TeamId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>
    /// app.custom_field_type_requirement (M034; F38, WOM-40): a work order custom field (custom_field_definition with applies_to
    /// work_order: the service checks it) required for one work order type value at create, start or closeout (default closeout).
    /// One active row per (definition, type) (ux_custom_field_type_requirement_active); a replaced row is deactivated
    /// (<see cref="Active"/> false), never deleted (WW002). <see cref="DefinitionId"/> and <see cref="TypeValueId"/> are immutable (WW003).
    /// </summary>
    public partial class CustomFieldTypeRequirement : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid DefinitionId { get; set; }

        /// <summary>A value of the organization list Work order type.</summary>
        public Guid TypeValueId { get; set; }

        /// <summary>create, start or closeout (default).</summary>
        public string RequiredAt { get; set; } = "closeout";

        public bool Active { get; set; } = true;

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M034 request category, routing and custom field requirement tables (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelRequestCategories
    {
        private static void Common<T>(EntityTypeBuilder<T> e, string table)
            where T : class, ITenantOwned, IVersioned, IAuditColumns
        {
            e.ToTable(table, "app");
            e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
            e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
            e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
            e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
        }

        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<RequestCategory>(e =>
            {
                Common(e, "request_category");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.Name).HasColumnName("name").HasColumnType("text");
                e.Property(x => x.SystemCode).HasColumnName("system_code").HasColumnType("text");
                e.Property(x => x.Active).HasColumnName("active").HasColumnType("boolean");
                e.Property(x => x.DefaultTeamId).HasColumnName("default_team_id").HasColumnType("uuid");
                e.Property(x => x.SortOrder).HasColumnName("sort_order").HasColumnType("integer");
                e.Property(x => x.CurrentVersion).HasColumnName("current_version").HasColumnType("integer");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.Active, x.SortOrder }).HasDatabaseName("ix_request_category_sort");
                e.HasOne<Team>().WithMany().HasForeignKey(x => new { x.OrgId, x.DefaultTeamId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                // fk_request_category_current_version (org_id, id, current_version) -> request_category_version (org_id,
                // category_id, version) is DEFERRABLE and deliberately not mapped: EF orders the category before its version
                // (RequestCategoryVersion.CategoryId below); the database checks the pointer at commit.
            });

            modelBuilder.Entity<RequestCategoryVersion>(e =>
            {
                Common(e, "request_category_version");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.CategoryId).HasColumnName("category_id").HasColumnType("uuid");
                e.Property(x => x.Version).HasColumnName("version").HasColumnType("integer");
                e.Property(x => x.Fields).HasColumnName("fields").HasColumnType("jsonb");
                e.Property(x => x.Note).HasColumnName("note").HasColumnType("text");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.CategoryId, x.Version }).IsUnique().HasDatabaseName("uq_request_category_version");
                e.HasOne<RequestCategory>().WithMany().HasForeignKey(x => new { x.OrgId, x.CategoryId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<RequestRoutingRule>(e =>
            {
                Common(e, "request_routing_rule");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.SiteId).HasColumnName("site_id").HasColumnType("uuid");
                e.Property(x => x.CategoryId).HasColumnName("category_id").HasColumnType("uuid");
                e.Property(x => x.LocationId).HasColumnName("location_id").HasColumnType("uuid");
                e.Property(x => x.TeamId).HasColumnName("team_id").HasColumnType("uuid");
                e.Property(x => x.Active).HasColumnName("active").HasColumnType("boolean");
                e.Property(x => x.RetiredAt).HasColumnName("retired_at").HasColumnType("timestamptz");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.TeamId }).HasDatabaseName("ix_request_routing_rule_team_id");
                e.HasOne<Site>().WithMany().HasForeignKey(x => new { x.OrgId, x.SiteId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<RequestCategory>().WithMany().HasForeignKey(x => new { x.OrgId, x.CategoryId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<LocationNode>().WithMany().HasForeignKey(x => new { x.OrgId, x.LocationId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<Team>().WithMany().HasForeignKey(x => new { x.OrgId, x.TeamId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<RequestSiteQueue>(e =>
            {
                Common(e, "request_site_queue");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.SiteId).HasColumnName("site_id").HasColumnType("uuid");
                e.Property(x => x.TeamId).HasColumnName("team_id").HasColumnType("uuid");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.SiteId }).IsUnique().HasDatabaseName("uq_request_site_queue_site");
                e.HasIndex(x => new { x.OrgId, x.TeamId }).HasDatabaseName("ix_request_site_queue_team_id");
                e.HasOne<Site>().WithMany().HasForeignKey(x => new { x.OrgId, x.SiteId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<Team>().WithMany().HasForeignKey(x => new { x.OrgId, x.TeamId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            modelBuilder.Entity<CustomFieldTypeRequirement>(e =>
            {
                Common(e, "custom_field_type_requirement");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.DefinitionId).HasColumnName("definition_id").HasColumnType("uuid");
                e.Property(x => x.TypeValueId).HasColumnName("type_value_id").HasColumnType("uuid");
                e.Property(x => x.RequiredAt).HasColumnName("required_at").HasColumnType("text");
                e.Property(x => x.Active).HasColumnName("active").HasColumnType("boolean");
                e.Property(x => x.ClientTime).HasColumnName("client_time").HasColumnType("timestamptz");
                e.Property(x => x.DeviceId).HasColumnName("device_id").HasColumnType("text");
                e.HasOne<CustomFieldDefinition>().WithMany().HasForeignKey(x => new { x.OrgId, x.DefinitionId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<ConfigListValue>().WithMany().HasForeignKey(x => new { x.OrgId, x.TypeValueId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            // M034: the request's category (fk_work_request_category_id), so EF orders a new category before a request naming it.
            // fk_work_request_category_version (org_id, category_id, category_form_version) -> request_category_version
            // (org_id, category_id, version) is DEFERRABLE (checked at commit) and not mapped: its principal is a unique
            // constraint, not the key.
            modelBuilder.Entity<WorkRequest>(e =>
            {
                e.HasOne<RequestCategory>().WithMany().HasForeignKey(x => new { x.OrgId, x.CategoryId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
