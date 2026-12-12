using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round D, C-01: SAML 2.0 single sign-on, service-provider initiated (Identity addendum section 2; decisions D1, D2). The
/// identity provider is <see cref="TestSamlIdp"/> (self-signed certificate generated in the test; no network). Contract read here:
/// admin routes /api/v1/identity-providers (protocol "saml2"), /saml/parse-metadata, /{id}/saml-sp-info; public routes
/// /api/v1/auth/sso/status, /start (redirect with SAMLRequest and RelayState), /saml/metadata and the ACS
/// POST /api/v1/auth/sso/saml/acs (form-encoded, no XSRF header, cross-site Origin) answering 303: success to the return URL with
/// the session cookie and the ww_enrol cookie cleared; failure to /sign-in?org=&lt;code&gt;&amp;sso=&lt;code&gt; without a session.
/// Refusals write security.sign_in_failed with an internal reason (spec 2.5 codes); the user-facing sso value is the same for
/// unsigned, foreign-signed, unlinked and deactivated. The replay table app.saml_assertion_seen is the Database Engineer's (M027);
/// it is only read here, as the superuser.
/// </summary>
public sealed class SamlSignInTests(TestDatabase fx)
{
    private const string AcsPath = "/api/v1/auth/sso/saml/acs";
    private const string ForeignOrigin = "https://idp.qa.test";
    private const string ProviderName = "Contoso SAML";
    private const string ReturnUrl = "/admin/users";

    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    // ------------------------------------------------------------------------------------------------ provider helpers

    private static object SamlProvider(string? metadata = null, string? clientId = "", bool linkByVerifiedEmail = true, int? rowVersion = null, string name = ProviderName,
        string? certificatesPem = null, string note = "QA SAML provider") => new
    {
        name, protocol = "saml2", samlMetadataXml = metadata ?? TestSamlIdp.Metadata(), samlIdpCertificates = certificatesPem, issuer = TestSamlIdp.EntityId,
        authorizationEndpoint = TestSamlIdp.SsoUrl, clientId, samlNameIdFormat = TestSamlIdp.PersistentFormat, emailClaim = "email", linkByVerifiedEmail,
        allowLocalSignin = true, samlClockSkewSeconds = 120, rowVersion, note,
    };

    private sealed record Sp(string Id, string AcsUrl, string SpEntityId, string MetadataUrl);

    /// <summary>Creates and enables the organization's SAML provider; returns its SP information.</summary>
    private static async Task<Sp> EnabledSamlProviderAsync(ApiClient admin, bool linkByVerifiedEmail = true)
    {
        var p = await Ok(await admin.PostAsync("/api/v1/identity-providers", SamlProvider(linkByVerifiedEmail: linkByVerifiedEmail)));
        Assert.Equal("saml2", (string?)p["protocol"]);
        var id = (string)p["id"]!;
        await Ok(await admin.PostAsync($"/api/v1/identity-providers/{id}/enable", new { rowVersion = (int)p["rowVersion"]!, note = "Go live" }));
        var info = await Ok(await admin.GetAsync($"/api/v1/identity-providers/{id}/saml-sp-info"));
        return new Sp(id, (string)info["acsUrl"]!, (string)info["spEntityId"]!, (string)info["metadataUrl"]!);
    }

    /// <summary>
    /// The browser that started each sign-in, by its RelayState (Gate 4 CSE-R2-01): the ACS POST is sent from a copy of that
    /// browser's cookie jar, as a real browser does (the IdP's cross-site form POST carries the SameSite=None ww_saml cookie the
    /// start set). A copy per POST keeps the replay and mismatch tests meaningful (each POST arrives with the start's cookie).
    /// </summary>
    private readonly Dictionary<string, (ApiClient Browser, WebApplicationFactory<Program> Host)> _starters = new(StringComparer.Ordinal);

    /// <summary>POST /auth/sso/start in a fresh browser; returns the decoded AuthnRequest (with the RelayState) and the redirect URL.</summary>
    private async Task<(TestSamlIdp.AuthnRequest Request, string RedirectUrl)> StartAsync(string org, WebApplicationFactory<Program>? host = null)
    {
        var (req, url, _, _) = await StartInBrowserAsync(org, host);
        return (req, url);
    }

    /// <summary>As <see cref="StartAsync"/>, also returning the starting browser and the Set-Cookie headers of the start answer.</summary>
    private async Task<(TestSamlIdp.AuthnRequest Request, string RedirectUrl, ApiClient Browser, IReadOnlyList<string> SetCookies)> StartInBrowserAsync(string org,
        WebApplicationFactory<Program>? host = null)
    {
        var browser = new ApiClient(host ?? fx.Api);
        var res = await browser.PostAsync("/api/v1/auth/sso/start", new { organization = org, returnUrl = ReturnUrl });
        var setCookies = res.Headers.TryGetValues("Set-Cookie", out var sc) ? sc.ToList() : [];
        var start = await Ok(res);
        var url = (string)start["redirectUrl"]!;
        var req = TestSamlIdp.DecodeRedirect(url);
        _starters[req.RelayState] = (browser, host ?? fx.Api);
        return (req, url, browser, setCookies);
    }

    private static SamlResponseOptions Valid(Sp sp, TestSamlIdp.AuthnRequest req, string nameId, string? email) => new()
    {
        InResponseTo = req.Id, Destination = sp.AcsUrl, Audience = sp.SpEntityId, NameId = nameId, Email = email,
    };

    private sealed record AcsResult(HttpStatusCode Status, string Location, ApiClient Browser, IReadOnlyList<string> SetCookies)
    {
        public string? Sso => Location.Contains("sso=", StringComparison.Ordinal) ? System.Web.HttpUtility.ParseQueryString(Location[(Location.IndexOf('?') + 1)..])["sso"] : null;
    }

    /// <summary>
    /// The IdP's auto-submitted form: a cross-site POST (Origin of the IdP, no XSRF cookie or header, form-encoded). It is sent from a
    /// copy of the browser that started the sign-in with this RelayState (see <see cref="_starters"/>), or from <paramref name="from"/>
    /// when given (another browser), or from a fresh browser when the RelayState is unknown. The browser's jar keeps whatever the
    /// answer sets, so the same client can then call the API with the session.
    /// </summary>
    private async Task<AcsResult> PostAcsAsync(string? samlResponse, string? relayState, WebApplicationFactory<Program>? host = null, ApiClient? from = null)
    {
        var factory = host ?? fx.Api;
        var browser = from
            ?? (relayState is not null && _starters.TryGetValue(relayState, out var s) ? s.Browser.Clone(factory) : new ApiClient(factory));
        browser.DropCookie("XSRF-TOKEN");
        browser.Headers["Origin"] = ForeignOrigin;
        var fields = new List<KeyValuePair<string, string>>();
        if (samlResponse is not null) fields.Add(new("SAMLResponse", samlResponse));
        if (relayState is not null) fields.Add(new("RelayState", relayState));
        var res = await browser.SendAsync(HttpMethod.Post, AcsPath, new FormUrlEncodedContent(fields), echoXsrf: false);
        browser.Headers.Remove("Origin");
        var cookies = res.Headers.TryGetValues("Set-Cookie", out var sc) ? sc.ToList() : [];
        return new AcsResult(res.StatusCode, res.Headers.Location?.OriginalString ?? string.Empty, browser, cookies);
    }

    private static void AssertSignedIn(AcsResult r)
    {
        Assert.True(r.Status == HttpStatusCode.SeeOther, $"ACS answers 303, got {(int)r.Status} (Location '{r.Location}')");
        Assert.Equal(ReturnUrl, r.Location);
        Assert.True(r.Browser.HasSession, "the ACS answer sets the session cookie");
    }

    private static void AssertRefused(AcsResult r, string orgCode, string what)
    {
        Assert.True(r.Status == HttpStatusCode.SeeOther, $"{what}: ACS answers 303, got {(int)r.Status} (Location '{r.Location}')");
        Assert.StartsWith($"/sign-in?org={orgCode}&sso=", r.Location, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(r.Sso), $"{what}: the failure carries an sso code");
        Assert.False(r.Browser.HasSession, $"{what}: no session cookie");
        Assert.DoesNotContain(r.SetCookies, c => c.StartsWith("ww_session=", StringComparison.Ordinal) && !c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));
    }

    private Task<long> MaxSeqAsync(Guid org) => fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT coalesce(max(seq), 0) FROM audit.audit_event"));

    /// <summary>action|new_value text of the organization's audit rows after a position.</summary>
    private Task<List<string>> AuditSinceAsync(Guid org, long seq) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT action, coalesce(new_value::text, ''), coalesce(old_value::text, '') FROM audit.audit_event WHERE seq > @s ORDER BY seq", ("s", seq)));

    private Task<long> UserCountAsync(Guid org) => fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.app_user"));

    private static void AssertFailureReason(List<string> rows, string reason, string what) =>
        Assert.True(rows.Any(r => r.StartsWith("security.sign_in_failed|", StringComparison.Ordinal) && r.Contains($"\"{reason}\"", StringComparison.Ordinal)),
            $"{what}: a security.sign_in_failed row with reason {reason}; rows: {string.Join(" || ", rows)}");

    private async Task<T> SuperScalarAsync<T>(string sql, params (string Name, object? Value)[] p)
    {
        await using var conn = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<T>(conn, sql, p);
    }

    // ------------------------------------------------------------------------------------------------ start and SP metadata

    [Fact] // C-01 2.3: sso/status reports the enabled SAML provider; sso/start redirects to the IdP SSO URL with SAMLRequest (ID "_..", ACS URL, Destination) and RelayState; SP metadata lists the ACS and WantAssertionsSigned
    public async Task C01_Start_GivenEnabledSamlProvider_WhenStarted_ThenRedirectCarriesAuthnRequestAndRelayStateAndSpMetadataServed()
    {
        var o = await R2.OrgAsync(fx, "c01-start");
        var sp = await EnabledSamlProviderAsync(await fx.AdminAsync(o));
        Assert.EndsWith(AcsPath, sp.AcsUrl, StringComparison.Ordinal);
        Assert.EndsWith($"/saml/{o.Org.Code}", sp.SpEntityId, StringComparison.Ordinal); // default SP entityID {PublicBaseUrl}/saml/<org code>
        Assert.Contains($"/api/v1/auth/sso/saml/metadata?org={o.Org.Code}", sp.MetadataUrl, StringComparison.Ordinal);

        var status = await Ok(await new ApiClient(fx.Api).GetAsync($"/api/v1/auth/sso/status?org={o.Org.Code}"));
        Assert.True((bool)status["enabled"]!);
        Assert.Equal(ProviderName, (string?)status["providerName"]);

        var (req, url) = await StartAsync(o.Org.Code);
        Assert.StartsWith(TestSamlIdp.SsoUrl + "?", url, StringComparison.Ordinal);
        Assert.StartsWith("_", req.Id, StringComparison.Ordinal);
        Assert.True(req.Id.Length >= 33, $"the request ID carries 128 random bits ({req.Id.Length} characters)");
        Assert.Equal(sp.AcsUrl, req.AssertionConsumerServiceUrl);
        Assert.Equal(TestSamlIdp.SsoUrl, req.Destination);
        Assert.Equal(sp.SpEntityId, req.Issuer);
        Assert.False(string.IsNullOrEmpty(req.RelayState));
        var (req2, _) = await StartAsync(o.Org.Code);
        Assert.NotEqual(req.Id, req2.Id);

        var meta = await new ApiClient(fx.Api).GetAsync($"/api/v1/auth/sso/saml/metadata?org={o.Org.Code}");
        Assert.Equal(HttpStatusCode.OK, meta.StatusCode);
        var xml = await meta.Content.ReadAsStringAsync();
        Assert.Contains("EntityDescriptor", xml, StringComparison.Ordinal);
        Assert.Contains($"entityID=\"{sp.SpEntityId}\"", xml, StringComparison.Ordinal);
        Assert.Contains(sp.AcsUrl, xml, StringComparison.Ordinal);
        Assert.Contains("WantAssertionsSigned=\"true\"", xml, StringComparison.Ordinal);
        Assert.Contains(TestSamlIdp.PostBinding, xml, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ AC1

    [Fact] // C-01 AC1: signed assertion, user linked by verified email -> 303 to the return URL, session cookie, ww_enrol cleared, no MFA, audit sign-in naming saml2 and external_identity.linked; then the NameID link alone signs in
    public async Task C01_AC1_GivenSignedAssertionForUserWithVerifiedEmail_WhenPostedToAcs_ThenLinkedSignedInNoMfaEnrolClearedAndAuditedSaml2()
    {
        var o = await R2.OrgAsync(fx, "c01-ac1");
        var org = o.Org.OrgId;
        var sp = await EnabledSamlProviderAsync(await fx.AdminAsync(o));
        var users = await UserCountAsync(org);
        var before = await MaxSeqAsync(org);

        var (req, _) = await StartAsync(o.Org.Code);
        var r = await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, req, "qa-nameid-theo", o.Org.TechEmail)), req.RelayState);
        AssertSignedIn(r);
        Assert.Contains(r.SetCookies, c => c.StartsWith("ww_enrol=", StringComparison.Ordinal) && c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));
        var me = await Ok(await r.Browser.GetAsync("/api/v1/auth/me")); // a full session at once: no Wrenchwell second factor after SAML
        Assert.Equal("Theo Tech", (string?)me["user"]!["name"]);
        Assert.Equal("qa-nameid-theo", await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT subject FROM app.external_identity_link WHERE user_id = @u", ("u", o.Org.TechId))));
        Assert.Equal(users, await UserCountAsync(org));

        var rows = await AuditSinceAsync(org, before);
        Assert.Single(rows, x => x.StartsWith("security.sign_in|", StringComparison.Ordinal));
        Assert.Contains(rows, x => x.StartsWith("external_identity.linked|", StringComparison.Ordinal));
        Assert.True(rows.Any(x => x.Contains("saml2", StringComparison.Ordinal)), "the sign-in's audit rows name protocol saml2: " + string.Join(" || ", rows));
        Assert.DoesNotContain(rows, x => x.StartsWith("security.sign_in_failed|", StringComparison.Ordinal));

        // the link by NameID alone signs in again (email changed, linking by email not needed)
        (req, _) = await StartAsync(o.Org.Code);
        r = await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, req, "qa-nameid-theo", "changed@elsewhere.test")), req.RelayState);
        AssertSignedIn(r);
        Assert.Equal("Theo Tech", (string?)(await Ok(await r.Browser.GetAsync("/api/v1/auth/me")))["user"]!["name"]);
    }

    [Fact] // C-01 2.3 step 5.5: a signature on the Response (containing the Assertion) is accepted as well
    public async Task C01_AC1_GivenSignedResponse_WhenPostedToAcs_ThenSignedIn()
    {
        var o = await R2.OrgAsync(fx, "c01-resp");
        var sp = await EnabledSamlProviderAsync(await fx.AdminAsync(o));
        var (req, _) = await StartAsync(o.Org.Code);
        var r = await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, req, "qa-nameid-resp", o.Org.AdminEmail) with { Signing = SamlSigning.Response }), req.RelayState);
        AssertSignedIn(r);
        Assert.Equal("Ada Admin", (string?)(await Ok(await r.Browser.GetAsync("/api/v1/auth/me")))["user"]!["name"]);
    }

    // ------------------------------------------------------------------------------------------------ AC2

    [Fact] // C-01 AC2: unsigned, foreign-signed, unlinked and deactivated are refused with the SAME sso value, no session, no user created (no JIT); each writes security.sign_in_failed with its reason
    public async Task C01_AC2_GivenUnsignedForeignUnlinkedOrDeactivated_WhenPostedToAcs_ThenSameNeutralRefusalNoSessionNoJitReasonAudited()
    {
        var o = await R2.OrgAsync(fx, "c01-ac2");
        var org = o.Org.OrgId;
        var admin = await fx.AdminAsync(o);
        var sp = await EnabledSamlProviderAsync(admin);

        // a user who will be linked, then deactivated
        var deeEmail = $"dee@{o.Org.Code}.test";
        var dee = await fx.CreateUserAsync(org, "Dee Parted", deeEmail, BaselineRoles.Technician);
        var (req, _) = await StartAsync(o.Org.Code);
        AssertSignedIn(await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, req, "qa-nameid-dee", deeEmail)), req.RelayState));
        var deeView = await Ok(await admin.GetAsync($"/api/v1/users/{dee}"));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/users/{dee}/deactivate", new { reason = "Left the company", rowVersion = (int)deeView["rowVersion"]! }));

        var users = await UserCountAsync(org);
        var links = await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.external_identity_link"));
        var cases = new (string What, Func<TestSamlIdp.AuthnRequest, SamlResponseOptions> Build, string Reason)[]
        {
            ("unsigned", q => Valid(sp, q, "qa-nameid-ada", o.Org.AdminEmail) with { Signing = SamlSigning.None }, "saml_signature_invalid"),
            ("foreign-signed", q => Valid(sp, q, "qa-nameid-ada", o.Org.AdminEmail) with { Signing = SamlSigning.Foreign }, "saml_signature_invalid"),
            ("unlinked", q => Valid(sp, q, "qa-nameid-stranger", $"stranger@{o.Org.Code}.test"), "identity_not_linked"),
            ("deactivated", q => Valid(sp, q, "qa-nameid-dee", deeEmail), "user_inactive"),
        };
        var codes = new List<string?>();
        foreach (var (what, build, reason) in cases)
        {
            var before = await MaxSeqAsync(org);
            (req, _) = await StartAsync(o.Org.Code);
            var r = await PostAcsAsync(TestSamlIdp.ResponseBase64(build(req)), req.RelayState);
            AssertRefused(r, o.Org.Code, what);
            codes.Add(r.Sso);
            AssertFailureReason(await AuditSinceAsync(org, before), reason, what);
        }

        Assert.True(codes.Distinct().Count() == 1, "the same sso value for every case: " + string.Join(", ", codes));
        Assert.DoesNotContain(codes[0], new[] { "identity_not_linked", "user_inactive", "saml_signature_invalid" }); // the user never learns the reason
        Assert.Equal(users, await UserCountAsync(org)); // no just-in-time provisioning
        Assert.Equal(links, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.external_identity_link")));
        Assert.Equal(0L, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.app_user WHERE email_normalized = @e", ("e", $"stranger@{o.Org.Code}.test"))));
    }

    [Fact] // C-01 2.3 step 5 / 2.5: tampered after signing, wrong audience, wrong recipient, wrong issuer, expired, IdP status not Success and no NameID-email identity are refused without a session, each with its audited reason
    public async Task C01_AC2_GivenInvalidAssertionConditions_WhenPostedToAcs_ThenRefusedWithAuditedReason()
    {
        var o = await R2.OrgAsync(fx, "c01-cond");
        var org = o.Org.OrgId;
        var sp = await EnabledSamlProviderAsync(await fx.AdminAsync(o));
        var cases = new (string What, Func<TestSamlIdp.AuthnRequest, SamlResponseOptions> Build, string Reason)[]
        {
            ("tampered", q => Valid(sp, q, "qa-nameid-ada", o.Org.AdminEmail) with { TamperNameIdAfterSigning = "qa-nameid-someone-else" }, "saml_signature_invalid"),
            ("wrong audience", q => Valid(sp, q, "qa-nameid-ada", o.Org.AdminEmail) with { Audience = "https://other-sp.qa.test/saml" }, "saml_audience_mismatch"),
            ("wrong recipient", q => Valid(sp, q, "qa-nameid-ada", o.Org.AdminEmail) with { Recipient = "https://other-sp.qa.test/acs" }, "saml_recipient_mismatch"),
            ("wrong issuer", q => Valid(sp, q, "qa-nameid-ada", o.Org.AdminEmail) with { Issuer = "https://evil-idp.qa.test/saml" }, "saml_issuer_mismatch"),
            ("expired", q => Valid(sp, q, "qa-nameid-ada", o.Org.AdminEmail) with { NotBefore = DateTimeOffset.UtcNow.AddMinutes(-30), NotOnOrAfter = DateTimeOffset.UtcNow.AddMinutes(-10) }, "saml_expired"),
            ("status not success", q => Valid(sp, q, "qa-nameid-ada", o.Org.AdminEmail) with { FailureStatus = "urn:oasis:names:tc:SAML:2.0:status:Responder" }, "saml_not_success"),
        };
        foreach (var (what, build, reason) in cases)
        {
            var before = await MaxSeqAsync(org);
            var (req, _) = await StartAsync(o.Org.Code);
            var r = await PostAcsAsync(TestSamlIdp.ResponseBase64(build(req)), req.RelayState);
            AssertRefused(r, o.Org.Code, what);
            AssertFailureReason(await AuditSinceAsync(org, before), reason, what);
        }

        // malformed (not XML) and oversized (over 1 MB) responses are refused too
        var (bad, _) = await StartAsync(o.Org.Code);
        AssertRefused(await PostAcsAsync(Convert.ToBase64String("not xml at all"u8.ToArray()), bad.RelayState), o.Org.Code, "not XML");
        (bad, _) = await StartAsync(o.Org.Code);
        AssertRefused(await PostAcsAsync(Convert.ToBase64String(new byte[1_100_000]), bad.RelayState), o.Org.Code, "oversized");
    }

    // ------------------------------------------------------------------------------------------------ AC3

    [Fact] // C-01 AC3: the same SAMLResponse posted twice -> the second is refused; one replay row for that assertion id kept until its validity ends; the same assertion id under a fresh request is refused as a replay
    public async Task C01_AC3_GivenAcceptedAssertion_WhenPostedAgain_ThenRefusedAndOneReplayRow()
    {
        var o = await R2.OrgAsync(fx, "c01-replay");
        var org = o.Org.OrgId;
        var sp = await EnabledSamlProviderAsync(await fx.AdminAsync(o));
        var (req, _) = await StartAsync(o.Org.Code);
        var notOnOrAfter = DateTimeOffset.UtcNow.AddMinutes(5);
        var response = TestSamlIdp.ResponseBase64(Valid(sp, req, "qa-nameid-ada", o.Org.AdminEmail) with { NotOnOrAfter = notOnOrAfter }, out var assertionId);
        AssertSignedIn(await PostAcsAsync(response, req.RelayState));

        var before = await MaxSeqAsync(org);
        AssertRefused(await PostAcsAsync(response, req.RelayState), o.Org.Code, "replayed response");
        Assert.Contains(await AuditSinceAsync(org, before), x => x.StartsWith("security.sign_in_failed|", StringComparison.Ordinal));
        Assert.Equal(1L, await SuperScalarAsync<long>(
            "SELECT count(*) FROM app.saml_assertion_seen WHERE org_id = @o AND kind = 'assertion' AND value = @v", ("o", org), ("v", assertionId)));
        Assert.True(await SuperScalarAsync<bool>(
            "SELECT expires_at >= @n FROM app.saml_assertion_seen WHERE org_id = @o AND kind = 'assertion' AND value = @v", ("n", notOnOrAfter.AddSeconds(-1)), ("o", org), ("v", assertionId)),
            "the accepted assertion id is kept until its validity ends");

        // the same assertion id in a new response for a new request (fresh RelayState): still a replay
        var (req2, _) = await StartAsync(o.Org.Code);
        before = await MaxSeqAsync(org);
        var r = await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, req2, "qa-nameid-ada", o.Org.AdminEmail) with { AssertionId = assertionId }), req2.RelayState);
        AssertRefused(r, o.Org.Code, "same assertion id, fresh request");
        AssertFailureReason(await AuditSinceAsync(org, before), "saml_replayed", "same assertion id, fresh request");
        Assert.Equal(1L, await SuperScalarAsync<long>(
            "SELECT count(*) FROM app.saml_assertion_seen WHERE org_id = @o AND kind = 'assertion' AND value = @v", ("o", org), ("v", assertionId)));
    }

    [Fact] // C-01 AC3: unsolicited (no InResponseTo) and an InResponseTo that does not match the RelayState's request are refused
    public async Task C01_AC3_GivenUnsolicitedOrMismatchedInResponseTo_WhenPostedToAcs_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "c01-unsol");
        var sp = await EnabledSamlProviderAsync(await fx.AdminAsync(o));

        var (req, _) = await StartAsync(o.Org.Code);
        AssertRefused(await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, req, "qa-nameid-ada", o.Org.AdminEmail) with { Unsolicited = true }), req.RelayState), o.Org.Code, "no InResponseTo");
        AssertRefusedNoOrg(await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, req, "qa-nameid-ada", o.Org.AdminEmail) with { Unsolicited = true }), null), "IdP-initiated, no RelayState");

        var (first, _) = await StartAsync(o.Org.Code);
        var (second, _) = await StartAsync(o.Org.Code);
        AssertRefused(await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, first, "qa-nameid-ada", o.Org.AdminEmail)), second.RelayState), o.Org.Code, "InResponseTo of another request");

        // control: the matching pair still signs in
        AssertSignedIn(await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, second, "qa-nameid-ada", o.Org.AdminEmail)), second.RelayState));
    }

    /// <summary>A refusal where the organization cannot be known (no or unreadable RelayState): /sign-in with an sso code, no session.</summary>
    private static void AssertRefusedNoOrg(AcsResult r, string what)
    {
        Assert.True(r.Status == HttpStatusCode.SeeOther, $"{what}: ACS answers 303, got {(int)r.Status} (Location '{r.Location}')");
        Assert.StartsWith("/sign-in?", r.Location, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(r.Sso), $"{what}: the failure carries an sso code");
        Assert.False(r.Browser.HasSession, $"{what}: no session cookie");
    }

    private sealed class ShiftedClock(TimeSpan shift) : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow + shift;
    }

    [Fact] // C-01 AC3: a tampered RelayState, a missing one, and one older than 10 minutes (the host's IClock moved 11 minutes on) are refused
    public async Task C01_AC3_GivenTamperedOrExpiredRelayState_WhenPostedToAcs_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "c01-relay");
        var sp = await EnabledSamlProviderAsync(await fx.AdminAsync(o));

        var (req, _) = await StartAsync(o.Org.Code);
        var good = TestSamlIdp.ResponseBase64(Valid(sp, req, "qa-nameid-ada", o.Org.AdminEmail));
        var mid = req.RelayState.Length / 2;
        var tampered = req.RelayState[..mid] + (req.RelayState[mid] == 'A' ? 'B' : 'A') + req.RelayState[(mid + 1)..];
        AssertRefusedNoOrg(await PostAcsAsync(good, tampered), "tampered RelayState");
        AssertRefusedNoOrg(await PostAcsAsync(good, null), "missing RelayState");

        _ = fx.Api;
        await using var late = fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IClock>(new ShiftedClock(TimeSpan.FromMinutes(11)))));
        (req, _) = await StartAsync(o.Org.Code);
        var r = await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, req, "qa-nameid-ada", o.Org.AdminEmail)), req.RelayState, late);
        Assert.True(r.Status == HttpStatusCode.SeeOther, $"expired RelayState: 303, got {(int)r.Status}");
        Assert.StartsWith("/sign-in?", r.Location, StringComparison.Ordinal);
        Assert.False(r.Browser.HasSession, "expired RelayState: no session");
    }

    // ------------------------------------------------------------------------------------------------ AC4 (narrow CSRF exemption)

    [Fact] // C-01 AC4: a cross-site POST (foreign Origin, no XSRF header) to sign-in and to password-reset is 403; the ACS is reached (303), but only for a form POST
    public async Task C01_AC4_GivenForeignOriginWithoutXsrf_WhenPostingSignInResetAndAcs_ThenOnlyAcsReachesHandler()
    {
        foreach (var path in new[] { "/api/v1/auth/sign-in", "/api/v1/auth/password-reset" })
        {
            var c = new ApiClient(fx.Api);
            c.Headers["Origin"] = ForeignOrigin;
            var res = await c.PostAsync(path, new { organization = fx.Alpha.Code, email = fx.Alpha.AdminEmail, password = "x" }, echoXsrf: false);
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"{path}: 403, got {(int)res.StatusCode}");
        }

        var acs = await PostAcsAsync("x", "y");
        Assert.True(acs.Status == HttpStatusCode.SeeOther, $"ACS: reached (303), got {(int)acs.Status}");
        Assert.StartsWith("/sign-in?", acs.Location, StringComparison.Ordinal);

        // the exemption is for the form binding only: a JSON POST to the ACS from another origin keeps the check
        var json = new ApiClient(fx.Api);
        json.DropCookie("XSRF-TOKEN");
        json.Headers["Origin"] = ForeignOrigin;
        var jres = await json.PostAsync(AcsPath, new { SAMLResponse = "x", RelayState = "y" }, echoXsrf: false);
        Assert.True(jres.StatusCode == HttpStatusCode.Forbidden, $"ACS with a JSON body: 403, got {(int)jres.StatusCode}");
    }

    [Fact] // C-01 AC4 / D2: enumerating every public POST route of the API: a foreign-origin form POST without the XSRF header is 403 everywhere except the ACS
    public async Task C01_AC4_GivenEveryPublicPostRoute_WhenCrossSiteFormPostWithoutXsrf_ThenAll403ExceptAcs()
    {
        var endpoints = fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => (e.RoutePattern.RawText ?? string.Empty).StartsWith("/api", StringComparison.Ordinal)
                && e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("POST") == true
                && (e.Metadata.GetMetadata<PublicEndpointAttribute>() is not null || e.Metadata.GetMetadata<OperatorPublicAttribute>() is not null))
            .Select(e => e.RoutePattern.RawText!).Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.Contains(AcsPath, endpoints);
        Assert.True(endpoints.Count >= 10, $"the public POST surface was found ({endpoints.Count} routes)");

        var reached = new List<string>();
        foreach (var raw in endpoints)
        {
            var path = System.Text.RegularExpressions.Regex.Replace(raw, @"\{[^}]+\}", Guid.NewGuid().ToString());
            var c = new ApiClient(fx.Api);
            c.DropCookie("XSRF-TOKEN");
            c.Headers["Origin"] = ForeignOrigin;
            var res = await c.SendAsync(HttpMethod.Post, path, new FormUrlEncodedContent([new("SAMLResponse", "x"), new("RelayState", "y")]), echoXsrf: false);
            if (res.StatusCode != HttpStatusCode.Forbidden) reached.Add($"{raw} -> {(int)res.StatusCode}");
        }

        Assert.Equal([$"{AcsPath} -> 303"], reached);
    }

    // ------------------------------------------------------------------------------------------------ AC5 (configuration, audit, tenancy)

    [Fact] // C-01 2.2: parse-metadata previews entity id, SSO URL, certificate fingerprints and NameID formats and saves nothing; invalid metadata is 422 with metadata_* codes
    public async Task C01_AC5_GivenMetadata_WhenParsed_ThenPreviewNothingSavedAndInvalidMetadataRefusedWithCodes()
    {
        var o = await R2.OrgAsync(fx, "c01-meta");
        var org = o.Org.OrgId;
        var admin = await fx.AdminAsync(o);
        var providers = await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.identity_provider"));

        var preview = await Ok(await admin.PostAsync("/api/v1/identity-providers/saml/parse-metadata", new { metadataXml = TestSamlIdp.Metadata() }));
        Assert.Equal(TestSamlIdp.EntityId, (string?)preview["entityId"]);
        Assert.Equal(TestSamlIdp.SsoUrl, (string?)preview["ssoUrl"]);
        var cert = Assert.Single(preview["certificates"]!.AsArray());
        Assert.Equal(TestSamlIdp.FingerprintSha256(TestSamlIdp.Signing), TestSamlIdp.NormalizeFingerprint((string?)cert!["fingerprintSha256"]));
        Assert.False(string.IsNullOrEmpty((string?)cert["notAfter"]));
        Assert.Contains(preview["nameIdFormats"]!.AsArray(), n => (string?)n == TestSamlIdp.PersistentFormat);
        Assert.Equal(providers, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.identity_provider")));

        var refusals = new (string What, string Xml, string Code)[]
        {
            ("not XML", "this is not xml", "metadata_invalid"),
            ("DTD present", TestSamlIdp.Metadata(withDoctype: true), "metadata_invalid"),
            ("two entities", TestSamlIdp.Metadata(entities: 2), "metadata_multiple_entities"),
            ("HTTP-POST SSO only", TestSamlIdp.Metadata(redirectBinding: false, postBinding: true), "metadata_binding_unsupported"),
            ("no certificate", TestSamlIdp.Metadata(includeCertificate: false), "metadata_no_certificate"),
        };
        foreach (var (what, xml, code) in refusals)
        {
            var res = await admin.PostAsync("/api/v1/identity-providers/saml/parse-metadata", new { metadataXml = xml });
            var text = await res.Content.ReadAsStringAsync();
            Assert.True((int)res.StatusCode == 422, $"{what}: 422, got {(int)res.StatusCode}: {text}");
            Assert.Equal(code, (string?)(JsonNode.Parse(text) as JsonObject)?["code"]);
        }

        Assert.Equal(providers, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.identity_provider")));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await (await fx.SessionAsync(o.Org.Code, o.Org.TechEmail))
            .PostAsync("/api/v1/identity-providers/saml/parse-metadata", new { metadataXml = TestSamlIdp.Metadata() })); // Organization/Administer only
    }

    [Fact] // C-01 AC5: a saml2 provider saves (view: protocol saml2, certificate fingerprints, no PEM, no key); the save and an edit are audited as configuration changes without any certificate text; org B gets 404 on A's provider with no write; the button shows only for A
    public async Task C01_AC5_GivenSamlProviderSaved_WhenAuditedAndRequestedByOtherOrg_ThenRedactedAnd404NoWrite()
    {
        var a = await R2.OrgAsync(fx, "c01-cfg-a");
        var b = await R2.OrgAsync(fx, "c01-cfg-b");
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);
        var before = await MaxSeqAsync(a.Org.OrgId);

        var res = await adminA.PostAsync("/api/v1/identity-providers", SamlProvider());
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"create saml2: 200, got {(int)res.StatusCode}: {text}");
        var view = (JsonNode.Parse(text) as JsonObject)!;
        Assert.Equal("saml2", (string?)view["protocol"]);
        var certs = view["samlCertificates"]!.AsArray();
        Assert.Equal(TestSamlIdp.FingerprintSha256(TestSamlIdp.Signing), TestSamlIdp.NormalizeFingerprint((string?)Assert.Single(certs)!["fingerprintSha256"]));
        Assert.False(string.IsNullOrEmpty((string?)certs[0]!["notAfter"]));
        Assert.DoesNotContain("-----BEGIN", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE", text, StringComparison.OrdinalIgnoreCase);
        var id = (string)view["id"]!;

        // an edit with new metadata (a second, rollover certificate) is a normal audited edit
        var rollover = TestSamlIdp.NewCertificate("CN=Wrenchwell QA Test IdP rollover");
        var pems = TestSamlIdp.Pem(TestSamlIdp.Signing) + "\n" + TestSamlIdp.Pem(rollover);
        var edited = await Ok(await adminA.PutAsync($"/api/v1/identity-providers/{id}", SamlProvider(rowVersion: (int)view["rowVersion"]!, certificatesPem: pems, note: "Certificate rollover")));
        Assert.Equal(2, edited["samlCertificates"]!.AsArray().Count);

        var rows = await AuditSinceAsync(a.Org.OrgId, before);
        Assert.Contains(rows, x => x.StartsWith("identity_provider.created|", StringComparison.Ordinal));
        Assert.Contains(rows, x => x.StartsWith("identity_provider.updated|", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, x => x.Contains("-----BEGIN", StringComparison.Ordinal) || x.Contains("BEGIN CERTIFICATE", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, x => x.Contains(Convert.ToBase64String(TestSamlIdp.Signing.RawData)[..60], StringComparison.Ordinal)); // not even the bare base64 certificate
        var changes = await fx.AsAppAsync(a.Org.OrgId, c => Sql.RowsAsync(c, "SELECT summary, coalesce(note, '') FROM app.configuration_change WHERE item_id = @i::uuid", ("i", id)));
        Assert.True(changes.Count >= 2, "the save and the edit are configuration changes");
        Assert.DoesNotContain(changes, x => x.Contains("-----BEGIN", StringComparison.Ordinal));

        // tenancy: B cannot read or change A's provider
        var rowVersion = await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.identity_provider WHERE id = @i::uuid", ("i", id)));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminB.GetAsync($"/api/v1/identity-providers/{id}/saml-sp-info"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminB.PutAsync($"/api/v1/identity-providers/{id}", SamlProvider(rowVersion: rowVersion, name: "Hijacked")));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminB.PostAsync($"/api/v1/identity-providers/{id}/enable", new { rowVersion, note = "x" }));
        Assert.Equal(rowVersion, await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.identity_provider WHERE id = @i::uuid", ("i", id))));
        Assert.Equal(ProviderName, await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.identity_provider WHERE id = @i::uuid", ("i", id))));

        // the button shows for A only (once enabled)
        await Ok(await adminA.PostAsync($"/api/v1/identity-providers/{id}/enable", new { rowVersion, note = "Go live" }));
        Assert.True((bool)(await Ok(await new ApiClient(fx.Api).GetAsync($"/api/v1/auth/sso/status?org={a.Org.Code}")))["enabled"]!);
        Assert.False((bool)(await Ok(await new ApiClient(fx.Api).GetAsync($"/api/v1/auth/sso/status?org={b.Org.Code}")))["enabled"]!);
    }

    // ------------------------------------------------------------------------------------------------ idle gap on the SAML sign-in path

    private const string StaffIdleSql =
        "UPDATE app.session SET started_at = started_at - interval '2 minutes', last_activity_at = last_activity_at - interval '2 minutes', idle_expires_at = idle_expires_at - interval '2 minutes', row_version = row_version + 1 WHERE user_id = @u AND ended_at IS NULL";

    [Fact] // idle gap on the SAML path: after an ACS sign-in, idle past the slide interval, 4 parallel GETs and a keep-alive all answer 200 and the session stays valid
    public async Task C01_IdleGap_GivenSamlSession_WhenIdlePastSlideIntervalAndFourGetsAndKeepAliveRace_ThenAll200()
    {
        var o = await R2.OrgAsync(fx, "c01-idle");
        var sp = await EnabledSamlProviderAsync(await fx.AdminAsync(o));
        var (req, _) = await StartAsync(o.Org.Code);
        var r = await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, req, "qa-nameid-idle-theo", o.Org.TechEmail)), req.RelayState);
        AssertSignedIn(r);
        var client = r.Browser;
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode); // also gives the browser its XSRF cookie

        for (var round = 1; round <= 2; round++)
        {
            await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c, StaffIdleSql, ("u", o.Org.TechId)), commit: true);
            var calls = new (HttpMethod Method, string Path)[]
            {
                (HttpMethod.Get, "/api/v1/auth/me"), (HttpMethod.Get, "/api/v1/me/preferences"), (HttpMethod.Get, "/api/v1/me/recents"),
                (HttpMethod.Get, "/api/v1/notifications/unread-count"), (HttpMethod.Post, "/api/v1/auth/keep-alive"),
            };
            var copies = calls.Select(_ => client.Clone(fx.Api)).ToArray();
            using var start = new ManualResetEventSlim(false);
            var tasks = calls.Select((c, i) => Task.Run(async () =>
            {
                start.Wait();
                using var res = await copies[i].SendAsync(c.Method, c.Path, c.Method == HttpMethod.Post ? new { } : null);
                return $"{c.Method} {c.Path} {(int)res.StatusCode}";
            })).ToArray();
            start.Set();
            var results = await Task.WhenAll(tasks);
            Assert.True(results.All(x => x.EndsWith(" 200", StringComparison.Ordinal)), $"round {round}: " + string.Join(", ", results));
            Assert.Equal(HttpStatusCode.OK, (await client.Clone(fx.Api).GetAsync("/api/v1/auth/me")).StatusCode);
        }
    }

    // ------------------------------------------------------------------------------------------------ Gate 4 (Compliance/Security findings)

    private const string BrowserCookie = "ww_saml";

    private static bool Clears(IReadOnlyList<string> setCookies, string name) =>
        setCookies.Any(c => c.StartsWith(name + "=", StringComparison.Ordinal)
            && (c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase) || c.Contains("max-age=0", StringComparison.OrdinalIgnoreCase) || c.StartsWith(name + "=;", StringComparison.Ordinal)));

    [Fact] // CSE-R2-01: sso/start sets ww_saml (HttpOnly, SameSite=None, Path=ACS, 10 minutes); the valid response + relay posted from ANOTHER browser is refused (saml_browser_mismatch, no session); posted from the starting browser it signs in; ww_saml cleared
    public async Task CSE_R2_01_GivenStartInBrowserA_WhenAcsPostedFromBrowserBThenFromA_ThenBRefusedBrowserMismatchAndASignsIn()
    {
        var o = await R2.OrgAsync(fx, "cse01-bind");
        var org = o.Org.OrgId;
        var sp = await EnabledSamlProviderAsync(await fx.AdminAsync(o));

        var (req, _, a, startCookies) = await StartInBrowserAsync(o.Org.Code);
        var set = startCookies.SingleOrDefault(c => c.StartsWith(BrowserCookie + "=", StringComparison.Ordinal));
        Assert.True(set is not null, "sso/start sets the ww_saml browser-binding cookie; Set-Cookie names: " + string.Join(" | ", startCookies.Select(c => c.Split('=')[0])));
        Assert.Contains("httponly", set!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=none", set, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=" + AcsPath, set, StringComparison.OrdinalIgnoreCase);
        Assert.True(set.Contains("max-age=600", StringComparison.OrdinalIgnoreCase) || set.Contains("expires=", StringComparison.OrdinalIgnoreCase), "ww_saml lives 10 minutes");
        Assert.True(a.HasCookie(BrowserCookie));
        Assert.DoesNotContain(set.Split(';', 2)[0][(BrowserCookie.Length + 1)..], req.RelayState, StringComparison.Ordinal); // the relay carries its hash, not the value

        var response = TestSamlIdp.ResponseBase64(Valid(sp, req, "qa-nameid-cse01", o.Org.AdminEmail));
        var before = await MaxSeqAsync(org);
        var fromB = await PostAcsAsync(response, req.RelayState, from: new ApiClient(fx.Api));
        AssertRefused(fromB, o.Org.Code, "relay posted from another browser");
        AssertFailureReason(await AuditSinceAsync(org, before), "saml_browser_mismatch", "another browser");
        Assert.Equal(0L, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.external_identity_link WHERE subject = 'qa-nameid-cse01'")));

        var fromA = await PostAcsAsync(response, req.RelayState); // a copy of A's jar (the starting browser)
        AssertSignedIn(fromA);
        Assert.True(Clears(fromA.SetCookies, BrowserCookie), "ww_saml is cleared on success: " + string.Join(" | ", fromA.SetCookies.Select(c => c.Split(';')[0])));
    }

    [Fact] // CSE-R2-01: the ww_saml cookie of ANOTHER sign-in start (browser C) does not match A's relay: refused saml_browser_mismatch, cookie cleared on the refusal
    public async Task CSE_R2_01_GivenCookieOfAnotherStart_WhenAcsPostedWithARelay_ThenRefusedBrowserMismatchAndCookieCleared()
    {
        var o = await R2.OrgAsync(fx, "cse01-other");
        var org = o.Org.OrgId;
        var sp = await EnabledSamlProviderAsync(await fx.AdminAsync(o));
        var (reqA, _) = await StartAsync(o.Org.Code);
        var (_, _, c, _) = await StartInBrowserAsync(o.Org.Code);
        Assert.True(c.HasCookie(BrowserCookie), "browser C holds its own ww_saml");

        var before = await MaxSeqAsync(org);
        var r = await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, reqA, "qa-nameid-cse01b", o.Org.AdminEmail)), reqA.RelayState, from: c.Clone(fx.Api));
        AssertRefused(r, o.Org.Code, "another start's cookie");
        AssertFailureReason(await AuditSinceAsync(org, before), "saml_browser_mismatch", "another start's cookie");
        Assert.True(Clears(r.SetCookies, BrowserCookie), "ww_saml is cleared on a refusal too: " + string.Join(" | ", r.SetCookies.Select(x => x.Split(';')[0])));
    }

    [Fact] // CSE-R2-06: a correctly signed assertion whose SubjectConfirmationData has NO InResponseTo, in a Response whose InResponseTo matches the relay, is refused (saml_response_invalid)
    public async Task CSE_R2_06_GivenSubjectConfirmationWithoutInResponseTo_WhenPostedToAcs_ThenRefusedResponseInvalid()
    {
        var o = await R2.OrgAsync(fx, "cse06-irt");
        var org = o.Org.OrgId;
        var sp = await EnabledSamlProviderAsync(await fx.AdminAsync(o));
        var (req, _) = await StartAsync(o.Org.Code);
        var xml = TestSamlIdp.ResponseXml(Valid(sp, req, "qa-nameid-cse06", o.Org.AdminEmail) with { OmitSubjectInResponseTo = true }, out _);
        Assert.Contains($"InResponseTo=\"{req.Id}\"", xml, StringComparison.Ordinal); // control: the Response carries it
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(xml, "InResponseTo=")); // and only the Response does

        var before = await MaxSeqAsync(org);
        var r = await PostAcsAsync(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(xml)), req.RelayState);
        AssertRefused(r, o.Org.Code, "subject without InResponseTo");
        AssertFailureReason(await AuditSinceAsync(org, before), "saml_response_invalid", "subject without InResponseTo");

        // control: with the subject's InResponseTo the same user signs in
        var (req2, _) = await StartAsync(o.Org.Code);
        AssertSignedIn(await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, req2, "qa-nameid-cse06", o.Org.AdminEmail)), req2.RelayState));
    }

    private const string SamlpNs = "urn:oasis:names:tc:SAML:2.0:protocol";
    private const string SamlNs = "urn:oasis:names:tc:SAML:2.0:assertion";

    /// <summary>
    /// XML signature wrapping (CSE-R2-11). The signed Assertion stays intact; an unsigned forged copy (new ID, no Signature, NameID
    /// qa-nameid-forged, email <paramref name="forgedEmail"/>) is placed where a naive reader looks first. Mode "extensions": the signed
    /// Assertion moves under samlp:Extensions and the forged one takes its place; mode "response-wrapper": an outer Response whose own
    /// Assertion is the forged one wraps the signed Response.
    /// </summary>
    private static string Wrapped(string signedXml, string mode, string forgedEmail)
    {
        var doc = new System.Xml.XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.LoadXml(signedXml);
        var ns = new System.Xml.XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("samlp", SamlpNs);
        ns.AddNamespace("saml", SamlNs);
        ns.AddNamespace("ds", "http://www.w3.org/2000/09/xmldsig#");
        var response = doc.DocumentElement!;
        var signed = (System.Xml.XmlElement)response.SelectSingleNode("saml:Assertion", ns)!;
        var forged = (System.Xml.XmlElement)signed.CloneNode(true);
        forged.SetAttribute("ID", TestSamlIdp.NewId());
        foreach (var sig in forged.SelectNodes("ds:Signature", ns)!.Cast<System.Xml.XmlNode>().ToList()) forged.RemoveChild(sig);
        forged.SelectSingleNode("saml:Subject/saml:NameID", ns)!.InnerText = "qa-nameid-forged";
        if (forged.SelectSingleNode("saml:AttributeStatement/saml:Attribute/saml:AttributeValue", ns) is { } email) email.InnerText = forgedEmail;
        var issuer = response.SelectSingleNode("saml:Issuer", ns)!;
        if (mode == "extensions")
        {
            response.ReplaceChild(forged, signed);
            var ext = doc.CreateElement("samlp", "Extensions", SamlpNs);
            ext.AppendChild(signed);
            response.InsertAfter(ext, issuer);
        }
        else
        {
            var outer = doc.CreateElement("samlp", "Response", SamlpNs);
            foreach (var at in response.Attributes.Cast<System.Xml.XmlAttribute>().Where(a => a.Prefix != "xmlns" && a.Name != "xmlns")) outer.SetAttribute(at.Name, at.Value);
            outer.SetAttribute("ID", TestSamlIdp.NewId());
            outer.AppendChild(issuer.CloneNode(true));
            outer.AppendChild(response.SelectSingleNode("samlp:Status", ns)!.CloneNode(true));
            outer.AppendChild(forged);
            doc.ReplaceChild(outer, response);
            outer.AppendChild(response);
        }

        return Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(doc.OuterXml));
    }

    [Fact] // CSE-R2-11 (pinning): NameID tampered after signing, the signed Assertion moved under samlp:Extensions with a forged unsigned one in its place, and an outer Response wrapping the signed one: each refused, no session, no link for either identity
    public async Task CSE_R2_11_GivenSignatureWrappingVariants_WhenPostedToAcs_ThenEachRefusedNoSessionNoForgedLink()
    {
        var o = await R2.OrgAsync(fx, "cse11-wrap");
        var org = o.Org.OrgId;
        var sp = await EnabledSamlProviderAsync(await fx.AdminAsync(o));
        var cases = new (string What, Func<TestSamlIdp.AuthnRequest, string> Build)[]
        {
            ("NameID tampered after signing", q => TestSamlIdp.ResponseBase64(Valid(sp, q, "qa-nameid-cse11-theo", o.Org.TechEmail) with { TamperNameIdAfterSigning = "qa-nameid-forged" })),
            ("signed Assertion moved under Extensions", q => Wrapped(TestSamlIdp.ResponseXml(Valid(sp, q, "qa-nameid-cse11-theo", o.Org.TechEmail), out _), "extensions", o.Org.AdminEmail)),
            ("outer Response wrapper", q => Wrapped(TestSamlIdp.ResponseXml(Valid(sp, q, "qa-nameid-cse11-theo", o.Org.TechEmail), out _), "response-wrapper", o.Org.AdminEmail)),
        };
        foreach (var (what, build) in cases)
        {
            var before = await MaxSeqAsync(org);
            var (req, _) = await StartAsync(o.Org.Code);
            var r = await PostAcsAsync(build(req), req.RelayState);
            AssertRefused(r, o.Org.Code, what);
            var rows = await AuditSinceAsync(org, before);
            Assert.Contains(rows, x => x.StartsWith("security.sign_in_failed|", StringComparison.Ordinal));
            Assert.DoesNotContain(rows, x => x.StartsWith("security.sign_in|", StringComparison.Ordinal));
        }

        Assert.Equal(0L, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.external_identity_link WHERE subject IN ('qa-nameid-forged', 'qa-nameid-cse11-theo')")));

        // control: the untouched signed response signs Theo in
        var (ok, _) = await StartAsync(o.Org.Code);
        AssertSignedIn(await PostAcsAsync(TestSamlIdp.ResponseBase64(Valid(sp, ok, "qa-nameid-cse11-theo", o.Org.TechEmail)), ok.RelayState));
    }

    [Fact] // CR-08: the ww_saml binding cookie always carries Secure with SameSite=None (browsers drop SameSite=None without Secure), also on this host where Web:SecureCookies is false
    public async Task CR_08_GivenSecureCookiesOff_WhenSsoStarted_ThenBindingCookieSecureAndSameSiteNone()
    {
        var o = await R2.OrgAsync(fx, "cr08-secure");
        await EnabledSamlProviderAsync(await fx.AdminAsync(o));
        var (_, _, _, startCookies) = await StartInBrowserAsync(o.Org.Code);
        Assert.False(fx.Api.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<WebOptions>>().Value.SecureCookies, "control: this host runs with Web:SecureCookies false");
        var set = startCookies.SingleOrDefault(c => c.StartsWith(BrowserCookie + "=", StringComparison.Ordinal));
        Assert.True(set is not null, "sso/start sets ww_saml");
        var attributes = set!.Split(';').Skip(1).Select(a => a.Trim().ToLowerInvariant()).ToList();
        Assert.Contains("samesite=none", attributes);
        Assert.Contains("secure", attributes);
    }
}
