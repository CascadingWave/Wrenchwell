using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R4 security baseline (mail server and SSO findings), red first against 89d6c1fd. Fresh organizations, synthetic data, the in-process
/// SMTP sink on 127.0.0.1 and a recording OIDC HTTP handler (no network).
/// S17-3 (MailSettingsService.cs:35-42, MailTransport.cs): an organization whose platform.organization.deployment_mode is 'hosted' (the per-organization
///   mode PrivateNetworkPolicy already reads for identity providers) cannot save a mail server whose host is loopback, private or link-local
///   (127.0.0.1, ::1, localhost, 10.x, 192.168.x, 169.254.169.254): 422 coded or field error, nothing saved; a test send through a private host
///   saved before the organization became hosted is refused 422 and the sink receives nothing. Control: an installed organization saves and
///   test-sends through 127.0.0.1 as before. The failure reason of a connect error is one generic text: no SocketError name (installed org, a
///   closed local port).
/// S17-4 (ConfigEndpoints.cs:225): with Notifications:PublicBaseUrl = https://wrenchwell.r17r4.test and the request arriving over http (the
///   in-process server; behind a TLS proxy), the OIDC redirect_uri of sso/start and of the token exchange is
///   https://wrenchwell.r17r4.test/api/v1/auth/sso/callback. Control: without a public base URL it stays the request's own address.
/// </summary>
public sealed class Run17RoundR4MailSsoTests(TestDatabase fx)
{
    private static readonly string[] PrivateHosts = ["127.0.0.1", "::1", "localhost", "10.20.30.40", "192.168.1.25", "169.254.169.254"];

    private async Task<(SeededOrg Org, ApiClient Admin)> OrgAsync(string tag)
    {
        var key = Guid.NewGuid().ToString("N")[..8];
        var org = await fx.SeedOrgAsync($"qa-r17r4{tag}-{key}", $"QA R17 R4 {tag} {key}");
        return (org, await fx.SessionAsync(org.Code, org.AdminEmail));
    }

    private Task MakeHostedAsync(Guid org) =>
        fx.SuperExecAsync("UPDATE platform.organization SET deployment_mode = 'hosted', row_version = row_version + 1 WHERE id = @o", ("o", org));

    private static async Task<HttpResponseMessage> SaveMailAsync(ApiClient admin, string host, int port)
    {
        var current = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/settings/mail"));
        return await admin.PutAsync("/api/v1/settings/mail", new
        {
            host, port, security = "none", senderName = "Wrenchwell QA", senderAddress = "noreply@qa.test", accountName = (string?)null, secret = (string?)null,
            clearSecret = false, rowVersion = (int)current["rowVersion"]!,
        });
    }

    private static async Task AssertCoded422Async(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity, $"{what}: expected 422, got {(int)res.StatusCode} {text}");
        var body = JsonNode.Parse(text) as JsonObject;
        var coded = body is not null && ((body["code"] is JsonValue c && !string.IsNullOrEmpty((string?)c)) || (body["errors"] is JsonObject e && e.Count > 0));
        Assert.True(coded, $"{what}: the 422 carries a code or a field error: {text}");
    }

    private Task<string> StoredHostAsync(Guid org) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(mail_host, '(none)') FROM app.tenant_configuration"));

    [Fact] // S17-3 (red first): a hosted organization saving a loopback, private or link-local mail host is refused 422 and nothing is saved; control: the installed organization saved 127.0.0.1 before
    public async Task S17_3_GivenHostedOrganization_WhenSavingPrivateMailHost_Then422AndNothingSaved()
    {
        var (org, admin) = await OrgAsync("mh");
        await using var sink = new SmtpSink();
        // control (installed): the sink on 127.0.0.1 is accepted, as in PLT-28
        var installed = await SaveMailAsync(admin, "127.0.0.1", sink.Port);
        Assert.True(installed.StatusCode == HttpStatusCode.OK, $"control: an installed organization may use a local mail server (got {(int)installed.StatusCode})");
        Assert.Equal("127.0.0.1", await StoredHostAsync(org.OrgId));
        // clear it, then become hosted
        var cleared = await SaveMailAsync(admin, string.Empty, 25);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal("(none)", await StoredHostAsync(org.OrgId));
        await MakeHostedAsync(org.OrgId);

        var accepted = new List<string>();
        foreach (var host in PrivateHosts)
        {
            var res = await SaveMailAsync(admin, host, 25);
            if (res.StatusCode != HttpStatusCode.UnprocessableEntity) { accepted.Add($"{host} -> {(int)res.StatusCode}"); continue; }
            await AssertCoded422Async(res, $"hosted save of {host}");
        }

        Assert.True(accepted.Count == 0, "hosted organization saved private mail hosts: " + string.Join(", ", accepted));
        Assert.Equal("(none)", await StoredHostAsync(org.OrgId));
    }

    [Fact] // S17-3 (red first): a hosted organization whose saved mail host is 127.0.0.1 (saved while installed) cannot test-send through it: 422, the sink receives nothing
    public async Task S17_3_GivenHostedOrganizationWithPrivateSavedHost_WhenTestSending_Then422AndNothingSent()
    {
        var (org, admin) = await OrgAsync("mt");
        await using var sink = new SmtpSink();
        Assert.Equal(HttpStatusCode.OK, (await SaveMailAsync(admin, "127.0.0.1", sink.Port)).StatusCode);
        // control (installed): the test send goes through
        var ok = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/settings/mail/test", new { to = "ada.admin@example.test" }));
        Assert.Equal("sent", (string?)ok["outcome"]);
        Assert.Single(sink.Messages);

        await MakeHostedAsync(org.OrgId);
        var res = await admin.PostAsync("/api/v1/settings/mail/test", new { to = "ada.admin@example.test" });
        await AssertCoded422Async(res, "hosted test send through 127.0.0.1");
        Assert.Single(sink.Messages); // nothing more reached the local port
    }

    [Fact] // S17-3 (red first): a connect error is reported as one generic reason: no SocketError name (installed organization, a closed local port)
    public async Task S17_3_GivenClosedMailPort_WhenTestSending_ThenFailureReasonIsGenericWithoutSocketErrorCode()
    {
        var (_, admin) = await OrgAsync("mc");
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop(); // closed: a connect is refused
        }

        Assert.Equal(HttpStatusCode.OK, (await SaveMailAsync(admin, "127.0.0.1", port)).StatusCode);
        var res = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/settings/mail/test", new { to = "ada.admin@example.test" }));
        Assert.Equal("failed", (string?)res["outcome"]);
        var reason = (string?)res["reason"] ?? string.Empty;
        Assert.False(string.IsNullOrWhiteSpace(reason), "setup: a failed send states a reason");
        var leaked = Enum.GetNames<SocketError>().Where(n => n.Length >= 6 && reason.Contains(n, StringComparison.Ordinal)).ToList();
        Assert.True(leaked.Count == 0, $"the connect failure reason names no socket error ({string.Join(", ", leaked)}): {reason}");
    }

    // ------------------------------------------------------------------ S17-4 OIDC redirect_uri

    /// <summary>Records the URI and the form body of every outbound OIDC request; answers 503 (no network).</summary>
    private sealed class BodyRecordingHandler : HttpMessageHandler
    {
        public List<(Uri Uri, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (Calls) Calls.Add((request.RequestUri!, body));
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }
    }

    private const string PublicBase = "https://wrenchwell.r17r4.test";

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> SsoHost(BodyRecordingHandler calls, string? publicBase)
    {
        _ = fx.Api;
        return fx.Api.WithWebHostBuilder(b =>
        {
            if (publicBase is not null)
            {
                b.UseSetting("Notifications:PublicBaseUrl", publicBase);
                b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?> { ["Notifications:PublicBaseUrl"] = publicBase }));
            }

            b.ConfigureTestServices(s => s.AddHttpClient(OidcExternalLoginProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => calls));
        });
    }

    private static async Task EnabledOidcProviderAsync(ApiClient admin)
    {
        const string host = "idp.r17r4.invalid";
        var p = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/identity-providers", new
        {
            name = "QA SSO", protocol = "oidc", issuer = $"https://{host}", authorizationEndpoint = $"https://{host}/authorize", tokenEndpoint = $"https://{host}/token",
            jwksUri = $"https://{host}/jwks", clientId = "wrenchwell-qa", clientSecret = "qa-client-secret-r17r4", scopes = (string?)null, emailClaim = (string?)null,
            linkByVerifiedEmail = true, allowLocalSignin = true, rowVersion = (int?)null, note = "QA provider",
        }));
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/identity-providers/{(string)p["id"]!}/enable", new { rowVersion = (int)p["rowVersion"]!, note = "Go live" }));
    }

    /// <summary>sso/start then the callback; returns the redirect_uri of the challenge and of the token request.</summary>
    private static async Task<(string Challenge, string? Token)> RedirectUrisAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, BodyRecordingHandler calls, string orgCode)
    {
        var browser = new ApiClient(host);
        var start = await R2.OkJsonAsync(await browser.PostAsync("/api/v1/auth/sso/start", new { organization = orgCode, returnUrl = "/" }));
        var q = System.Web.HttpUtility.ParseQueryString(new Uri((string)start["redirectUrl"]!).Query);
        await browser.GetAsync($"/api/v1/auth/sso/callback?state={Uri.EscapeDataString(q["state"]!)}&code=abc");
        var token = calls.Calls.LastOrDefault(c => c.Uri.AbsolutePath == "/token").Body;
        return (q["redirect_uri"]!, token is null ? null : System.Web.HttpUtility.ParseQueryString(token)["redirect_uri"]);
    }

    [Fact] // S17-4 (red first): behind a TLS proxy (request over http) with a configured public base URL, the OIDC redirect_uri is the public https callback, in the challenge and in the token request; control: no public base URL -> the request's own address
    public async Task S17_4_GivenPublicBaseUrlAndHttpRequest_WhenSsoStarts_ThenRedirectUriIsPublicHttpsCallback()
    {
        var (org, admin) = await OrgAsync("sso");
        await EnabledOidcProviderAsync(admin);

        // control: no public base URL configured
        var controlCalls = new BodyRecordingHandler();
        await using (var plain = SsoHost(controlCalls, null))
        {
            var (challenge, _) = await RedirectUrisAsync(plain, controlCalls, org.Code);
            Assert.Equal("http://localhost/api/v1/auth/sso/callback", challenge);
        }

        var calls = new BodyRecordingHandler();
        await using var proxied = SsoHost(calls, PublicBase);
        Assert.Equal(PublicBase, proxied.Services.GetRequiredService<IConfiguration>()["Notifications:PublicBaseUrl"]); // setup: the host sees the setting
        var (publicChallenge, tokenRedirect) = await RedirectUrisAsync(proxied, calls, org.Code);
        Assert.Equal($"{PublicBase}/api/v1/auth/sso/callback", publicChallenge);
        Assert.True(tokenRedirect is not null, "setup: the callback exchanged the code at the token endpoint");
        Assert.Equal($"{PublicBase}/api/v1/auth/sso/callback", tokenRedirect);
    }
}
