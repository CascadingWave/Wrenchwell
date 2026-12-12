using System.Collections.Specialized;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Xml;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.Schemas;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// C-01 (D1, Identity addendum 2.2): reading IdP metadata and signing certificates. The XML is parsed with DTDs prohibited,
/// no resolver and a size cap; metadata is pasted by the administrator, never fetched (no egress).
/// </summary>
public static class SamlMetadata
{
    public const int MaxMetadataChars = 512 * 1024;
    public const string RedirectBinding = "urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect";
    public const string PostBinding = "urn:oasis:names:tc:SAML:2.0:bindings:HTTP-POST";
    public const string PersistentFormat = "urn:oasis:names:tc:SAML:2.0:nameid-format:persistent";
    private const string Md = "urn:oasis:names:tc:SAML:2.0:metadata";
    private const string Ds = "http://www.w3.org/2000/09/xmldsig#";
    public static readonly string[] NameIdFormats =
    [
        PersistentFormat, "urn:oasis:names:tc:SAML:1.1:nameid-format:emailAddress", "urn:oasis:names:tc:SAML:1.1:nameid-format:unspecified",
    ];

    /// <summary>A safe XML document: no DTD, no external resolution, bounded size.</summary>
    public static XmlDocument Load(string xml, int maxChars)
    {
        if (xml.Length > maxChars) throw new XmlException("too large");
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = maxChars, IgnoreComments = true };
        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        doc.Load(reader);
        return doc;
    }

    public static (SamlMetadataPreview Preview, List<X509Certificate2> Certificates) Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) throw Invalid("metadata_invalid", "Paste the identity provider's metadata XML.");
        XmlDocument doc;
        try
        {
            doc = Load(xml.Trim(), MaxMetadataChars);
        }
        catch (XmlException)
        {
            throw Invalid("metadata_invalid", "The metadata is not valid XML (or contains a DTD, which is not accepted).");
        }

        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("md", Md);
        ns.AddNamespace("ds", Ds);
        var entities = doc.SelectNodes("//md:EntityDescriptor", ns)!;
        if (entities.Count == 0) throw Invalid("metadata_invalid", "The metadata has no EntityDescriptor.");
        if (entities.Count > 1) throw Invalid("metadata_multiple_entities", "The metadata describes more than one entity. Paste the metadata of your identity provider only.");
        var entity = (XmlElement)entities[0]!;
        var entityId = entity.GetAttribute("entityID");
        var idp = entity.SelectSingleNode("md:IDPSSODescriptor", ns) as XmlElement;
        if (string.IsNullOrWhiteSpace(entityId) || idp is null) throw Invalid("metadata_invalid", "The metadata does not describe an identity provider (IDPSSODescriptor).");
        var sso = idp.SelectNodes("md:SingleSignOnService", ns)!.Cast<XmlElement>().FirstOrDefault(e => e.GetAttribute("Binding") == RedirectBinding);
        if (sso is null || string.IsNullOrWhiteSpace(sso.GetAttribute("Location")))
        {
            throw Invalid("metadata_binding_unsupported", "The identity provider offers no HTTP-Redirect single sign-on service.");
        }

        var certs = new List<X509Certificate2>();
        foreach (XmlElement kd in idp.SelectNodes("md:KeyDescriptor", ns)!)
        {
            var use = kd.GetAttribute("use");
            if (use.Length > 0 && use != "signing") continue;
            foreach (XmlNode c in kd.SelectNodes(".//ds:X509Certificate", ns)!)
            {
                try
                {
                    certs.Add(X509CertificateLoader.LoadCertificate(Convert.FromBase64String(c.InnerText.Trim())));
                }
                catch (Exception ex) when (ex is FormatException or CryptographicException)
                {
                    throw Invalid("metadata_invalid", "A signing certificate in the metadata cannot be read.");
                }
            }
        }

        if (certs.Count == 0) throw Invalid("metadata_no_certificate", "The metadata has no signing certificate.");
        var formats = idp.SelectNodes("md:NameIDFormat", ns)!.Cast<XmlNode>().Select(n => n.InnerText.Trim()).Where(s => s.Length > 0).ToList();
        return (new SamlMetadataPreview(entityId, sso.GetAttribute("Location"), certs.Select(View).ToList(), formats), certs);
    }

    /// <summary>One or more PEM certificates (public only).</summary>
    public static List<X509Certificate2> ParsePem(string? pem)
    {
        var list = new List<X509Certificate2>();
        if (string.IsNullOrWhiteSpace(pem)) return list;
        const string begin = "-----BEGIN CERTIFICATE-----", end = "-----END CERTIFICATE-----";
        var at = 0;
        while ((at = pem.IndexOf(begin, at, StringComparison.Ordinal)) >= 0)
        {
            var stop = pem.IndexOf(end, at, StringComparison.Ordinal);
            if (stop < 0) break;
            list.Add(X509Certificate2.CreateFromPem(pem.AsSpan(at, stop + end.Length - at)));
            at = stop + end.Length;
        }

        return list;
    }

    public static string ToPem(IEnumerable<X509Certificate2> certs) => string.Join("\n", certs.Select(c => c.ExportCertificatePem()));

    public static SamlCertificateView View(X509Certificate2 c) => new(Convert.ToHexStringLower(SHA256.HashData(c.RawData)), new DateTimeOffset(c.NotAfter.ToUniversalTime()));

    /// <summary>REL-R7-2: the smallest accepted RSA key, in bits.</summary>
    private const int MinRsaKeyBits = 2048;

    /// <summary>REL-R7-2: the smallest accepted EC key (P-256), in bits.</summary>
    private const int MinEcKeyBits = 256;

    /// <summary>RSA 2048 bits or more, or EC P-256 or more, and not expired.</summary>
    public static string? Problem(X509Certificate2 c, DateTimeOffset now)
    {
        if (c.NotAfter.ToUniversalTime() <= now.UtcDateTime) return "certificate_expired";
        using var rsa = c.GetRSAPublicKey();
        if (rsa is not null) return rsa.KeySize >= MinRsaKeyBits ? null : "certificate_weak";
        using var ec = c.GetECDsaPublicKey();
        if (ec is not null) return ec.KeySize >= MinEcKeyBits ? null : "certificate_weak";
        return "certificate_weak";
    }

    private static CodedException Invalid(string code, string message) => new(422, code, message);
}

/// <summary>
/// C-01 (Identity addendum 2.3): the SP-initiated request and the protected RelayState. The RelayState holds the organization,
/// provider, request id, return URL and its issue time (Data Protection, 10 minutes on IClock); the browser cookie of OIDC is
/// not used because the IdP's cross-site POST does not carry a SameSite=Lax cookie.
/// </summary>
public static class SamlProtocol
{
    public const string RelayPurpose = "ww.saml.relaystate.v1";
    public static readonly TimeSpan RelayLifetime = TimeSpan.FromMinutes(10);

    public const string AcsPath = "/api/v1/auth/sso/saml/acs";

    public static string AcsUrl(string baseUrl) => baseUrl.TrimEnd('/') + "/api/v1/auth/sso/saml/acs";

    public static string MetadataUrl(string baseUrl, string orgCode) => baseUrl.TrimEnd('/') + "/api/v1/auth/sso/saml/metadata?org=" + Uri.EscapeDataString(orgCode);

    public static string DefaultSpEntityId(string baseUrl, string orgCode) => baseUrl.TrimEnd('/') + "/saml/" + orgCode;

    public sealed record Relay(Guid OrgId, Guid ProviderId, string RequestId, string ReturnUrl, DateTimeOffset IssuedAt, string BindingHash = "");

    /// <summary>CSE-R2-01: the round trip is bound to the browser that started it (cookie ww_saml; its SHA-256 is in the relay).</summary>
    public const string BindingCookie = "ww_saml";

    public static string BindingHash(string binding) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(binding)));

    public static string ProtectRelay(IDataProtectionProvider protection, Relay r) =>
        protection.CreateProtector(RelayPurpose).Protect(JsonSerializer.Serialize(r));

    /// <summary>The RelayState when it is intact and not older than 10 minutes on the given clock; otherwise null.</summary>
    public static Relay? ReadRelay(IDataProtectionProvider protection, IClock clock, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            var r = JsonSerializer.Deserialize<Relay>(protection.CreateProtector(RelayPurpose).Unprotect(value));
            if (r is null || clock.UtcNow - r.IssuedAt > RelayLifetime || r.IssuedAt > clock.UtcNow.AddMinutes(1)) return null;
            return r;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    /// <summary>The IdP address with the deflated AuthnRequest and the RelayState (no outbound call).</summary>
    public static string BuildRedirect(IdentityProvider provider, string acsUrl, string relayState, string requestId)
    {
        var config = new Saml2Configuration { Issuer = provider.ClientId, SingleSignOnDestination = new Uri(provider.AuthorizationEndpoint!) };
        var request = new Saml2AuthnRequest(config)
        {
            Id = new Microsoft.IdentityModel.Tokens.Saml2.Saml2Id(requestId),
            Destination = new Uri(provider.AuthorizationEndpoint!),
            AssertionConsumerServiceUrl = new Uri(acsUrl),
            NameIdPolicy = new NameIdPolicy { AllowCreate = false, Format = provider.SamlNameIdFormat ?? SamlMetadata.PersistentFormat },
        };
        var binding = new Saml2RedirectBinding { RelayState = relayState };
        binding.Bind(request);
        return binding.RedirectLocation.OriginalString;
    }

    /// <summary>128 random bits with the leading underscore an XML ID needs.</summary>
    public static string NewRequestId() => "_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>The SP metadata XML (entityID, the HTTP-POST ACS, WantAssertionsSigned).</summary>
    public static string SpMetadata(string spEntityId, string acsUrl, string nameIdFormat)
    {
        var x = new StringBuilder();
        x.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        x.Append("<md:EntityDescriptor xmlns:md=\"urn:oasis:names:tc:SAML:2.0:metadata\" entityID=\"").Append(SecurityElement(spEntityId)).Append("\">");
        x.Append("<md:SPSSODescriptor AuthnRequestsSigned=\"false\" WantAssertionsSigned=\"true\" protocolSupportEnumeration=\"urn:oasis:names:tc:SAML:2.0:protocol\">");
        x.Append("<md:NameIDFormat>").Append(SecurityElement(nameIdFormat)).Append("</md:NameIDFormat>");
        x.Append("<md:AssertionConsumerService Binding=\"").Append(SamlMetadata.PostBinding).Append("\" Location=\"").Append(SecurityElement(acsUrl)).Append("\" index=\"0\" isDefault=\"true\"/>");
        x.Append("</md:SPSSODescriptor></md:EntityDescriptor>");
        return x.ToString();
    }

    private static string SecurityElement(string s) => System.Security.SecurityElement.Escape(s) ?? string.Empty;
}

/// <summary>
/// C-01 (D1, D2; Identity addendum 2.3 to 2.5): the Assertion Consumer Service. Validation order: RelayState, a well-formed
/// single-assertion response with status Success, InResponseTo, Issuer, the signature (ITfoxtec, against the stored IdP
/// certificates only), the conditions and the bearer subject confirmation, replay (app.saml_assertion_seen), then the
/// existing link rules (no just-in-time users). No Wrenchwell second factor follows (the IdP is trusted, as for OIDC).
/// Every refusal is the same neutral outcome for the person; the reason is audited internally. No outbound call is made.
/// </summary>
public sealed class SamlSignInService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, IDataProtectionProvider protection,
    SignInService signIn, ExternalSignInService external)
{
    public const int MaxResponseBytes = 1024 * 1024;
    private const string Saml = "urn:oasis:names:tc:SAML:2.0:assertion";
    private const string Samlp = "urn:oasis:names:tc:SAML:2.0:protocol";
    private const string Ds = "http://www.w3.org/2000/09/xmldsig#";
    private const string Success = "urn:oasis:names:tc:SAML:2.0:status:Success";
    private const string Bearer = "urn:oasis:names:tc:SAML:2.0:cm:bearer";

    /// <summary>
    /// C-01 (2.3 steps 1-2): when the organization's enabled provider is SAML, the IdP address carrying the AuthnRequest and the
    /// protected RelayState; null when the enabled provider is not SAML (the OpenID Connect start handles it).
    /// </summary>
    public async Task<SsoRedirect?> TryStartAsync(SsoStartRequest req, string baseUrl, string binding, CancellationToken ct = default)
    {
        var org = await signIn.ResolveOrganizationAsync(req.Organization, ct);
        if (org is not { Status: "active" }) return null;
        return await InScopeAsync(org.Value.Id, async () =>
        {
            var provider = await db.Set<IdentityProvider>().FirstOrDefaultAsync(x => x.Enabled, ct);
            if (provider is not { Protocol: "saml2" }) return null;
            var requestId = SamlProtocol.NewRequestId();
            var relay = SamlProtocol.ProtectRelay(protection,
                new SamlProtocol.Relay(org.Value.Id, provider.Id, requestId, ExternalSignInService.SafeReturn(req.ReturnUrl), clock.UtcNow, SamlProtocol.BindingHash(binding)));
            return new SsoRedirect(SamlProtocol.BuildRedirect(provider, SamlProtocol.AcsUrl(baseUrl), relay, requestId));
        }, ct);
    }

    /// <summary>C-01 (2.2): the SP metadata of an organization with a SAML provider (enabled or not); null otherwise.</summary>
    public async Task<string?> SpMetadataAsync(string? organization, string baseUrl, CancellationToken ct = default)
    {
        var org = await signIn.ResolveOrganizationAsync(organization, ct);
        if (org is not { Status: "active" }) return null;
        return await InScopeAsync(org.Value.Id, async () =>
        {
            var provider = await db.Set<IdentityProvider>().Where(x => x.Protocol == "saml2").OrderByDescending(x => x.Enabled).FirstOrDefaultAsync(ct);
            return provider is null ? null : SamlProtocol.SpMetadata(provider.ClientId, SamlProtocol.AcsUrl(baseUrl), provider.SamlNameIdFormat ?? SamlMetadata.PersistentFormat);
        }, ct);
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

    public async Task<SsoOutcome> CompleteAsync(string? samlResponse, string? relayState, string acsUrl, string? binding, IPAddress? source, CancellationToken ct = default)
    {
        var relay = SamlProtocol.ReadRelay(protection, clock, relayState);
        if (relay is null) return new SsoOutcome("refused", null, null);
        string? orgCode;
        using (db.UnscopedRegistryRead())
        {
            var o = await db.Set<Organization>().Where(x => x.Id == relay.OrgId).Select(x => new { x.Code, x.Status }).SingleOrDefaultAsync(ct);
            if (o is null) return new SsoOutcome("refused", null, null);
            orgCode = o.Code;
            if (o.Status != "active") return new SsoOutcome("refused", orgCode, null);
        }

        await db.BeginTenantScopeAsync(relay.OrgId, ct);
        try
        {
            actor.OrgId = relay.OrgId;
            actor.SourceAddress = source;
            actor.Source = "ui";
            var outcome = await CompleteInScopeAsync(relay, orgCode, samlResponse, acsUrl, binding, source, ct);
            await db.CommitTenantScopeAsync(ct);
            return outcome;
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<SsoOutcome> CompleteInScopeAsync(SamlProtocol.Relay relay, string orgCode, string? samlResponse, string acsUrl, string? binding, IPAddress? source, CancellationToken ct)
    {
        // CSE-R2-01 (first check): the browser posting the answer is the one that started the sign-in
        if (string.IsNullOrEmpty(binding) || relay.BindingHash.Length == 0
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(SamlProtocol.BindingHash(binding)), Encoding.ASCII.GetBytes(relay.BindingHash)))
        {
            return await RefusedAsync(null, orgCode, "saml_browser_mismatch", ct);
        }

        var provider = await db.Set<IdentityProvider>().SingleOrDefaultAsync(x => x.Id == relay.ProviderId && x.Enabled && x.Protocol == "saml2", ct);
        if (provider is null) return await RefusedAsync(null, orgCode, "provider_unavailable", ct);

        // 2. well-formed, bounded, one assertion, status Success
        string xml;
        XmlDocument doc;
        try
        {
            if (string.IsNullOrWhiteSpace(samlResponse) || samlResponse.Length > MaxResponseBytes * 4 / 3 + 4) throw new FormatException();
            var bytes = Convert.FromBase64String(samlResponse);
            if (bytes.Length > MaxResponseBytes) throw new FormatException();
            xml = Encoding.UTF8.GetString(bytes);
            doc = SamlMetadata.Load(xml, MaxResponseBytes);
        }
        catch (Exception ex) when (ex is FormatException or XmlException or ArgumentException)
        {
            return await RefusedAsync(provider, orgCode, "saml_response_invalid", ct);
        }

        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("saml", Saml);
        ns.AddNamespace("samlp", Samlp);
        ns.AddNamespace("ds", Ds);
        var response = doc.DocumentElement;
        if (response is null || response.LocalName != "Response" || response.NamespaceURI != Samlp) return await RefusedAsync(provider, orgCode, "saml_response_invalid", ct);
        var status = (response.SelectSingleNode("samlp:Status/samlp:StatusCode", ns) as XmlElement)?.GetAttribute("Value");
        if (status != Success) return await RefusedAsync(provider, orgCode, "saml_not_success", ct, status);
        var assertions = doc.SelectNodes("//saml:Assertion", ns)!;
        if (assertions.Count != 1 || doc.SelectNodes("//saml:EncryptedAssertion", ns)!.Count > 0) return await RefusedAsync(provider, orgCode, "saml_response_invalid", ct);
        var assertion = (XmlElement)assertions[0]!;

        // 3. solicited only, by this request
        var inResponseTo = response.GetAttribute("InResponseTo");
        if (string.IsNullOrEmpty(inResponseTo) || !string.Equals(inResponseTo, relay.RequestId, StringComparison.Ordinal))
        {
            return await RefusedAsync(provider, orgCode, "saml_response_invalid", ct, "unsolicited");
        }

        // 4. issuer
        var issuer = (assertion.SelectSingleNode("saml:Issuer", ns)?.InnerText ?? response.SelectSingleNode("saml:Issuer", ns)?.InnerText)?.Trim();
        if (!string.Equals(issuer, provider.Issuer, StringComparison.Ordinal)) return await RefusedAsync(provider, orgCode, "saml_issuer_mismatch", ct);

        // 6 (read before the signature so each failure has its own reason): audience, recipient, time window
        var skew = TimeSpan.FromSeconds(provider.SamlClockSkewSeconds);
        var now = clock.UtcNow;
        var audiences = assertion.SelectNodes("saml:Conditions/saml:AudienceRestriction/saml:Audience", ns)!.Cast<XmlNode>().Select(n => n.InnerText.Trim()).ToList();
        if (!audiences.Contains(provider.ClientId, StringComparer.Ordinal)) return await RefusedAsync(provider, orgCode, "saml_audience_mismatch", ct);
        var confirmation = assertion.SelectNodes("saml:Subject/saml:SubjectConfirmation", ns)!.Cast<XmlElement>().FirstOrDefault(e => e.GetAttribute("Method") == Bearer);
        var data = confirmation?.SelectSingleNode("saml:SubjectConfirmationData", ns) as XmlElement;
        if (data is null || !string.Equals(data.GetAttribute("Recipient"), acsUrl, StringComparison.Ordinal)
            || (response.HasAttribute("Destination") && !string.Equals(response.GetAttribute("Destination"), acsUrl, StringComparison.Ordinal)))
        {
            return await RefusedAsync(provider, orgCode, "saml_recipient_mismatch", ct);
        }

        // CSE-R2-06: the signed assertion itself must name this request (the Response element may be unsigned)
        if (!string.Equals(data.GetAttribute("InResponseTo"), relay.RequestId, StringComparison.Ordinal))
        {
            return await RefusedAsync(provider, orgCode, "saml_response_invalid", ct, "subject_in_response_to");
        }

        var conditions = assertion.SelectSingleNode("saml:Conditions", ns) as XmlElement;
        var notBefore = Instant(conditions?.GetAttribute("NotBefore"));
        var notOnOrAfter = Instant(conditions?.GetAttribute("NotOnOrAfter"));
        var confirmUntil = Instant(data.GetAttribute("NotOnOrAfter"));
        if ((notBefore is { } nb && now + skew < nb) || (notOnOrAfter is { } na && now - skew >= na) || (confirmUntil is { } cu && now - skew >= cu) || notOnOrAfter is null)
        {
            return await RefusedAsync(provider, orgCode, "saml_expired", ct);
        }

        // 5. the signature, by ITfoxtec against the stored certificates only (never one from the message)
        if (doc.SelectNodes("//ds:Signature", ns)!.Count == 0) return await RefusedAsync(provider, orgCode, "saml_signature_invalid", ct, "unsigned");
        ClaimsIdentity identity;
        try
        {
            identity = Validate(provider, samlResponse!, relayStateFor: null, acsUrl);
        }
        catch (Exception)
        {
            // any failure of the library's checks (signature, reference, algorithm, token) is a refused signature
            return await RefusedAsync(provider, orgCode, "saml_signature_invalid", ct);
        }

        // 7. replay: the request (single-use RelayState) and the assertion id
        var assertionId = assertion.GetAttribute("ID");
        if (string.IsNullOrEmpty(assertionId)) return await RefusedAsync(provider, orgCode, "saml_response_invalid", ct);
        if (!await RememberAsync(provider, SamlAssertionSeen.KindRequest, relay.RequestId, relay.IssuedAt + SamlProtocol.RelayLifetime + skew, ct)
            || !await RememberAsync(provider, SamlAssertionSeen.KindAssertion, assertionId, (notOnOrAfter ?? now) + skew, ct))
        {
            return await RefusedAsync(provider, orgCode, "saml_replayed", ct);
        }

        // 8. subject from the validated token (not from the pre-read XML)
        var subject = identity.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var emailClaim = ProviderClaims.Read(provider.ClaimMappings).EmailClaim;
        var email = identity.Claims.FirstOrDefault(c => c.Type == emailClaim || c.Type.EndsWith("/" + emailClaim, StringComparison.Ordinal))?.Value
            ?? identity.FindFirst(ClaimTypes.Email)?.Value;
        if (string.IsNullOrWhiteSpace(subject)) return await RefusedAsync(provider, orgCode, "saml_no_identity", ct);

        // the email of an assertion signed by the organization's own IdP counts as verified for linking (spec 2.3 step 6)
        var user = await external.MapAsync(provider, new ExternalIdentity(provider.Issuer, subject, email, EmailVerified: !string.IsNullOrWhiteSpace(email)), ct);
        if (user is null || await signIn.HoldsExternalAccountAsync(user.Id, ct)) return new SsoOutcome("refused", orgCode, null); // F1560
        actor.ActorId = user.Id;
        actor.ActorKind = ActorKind.User;
        actor.ActorName = user.FullName;
        var session = await signIn.IssueSessionAsync(user, "staff", source, ct);
        await audit.WriteAsync(new AuditEntry("external_identity.signed_in", "app_user", user.Id, null, new { protocol = "saml2", provider = provider.Name }), ct);
        return new SsoOutcome("signed_in", orgCode, relay.ReturnUrl, session);
    }

    /// <summary>ITfoxtec validation of the response or assertion signature and the SAML token, against the stored certificates.</summary>
    private static ClaimsIdentity Validate(IdentityProvider provider, string samlResponse, string? relayStateFor, string acsUrl)
    {
        var config = new Saml2Configuration
        {
            Issuer = provider.ClientId,
            AllowedIssuer = provider.Issuer,
            CertificateValidationMode = System.ServiceModel.Security.X509CertificateValidationMode.None, // the stored certificates are the trust anchor
            RevocationMode = X509RevocationMode.NoCheck,
            AudienceRestricted = true,
            DetectReplayedTokens = false, // replay is the app.saml_assertion_seen table (shared by every instance), not a process cache
        };
        config.AllowedAudienceUris.Add(provider.ClientId);
        foreach (var c in SamlMetadata.ParsePem(provider.SamlIdpCertificates)) config.SignatureValidationCertificates.Add(c);
        var form = new NameValueCollection { ["SAMLResponse"] = samlResponse };
        if (relayStateFor is not null) form["RelayState"] = relayStateFor;
        var request = new ITfoxtec.Identity.Saml2.Http.HttpRequest { Method = "POST", Form = form, Query = new NameValueCollection() };
        var authn = new Saml2AuthnResponse(config);
        var binding = new Saml2PostBinding();
        binding.ReadSamlResponse(request, authn);
        binding.Unbind(request, authn);
        if (authn.Status != Saml2StatusCodes.Success) throw new InvalidOperationException("status");
        return authn.ClaimsIdentity;
    }

    /// <summary>
    /// Records a seen request or assertion id; false when it was already there (a replay). ON CONFLICT keeps the tenant
    /// transaction usable for the refusal's audit row (a failed INSERT would abort it). Technical rows: the system actor.
    /// </summary>
    private async Task<bool> RememberAsync(IdentityProvider provider, string kind, string value, DateTimeOffset expires, CancellationToken ct)
    {
        var v = value.Length > 256 ? value[..256] : value;
        var now = clock.UtcNow;
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO app.saml_assertion_seen (org_id, id, identity_provider_id, kind, value, expires_at, seen_at, created_by, updated_by)
            VALUES ({provider.OrgId}, {Ids.New()}, {provider.Id}, {kind}, {v}, {expires}, {now}, {SystemActor.Id}, {SystemActor.Id})
            ON CONFLICT ON CONSTRAINT uq_saml_assertion_seen DO NOTHING
            """, ct);
        return inserted == 1;
    }

    private async Task<SsoOutcome> RefusedAsync(IdentityProvider? provider, string orgCode, string reason, CancellationToken ct, string? detail = null)
    {
        await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "identity_provider", provider?.Id ?? Guid.Empty, null,
            new { reason, method = "saml2", detail }), ct);
        return new SsoOutcome("refused", orgCode, null);
    }

    private static DateTimeOffset? Instant(string? value) =>
        DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
}
