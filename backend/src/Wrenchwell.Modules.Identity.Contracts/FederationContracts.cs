namespace Wrenchwell.Modules.Identity.Contracts;

// ---------- single sign-on providers (ref-idn-idp-config, PLT-14, PLT-45) ----------

/// <summary>An organization's identity provider. The client secret is never returned: only whether one is set.</summary>
public sealed record IdentityProviderView(
    Guid Id,
    string Name,
    string Protocol,
    string Issuer,
    string? AuthorizationEndpoint,
    string? TokenEndpoint,
    string? JwksUri,
    string ClientId,
    bool SecretSet,
    string Scopes,
    string EmailClaim,
    bool LinkByVerifiedEmail,
    bool Enabled,
    bool AllowLocalSignin,
    int RowVersion,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<SamlCertificateView>? SamlCertificates = null,
    string? SamlNameIdFormat = null,
    int? SamlClockSkewSeconds = null);

/// <summary>C-01: a signing certificate of a SAML identity provider as shown to administrators (fingerprint and expiry, never the PEM).</summary>
public sealed record SamlCertificateView(string FingerprintSha256, DateTimeOffset NotAfter);

/// <summary>C-01: what a pasted IdP metadata document yields (preview; nothing is saved).</summary>
public sealed record SamlMetadataPreview(string EntityId, string SsoUrl, IReadOnlyList<SamlCertificateView> Certificates, IReadOnlyList<string> NameIdFormats);

/// <summary>C-01: the service provider values an administrator gives to the identity provider.</summary>
public sealed record SamlSpInfo(string AcsUrl, string SpEntityId, string MetadataUrl);

public sealed record ParseSamlMetadata(string? MetadataXml);

/// <summary>
/// Add or edit a provider. ClientSecret null on edit keeps the stored secret; it is required on add for OpenID Connect.
/// C-01 (protocol "saml2"): the token, JWKS and secret fields are not used; ClientId is the SP entityID (empty: the default
/// {base}/saml/&lt;org code&gt;); the IdP certificates come from SamlIdpCertificates (PEM) or else from SamlMetadataXml.
/// </summary>
public sealed record SaveIdentityProvider(
    string Name,
    string? Protocol,
    string Issuer,
    string AuthorizationEndpoint,
    string? TokenEndpoint,
    string? JwksUri,
    string? ClientId,
    string? ClientSecret,
    string? Scopes,
    string? EmailClaim,
    bool? LinkByVerifiedEmail,
    bool AllowLocalSignin,
    int? RowVersion,
    string? Note,
    string? SamlMetadataXml = null,
    string? SamlIdpCertificates = null,
    string? SamlNameIdFormat = null,
    int? SamlClockSkewSeconds = null)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(SaveIdentityProvider);
}

public sealed record ProviderSwitch(int RowVersion, string? Note);

/// <summary>What the public sign-in screen needs: whether company sign-in is offered and whether local sign-in remains.</summary>
public sealed record SsoStatus(bool Enabled, string? ProviderName, bool AllowLocalSignin);

public sealed record SsoStartRequest(string? Organization, string? ReturnUrl);

public sealed record SsoRedirect(string RedirectUrl);

// ---------- the federation seam (OpenID Connect; SAML 2.0 is its own service, C-01) ----------

/// <summary>Configuration of one provider as the protocol implementation sees it (secret already decrypted).</summary>
public sealed record ExternalProviderConfig(
    Guid ProviderId,
    string Protocol,
    string Issuer,
    string? AuthorizationEndpoint,
    string? TokenEndpoint,
    string? JwksUri,
    string ClientId,
    string ClientSecret,
    string Scopes,
    string EmailClaim,
    bool AllowPrivateNetwork = false)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(ExternalProviderConfig);
}

/// <summary>Values bound into the round trip: the protected state, the nonce and the PKCE verifier.</summary>
public sealed record ExternalChallenge(string State, string Nonce, string CodeVerifier, string CallbackUrl);

/// <summary>The query of the provider's redirect back to the callback.</summary>
public sealed record ExternalCallback(string? Code, string? Error, string? ErrorDescription);

/// <summary>A verified external identity: subject at the issuer, and the email with whether the provider verified it.</summary>
public sealed record ExternalIdentity(string Issuer, string Subject, string? Email, bool EmailVerified);

/// <summary>One sign-in protocol (OpenID Connect today). Makes outbound calls only to the configured provider endpoints.</summary>
public interface IExternalLoginProvider
{
    string Protocol { get; }

    /// <summary>The address to send the browser to. Makes no outbound call.</summary>
    string BuildChallengeUrl(ExternalProviderConfig provider, ExternalChallenge challenge);

    /// <summary>Exchanges the code and validates the identity token. Throws <see cref="ExternalProviderUnavailableException"/> when the provider cannot be reached.</summary>
    Task<ExternalIdentity> CompleteAsync(ExternalProviderConfig provider, ExternalChallenge challenge, ExternalCallback callback, CancellationToken ct = default);
}

/// <summary>The provider did not answer or answered with a server error (PLT-14 AC2).</summary>
public sealed class ExternalProviderUnavailableException(string message) : Exception(message);

/// <summary>The provider answered but the response is not acceptable (bad token, wrong nonce, error from the provider).</summary>
public sealed class ExternalLoginRejectedException(string message) : Exception(message);

/// <summary>Data Protection purpose of identity provider client secrets (fn-plt-secrets-encryption).</summary>
public static class FederationPurposes
{
    public const string ClientSecret = "ww.idp.client_secret";
    public const string State = "ww.sso.state";
}
