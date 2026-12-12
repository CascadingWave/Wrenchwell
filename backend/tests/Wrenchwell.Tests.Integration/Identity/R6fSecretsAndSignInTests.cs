using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Config;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// Gate 4 Compliance/Security fix loop, round R6f (decision D84): finding 7 (client-operation replay stored shown-once
/// secrets), finding 10 (password reset had no per-account throttle) and finding 11 (OIDC endpoints could point at private
/// addresses in hosted mode). Red before the fix, green after; each with a control.
/// </summary>
public sealed class R6fSecretsAndSignInTests(TestDatabase fx)
{
    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];

    // ---------------------------------------------------------------- finding 7

    [Fact] // R6f finding 7 (Low/Medium): a key creation sent with a client operation id keeps no response body, and a replay never returns the key again
    public async Task R6f_F7_GivenKeyCreatedWithOperationId_WhenReplayed_ThenNoStoredSecretAndReplayRefused()
    {
        var o = await R2.OrgAsync(fx, "r6f-replay");
        var admin = await fx.AdminAsync(o);
        var account = await R6.ServiceAccountAsync(admin, o.Org.AdminId, "Replay probe " + Suffix(), "assets.view");
        var op = "op-" + Guid.NewGuid().ToString("N");
        var body = new { label = "qa", scopes = new[] { "assets.view" }, expiresOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30) };
        admin.Headers["X-Client-Operation-Id"] = op;
        try
        {
            var first = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/service-accounts/{account}/keys", body));
            var key = (string)first["key"]!;
            var stored = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c,
                "SELECT coalesce(response_body::text, '') FROM app.idempotency_key WHERE idempotency_key = @k", ("k", op)));
            Assert.DoesNotContain(key.Split('.')[2], stored, StringComparison.Ordinal);

            var replay = await admin.PostAsync($"/api/v1/service-accounts/{account}/keys", body);
            Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
            Assert.DoesNotContain(key.Split('.')[2], await replay.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.api_key WHERE service_account_id = @a", ("a", account))); // still one key
        }
        finally
        {
            admin.Headers.Remove("X-Client-Operation-Id");
        }
    }

    // ---------------------------------------------------------------- finding 10

    private static ApiClient Anonymous(TestDatabase fx)
    {
        var c = new ApiClient(R6.Host(fx));
        c.Headers[R6.RemoteIpHeader] = "198.51.100.41";
        return c;
    }

    [Fact] // R6f finding 10 (Low): one reset email per account per cooldown (rule data); a request inside it gets the same generic answer and sends nothing
    public async Task R6f_F10_GivenRecentResetRequest_WhenRequestedAgainWithinCooldown_ThenSameAnswerAndNothingSent()
    {
        var o = await R2.OrgAsync(fx, "r6f-reset");
        var email = $"rita.{Suffix()}@{o.Org.Code}.test";
        var user = await fx.CreateUserAsync(o.Org.OrgId, "Rita Reset", email, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician);
        const string rows = "SELECT count(*) FROM app.password_reset_request WHERE user_id = @u";

        var first = await Anonymous(fx).PostAsync("/api/v1/auth/password-reset", new { organization = o.Org.Code, email });
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, rows, ("u", user)));
        var second = await Anonymous(fx).PostAsync("/api/v1/auth/password-reset", new { organization = o.Org.Code, email });
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, rows, ("u", user))); // nothing new issued, the first link stays valid
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'security.password_reset_requested' AND entity_id = @u AND new_value->>'outcome' = 'throttled'", ("u", user)));

        // control: once the cooldown has passed a new link is issued
        await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c,
            "UPDATE app.password_reset_request SET requested_at = requested_at - interval '1 hour', row_version = row_version + 1 WHERE user_id = @u", ("u", user)), commit: true);
        await Anonymous(fx).PostAsync("/api/v1/auth/password-reset", new { organization = o.Org.Code, email });
        Assert.Equal(2L, await fx.CountAsync(o.Org.OrgId, rows, ("u", user)));
    }

    // ---------------------------------------------------------------- finding 11

    private static object Provider(string host) => new
    {
        name = "Internal SSO", protocol = "oidc", issuer = $"https://{host}", authorizationEndpoint = $"https://{host}/authorize", tokenEndpoint = $"https://{host}/token",
        jwksUri = $"https://{host}/jwks", clientId = "wrenchwell-qa", clientSecret = "qa-client-secret-value-456", scopes = (string?)null, emailClaim = (string?)null,
        linkByVerifiedEmail = true, allowLocalSignin = true, rowVersion = (int?)null, note = "QA provider",
    };

    private Task SetModeAsync(Guid org, string mode) =>
        fx.SuperExecAsync("UPDATE platform.organization SET deployment_mode = @m, row_version = row_version + 1 WHERE id = @o", ("m", mode), ("o", org));

    private static async Task<string> CallbackAsync(WebApplicationFactory<Program> factory, string org)
    {
        var browser = new ApiClient(factory);
        var start = await R2.OkJsonAsync(await browser.PostAsync("/api/v1/auth/sso/start", new { organization = org, returnUrl = "/" }));
        var state = System.Web.HttpUtility.ParseQueryString(new Uri((string)start["redirectUrl"]!).Query)["state"]!;
        var res = await browser.GetAsync($"/api/v1/auth/sso/callback?state={Uri.EscapeDataString(state)}&code=abc");
        return res.Headers.Location!.OriginalString;
    }

    [Fact] // R6f finding 11 (Low): in hosted mode the OIDC endpoints may not be loopback/private/link-local addresses (no SSRF); installed mode allows an internal provider
    public async Task R6f_F11_GivenHostedOrganization_WhenProviderPointsAtPrivateAddress_ThenRefusedWithoutOutboundCall()
    {
        var o = await R2.OrgAsync(fx, "r6f-oidc");
        var admin = await fx.AdminAsync(o);
        var calls = new RecordingHandler();
        await using var factory = fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddHttpClient(OidcExternalLoginProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => calls)));

        // installed mode (the default for this organization): an internal provider is allowed and called
        var p = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/identity-providers", Provider("127.0.0.1")));
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/identity-providers/{(string)p["id"]!}/enable", new { rowVersion = (int)p["rowVersion"]!, note = "Go live" }));
        Assert.EndsWith("sso=unavailable", await CallbackAsync(factory, o.Org.Code), StringComparison.Ordinal);
        Assert.Single(calls.Calls);

        await SetModeAsync(o.Org.OrgId, "hosted");
        try
        {
            // hosted: saving a private literal address is refused ...
            foreach (var host in new[] { "10.1.2.3", "169.254.169.254", "[::1]", "localhost" })
            {
                await R2.AssertStatusAsync((HttpStatusCode)422, await admin.PostAsync("/api/v1/identity-providers", Provider(host)));
            }

            // ... and a provider saved earlier is never called at a private address
            Assert.EndsWith("sso=unavailable", await CallbackAsync(factory, o.Org.Code), StringComparison.Ordinal);
            Assert.Single(calls.Calls);
        }
        finally
        {
            await SetModeAsync(o.Org.OrgId, "installed");
        }
    }
}
