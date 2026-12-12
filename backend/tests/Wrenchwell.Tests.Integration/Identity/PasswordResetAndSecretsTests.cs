using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// Password reset by email and secrets handling (PLT-21 AC1, AC4, AC5 and the R1 carry item "password reset by email"):
/// the same answer whether or not the account exists, a single-use expiring link carried in the path and handed to the
/// notification service as a secret, and no secret value (reset token, API key, mail password) in logs, audit values,
/// stored notifications or URLs.
/// </summary>
public sealed partial class PasswordResetAndSecretsTests(TestDatabase fx)
{
    [GeneratedRegex(@"/password-reset[/#]([0-9a-f]{32}\.[A-Za-z0-9_\-]+)")] // Run 2 C-16: fragment or path form
    private static partial Regex LinkPattern();

    private static ApiClient Anonymous(TestDatabase fx)
    {
        var c = new ApiClient(R6.Host(fx));
        c.Headers[R6.RemoteIpHeader] = "198.51.100.40";
        return c;
    }

    private Task AgeRequestsAsync(Guid org, Guid user) =>
        fx.AsAppAsync(org, cn => Sql.ExecAsync(cn,
            "UPDATE app.password_reset_request SET requested_at = requested_at - interval '1 hour', row_version = row_version + 1 WHERE user_id = @u", ("u", user)), commit: true);

    private static async Task<string> DeliveredTokenAsync(TestDatabase fx, SmtpSink sink, Guid org, int expected)
    {
        await fx.MakeOutboxDueAsync(org);
        await fx.DeliverAsync(org);
        // only the reset messages count (creating a user also mails an invitation when the mail server is configured)
        var resets = sink.Messages.Select(m => m.Unfold()).Where(LinkTokens.HasResetLink).ToList();
        Assert.Equal(expected, resets.Count);
        var text = resets[^1];
        return LinkPattern().Match(text).Groups[1].Value;
    }

    [Fact] // PLT-21 (R1 carry): reset by email: generic answer, single-use link in the path, expiry, policy applied, sessions ended; no token in logs, audit, inbox or outbox
    public async Task PLT21_GivenResetRequest_WhenLinkUsed_ThenSingleUseGenericAndSecretNeverStoredOrLogged()
    {
        var o = await R2.OrgAsync(fx, "r6-reset");
        var admin = await fx.AdminAsync(o);
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink);
        var email = $"ursula.{Guid.NewGuid():N}"[..20] + $"@{o.Org.Code}.test";
        var user = await fx.CreateUserAsync(o.Org.OrgId, "Ursula Reset", email, BaselineRoles.Technician);
        var oldSession = await fx.SessionAsync(o.Org.Code, email);

        var known = await Anonymous(fx).PostAsync("/api/v1/auth/password-reset", new { organization = o.Org.Code, email });
        var unknown = await Anonymous(fx).PostAsync("/api/v1/auth/password-reset", new { organization = o.Org.Code, email = "nobody-" + email });
        var noOrg = await Anonymous(fx).PostAsync("/api/v1/auth/password-reset", new { organization = "qa-no-such-org", email });
        Assert.Equal(HttpStatusCode.Accepted, known.StatusCode);
        var body = await known.Content.ReadAsStringAsync();
        Assert.Equal(body, await unknown.Content.ReadAsStringAsync()); // the answer does not reveal whether the address exists
        Assert.Equal(body, await noOrg.Content.ReadAsStringAsync());
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.password_reset_request WHERE user_id = @u", ("u", user)));

        var token = await DeliveredTokenAsync(fx, sink, o.Org.OrgId, 1);
        Assert.False(string.IsNullOrEmpty(token), "the email carries the reset link");
        var secret = token.Split('.')[1];
        // stored only as a hash: not in the reset row, the outbox, the in-app notification or the audit trail
        foreach (var sql in new[]
        {
            "SELECT count(*) FROM app.password_reset_request r WHERE to_jsonb(r)::text LIKE '%' || @s || '%'",
            "SELECT count(*) FROM app.outbox_message m WHERE to_jsonb(m)::text LIKE '%' || @s || '%'",
            "SELECT count(*) FROM app.notification n WHERE to_jsonb(n)::text LIKE '%' || @s || '%'",
            "SELECT count(*) FROM audit.audit_event e WHERE to_jsonb(e)::text LIKE '%' || @s || '%'",
        })
        {
            Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, sql, ("s", secret)));
        }

        // the link opens (path, not query string), refuses a weak password, then sets a good one once
        var c = Anonymous(fx);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"/api/v1/auth/password-reset/{token}")).StatusCode);
        Assert.NotNull((await R4Assets.ProblemAsync(await c.PostAsync($"/api/v1/auth/password-reset/{token}", new { password = "short" }), (HttpStatusCode)422))["errors"]!["password"]);
        var newPassword = "Reset-" + Guid.NewGuid().ToString("N")[..12] + "!";
        await R2.OkJsonAsync(await c.PostAsync($"/api/v1/auth/password-reset/{token}", new { password = newPassword }));
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync($"/api/v1/auth/password-reset/{token}", new { password = newPassword + "x" })).StatusCode); // single use
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/v1/auth/password-reset/{token}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldSession.GetAsync("/api/v1/auth/me")).StatusCode); // every session ended
        var signIn = await Anonymous(fx).PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = newPassword });
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, "security.password_reset", user));
        Assert.Equal(2L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.password_reset_requested'"));

        // an expired link is refused like an unknown one; a newer request supersedes an older open one (each earlier request
        // is first moved past the per-account cooldown, R6f finding 10)
        await AgeRequestsAsync(o.Org.OrgId, user);
        await Anonymous(fx).PostAsync("/api/v1/auth/password-reset", new { organization = o.Org.Code, email });
        var expiring = await DeliveredTokenAsync(fx, sink, o.Org.OrgId, 2);
        await AgeRequestsAsync(o.Org.OrgId, user);
        await Anonymous(fx).PostAsync("/api/v1/auth/password-reset", new { organization = o.Org.Code, email });
        var newest = await DeliveredTokenAsync(fx, sink, o.Org.OrgId, 3);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/v1/auth/password-reset/{expiring}")).StatusCode); // superseded
        await fx.AsAppAsync(o.Org.OrgId, cn => Sql.ExecAsync(cn,
            "UPDATE app.password_reset_request SET requested_at = now() - interval '3 hours', expires_at = now() - interval '1 second', row_version = row_version + 1 WHERE user_id = @u AND used_at IS NULL", ("u", user)), commit: true);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/v1/auth/password-reset/{newest}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/v1/auth/password-reset/not-a-token")).StatusCode);

        // the host's own logs never carry a token (requests above went through the capturing host)
        Assert.DoesNotContain(R6.Logs.Lines, l => l.Contains(secret, StringComparison.Ordinal) || l.Contains(newest.Split('.')[1], StringComparison.Ordinal));
    }

    [Fact] // PLT-21 AC1: a mail password, an API key and a reset token entered: logs, audit values, stored notifications and URLs hold none of them; audit shows the secret as redacted
    public async Task PLT21_AC1_GivenSecretsEntered_WhenLogsAuditAndUrlsScanned_ThenNoSecretValues()
    {
        var o = await R2.OrgAsync(fx, "r6-secrets");
        var admin = await fx.AdminAsync(o);
        var mailSecret = "Mail-" + Guid.NewGuid().ToString("N");
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink, account: "relay-user", secret: mailSecret);
        var account = await R6.ServiceAccountAsync(admin, o.Org.AdminId, "Secret sweep " + Guid.NewGuid().ToString("N")[..4], "assets.view");
        var key = (string)(await R6.KeyAsync(admin, account, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(9)))["key"]!;
        using (var http = R6.Host(fx).CreateClient())
        {
            http.DefaultRequestHeaders.Add("X-Api-Key", key);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/v1/assets")).StatusCode);
            await http.GetAsync($"/api/v1/assets/{Guid.NewGuid()}"); // a refused request is logged (by route)
        }

        await Anonymous(fx).PostAsync("/api/v1/auth/password-reset", new { organization = o.Org.Code, email = o.Org.AdminEmail });
        var token = await DeliveredTokenAsync(fx, sink, o.Org.OrgId, 1);
        var secrets = new[] { mailSecret, key.Split('.')[2], token.Split('.')[1] };
        foreach (var s in secrets)
        {
            Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event e WHERE to_jsonb(e)::text LIKE '%' || @s || '%'", ("s", s)));
            Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.notification n WHERE to_jsonb(n)::text LIKE '%' || @s || '%'", ("s", s)));
            Assert.DoesNotContain(R6.Logs.Lines, l => l.Contains(s, StringComparison.Ordinal));
        }

        // the mail secret change is audited as the fact that it changed, never the value; at rest it is encrypted (PLT-21 AC3,
        // also PLT28_AC2). Before R6f this line counted any "[redacted]" member, which an over-redacted password_min_length
        // satisfied (finding 9); it now checks the mail event itself.
        Assert.True(await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event e WHERE e.action = 'configuration.mail_changed' AND e.new_value->>'credential_changed' = 'true'") >= 1);
        var stored = await fx.AsAppAsync(o.Org.OrgId, cn => Sql.ScalarAsync<byte[]>(cn, "SELECT mail_secret_enc FROM app.tenant_configuration"));
        Assert.DoesNotContain(mailSecret, System.Text.Encoding.UTF8.GetString(stored), StringComparison.Ordinal);
        Assert.True(stored.Length > mailSecret.Length);
    }

    [Fact] // PLT-21 AC5: a business value change is audited with old and new values in full (redaction touches secret-looking names only)
    public async Task PLT21_AC5_GivenBusinessValueChange_WhenAuditRead_ThenOldAndNewShownInFull()
    {
        var o = await R2.OrgAsync(fx, "r6-secrets");
        var admin = await fx.AdminAsync(o);
        var team = Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/teams", new { name = "Token Ring crew " + Guid.NewGuid().ToString("N")[..4], description = "PIN press line", siteId = o.Org.SiteId })))["id"]!);
        var rv = (int)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/teams/{team}")))["rowVersion"]!;
        await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/teams/{team}", new { name = "Token Ring crew renamed", description = "Secret sauce line", siteId = o.Org.SiteId, rowVersion = rv }));
        var ev = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT old_value::text || ' => ' || new_value::text FROM audit.audit_event WHERE action = 'team.updated' AND entity_id = @t", ("t", team)));
        Assert.Contains("PIN press line", ev, StringComparison.Ordinal);
        Assert.Contains("Secret sauce line", ev, StringComparison.Ordinal);
        Assert.Contains("Token Ring crew renamed", ev, StringComparison.Ordinal);
        Assert.DoesNotContain("redacted", ev, StringComparison.Ordinal);
    }

    [Fact] // PLT-21 AC4: route scan: no endpoint takes a token, key, password or secret from the query string; reset and invitation tokens are path segments
    public void PLT21_AC4_GivenAllRoutes_WhenScanned_ThenNoSecretInQueryString()
    {
        var endpoints = fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        Assert.True(endpoints.Count > 100);
        var offenders = new List<string>();
        foreach (var e in endpoints)
        {
            var method = e.Metadata.GetMetadata<MethodInfo>();
            if (method is null) continue;
            var routeNames = e.RoutePattern.Parameters.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var p in method.GetParameters())
            {
                var t = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
                var simple = t == typeof(string) || t.IsPrimitive || t == typeof(Guid);
                if (simple && !routeNames.Contains(p.Name!) && IsSecretName(p.Name!)) offenders.Add($"{e.RoutePattern.RawText} ?{p.Name}");
            }
        }

        Assert.Empty(offenders);
        Assert.Contains(endpoints, e => e.RoutePattern.RawText == "/api/v1/auth/password-reset/{token}");
        Assert.Contains(endpoints, e => e.RoutePattern.RawText == "/api/v1/auth/invitations/{token}");
        // control: the detector is not blind
        Assert.True(IsSecretName("token"));
        Assert.True(IsSecretName("apiKey"));
        Assert.False(IsSecretName("search"));
    }

    private static bool IsSecretName(string name) =>
        new[] { "token", "password", "secret", "apikey", "api_key", "accesstoken" }.Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase));
}
