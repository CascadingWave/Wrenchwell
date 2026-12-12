// K8-124 (disclosed): DELETE route replaced by POST .../retire|unregister (PLT-23 AC2) (P2 is POST .../unregister).
using System.Collections;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a QA helpers (server side of device security and push: PLT-27-R8, WOM-33-R8, MR8-20, MOB-20, MOB-23, MOB-22,
/// PLT-53-R8, PLT-19-R8, MR8-21 server routes; register K8-43..K8-54). Written RED FIRST: every new route is reached by URL
/// and every new type BY NAME (reflection / DI lookup), so this project compiles before R4a exists. Every contract the
/// Developer must build is encoded ONCE here; the Developer rules on any name difference and updates THIS file only.
///
/// ROUTE AND BODY CONTRACT (all under /api/v1; QA assumptions P1..P12):
/// P1. POST /mobile/push/registrations (SignedIn, MobileBearerOnly) {deviceId, provider: fake|expo|fcm_apns|cw_relay,
///     token, platform: ios|android|web} answers 200 {id}. deviceId must be the bearer's own device, else 404 (MR8-20-AC1).
///     A second registration for the same device + provider invalidates the live one (one live row, history kept).
///     Missing token / unknown provider = 422; a cookie session = 401. Audit mobile.push.registered.
/// P2. POST /mobile/push/registrations/{id}/unregister (SignedIn, MobileBearerOnly) answers 2xx; sets invalid_at; audit
///     (K8-124: was DELETE /mobile/push/registrations/{id}, PLT-23 AC2)
///     mobile.push.unregistered. Another user's or organization's registration id = 404.
/// P3. GET /devices/push-settings (devices.administer) answers {provider, payloadMode, enabled, credential: "Set"|null,
///     hostedExceptionAcknowledgedAt, hostedExceptionAcknowledgedBy, quietHoursRespected, badgeCountEnabled, pending}.
///     The credential value is NEVER returned.
///     PUT /devices/push-settings (devices.administer) {provider, payloadMode: minimal|wo_number, enabled, credential?,
///     hostedExceptionAcknowledged?} answers 200 {status: "pending_approval" | "applied", proposalId}. Enabling, or a provider or
///     payload-mode change, is a PROPOSAL (M203 push_provider_setting version with approved_at null).
///     POST /devices/push-settings/{proposalId}/approve {} (devices.administer) by a DIFFERENT administrator applies it;
///     the proposer approving = refused (403/409/422); another organization's proposal id = 404. Audit
///     mobile.push.settings_changed naming both people. cw_relay without hostedExceptionAcknowledged=true = 422.
/// P4. GET /devices/settings (devices.administer) answers the effective, CLAMPED values {horizonDays, storageLimitMb,
///     offlineSignInHours, autoLockSeconds, pinFailures, workstationIdleMinutes, finalSyncWindowSeconds,
///     uploadQuotaMbPerDay, refreshIdleDays, refreshAbsoluteDays, accessMinutes}. PUT /devices/settings (devices.administer)
///     with any subset of those names writes a mobile.* RULE DRAFT (K8-49) and answers 200 {status, versionId}; the draft is
///     approved through the EXISTING POST /rules/versions/{versionId}/approve by a different person (DS3). A value outside
///     its bound answers 422 and the problem text states the bound (PLT-19-R8-AC3).
/// P5. POST /devices/{id}/wipe (devices.administer) {finalSync: bool, reason} answers 200 {status: "wipe_requested"};
///     reason required (422). POST /devices/{id}/cancel-wipe (devices.administer) {reason?} answers 200 {status: "active"};
///     cancelling a device that is not wipe_requested = 409.
/// P6. GET /mobile/devices/{id}/status, headers X-Device-Id + X-Device-Secret (device secret ONLY, R8-40/DS2; Public marker,
///     version-gate exempt by the existing "/status" suffix rule in MobilePipeline.cs) answers 200
///     {status: ok|wipe_requested|revoked|wipe_acknowledged, finalSync, finalSyncWindowSeconds}; works for a REVOKED
///     device; a wrong, missing or retired secret = 401 (or 404 for an unknown device id).
/// P7. POST /mobile/devices/{id}/status (same device-secret auth, same exemption) {state: wipe_acknowledged|wiped,
///     unsyncedCount} - the app's acknowledgement. wipe_acknowledged audits mobile.device.wipe_acknowledged; wiped audits
///     mobile.device.wipe_confirmed and RETIRES the secret (secret_hash null, DS7).
/// P8. POST /mobile/auth/badge (Public, throttled) {organization, code, pin, device: MobileDeviceInfo} answers 200
///     {status: "signed_in", tokens: {accessToken, accessExpiresAt, refreshToken, refreshExpiresAt, deviceId, ...}} (the
///     MobileAuthResult shape); any refusal (no PIN, wrong PIN, unknown badge, ineligible user, blocked address) answers
///     401 with the web badge's generic detail; a locked badge answers 423 or 401, never tokens.
/// P9'. (K8-57, replaces P9) PUT /devices/{id}/mode {mode: personal|workstation} (devices.administer) -> 2xx, audited
///     mobile.device.updated with the old and new mode; another value = 422; another organization = 404; a technician bearer = 403.
///     The app's PUT /mobile/devices/{id} never changes mode (a "mode" field is ignored); a Mode in POST /mobile/devices is ignored.
///     "Wipe now" (P5 finalSync=false) audits mobile.device.wipe_requested with finalSync false, the unsynced count and the reason;
///     mobile.device.wipe_confirmed is written ONLY on the device's P7 "wiped" report.
/// P10. Push dispatch: a type named PushDispatchJob (Notifications module), resolvable from a unit-of-work scope, with
///     RunAsync(CancellationToken) (or RunAsync()); the Worker's notification step (NotificationJobs.RunAsync) calls it.
/// P11. FakePushProvider is the registered IPushProvider (singleton) and exposes the messages it accepted as a public
///     property named Sent (or Messages): each message serializes with a "payload" (or "data") object. The fake decides its
///     answer by the token prefix: "invalid-" = InvalidToken, "retry-" = RetryLater, "reject-" = Rejected, anything else =
///     Accepted. Payload (PLT-27-R8-AC2): keys exactly text, notificationId, type (+ number in payload_mode wo_number).
/// P12. The purge is SELECT app.purge_push_registrations(days) as ww_app in the caller's tenant transaction (M203).
/// </summary>
public static class R8Push
{
    public const string Registrations = "/api/v1/mobile/push/registrations";
    public const string PushSettings = "/api/v1/devices/push-settings";
    public const string DeviceSettings = "/api/v1/devices/settings";
    public const string MobileBadge = "/api/v1/mobile/auth/badge";
    public const string GenericLine = "You have a new notification";
    public const string WebBadgeRefusal = "We could not sign you in with that badge.";
    public const string PushNoteUnavailable = "Push notifications are not available in this version.";

    /// <summary>Payload keys of PLT-27-R8-AC2 (the PH-6 spelling {v, id, t, title, body} differs - spec-accuracy finding).</summary>
    public static readonly string[] MinimalKeys = ["notificationId", "text", "type"];

    /// <summary>M203 names (DB Engineer, in parallel). Change here only.</summary>
    public static class Db
    {
        public const string Registration = "app.push_registration";
        public const string Setting = "app.push_provider_setting";
        public const string TokenColumn = "token_enc";
        public const string InvalidColumn = "invalid_at";
        public const string CredentialColumn = "credential_enc";
        public const string Purge = "app.purge_push_registrations";
    }

    public static string ApproveUrl(string proposalId) => $"{PushSettings}/{proposalId}/approve";

    public static string StatusUrl(Guid deviceId) => $"/api/v1/mobile/devices/{deviceId}/status";

    // ------------------------------------------------------------------------------------------- push settings

    /// <summary>P3: Ada proposes, Bea approves. Returns the PUT answer.</summary>
    public static async Task<JsonObject> EnablePushAsync(TestDatabase fx, ApprovalOrg o, string payloadMode = "minimal")
    {
        var admin = await fx.AdminAsync(o);
        var res = await admin.PutAsync(PushSettings, new { provider = "fake", payloadMode, enabled = true, credential = (string?)null, hostedExceptionAcknowledged = false });
        var body = await R2.OkJsonAsync(res);
        var proposal = ProposalId(body);
        Assert.False(string.IsNullOrEmpty(proposal), "the enabling change is a proposal awaiting a second administrator");
        var approver = await fx.Admin2Async(o);
        var ok = await approver.PostAsync(ApproveUrl(proposal!), new { });
        Assert.True((int)ok.StatusCode < 300, $"second administrator approves ({(int)ok.StatusCode}: {await ok.Content.ReadAsStringAsync()})");
        return body;
    }

    public static string? ProposalId(JsonObject body) => (string?)body["proposalId"] ?? (string?)body["id"];

    // ------------------------------------------------------------------------------------------- registrations

    /// <summary>P1: registers a token for the bearer's own device; returns the registration id.</summary>
    public static async Task<Guid> RegisterAsync(TestDatabase fx, R8.MobileSession s, string token, string provider = "fake")
    {
        var res = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, Registrations,
            new { deviceId = s.DeviceId, provider, token, platform = R8.Platform }, operationId: Guid.CreateVersion7().ToString());
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"push registration answers 200 (got {(int)res.StatusCode}: {text})");
        return Guid.Parse((string)JsonNode.Parse(text)!["id"]!);
    }

    public static string Token(string prefix = "qa") => $"{prefix}-{Guid.NewGuid():N}{Guid.NewGuid():N}";

    /// <summary>A push-ready person: enrolled, signed in on a device, with a live fake registration.</summary>
    public static async Task<(R8.MobileUser U, R8.MobileSession S, string Token)> PushUserAsync(TestDatabase fx, ApprovalOrg o, string key, string tokenPrefix = "qa")
    {
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, key);
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var token = Token(tokenPrefix);
        await RegisterAsync(fx, s, token);
        return (u, s, token);
    }

    // ------------------------------------------------------------------------------------------- notify + dispatch

    /// <summary>The work-order assignment data of PLT-27-R8-AC2 (WO-2026-001482 "Boiler 3 gas leak" at Plant 4).</summary>
    public static Dictionary<string, string> Ac2Data(string number = "WO-2026-001482") => new()
    {
        ["change"] = "Assigned to you", ["number"] = number, ["title"] = "Boiler 3 gas leak", ["site"] = "Plant 4", ["priority"] = "Emergency",
        ["asset"] = "Boiler 3", ["person"] = "Ada Admin", ["customer"] = "Northwind Utilities", ["link"] = "/work-orders/qa",
    };

    /// <summary>The identifying texts that must never appear in a push message (D17).</summary>
    public static readonly string[] Forbidden = ["Boiler 3", "gas leak", "Plant 4", "Ada Admin", "Northwind", "Assigned to you"];

    public static async Task<Guid> NotifyAsync(TestDatabase fx, Guid org, string type, Guid recipient, Dictionary<string, string>? data = null)
    {
        var r = await fx.NotifyAsync(org, type, [recipient], data ?? Ac2Data(), "work_order", Guid.CreateVersion7());
        Assert.NotEmpty(r.Recipients);
        return r.Recipients[0].NotificationId;
    }

    /// <summary>P10: one PushDispatchJob run for the organization inside a unit of work (what the Worker does each cycle).</summary>
    public static Task RunPushJobAsync(TestDatabase fx, Guid org) =>
        fx.RunAsync(org, async sp =>
        {
            var type = FindType("PushDispatchJob");
            Assert.True(type is not null, "a PushDispatchJob type exists (PLT-27-R8, K8-46)");
            var job = sp.GetService(type!) ?? ActivatorUtilities.CreateInstance(sp, type!);
            var run = type!.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.Name == "RunAsync")
                .OrderBy(m => m.GetParameters().Length).FirstOrDefault();
            Assert.True(run is not null, "PushDispatchJob.RunAsync exists");
            var args = run!.GetParameters().Select(p => p.ParameterType == typeof(CancellationToken) ? (object?)CancellationToken.None : null).ToArray();
            var task = run.Invoke(job, args) as Task;
            Assert.NotNull(task);
            await task!;
            return true;
        });

    /// <summary>P11: every message the fake provider has accepted so far (serialized).</summary>
    public static List<JsonObject> Sent(IServiceProvider services)
    {
        var fakeType = FindType("FakePushProvider");
        Assert.True(fakeType is not null, "FakePushProvider exists (PLT-27-R8, K8-53)");
        var fake = services.GetService(fakeType!);
        if (fake is null && FindType("IPushProvider") is { } seam) fake = services.GetService(seam);
        Assert.True(fake is not null && fake.GetType() == fakeType, "the registered IPushProvider is the FakePushProvider");
        var prop = fakeType!.GetProperty("Sent") ?? fakeType.GetProperty("Messages");
        Assert.True(prop is not null, "FakePushProvider exposes Sent (or Messages)");
        var list = new List<JsonObject>();
        lock (fake!)
        {
            foreach (var m in ((IEnumerable)prop!.GetValue(fake)!).Cast<object>().ToList())
            {
                list.Add((JsonNode.Parse(JsonSerializer.Serialize(m, m.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web))) as JsonObject)!);
            }
        }

        return list;
    }

    public static List<JsonObject> SentFor(TestDatabase fx, Guid notificationId) =>
        Sent(fx.Services).Where(m => m.ToJsonString() is var t
            && (t.Contains(notificationId.ToString(), StringComparison.OrdinalIgnoreCase) || t.Contains(notificationId.ToString("N"), StringComparison.OrdinalIgnoreCase))).ToList();

    public static JsonObject Payload(JsonObject message)
    {
        var p = message.FirstOrDefault(kv => kv.Key.Equals("payload", StringComparison.OrdinalIgnoreCase) || kv.Key.Equals("data", StringComparison.OrdinalIgnoreCase)).Value as JsonObject;
        Assert.True(p is not null, $"the push message carries a payload object: {message.ToJsonString()}");
        return p!;
    }

    // ------------------------------------------------------------------------------------------- database probes

    public static Task<List<string>> PushRowsAsync(TestDatabase fx, Guid org, Guid notificationId) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT status, coalesce(to_char(next_attempt_at, 'YYYY-MM-DD\"T\"HH24:MI:SS'), ''), attempts FROM app.outbox_message WHERE notification_id = @n AND channel = 'push'",
            ("n", notificationId)));

    public static Task<List<string>> LogRowsAsync(TestDatabase fx, Guid org, Guid notificationId) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT outcome || '|' || channel FROM app.delivery_log_entry WHERE notification_id = @n ORDER BY attempted_at", ("n", notificationId)));

    public static Task<List<string>> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) =>
        fx.AsAppAsync(org, c => entity is { } e
            ? Sql.RowsAsync(c, "SELECT to_jsonb(a)::text FROM audit.audit_event a WHERE action = @a AND entity_id = @e ORDER BY seq", ("a", action), ("e", e))
            : Sql.RowsAsync(c, "SELECT to_jsonb(a)::text FROM audit.audit_event a WHERE action = @a ORDER BY seq", ("a", action)));

    public static Task MakePushDueAsync(TestDatabase fx, Guid org) =>
        fx.SuperExecAsync("UPDATE app.outbox_message SET next_attempt_at = now() - interval '1 second', row_version = row_version + 1 WHERE org_id = @o AND channel = 'push' AND status IN ('pending','retrying')", ("o", org));

    // ------------------------------------------------------------------------------------------- device secret routes

    public static async Task<HttpResponseMessage> StatusPollAsync(TestDatabase fx, Guid deviceId, string? secret)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, StatusUrl(deviceId));
        req.Headers.TryAddWithoutValidation("X-Device-Id", deviceId.ToString());
        if (secret is not null) req.Headers.TryAddWithoutValidation("X-Device-Secret", secret);
        return await R8.Raw(fx).SendAsync(req);
    }

    public static async Task<HttpResponseMessage> StatusReportAsync(TestDatabase fx, Guid deviceId, string? secret, string state, int unsyncedCount)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, StatusUrl(deviceId));
        req.Headers.TryAddWithoutValidation("X-Device-Id", deviceId.ToString());
        if (secret is not null) req.Headers.TryAddWithoutValidation("X-Device-Secret", secret);
        req.Content = JsonContent.Create(new { state, unsyncedCount });
        return await R8.Raw(fx).SendAsync(req);
    }

    // ------------------------------------------------------------------------------------------- badge on the device

    public static Task<HttpResponseMessage> MobileBadgeAsync(HttpClient http, string orgCode, string code, string? pin, Guid? installId = null) =>
        http.PostAsJsonAsync(MobileBadge, new { organization = orgCode, code, pin, device = R8.Install(installId ?? Guid.CreateVersion7(), "workstation") });

    /// <summary>A mobile token sign-in through a given client (the R6 host carries a simulated client address).
    /// Answers the refusing response (and null tokens) when the password step or the MFA step does not sign in.</summary>
    public static async Task<(HttpResponseMessage Res, JsonObject? Tokens)> MobileSignInOnAsync(TestDatabase fx, HttpClient http, string orgCode, R8.MobileUser u, Guid installId)
    {
        var res = await http.PostAsJsonAsync("/api/v1/mobile/auth/sign-in", new { organization = orgCode, email = u.Email, password = fx.Password, device = R8.Install(installId) });
        if (res.StatusCode != HttpStatusCode.OK) return (res, null);
        var body = await R8.JsonAsync(res);
        if ((string?)body["status"] != "mfa_required") return (res, null);
        var code = await R8.FreshTotpAsync(fx, u); // Run 9 Gate 4 K771 (disclosed): the helper shifts the used step instead of sleeping
        var mfa = await http.PostAsJsonAsync("/api/v1/mobile/auth/mfa/verify", new { ticket = (string)body["ticket"]!, code, device = R8.Install(installId) });
        if (mfa.StatusCode != HttpStatusCode.OK) return (mfa, null);
        var verified = await R8.JsonAsync(mfa);
        return (mfa, (string?)verified["status"] == "signed_in" ? verified["tokens"] as JsonObject : null);
    }

    public static HttpClient HostClient(WebApplicationFactory<Program> host, string? ip = null)
    {
        var http = host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        if (ip is not null) http.DefaultRequestHeaders.Add(R6.RemoteIpHeader, ip);
        return http;
    }

    // ------------------------------------------------------------------------------------------- reflection

    private static readonly string[] Assemblies =
    [
        "Wrenchwell.Modules.Notifications", "Wrenchwell.Modules.Notifications.Contracts", "Wrenchwell.Hosting", "Wrenchwell.Modules.Mobile",
        "Wrenchwell.Modules.Mobile.Contracts", "Wrenchwell.Modules.Identity", "Wrenchwell.Api",
    ];

    public static Type? FindType(string name)
    {
        _ = typeof(Wrenchwell.Modules.Notifications.Notifier);
        foreach (var asm in Assemblies)
        {
            Type[] types;
            try
            {
                types = Assembly.Load(asm).GetTypes();
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.Where(t => t is not null).Cast<Type>()];
            }

            var hit = types.FirstOrDefault(t => t.Name == name);
            if (hit is not null) return hit;
        }

        return null;
    }
}
