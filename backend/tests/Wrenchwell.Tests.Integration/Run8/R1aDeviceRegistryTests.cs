using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// PLT-62 device registry and revoke (D14, D15, D35, R8-07; DeviceRegistry spec sections 4, 5). RED until the
/// registry exists. Registration happens at mobile sign-in (DR-1); assumptions A2/A5 in <see cref="R8"/>.
/// </summary>
public sealed class R1aDeviceRegistryTests(TestDatabase fx)
{
    private static JsonObject[] Items(JsonObject body) =>
        (body["items"] as JsonArray ?? body["devices"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();

    [Fact] // PLT-62-AC1: the registry lists native devices and browser sessions with their columns and no secret material
    public async Task PLT62_AC1_GivenDeviceAndBrowserSession_WhenAdminLists_ThenBothKindsShownWithoutSecrets()
    {
        var o = await R2.OrgAsync(fx, "r8-registry");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "reg1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u); // registers the native device; u.Web holds a browser session
        var admin = await fx.AdminAsync(o);

        var res = await admin.GetAsync("/api/v1/devices");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await ApiClient.JsonAsync(res);
        var rows = Items(body);
        Assert.True(rows.Length >= 2, "at least the native device and one browser session are listed");
        var native = rows.FirstOrDefault(r => (string?)r["deviceName"] is { } n && n.StartsWith("QA Pixel", StringComparison.Ordinal));
        Assert.True(native is not null, "the registered native device is listed by its reported name");
        foreach (var key in new[] { "platform", "appVersion", "status" }) Assert.True(native!.ContainsKey(key), $"the row carries {key}");

        var text = body.ToJsonString();
        Assert.DoesNotContain("secret_hash", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(s.AccessToken, text, StringComparison.Ordinal);
        if (s.DeviceSecret is { } secret) Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
    }

    [Fact] // PLT-62-AC2: revoke is immediate (next call 401), family revoked, audited with the reason, server rows untouched
    public async Task PLT62_AC2_GivenLiveDevice_WhenRevoked_ThenImmediate401AuditedAndDataKept()
    {
        var o = await R2.OrgAsync(fx, "r8-registry");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "reg2");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var ok = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode); // detector control: the token worked before the revoke

        var admin = await fx.AdminAsync(o);
        var revoke = await admin.PostAsync($"/api/v1/devices/{s.DeviceId}/revoke", new { reason = "Phone lost on site 4" });
        Assert.True((int)revoke.StatusCode < 300, $"revoke accepted ({(int)revoke.StatusCode})");

        var after = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        var refresh = await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);

        var audited = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT to_jsonb(e)::text FROM audit.audit_event e WHERE action = 'mobile.device.revoked' ORDER BY occurred_at DESC LIMIT 1"));
        Assert.NotEmpty(audited);
        Assert.Contains("Phone lost on site 4", audited[0], StringComparison.Ordinal);

        // the device row is retired, never deleted
        Assert.Equal(1L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.mobile_device WHERE install_id = @i AND status = 'revoked'", ("i", s.InstallId))));
    }

    [Fact] // PLT-62-AC3: Technician and Planner get 403; another organization's Administrator gets 404 for the device id
    public async Task PLT62_AC3_GivenNonAdminsAndOtherOrg_WhenCalling_Then403And404()
    {
        var o = await R2.OrgAsync(fx, "r8-registry");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "reg3");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);

        var tech = await fx.TechAsync(o);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync("/api/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsync($"/api/v1/devices/{s.DeviceId}/revoke", new { reason = "nope" })).StatusCode);

        var other = await R2.OrgAsync(fx, "r8-registry-b");
        var otherAdmin = await fx.AdminAsync(other);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.GetAsync($"/api/v1/devices/{s.DeviceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.PostAsync($"/api/v1/devices/{s.DeviceId}/revoke", new { reason = "cross-org" })).StatusCode);
    }

    [Fact] // PLT-62-AC4: a device last synced 15 days ago is flagged Stale (rule mobile.device.stale_days, default 14)
    public async Task PLT62_AC4_GivenDeviceSilent15Days_WhenListed_ThenStaleFlag()
    {
        var o = await R2.OrgAsync(fx, "r8-registry");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "reg4");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.mobile_device SET last_sync_at = now() - interval '15 days', last_seen_at = now() - interval '15 days' WHERE install_id = @i", ("i", s.InstallId));

        var admin = await fx.AdminAsync(o);
        var body = await ApiClient.JsonAsync(await admin.GetAsync("/api/v1/devices"));
        var row = Items(body).FirstOrDefault(r => string.Equals((string?)r["id"], s.DeviceId.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.True(row is not null, "the aged device is listed");
        var flagged = (bool?)row!["stale"] == true || row.ToJsonString().Contains("Stale", StringComparison.Ordinal);
        Assert.True(flagged, "the row carries the Stale flag");
    }
}
