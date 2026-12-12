using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Platform;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>A signed-in operator console client and the authenticator secret it enrolled (codes for later steps).</summary>
public sealed record OperatorSession(ApiClient Client, Guid OperatorId, string Email, string Password, byte[] Secret);

/// <summary>
/// Round R3 operator helpers: bootstrap operators through the same code as the Tools create-operator command (as
/// ww_operator), sign them in through the real /api/v1/operator flow (password, then TOTP enrolment), cache the session
/// per operator (a TOTP code is accepted once per time step), and read the platform action log as ww_operator.
/// Operator passwords are random per run and held in memory only.
/// </summary>
public static class Ops
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, OperatorSession> Sessions = [];

    public static string NewPassword() => "Op" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)) + "x!";

    /// <summary>Creates a bootstrap console administrator (created by the system actor, like Tools create-operator).</summary>
    public static async Task<Guid> CreateBootstrapAsync(this TestDatabase fx, string email, string name, string password)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        return await OperatorAccountService.CreateBootstrapAsync(db, new SystemClock(), email, name, password, 12);
    }

    /// <summary>The suite's main console administrator, created once and signed in once.</summary>
    public static Task<OperatorSession> AdminAsync(this TestDatabase fx) => fx.OperatorAsync("olga.operator@ops.test", "Olga Operator");

    public static async Task<OperatorSession> OperatorAsync(this TestDatabase fx, string email, string name)
    {
        await Gate.WaitAsync();
        try
        {
            if (Sessions.TryGetValue(email, out var s))
            {
                // K8-132: the probe's 401 goes through the client's Reviver (guarded, in place); the same object is handed back
                await s.Client.GetAsync("/api/v1/operator/auth/me");
                return s;
            }
            var password = NewPassword();
            var id = await fx.CreateBootstrapAsync(email, name, password);
            s = await SignInWithEnrolmentAsync(fx.Api, email, password, id);
            var session = s;
            var reviveGate = new SemaphoreSlim(1, 1);
            s.Client.Reviver = (client, idleFor) => ReviveOperatorAsync(fx, session, client, reviveGate, idleFor);
            Sessions[email] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Run 8 K8-124/K8-132 (disclosed harness edit): a cached operator cookie left unused past the operator idle window is
    /// ended timed_out by the API; only that case signs in again, IN PLACE (every holder of the client sees the new cookie).
    /// Any other ending (deactivation, a test's sign-out) is not revived. verify_57b6692 F1: an operator session ended
    /// "timed_out" before its own recorded expiry fails loudly (K8-133: no window floor - short idle rules are configured on purpose) - an early timeout is a
    /// product defect the fixture must never hide.
    /// </summary>
    private static async Task<bool> ReviveOperatorAsync(TestDatabase fx, OperatorSession s, ApiClient client, SemaphoreSlim gate, TimeSpan idleFor)
    {
        await gate.WaitAsync();
        try
        {
            await using (var conn = await fx.OpenAsync(DbRole.Super))
            {
                var latest = await Sql.RowsAsync(conn,
                    "SELECT coalesce(ended_reason, 'live') || '|' || (ended_at IS NOT NULL AND ended_at < least(idle_expires_at, absolute_expires_at))::text"
                    + " || '|' || extract(epoch FROM idle_expires_at - last_activity_at)::bigint::text FROM platform.operator_session WHERE operator_id = @o ORDER BY created_at DESC LIMIT 1",
                    ("o", s.OperatorId));
                var parts = latest.Count > 0 ? latest[0].Split('|') : ["none", "false", "0"];
                if (parts[0] != "timed_out") return false;
                if (parts[1] == "true")
                    throw new Xunit.Sdk.XunitException("operator session timed out EARLY (ended before its own recorded expiry) - product defect, not a fixture lapse");
                // K8-133: an organic lapse only - this client really sent nothing for the session's own idle window (30 s slack)
                if (idleFor.TotalSeconds < long.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) - 30) return false;
            }

            client.AdoptSessionFrom(await SignInAgainAsync(fx.Api, s));
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Operator sign-in: password -> mfa_enrolment_required + ticket -> enrol/start -> TOTP -> enrol/confirm (sets the operator cookie).</summary>
    public static async Task<OperatorSession> SignInWithEnrolmentAsync(WebApplicationFactory<Program> api, string email, string password, Guid operatorId)
    {
        var client = new ApiClient(api);
        var res = await client.PostAsync("/api/v1/operator/auth/sign-in", new { email, password });
        var body = await R2.OkJsonAsync(res);
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
        Assert.False(client.HasCookie("ww_operator"), "no operator session before the second factor");
        var ticket = (string)body["ticket"]!;
        var start = await R2.OkJsonAsync(await client.PostAsync("/api/v1/operator/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var code = Totp.Code(secret, Totp.StepAt(DateTimeOffset.UtcNow));
        var confirm = await R2.OkJsonAsync(await client.PostAsync("/api/v1/operator/auth/mfa/enrol/confirm", new { ticket, enrolmentId = (string)start["enrolmentId"]!, code }));
        Assert.True((bool)confirm["signedIn"]!);
        Assert.True(client.HasCookie("ww_operator"), "enrol/confirm must set the operator cookie");
        return new OperatorSession(client, operatorId, email, password, secret);
    }

    /// <summary>A second sign-in with the enrolled factor; waits for the next time step when the current one was used.</summary>
    public static async Task<ApiClient> SignInAgainAsync(WebApplicationFactory<Program> api, OperatorSession s)
    {
        var client = new ApiClient(api);
        var body = await R2.OkJsonAsync(await client.PostAsync("/api/v1/operator/auth/sign-in", new { email = s.Email, password = s.Password }));
        Assert.Equal("mfa_required", (string?)body["status"]);
        var step = Totp.StepAt(DateTimeOffset.UtcNow);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var res = await client.PostAsync("/api/v1/operator/auth/mfa/verify", new { ticket = (string)body["ticket"]!, code = Totp.Code(s.Secret, step + attempt) });
            if (res.StatusCode == HttpStatusCode.OK && client.HasCookie("ww_operator")) return client;
            var next = DateTimeOffset.FromUnixTimeSeconds((step + attempt + 1) * Totp.StepSeconds) - DateTimeOffset.UtcNow;
            if (next > TimeSpan.Zero) await Task.Delay(next + TimeSpan.FromMilliseconds(200));
        }

        throw new Xunit.Sdk.XunitException("operator second sign-in failed");
    }

    public static async Task<List<string>> ActionLogAsync(this TestDatabase fx, string action, Guid? orgId = null)
    {
        await using var conn = await fx.OpenAsync(DbRole.Operator);
        return orgId is { } o
            ? await Sql.RowsAsync(conn, "SELECT operator_id, coalesce(detail::text, '') FROM platform.operator_action_log WHERE action = @a AND target_org_id = @o ORDER BY occurred_at", ("a", action), ("o", o))
            : await Sql.RowsAsync(conn, "SELECT operator_id, coalesce(detail::text, '') FROM platform.operator_action_log WHERE action = @a ORDER BY occurred_at", ("a", action));
    }

    public static async Task<List<string>> LifecycleAsync(this TestDatabase fx, Guid orgId)
    {
        await using var conn = await fx.OpenAsync(DbRole.Operator);
        return await Sql.RowsAsync(conn, "SELECT event_kind, coalesce(reason, ''), coalesce(export_manifest_id::text, ''), coalesce(purge_record_id::text, '') FROM platform.tenant_lifecycle_event WHERE org_id = @o ORDER BY occurred_at", ("o", orgId));
    }

    /// <summary>A template created through the console API (Core pack on, all baseline roles). Returns its id.</summary>
    public static async Task<Guid> TemplateAsync(OperatorSession op, string name)
    {
        var res = await op.Client.PostAsync("/api/v1/operator/templates", new
        {
            name,
            defaultConfig = """{"licensee_display_name": "QA Licensee", "diagnostics_opt_in": false}""",
            defaultPackSwitches = """{"core": "on"}""",
            defaultRoles = """["Administrator", "Technician"]""",
            firstAdminInvitation = """{"subject": "Welcome", "message": "Your organization is ready."}""",
        });
        return Guid.Parse((string)(await R2.OkJsonAsync(res))["id"]!);
    }

    /// <summary>Provisions an organization through the console API; returns the response body.</summary>
    public static async Task<JsonObject> ProvisionAsync(OperatorSession op, Guid templateId, string code, string name, string firstAdminEmail) =>
        await R2.OkJsonAsync(await op.Client.PostAsync("/api/v1/operator/tenants", new
        {
            templateId, name, code, defaultTimeZone = "America/Chicago", firstAdminEmail,
        }));

    public static async Task<int> RowVersionAsync(OperatorSession op, Guid orgId) =>
        (int)(await R2.OkJsonAsync(await op.Client.GetAsync($"/api/v1/operator/tenants/{orgId}")))["rowVersion"]!;
}
