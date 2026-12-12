using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>Which signature a SAML Response carries.</summary>
public enum SamlSigning
{
    /// <summary>The Assertion is signed (default).</summary>
    Assertion,

    /// <summary>The Response (which contains the Assertion) is signed, the Assertion is not.</summary>
    Response,

    /// <summary>No signature at all.</summary>
    None,

    /// <summary>The Assertion is signed by a certificate the service provider does not know.</summary>
    Foreign,
}

/// <summary>Options of one SAML Response (unset values follow the "valid" defaults).</summary>
public sealed record SamlResponseOptions
{
    public string? InResponseTo { get; init; }

    /// <summary>Omit InResponseTo everywhere (an unsolicited, IdP-initiated response).</summary>
    public bool Unsolicited { get; init; }

    public required string Destination { get; init; }

    /// <summary>SubjectConfirmationData Recipient; defaults to <see cref="Destination"/>.</summary>
    public string? Recipient { get; init; }

    public required string Audience { get; init; }

    public string Issuer { get; init; } = TestSamlIdp.EntityId;

    public required string NameId { get; init; }

    public string NameIdFormat { get; init; } = TestSamlIdp.PersistentFormat;

    /// <summary>Value of the email attribute; null leaves the attribute out.</summary>
    public string? Email { get; init; }

    public string EmailAttribute { get; init; } = "email";

    public DateTimeOffset? NotBefore { get; init; }

    public DateTimeOffset? NotOnOrAfter { get; init; }

    public SamlSigning Signing { get; init; } = SamlSigning.Assertion;

    /// <summary>A non-success top-level status (no Assertion is included), for example urn:oasis:names:tc:SAML:2.0:status:Responder.</summary>
    public string? FailureStatus { get; init; }

    /// <summary>Changes the NameID after signing (the signature no longer matches).</summary>
    public string? TamperNameIdAfterSigning { get; init; }

    /// <summary>A fixed Assertion ID (for replay checks); defaults to "_" plus random hex.</summary>
    public string? AssertionId { get; init; }

    /// <summary>Gate 4 CSE-R2-06: leave InResponseTo off the SubjectConfirmationData only (the Response keeps it).</summary>
    public bool OmitSubjectInResponseTo { get; init; }
}

/// <summary>
/// Run 2 Round D, C-01: a test identity provider (no network, nothing committed). The RSA 2048 self-signed signing certificate is
/// generated in memory when the class is first used; a second, foreign certificate signs the "signed by someone else" case.
/// Builds IdP metadata (one EntityDescriptor with an IDPSSODescriptor, HTTP-Redirect single sign-on at https://idp.qa.test/sso,
/// a signing KeyDescriptor, NameIDFormat persistent) and SAML 2.0 Responses for the HTTP-POST binding, signed with
/// System.Security.Cryptography.Xml (RSA-SHA256, exclusive canonicalization, enveloped signature). Never prints key material.
/// </summary>
public static class TestSamlIdp
{
    public const string EntityId = "https://idp.qa.test/saml";
    public const string SsoUrl = "https://idp.qa.test/sso";
    public const string PersistentFormat = "urn:oasis:names:tc:SAML:2.0:nameid-format:persistent";
    public const string RedirectBinding = "urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect";
    public const string PostBinding = "urn:oasis:names:tc:SAML:2.0:bindings:HTTP-POST";
    private const string Md = "urn:oasis:names:tc:SAML:2.0:metadata";
    private const string Samlp = "urn:oasis:names:tc:SAML:2.0:protocol";
    private const string Saml = "urn:oasis:names:tc:SAML:2.0:assertion";
    private const string Ds = "http://www.w3.org/2000/09/xmldsig#";

    private static readonly Lazy<X509Certificate2> SigningLazy = new(() => NewCertificate("CN=Wrenchwell QA Test IdP"));
    private static readonly Lazy<X509Certificate2> ForeignLazy = new(() => NewCertificate("CN=Someone Else IdP"));

    /// <summary>The IdP signing certificate (with its private key, in memory only).</summary>
    public static X509Certificate2 Signing => SigningLazy.Value;

    /// <summary>A certificate the service provider is never told about.</summary>
    public static X509Certificate2 Foreign => ForeignLazy.Value;

    public static X509Certificate2 NewCertificate(string subject, DateTimeOffset? notAfter = null)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var from = DateTimeOffset.UtcNow.AddDays(-1);
        using var cert = req.CreateSelfSigned(from, notAfter ?? DateTimeOffset.UtcNow.AddYears(2));
        // re-imported so that the private key is usable by SignedXml on every platform (ephemeral, never written to disk)
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
    }

    /// <summary>The public certificate as PEM (what an administrator may paste in samlIdpCertificates).</summary>
    public static string Pem(X509Certificate2 cert) => cert.ExportCertificatePem();

    /// <summary>SHA-256 of the DER certificate, lower-case hex without separators (compare after normalizing the server's format).</summary>
    public static string FingerprintSha256(X509Certificate2 cert) => Convert.ToHexStringLower(SHA256.HashData(cert.RawData));

    /// <summary>Lower-case hex with any ':' or space separators removed.</summary>
    public static string NormalizeFingerprint(string? value) =>
        (value ?? string.Empty).Replace(":", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    // ------------------------------------------------------------------------------------------------ metadata

    /// <summary>
    /// IdP metadata. Defaults: one EntityDescriptor, HTTP-Redirect SSO, the signing certificate, NameIDFormat persistent.
    /// </summary>
    public static string Metadata(
        string entityId = EntityId,
        string ssoUrl = SsoUrl,
        bool redirectBinding = true,
        bool postBinding = false,
        X509Certificate2? certificate = null,
        bool includeCertificate = true,
        int entities = 1,
        bool withDoctype = false)
    {
        var cert = certificate ?? Signing;
        string Entity(string id)
        {
            var sb = new StringBuilder();
            sb.Append($"<md:EntityDescriptor xmlns:md=\"{Md}\" entityID=\"{id}\">");
            sb.Append($"<md:IDPSSODescriptor WantAuthnRequestsSigned=\"false\" protocolSupportEnumeration=\"{Samlp}\">");
            if (includeCertificate)
            {
                sb.Append($"<md:KeyDescriptor use=\"signing\"><ds:KeyInfo xmlns:ds=\"{Ds}\"><ds:X509Data><ds:X509Certificate>");
                sb.Append(Convert.ToBase64String(cert.RawData));
                sb.Append("</ds:X509Certificate></ds:X509Data></ds:KeyInfo></md:KeyDescriptor>");
            }

            sb.Append($"<md:NameIDFormat>{PersistentFormat}</md:NameIDFormat>");
            if (redirectBinding) sb.Append($"<md:SingleSignOnService Binding=\"{RedirectBinding}\" Location=\"{ssoUrl}\"/>");
            if (postBinding) sb.Append($"<md:SingleSignOnService Binding=\"{PostBinding}\" Location=\"{ssoUrl}/post\"/>");
            sb.Append("</md:IDPSSODescriptor></md:EntityDescriptor>");
            return sb.ToString();
        }

        var body = entities == 1
            ? Entity(entityId)
            : $"<md:EntitiesDescriptor xmlns:md=\"{Md}\">" + string.Concat(Enumerable.Range(1, entities).Select(i => Entity(i == 1 ? entityId : $"{entityId}/{i}")).Select(e => e.Replace($" xmlns:md=\"{Md}\"", string.Empty, StringComparison.Ordinal))) + "</md:EntitiesDescriptor>";
        var doctype = withDoctype ? "<!DOCTYPE md:EntityDescriptor [<!ENTITY qa \"expanded\">]>" : string.Empty;
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + doctype + body;
    }

    // ------------------------------------------------------------------------------------------------ responses

    private static string Time(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    public static string NewId() => "_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>The Response XML (UTF-8 text) for the options.</summary>
    public static string ResponseXml(SamlResponseOptions o, out string assertionId)
    {
        var now = DateTimeOffset.UtcNow;
        var notBefore = o.NotBefore ?? now.AddMinutes(-1);
        var notOnOrAfter = o.NotOnOrAfter ?? now.AddMinutes(5);
        var irt = o.Unsolicited || o.InResponseTo is null ? string.Empty : $" InResponseTo=\"{o.InResponseTo}\"";
        assertionId = o.AssertionId ?? NewId();
        var status = o.FailureStatus ?? "urn:oasis:names:tc:SAML:2.0:status:Success";
        var sb = new StringBuilder();
        sb.Append($"<samlp:Response xmlns:samlp=\"{Samlp}\" xmlns:saml=\"{Saml}\" ID=\"{NewId()}\" Version=\"2.0\" IssueInstant=\"{Time(now)}\" Destination=\"{o.Destination}\"{irt}>");
        sb.Append($"<saml:Issuer>{o.Issuer}</saml:Issuer>");
        sb.Append($"<samlp:Status><samlp:StatusCode Value=\"{status}\"/></samlp:Status>");
        if (o.FailureStatus is null)
        {
            sb.Append($"<saml:Assertion ID=\"{assertionId}\" Version=\"2.0\" IssueInstant=\"{Time(now)}\">");
            sb.Append($"<saml:Issuer>{o.Issuer}</saml:Issuer>");
            sb.Append("<saml:Subject>");
            sb.Append($"<saml:NameID Format=\"{o.NameIdFormat}\">{System.Security.SecurityElement.Escape(o.NameId)}</saml:NameID>");
            sb.Append("<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\">");
            sb.Append($"<saml:SubjectConfirmationData{(o.OmitSubjectInResponseTo ? string.Empty : irt)} NotOnOrAfter=\"{Time(notOnOrAfter)}\" Recipient=\"{o.Recipient ?? o.Destination}\"/>");
            sb.Append("</saml:SubjectConfirmation></saml:Subject>");
            sb.Append($"<saml:Conditions NotBefore=\"{Time(notBefore)}\" NotOnOrAfter=\"{Time(notOnOrAfter)}\">");
            sb.Append($"<saml:AudienceRestriction><saml:Audience>{o.Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>");
            sb.Append($"<saml:AuthnStatement AuthnInstant=\"{Time(now)}\" SessionIndex=\"{NewId()}\"><saml:AuthnContext>");
            sb.Append("<saml:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</saml:AuthnContextClassRef>");
            sb.Append("</saml:AuthnContext></saml:AuthnStatement>");
            if (o.Email is not null)
            {
                sb.Append($"<saml:AttributeStatement><saml:Attribute Name=\"{o.EmailAttribute}\" NameFormat=\"urn:oasis:names:tc:SAML:2.0:attrname-format:basic\">");
                sb.Append($"<saml:AttributeValue>{System.Security.SecurityElement.Escape(o.Email)}</saml:AttributeValue></saml:Attribute></saml:AttributeStatement>");
            }

            sb.Append("</saml:Assertion>");
        }

        sb.Append("</samlp:Response>");

        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.LoadXml(sb.ToString());
        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("samlp", Samlp);
        ns.AddNamespace("saml", Saml);
        var response = (XmlElement)doc.DocumentElement!;
        var assertion = response.SelectSingleNode("saml:Assertion", ns) as XmlElement;
        switch (o.Signing)
        {
            case SamlSigning.Assertion when assertion is not null:
                Sign(assertion, Signing);
                break;
            case SamlSigning.Foreign when assertion is not null:
                Sign(assertion, Foreign);
                break;
            case SamlSigning.Response:
            case SamlSigning.Assertion or SamlSigning.Foreign when assertion is null:
                Sign(response, o.Signing == SamlSigning.Foreign ? Foreign : Signing);
                break;
        }

        if (o.TamperNameIdAfterSigning is { } tampered && assertion?.SelectSingleNode("saml:Subject/saml:NameID", ns) is XmlElement nameId) nameId.InnerText = tampered;
        return doc.OuterXml;
    }

    /// <summary>Base64 of the Response XML (the SAMLResponse form field of the HTTP-POST binding).</summary>
    public static string ResponseBase64(SamlResponseOptions o, out string assertionId) => Convert.ToBase64String(Encoding.UTF8.GetBytes(ResponseXml(o, out assertionId)));

    public static string ResponseBase64(SamlResponseOptions o) => ResponseBase64(o, out _);

    /// <summary>Enveloped RSA-SHA256 signature inserted right after the element's Issuer (SAML schema order).</summary>
    private static void Sign(XmlElement element, X509Certificate2 cert)
    {
        var doc = element.OwnerDocument;
        var id = element.GetAttribute("ID");
        var signed = new SignedXml(element) { SigningKey = cert.GetRSAPrivateKey() };
        signed.SignedInfo!.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
        signed.SignedInfo.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        var reference = new Reference("#" + id) { DigestMethod = SignedXml.XmlDsigSHA256Url };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigExcC14NTransform());
        signed.AddReference(reference);
        var keyInfo = new KeyInfo();
        keyInfo.AddClause(new KeyInfoX509Data(cert));
        signed.KeyInfo = keyInfo;
        signed.ComputeSignature();
        var signature = doc.ImportNode(signed.GetXml(), true);
        var issuer = element.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.LocalName == "Issuer");
        if (issuer is not null) element.InsertAfter(signature, issuer);
        else element.PrependChild(signature);
    }

    // ------------------------------------------------------------------------------------------------ AuthnRequest

    /// <summary>The AuthnRequest a redirect URL carries (SAMLRequest: raw DEFLATE then base64, HTTP-Redirect binding).</summary>
    public sealed record AuthnRequest(string Id, string? AssertionConsumerServiceUrl, string? Destination, string? Issuer, string RelayState, string Xml);

    public static AuthnRequest DecodeRedirect(string redirectUrl)
    {
        var uri = new Uri(redirectUrl);
        var q = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var samlRequest = q["SAMLRequest"] ?? throw new Xunit.Sdk.XunitException($"no SAMLRequest parameter in the redirect URL (parameters: {string.Join(", ", q.AllKeys)})");
        var relay = q["RelayState"] ?? throw new Xunit.Sdk.XunitException("no RelayState parameter in the redirect URL");
        using var input = new MemoryStream(Convert.FromBase64String(samlRequest));
        using var inflate = new DeflateStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(inflate, Encoding.UTF8);
        var xml = reader.ReadToEnd();
        var doc = new XmlDocument { XmlResolver = null };
        doc.LoadXml(xml);
        var root = doc.DocumentElement!;
        Assert.Equal("AuthnRequest", root.LocalName);
        var issuer = root.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.LocalName == "Issuer")?.InnerText;
        return new AuthnRequest(root.GetAttribute("ID"), NullIfEmpty(root.GetAttribute("AssertionConsumerServiceURL")), NullIfEmpty(root.GetAttribute("Destination")), issuer, relay, xml);
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;
}
