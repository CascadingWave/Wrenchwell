using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a, the device settings endpoints (MR8-21 server routes, PLT-19-R8-AC3, R8-44, K8-49, K8-10 clamps, DS3) and the
/// mobile session values they drive (PLT-19-R8 / R8-44: access 15 minutes fixed, refresh idle and absolute from mobile.security).
/// RED FIRST. Routes and bodies (contract P4 in <see cref="R8Push"/>):
///   GET /api/v1/devices/settings  (devices.administer) -> {horizonDays, storageLimitMb, offlineSignInHours, autoLockSeconds,
///       pinFailures, workstationIdleMinutes, finalSyncWindowSeconds, uploadQuotaMbPerDay, refreshIdleDays, refreshAbsoluteDays,
///       accessMinutes} - the effective CLAMPED values
///   PUT /api/v1/devices/settings  (devices.administer) {any subset of the names above} -> 200 {status, versionId} (a mobile.*
///       RULE DRAFT); out of bounds -> 422 with the bound stated; approved through the existing
///       POST /api/v1/rules/versions/{versionId}/approve by a different person.
/// Bounds (code clamps, MobileConfigService.cs:17-25 and MobileAuth.cs:37-40; K8-10): offline 1..336 h, auto-lock 30..900 s,
/// PIN failures 3..10, workstation idle 1..30 min, final sync 30..600 s, horizon 1..30 d, refresh idle 1..30 d, absolute 1..60 d.
/// Not tested: PLT-19-R8-AC1 (the cellular warning is screen text - frontend/E2E).
/// </summary>
public sealed class R4aDeviceSettingsTests(TestDatabase fx)
{
    private static string? VersionId(JsonObject body) => (string?)body["versionId"] ?? (string?)body["id"];

    private async Task ApproveRuleAsync(ApprovalOrg o, string versionId)
    {
        var res = await (await fx.Admin2Async(o)).PostAsync($"/api/v1/rules/versions/{versionId}/approve", new { reason = "QA approve device settings" });
        Assert.True((int)res.StatusCode < 300, $"second administrator approves the draft ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
    }

    [Fact] // MR8-21 server: GET answers the effective seeded values; technicians 403; anonymous 401
    public async Task MR821_GivenSeededRules_WhenSettingsRead_ThenEffectiveValuesAndAccess()
    {
        var o = await R2.OrgAsync(fx, "r8-devset-read");
        var body = await R2.OkJsonAsync(await (await fx.AdminAsync(o)).GetAsync(R8Push.DeviceSettings));
        Assert.Equal(7, (int?)body["horizonDays"]);
        Assert.Equal(48, (int?)body["offlineSignInHours"]);
        Assert.Equal(5, (int?)body["workstationIdleMinutes"]);
        Assert.Equal(120, (int?)body["finalSyncWindowSeconds"]);
        Assert.Equal(14, (int?)body["refreshIdleDays"]);
        Assert.Equal(30, (int?)body["refreshAbsoluteDays"]);
        Assert.Equal(15, (int?)body["accessMinutes"]); // fixed, shown read-only (R8-44)

        var tech = await fx.TechAsync(o);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync(R8Push.DeviceSettings)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PutAsync(R8Push.DeviceSettings, new { horizonDays = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync(R8Push.DeviceSettings)).StatusCode);
    }

    [Theory] // PLT-19-R8-AC3 (+ K8-49 save-time refusal): every out-of-range value is refused 422 and the bound is stated; nothing is drafted
    [InlineData("refreshIdleDays", 90, "30")]
    [InlineData("refreshIdleDays", 0, "1")]
    [InlineData("refreshAbsoluteDays", 61, "60")]
    [InlineData("workstationIdleMinutes", 31, "30")]
    [InlineData("workstationIdleMinutes", 0, "1")]
    [InlineData("offlineSignInHours", 337, "336")]
    [InlineData("horizonDays", 31, "30")]
    [InlineData("finalSyncWindowSeconds", 601, "600")]
    [InlineData("autoLockSeconds", 29, "30")]
    [InlineData("pinFailures", -1, "3")]
    public async Task PLT19R8_AC3_GivenOutOfRange_WhenSaved_Then422WithBound(string field, int value, string bound)
    {
        var o = await R2.OrgAsync(fx, "r8-devset-bounds");
        var admin = await fx.AdminAsync(o);
        var drafts = () => fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM rules.rule_set WHERE name LIKE 'mobile.%' AND org_id IS NOT NULL"));
        var before = await drafts();
        var res = await admin.PutAsync(R8Push.DeviceSettings, new Dictionary<string, object> { [field] = value });
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity, $"{field}={value}: expected 422, got {(int)res.StatusCode}: {text}");
        Assert.Contains(bound, text, StringComparison.Ordinal);
        Assert.Equal(before, await drafts());
    }

    [Fact] // negative: a malformed value (text for a number) is refused, not stored
    public async Task MR821_GivenMalformedValue_WhenSaved_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "r8-devset-bounds");
        var res = await (await fx.AdminAsync(o)).PutAsync(R8Push.DeviceSettings, new { refreshIdleDays = "fourteen" });
        Assert.True(res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, $"malformed refused ({(int)res.StatusCode})");
    }

    [Fact] // PLT-19-R8 / R8-44 / DS3: a saved value is a rule draft the drafter cannot approve; once a second person approves, a NEW mobile session follows it (access stays 15 min)
    public async Task PLT19R8_GivenApprovedRefreshValues_WhenSigningIn_ThenSessionFollowsRulesAndAccessFixed()
    {
        var o = await R2.OrgAsync(fx, "r8-devset-session");
        var ada = await fx.AdminAsync(o);
        var put = await R2.OkJsonAsync(await ada.PutAsync(R8Push.DeviceSettings, new { refreshIdleDays = 20, refreshAbsoluteDays = 45 }));
        var versionId = VersionId(put);
        Assert.False(string.IsNullOrEmpty(versionId), "the save is a rule draft with a version id");
        var self = await ada.PostAsync($"/api/v1/rules/versions/{versionId}/approve", new { reason = "self" });
        Assert.True(self.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, $"the drafter cannot approve ({(int)self.StatusCode})");
        await ApproveRuleAsync(o, versionId!);

        var read = await R2.OkJsonAsync(await ada.GetAsync(R8Push.DeviceSettings));
        Assert.Equal(20, (int?)read["refreshIdleDays"]);
        Assert.Equal(45, (int?)read["refreshAbsoluteDays"]);

        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ds1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var now = DateTimeOffset.UtcNow;
        var access = DateTimeOffset.Parse((string)s.MfaBody["accessExpiresAt"]!, System.Globalization.CultureInfo.InvariantCulture);
        var refresh = DateTimeOffset.Parse((string)s.MfaBody["refreshExpiresAt"]!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange((access - now).TotalMinutes, 13, 16);
        Assert.InRange((refresh - now).TotalDays, 19.9, 20.1);
        var absolute = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<DateTime>(c,
            "SELECT absolute_expires_at FROM app.session WHERE mobile_device_id = @d AND ended_at IS NULL ORDER BY started_at DESC LIMIT 1", ("d", s.DeviceId)));
        Assert.InRange((new DateTimeOffset(DateTime.SpecifyKind(absolute, DateTimeKind.Utc)) - now).TotalDays, 44.9, 45.1);
    }

    [Fact] // K8-49 backstop: a value that reached the rules some other way (raw rules API, above the bound) still clamps on read
    public async Task MR821_GivenOutOfBoundRuleApprovedElsewhere_WhenSettingsRead_ThenClamped()
    {
        var o = await R2.OrgAsync(fx, "r8-devset-clamp");
        var ada = await fx.AdminAsync(o);
        var today = await fx.TodayAsync(o.Org.OrgId);
        var draft = await R2.OkJsonAsync(await ada.PostAsync("/api/v1/rules/drafts", new
        {
            name = "mobile.security", effectiveFrom = today.ToString("yyyy-MM-dd"), sourceCitation = "QA raw draft above the bound",
            values = new[] { new { key = "refresh_idle_days", number = 90m }, new { key = "workstation_idle_minutes", number = 120m } },
        }));
        await ApproveRuleAsync(o, ((string?)draft["id"] ?? (string?)draft["versionId"])!);

        var read = await R2.OkJsonAsync(await ada.GetAsync(R8Push.DeviceSettings));
        Assert.Equal(30, (int?)read["refreshIdleDays"]);
        Assert.Equal(30, (int?)read["workstationIdleMinutes"]);
    }
}
