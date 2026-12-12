using System.IO.Compression;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round D, C-01: the test IdP is itself checked (no product code involved), so a red SAML test means the product, not the
/// harness. The signed Assertion/Response verifies against the IdP certificate with SignedXml; the foreign one does not; a
/// tampered NameID breaks the signature; an unsigned response carries no Signature; metadata parses with DTD processing off;
/// a redirect URL round-trips through <see cref="TestSamlIdp.DecodeRedirect"/>.
/// </summary>
public sealed class TestSamlIdpSelfTests
{
    private static SamlResponseOptions Options() => new()
    {
        InResponseTo = "_req1", Destination = "http://localhost/api/v1/auth/sso/saml/acs", Audience = "http://localhost/saml/qa", NameId = "qa-nameid", Email = "qa@qa.test",
    };

    private static (XmlDocument Doc, XmlNamespaceManager Ns) Load(string xml)
    {
        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.LoadXml(xml);
        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("samlp", "urn:oasis:names:tc:SAML:2.0:protocol");
        ns.AddNamespace("saml", "urn:oasis:names:tc:SAML:2.0:assertion");
        ns.AddNamespace("ds", "http://www.w3.org/2000/09/xmldsig#");
        return (doc, ns);
    }

    /// <summary>Checks the Signature that is a direct child of the element against the IdP certificate.</summary>
    private static bool VerifiesWithIdpCertificate(XmlElement signedElement, XmlNamespaceManager ns)
    {
        var sig = signedElement.SelectSingleNode("ds:Signature", ns) as XmlElement;
        if (sig is null) return false;
        var signed = new SignedXml(signedElement);
        signed.LoadXml(sig);
        return signed.CheckSignature(TestSamlIdp.Signing, verifySignatureOnly: true);
    }

    [Fact]
    public void C01_TestIdp_SignedAssertion_VerifiesOnlyWithIdpCertificate()
    {
        var (doc, ns) = Load(TestSamlIdp.ResponseXml(Options(), out var id));
        var assertion = (XmlElement)doc.SelectSingleNode("/samlp:Response/saml:Assertion", ns)!;
        Assert.Equal(id, assertion.GetAttribute("ID"));
        Assert.True(VerifiesWithIdpCertificate(assertion, ns));
        Assert.Equal("Issuer", assertion.ChildNodes.OfType<XmlElement>().First().LocalName); // schema order: Issuer, then Signature
        Assert.Equal("Signature", assertion.ChildNodes.OfType<XmlElement>().Skip(1).First().LocalName);

        var (fdoc, fns) = Load(TestSamlIdp.ResponseXml(Options() with { Signing = SamlSigning.Foreign }, out _));
        Assert.False(VerifiesWithIdpCertificate((XmlElement)fdoc.SelectSingleNode("/samlp:Response/saml:Assertion", fns)!, fns));

        var (tdoc, tns) = Load(TestSamlIdp.ResponseXml(Options() with { TamperNameIdAfterSigning = "someone-else" }, out _));
        Assert.False(VerifiesWithIdpCertificate((XmlElement)tdoc.SelectSingleNode("/samlp:Response/saml:Assertion", tns)!, tns));

        var (udoc, uns) = Load(TestSamlIdp.ResponseXml(Options() with { Signing = SamlSigning.None }, out _));
        Assert.Null(udoc.SelectSingleNode("//ds:Signature", uns));
    }

    [Fact]
    public void C01_TestIdp_SignedResponse_VerifiesAndAssertionIsUnsigned()
    {
        var (doc, ns) = Load(TestSamlIdp.ResponseXml(Options() with { Signing = SamlSigning.Response }, out _));
        Assert.True(VerifiesWithIdpCertificate(doc.DocumentElement!, ns));
        Assert.Null(doc.SelectSingleNode("/samlp:Response/saml:Assertion/ds:Signature", ns));
    }

    [Fact]
    public void C01_TestIdp_OptionsLandInTheXml()
    {
        var (doc, ns) = Load(TestSamlIdp.ResponseXml(Options() with { Unsolicited = true }, out _));
        Assert.Empty(doc.DocumentElement!.GetAttribute("InResponseTo"));
        var (d2, n2) = Load(TestSamlIdp.ResponseXml(Options() with { FailureStatus = "urn:oasis:names:tc:SAML:2.0:status:Responder" }, out _));
        Assert.Null(d2.SelectSingleNode("/samlp:Response/saml:Assertion", n2));
        var (d3, n3) = Load(TestSamlIdp.ResponseXml(Options(), out _));
        Assert.Equal("_req1", d3.DocumentElement!.GetAttribute("InResponseTo"));
        Assert.Equal("http://localhost/saml/qa", d3.SelectSingleNode("//saml:Audience", n3)!.InnerText);
        Assert.Equal("qa@qa.test", d3.SelectSingleNode("//saml:Attribute[@Name='email']/saml:AttributeValue", n3)!.InnerText);
        Assert.DoesNotContain("PRIVATE", Encoding.UTF8.GetString(Convert.FromBase64String(TestSamlIdp.ResponseBase64(Options()))), StringComparison.Ordinal);
    }

    [Fact]
    public void C01_TestIdp_MetadataShapes()
    {
        var doc = new XmlDocument { XmlResolver = null };
        doc.LoadXml(TestSamlIdp.Metadata());
        Assert.Equal("EntityDescriptor", doc.DocumentElement!.LocalName);
        Assert.Contains(Convert.ToBase64String(TestSamlIdp.Signing.RawData), doc.OuterXml, StringComparison.Ordinal);
        doc.LoadXml(TestSamlIdp.Metadata(entities: 2));
        Assert.Equal(2, doc.GetElementsByTagName("EntityDescriptor", "urn:oasis:names:tc:SAML:2.0:metadata").Count);
        Assert.DoesNotContain("HTTP-Redirect", TestSamlIdp.Metadata(redirectBinding: false, postBinding: true), StringComparison.Ordinal);
        Assert.DoesNotContain("X509Certificate", TestSamlIdp.Metadata(includeCertificate: false), StringComparison.Ordinal);
        Assert.Throws<XmlException>(() =>
        {
            using var reader = XmlReader.Create(new StringReader(TestSamlIdp.Metadata(withDoctype: true)), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            while (reader.Read())
            {
            }
        });
        Assert.Equal(64, TestSamlIdp.FingerprintSha256(TestSamlIdp.Signing).Length);
        Assert.Equal("aabb", TestSamlIdp.NormalizeFingerprint("AA:BB"));
    }

    [Fact]
    public void C01_TestIdp_DecodesARedirectAuthnRequest()
    {
        const string xml = "<samlp:AuthnRequest xmlns:samlp=\"urn:oasis:names:tc:SAML:2.0:protocol\" xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\" ID=\"_abc\" Version=\"2.0\" Destination=\"https://idp.qa.test/sso\" AssertionConsumerServiceURL=\"http://localhost/api/v1/auth/sso/saml/acs\"><saml:Issuer>http://localhost/saml/qa</saml:Issuer></samlp:AuthnRequest>";
        using var ms = new MemoryStream();
        using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(Encoding.UTF8.GetBytes(xml));
        var url = $"{TestSamlIdp.SsoUrl}?SAMLRequest={Uri.EscapeDataString(Convert.ToBase64String(ms.ToArray()))}&RelayState=rs-1";
        var r = TestSamlIdp.DecodeRedirect(url);
        Assert.Equal("_abc", r.Id);
        Assert.Equal("http://localhost/api/v1/auth/sso/saml/acs", r.AssertionConsumerServiceUrl);
        Assert.Equal(TestSamlIdp.SsoUrl, r.Destination);
        Assert.Equal("http://localhost/saml/qa", r.Issuer);
        Assert.Equal("rs-1", r.RelayState);
    }
}
