using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4b (QA Engineer, tests first, RED): the ADDITIVE read fields ruled in K8-62(7) so the admin web screens are usable
/// (MR8-21): GET /api/v1/devices/quarantine rows gain deviceName, kind and a short recordLabel (an administrator must see WHAT
/// they accept) and never carry the device secret or the envelope credential; GET /api/v1/sync-conflicts rows gain
/// workOrderNumber; GET /api/v1/notifications/preferences gains a boolean pushEnabled following the organization's push setting
/// (the client must not parse the pushNote sentence). Fields are reached by JSON name, so this compiles before the DTOs change.
/// Red reason today: QuarantineItemRow has no DeviceName / RecordLabel, SyncConflictRow has no WorkOrderNumber and
/// PreferencesView has no PushEnabled (MobileSyncContracts.cs, NotificationContracts.cs) - the fields are absent from the JSON.
/// </summary>
public sealed class R4bDtoTests(TestDatabase fx)
{
    private sealed record Tech(WoQa.Ctx X, R8.MobileUser U, R3bQa.U Web, R8.MobileSession S);

    private async Task<Tech> TechAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "tec", WoQa.Roles("TEC"), null);
        var web = new R3bQa.U(u.Id, u.Web, "Mo Bile tec", u.Email);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, u, web, s);
    }

    private static string Op() => Guid.CreateVersion7().ToString();

    private static async Task<string> WoNumberAsync(Tech t, Guid wo)
    {
        var number = (string?)(await R2.OkJsonAsync(await t.X.Admin.GetAsync($"/api/v1/work-orders/{wo}")))["number"];
        Assert.False(string.IsNullOrWhiteSpace(number), "the work order has a number");
        return number!;
    }

    [Fact] // K8-62(7): a held row names the device, the entry kind and the record it belongs to; no secret or credential is listed
    public async Task K862_GivenAHeldTimeEntry_WhenTheQuarantineIsListed_ThenDeviceNameKindAndRecordLabelAndNoSecret()
    {
        var t = await TechAsync("r8-r4b-q1");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "Held label probe order");
        var number = await WoNumberAsync(t, wo);
        var op = Guid.CreateVersion7();
        var intake = await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, t.S.DeviceSecret,
            R8.Envelope(op, "time_entry", "POST", $"/api/v1/work-orders/{wo}/time", new { id = op, hours = 0.5m, note = "Held label probe" }));
        Assert.True(intake.IsSuccessStatusCode, $"intake accepts the envelope ({(int)intake.StatusCode}: {await intake.Content.ReadAsStringAsync()})");

        var res = await t.X.Admin.GetAsync("/api/v1/devices/quarantine");
        var text = await res.Content.ReadAsStringAsync();
        var row = (await R2.OkJsonAsync(res))["items"]!.AsArray().Select(i => i!.AsObject()).Single(i => (string?)i["status"] == "held" && (string?)i["kind"] == "time_entry");

        var device = await R2.OkJsonAsync(await t.X.Admin.GetAsync($"/api/v1/devices/{t.S.DeviceId}"));
        var deviceName = (string?)device["row"]!["deviceName"];
        Assert.False(string.IsNullOrWhiteSpace(deviceName), "the registry knows the device name");
        Assert.True(row.ContainsKey("deviceName"), "the row carries deviceName");
        Assert.Equal(deviceName, (string?)row["deviceName"]);
        Assert.Equal("time_entry", (string?)row["kind"]);
        Assert.True(row.ContainsKey("recordLabel"), "the row carries recordLabel");
        var label = (string?)row["recordLabel"];
        Assert.False(string.IsNullOrWhiteSpace(label), "the record label is filled");
        Assert.Contains(number, label!, StringComparison.Ordinal); // WHAT the entry belongs to: the work order number
        Assert.True(label!.Length <= 200, "a SHORT label");

        Assert.False(string.IsNullOrEmpty(t.S.DeviceSecret), "the device holds a secret");
        Assert.DoesNotContain(t.S.DeviceSecret!, text, StringComparison.Ordinal);
        foreach (var forbidden in new[] { "deviceSecret", "secret", "credential", "X-Device-Secret" })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // K8-62(7): a conflict on a work order carries that order's number
    public async Task K862_GivenAWorkOrderConflict_WhenListed_ThenTheRowCarriesTheWorkOrderNumber()
    {
        var t = await TechAsync("r8-r4b-c1");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "Conflict number probe order");
        var number = await WoNumberAsync(t, wo);
        var raise = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/conflicts",
            new { recordType = "work_order", recordId = wo, field = "priority", deviceValue = "high", serverValue = "medium" }, operationId: Op());
        Assert.True(raise.IsSuccessStatusCode, $"the conflict is raised ({(int)raise.StatusCode}: {await raise.Content.ReadAsStringAsync()})");

        var planner = await R3bQa.UserAsync(fx, t.X, "PLN", "plan", t.X.O.Org.SiteId);
        var row = (await R2.OkJsonAsync(await planner.Client.GetAsync("/api/v1/sync-conflicts")))["items"]!.AsArray()
            .Select(i => i!.AsObject()).Single(i => (string?)i["recordId"] == wo.ToString());
        Assert.True(row.ContainsKey("workOrderNumber"), "the row carries workOrderNumber");
        Assert.Equal(number, (string?)row["workOrderNumber"]);
    }

    [Fact] // K8-62 bounds ruling: GET /devices/settings carries bounds keyed by field {min, max, unit} from MobileSettingBounds (MobileContracts.cs:92-101)
    public async Task K862_GivenTheSettings_WhenRead_ThenBoundsComeFromMobileSettingBounds()
    {
        var o = await R2.OrgAsync(fx, "r8-r4b-bounds");
        var admin = await fx.AdminAsync(o);
        var view = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/devices/settings"));
        Assert.True(view.ContainsKey("bounds"), "the settings view carries bounds");
        var bounds = view["bounds"]!.AsObject();
        void Bound(string field, int min, int max, string unit)
        {
            Assert.True(bounds.ContainsKey(field), $"bounds.{field}");
            var b = bounds[field]!.AsObject();
            Assert.Equal(min, (int)b["min"]!);
            Assert.Equal(max, (int)b["max"]!);
            Assert.Equal(unit, (string?)b["unit"]);
        }

        // the values of MobileSettingBounds, read from the source of truth (not restated from a mockup)
        Bound("refreshIdleDays", 1, 30, "days");
        Bound("refreshAbsoluteDays", 1, 60, "days");
        Bound("autoLockSeconds", 30, 900, "seconds");
        Bound("uploadQuotaMbPerDay", 50, 4096, "megabytes");
        // and they are the SAME table the save-time refusal uses (no second copy can drift)
        foreach (var s in Wrenchwell.Modules.Mobile.Contracts.MobileSettingBounds.All)
        {
            Bound(s.Field, s.Min, s.Max, s.Unit);
        }
    }

    [Fact] // K8-62(7): the preferences view carries a boolean pushEnabled that follows the organization's push setting
    public async Task K862_GivenPushOffThenOn_WhenPreferencesAreRead_ThenPushEnabledFollowsTheOrganization()
    {
        var o = await R2.OrgAsync(fx, "r8-r4b-pe");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "pe1");

        var off = await R2.OkJsonAsync(await u.Web.GetAsync("/api/v1/notifications/preferences"));
        Assert.True(off.ContainsKey("pushEnabled"), "the view carries pushEnabled");
        Assert.Equal(System.Text.Json.JsonValueKind.False, off["pushEnabled"]!.GetValueKind());

        await R8Push.EnablePushAsync(fx, o);
        var on = await R2.OkJsonAsync(await u.Web.GetAsync("/api/v1/notifications/preferences"));
        Assert.Equal(System.Text.Json.JsonValueKind.True, on["pushEnabled"]!.GetValueKind());
    }
}
