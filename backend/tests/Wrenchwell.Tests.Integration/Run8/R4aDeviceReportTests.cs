using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a, the app's device report and the administrator's mode flag (MOB-23 AC1..AC3 server half; K8-57 correcting K8-51:
/// mode is set ONLY by an Administrator (DR-7), the app's own report never carries it and a Mode sent at registration is
/// ignored; the duplicate install keeps the GENERIC refusal, AC3 amended; K8-54a the app now calls these routes). RED FIRST.
/// Routes and bodies (contract P9' in <see cref="R8Push"/>; the rest exists since R1a/R2):
///   PUT  /api/v1/devices/{id}/mode    (devices.administer) {mode: personal|workstation} -> 2xx; audited mobile.device.updated
///        with the old and new mode; another value -> 422; another organization's id -> 404; a technician bearer -> 403
///   PUT  /api/v1/mobile/devices/{id}  {deviceName, osVersion, appVersion, build, unsyncedCount} -> 204; a "mode" field is IGNORED
///   POST /api/v1/mobile/devices       a "mode" in the registration is IGNORED (a new device is personal)
///   POST /api/v1/mobile/sync/runs     {applied, conflicts, rejected, quarantined, withdrawn, unsyncedAfter, appVersion, result}
///   GET  /api/v1/devices              admin list rows {deviceName, platform, appVersion, mode, lastSyncAt, unsyncedCount, status}
/// Not tested: MOB-23-AC1 "secret held in the keystore only" (mobile unit).
/// </summary>
public sealed class R4aDeviceReportTests(TestDatabase fx)
{
    private static string ModeUrl(Guid id) => $"/api/v1/devices/{id}/mode";

    private static JsonObject? Row(JsonObject list, Guid id) =>
        (list["items"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().FirstOrDefault(r => string.Equals((string?)r["id"], id.ToString(), StringComparison.OrdinalIgnoreCase));

    private Task<string> ModeAsync(Guid org, Guid device) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT mode FROM app.mobile_device WHERE id = @d", ("d", device)));

    [Fact] // MOB-23-AC1/AC2 + K8-57: the report stores name, OS, app version, build, unsynced count but NEVER the mode; the admin sets the mode; the list shows all of it
    public async Task MOB23_GivenDeviceReportAdminModeAndSyncRun_WhenListed_ThenDetailsShownAndModeAdminOnly()
    {
        var o = await R2.OrgAsync(fx, "r8-devrep");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "dr1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);

        var put = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Put, $"/api/v1/mobile/devices/{s.DeviceId}",
            new { deviceName = "iPhone 15", osVersion = "18.1", appVersion = "1.2.0", build = "120", unsyncedCount = 3, mode = "workstation" });
        Assert.True((int)put.StatusCode < 300, $"report accepted ({(int)put.StatusCode}: {await put.Content.ReadAsStringAsync()})");
        var row = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT device_name, os_version, app_version, build, last_unsynced_count, mode FROM app.mobile_device WHERE id = @d", ("d", s.DeviceId)));
        Assert.Equal("iPhone 15|18.1|1.2.0|120|3|personal", row.Single()); // the app's "mode" field changed nothing (DR-7)

        var admin = await fx.AdminAsync(o);
        var mode = await admin.PutAsync(ModeUrl(s.DeviceId), new { mode = "workstation" });
        Assert.True((int)mode.StatusCode < 300, $"administrator sets the mode ({(int)mode.StatusCode}: {await mode.Content.ReadAsStringAsync()})");
        Assert.Equal("workstation", await ModeAsync(o.Org.OrgId, s.DeviceId));
        Assert.Contains(await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.device.updated", s.DeviceId),
            e => e.Contains("personal", StringComparison.Ordinal) && e.Contains("workstation", StringComparison.Ordinal));

        Assert.True((await R8.ReportRunAsync(fx, s.AccessToken, 5, 0, 0, 0, 0, 2)).IsSuccessStatusCode, "sync run reported");
        var after = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT (last_sync_at > now() - interval '5 minutes')::text, last_unsynced_count FROM app.mobile_device WHERE id = @d", ("d", s.DeviceId)));
        Assert.Equal("true|2", after.Single()); // MOB-23-AC2

        var listed = Row(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/devices")), s.DeviceId);
        Assert.NotNull(listed);
        Assert.Equal("iPhone 15", (string?)listed!["deviceName"]);
        Assert.Equal("1.2.0", (string?)listed["appVersion"]);
        Assert.Equal("workstation", (string?)listed["mode"]);
        Assert.Equal(2, (int?)listed["unsyncedCount"]);
        Assert.NotNull(listed["lastSyncAt"]);
    }

    [Fact] // K8-57: a Mode sent in the app's registration is ignored - a new device is personal until an administrator says otherwise
    public async Task MOB23_GivenModeInRegistration_WhenRegistered_ThenDeviceStaysPersonal()
    {
        var o = await R2.OrgAsync(fx, "r8-devrep");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "dr4");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u); // registered without a mode
        var again = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, "/api/v1/mobile/devices",
            new { device = R8.Install(s.InstallId, "workstation"), mode = "workstation" }, operationId: Guid.CreateVersion7().ToString());
        Assert.True((int)again.StatusCode < 300, $"repeat registration is idempotent ({(int)again.StatusCode})");
        Assert.Equal("personal", await ModeAsync(o.Org.OrgId, s.DeviceId));

        // control: the administrator route is what changes it (proves the detector can see a change)
        Assert.True((int)(await (await fx.AdminAsync(o)).PutAsync(ModeUrl(s.DeviceId), new { mode = "workstation" })).StatusCode < 300);
        Assert.Equal("workstation", await ModeAsync(o.Org.OrgId, s.DeviceId));
    }

    [Fact] // P9' negatives: unknown mode 422; another organization's administrator 404; a technician bearer 403; a technician cookie 403; anonymous 401
    public async Task MOB23_GivenBadModeOrWrongCaller_WhenSettingMode_Then422_404_403_401()
    {
        var o = await R2.OrgAsync(fx, "r8-devrep");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "dr2");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var admin = await fx.AdminAsync(o);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PutAsync(ModeUrl(s.DeviceId), new { mode = "kiosk" })).StatusCode);
        Assert.Equal("personal", await ModeAsync(o.Org.OrgId, s.DeviceId));
        var other = await fx.AdminAsync(await R2.OrgAsync(fx, "r8-devrep-b"));
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsync(ModeUrl(s.DeviceId), new { mode = "workstation" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Put, ModeUrl(s.DeviceId), new { mode = "workstation" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.TechAsync(o)).PutAsync(ModeUrl(s.DeviceId), new { mode = "workstation" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).PutAsync(ModeUrl(s.DeviceId), new { mode = "workstation" })).StatusCode);
        Assert.Equal("personal", await ModeAsync(o.Org.OrgId, s.DeviceId));
    }

    [Fact] // MOB-23-AC3 as amended by K8-51 (stands under K8-57): a second user with the same install id gets the GENERIC refusal (never 409), the owner is not disclosed, install_conflict is audited
    public async Task MOB23_AC3_GivenDuplicateInstallId_WhenAnotherUserSignsIn_ThenGenericRefusalNo409()
    {
        var o = await R2.OrgAsync(fx, "r8-devrep-dup");
        var owner = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "dd1");
        var other = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "dd2");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, owner);

        var http = R8.Raw(fx);
        var first = await http.PostAsJsonAsync("/api/v1/mobile/auth/sign-in", new { organization = o.Org.Code, email = other.Email, password = fx.Password, device = R8.Install(s.InstallId) });
        Assert.NotEqual(HttpStatusCode.Conflict, first.StatusCode);
        var body = await R8.JsonAsync(first);
        var final = first;
        if ((string?)body["status"] == "mfa_required")
        {
            final = await http.PostAsJsonAsync("/api/v1/mobile/auth/mfa/verify", new { ticket = (string)body["ticket"]!, code = await R8.FreshTotpAsync(fx, other), /* Run 9 Gate 4 K771 (disclosed): fx for the step shift */ device = R8.Install(s.InstallId) });
        }

        var text = await final.Content.ReadAsStringAsync();
        Assert.NotEqual(HttpStatusCode.Conflict, final.StatusCode);
        Assert.DoesNotContain("signed_in", text, StringComparison.Ordinal);
        Assert.DoesNotContain(owner.Email, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Mo Bile dd1", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(await R8Push.AuditAsync(fx, o.Org.OrgId, "security.sign_in_failed"), e => e.Contains("install_conflict", StringComparison.Ordinal));

        // red half (K8-57): the owner's device mode is still changed only by the administrator route
        Assert.True((int)(await (await fx.AdminAsync(o)).PutAsync(ModeUrl(s.DeviceId), new { mode = "workstation" })).StatusCode < 300);
        Assert.Equal("workstation", await ModeAsync(o.Org.OrgId, s.DeviceId));
    }
}
