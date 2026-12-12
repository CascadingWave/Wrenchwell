using System.Collections;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R4 security baseline (identity findings), red first against 89d6c1fd. Synthetic data only; every organization and operator is fresh.
/// S17-1 (OperatorAuthService.cs:88-126): an operator enrolment ticket opens nothing once the operator has an active verified factor (as the tenant
///   MfaService.EnterAsync does): enrol/start and enrol/confirm with that ticket are refused 422 (coded or field error) and no factor or recovery
///   code changes. Control: the first enrolment through the same ticket succeeds.
/// S17-8 (UserAndRoleServices.cs:671-676, RequestLimits.cs:150-165): a wrong current password on POST /api/v1/account/password counts as a sign-in
///   failure (app.credential.failed_attempts, audit security.sign_in_failed); at the lockout threshold the change is refused even with the right
///   password and nothing changes; once the lock has ended (locked_until moved into the past) the right password changes it (control). The route
///   is a credential route (per-address "credentials" policy).
/// S17-10 (BadgeService.cs:85-109): the per-device badge limiter cannot be reset by rotating the client DeviceId from one source address (after
///   the lockout threshold of unrecognised badges from address A, a fresh DeviceId from A is 429 rate_limited; address B is not limited, control);
///   a key whose failures have all aged out of the window is removed from the limiter's dictionary; /api/v1/auth/badge/* are credential routes.
/// </summary>
public sealed class Run17RoundR4IdentityTests(TestDatabase fx)
{
    private const string ClientAddressHeader = "X-Test-Client-Address";

    private static async Task<JsonObject> JsonAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        return (string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject) ?? new JsonObject();
    }

    /// <summary>422 with a machine-readable reason: a "code" member or at least one field under "errors".</summary>
    private static async Task AssertCoded422Async(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity, $"{what}: expected 422, got {(int)res.StatusCode} {text}");
        var body = JsonNode.Parse(text) as JsonObject;
        var coded = body is not null && ((body["code"] is JsonValue c && !string.IsNullOrEmpty((string?)c)) || (body["errors"] is JsonObject e && e.Count > 0));
        Assert.True(coded, $"{what}: the 422 carries a code or a field error: {text}");
    }

    private static string NewPassword() => "Nw" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)) + "y!";

    // ------------------------------------------------------------------ S17-1 operator enrolment ticket

    private async Task<long> OperatorScalarAsync(string sql, Guid op)
    {
        await using var conn = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(conn, sql, ("o", op));
    }

    private async Task<string> RecoverySnapshotAsync(Guid op)
    {
        await using var conn = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<string>(conn,
            "SELECT coalesce(string_agg(id::text || ':' || coalesce(voided_at::text, '-') || ':' || coalesce(used_at::text, '-'), ',' ORDER BY id), '') FROM platform.operator_recovery_code WHERE operator_id = @o",
            ("o", op)) ?? string.Empty;
    }

    private Task<long> FactorsAsync(Guid op) => OperatorScalarAsync("SELECT count(*) FROM platform.operator_mfa_factor WHERE operator_id = @o", op);

    private Task<long> VerifiedFactorsAsync(Guid op) =>
        OperatorScalarAsync("SELECT count(*) FROM platform.operator_mfa_factor WHERE operator_id = @o AND active AND verified_at IS NOT NULL", op);

    private Task<long> OperatorSessionsAsync(Guid op) => OperatorScalarAsync("SELECT count(*) FROM platform.operator_session WHERE operator_id = @o", op);

    /// <summary>A fresh bootstrap operator and the enrolment ticket of its first password step.</summary>
    private async Task<(Guid Op, string Ticket)> OperatorTicketAsync(string tag)
    {
        var key = Guid.NewGuid().ToString("N")[..8];
        var email = $"r17r4.{tag}.{key}@ops.test";
        var password = Ops.NewPassword();
        var op = await fx.CreateBootstrapAsync(email, $"QA R17 R4 {tag} {key}", password);
        var client = new ApiClient(fx.Api);
        var body = await R2.OkJsonAsync(await client.PostAsync("/api/v1/operator/auth/sign-in", new { email, password }));
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]); // setup: a new operator is sent to enrolment
        return (op, (string)body["ticket"]!);
    }

    private static async Task<(string EnrolmentId, byte[] Secret)> StartAsync(ApiClient client, string ticket)
    {
        var start = await R2.OkJsonAsync(await client.PostAsync("/api/v1/operator/auth/mfa/enrol/start", new { ticket }));
        return ((string)start["enrolmentId"]!, Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal)));
    }

    private static Task<HttpResponseMessage> ConfirmAsync(ApiClient client, string ticket, string enrolmentId, byte[] secret) =>
        client.PostAsync("/api/v1/operator/auth/mfa/enrol/confirm", new { ticket, enrolmentId, code = Totp.Code(secret, Totp.StepAt(DateTimeOffset.UtcNow)) });

    [Fact] // S17-1 (red first): after the operator enrolled, enrol/start with the same ticket is refused 422 and creates no factor; control: the first enrolment with that ticket succeeds
    public async Task S17_1_GivenEnrolledOperator_WhenEnrolStartReusesTicket_Then422AndNoFactorCreated()
    {
        var (op, ticket) = await OperatorTicketAsync("start");
        var browser = new ApiClient(fx.Api);
        var (enrolmentId, secret) = await StartAsync(browser, ticket);
        var confirm = await ConfirmAsync(browser, ticket, enrolmentId, secret);
        Assert.True(confirm.StatusCode == HttpStatusCode.OK, $"control: the first enrolment succeeds (got {(int)confirm.StatusCode} {await confirm.Content.ReadAsStringAsync()})");
        Assert.True(browser.HasCookie("ww_operator"), "control: enrol/confirm signs the operator in");
        Assert.Equal(1L, await VerifiedFactorsAsync(op));
        var factorsBefore = await FactorsAsync(op);
        var recoveryBefore = await RecoverySnapshotAsync(op);

        // the same ticket, replayed inside its lifetime from another browser
        var attacker = new ApiClient(fx.Api);
        var reuse = await attacker.PostAsync("/api/v1/operator/auth/mfa/enrol/start", new { ticket });
        await AssertCoded422Async(reuse, "enrol/start with a used enrolment ticket");
        Assert.False(attacker.HasCookie("ww_operator"));
        Assert.Equal(factorsBefore, await FactorsAsync(op));
        Assert.Equal(1L, await VerifiedFactorsAsync(op));
        Assert.Equal(recoveryBefore, await RecoverySnapshotAsync(op));
    }

    [Fact] // S17-1 (red first): two factors started before enrolment; after the first is confirmed, confirming the second with the same ticket is refused 422: it stays unverified, recovery codes and sessions unchanged
    public async Task S17_1_GivenEnrolledOperator_WhenEnrolConfirmReusesTicket_Then422AndNoFactorOrRecoveryCodeChanges()
    {
        var (op, ticket) = await OperatorTicketAsync("confirm");
        var browser = new ApiClient(fx.Api);
        var (idA, secretA) = await StartAsync(browser, ticket);
        var (idB, secretB) = await StartAsync(browser, ticket); // still before enrolment: allowed (the operator restarted the setup)
        Assert.NotEqual(idA, idB);

        var confirmA = await ConfirmAsync(browser, ticket, idA, secretA);
        Assert.True(confirmA.StatusCode == HttpStatusCode.OK, $"control: the first confirm succeeds (got {(int)confirmA.StatusCode} {await confirmA.Content.ReadAsStringAsync()})");
        Assert.Equal(1L, await VerifiedFactorsAsync(op));
        var recoveryBefore = await RecoverySnapshotAsync(op);
        Assert.NotEqual(string.Empty, recoveryBefore); // setup: the enrolment issued recovery codes
        var sessionsBefore = await OperatorSessionsAsync(op);

        var attacker = new ApiClient(fx.Api);
        var reuse = await ConfirmAsync(attacker, ticket, idB, secretB);
        await AssertCoded422Async(reuse, "enrol/confirm of a second factor with a used enrolment ticket");
        Assert.False(attacker.HasCookie("ww_operator"), "no operator session from a used ticket");
        Assert.Equal(1L, await VerifiedFactorsAsync(op));
        Assert.Equal(0L, await OperatorScalarAsync($"SELECT count(*) FROM platform.operator_mfa_factor WHERE operator_id = @o AND id = '{Guid.Parse(idB)}' AND verified_at IS NOT NULL", op));
        Assert.Equal(recoveryBefore, await RecoverySnapshotAsync(op)); // no new batch, none voided
        Assert.Equal(sessionsBefore, await OperatorSessionsAsync(op));
    }

    // ------------------------------------------------------------------ S17-8 own password change

    private static readonly string[] ExpectedRoutes = ["/api/v1/account/password", "/api/v1/auth/badge/check", "/api/v1/auth/badge/sign-in"];

    private Task<long> CredentialAsync(Guid org, Guid user, string column) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, $"SELECT {column} FROM app.credential WHERE user_id = @u", ("u", user)));

    private Task<string> VerifierAsync(Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT password_verifier || '|' || password_set_at::text FROM app.credential WHERE user_id = @u", ("u", user)));

    private Task<long> SignInFailedAsync(Guid org, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.sign_in_failed' AND entity_id = @e", ("e", user));

    [Fact] // S17-8 (red first): a wrong current password on POST /account/password counts as a sign-in failure (counter + audit); at the threshold the right password is refused and nothing changes; after the lock ends it works (control)
    public async Task S17_8_GivenWrongCurrentPasswords_WhenThresholdReached_ThenCountedAuditedAndChangeRefusedUntilLockEnds()
    {
        var key = Guid.NewGuid().ToString("N")[..8];
        var org = await fx.SeedOrgAsync($"qa-r17r4pw-{key}", $"QA R17 R4 password {key}");
        var me = await fx.SessionAsync(org.Code, org.TechEmail);
        var user = org.TechId;
        var threshold = (int)await fx.CountAsync(org.OrgId, "SELECT lockout_threshold::bigint FROM app.tenant_configuration");
        Assert.True(threshold is >= 2 and <= 20, $"setup: a usable lockout threshold ({threshold})");
        Assert.Equal(0L, await CredentialAsync(org.OrgId, user, "failed_attempts"));
        var auditBefore = await SignInFailedAsync(org.OrgId, user);
        var verifierBefore = await VerifierAsync(org.OrgId, user);

        // one wrong current password: refused (422) AND counted
        var first = await me.PostAsync("/api/v1/account/password", new { currentPassword = "Wrong" + key + "x!", newPassword = NewPassword() });
        Assert.True(first.StatusCode == HttpStatusCode.UnprocessableEntity, $"a wrong current password is refused 422 (got {(int)first.StatusCode})");
        Assert.Equal(1L, await CredentialAsync(org.OrgId, user, "failed_attempts"));
        Assert.Equal(auditBefore + 1, await SignInFailedAsync(org.OrgId, user));

        for (var i = 1; i < threshold; i++)
        {
            var res = await me.PostAsync("/api/v1/account/password", new { currentPassword = $"Wrong{key}{i}x!", newPassword = NewPassword() });
            Assert.False(res.IsSuccessStatusCode, $"wrong current password {i + 1} is refused");
        }

        Assert.Equal((long)threshold, await CredentialAsync(org.OrgId, user, "failed_attempts"));
        Assert.Equal(auditBefore + threshold, await SignInFailedAsync(org.OrgId, user));
        Assert.Equal(1L, await fx.CountAsync(org.OrgId, "SELECT count(*) FROM app.credential WHERE user_id = @u AND locked_until IS NOT NULL", ("u", user)));

        // locked: even the right current password does not change it
        var locked = await me.PostAsync("/api/v1/account/password", new { currentPassword = fx.Password, newPassword = NewPassword() });
        Assert.False(locked.IsSuccessStatusCode, $"while locked the change is refused even with the right password (got {(int)locked.StatusCode})");
        Assert.Equal(verifierBefore, await VerifierAsync(org.OrgId, user));

        // control: the lock has ended -> the right password changes it
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.credential SET locked_until = '2000-01-01T00:00:00Z' WHERE org_id = @o AND user_id = @u", ("o", org.OrgId), ("u", user));
        var after = await me.PostAsync("/api/v1/account/password", new { currentPassword = fx.Password, newPassword = NewPassword() });
        Assert.True(after.StatusCode == HttpStatusCode.NoContent, $"after the lock ended the right password changes it (got {(int)after.StatusCode} {await after.Content.ReadAsStringAsync()})");
        Assert.NotEqual(verifierBefore, await VerifierAsync(org.OrgId, user));
    }

    [Fact] // S17-8 / S17-10 (red first): POST /account/password and POST /auth/badge/check|sign-in are credential routes and their endpoints carry the "credentials" policy; controls: sign-in is one, GET /account/sessions is not
    public void S17_8_S17_10_GivenPasswordChangeAndBadgeRoutes_WhenClassified_ThenCredentialRoutesAndEndpointsLimited()
    {
        Assert.True(RequestLimits.IsCredentialRoute("POST", "/api/v1/auth/sign-in"), "control: sign-in is a credential route");
        Assert.False(RequestLimits.IsCredentialRoute("GET", "/api/v1/account/sessions"), "control: GET /account/sessions is not");
        var endpoints = fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var problems = new List<string>();
        foreach (var route in ExpectedRoutes)
        {
            if (!RequestLimits.IsCredentialRoute("POST", route)) problems.Add($"IsCredentialRoute(POST {route}) is false");
            var e = endpoints.SingleOrDefault(x => x.RoutePattern.RawText == route && (x.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("POST") ?? false));
            if (e is null) { problems.Add($"POST {route} not mapped"); continue; }
            var policy = e.Metadata.GetOrderedMetadata<EnableRateLimitingAttribute>().LastOrDefault()?.PolicyName;
            if (policy != RequestLimits.CredentialsPolicy || e.Metadata.GetMetadata<DisableRateLimitingAttribute>() is not null) problems.Add($"POST {route} carries policy '{policy ?? "(none)"}'");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    // ------------------------------------------------------------------ S17-10 badge limiter

    private sealed class ClientAddressStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(ClientAddressHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    [Fact] // S17-10 (red first): unrecognised badges from one address with a NEW DeviceId each time: after the lockout threshold, a fresh DeviceId from that address is 429 rate_limited; control: another address is not limited
    public async Task S17_10_GivenRotatingDeviceIdsFromOneAddress_WhenThresholdReached_ThenFreshDeviceIdIsRateLimitedAndOtherAddressIsNot()
    {
        _ = fx.Api;
        // its own host: its own singleton BadgeAttemptLimiter (no state shared with other tests); client addresses from a test header
        await using var host = fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, ClientAddressStartupFilter>()));
        var key = Guid.NewGuid().ToString("N")[..8];
        var org = await fx.SeedOrgAsync($"qa-r17r4bd-{key}", $"QA R17 R4 badge {key}");
        var threshold = (int)await fx.CountAsync(org.OrgId, "SELECT lockout_threshold::bigint FROM app.tenant_configuration");
        var addressA = "203.0.113." + Random.Shared.Next(10, 250);
        var addressB = "198.51.100." + Random.Shared.Next(10, 250);

        async Task<HttpResponseMessage> CheckAsync(string address, string device)
        {
            var c = new ApiClient(host);
            c.Headers[ClientAddressHeader] = address;
            return await c.PostAsync("/api/v1/auth/badge/check", new { organization = org.Code, code = BadgeCodes.New(), deviceId = device });
        }

        // Run 17 Gate 4 round 2 (OR-1 ruling, DISCLOSED EDIT by QA): the per-address bucket now has its own threshold of 5 x the device threshold
        // (a NAT site is not blocked after 5 mis-scans), so the rotation runs to 5 x threshold (was: threshold). The assertions are unchanged.
        var addressThreshold = 5 * threshold;
        var statuses = new List<int>();
        for (var i = 0; i < addressThreshold; i++) statuses.Add((int)(await CheckAsync(addressA, $"qa-rotating-{key}-{i}")).StatusCode);
        Assert.True(statuses.All(s => s == 401), "setup: each unrecognised badge is answered 401 until the address threshold: " + string.Join(",", statuses));

        var fresh = await CheckAsync(addressA, $"qa-rotating-{key}-fresh");
        var body = await JsonAsync(fresh);
        Assert.True(fresh.StatusCode == HttpStatusCode.TooManyRequests && (string?)body["status"] == "rate_limited",
            $"a fresh DeviceId from the same address does not reset the limit (got {(int)fresh.StatusCode} {body.ToJsonString()})");

        var other = await CheckAsync(addressB, $"qa-other-{key}");
        Assert.True(other.StatusCode == HttpStatusCode.Unauthorized, $"control: another address is not limited (got {(int)other.StatusCode})");
    }

    [Fact] // S17-10 (red first): a limiter key whose failures all aged out of the window is removed (the dictionary does not grow without bound); control: a key inside the window stays blocked
    public void S17_10_GivenKeyWhoseFailuresAgedOut_WhenChecked_ThenKeyRemovedFromLimiter()
    {
        var limiter = new BadgeAttemptLimiter();
        var org = Guid.NewGuid();
        var source = IPAddress.Parse("203.0.113.7");
        var window = TimeSpan.FromMinutes(15);
        var t0 = new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
        var aged = BadgeAttemptLimiter.Key(org, "qa-aged", source);
        limiter.Fail(aged, t0);
        Assert.Equal(1, Entries(limiter)); // setup: one key held

        Assert.False(limiter.Blocked(aged, t0 + window + TimeSpan.FromSeconds(1), window, 1)); // its only failure is outside the window
        Assert.True(Entries(limiter) == 0, $"the aged-out key is removed (entries held: {Entries(limiter)})");

        // control: a key inside its window is kept and blocks at max
        var live = BadgeAttemptLimiter.Key(org, "qa-live", IPAddress.Parse("203.0.113.8"));
        limiter.Fail(live, t0);
        Assert.True(limiter.Blocked(live, t0 + TimeSpan.FromMinutes(1), window, 1));
        Assert.Equal(1, Entries(limiter));
    }

    /// <summary>
    /// The number of keys the limiter holds: the summed Count of its instance collection fields (reflection; the limiter exposes no count).
    /// If the fix replaces the store, any collection field (dictionary, cache) is still counted.
    /// </summary>
    private static int Entries(BadgeAttemptLimiter limiter)
    {
        var fields = typeof(BadgeAttemptLimiter).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Select(f => f.GetValue(limiter)).OfType<ICollection>().ToList();
        Assert.True(fields.Count > 0, "BadgeAttemptLimiter holds its keys in a collection field");
        return fields.Sum(c => c.Count);
    }
}
