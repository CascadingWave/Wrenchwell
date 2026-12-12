using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.identity_provider columns added by M027 (Run 2, C-01 SAML 2.0 sign-in; Identity addendum section 2.1). SAML-only:
    /// ck_identity_provider_saml_fields requires the certificates, the NameID format and the single sign-on URL
    /// (<see cref="AuthorizationEndpoint"/>) when <see cref="Protocol"/> is "saml2". OIDC rows leave them null or at their defaults.
    /// </summary>
    public partial class IdentityProvider
    {
        /// <summary>One or more PEM X.509 signing certificates of the IdP (public only), taken from the metadata.</summary>
        public string? SamlIdpCertificates { get; set; }

        /// <summary>The NameID format requested in the AuthnRequest (a SAML URN, at most 256 characters).</summary>
        public string? SamlNameIdFormat { get; set; }

        /// <summary>The IdP metadata as pasted or uploaded (kept for display and re-parse; at most 512 KB).</summary>
        public string? SamlMetadataXml { get; set; }

        /// <summary>Allowed clock skew in seconds (0 to 300, default 120).</summary>
        public int SamlClockSkewSeconds { get; set; } = 120;

        /// <summary>Whether AuthnRequests are signed (default off; the SP signing key is then the protected secret in client_secret_enc).</summary>
        public bool SamlSignAuthnRequests { get; set; }
    }

    /// <summary>
    /// app.saml_assertion_seen (M027, C-01): one consumed SAML assertion ID or AuthnRequest ID. The unique key
    /// (org_id, identity_provider_id, kind, value) turns a second use into a unique violation (replay refused; RelayState
    /// single-use). A technical table without personal data: rows are never updated and are purged (deleted) after
    /// <see cref="ExpiresAt"/> by the organization job cycle.
    /// </summary>
    public partial class SamlAssertionSeen : ITenantOwned, IVersioned, IAuditColumns
    {
        /// <summary>Value of <see cref="Kind"/> for an assertion ID.</summary>
        public const string KindAssertion = "assertion";

        /// <summary>Value of <see cref="Kind"/> for an AuthnRequest ID.</summary>
        public const string KindRequest = "request";

        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid IdentityProviderId { get; set; }

        /// <summary>"assertion" or "request".</summary>
        public string Kind { get; set; } = default!;

        /// <summary>The assertion ID or the AuthnRequest ID (1 to 256 characters).</summary>
        public string Value { get; set; } = default!;

        /// <summary>The assertion NotOnOrAfter (or the request issue time plus 10 minutes) plus the clock skew.</summary>
        public DateTimeOffset ExpiresAt { get; set; }

        /// <summary>Server clock when the ID was consumed.</summary>
        public DateTimeOffset SeenAt { get; set; }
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

    /// <summary>Mapping of the M027 table and columns (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelC01
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<IdentityProvider>(e =>
            {
                e.Property(x => x.SamlIdpCertificates).HasColumnName("saml_idp_certificates").HasColumnType("text");
                e.Property(x => x.SamlNameIdFormat).HasColumnName("saml_name_id_format").HasColumnType("text");
                e.Property(x => x.SamlMetadataXml).HasColumnName("saml_metadata_xml").HasColumnType("text");
                e.Property(x => x.SamlClockSkewSeconds).HasColumnName("saml_clock_skew_seconds").HasColumnType("integer");
                e.Property(x => x.SamlSignAuthnRequests).HasColumnName("saml_sign_authn_requests").HasColumnType("boolean");
            });
            modelBuilder.Entity<SamlAssertionSeen>(e =>
            {
                e.ToTable("saml_assertion_seen", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                e.Property(x => x.OrgId).HasColumnName("org_id").HasColumnType("uuid");
                e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
                e.Property(x => x.IdentityProviderId).HasColumnName("identity_provider_id").HasColumnType("uuid");
                e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
                e.Property(x => x.Value).HasColumnName("value").HasColumnType("text");
                e.Property(x => x.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamptz");
                e.Property(x => x.SeenAt).HasColumnName("seen_at").HasColumnType("timestamptz");
                e.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedBy).HasColumnName("created_by").HasColumnType("uuid");
                e.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasColumnType("uuid");
                e.Property(x => x.RowVersion).HasColumnName("row_version").HasColumnType("integer").IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.IdentityProviderId, x.Kind, x.Value }).IsUnique().HasDatabaseName("uq_saml_assertion_seen");
                e.HasIndex(x => new { x.OrgId, x.ExpiresAt }).HasDatabaseName("ix_saml_assertion_seen_expires");
                e.HasOne<IdentityProvider>().WithMany().HasForeignKey(x => new { x.OrgId, x.IdentityProviderId })
                    .HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
