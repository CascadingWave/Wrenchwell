using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>
/// Round R6d: Regulated records password aging at sign-in (PLT-12 AC4), the mail secret never in logs (PLT-28 AC2), and
/// one-time tokens in URL paths never in logs, problem bodies or audit values (R6b security observation 1).
/// </summary>
public sealed class R6dSecurityTests(TestDatabase fx)
{
    private ApiClient Anonymous(string ip)
    {
        var c = new ApiClient(R6.Host(fx));
        c.Headers[R6.RemoteIpHeader] = ip;
        return c;
    }

    private static async Task<JsonObject> BodyAsync(HttpResponseMessage res) => JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsObject();

    private Task AgePasswordAsync(Guid org, Guid user, int days) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, $"UPDATE app.credential SET password_set_at = now() - interval '{days} days', row_version = row_version + 1 WHERE user_id = @u", ("u", user)), commit: true);

    // Run 15 R2 (disclosed amendment, F1647): the outcome depended on test order: once another class had loaded the regulated_records content
    // its switch-on notice must be confirmed (409 otherwise). The shipped content is now loaded here first and the switch-on confirms the notice
    // (the R15/R12Pack confirmation helper), so the test no longer depends on what ran before it. Switch-off is unchanged (no notice).
    private async Task SwitchRegulatedAsync(ApiClient admin, string state)
    {
        var packId = await Wrenchwell.Tests.Integration.Run15.R15.RrLoadedAsync(fx);
        object[] confirmations = state == "on" ? [Wrenchwell.Tests.Integration.Run12.R12Pack.Confirmation(Wrenchwell.Tests.Integration.Run15.R15.RrNotice, 1)] : [];
        await R2.OkJsonAsync(await Wrenchwell.Tests.Integration.Run15.R15.RrSwitchAsync(admin, packId, state, null, "QA regulated records " + state, confirmations));
    }

    // Run 9 R3 (disclosed amendment, register K524): AM-05 makes password aging default-on with the Regulated records pack
    // Before (Run 1 R6d): an administrator-set aging value was active only while the pack was on ("off by default and off again when the pack is off").
    // After (AM-05, D39): the administrator-set value is active pack on or off; the pack only supplies a default when the value is NULL (R3IdentityTests AM05_*).
    [Fact] // PLT-12 AC4 (amended by AM-05, K524): a password past the administrator-set aging value stops sign-in with the Regulated records pack off, on and off again; the person sets a new one and re-authenticates with it
    public async Task PLT12_AC4_GivenRegulatedRecordsPackOn_WhenPasswordAged_ThenChangeRequiredAndReauthenticationWithNewPassword()
    {
        var o = await R2.OrgAsync(fx, "r6d-aging");
        var admin = await fx.AdminAsync(o);
        var email = "aging.user@qa-r6d-aging.test";
        var user = await fx.CreateUserAsync(o.Org.OrgId, "Aging User", email, BaselineRoles.Technician);
        await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c, "UPDATE app.tenant_configuration SET password_aging_days = 30, row_version = row_version + 1"), commit: true);
        await AgePasswordAsync(o.Org.OrgId, user, 31);
        var c = Anonymous("198.51.100.71");

        // Run 9 R3 (K524): the pack is off, and the administrator-set aging value already applies (before AM-05 the aged password still signed in)
        var before = await BodyAsync(await c.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password }));
        Assert.Equal("password_expired", (string?)before["status"]);

        await SwitchRegulatedAsync(admin, "on");
        var expired = await c.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password });
        Assert.Equal(HttpStatusCode.OK, expired.StatusCode);
        var e = await BodyAsync(expired);
        Assert.Equal("password_expired", (string?)e["status"]);
        Assert.False((bool)e["needsCode"]!);
        Assert.False(c.HasSession);
        Assert.Equal(2L, await R6.AuditCountAsync(fx, o.Org.OrgId, "security.password_expired", user)); // Run 9 R3 (K524): pack off and pack on both expire (was 1)
        // a wrong password never reaches the aging step
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password + "x" })).StatusCode);

        var ticket = (string)e["ticket"]!;
        Assert.NotNull((await R4Assets.ProblemAsync(await c.PostAsync("/api/v1/auth/password-expired", new { ticket, newPassword = "short" }), (HttpStatusCode)422))["errors"]!["password"]);
        Assert.NotNull((await R4Assets.ProblemAsync(await c.PostAsync("/api/v1/auth/password-expired", new { ticket, newPassword = fx.Password }), (HttpStatusCode)422))["errors"]!["password"]); // not the same one again
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync("/api/v1/auth/password-expired", new { ticket = "forged", newPassword = "Aged-Out-Pass-9271!" })).StatusCode);
        var fresh = "Aged-" + Guid.NewGuid().ToString("N")[..12] + "!";
        var changed = await BodyAsync(await c.PostAsync("/api/v1/auth/password-expired", new { ticket, newPassword = fresh }));
        Assert.Equal("password_changed", (string?)changed["status"]);
        Assert.False(c.HasSession); // no session from the change step: the person signs in again (re-authentication)
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.password_changed' AND entity_id = @u AND new_value ->> 'reason' = 'password aging'", ("u", user)));
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync("/api/v1/auth/password-expired", new { ticket, newPassword = fresh + "2" })).StatusCode); // no longer aged

        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fx.Password })).StatusCode);
        var again = await BodyAsync(await c.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fresh }));
        Assert.NotEqual("password_expired", (string?)again["status"]);

        // Run 9 R3 (K524): the pack switched off again: the administrator-set aging value still applies (before AM-05: "aging no longer applies")
        await AgePasswordAsync(o.Org.OrgId, user, 45);
        await SwitchRegulatedAsync(admin, "off");
        var off = await BodyAsync(await c.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = fresh }));
        Assert.Equal("password_expired", (string?)off["status"]);
    }

    [Fact] // PLT-28 AC2: the mail secret, saved, used for a successful and a failing send and the screen reopened, never reaches the host's log output
    public async Task PLT28_AC2_GivenMailSecret_WhenSavedUsedAndFailing_ThenNeverInLogs()
    {
        var o = await R2.OrgAsync(fx, "r6d-mail-logs");
        var (_, _, admin) = await R6.PersonAsync(fx, o, "Mail Admin", BaselineRoles.Administrator, "198.51.100.72");
        var secret = "MailLog-" + Guid.NewGuid().ToString("N");
        var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink, account: "relay-user", secret: secret);
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/settings/mail/test", new { to = "ada.admin@example.test" }));
        Assert.Contains(sink.Logins, l => l.Secret == secret); // control: the secret was really used
        await sink.DisposeAsync();
        await admin.PostAsync("/api/v1/settings/mail/test", new { to = "ada.admin@example.test" }); // the server is gone: a failing send
        var reopened = await (await admin.GetAsync("/api/v1/settings/mail")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(secret, reopened, StringComparison.Ordinal);

        Assert.Contains(R6.Logs.Lines, l => l.Contains("/api/v1/settings/mail/test", StringComparison.Ordinal)); // control: these requests were logged
        Assert.DoesNotContain(R6.Logs.Lines, l => l.Contains(secret, StringComparison.Ordinal));
    }

    [Fact] // R6b observation 1 (PLT-21 AC1): invitation and password-reset tokens in URL paths never reach logs, problem bodies or audit values; the route template is logged instead
    public async Task R6d_GivenTokensInUrlPaths_WhenRequested_ThenNeverInLogsProblemsOrAudit()
    {
        var o = await R2.OrgAsync(fx, "r6d-path-tokens");
        var (_, _, admin) = await R6.PersonAsync(fx, o, "Path Admin", BaselineRoles.Administrator, "198.51.100.73");
        var role = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Technician);
        var invited = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users", new { fullName = "Path Invitee", email = "path.invitee@qa-r6d-path-tokens.test", roleId = role, allSites = true }));
        var invitation = LinkTokens.Of((string)invited["acceptPath"]!);
        var secretPart = invitation.Split('.')[1];
        var markers = Enumerable.Range(0, 4).Select(_ => "tok" + Guid.NewGuid().ToString("N")).ToArray();

        var anon = Anonymous("198.51.100.74");
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync($"/api/v1/auth/invitations/{invitation}")).StatusCode); // control: the real link opens
        var bodies = new List<string>
        {
            await (await anon.GetAsync($"/api/v1/auth/invitations/{markers[0]}")).Content.ReadAsStringAsync(),
            await (await anon.GetAsync($"/api/v1/auth/password-reset/{markers[1]}")).Content.ReadAsStringAsync(),
            await (await anon.PostAsync($"/api/v1/auth/password-reset/{markers[2]}", new { password = "Whatever-Pass-1234!" })).Content.ReadAsStringAsync(),
            // signed in: a refused request is also audited, by route template when the route carries a token
            await (await admin.GetAsync($"/api/v1/auth/password-reset/{markers[3]}")).Content.ReadAsStringAsync(),
        };

        foreach (var m in markers.Append(secretPart))
        {
            Assert.DoesNotContain(R6.Logs.Lines, l => l.Contains(m, StringComparison.Ordinal));
            Assert.DoesNotContain(bodies, b => b.Contains(m, StringComparison.Ordinal));
            Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event e WHERE to_jsonb(e)::text LIKE '%' || @s || '%'", ("s", m)));
        }

        // control: the requests were logged, by their route template
        Assert.Contains(R6.Logs.Lines, l => l.Contains("Request GET /api/v1/auth/invitations/{token} answered 200", StringComparison.Ordinal));
        Assert.Contains(R6.Logs.Lines, l => l.Contains("Request GET /api/v1/auth/password-reset/{token} answered 404", StringComparison.Ordinal));
    }
}
