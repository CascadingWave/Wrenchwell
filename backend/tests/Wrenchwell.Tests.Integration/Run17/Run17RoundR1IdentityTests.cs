using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R1 (FX17-2, ruling F1901, RS identity): the E2E one-time-code wait is removed by stored signed-in state, never by a test-mode sign-in path,
/// so the TOTP replay rule must hold on a host configured as Production. Regression guard (product unchanged; expected GREEN on eec73dbb).
/// World: a fresh organization; one administrator enrols an authenticator through the real flow (sign-in, enrol/start, enrol/confirm) at step s0.
/// The host is the suite's API host switched to the Production environment, with the fake time source off and a mutable IClock (set to the real
/// time at the start of a step, so the steps are under the test's control and the session timestamps stay near the database's clock).
/// T1: a sign-in with the code of step s1 succeeds (session issued). T2: a second sign-in with the SAME code inside the same step s1 is refused
/// (401 status failed, no session cookie, no extra app.session row, the factor's last_used_at unchanged). T3 (positive control): the code of the
/// next step s2 signs in.
/// </summary>
public sealed class Run17RoundR1IdentityTests(TestDatabase fx)
{
    private sealed class MutableClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }

    private static readonly MutableClock Clock = new();
    private static readonly object Gate = new();
    private static WebApplicationFactory<Program>? _prod;

    private WebApplicationFactory<Program> ProdHost()
    {
        lock (Gate)
        {
            _ = fx.Api;
            return _prod ??= fx.Api.WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Production");
                b.UseSetting("Clock:Fake:Enabled", "false");
                b.ConfigureTestServices(s => s.AddSingleton<IClock>(Clock));
            });
        }
    }

    private static async Task<JsonObject> JsonAsync(HttpResponseMessage res) =>
        (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject) ?? throw new InvalidOperationException("expected a JSON object");

    /// <summary>Enrols the user's authenticator at the clock's current step (the real first sign-in flow); returns the secret.</summary>
    private static async Task<byte[]> EnrolAsync(WebApplicationFactory<Program> host, string org, string email, string password)
    {
        var client = new ApiClient(host);
        var res = await client.PostAsync("/api/v1/auth/sign-in", new { organization = org, email, password });
        var body = await JsonAsync(res);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
        var ticket = (string)body["ticket"]!;
        res = await client.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var start = await JsonAsync(res);
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        res = await client.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId = (string)start["enrolmentId"]!, code = Totp.Code(secret, Totp.StepAt(Clock.UtcNow)) });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(client.HasSession, "enrol/confirm sets the session cookie");
        return secret;
    }

    /// <summary>Password step then /auth/mfa/verify with <paramref name="code"/> on a NEW client (a second browser).</summary>
    private static async Task<(ApiClient Client, HttpResponseMessage Res, JsonObject Body)> SignInAsync(WebApplicationFactory<Program> host, string org, string email, string password, string code)
    {
        var client = new ApiClient(host);
        var res = await client.PostAsync("/api/v1/auth/sign-in", new { organization = org, email, password });
        var body = await JsonAsync(res);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("mfa_required", (string?)body["status"]);
        res = await client.PostAsync("/api/v1/auth/mfa/verify", new { ticket = (string)body["ticket"]!, code });
        return (client, res, await JsonAsync(res));
    }

    private Task<long> SessionsAsync(Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.session WHERE user_id = @u", ("u", user)));

    private Task<string> LastUsedAsync(Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(string_agg(coalesce(last_used_at::text, '-'), ','), '') FROM app.mfa_factor WHERE user_id = @u AND kind = 'authenticator_app'", ("u", user)));

    [Fact] // FX17-2 / F1901 (regression guard, green expected): on a Production host a TOTP code signs in once per step; the same code again in the same step is refused and issues nothing; the next step's code signs in
    public async Task FX17_2_GivenProductionHost_WhenSameTotpCodeTwiceInOneStep_ThenSecondRefusedAndNextStepAccepted()
    {
        var host = ProdHost();
        Assert.Equal("Production", host.Services.GetRequiredService<IHostEnvironment>().EnvironmentName); // setup: the host really is Production
        Assert.Same(Clock, host.Services.GetRequiredService<IClock>()); // setup: the host reads the test's clock

        var key = Guid.NewGuid().ToString("N")[..8];
        var org = await fx.SeedOrgAsync($"qa-r17r1-{key}", $"QA R17 R1 {key}");
        var email = $"totp.{key}@qa-r17r1-{key}.test";
        var user = await fx.CreateUserAsync(org.OrgId, "Tia Totp", email, BaselineRoles.Administrator);

        // the clock at the start of the current real step (+2 s), so each step is entered deliberately
        var s0 = Totp.StepAt(DateTimeOffset.UtcNow);
        Clock.UtcNow = DateTimeOffset.FromUnixTimeSeconds(s0 * Totp.StepSeconds + 2);
        var secret = await EnrolAsync(host, org.Code, email, fx.Password);

        // T1: step s1, first use of its code
        Clock.UtcNow = Clock.UtcNow.AddSeconds(Totp.StepSeconds);
        var s1 = Totp.StepAt(Clock.UtcNow);
        Assert.Equal(s0 + 1, s1);
        var code1 = Totp.Code(secret, s1);
        var first = await SignInAsync(host, org.Code, email, fx.Password, code1);
        Assert.True(first.Res.StatusCode == HttpStatusCode.OK, $"the first use of the step's code signs in (got {(int)first.Res.StatusCode} {first.Body.ToJsonString()})");
        Assert.True(first.Client.HasSession, "the first sign-in sets the session cookie");
        var sessionsAfterFirst = await SessionsAsync(org.OrgId, user);
        var lastUsedAfterFirst = await LastUsedAsync(org.OrgId, user);

        // T2: the SAME code, same step (10 s later), from a second browser
        Clock.UtcNow = Clock.UtcNow.AddSeconds(10);
        Assert.Equal(s1, Totp.StepAt(Clock.UtcNow));
        var replay = await SignInAsync(host, org.Code, email, fx.Password, code1);
        Assert.True(replay.Res.StatusCode == HttpStatusCode.Unauthorized, $"a replayed code in the same step is refused with 401 (got {(int)replay.Res.StatusCode} {replay.Body.ToJsonString()})");
        Assert.Equal("failed", (string?)replay.Body["status"]);
        Assert.False(replay.Client.HasSession, "the replayed code sets no session cookie");
        Assert.Equal(sessionsAfterFirst, await SessionsAsync(org.OrgId, user));
        Assert.Equal(lastUsedAfterFirst, await LastUsedAsync(org.OrgId, user));

        // T3 (positive control): the next step's code signs in
        Clock.UtcNow = Clock.UtcNow.AddSeconds(Totp.StepSeconds);
        var s2 = Totp.StepAt(Clock.UtcNow);
        Assert.Equal(s1 + 1, s2);
        var next = await SignInAsync(host, org.Code, email, fx.Password, Totp.Code(secret, s2));
        Assert.True(next.Res.StatusCode == HttpStatusCode.OK, $"the next step's code signs in (got {(int)next.Res.StatusCode} {next.Body.ToJsonString()})");
        Assert.True(next.Client.HasSession, "the next step's sign-in sets the session cookie");
        Assert.Equal(sessionsAfterFirst + 1, await SessionsAsync(org.OrgId, user));
    }
}
