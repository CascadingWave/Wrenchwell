using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Config;

/// <summary>
/// A stand-in identity provider for the callback logic (there is no real IdP here): the "code" carries
/// "subject|email|verified", and the code "down" behaves like an unreachable provider.
/// </summary>
public sealed class StubLoginProvider : IExternalLoginProvider
{
    public string Protocol => "oidc";

    public string BuildChallengeUrl(ExternalProviderConfig provider, ExternalChallenge challenge) =>
        $"{provider.AuthorizationEndpoint}?state={Uri.EscapeDataString(challenge.State)}&nonce={challenge.Nonce}";

    public Task<ExternalIdentity> CompleteAsync(ExternalProviderConfig provider, ExternalChallenge challenge, ExternalCallback callback, CancellationToken ct = default)
    {
        if (callback.Code == "down") throw new ExternalProviderUnavailableException("stub: provider down");
        var p = (callback.Code ?? string.Empty).Split('|');
        return Task.FromResult(new ExternalIdentity(provider.Issuer, p[0], p.Length > 1 ? p[1] : null, p.Length > 2 && p[2] == "true"));
    }
}

/// <summary>Records every outbound request of the OIDC HTTP client and answers 503 (no network is ever touched).</summary>
public sealed class RecordingHandler : HttpMessageHandler
{
    public List<Uri> Calls { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Calls) Calls.Add(request.RequestUri!);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}

/// <summary>OpenID Connect sign-in and provider configuration (PLT-14, PLT-45 SSO settings, PLT-04), round R3.</summary>
public sealed class SsoTests(TestDatabase fx)
{
    private const string Secret = "qa-client-secret-value-123";

    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    private static object Provider(string host, string? secret = Secret, int? rowVersion = null, string protocol = "oidc", string? note = "QA provider") => new
    {
        name = "Example SSO", protocol, issuer = $"https://{host}", authorizationEndpoint = $"https://{host}/authorize", tokenEndpoint = $"https://{host}/token",
        jwksUri = $"https://{host}/jwks", clientId = "wrenchwell-qa", clientSecret = secret, scopes = (string?)null, emailClaim = (string?)null,
        linkByVerifiedEmail = true, allowLocalSignin = true, rowVersion, note,
    };

    private WebApplicationFactory<Program> StubFactory(RecordingHandler calls) => fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
    {
        s.AddScoped<IExternalLoginProvider, StubLoginProvider>();
        s.AddHttpClient(OidcExternalLoginProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => calls);
    }));

    private WebApplicationFactory<Program> RealFactory(RecordingHandler calls) => fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        s.AddHttpClient(OidcExternalLoginProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => calls)));

    private static async Task<JsonObject> EnabledProviderAsync(ApiClient admin, string host)
    {
        var p = await Ok(await admin.PostAsync("/api/v1/identity-providers", Provider(host)));
        return await Ok(await admin.PostAsync($"/api/v1/identity-providers/{(string)p["id"]!}/enable", new { rowVersion = (int)p["rowVersion"]!, note = "Go live" }));
    }

    /// <summary>Starts the round trip in a fresh browser, then calls back with the given code. Returns the browser and the redirect target.</summary>
    private static async Task<(ApiClient Browser, string Location)> RoundTripAsync(WebApplicationFactory<Program> factory, string org, string code, string returnUrl = "/admin/users")
    {
        var browser = new ApiClient(factory);
        var start = await Ok(await browser.PostAsync("/api/v1/auth/sso/start", new { organization = org, returnUrl }));
        var url = new Uri((string)start["redirectUrl"]!);
        var state = System.Web.HttpUtility.ParseQueryString(url.Query)["state"]!;
        var res = await browser.GetAsync($"/api/v1/auth/sso/callback?state={Uri.EscapeDataString(state)}&code={Uri.EscapeDataString(code)}");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return (browser, res.Headers.Location!.OriginalString);
    }

    private Task<long> UserCountAsync(Guid org) => fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.app_user"));

    [Fact] // PLT-14 AC1/AC3/AC4/AC2 with the stub provider: link by verified email then by subject; unlinked, unverified, deactivated, other-organization refused; never creates a user
    public async Task PLT14_GivenStubProvider_WhenCallbacksArrive_ThenMappedOrRefusedAndNoUserCreated()
    {
        var a = await R2.OrgAsync(fx, "sso-a");
        var b = await R2.OrgAsync(fx, "sso-b");
        var adminA = await fx.AdminAsync(a);
        await EnabledProviderAsync(adminA, "idp-a.example.test");
        await EnabledProviderAsync(await fx.AdminAsync(b), "idp-b.example.test");
        var calls = new RecordingHandler();
        await using var factory = StubFactory(calls);
        var usersA = await UserCountAsync(a.Org.OrgId);

        // status for the public sign-in screen
        var status = await Ok(await new ApiClient(factory).GetAsync($"/api/v1/auth/sso/status?org={a.Org.Code}"));
        Assert.True((bool)status["enabled"]!);
        Assert.Equal("Example SSO", (string?)status["providerName"]);

        // AC1: verified email of an existing active user -> linked and signed in, back to the requested page
        var (browser, location) = await RoundTripAsync(factory, a.Org.Code, $"sub-theo|{a.Org.TechEmail}|true");
        Assert.Equal("/admin/users", location);
        Assert.True(browser.HasSession);
        Assert.Equal("Theo Tech", (string?)(await Ok(await browser.GetAsync("/api/v1/auth/me")))["user"]!["name"]);
        Assert.Equal("sub-theo", await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT subject FROM app.external_identity_link WHERE user_id = @u", ("u", a.Org.TechId))));

        // AC1: afterwards the subject alone maps (email no longer needed)
        (browser, location) = await RoundTripAsync(factory, a.Org.Code, "sub-theo|changed@elsewhere.test|false");
        Assert.True(browser.HasSession);

        // AC1 negative: an unlinked identity (unknown email) and an unverified email are refused; no user is created
        (browser, location) = await RoundTripAsync(factory, a.Org.Code, "sub-stranger|stranger@qa-sso-a.test|true");
        Assert.Equal($"/sign-in?org={a.Org.Code}&sso=refused", location);
        Assert.False(browser.HasSession);
        (browser, location) = await RoundTripAsync(factory, a.Org.Code, $"sub-unverified|{a.Org.AdminEmail}|false");
        Assert.EndsWith("sso=refused", location, StringComparison.Ordinal);
        Assert.Equal(usersA, await UserCountAsync(a.Org.OrgId));

        // AC3: the identity linked in A, presented to B's sign-in, maps to no B user
        var usersB = await UserCountAsync(b.Org.OrgId);
        (browser, location) = await RoundTripAsync(factory, b.Org.Code, $"sub-theo|{a.Org.TechEmail}|true");
        Assert.Equal($"/sign-in?org={b.Org.Code}&sso=refused", location);
        Assert.False(browser.HasSession);
        Assert.Equal(usersB, await UserCountAsync(b.Org.OrgId));
        Assert.Equal(0L, await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.external_identity_link")));

        // AC2: provider unreachable -> the failure is shown and local sign-in stays available
        (browser, location) = await RoundTripAsync(factory, a.Org.Code, "down");
        Assert.EndsWith("sso=unavailable", location, StringComparison.Ordinal);
        Assert.True((bool)(await Ok(await browser.GetAsync($"/api/v1/auth/sso/status?org={a.Org.Code}")))["allowLocalSignin"]!);
        await R2.AssertStatusAsync(HttpStatusCode.OK, await browser.PostAsync("/api/v1/auth/sign-in", new { organization = a.Org.Code, email = a.Org.AdminEmail, password = fx.Password }));

        // AC4: a linked user who is deactivated is refused
        var adminAUser = await Ok(await adminA.GetAsync($"/api/v1/users/{a.Org.TechId}"));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await adminA.PostAsync($"/api/v1/users/{a.Org.TechId}/deactivate", new { reason = "Left the company", rowVersion = (int)adminAUser["rowVersion"]! }));
        (browser, location) = await RoundTripAsync(factory, a.Org.Code, "sub-theo|x@y.test|false");
        Assert.EndsWith("sso=refused", location, StringComparison.Ordinal);
        Assert.False(browser.HasSession);

        // refusals are audited as failed sign-ins with the reason; the stub provider never used the HTTP client
        var reasons = await fx.AsAppAsync(a.Org.OrgId, c => Sql.RowsAsync(c, "SELECT new_value->>'reason' FROM audit.audit_event WHERE action = 'security.sign_in_failed' AND new_value->>'method' = 'single_sign_on'"));
        Assert.Contains("identity_not_linked", reasons);
        Assert.Contains("user_inactive", reasons);
        Assert.Empty(calls.Calls);
    }

    [Fact] // the round trip is bound to the browser that started it (login CSRF) and to an intact state
    public async Task PLT14_GivenForeignBrowserOrTamperedState_WhenCallingBack_ThenFailedWithoutSession()
    {
        var o = await R2.OrgAsync(fx, "sso-bind");
        await EnabledProviderAsync(await fx.AdminAsync(o), "idp-bind.example.test");
        await using var factory = StubFactory(new RecordingHandler());
        var starter = new ApiClient(factory);
        var start = await Ok(await starter.PostAsync("/api/v1/auth/sso/start", new { organization = o.Org.Code, returnUrl = "https://evil.example/" }));
        var state = System.Web.HttpUtility.ParseQueryString(new Uri((string)start["redirectUrl"]!).Query)["state"]!;
        var other = new ApiClient(factory);
        var res = await other.GetAsync($"/api/v1/auth/sso/callback?state={Uri.EscapeDataString(state)}&code={Uri.EscapeDataString($"s|{o.Org.TechEmail}|true")}");
        Assert.Equal("/sign-in?sso=failed", res.Headers.Location!.OriginalString);
        Assert.False(other.HasSession);
        res = await starter.GetAsync($"/api/v1/auth/sso/callback?state=tampered{Uri.EscapeDataString(state)}&code=x");
        Assert.EndsWith("sso=failed", res.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.False(starter.HasSession);
        // one attempt per start: the binding cookie is spent, so the same state cannot be replayed from this browser either
        res = await starter.GetAsync($"/api/v1/auth/sso/callback?state={Uri.EscapeDataString(state)}&code={Uri.EscapeDataString($"s|{o.Org.TechEmail}|true")}");
        Assert.EndsWith("sso=failed", res.Headers.Location!.OriginalString, StringComparison.Ordinal);
        // an absolute return address is never followed (no open redirect): a fresh round trip lands on "/"
        var (browser, location) = await RoundTripAsync(factory, o.Org.Code, $"s|{o.Org.TechEmail}|true", returnUrl: "https://evil.example/");
        Assert.Equal("/", location);
        Assert.True(browser.HasSession);
    }

    [Fact] // PLT-04 / PLT-14: the real OpenID Connect provider makes no outbound call unless a provider is configured and enabled, and then only to its configured endpoints
    public async Task PLT14_PLT04_GivenRealProvider_WhenNotConfiguredDisabledOrEnabled_ThenOutboundOnlyToConfiguredTokenEndpoint()
    {
        var o = await R2.OrgAsync(fx, "sso-real");
        var admin = await fx.AdminAsync(o);
        var calls = new RecordingHandler();
        await using var factory = RealFactory(calls);
        var browser = new ApiClient(factory);

        // nothing configured: status off, start refused, no call
        Assert.False((bool)(await Ok(await browser.GetAsync($"/api/v1/auth/sso/status?org={o.Org.Code}")))["enabled"]!);
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await browser.PostAsync("/api/v1/auth/sso/start", new { organization = o.Org.Code }));
        // configured but disabled: still off and no call
        var p = await Ok(await admin.PostAsync("/api/v1/identity-providers", Provider("idp.invalid")));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await browser.PostAsync("/api/v1/auth/sso/start", new { organization = o.Org.Code }));
        Assert.Empty(calls.Calls);

        // enabled: the challenge address is built from configuration (authorization code + PKCE + nonce) without any call
        p = await Ok(await admin.PostAsync($"/api/v1/identity-providers/{(string)p["id"]!}/enable", new { rowVersion = (int)p["rowVersion"]! }));
        var start = await Ok(await browser.PostAsync("/api/v1/auth/sso/start", new { organization = o.Org.Code, returnUrl = "/" }));
        var url = new Uri((string)start["redirectUrl"]!);
        Assert.Equal("https://idp.invalid/authorize", url.GetLeftPart(UriPartial.Path));
        var q = System.Web.HttpUtility.ParseQueryString(url.Query);
        Assert.Equal("wrenchwell-qa", q["client_id"]);
        Assert.Equal("code", q["response_type"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.False(string.IsNullOrEmpty(q["nonce"]));
        Assert.Equal("openid email profile", q["scope"]);
        Assert.Empty(calls.Calls);

        // the callback exchanges the code at the configured token endpoint only; a 503 there is "unavailable"
        var res = await browser.GetAsync($"/api/v1/auth/sso/callback?state={Uri.EscapeDataString(q["state"]!)}&code=abc");
        Assert.EndsWith("sso=unavailable", res.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Equal(["https://idp.invalid/token"], calls.Calls.Select(c => c.ToString()).ToList());
        Assert.False(browser.HasSession);

        // disabled again: a callback with a still-valid state calls nothing
        await Ok(await admin.PostAsync($"/api/v1/identity-providers/{(string)p["id"]!}/disable", new { rowVersion = (int)p["rowVersion"]! }));
        res = await browser.GetAsync($"/api/v1/auth/sso/callback?state={Uri.EscapeDataString(q["state"]!)}&code=abc");
        Assert.EndsWith("sso=failed", res.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Single(calls.Calls);
    }

    [Fact] // PLT-14 AC6 + PLT-45 AC2: the secret is never returned, stored encrypted, redacted in the audit event; edits are logged; SAML is refused (AC5); B's provider is 404 to A
    public async Task PLT14_AC5_AC6_GivenProviderEdits_WhenSaved_ThenSecretNeverShownAuditedAndSamlRefused()
    {
        var a = await R2.OrgAsync(fx, "sso-admin-a");
        var b = await R2.OrgAsync(fx, "sso-admin-b");
        var admin = await fx.AdminAsync(a);
        var created = await admin.PostAsync("/api/v1/identity-providers", Provider("idp-admin.example.test"));
        var text = await created.Content.ReadAsStringAsync();
        await R2.AssertStatusAsync(HttpStatusCode.OK, created);
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
        var p = (JsonNode.Parse(text) as JsonObject)!;
        Assert.True((bool)p["secretSet"]!);
        var id = Guid.Parse((string)p["id"]!);
        Assert.DoesNotContain(Secret, await (await admin.GetAsync("/api/v1/identity-providers")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var stored = await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<byte[]>(c, "SELECT client_secret_enc FROM app.identity_provider WHERE id = @id", ("id", id)));
        Assert.DoesNotContain(Secret, System.Text.Encoding.UTF8.GetString(stored), StringComparison.Ordinal);

        // AC6: edit the issuer and the secret -> audit event with the secret redacted, entry in the change log
        var edited = await Ok(await admin.PutAsync($"/api/v1/identity-providers/{id}", Provider("idp-admin2.example.test", secret: "a-new-secret-456", rowVersion: (int)p["rowVersion"]!, note: "Rotated")));
        Assert.Equal("https://idp-admin2.example.test", (string?)edited["issuer"]);
        var events = await fx.AsAppAsync(a.Org.OrgId, c => Sql.RowsAsync(c, "SELECT coalesce(old_value::text, '') || ' ' || new_value::text FROM audit.audit_event WHERE entity_id = @id", ("id", id)));
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.DoesNotContain(Secret, e, StringComparison.Ordinal));
        Assert.All(events, e => Assert.DoesNotContain("a-new-secret-456", e, StringComparison.Ordinal));
        Assert.Contains(events, e => e.Contains("[redacted]", StringComparison.Ordinal));
        var log = (await Ok(await admin.GetAsync("/api/v1/config-changes?itemType=identity_provider")))["items"]!.AsArray();
        Assert.Contains(log, e => (string?)e!["note"] == "Rotated" && ((string)e["summary"]!).Contains("client secret replaced", StringComparison.Ordinal));
        // a blank secret on edit keeps the stored one
        var kept = await Ok(await admin.PutAsync($"/api/v1/identity-providers/{id}", Provider("idp-admin2.example.test", secret: null, rowVersion: (int)edited["rowVersion"]!)));
        Assert.True((bool)kept["secretSet"]!);
        Assert.Equal(stored.Length > 0, (await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<byte[]>(c, "SELECT client_secret_enc FROM app.identity_provider WHERE id = @id", ("id", id)))).Length > 0);

        // AC5, superseded by Run 2 C-01: SAML 2.0 is offered now; a saml2 provider sent without its SAML fields (no metadata,
        // no certificate) is refused at those fields, never with the old "not available" answer (SamlSignInTests cover SAML)
        var saml = await admin.PostAsync("/api/v1/identity-providers", Provider("idp-saml.example.test", protocol: "saml2"));
        await R2.AssertStatusAsync((HttpStatusCode)422, saml);
        Assert.DoesNotContain("not available", await saml.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        // validation: http (not https) endpoints and a missing secret are refused
        var bad = await admin.PostAsync("/api/v1/identity-providers", new { name = "x", issuer = "http://plain.example.test", authorizationEndpoint = "https://x/a", tokenEndpoint = "https://x/t", jwksUri = "https://x/j", clientId = "c", allowLocalSignin = true });
        var errors = (await ApiClient.JsonAsync(bad))["errors"]!;
        Assert.NotNull(errors["issuer"]);
        Assert.NotNull(errors["clientSecret"]);

        // isolation and permission: B's provider is 404 to A; a technician cannot read or change providers
        var pb = await Ok(await (await fx.AdminAsync(b)).PostAsync("/api/v1/identity-providers", Provider("idp-b2.example.test")));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await admin.PutAsync($"/api/v1/identity-providers/{(string)pb["id"]!}", Provider("hijack.example.test", rowVersion: (int)pb["rowVersion"]!)));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await admin.PostAsync($"/api/v1/identity-providers/{(string)pb["id"]!}/enable", new { rowVersion = (int)pb["rowVersion"]! }));
        var tech = await fx.TechAsync(a);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.GetAsync("/api/v1/identity-providers"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync("/api/v1/identity-providers", Provider("t.example.test")));
    }
}
