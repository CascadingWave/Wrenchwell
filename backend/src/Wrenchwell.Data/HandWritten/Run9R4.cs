using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    // Run 9 R4, M097 (PEN-29 to PEN-33, PEN-39, PEN-40; forks K526 to K531, K625): qualification scope columns, qualification requirements,
    // visibility rules, location and storeroom pack flags, the pack flag target kind and the external_read scope of external accounts.

    /// <summary>D13 (M097): the scope, role, basis, attestations, assessor, end date and retraining flag of a qualification.</summary>
    public partial class Qualification
    {
        public string? ScopeKind { get; set; }
        public Guid? ScopeRefId { get; set; }
        public int? ScopeRevision { get; set; }
        public string? RoleCode { get; set; }

        /// <summary>JSON object text (at most 20 keys, string values) or null.</summary>
        public string? Basis { get; set; }

        /// <summary>JSON array text of {code, text, ticked} (at most 20) or null.</summary>
        public string? Attestations { get; set; }

        public Guid? AssessorUserId { get; set; }
        public DateOnly? EndedOn { get; set; }
        public int? RetrainingForRevision { get; set; }
    }

    /// <summary>app.qualification_requirement (M097, PEN-30, K527): a qualification type a subject needs; warn by default or block; retired, never deleted.</summary>
    public partial class QualificationRequirement : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string SubjectKind { get; set; } = default!;
        public Guid? SubjectId { get; set; }
        public string? SubjectCode { get; set; }
        public Guid QualificationTypeId { get; set; }
        public string? ScopeKind { get; set; }
        public Guid? ScopeRefId { get; set; }
        public int? ScopeRevision { get; set; }
        public string? RoleCode { get; set; }
        public string? SlotCode { get; set; }
        public string[] CheckAt { get; set; } = [R4Values.CheckAssignment, R4Values.CheckSigning];
        public string Enforcement { get; set; } = R4Values.Warn;
        public string? EnforcementReason { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetireReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.visibility_rule (M097, PEN-32, D14): a record type visible only to a role, or a field hidden from a role; retired, never deleted.</summary>
    public partial class VisibilityRule : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string SubjectKind { get; set; } = default!;
        public string SubjectCode { get; set; } = default!;
        public string? FieldCode { get; set; }
        public Guid? RoleId { get; set; }
        public string Effect { get; set; } = default!;
        public string? Note { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetireReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.location_pack_flag (M097, PEN-40, D18, K530): a pack flag on a location or a storeroom (exactly one); cleared, never deleted.</summary>
    public partial class LocationPackFlag : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid? LocationNodeId { get; set; }
        public Guid? StockLocationId { get; set; }
        public Guid PackFlagDefinitionId { get; set; }
        public string? Note { get; set; }
        public DateTimeOffset? ClearedAt { get; set; }
        public Guid? ClearedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>D18 (M097): what a pack flag can be set on (asset, location or any).</summary>
    public partial class PackFlagDefinition
    {
        public string AppliesTo { get; set; } = R4Values.AppliesAsset;
    }

    /// <summary>PEN-33 (M097, K526): the scope of an external_read account; null on a sign-only account.</summary>
    public partial class ExternalAccount
    {
        public Guid? RoleId { get; set; }
        public Guid[]? SiteIds { get; set; }
        public string[]? RecordTypeCodes { get; set; }
        public DateOnly? DateFrom { get; set; }
        public DateOnly? DateTo { get; set; }
        public DateOnly? ExpiresOn { get; set; }
    }

    /// <summary>The R4 database vocabularies (M097 CHECKs).</summary>
    public static class R4Values
    {
        public const string ExternalReadKind = "external_read";
        public const string CheckAssignment = "assignment";
        public const string CheckSigning = "signing";
        public const string Warn = "warn";
        public const string Block = "block";
        public const string AppliesAsset = "asset";
        public const string AppliesLocation = "location";
        public const string AppliesAny = "any";
        public const string LocationFlagLiveLocation = "uq_location_pack_flag_live_location";
        public const string LocationFlagLiveStock = "uq_location_pack_flag_live_stock";
        public const string AssetFlagLive = "uq_asset_pack_flag_live";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M097 tables and columns (hand-written). Every property maps to the snake_case column of the same name.</summary>
    public static class HandWrittenModelRun9R4
    {
        /// <summary>The platform column of M097 (also mapped by the operator console context).</summary>
        public static void ConfigurePlatform(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<PackFlagDefinition>().Property(x => x.AppliesTo).HasColumnName("applies_to").HasColumnType("text").HasDefaultValue(R4Values.AppliesAsset);

        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Table<T>(ModelBuilder modelBuilder, string table, Action<EntityTypeBuilder<T>>? extra = null)
            where T : class, ITenantOwned, IVersioned, IAuditColumns
        {
            modelBuilder.Entity<T>(e =>
            {
                e.ToTable(table, "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(T).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                extra?.Invoke(e);
            });
        }

        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Qualification>(e =>
            {
                e.Property(x => x.ScopeKind).HasColumnName("scope_kind").HasColumnType("text");
                e.Property(x => x.ScopeRefId).HasColumnName("scope_ref_id").HasColumnType("uuid");
                e.Property(x => x.ScopeRevision).HasColumnName("scope_revision").HasColumnType("integer");
                e.Property(x => x.RoleCode).HasColumnName("role_code").HasColumnType("text");
                e.Property(x => x.Basis).HasColumnName("basis").HasColumnType("jsonb");
                e.Property(x => x.Attestations).HasColumnName("attestations").HasColumnType("jsonb");
                e.Property(x => x.AssessorUserId).HasColumnName("assessor_user_id").HasColumnType("uuid");
                e.Property(x => x.EndedOn).HasColumnName("ended_on").HasColumnType("date");
                e.Property(x => x.RetrainingForRevision).HasColumnName("retraining_for_revision").HasColumnType("integer");
            });
            Table<QualificationRequirement>(modelBuilder, "qualification_requirement", e =>
            {
                e.Property(x => x.CheckAt).HasColumnType("text[]");
                e.Property(x => x.Enforcement).HasDefaultValue(R4Values.Warn);
            });
            Table<VisibilityRule>(modelBuilder, "visibility_rule");
            Table<LocationPackFlag>(modelBuilder, "location_pack_flag");
            ConfigurePlatform(modelBuilder);
            modelBuilder.Entity<ExternalAccount>(e =>
            {
                e.Property(x => x.RoleId).HasColumnName("role_id").HasColumnType("uuid");
                e.Property(x => x.SiteIds).HasColumnName("site_ids").HasColumnType("uuid[]");
                e.Property(x => x.RecordTypeCodes).HasColumnName("record_type_codes").HasColumnType("text[]");
                e.Property(x => x.DateFrom).HasColumnName("date_from").HasColumnType("date");
                e.Property(x => x.DateTo).HasColumnName("date_to").HasColumnType("date");
                e.Property(x => x.ExpiresOn).HasColumnName("expires_on").HasColumnType("date");
            });
        }
    }
}
