using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>Claim settings of a provider, held in identity_provider.claim_mappings (jsonb).</summary>
internal sealed record ProviderClaims(string Scopes, string EmailClaim, bool LinkByVerifiedEmail)
{
    public const string DefaultScopes = "openid email profile";
    public const string DefaultEmailClaim = "email";

    public static ProviderClaims Read(string? json)
    {
        var node = string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;
        return new ProviderClaims(
            node?["scopes"]?.GetValue<string>() ?? DefaultScopes,
            node?["emailClaim"]?.GetValue<string>() ?? DefaultEmailClaim,
            node?["linkByVerifiedEmail"]?.GetValue<bool>() ?? true);
    }

    public string Write() => new JsonObject { ["scopes"] = Scopes, ["emailClaim"] = EmailClaim, ["linkByVerifiedEmail"] = LinkByVerifiedEmail }.ToJsonString();
}

/// <summary>
/// Single sign-on providers per organization (PLT-14, PLT-45, ref-idn-idp-config): OpenID Connect, and SAML 2.0 since C-01
/// (Identity addendum 2.2; the SAML protocol itself lives in Saml.cs). The OIDC client secret is encrypted with Data
/// Protection, never returned and redacted in the audit event (AC6); SAML has no secret (a protected placeholder fills the
/// column) and its certificates are audited by fingerprint only. At most one provider is enabled at a time;
/// tenant_configuration.sso_enabled follows it.
/// </summary>
public sealed class IdentityProviderService(AppDbContext db, IAuditWriter audit, IConfigChangeLog changes, IDataProtectionProvider protection, IConfiguration config)
{
    private readonly IDataProtector _secrets = protection.CreateProtector(FederationPurposes.ClientSecret);

    /// <summary>C-01: a SAML provider has no client secret; the NOT NULL column holds this value, protected.</summary>
    private const string SamlNoSecret = "saml2:no-client-secret";

    public async Task<IReadOnlyList<IdentityProviderView>> ListAsync(CancellationToken ct = default) =>
        (await db.Set<IdentityProvider>().OrderBy(p => p.Name).ToListAsync(ct)).Select(View).ToList();

    public Task<IdentityProviderView> CreateAsync(SaveIdentityProvider req, CancellationToken ct = default) => CreateAsync(req, null, ct);

    /// <param name="baseUrl">The public base URL (C-01: the default SP entityID is {base}/saml/&lt;org code&gt;).</param>
    public async Task<IdentityProviderView> CreateAsync(SaveIdentityProvider req, string? baseUrl, CancellationToken ct = default)
    {
        var allowPrivate = await AllowPrivateAsync(ct);
        var p = new IdentityProvider { Id = Ids.New(), Enabled = false };
        bool secretChanged;
        if (IsSaml(req.Protocol))
        {
            await ApplySamlAsync(p, req, creating: true, allowPrivate, baseUrl, ct);
            secretChanged = false;
        }
        else
        {
            var claims = Validate(req, creating: true, allowPrivate);
            p.Protocol = "oidc";
            ApplyOidc(p, req, claims);
            p.ClientSecretEnc = _secrets.Protect(Encoding.UTF8.GetBytes(req.ClientSecret!));
            secretChanged = true;
        }

        p.AllowLocalSignin = req.AllowLocalSignin;
        db.Add(p);
        await db.SaveChangesAsync(ct);
        var note = Note(req.Note);
        var a = await audit.WriteAsync(new AuditEntry("identity_provider.created", "identity_provider", p.Id, null, Snapshot(p, secretChanged), note), ct);
        await changes.RecordAsync(ConfigItemTypes.IdentityProvider, p.Id, $"Sign-in provider '{p.Name}' added", note, a, ct);
        return View(p);
    }

    public Task<IdentityProviderView> UpdateAsync(Guid id, SaveIdentityProvider req, CancellationToken ct = default) => UpdateAsync(id, req, null, ct);

    public async Task<IdentityProviderView> UpdateAsync(Guid id, SaveIdentityProvider req, string? baseUrl, CancellationToken ct = default)
    {
        var p = await db.Set<IdentityProvider>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Identity provider");
        if (req.RowVersion != p.RowVersion) throw new ConcurrencyException();
        var saml = p.Protocol == "saml2";
        if (!string.IsNullOrWhiteSpace(req.Protocol) && IsSaml(req.Protocol) != saml)
        {
            throw new ValidationException("protocol", "The protocol of a provider cannot change. Add a new provider instead.");
        }

        var allowPrivate = await AllowPrivateAsync(ct);
        var before = Snapshot(p, secretChanged: false);
        var secretChanged = false;
        string? certificateNote = null;
        if (saml)
        {
            var oldCerts = p.SamlIdpCertificates;
            await ApplySamlAsync(p, req, creating: false, allowPrivate, baseUrl, ct);
            if (!string.Equals(oldCerts, p.SamlIdpCertificates, StringComparison.Ordinal)) certificateNote = " (signing certificates changed)";
        }
        else
        {
            var claims = Validate(req, creating: false, allowPrivate);
            secretChanged = !string.IsNullOrEmpty(req.ClientSecret);
            ApplyOidc(p, req, claims);
            if (secretChanged) p.ClientSecretEnc = _secrets.Protect(Encoding.UTF8.GetBytes(req.ClientSecret!));
        }

        p.AllowLocalSignin = req.AllowLocalSignin;
        await db.SaveChangesAsync(ct);
        var note = Note(req.Note);
        var a = await audit.WriteAsync(new AuditEntry("identity_provider.updated", "identity_provider", p.Id, before, Snapshot(p, secretChanged), note), ct);
        await changes.RecordAsync(ConfigItemTypes.IdentityProvider, p.Id,
            $"Sign-in provider '{p.Name}' changed{(secretChanged ? " (client secret replaced)" : string.Empty)}{certificateNote}", note, a, ct);
        return View(p);
    }

    public async Task<IdentityProviderView> SetEnabledAsync(Guid id, bool enabled, ProviderSwitch req, CancellationToken ct = default)
    {
        var p = await db.Set<IdentityProvider>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Identity provider");
        if (req.RowVersion != p.RowVersion) throw new ConcurrencyException();
        if (p.Enabled == enabled) return View(p);
        if (enabled && await db.Set<IdentityProvider>().AnyAsync(x => x.Enabled && x.Id != id, ct))
        {
            throw new ConflictException("Another sign-in provider is enabled. Disable it first; one provider is offered at a time.");
        }

        p.Enabled = enabled;
        var cfg = await db.Set<TenantConfiguration>().SingleAsync(ct);
        cfg.SsoEnabled = enabled;
        await db.SaveChangesAsync(ct);
        var note = Note(req.Note);
        var a = await audit.WriteAsync(new AuditEntry(enabled ? "identity_provider.enabled" : "identity_provider.disabled", "identity_provider", p.Id,
            new { enabled = !enabled }, new { enabled }, note), ct);
        await changes.RecordAsync(ConfigItemTypes.IdentityProvider, p.Id, $"Sign-in provider '{p.Name}' {(enabled ? "enabled" : "disabled")}", note, a, ct);
        return View(p);
    }

    /// <summary>C-01 (2.2): the preview of pasted IdP metadata; nothing is saved and nothing is fetched.</summary>
    public SamlMetadataPreview ParseMetadata(ParseSamlMetadata req) => SamlMetadata.Parse(req.MetadataXml).Preview;

    /// <summary>C-01 (2.2): the values the administrator gives to the identity provider.</summary>
    public async Task<SamlSpInfo> SpInfoAsync(Guid id, string baseUrl, CancellationToken ct = default)
    {
        var p = await db.Set<IdentityProvider>().SingleOrDefaultAsync(x => x.Id == id && x.Protocol == "saml2", ct) ?? throw new NotFoundException("Identity provider");
        return new SamlSpInfo(SamlProtocol.AcsUrl(baseUrl), p.ClientId, SamlProtocol.MetadataUrl(baseUrl, await OrgCodeAsync(ct)));
    }

    private static bool IsSaml(string? protocol) => protocol?.Trim().ToLowerInvariant() is "saml2" or "saml";

    private static void ApplyOidc(IdentityProvider p, SaveIdentityProvider req, ProviderClaims claims)
    {
        p.Name = req.Name.Trim();
        p.Issuer = req.Issuer.Trim();
        p.AuthorizationEndpoint = req.AuthorizationEndpoint.Trim();
        p.TokenEndpoint = req.TokenEndpoint!.Trim();
        p.JwksUri = req.JwksUri!.Trim();
        p.ClientId = req.ClientId!.Trim();
        p.ClaimMappings = claims.Write();
    }

    /// <summary>
    /// C-01 (2.2): validates and applies a SAML provider. The signing certificates come from the PEM field when given (the
    /// rollover path: up to two), otherwise from the pasted metadata; each must be RSA 2048+ or EC P-256+ and unexpired.
    /// The issuer and SSO URL default to the metadata's. The SP entityID defaults to {base}/saml/&lt;org code&gt;.
    /// </summary>
    private async Task ApplySamlAsync(IdentityProvider p, SaveIdentityProvider req, bool creating, bool allowPrivate, string? baseUrl, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        SamlMetadataPreview? meta = null;
        List<System.Security.Cryptography.X509Certificates.X509Certificate2> certs = [];
        var metadataXml = string.IsNullOrWhiteSpace(req.SamlMetadataXml) ? null : req.SamlMetadataXml.Trim();
        if (metadataXml is not null)
        {
            (meta, certs) = SamlMetadata.Parse(metadataXml); // 422 metadata_* when unreadable
        }

        if (!string.IsNullOrWhiteSpace(req.SamlIdpCertificates))
        {
            try
            {
                certs = SamlMetadata.ParsePem(req.SamlIdpCertificates);
                if (certs.Count == 0) errors["samlIdpCertificates"] = ["Paste the certificate in PEM form (-----BEGIN CERTIFICATE-----)."];
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                errors["samlIdpCertificates"] = ["A certificate cannot be read. Paste it in PEM form."];
            }
        }
        else if (metadataXml is null && !creating && p.SamlIdpCertificates is { } stored)
        {
            certs = SamlMetadata.ParsePem(stored); // an edit without new metadata keeps the stored certificates
        }

        if (certs.Count == 0 && !errors.ContainsKey("samlIdpCertificates")) errors["samlIdpCertificates"] = ["Paste the identity provider's metadata or its signing certificate."];
        else if (certs.Count > 2) errors["samlIdpCertificates"] = ["Keep to two signing certificates (the current one and its replacement)."];
        else
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var c in certs)
            {
                var problem = SamlMetadata.Problem(c, now);
                if (problem is not null)
                {
                    errors["samlIdpCertificates"] = [problem == "certificate_expired" ? "A signing certificate has expired." : "A signing certificate is too weak (RSA 2048 bits or EC P-256 at least)."];
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(req.Name)) errors["name"] = ["Enter a name."];
        else if (req.Name.Trim().Length > 120) errors["name"] = ["Keep the name to 120 characters."];
        var issuer = string.IsNullOrWhiteSpace(req.Issuer) ? meta?.EntityId : req.Issuer.Trim();
        if (string.IsNullOrWhiteSpace(issuer)) errors["issuer"] = ["Enter the IdP entityID."];
        else if (issuer.Length > 500) errors["issuer"] = ["Keep the IdP entityID to 500 characters."];
        var sso = string.IsNullOrWhiteSpace(req.AuthorizationEndpoint) ? meta?.SsoUrl : req.AuthorizationEndpoint.Trim();
        Url(errors, "authorizationEndpoint", sso, "the SSO URL", allowPrivate);
        var format = string.IsNullOrWhiteSpace(req.SamlNameIdFormat) ? SamlMetadata.PersistentFormat : req.SamlNameIdFormat.Trim();
        if (!SamlMetadata.NameIdFormats.Contains(format)) errors["samlNameIdFormat"] = ["Choose a NameID format from the list."];
        var skew = req.SamlClockSkewSeconds ?? 120;
        if (skew is < 0 or > 300) errors["samlClockSkewSeconds"] = ["Allow between 0 and 300 seconds of clock difference."];
        var spEntityId = string.IsNullOrWhiteSpace(req.ClientId)
            ? (creating ? SamlProtocol.DefaultSpEntityId(BaseUrl(baseUrl), await OrgCodeAsync(ct)) : p.ClientId)
            : req.ClientId.Trim();
        if (spEntityId.Length > 500) errors["clientId"] = ["Keep the SP entityID to 500 characters."];
        var emailClaim = string.IsNullOrWhiteSpace(req.EmailClaim) ? ProviderClaims.DefaultEmailClaim : req.EmailClaim.Trim();
        if (emailClaim.Length > 100) errors["emailClaim"] = ["Keep the attribute name to 100 characters."];
        if (req.Note is { Length: > 1000 }) errors["note"] = ["Keep the note to 1000 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);

        p.Protocol = "saml2";
        p.Name = req.Name.Trim();
        p.Issuer = issuer!;
        p.AuthorizationEndpoint = sso!.Trim();
        p.TokenEndpoint = null;
        p.JwksUri = null;
        p.ClientId = spEntityId;
        if (creating) p.ClientSecretEnc = _secrets.Protect(Encoding.UTF8.GetBytes(SamlNoSecret));
        p.SamlIdpCertificates = SamlMetadata.ToPem(certs);
        p.SamlNameIdFormat = format;
        if (metadataXml is not null) p.SamlMetadataXml = metadataXml;
        p.SamlClockSkewSeconds = skew;
        p.ClaimMappings = new ProviderClaims(ProviderClaims.DefaultScopes, emailClaim, req.LinkByVerifiedEmail ?? true).Write();
    }

    /// <summary>C-01: Notifications:PublicBaseUrl when configured, else the request's own scheme and host.</summary>
    private string BaseUrl(string? requestBase) =>
        config["Notifications:PublicBaseUrl"] is { Length: > 0 } b ? b.TrimEnd('/') : (requestBase ?? "https://localhost").TrimEnd('/');

    private async Task<string> OrgCodeAsync(CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        return await db.Database.SqlQuery<string>($"SELECT o.code AS \"Value\" FROM platform.organization o WHERE o.id = {org}").SingleAsync(ct);
    }

    /// <summary>R6f finding 11 (D84): whether this organization may use a provider on a private network (see <see cref="PrivateNetworkPolicy"/>).</summary>
    private async Task<bool> AllowPrivateAsync(CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var mode = await db.Database.SqlQuery<string>($"SELECT o.deployment_mode AS \"Value\" FROM platform.organization o WHERE o.id = {org}").SingleAsync(ct);
        return PrivateNetworkPolicy.Allowed(config, mode);
    }

    private static ProviderClaims Validate(SaveIdentityProvider req, bool creating, bool allowPrivate)
    {
        var errors = new Dictionary<string, string[]>();
        var protocol = string.IsNullOrWhiteSpace(req.Protocol) ? "oidc" : req.Protocol.Trim().ToLowerInvariant();
        if (protocol != "oidc") errors["protocol"] = ["Choose OpenID Connect or SAML 2.0."];
        if (string.IsNullOrWhiteSpace(req.Name)) errors["name"] = ["Enter a name."];
        else if (req.Name.Trim().Length > 120) errors["name"] = ["Keep the name to 120 characters."];
        Url(errors, "issuer", req.Issuer, "the issuer", allowPrivate);
        Url(errors, "authorizationEndpoint", req.AuthorizationEndpoint, "the authorization endpoint", allowPrivate);
        Url(errors, "tokenEndpoint", req.TokenEndpoint, "the token endpoint", allowPrivate);
        Url(errors, "jwksUri", req.JwksUri, "the JWKS address", allowPrivate);
        if (string.IsNullOrWhiteSpace(req.ClientId)) errors["clientId"] = ["Enter the client id."];
        else if (req.ClientId.Trim().Length > 200) errors["clientId"] = ["Keep the client id to 200 characters."];
        if (creating && string.IsNullOrEmpty(req.ClientSecret)) errors["clientSecret"] = ["Enter the client secret."];
        else if (req.ClientSecret is { Length: > 1000 }) errors["clientSecret"] = ["The client secret is too long."];
        var scopes = string.IsNullOrWhiteSpace(req.Scopes) ? ProviderClaims.DefaultScopes : string.Join(' ', req.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (!scopes.Split(' ').Contains("openid")) errors["scopes"] = ["The scopes must include openid."];
        else if (scopes.Length > 200) errors["scopes"] = ["Keep the scopes to 200 characters."];
        var emailClaim = string.IsNullOrWhiteSpace(req.EmailClaim) ? ProviderClaims.DefaultEmailClaim : req.EmailClaim.Trim();
        if (emailClaim.Length > 100) errors["emailClaim"] = ["Keep the claim name to 100 characters."];
        if (req.Note is { Length: > 1000 }) errors["note"] = ["Keep the note to 1000 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        return new ProviderClaims(scopes, emailClaim, req.LinkByVerifiedEmail ?? true);
    }

    /// <summary>Provider addresses are the licensee's configured outbound targets (PLT-04): absolute https only.</summary>
    private static void Url(Dictionary<string, string[]> errors, string key, string? value, string label, bool allowPrivate)
    {
        if (string.IsNullOrWhiteSpace(value)) errors[key] = [$"Enter {label}."];
        else if (value.Trim().Length > 500) errors[key] = [$"Keep {label} to 500 characters."];
        else if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) errors[key] = [$"Enter {label} as an https address."];
        else if (!allowPrivate && PrivateNetworkPolicy.IsLocalOrPrivateLiteral(u)) errors[key] = [$"Enter {label} as a public address; this organization cannot use a provider on a private or local network."];
    }

    private static string? Note(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    /// <summary>
    /// Audit snapshot: never the secret, only whether it changed (the writer also redacts any secret-named member). C-01: SAML
    /// certificates by SHA-256 fingerprint and expiry only, and the metadata only as present or absent (never the XML or a PEM).
    /// </summary>
    private static object Snapshot(IdentityProvider p, bool secretChanged) => p.Protocol == "saml2"
        ? new
        {
            p.Name, p.Protocol, p.Issuer, sso_url = p.AuthorizationEndpoint, sp_entity_id = p.ClientId, p.Enabled, p.AllowLocalSignin, claims = p.ClaimMappings,
            certificates = SamlMetadata.ParsePem(p.SamlIdpCertificates).Select(SamlMetadata.View).Select(c => new { fingerprint_sha256 = c.FingerprintSha256, not_after = c.NotAfter }).ToList(),
            name_id_format = p.SamlNameIdFormat, clock_skew_seconds = p.SamlClockSkewSeconds, metadata = p.SamlMetadataXml is null ? "absent" : "present",
        }
        : new
        {
            p.Name, p.Protocol, p.Issuer, p.AuthorizationEndpoint, p.TokenEndpoint, p.JwksUri, p.ClientId, p.Enabled, p.AllowLocalSignin,
            claims = p.ClaimMappings, client_secret = secretChanged ? "changed" : "unchanged",
        };

    private static IdentityProviderView View(IdentityProvider p)
    {
        var c = ProviderClaims.Read(p.ClaimMappings);
        var saml = p.Protocol == "saml2";
        return new IdentityProviderView(p.Id, p.Name, p.Protocol, p.Issuer, p.AuthorizationEndpoint, p.TokenEndpoint, p.JwksUri, p.ClientId, !saml && p.ClientSecretEnc.Length > 0,
            c.Scopes, c.EmailClaim, c.LinkByVerifiedEmail, p.Enabled, p.AllowLocalSignin, p.RowVersion, p.UpdatedAt,
            saml ? SamlMetadata.ParsePem(p.SamlIdpCertificates).Select(SamlMetadata.View).ToList() : null,
            saml ? p.SamlNameIdFormat : null, saml ? p.SamlClockSkewSeconds : null);
    }
}

/// <summary>Outcome of a single sign-on callback. Status: signed_in, refused, unavailable, failed.</summary>
public sealed record SsoOutcome(string Status, string? OrganizationCode, string? ReturnUrl, SessionIssued? Session = null);

/// <summary>
/// OpenID Connect sign-in (fn-idn-oidc-federation, PLT-14); the status covers SAML 2.0 too (C-01, whose round trip is
/// SamlSignInService, which reuses <see cref="MapAsync"/>). The callback maps the verified external identity to exactly
/// one existing active user of the organization the round trip started in: by an existing external identity link
/// (issuer subject), or by a verified email when the provider allows it (the link is then recorded). It never creates a
/// user (just-in-time provisioning off). Then the normal session is issued. Nothing is called on the provider unless
/// the organization configured and enabled it (PLT-04).
/// </summary>
public sealed class ExternalSignInService(
    AppDbContext db,
    ActorContext actor,
    IAuditWriter audit,
    IClock clock,
    SignInService signIn,
    IDataProtectionProvider protection,
    IEnumerable<IExternalLoginProvider> protocols,
    IConfiguration config)
{
    private readonly ITimeLimitedDataProtector _state = protection.CreateProtector(FederationPurposes.State).ToTimeLimitedDataProtector();
    private readonly IDataProtector _secrets = protection.CreateProtector(FederationPurposes.ClientSecret);
    private static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);

    public async Task<SsoStatus> StatusAsync(string? organization, CancellationToken ct = default)
    {
        var org = await signIn.ResolveOrganizationAsync(organization, ct);
        if (org is not { Status: "active" }) return new SsoStatus(false, null, true);
        return await InScopeAsync(org.Value.Id, async () =>
        {
            var p = await db.Set<IdentityProvider>().Where(x => x.Enabled).Select(x => new { x.Name, x.AllowLocalSignin }).FirstOrDefaultAsync(ct);
            return p is null ? new SsoStatus(false, null, true) : new SsoStatus(true, p.Name, p.AllowLocalSignin);
        }, ct);
    }

    /// <summary>Builds the provider address. No outbound call: the authorization endpoint is configured data.</summary>
    public async Task<SsoRedirect> StartAsync(SsoStartRequest req, string callbackUrl, string browserBinding, CancellationToken ct = default)
    {
        var org = await signIn.ResolveOrganizationAsync(req.Organization, ct);
        if (org is not { Status: "active" }) throw new NotFoundException("Sign-in provider");
        return await InScopeAsync(org.Value.Id, async () =>
        {
            var provider = await db.Set<IdentityProvider>().FirstOrDefaultAsync(x => x.Enabled && x.Protocol == "oidc", ct) ?? throw new NotFoundException("Sign-in provider");
            var nonce = Tokens.New();
            var verifier = Tokens.New();
            var state = _state.Protect(string.Join('|', org.Value.Id.ToString("N"), provider.Id.ToString("N"), nonce, verifier, browserBinding,
                Convert.ToBase64String(Encoding.UTF8.GetBytes(SafeReturn(req.ReturnUrl)))), StateLifetime);
            var url = Protocol(provider.Protocol).BuildChallengeUrl(Config(provider), new ExternalChallenge(state, nonce, verifier, callbackUrl));
            return new SsoRedirect(url);
        }, ct);
    }

    public async Task<SsoOutcome> CompleteAsync(string? state, ExternalCallback callback, string callbackUrl, string? browserBinding, IPAddress? source, CancellationToken ct = default)
    {
        string[] parts;
        try
        {
            parts = string.IsNullOrEmpty(state) ? [] : _state.Unprotect(state).Split('|');
        }
        catch (CryptographicException)
        {
            parts = [];
        }

        if (parts.Length != 6 || string.IsNullOrEmpty(browserBinding) || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(parts[4]), Encoding.ASCII.GetBytes(browserBinding)))
        {
            return new SsoOutcome("failed", null, null);
        }

        var orgId = Guid.ParseExact(parts[0], "N");
        var providerId = Guid.ParseExact(parts[1], "N");
        var returnUrl = Encoding.UTF8.GetString(Convert.FromBase64String(parts[5]));
        string? orgCode;
        bool allowPrivate;
        using (db.UnscopedRegistryRead())
        {
            var o = await db.Set<Organization>().Where(x => x.Id == orgId).Select(x => new { x.Code, x.Status, x.DeploymentMode }).SingleOrDefaultAsync(ct);
            if (o is null) return new SsoOutcome("failed", null, null);
            orgCode = o.Code;
            allowPrivate = PrivateNetworkPolicy.Allowed(config, o.DeploymentMode);
            if (o.Status != "active") return new SsoOutcome("refused", orgCode, null);
        }

        return await InScopeAsync(orgId, async () =>
        {
            actor.OrgId = orgId;
            actor.SourceAddress = source;
            actor.Source = "ui";
            // only an enabled provider of this organization: a disabled one is never called
            var provider = await db.Set<IdentityProvider>().SingleOrDefaultAsync(x => x.Id == providerId && x.Enabled && x.Protocol == "oidc", ct);
            if (provider is null) return new SsoOutcome("failed", orgCode, null);
            ExternalIdentity identity;
            try
            {
                identity = await Protocol(provider.Protocol).CompleteAsync(Config(provider) with { AllowPrivateNetwork = allowPrivate }, new ExternalChallenge(state!, parts[2], parts[3], callbackUrl), callback, ct);
            }
            catch (ExternalProviderUnavailableException)
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "identity_provider", provider.Id, null, new { reason = "provider_unavailable" }), ct);
                return new SsoOutcome("unavailable", orgCode, null);
            }
            catch (ExternalLoginRejectedException)
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "identity_provider", provider.Id, null, new { reason = "provider_response_rejected" }), ct);
                return new SsoOutcome("failed", orgCode, null);
            }

            var user = await MapAsync(provider, identity, ct);
            if (user is null || await signIn.HoldsExternalAccountAsync(user.Id, ct)) return new SsoOutcome("refused", orgCode, null); // F1560
            actor.ActorId = user.Id;
            actor.ActorKind = ActorKind.User;
            actor.ActorName = user.FullName;
            var session = await signIn.IssueSessionAsync(user, "staff", source, ct);
            return new SsoOutcome("signed_in", orgCode, returnUrl, session);
        }, ct);
    }

    /// <summary>
    /// PLT-14 AC1/AC3/AC4: exactly one existing active user of this organization, by link or by verified email; an
    /// unlinked identity, a deactivated user, or an identity linked only in another organization is refused.
    /// </summary>
    internal async Task<AppUser?> MapAsync(IdentityProvider provider, ExternalIdentity identity, CancellationToken ct)
    {
        var claims = ProviderClaims.Read(provider.ClaimMappings);
        var link = await db.Set<ExternalIdentityLink>().SingleOrDefaultAsync(l => l.IdentityProviderId == provider.Id && l.Subject == identity.Subject, ct);
        AppUser? user;
        if (link is not null)
        {
            user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == link.UserId, ct);
            if (user is null || user.Status != "active") return await RefuseAsync(provider, "user_inactive", user?.Id, ct);
        }
        else
        {
            if (!claims.LinkByVerifiedEmail || !identity.EmailVerified || string.IsNullOrWhiteSpace(identity.Email)) return await RefuseAsync(provider, "identity_not_linked", null, ct);
            var email = identity.Email.Trim().ToLowerInvariant();
            var matches = await db.Set<AppUser>().Where(u => u.EmailNormalized == email && u.Status == "active" && u.Id != SystemActor.Id).ToListAsync(ct);
            if (matches.Count != 1) return await RefuseAsync(provider, "identity_not_linked", null, ct);
            user = matches[0];
            if (await db.Set<ExternalIdentityLink>().AnyAsync(l => l.IdentityProviderId == provider.Id && l.UserId == user.Id, ct))
            {
                return await RefuseAsync(provider, "user_linked_to_another_identity", user.Id, ct); // one identity per user and provider
            }

            link = new ExternalIdentityLink { Id = Ids.New(), UserId = user.Id, IdentityProviderId = provider.Id, Subject = identity.Subject, LinkedAt = clock.UtcNow };
            db.Add(link);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("external_identity.linked", "app_user", user.Id, null,
                new { provider = provider.Name, subject = identity.Subject, by = "verified_email" }), ct);
        }

        link.LastSigninAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        return user;
    }

    private async Task<AppUser?> RefuseAsync(IdentityProvider provider, string reason, Guid? userId, CancellationToken ct)
    {
        await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, userId is null ? "identity_provider" : "app_user", userId ?? provider.Id, null,
            new { reason, method = "single_sign_on" }), ct);
        return null;
    }

    private IExternalLoginProvider Protocol(string protocol) =>
        protocols.LastOrDefault(p => p.Protocol == protocol) ?? throw new InvalidOperationException($"No sign-in implementation for {protocol}.");

    private ExternalProviderConfig Config(IdentityProvider p)
    {
        var c = ProviderClaims.Read(p.ClaimMappings);
        return new ExternalProviderConfig(p.Id, p.Protocol, p.Issuer, p.AuthorizationEndpoint, p.TokenEndpoint, p.JwksUri, p.ClientId,
            Encoding.UTF8.GetString(_secrets.Unprotect(p.ClientSecretEnc)), c.Scopes, c.EmailClaim);
    }

    /// <summary>Only a local path is accepted as the place to return to (no open redirect).</summary>
    public static string SafeReturn(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith('/') || url.StartsWith("//", StringComparison.Ordinal) || url.Contains('\\')) return "/";
        // CSE-R2-05: browsers drop tab, CR and LF while parsing a URL, so "/<TAB>/evil" would become "//evil": refuse any
        // control character, raw or percent-encoded, and re-check the decoded form
        var decoded = Uri.UnescapeDataString(url);
        return url.Any(char.IsControl) || decoded.Any(char.IsControl) || decoded.StartsWith("//", StringComparison.Ordinal) || decoded.Contains('\\') ? "/" : url;
    }

    private async Task<T> InScopeAsync<T>(Guid orgId, Func<Task<T>> work, CancellationToken ct)
    {
        await db.BeginTenantScopeAsync(orgId, ct);
        try
        {
            var result = await work();
            await db.CommitTenantScopeAsync(ct);
            return result;
        }
        catch
        {
            await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }
}

/// <summary>
/// The OpenID Connect implementation of <see cref="IExternalLoginProvider"/> (authorization code flow with PKCE and a
/// nonce), built on the protocol types of Microsoft.AspNetCore.Authentication.OpenIdConnect (OpenIdConnectMessage,
/// JsonWebKeySet, JsonWebTokenHandler). Endpoints are the organization's configured ones; no discovery document is
/// fetched. Outbound calls happen only in <see cref="CompleteAsync"/>, for an enabled provider, to its token endpoint
/// and JWKS address.
/// </summary>
public sealed class OidcExternalLoginProvider(IHttpClientFactory http) : IExternalLoginProvider
{
    public const string HttpClientName = "ww-oidc";

    public string Protocol => "oidc";

    public string BuildChallengeUrl(ExternalProviderConfig provider, ExternalChallenge challenge)
    {
        var message = new OpenIdConnectMessage
        {
            IssuerAddress = provider.AuthorizationEndpoint, ClientId = provider.ClientId, RedirectUri = challenge.CallbackUrl,
            ResponseType = OpenIdConnectResponseType.Code, Scope = provider.Scopes, State = challenge.State, Nonce = challenge.Nonce,
        };
        message.SetParameter("code_challenge", Challenge(challenge.CodeVerifier));
        message.SetParameter("code_challenge_method", "S256");
        return message.CreateAuthenticationRequestUrl();
    }

    public async Task<ExternalIdentity> CompleteAsync(ExternalProviderConfig provider, ExternalChallenge challenge, ExternalCallback callback, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(callback.Error)) throw new ExternalLoginRejectedException("The provider returned an error.");
        if (string.IsNullOrEmpty(callback.Code)) throw new ExternalLoginRejectedException("The provider returned no code.");
        var client = http.CreateClient(HttpClientName);

        var request = new OpenIdConnectMessage
        {
            ClientId = provider.ClientId, ClientSecret = provider.ClientSecret, Code = callback.Code, GrantType = OpenIdConnectGrantTypes.AuthorizationCode,
            RedirectUri = challenge.CallbackUrl,
        };
        request.SetParameter("code_verifier", challenge.CodeVerifier);
        var tokenRequest = new HttpRequestMessage(HttpMethod.Post, provider.TokenEndpoint) { Content = new FormUrlEncodedContent(request.Parameters) };
        tokenRequest.Options.Set(PrivateNetworkPolicy.AllowKey, provider.AllowPrivateNetwork);
        var tokenJson = await SendAsync(client, tokenRequest, ct);
        var idToken = new OpenIdConnectMessage(tokenJson).IdToken;
        if (string.IsNullOrEmpty(idToken)) throw new ExternalLoginRejectedException("The provider returned no identity token.");

        var jwksRequest = new HttpRequestMessage(HttpMethod.Get, provider.JwksUri);
        jwksRequest.Options.Set(PrivateNetworkPolicy.AllowKey, provider.AllowPrivateNetwork);
        var jwks = new JsonWebKeySet(await SendAsync(client, jwksRequest, ct));
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuer = provider.Issuer, ValidAudience = provider.ClientId, IssuerSigningKeys = jwks.GetSigningKeys(), ValidateLifetime = true,
        });
        if (!result.IsValid) throw new ExternalLoginRejectedException("The identity token is not valid.");
        string? Claim(string name) => result.Claims.TryGetValue(name, out var v) ? v?.ToString() : null;
        if (!string.Equals(Claim("nonce"), challenge.Nonce, StringComparison.Ordinal)) throw new ExternalLoginRejectedException("The identity token nonce does not match.");
        var subject = Claim("sub");
        if (string.IsNullOrEmpty(subject) || subject.Length > 255) throw new ExternalLoginRejectedException("The identity token has no usable subject.");
        var verified = string.Equals(Claim("email_verified"), "true", StringComparison.OrdinalIgnoreCase);
        return new ExternalIdentity(provider.Issuer, subject, Claim(provider.EmailClaim), verified);
    }

    private static async Task<string> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, ct);
        }
        catch (HttpRequestException)
        {
            throw new ExternalProviderUnavailableException("The provider could not be reached.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ExternalProviderUnavailableException("The provider did not answer in time.");
        }

        using (response)
        {
            if ((int)response.StatusCode >= 500) throw new ExternalProviderUnavailableException("The provider answered with a server error.");
            if (!response.IsSuccessStatusCode) throw new ExternalLoginRejectedException("The provider refused the request.");
            return await response.Content.ReadAsStringAsync(ct);
        }
    }

    private static string Challenge(string verifier) => Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
}

/// <summary>
/// Server-side request forgery guard for identity provider calls (R6f finding 11, D84; R6g items 1 and 9, D87). Rule: an
/// organization in hosted mode may not point its provider at a loopback, private (RFC 1918, RFC 4193, carrier-grade NAT),
/// link-local, multicast, reserved or unspecified address, including an IPv6 address that embeds one (IPv4-mapped,
/// IPv4-compatible, NAT64 64:ff9b::/96, 6to4 2002::/16); an installed organization may (a licensee's internal provider is
/// legitimate). The installation setting Identity:AllowPrivateIdentityProviders (true or false), when present, overrides
/// the mode default. Enforced three times: literal addresses and localhost are refused when the provider is saved; every
/// outbound call resolves the host and is refused before it is sent; and the connection itself is made only to addresses
/// checked at connect time (no DNS rebinding window). Identity provider endpoints must not redirect: redirects are never
/// followed (a 3xx answer is a refused request).
/// </summary>
public static class PrivateNetworkPolicy
{
    public const string SettingKey = "Identity:AllowPrivateIdentityProviders";

    public static readonly HttpRequestOptionsKey<bool> AllowKey = new("ww.allow_private_network");

    public static bool Allowed(IConfiguration config, string? deploymentMode) =>
        config.GetValue<bool?>(SettingKey) ?? string.Equals(deploymentMode, "installed", StringComparison.Ordinal);

    /// <summary>localhost names and literal addresses that are private (no name resolution at save time).</summary>
    public static bool IsLocalOrPrivateLiteral(Uri u) => IsLocalOrPrivateLiteral(u, IsPrivate);

    internal static bool IsLocalOrPrivateLiteral(Uri u, Func<IPAddress, bool> isPrivate) => PrivateAddresses.IsLocalOrPrivateHost(u.DnsSafeHost, isPrivate);

    /// <summary>Run 17 R4 (S17-3): the classification moved to SharedKernel <see cref="PrivateAddresses"/> (shared with the mail server check), unchanged.</summary>
    public static bool IsPrivate(IPAddress address) => PrivateAddresses.IsPrivate(address);

    /// <summary>
    /// The primary handler of the OIDC client (R6g item 1): never follows a redirect, and connects only after checking,
    /// at connect time, every address the host resolves to (unless the request allows private networks). The socket
    /// connects to the checked addresses, so a name that resolves differently a moment later is never used.
    /// No proxy (R6h CR3, D88): through a proxy the connect callback would check the proxy's address instead of the
    /// provider's, so identity provider calls are always direct (HTTPS_PROXY/HTTP_PROXY and an explicit proxy are ignored).
    /// </summary>
    public static SocketsHttpHandler CreatePrimaryHandler(Func<IPAddress, bool>? isPrivate = null)
    {
        var check = isPrivate ?? IsPrivate;
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectCallback = async (context, ct) =>
            {
                var allow = context.InitialRequestMessage.Options.TryGetValue(AllowKey, out var a) && a;
                var host = context.DnsEndPoint.Host;
                IPAddress[] addresses;
                try
                {
                    addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
                }
                catch (System.Net.Sockets.SocketException e)
                {
                    throw new HttpRequestException("The provider address could not be resolved.", e);
                }

                if (addresses.Length == 0 || (!allow && addresses.Any(check))) throw new HttpRequestException("The provider address is on a private or local network.");
                var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
                    return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
    }
}

/// <summary>
/// Outbound handler of the OIDC client (R6f finding 11): unless the request carries <see cref="PrivateNetworkPolicy.AllowKey"/>
/// set to true, the host is resolved and the call is refused (as an unreachable provider) when any address is private.
/// This check runs for every request, also one sent over a pooled connection; the connect-time check of
/// <see cref="PrivateNetworkPolicy.CreatePrimaryHandler"/> covers the connection itself (R6g item 1).
/// </summary>
public sealed class PrivateNetworkGuardHandler(Func<IPAddress, bool>? isPrivate = null) : DelegatingHandler
{
    private readonly Func<IPAddress, bool> _isPrivate = isPrivate ?? PrivateNetworkPolicy.IsPrivate;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!(request.Options.TryGetValue(PrivateNetworkPolicy.AllowKey, out var allow) && allow))
        {
            var uri = request.RequestUri ?? throw new HttpRequestException("No provider address.");
            if (PrivateNetworkPolicy.IsLocalOrPrivateLiteral(uri, _isPrivate)) throw new HttpRequestException("The provider address is on a private or local network.");
            IPAddress[] addresses;
            try
            {
                addresses = IPAddress.TryParse(uri.DnsSafeHost, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(uri.DnsSafeHost, cancellationToken);
            }
            catch (System.Net.Sockets.SocketException e)
            {
                throw new HttpRequestException("The provider address could not be resolved.", e);
            }

            if (addresses.Length == 0 || addresses.Any(_isPrivate)) throw new HttpRequestException("The provider address is on a private or local network.");
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
