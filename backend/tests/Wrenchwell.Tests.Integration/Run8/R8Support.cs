// K8-124 (disclosed): DELETE route replaced by POST .../retire|unregister (PLT-23 AC2) (A15 retire is POST .../offline-mark/retire).
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R1a helpers (mobile token auth, device registry, version gate; MR8-04..10, MOB-28, PLT-62). Written RED FIRST:
/// every mobile route is reached by URL only, so this project compiles before the Mobile module exists and the tests fail
/// at runtime (404) until the round lands. The JSON names below are QA assumptions encoded ONCE here, per the R5aQa
/// precedent - the Developer rules at Gate 3/round time if a name differs and updates this file only.
///
/// Assumptions (each lives here once):
/// A1. Sign-in: POST /api/v1/mobile/auth/sign-in {organization, email, password, install: {installId, platform,
///     deviceName, osVersion, appVersion, build, mode}} answers 200 {status: "mfa_required", ticket}. Wrong credentials
///     answer the same generic refusal as the web route. No cookie is set.
/// A2. MFA: POST /api/v1/mobile/auth/mfa/verify {ticket, code} answers 200 {accessToken, accessExpiresAt, refreshToken,
///     deviceId, deviceSecret, offlineGrant: {expiresAt, ...}}. deviceSecret appears ONCE, at first registration of the
///     install (ruling R8-40; DeviceRegistry spec section 4 "returns the device secret ONCE"). NOTE for the Developer:
///     DR-1's "generated on the device side" conflicts with that table and R8-40 - surfaced in the QA report, the
///     server-returned reading is encoded here.
/// A3. Refresh: POST /api/v1/mobile/auth/refresh {refreshToken, installId} answers 200 {accessToken, refreshToken}.
///     Grace (R8-06): the SAME successor is returned once inside 10 s of rotation; beyond it the family is revoked
///     (tests shift rotated_at in the database rather than waiting).
/// A4. Bearer requests carry Authorization: Bearer <accessToken>, X-App-Version and X-Client-Platform; a bearer request
///     without X-App-Version is 400 app_version_required (PS4). Tests send 99.0.0/android so the 426 gate stays open
///     unless a test sets a minimum above it.
/// A5. Registry: GET /api/v1/devices answers {items: [...]} rows {id, userName|user, deviceName, platform, appVersion,
///     lastSignInAt, lastSyncAt, status, stale}; POST /api/v1/devices/{id}/revoke {reason}.
/// A6. Version policy: GET /api/v1/mobile/version-policy?platform=&version= answers {status} and nothing else.
/// A7. Purge functions (D35): SELECT app.purge_mobile_refresh_tokens(400) runs as ww_app (SECURITY DEFINER, fixed
///     search_path) and removes only rows 400 days past expiry/revocation.
/// A8. Rule set for version minimums is named mobile.app_version with keys min_ios/min_android (D19); it is drafted and
///     approved through the existing /api/v1/rules workflow (different approver).
///
/// R2 assumptions (QA, red-first; the Developer rules on any name difference and updates THIS file only):
/// A9.  Reconcile: POST /api/v1/mobile/sync/reconcile {opIds: [guid...]}
///      answers 200 {items: [{opId, state}]} with state one of applied|quarantined|conflict|unknown; >500 ids = 422.
/// A10. Sync run report: POST /api/v1/mobile/sync/runs {applied, conflicts, rejected, quarantined, withdrawn,
///      unsyncedAfter, appVersion, result} answers 2xx; the device row gains last_sync_at and last_unsynced_count.
/// A11. Manifest: GET /api/v1/mobile/sync/manifest answers a JSON body that names each in-scope work order id with its
///      rowVersion; GET /api/v1/mobile/sync/changes?collection=work_order&cursor= pages by keyset cursor (the answer
///      carries the rows and a cursor); POST /api/v1/mobile/sync/fetch {collection, ids:[...]} returns bodies for
///      in-scope ids and treats out-of-scope ids exactly like unknown ones (404 for a single-id ask, or the id absent
///      from a bulk answer) per R8-16; every answer carries a Date header.
/// A12. Quarantine intake: POST /api/v1/mobile/sync/quarantine, headers X-Device-Id (the device row id) and
///      X-Device-Secret, body {items: [{opId, kind, method, path, body, occurredAt, clientTime}]}; kinds use the D13
///      vocabulary time_entry|step_result|reading|note|photo|safety_ack|signature|closeout|transition|stock_issue.
///      Admin review: GET /api/v1/devices/quarantine {items:[{id, kind, reasonCode, status,...}]};
///      POST /api/v1/devices/quarantine/{id}/accept|reject {reason}.
/// A13. The field-ownership map is served to the app inside GET /api/v1/mobile/config as fieldOwnership
///      {technician: [...], office: [...]} (D11: rule data consumed by app and server).
/// A14. Conflicts: POST /api/v1/mobile/sync/conflicts {recordType, recordId, field, deviceValue, serverValue} (own ops
///      only); GET /api/v1/sync-conflicts {items}; POST /api/v1/sync-conflicts/{id}/resolve {choice: server|device|
///      merged, reason} needs work_orders.edit at the record's site.
/// A15. Offline document marks: POST /api/v1/documents/{id}/offline-mark, POST .../offline-mark/retire (retires; K8-124: was DELETE the same), GET
///      /api/v1/documents/offline-marked {items:[{documentId, markedBy, markedAt, retiredAt}]}.
/// </summary>
public static class R8
{
    public const string AppVersion = "99.0.0";
    public const string Platform = "android";

    // Run 9 Gate 4 K774 (disclosed): FactorId (the enrolled authenticator's app.mfa_factor id = the enrolmentId) so FreshTotpAsync shifts only
    // the factor in use; optional so a caller that builds the record itself (R4aReviewFixTests) still compiles and falls back to a lookup
    public sealed record MobileUser(Guid Id, string Email, byte[] TotpSecret, ApiClient Web, Guid? FactorId = null);

    public sealed record MobileSession(string AccessToken, string RefreshToken, Guid DeviceId, string? DeviceSecret, Guid InstallId, JsonObject MfaBody);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, MobileUser> Users = [];
    // Run 9 Gate 4 K771 (disclosed): the in-memory UsedSteps map is gone; FreshTotpAsync reads the consumed step from the database

    /// <summary>A plain HTTP client (no cookies) for the bearer path.</summary>
    public static HttpClient Raw(TestDatabase fx) =>
        fx.Api.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });

    /// <summary>Creates a user and enrols their authenticator through the public web enrolment flow, keeping the TOTP secret.</summary>
    public static async Task<MobileUser> EnrolledUserAsync(TestDatabase fx, Guid orgId, string orgCode, string key, string role = "Technician",
        IReadOnlyList<Guid>? sites = null) // R2 (QA): optional site limit for the scope tests; null = all sites as before
    {
        await Gate.WaitAsync();
        try
        {
            var cacheKey = orgCode + "/" + key;
            if (Users.TryGetValue(cacheKey, out var hit)) return hit;
            var email = $"mob-{key}@{orgCode}.test";
            var id = await fx.CreateUserAsync(orgId, "Mo Bile " + key, email, role, sites);
            var client = new ApiClient(fx.Api);
            var res = await client.PostAsync("/api/v1/auth/sign-in", new { organization = orgCode, email, password = fx.Password });
            var body = await ApiClient.JsonAsync(res);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
            var ticket = (string)body["ticket"]!;
            res = await client.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket });
            var start = await ApiClient.JsonAsync(res);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
            var code = Totp.Code(secret, Totp.StepAt(DateTimeOffset.UtcNow));
            res = await client.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId = (string)start["enrolmentId"]!, code });
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var u = new MobileUser(id, email, secret, client, Guid.Parse((string)start["enrolmentId"]!)); // Run 9 Gate 4 K774 (disclosed): the factor id
            Users[cacheKey] = u;
            return u;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// A TOTP code for the current step, usable by this user now: when the step is already consumed (the one-use-per-step
    /// replay guard of SignInService.VerifyTotpAsync), the user's authenticator last-used stamp is shifted one step back in the
    /// database instead of waiting for the next step (the AgeRotationAsync idiom: tests shift time in the database).
    /// </summary>
    // Run 9 Gate 4 K771 (disclosed): this helper used to Task.Delay up to 31 s per repeat sign-in of the same user, so a test
    // with six sign-ins (R5bSyncPurgeJobTests NC1/NC2/K875_3/K875_4) ran 3 min with an idle database and the blame collector's
    // 2-min inactivity timeout aborted the shard as a "hang" (fr_i_Run8b); about half the Run 8 tests spent 30-60 s in this wait.
    // The guard itself is unchanged; only the test helper stops sleeping through it. Its coverage is
    // Run9/K774TotpReplayTests (the same code submitted twice in one step is refused on the web and the mobile verify, no session).
    // Run 9 Gate 4 K774 (disclosed): the UPDATE is limited to the ONE factor in use (by id: the enrolmentId kept at enrolment, or,
    // for a record built without it, the user's newest active verified authenticator) instead of every authenticator factor of the
    // user, so the helper never rewinds the last-used stamp of a second factor no code from this secret was checked against.
    public static async Task<string> FreshTotpAsync(TestDatabase fx, MobileUser u)
    {
        var step = Totp.StepAt(DateTimeOffset.UtcNow);
        var stepStart = DateTimeOffset.FromUnixTimeSeconds(step * Totp.StepSeconds);
        // the factor id: the one kept at enrolment, else the user's newest active verified authenticator (same SQL shape both ways)
        var factor = u.FactorId is { } kept
            ? (Sql: "@f", Id: (object?)kept)
            : (Sql: "(SELECT f.id FROM app.mfa_factor f WHERE f.user_id = @u AND f.kind = 'authenticator_app' AND f.active AND f.verified_at IS NOT NULL ORDER BY f.verified_at DESC, f.id DESC LIMIT 1)", Id: null);
        var sql = $"""
            UPDATE app.mfa_factor SET last_used_at = @back, row_version = row_version + 1
            WHERE id = {factor.Sql} AND user_id = @u AND kind = 'authenticator_app' AND last_used_at >= @start
            """;
        (string, object?)[] p = [("back", stepStart.AddSeconds(-Totp.StepSeconds)), ("u", u.Id), ("start", stepStart)];
        await fx.SuperExecAsync(sql, factor.Id is null ? p : [.. p, ("f", factor.Id)]);
        return Totp.Code(u.TotpSecret, step);
    }

    public static object Install(Guid installId, string mode = "personal") => new
    {
        installId,
        platform = Platform,
        deviceName = "QA Pixel " + installId.ToString()[..4],
        osVersion = "15",
        appVersion = AppVersion,
        build = "9900",
        mode,
    };

    /// <summary>
    /// Full mobile token sign-in (A1 + A2, Developer-ruled shapes at R1a per the file's own rule): the body field is
    /// `device` (install details; mode is admin-set and ignored on the way in), the MFA verify also carries `device`,
    /// the answer nests the pair under `tokens` {accessToken, accessExpiresAt, refreshToken, refreshExpiresAt,
    /// offlineGrant, offlineGrantExpiresAt, deviceId}, and the device SECRET comes from the separate registration call
    /// POST /api/v1/mobile/devices (spec section 4 and K8-08), once per install. MfaBody is the tokens object.
    /// </summary>
    public static async Task<MobileSession> MobileSignInAsync(TestDatabase fx, string orgCode, MobileUser u, Guid? installId = null)
    {
        var http = Raw(fx);
        var install = installId ?? Guid.CreateVersion7();
        var res = await http.PostAsJsonAsync("/api/v1/mobile/auth/sign-in", new { organization = orgCode, email = u.Email, password = fx.Password, device = Install(install) });
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"mobile sign-in answers 200 (got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
        var body = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;
        Assert.Equal("mfa_required", (string?)body["status"]);
        var code = await FreshTotpAsync(fx, u); // Run 9 Gate 4 K771 (disclosed): fx passed for the step shift
        res = await http.PostAsJsonAsync("/api/v1/mobile/auth/mfa/verify", new { ticket = (string)body["ticket"]!, code, device = Install(install) });
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"mobile mfa verify answers 200 (got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
        var mfa = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;
        Assert.Equal("signed_in", (string?)mfa["status"]);
        var tokens = (mfa["tokens"] as JsonObject)!;
        var access = (string)tokens["accessToken"]!;
        var deviceId = Guid.Parse((string)tokens["deviceId"]!);
        // registration completes the install and returns the secret exactly once (DR-1, R8-40, K8-08)
        var reg = await BearerAsync(fx, access, HttpMethod.Post, "/api/v1/mobile/devices",
            new { device = Install(install) }, operationId: Guid.CreateVersion7().ToString());
        Assert.True(reg.StatusCode == HttpStatusCode.OK, $"device registration answers 200 (got {(int)reg.StatusCode}: {await reg.Content.ReadAsStringAsync()})");
        var regBody = await JsonAsync(reg);
        return new MobileSession(access, (string)tokens["refreshToken"]!, deviceId, (string?)regBody["deviceSecret"], install, tokens);
    }

    /// <summary>A bearer request with the standard mobile headers (A4).</summary>
    public static async Task<HttpResponseMessage> BearerAsync(TestDatabase fx, string token, HttpMethod method, string path, object? body = null,
        string? appVersion = AppVersion, string? platform = Platform, string? operationId = null)
    {
        var http = Raw(fx);
        using var req = new HttpRequestMessage(method, path);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        if (appVersion is not null) req.Headers.TryAddWithoutValidation("X-App-Version", appVersion);
        if (platform is not null) req.Headers.TryAddWithoutValidation("X-Client-Platform", platform);
        if (operationId is not null) req.Headers.TryAddWithoutValidation("X-Client-Operation-Id", operationId);
        if (body is not null) req.Content = JsonContent.Create(body);
        return await http.SendAsync(req);
    }

    /// <summary>A3 (Developer-ruled at R1a): the refresh is bound to the server device row id, not the install id.</summary>
    public static Task<HttpResponseMessage> RefreshAsync(TestDatabase fx, string refreshToken, Guid deviceId) =>
        Raw(fx).PostAsJsonAsync("/api/v1/mobile/auth/refresh", new { refreshToken, deviceId });

    public static async Task<JsonObject> JsonAsync(HttpResponseMessage res) =>
        (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject) ?? new JsonObject();

    /// <summary>Shifts a refresh-token rotation into the past so the 10 s grace window (R8-06) has passed.</summary>
    public static Task AgeRotationAsync(TestDatabase fx, int seconds) =>
        fx.SuperExecAsync($"UPDATE app.mobile_refresh_token SET rotated_at = rotated_at - interval '{seconds} seconds', row_version = row_version + 1 WHERE rotated_at IS NOT NULL");

    /// <summary>A9: reconcile a list of op ids as the bearer's own user.</summary>
    public static Task<HttpResponseMessage> ReconcileAsync(TestDatabase fx, string access, IEnumerable<Guid> opIds) =>
        BearerAsync(fx, access, HttpMethod.Post, "/api/v1/mobile/sync/reconcile", new { opIds = opIds.ToArray() });

    /// <summary>A10: report a finished sync run. Developer-ruled at R2: result uses the M201 vocabulary
    /// completed|partial|failed (the "ok" assumption was a QA placeholder; this file is the one place it lived).</summary>
    public static Task<HttpResponseMessage> ReportRunAsync(TestDatabase fx, string access, int applied, int conflicts, int rejected, int quarantined, int withdrawn, int unsyncedAfter) =>
        BearerAsync(fx, access, HttpMethod.Post, "/api/v1/mobile/sync/runs",
            new { applied, conflicts, rejected, quarantined, withdrawn, unsyncedAfter, appVersion = AppVersion, result = "completed" });

    /// <summary>A12: one quarantine envelope. The body is the replayable op payload; file bytes are never accepted.</summary>
    public static object Envelope(Guid opId, string kind, string method, string path, object? body, string? occurredAt = null) => new
    {
        opId, kind, method, path, body,
        occurredAt = occurredAt ?? DateTimeOffset.UtcNow.AddHours(-2).ToString("O"),
        clientTime = DateTimeOffset.UtcNow.ToString("O"),
    };

    /// <summary>A12: deliver envelopes through the device-secret intake (no bearer, no cookie).</summary>
    public static async Task<HttpResponseMessage> QuarantineIntakeAsync(TestDatabase fx, Guid deviceId, string? deviceSecret, params object[] envelopes)
    {
        var http = Raw(fx);
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/mobile/sync/quarantine");
        req.Headers.TryAddWithoutValidation("X-Device-Id", deviceId.ToString());
        if (deviceSecret is not null) req.Headers.TryAddWithoutValidation("X-Device-Secret", deviceSecret);
        req.Content = JsonContent.Create(new { items = envelopes });
        return await http.SendAsync(req);
    }

    /// <summary>Revokes a device through the registry (PLT-62, built in R1a).</summary>
    public static async Task DeviceRevokeAsync(TestDatabase fx, ApiClient admin, Guid deviceId, string reason)
    {
        var res = await admin.PostAsync($"/api/v1/devices/{deviceId}/revoke", new { reason });
        Assert.True((int)res.StatusCode < 300, $"revoke succeeds ({(int)res.StatusCode})");
    }

    /// <summary>Deactivates a user with the required row version (the R1a idiom).</summary>
    public static async Task DeactivateAsync(TestDatabase fx, ApprovalOrg o, Guid userId, string reason)
    {
        var admin = await fx.AdminAsync(o);
        var detail = await ApiClient.JsonAsync(await admin.GetAsync($"/api/v1/users/{userId}"));
        var res = await admin.PostAsync($"/api/v1/users/{userId}/deactivate", new { reason, rowVersion = (int)detail["rowVersion"]! });
        Assert.True((int)res.StatusCode < 300, $"deactivation succeeds ({(int)res.StatusCode})");
    }

    /// <summary>Sets the platform minimum app version through the rules workflow (A8): drafted by one admin, approved by another.</summary>
    public static async Task SetMinVersionAsync(TestDatabase fx, ApprovalOrg o, string platform, string version)
    {
        var admin = await fx.AdminAsync(o);
        // Developer adjustment (R1a): the drafts endpoint takes DraftRuleSetRequest(Name, EffectiveFrom, SourceCitation, Values)
        var res = await admin.PostAsync("/api/v1/rules/drafts", new
        {
            name = "mobile.app_version",
            effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.Date).ToString("yyyy-MM-dd"),
            sourceCitation = "QA raise minimum",
            values = new[] { new { key = "min_" + platform, text = version } },
        });
        var draft = await ApiClient.JsonAsync(res);
        Assert.True((int)res.StatusCode < 300, $"draft the version rule ({(int)res.StatusCode})");
        var admin2 = await fx.Admin2Async(o);
        var versionId = (string?)draft["id"] ?? (string?)draft["versionId"];
        Assert.False(string.IsNullOrEmpty(versionId), "the draft answer carries its version id");
        res = await admin2.PostAsync($"/api/v1/rules/versions/{versionId}/approve", new { reason = "QA approve" });
        Assert.True((int)res.StatusCode < 300, $"approve the version rule ({(int)res.StatusCode})");
    }
}
