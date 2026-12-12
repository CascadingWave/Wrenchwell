using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R1a REVIEW FIX ROUND (head b033d32, /code-review medium, 10 Confirmed findings; authoritative fix notes in
/// Runs\Run8\work\reviews\verify_b033d32.md). Written RED FIRST by the QA Engineer: each F{n}_ fact fails against the
/// R1a code for the reason in its comment and goes green only with the local fix of that finding; Sibling_ facts pin
/// the neighbouring paths the verify report names (some pass today by design). Finding 1 also has an isolation class
/// (<see cref="R1aPurgeIsolationTests"/>) for the catalog/isolation scanners. Uses only the public R8 helpers plus
/// private helpers here (R8Support.cs is edited concurrently by another subagent and is not touched).
/// </summary>
public sealed class R1aReviewFixTests(TestDatabase fx)
{
    private const string Inside = "203.0.113.25";
    private const string Outside = "198.51.100.77";

    // ------------------------------------------------------------------------------------------------ helpers

    private static object InstallFor(Guid installId, string platform) => new
    {
        installId,
        platform,
        deviceName = "QA Fix " + installId.ToString()[..4],
        osVersion = "18",
        appVersion = R8.AppVersion,
        build = "9900",
    };

    /// <summary>R8.MobileSignInAsync with a chosen platform (R8.Install fixes android).</summary>
    private async Task<R8.MobileSession> SignInAsAsync(string orgCode, R8.MobileUser u, string platform, Guid? installId = null)
    {
        var http = R8.Raw(fx);
        var install = installId ?? Guid.CreateVersion7();
        var res = await http.PostAsJsonAsync("/api/v1/mobile/auth/sign-in", new { organization = orgCode, email = u.Email, password = fx.Password, device = InstallFor(install, platform) });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await R8.JsonAsync(res);
        Assert.Equal("mfa_required", (string?)body["status"]);
        var code = await R8.FreshTotpAsync(fx, u); // Run 9 Gate 4 K771 (disclosed): the helper shifts the used step instead of sleeping
        res = await http.PostAsJsonAsync("/api/v1/mobile/auth/mfa/verify", new { ticket = (string)body["ticket"]!, code, device = InstallFor(install, platform) });
        var mfa = await R8.JsonAsync(res);
        Assert.Equal("signed_in", (string?)mfa["status"]);
        var tokens = (mfa["tokens"] as JsonObject)!;
        var access = (string)tokens["accessToken"]!;
        var reg = await R8.BearerAsync(fx, access, HttpMethod.Post, "/api/v1/mobile/devices", new { device = InstallFor(install, platform) },
            platform: platform, operationId: Guid.CreateVersion7().ToString());
        Assert.Equal(HttpStatusCode.OK, reg.StatusCode);
        return new R8.MobileSession(access, (string)tokens["refreshToken"]!, Guid.Parse((string)tokens["deviceId"]!), (string?)(await R8.JsonAsync(reg))["deviceSecret"], install, tokens);
    }

    /// <summary>Sign-in + MFA for a NEW install, returning the verify answer's status (no assertion on success).</summary>
    private async Task<string?> SignInStatusAsync(string orgCode, R8.MobileUser u, Guid installId)
    {
        var http = R8.Raw(fx);
        var res = await http.PostAsJsonAsync("/api/v1/mobile/auth/sign-in", new { organization = orgCode, email = u.Email, password = fx.Password, device = R8.Install(installId) });
        var body = await R8.JsonAsync(res);
        if ((string?)body["status"] != "mfa_required") return (string?)body["status"];
        var code = await R8.FreshTotpAsync(fx, u); // Run 9 Gate 4 K771 (disclosed): the helper shifts the used step instead of sleeping
        res = await http.PostAsJsonAsync("/api/v1/mobile/auth/mfa/verify", new { ticket = (string)body["ticket"]!, code, device = R8.Install(installId) });
        return (string?)(await R8.JsonAsync(res))["status"];
    }

    /// <summary>A bearer request with extra headers (R8.BearerAsync has no free header slot).</summary>
    private async Task<HttpResponseMessage> BearerWithAsync(string token, HttpMethod method, string path, object? body, IDictionary<string, string> extra)
    {
        using var req = new HttpRequestMessage(method, path);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        req.Headers.TryAddWithoutValidation("X-App-Version", R8.AppVersion);
        req.Headers.TryAddWithoutValidation("X-Client-Platform", R8.Platform);
        foreach (var (k, v) in extra) req.Headers.TryAddWithoutValidation(k, v);
        if (body is not null) req.Content = JsonContent.Create(body);
        return await R8.Raw(fx).SendAsync(req);
    }

    /// <summary>Drafts an org version of a numeric rule (one admin) and approves it (a second admin).</summary>
    private async Task SetNumberRuleAsync(ApprovalOrg o, string setName, string key, decimal value)
    {
        var admin = await fx.AdminAsync(o);
        var res = await admin.PostAsync("/api/v1/rules/drafts", new
        {
            name = setName,
            effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.Date).ToString("yyyy-MM-dd"),
            sourceCitation = "QA review fix: device cap",
            values = new[] { new { key, number = value } },
        });
        Assert.True((int)res.StatusCode < 300, $"draft the rule ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
        var draft = await ApiClient.JsonAsync(res);
        var versionId = (string?)draft["id"] ?? (string?)draft["versionId"];
        Assert.False(string.IsNullOrEmpty(versionId), "the draft answer carries its version id");
        res = await (await fx.Admin2Async(o)).PostAsync($"/api/v1/rules/versions/{versionId}/approve", new { reason = "QA approve" });
        Assert.True((int)res.StatusCode < 300, $"approve the rule ({(int)res.StatusCode})");
    }

    private async Task<long> SuperCountAsync(string sql, params (string Name, object? Value)[] p)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super, sql, p);
    }

    private Task<long> ReuseAuditsAsync(Guid org, Guid deviceId) => fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c,
        "SELECT count(*) FROM audit.audit_event WHERE action = 'mobile.session.refresh_reuse_detected' AND entity_id = @d", ("d", deviceId)));

    private Task<long> ReuseNoticesAsync(Guid deviceId) => SuperCountAsync(
        "SELECT count(*) FROM app.notification WHERE subject_record_id = @d AND dedupe_key LIKE 'reuse:%'", ("d", deviceId));

    private async Task<JsonObject> AuditRowAsync(Guid org, Guid entityId)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT to_jsonb(e)::text FROM audit.audit_event e WHERE entity_id = @id ORDER BY occurred_at DESC LIMIT 1", ("id", entityId)));
        Assert.NotEmpty(rows); // detector control: the write is audited at all
        return (JsonNode.Parse(rows[0]) as JsonObject)!;
    }

    private async Task<Dictionary<string, byte[]>> ExportAsync(ApprovalOrg o)
    {
        var admin = await fx.AdminAsync(o);
        var exportId = await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var svc = sp.GetRequiredService<ExportService>();
            var id = await svc.RequestAsync(new Modules.Exports.Contracts.ExportRequest("tenant_full", null, null, null, null, ["electronic"], null));
            await svc.RunTenantFullAsync(id);
            return id;
        });
        return await R2.DownloadExportAsync(admin, exportId);
    }

    private static JsonObject[] Items(JsonObject body) => (body["items"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();

    // ------------------------------------------------------------------------------------------------ 1 purge crosses tenants (High)

    [Fact] // F1 RED today: the SECURITY DEFINER purge has no org_id predicate, so org A's purge (1 day) deletes org B's dead rows too
    public async Task F1_GivenTwoOrgsDeadTokens_WhenOrgAPurges_ThenOrgBRowsSurviveAndOrgARowsGo()
    {
        var a = await R2.OrgAsync(fx, "r8-fix-purge-a");
        var b = await R2.OrgAsync(fx, "r8-fix-purge-b");
        foreach (var o in new[] { a, b })
        {
            var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "purge");
            await R8.MobileSignInAsync(fx, o.Org.Code, u);
            await fx.SuperExecWithoutTriggersAsync("""
                UPDATE app.mobile_refresh_token SET issued_at = now() - interval '12 days', expires_at = now() - interval '11 days',
                  revoked_at = now() - interval '10 days', row_version = row_version + 1 WHERE org_id = @o
                """, ("o", o.Org.OrgId));
        }

        Assert.True(await SuperCountAsync("SELECT count(*) FROM app.mobile_refresh_token WHERE org_id = @o", ("o", b.Org.OrgId)) > 0, "org B has a dead token row"); // detector

        await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<int>(c, "SELECT app.purge_mobile_refresh_tokens(1)"), commit: true);

        Assert.Equal(0L, await SuperCountAsync("SELECT count(*) FROM app.mobile_refresh_token WHERE org_id = @o", ("o", a.Org.OrgId))); // negative control: A's own row goes
        Assert.True(await SuperCountAsync("SELECT count(*) FROM app.mobile_refresh_token WHERE org_id = @o", ("o", b.Org.OrgId)) > 0,
            "org A's purge must never touch org B's rows (B keeps its own retention)");
    }

    [Fact] // F1 sibling, RED today: with no app.org_id set the definer still deletes every org's dead rows; it must return 0 and delete nothing
    public async Task Sibling_F1_GivenNoTenantContext_WhenPurgeCalled_ThenZeroAndNothingDeleted()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-purge-e");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "purge");
        await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.mobile_refresh_token SET issued_at = now() - interval '12 days', expires_at = now() - interval '11 days',
              revoked_at = now() - interval '10 days', row_version = row_version + 1 WHERE org_id = @o
            """, ("o", o.Org.OrgId));

        var purged = await fx.AsAppAsync(null, c => Sql.ScalarAsync<int>(c, "SELECT app.purge_mobile_refresh_tokens(1)"), commit: true);
        Assert.Equal(0, purged);
        Assert.True(await SuperCountAsync("SELECT count(*) FROM app.mobile_refresh_token WHERE org_id = @o", ("o", o.Org.OrgId)) > 0, "nothing deleted without a tenant");
    }

    // ------------------------------------------------------------------------------------------------ 2 failed refresh is not reuse

    [Fact] // F2 RED today: an expired, never-rotated token reaches OnReuseAsync (family revoked, reuse flagged, audited, admins notified)
    public async Task F2_GivenExpiredUnrotatedToken_WhenRefreshed_Then401WithoutReuseSideEffects()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-reuse");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "exp");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.mobile_refresh_token SET issued_at = now() - interval '2 days', expires_at = now() - interval '1 day', row_version = row_version + 1
            WHERE device_id = @d
            """, ("d", s.DeviceId));

        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId)).StatusCode);
        Assert.Equal(0L, await SuperCountAsync("SELECT count(*) FROM app.mobile_refresh_token WHERE device_id = @d AND (revoked_at IS NOT NULL OR reuse_detected)", ("d", s.DeviceId)));
        Assert.Equal(0L, await ReuseAuditsAsync(o.Org.OrgId, s.DeviceId));
        Assert.Equal(0L, await ReuseNoticesAsync(s.DeviceId));
    }

    [Fact] // F2 sibling, RED today: after sign-out the old refresh token answers 401 with NO reuse alert (a revoked token is not theft)
    public async Task Sibling_F2_GivenSignedOutToken_WhenRefreshed_Then401AndNoReuseAlert()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-reuse");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "out");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var outRes = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, "/api/v1/mobile/auth/sign-out", new { refreshToken = s.RefreshToken });
        Assert.True((int)outRes.StatusCode < 300, $"sign-out ({(int)outRes.StatusCode})");

        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId)).StatusCode);
        Assert.Equal(0L, await ReuseAuditsAsync(o.Org.OrgId, s.DeviceId));
        Assert.Equal(0L, await ReuseNoticesAsync(s.DeviceId));
    }

    [Fact] // F2 sibling, RED today: a live token sent with the wrong device id answers 401 and raises no REUSE alert (the Developer may audit it under another action)
    public async Task Sibling_F2_GivenDeviceIdMismatch_WhenRefreshed_Then401AndNoReuseAlert()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-reuse");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "mis");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);

        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.RefreshAsync(fx, s.RefreshToken, Guid.CreateVersion7())).StatusCode);
        Assert.Equal(0L, await ReuseAuditsAsync(o.Org.OrgId, s.DeviceId));
        Assert.Equal(0L, await ReuseNoticesAsync(s.DeviceId));
    }

    [Fact] // F2 positive control (green today, must stay green): a genuinely rotated token replayed beyond the 10 s grace IS reuse
    public async Task Sibling_F2_GivenRotatedTokenBeyondGrace_WhenReplayed_ThenReuseDetected()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-reuse");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "rot");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        Assert.Equal(HttpStatusCode.OK, (await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId)).StatusCode);
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.mobile_refresh_token SET rotated_at = rotated_at - interval '12 seconds', row_version = row_version + 1 WHERE device_id = @d AND rotated_at IS NOT NULL",
            ("d", s.DeviceId));

        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId)).StatusCode);
        Assert.Equal(1L, await ReuseAuditsAsync(o.Org.OrgId, s.DeviceId));
    }

    // ------------------------------------------------------------------------------------------------ 3 export leaks access_token_hash

    [Fact] // F3 RED today: app.session.access_token_hash is exported raw (only token_hash is redacted)
    public async Task F3_GivenLiveMobileSession_WhenExported_ThenAccessTokenHashAbsentFromFilesAndSchema()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-export");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "acc");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var hex = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT encode(access_token_hash, 'hex') FROM app.session WHERE mobile_device_id = @d AND access_token_hash IS NOT NULL", ("d", s.DeviceId)));
        Assert.NotEmpty(hex); // detector: a live access hash exists

        var files = await ExportAsync(o);
        foreach (var (name, bytes) in files)
        {
            var text = Encoding.UTF8.GetString(bytes);
            foreach (var h in hex) Assert.False(text.Contains(h, StringComparison.OrdinalIgnoreCase), $"{name} leaks the access token hash");
        }

        var schema = JsonNode.Parse(Encoding.UTF8.GetString(files["schema.json"]))!.AsArray();
        var session = schema.OfType<JsonObject>().Single(t => (string?)t["table"] == "app.session");
        var cols = session["columns"]!.AsArray().Select(c => (string?)c!["name"]).ToList();
        Assert.DoesNotContain("access_token_hash", cols);
    }

    [Fact] // F3 sibling (green today): the session table is still exported with its other columns
    public async Task Sibling_F3_GivenSessions_WhenExported_ThenOtherColumnsStillPresent()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-export");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "acc");
        await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var files = await ExportAsync(o);
        Assert.True(files.ContainsKey("data/app.session.jsonl"), "app.session is exported");
        var text = Encoding.UTF8.GetString(files["data/app.session.jsonl"]);
        Assert.Contains("\"kind\"", text, StringComparison.Ordinal);
        Assert.Contains("mobile", text, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ 4 version gate platform

    [Fact] // F4 RED today: the gate reads X-Client-Platform, so an iOS device claiming android escapes min_ios
    public async Task F4_GivenIosDeviceClaimingAndroid_WhenBelowMinIos_Then426()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-vgate");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ios1");
        var s = await SignInAsAsync(o.Org.Code, u, "ios");
        await R8.SetMinVersionAsync(fx, o, "ios", "9.0.0");

        var res = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config", appVersion: "1.0.0", platform: "android");
        Assert.Equal((HttpStatusCode)426, res.StatusCode);
    }

    [Fact] // F4 sibling, RED today: with no platform header the registered platform still governs
    public async Task Sibling_F4_GivenIosDeviceNoPlatformHeader_WhenBelowMinIos_Then426()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-vgate");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ios2");
        var s = await SignInAsAsync(o.Org.Code, u, "ios");
        await R8.SetMinVersionAsync(fx, o, "ios", "9.0.0");

        var res = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config", appVersion: "1.0.0", platform: null);
        Assert.Equal((HttpStatusCode)426, res.StatusCode);
    }

    // ------------------------------------------------------------------------------------------------ 5 meter replay without observedAt

    private static async Task<(HttpStatusCode Status, string? ReadingId)> ReadingAsync(ApiClient c, Guid meter, object body)
    {
        using (ApiClient.FlowScope(ApiClient.Op(Guid.CreateVersion7().ToString(), "X-Client-Operation-Id"))) // FX13b-7: never the shared Headers; a different operation id each time: the client id must decide
        {
            var res = await c.PostAsync($"/api/v1/meters/{meter}/readings", body);
            var json = await ApiClient.JsonAsync(res);
            return (res.StatusCode, (string?)(json["readingId"] ?? json["id"]));
        }
    }

    [Fact] // F5 RED today: the replay compare uses now() as observedAt, so an id replay without observedAt is 422 client_id_conflict
    public async Task F5_GivenReadingWithIdNoObservedAt_WhenReplayed_ThenOriginalAnswered()
    {
        var ctx = await fx.NewAssetAsync("r8-fix-meter");
        var meter = await R5Meters.CreateMeterAsync(ctx.Admin, ctx.Asset, R5Meters.Meter("Run hours fix", ctx.Hours));
        var id = Guid.CreateVersion7();
        var first = await ReadingAsync(ctx.Admin, meter, new { id, value = 120m, note = "QA F5" });
        Assert.True((int)first.Status < 300, $"create ({(int)first.Status})");
        await Task.Delay(50); // the server's now moves on between the two calls
        var replay = await ReadingAsync(ctx.Admin, meter, new { id, value = 120m, note = "QA F5" });
        Assert.True((int)replay.Status < 300, $"the replay answers the original, not a conflict ({(int)replay.Status})");
        Assert.Equal(first.ReadingId, replay.ReadingId);
    }

    [Fact] // F5 sibling (green today): the same id with a different value is still 422
    public async Task Sibling_F5_GivenReadingIdReusedWithOtherValue_WhenPosted_Then422()
    {
        var ctx = await fx.NewAssetAsync("r8-fix-meter");
        var meter = await R5Meters.CreateMeterAsync(ctx.Admin, ctx.Asset, R5Meters.Meter("Run hours fix 2", ctx.Hours));
        var id = Guid.CreateVersion7();
        Assert.True((int)(await ReadingAsync(ctx.Admin, meter, new { id, value = 130m })).Status < 300);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ReadingAsync(ctx.Admin, meter, new { id, value = 131m })).Status);
    }

    // ------------------------------------------------------------------------------------------------ 6 registry list

    [Fact] // F6 RED today: the status filter applies only to native devices; browser sessions (always "active") leak into status=revoked
    public async Task F6_GivenStatusRevoked_WhenListed_ThenNoBrowserRows()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-registry");
        var admin = await fx.AdminAsync(o); // its own browser session is a browser row
        var all = await ApiClient.JsonAsync(await admin.GetAsync("/api/v1/devices?pageSize=200"));
        Assert.Contains(Items(all), r => (string?)r["kind"] == "browser"); // detector

        var revoked = await ApiClient.JsonAsync(await admin.GetAsync("/api/v1/devices?status=revoked&pageSize=200"));
        Assert.DoesNotContain(Items(revoked), r => (string?)r["kind"] == "browser");
    }

    [Fact] // F6 sibling (green today): the paging total counts rows of both kinds
    public async Task Sibling_F6_GivenUnfilteredList_WhenPagedByOne_ThenTotalCountsBothKinds()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-registry");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "page");
        await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var admin = await fx.AdminAsync(o);
        var full = await ApiClient.JsonAsync(await admin.GetAsync("/api/v1/devices?pageSize=200"));
        var one = await ApiClient.JsonAsync(await admin.GetAsync("/api/v1/devices?page=1&pageSize=1"));
        Assert.Single(Items(one));
        Assert.Equal(Items(full).Length, (int)one["total"]!);
        Assert.Contains(Items(full), r => (string?)r["kind"] == "native");
        Assert.Contains(Items(full), r => (string?)r["kind"] == "browser");
    }

    // ------------------------------------------------------------------------------------------------ 7 clock offset out of range

    private async Task<(ApiClient Client, Guid Wo, Guid Org)> CookieWriterAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "fix", x.O.Org.SiteId);
        var wo = await R5aQa.InProgressAsync(fx, x, tec, title: "Review fix probe order");
        return (tec.Client, wo, x.O.Org.OrgId);
    }

    private async Task<JsonObject> TimeWriteAuditAsync(ApiClient c, Guid wo, Guid org, string offset)
    {
        using (ApiClient.FlowScope(ApiClient.Op(offset, "X-Client-Clock-Offset-Ms"))) // FX13b-7: never the shared Headers
        {
            var res = await c.PostAsync($"/api/v1/work-orders/{wo}/time", new { hours = 1.0m, note = "QA F7 " + offset });
            Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"the write succeeds ({(int)res.StatusCode})");
            var id = Guid.Parse((string)(await ApiClient.JsonAsync(res))["id"]!);
            return await AuditRowAsync(org, id);
        }
    }

    [Fact] // F7 RED today: 5 184 000 000 ms (60 days) is beyond int but inside the 10-year bound, so it is CLAMPED to int.MaxValue and stored silently
    public async Task F7_GivenOffsetBeyondIntRange_WhenWriting_ThenNotStoredAndNotedInvalid()
    {
        var (c, wo, org) = await CookieWriterAsync("r8-fix-ctx");
        var row = await TimeWriteAuditAsync(c, wo, org, "5184000000");
        Assert.Null(row["client_clock_offset_ms"]);
        Assert.Contains("client_context_invalid", row.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // F7 sibling (green today): an in-range offset is still recorded exactly
    public async Task Sibling_F7_GivenOffsetInRange_WhenWriting_ThenRecorded()
    {
        var (c, wo, org) = await CookieWriterAsync("r8-fix-ctx");
        var row = await TimeWriteAuditAsync(c, wo, org, "-420000");
        Assert.Equal(-420000, (int)row["client_clock_offset_ms"]!);
    }

    // ------------------------------------------------------------------------------------------------ 8 personal device cap at sign-in

    [Fact] // F8 RED today: the DS4 cap is checked only at registration; a new install beyond the cap still gets tokens and a device row at sign-in
    public async Task F8_GivenUserAtDeviceCap_WhenNewInstallSignsIn_ThenGenericFailureAndNoDeviceRow()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-cap");
        await SetNumberRuleAsync(o, "mobile.security", "max_personal_devices", 1);
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "cap1");
        await R8.MobileSignInAsync(fx, o.Org.Code, u); // the one allowed personal device

        var second = Guid.CreateVersion7();
        Assert.Equal("failed", await SignInStatusAsync(o.Org.Code, u, second));
        Assert.Equal(0L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.mobile_device WHERE install_id = @i", ("i", second))));
    }

    [Fact] // F8 sibling (green today): an EXISTING install of a user at the cap still signs in
    public async Task Sibling_F8_GivenUserAtCap_WhenExistingInstallSignsIn_ThenSignedIn()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-cap");
        await SetNumberRuleAsync(o, "mobile.security", "max_personal_devices", 1);
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "cap2");
        var first = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var again = await R8.MobileSignInAsync(fx, o.Org.Code, u, first.InstallId); // asserts signed_in inside
        Assert.Equal(first.DeviceId, again.DeviceId);
    }

    // ------------------------------------------------------------------------------------------------ 9 refresh skips the IP allow-list

    private static HttpClient FromAddress(TestDatabase fx, string ip)
    {
        var c = R6.Host(fx).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        c.DefaultRequestHeaders.TryAddWithoutValidation(R6.RemoteIpHeader, ip);
        return c;
    }

    [Fact] // F9 RED today: RotateAsync never calls the allow-list check, so a refresh from outside the user's ranges rotates and succeeds
    public async Task F9_GivenUserAllowList_WhenRefreshFromOutside_Then401AndTokenNotRotated()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-ip");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ip1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u); // signed in before any range exists
        await R2.OkJsonAsync(await (await fx.AdminAsync(o)).PostAsync($"/api/v1/users/{u.Id}/ip-ranges", new { range = "203.0.113.0/24", description = "Plant network" }));

        var outside = await FromAddress(fx, Outside).PostAsJsonAsync("/api/v1/mobile/auth/refresh", new { refreshToken = s.RefreshToken, deviceId = s.DeviceId });
        Assert.Equal(HttpStatusCode.Unauthorized, outside.StatusCode);
        Assert.Equal(0L, await SuperCountAsync("SELECT count(*) FROM app.mobile_refresh_token WHERE device_id = @d AND rotated_at IS NOT NULL", ("d", s.DeviceId)));
    }

    [Fact] // F9 sibling (green today): the same refresh from inside the range succeeds
    public async Task Sibling_F9_GivenUserAllowList_WhenRefreshFromInside_ThenOk()
    {
        var o = await R2.OrgAsync(fx, "r8-fix-ip");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ip2");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await R2.OkJsonAsync(await (await fx.AdminAsync(o)).PostAsync($"/api/v1/users/{u.Id}/ip-ranges", new { range = "203.0.113.0/24", description = "Plant network" }));

        var inside = await FromAddress(fx, Inside).PostAsJsonAsync("/api/v1/mobile/auth/refresh", new { refreshToken = s.RefreshToken, deviceId = s.DeviceId });
        Assert.Equal(HttpStatusCode.OK, inside.StatusCode);
    }

    // ------------------------------------------------------------------------------------------------ 10 audit device_id from the authenticated device

    private async Task<(R8.MobileSession S, Guid Wo, Guid Org)> BearerWriterAsync(string key, string userKey)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "fix", x.O.Org.SiteId);
        var wo = await R5aQa.InProgressAsync(fx, x, tec, title: "Bearer audit probe order");
        var u = await R8.EnrolledUserAsync(fx, x.O.Org.OrgId, x.O.Org.Code, userKey); // baseline Technician: execute on every site
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return (s, wo, x.O.Org.OrgId);
    }

    private async Task<JsonObject> BearerTimeAuditAsync(R8.MobileSession s, Guid wo, Guid org, IDictionary<string, string> extra)
    {
        var res = await BearerWithAsync(s.AccessToken, HttpMethod.Post, $"/api/v1/work-orders/{wo}/time", new { hours = 1.0m, note = "QA F10" }, extra);
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"the bearer write succeeds ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
        var id = Guid.Parse((string)(await ApiClient.JsonAsync(res))["id"]!);
        return await AuditRowAsync(org, id);
    }

    [Fact] // F10 RED today: a bearer write stamps the free-text X-Device-Id header into the hash-chained audit row
    public async Task F10_GivenBearerWriteWithSpoofedDeviceHeader_WhenAudited_ThenAuthenticatedInstallIdRecorded()
    {
        var (s, wo, org) = await BearerWriterAsync("r8-fix-dev", "dev1");
        var row = await BearerTimeAuditAsync(s, wo, org, new Dictionary<string, string> { ["X-Device-Id"] = "spoofed-device" });
        Assert.Equal(s.InstallId.ToString("N"), (string?)row["device_id"]);
    }

    [Fact] // F10 sibling, RED today (null recorded): a bearer write with no device header still records the authenticated install id
    public async Task Sibling_F10_GivenBearerWriteWithoutDeviceHeader_WhenAudited_ThenAuthenticatedInstallIdRecorded()
    {
        var (s, wo, org) = await BearerWriterAsync("r8-fix-dev", "dev2");
        var row = await BearerTimeAuditAsync(s, wo, org, new Dictionary<string, string>());
        Assert.Equal(s.InstallId.ToString("N"), (string?)row["device_id"]);
    }
}

/// <summary>
/// Finding 1 at the database floor, "mobile_refresh_token" (Run 8 review fix; MR8-23 idiom): the SECURITY DEFINER purge
/// must stay inside the caller's tenant. NC1_/NC2_ are the owner-context controls proving the purge still WORKS for the
/// organization that runs it (so the isolation assertion in F1 cannot pass by a purge that deletes nothing).
/// </summary>
public sealed class R1aPurgeIsolationTests(TestDatabase fx)
{
    private async Task<ApprovalOrg> DeadTokenOrgAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "purge");
        await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.mobile_refresh_token SET issued_at = now() - interval '12 days', expires_at = now() - interval '11 days',
              revoked_at = now() - interval '10 days', row_version = row_version + 1 WHERE org_id = @o
            """, ("o", o.Org.OrgId));
        return o;
    }

    private async Task<long> RowsOfAsync(Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.mobile_refresh_token WHERE org_id = @o", ("o", org));
    }

    [Fact] // NC1 control: organization C's purge removes C's own dead row
    public async Task NC1_Purge_GivenOwnDeadRow_WhenOwnOrgPurges_ThenRemoved()
    {
        var c = await DeadTokenOrgAsync("r8-fix-purge-c");
        Assert.True(await RowsOfAsync(c.Org.OrgId) > 0); // detector
        await fx.AsAppAsync(c.Org.OrgId, x => Sql.ScalarAsync<int>(x, "SELECT app.purge_mobile_refresh_tokens(1)"), commit: true);
        Assert.Equal(0L, await RowsOfAsync(c.Org.OrgId));
    }

    [Fact] // NC2 control: organization D's dead row (untouched by any other org's purge) is purged when D itself runs the purge
    public async Task NC2_Purge_GivenOtherOrgDeadRow_WhenThatOrgPurges_ThenRemoved()
    {
        var d = await DeadTokenOrgAsync("r8-fix-purge-d");
        Assert.True(await RowsOfAsync(d.Org.OrgId) > 0); // detector
        await fx.AsAppAsync(d.Org.OrgId, x => Sql.ScalarAsync<int>(x, "SELECT app.purge_mobile_refresh_tokens(1)"), commit: true);
        Assert.Equal(0L, await RowsOfAsync(d.Org.OrgId));
    }
}
