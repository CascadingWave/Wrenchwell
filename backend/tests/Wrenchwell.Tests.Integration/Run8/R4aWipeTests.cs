using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a, remote wipe on the server (MOB-20 AC1 server half, AC2, AC3; DeviceRegistry spec DR-4, DR-5, DS2, DS7; D26
/// final-sync window 120 s; R8-40 device secret; R8-41). RED FIRST.
/// Routes and bodies (contract P5..P7 in <see cref="R8Push"/>):
///   POST /api/v1/devices/{id}/wipe        (devices.administer) {finalSync: bool, reason} -> 200 {status: "wipe_requested"}
///   POST /api/v1/devices/{id}/cancel-wipe (devices.administer) {reason?}                 -> 200 {status: "active"}; not wipe_requested -> 409
///   GET  /api/v1/mobile/devices/{id}/status  headers X-Device-Id, X-Device-Secret -> 200 {status, finalSync, finalSyncWindowSeconds}
///   POST /api/v1/mobile/devices/{id}/status  same headers {state: wipe_acknowledged|wiped, unsyncedCount} -> 2xx
/// How the status poll authenticates (decided with MOB-20 and D26): by the DEVICE SECRET only (R8-40, DS2), never the bearer,
/// so it keeps working after a revoke (sessions end at revoke) and during the final-sync window; it is a Public route that
/// answers 401 to a wrong or missing secret, is exempt from the 426 version gate by the existing "/status" suffix rule
/// (MobilePipeline.cs VersionGateMiddleware.ExemptSuffixes), and stops working at "wiped" because the secret is retired (DS7).
/// The bearer keeps working while wipe_requested (the final sync replays existing routes inside the window); at wiped the
/// refresh token, bearer and quarantine credential all stop.
/// Not tested here: MOB-20-AC4 (on-device erase - mobile unit + owed device check), the app-side final-sync timer.
/// </summary>
public sealed class R4aWipeTests(TestDatabase fx)
{
    private static string WipeUrl(Guid id) => $"/api/v1/devices/{id}/wipe";

    private static string CancelUrl(Guid id) => $"/api/v1/devices/{id}/cancel-wipe";

    private Task<string?> StatusAsync(Guid org, Guid device) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, "SELECT status FROM app.mobile_device WHERE id = @d", ("d", device)));

    [Fact] // MOB-20-AC1 (server) + DR-4 + DS7: requested -> poll -> final sync allowed -> acknowledged -> wiped; audited at each step; then every credential is dead and server data is kept (AC3)
    public async Task MOB20_AC1_GivenWipeRequested_WhenPolledAcknowledgedAndWiped_ThenStateMachineAuditAndCredentialsDead()
    {
        var o = await R2.OrgAsync(fx, "r8-wipe");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "w1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        Assert.False(string.IsNullOrEmpty(s.DeviceSecret), "detector: the device secret was issued");
        Assert.True((await R8.ReportRunAsync(fx, s.AccessToken, 4, 0, 0, 0, 0, 4)).IsSuccessStatusCode, "a server record the device sent");
        var runsBefore = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.mobile_sync_run WHERE device_id = @d", ("d", s.DeviceId)));

        var admin = await fx.AdminAsync(o);
        var res = await admin.PostAsync(WipeUrl(s.DeviceId), new { finalSync = true, reason = "Phone left the company" });
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"wipe requested ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
        var row = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT status, (wipe_requested_at IS NOT NULL)::text, wipe_requested_by::text, coalesce(wipe_final_sync_window_s, -1) FROM app.mobile_device WHERE id = @d", ("d", s.DeviceId)));
        Assert.Equal($"wipe_requested|true|{o.Org.AdminId}|120", row.Single());
        Assert.Contains(await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.device.wipe_requested", s.DeviceId), e => e.Contains("Phone left the company", StringComparison.Ordinal));
        Assert.Empty(await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.device.wipe_confirmed", s.DeviceId)); // K8-57: only the device's "wiped" report confirms

        // the app learns of it through the device-secret poll
        var poll = await R2.OkJsonAsync(await R8Push.StatusPollAsync(fx, s.DeviceId, s.DeviceSecret));
        Assert.Equal("wipe_requested", (string?)poll["status"]);
        Assert.True((bool?)poll["finalSync"] == true);
        Assert.Equal(120, (int?)poll["finalSyncWindowSeconds"]);
        // final sync inside the window: the bearer and the quarantine intake still work
        Assert.Equal(HttpStatusCode.OK, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config")).StatusCode);
        Assert.True((await R8.QuarantineIntakeAsync(fx, s.DeviceId, s.DeviceSecret,
            R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = "QA final held note" }))).IsSuccessStatusCode, "intake during the final sync");

        var ack = await R8Push.StatusReportAsync(fx, s.DeviceId, s.DeviceSecret, "wipe_acknowledged", 0);
        Assert.True((int)ack.StatusCode < 300, $"acknowledged ({(int)ack.StatusCode})");
        Assert.Equal("wipe_acknowledged", await StatusAsync(o.Org.OrgId, s.DeviceId));
        Assert.NotEmpty(await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.device.wipe_acknowledged", s.DeviceId));
        Assert.Empty(await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.device.wipe_confirmed", s.DeviceId)); // not before the erase is confirmed

        var wiped = await R8Push.StatusReportAsync(fx, s.DeviceId, s.DeviceSecret, "wiped", 0);
        Assert.True((int)wiped.StatusCode < 300, $"wiped confirmed ({(int)wiped.StatusCode})");
        Assert.Equal("wiped", await StatusAsync(o.Org.OrgId, s.DeviceId));
        Assert.NotEmpty(await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.device.wipe_confirmed", s.DeviceId));
        Assert.Equal(1L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.mobile_device WHERE id = @d AND secret_hash IS NULL", ("d", s.DeviceId))));

        // every credential of the wiped device is dead
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.RefreshAsync(fx, s.RefreshToken, s.DeviceId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/config")).StatusCode);
        var intake = await R8.QuarantineIntakeAsync(fx, s.DeviceId, s.DeviceSecret, R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = "after wipe" }));
        Assert.Equal(HttpStatusCode.Unauthorized, intake.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8Push.StatusPollAsync(fx, s.DeviceId, s.DeviceSecret)).StatusCode);

        // MOB-20-AC3: the server keeps every record the device sent; the device row is retired, never deleted
        Assert.Equal(runsBefore, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.mobile_sync_run WHERE device_id = @d", ("d", s.DeviceId))));
        Assert.True(await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.sync_quarantine_item WHERE device_id = @d", ("d", s.DeviceId))) >= 1);
    }

    [Fact] // MOB-20-AC2 + DR-5: an unreachable device with 7 unsent entries - "Wipe now (loss accepted, logged)" records the count and the reason; the poll tells the app to skip the final sync
    public async Task MOB20_AC2_GivenUnreachableDeviceWithSeven_WhenWipeNow_ThenCountAndReasonLogged()
    {
        var o = await R2.OrgAsync(fx, "r8-wipe");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "w2");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        Assert.True((await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Put, $"/api/v1/mobile/devices/{s.DeviceId}", new { unsyncedCount = 7 })).IsSuccessStatusCode);
        var admin = await fx.AdminAsync(o);
        var detail = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/devices/{s.DeviceId}"));
        Assert.Contains("7", detail.ToJsonString(), StringComparison.Ordinal); // the admin sees the last known unsynced count

        // negative: no reason -> 422 and nothing changes
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsync(WipeUrl(s.DeviceId), new { finalSync = false, reason = "" })).StatusCode);
        Assert.Equal("active", await StatusAsync(o.Org.OrgId, s.DeviceId));

        var res = await admin.PostAsync(WipeUrl(s.DeviceId), new { finalSync = false, reason = "Phone fell in the river" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        // K8-57 (3) / DR-5: "wipe now" is a wipe_requested event carrying finalSync false, the count and the reason - never wipe_confirmed
        var requested = await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.device.wipe_requested", s.DeviceId);
        var entry = Assert.Single(requested);
        Assert.Contains("Phone fell in the river", entry, StringComparison.Ordinal);
        Assert.Matches(@"(?i)""final_?sync""\s*:\s*false", entry);
        Assert.Matches(@"(?i)""(last_?)?unsynced(_?count)?""\s*:\s*7\b", entry);
        Assert.Empty(await R8Push.AuditAsync(fx, o.Org.OrgId, "mobile.device.wipe_confirmed", s.DeviceId));
        var poll = await R2.OkJsonAsync(await R8Push.StatusPollAsync(fx, s.DeviceId, s.DeviceSecret));
        Assert.Equal("wipe_requested", (string?)poll["status"]);
        Assert.True((bool?)poll["finalSync"] == false, "wipe now: the app erases without waiting for a final sync");
    }

    [Fact] // "Wait" / cancel: cancel-wipe returns the device to active (poll ok); cancelling an active device is 409; an acknowledged wipe cannot be cancelled
    public async Task MOB20_GivenWipeRequested_WhenCancelled_ThenActiveAndPollOk()
    {
        var o = await R2.OrgAsync(fx, "r8-wipe");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "w3");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var admin = await fx.AdminAsync(o);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync(CancelUrl(s.DeviceId), new { reason = "nothing to cancel" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync(WipeUrl(s.DeviceId), new { finalSync = true, reason = "Mistaken report" })).StatusCode);
        var cancel = await admin.PostAsync(CancelUrl(s.DeviceId), new { reason = "Phone found" });
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, $"cancel ({(int)cancel.StatusCode})");
        Assert.Equal("active", await StatusAsync(o.Org.OrgId, s.DeviceId));
        Assert.Equal("ok", (string?)(await R2.OkJsonAsync(await R8Push.StatusPollAsync(fx, s.DeviceId, s.DeviceSecret)))["status"]);

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync(WipeUrl(s.DeviceId), new { finalSync = true, reason = "Second report" })).StatusCode);
        Assert.True((int)(await R8Push.StatusReportAsync(fx, s.DeviceId, s.DeviceSecret, "wipe_acknowledged", 0)).StatusCode < 300);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync(CancelUrl(s.DeviceId), new { reason = "too late" })).StatusCode);
    }

    [Fact] // DeviceRegistry 4 / R8-40: the poll works for a REVOKED device (answers revoked); a wrong or missing secret is 401; the poll returns no tenant data
    public async Task MOB20_GivenRevokedDevice_WhenPolled_ThenRevokedAndWrongSecret401()
    {
        var o = await R2.OrgAsync(fx, "r8-wipe");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "w4");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await R8.DeviceRevokeAsync(fx, await fx.AdminAsync(o), s.DeviceId, "QA revoke then poll");

        var poll = await R8Push.StatusPollAsync(fx, s.DeviceId, s.DeviceSecret);
        var text = await poll.Content.ReadAsStringAsync();
        Assert.True(poll.StatusCode == HttpStatusCode.OK, $"a revoked device may poll ({(int)poll.StatusCode}: {text})");
        Assert.Equal("revoked", (string?)System.Text.Json.Nodes.JsonNode.Parse(text)!["status"]);
        Assert.DoesNotContain(u.Email, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(o.Org.Code, text, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.Unauthorized, (await R8Push.StatusPollAsync(fx, s.DeviceId, s.DeviceSecret + "x")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8Push.StatusPollAsync(fx, s.DeviceId, null)).StatusCode);
        // the acknowledgement route refuses a wrong secret and a bogus state
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8Push.StatusReportAsync(fx, s.DeviceId, "nope", "wiped", 0)).StatusCode);
    }

    [Fact] // access: technician 403, anonymous 401, another organization's administrator 404 (wipe and cancel), unknown id 404; an unrequested acknowledgement is refused
    public async Task MOB20_GivenNonAdminsAndOtherOrg_WhenWiping_Then403_401_404()
    {
        var o = await R2.OrgAsync(fx, "r8-wipe");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "w5");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var tech = await fx.TechAsync(o);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsync(WipeUrl(s.DeviceId), new { finalSync = true, reason = "not mine to wipe" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).PostAsync(WipeUrl(s.DeviceId), new { finalSync = true, reason = "anon" })).StatusCode);
        var other = await fx.AdminAsync(await R2.OrgAsync(fx, "r8-wipe-b"));
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync(WipeUrl(s.DeviceId), new { finalSync = true, reason = "cross-org" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync(CancelUrl(s.DeviceId), new { reason = "cross-org" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await fx.AdminAsync(o)).PostAsync(WipeUrl(Guid.CreateVersion7()), new { finalSync = true, reason = "unknown id" })).StatusCode);
        Assert.Equal("active", await StatusAsync(o.Org.OrgId, s.DeviceId));

        // an acknowledgement nobody asked for changes nothing
        var stray = await R8Push.StatusReportAsync(fx, s.DeviceId, s.DeviceSecret, "wiped", 0);
        Assert.True(stray.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, $"unrequested wipe report refused ({(int)stray.StatusCode})");
        Assert.Equal("active", await StatusAsync(o.Org.OrgId, s.DeviceId));
    }
}
