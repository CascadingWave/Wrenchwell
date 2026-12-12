using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a, badge sign-in on the device and the IP allow-list on every mobile session-issuing path (PLT-53-R8 AC1..AC3
/// server half, MOB-22-AC3, PLT-19-R8-AC2; rulings R8-43, R8-44, K8-47 lockout reuses the web threshold +
/// security/badge.lockout_minutes, K8-48 no rotation interval and pre-use routes instead of a DVR). RED FIRST.
/// Route and body (contract P8 in <see cref="R8Push"/>):
///   POST /api/v1/mobile/auth/badge (Public, throttled) {organization, code, pin, device: {installId, platform, deviceName,
///        osVersion, appVersion, build, mode}} -> 200 {status: "signed_in", tokens: {accessToken, ..., deviceId}};
///        every refusal -> 401 with the web badge's generic detail "We could not sign you in with that badge."; a locked badge
///        -> 423 (or the generic 401), never tokens.
/// The session carries ONLY the Operator and Driver grants (TenantProvisioning.cs:67-69: assets view, meters view/create,
/// requests view/create, comments view, checklists execute).
/// Not tested: PLT-53-R8-AC4 (late report: MOB-10 is covered by the R3 offline flags), the PIN rotation prompt (K8-48: no
/// interval exists - RS ruling pending), the workstation idle timer (mobile).
/// </summary>
public sealed class R4aMobileBadgeTests(TestDatabase fx)
{
    private const string Pin = "2580";

    private async Task<(ApprovalOrg O, Guid Operator, string Code)> OperatorAsync(string key, string who)
    {
        var o = await R2.OrgAsync(fx, key);
        var op = await fx.OperatorAsync(o.Org.OrgId, "Olive Operator " + who, $"op-{who}@{o.Org.Code}.test");
        var code = await R5Labels.IssueBadgeAsync(await fx.AdminAsync(o), op, Pin);
        return (o, op, code);
    }

    private static async Task<string> SignedInAccessAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"mobile badge sign-in answers 200 (got {(int)res.StatusCode}: {text})");
        var body = (JsonNode.Parse(text) as JsonObject)!;
        Assert.Equal("signed_in", (string?)body["status"]);
        return (string)body["tokens"]!["accessToken"]!;
    }

    [Fact] // PLT-53-R8-AC1 + AC3: badge + PIN signs the operator in on the device with the LIMITED action set; approve/export/administer and work order access are 403
    public async Task PLT53R8_AC1_AC3_GivenBadgeAndPin_WhenSignedIn_ThenLimitedActionSetOnly()
    {
        var (o, op, code) = await OperatorAsync("r8-badge", "a1");
        var access = await SignedInAccessAsync(await R8Push.MobileBadgeAsync(R8.Raw(fx), o.Org.Code, code, Pin));
        Assert.Equal(1L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.session WHERE user_id = @u AND kind = 'mobile' AND mobile_device_id IS NOT NULL AND ended_at IS NULL", ("u", op))));

        // allowed: own requests (requests.view) and the pre-use list for "my day" (K8-48; K8-57: scheduling.view OR checklists.execute)
        Assert.Equal(HttpStatusCode.OK, (await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/requests/?mine=1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/mobile/preuse")).StatusCode); // K8-58: the device list
        // refused: work orders (no work_orders access, no execute), export, administer
        Assert.Equal(HttpStatusCode.Forbidden, (await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/work-orders")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/requests/export.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R8.BearerAsync(fx, access, HttpMethod.Get, R8Push.PushSettings)).StatusCode);
    }

    // Developer amendment (K8-58, disclosed): the operator's list moved to the bearer-only GET /api/v1/mobile/preuse, which
    // declares exactly checklists.execute; the web list keeps its Run 4 rule (scheduling.view) and its structural pin.
    [Fact] // K8-58: Storeroom (neither scheduling.view nor checklists.execute) is refused on the web list AND the device list
    public async Task PLT53R8_GivenNeitherSchedulingViewNorChecklistsExecute_WhenPreuseListed_Then403()
    {
        var o = await R2.OrgAsync(fx, "r8-badge");
        var store = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "st1", role: "Storeroom");
        Assert.Equal(HttpStatusCode.Forbidden, (await store.Web.GetAsync("/api/v1/scheduling/inspections/preuse")).StatusCode);
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, store);
        Assert.Equal(HttpStatusCode.Forbidden, (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/preuse")).StatusCode);
        // control: the badge operator (checklists.execute, no scheduling.view) is allowed - the 403 above is the grant rule, not a dead route
        var op = await fx.OperatorAsync(o.Org.OrgId, "Olive Operator st1", $"op-st1@{o.Org.Code}.test");
        var code = await R5Labels.IssueBadgeAsync(await fx.AdminAsync(o), op, Pin);
        var access = await SignedInAccessAsync(await R8Push.MobileBadgeAsync(R8.Raw(fx), o.Org.Code, code, Pin));
        Assert.Equal(HttpStatusCode.OK, (await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/mobile/preuse")).StatusCode);
    }

    [Fact] // PLT-53-R8-AC1 (K8-58): the operator's device list is NOT empty-but-200 - a due pre-use check at their site is IN it
    public async Task PLT53R8_AC1_GivenDuePreuseCheckAtTheirSite_WhenOperatorListsOnTheDevice_ThenTheCheckIsListed()
    {
        var c = await Run4.R3Pm.CtxAsync(fx, "r8-badge-preuse");
        await Run4.R5Ins.AllDaysWorkingAsync(c.Admin, c.Site);
        var asset = await Run4.R3Pm.NewAssetAsync(c);
        var pm = await Run4.R5Ins.PreusePmAsync(c, asset, await Run4.R5Ins.PreuseChecklistAsync(c));
        await Run4.R3Pm.SweepAsync(c.Org);
        // the control: the admin's web list shows the check, so the device list below is compared against a real row
        var web = await Run4.R5Ins.PreuseListOkAsync(c.Admin);
        Assert.Contains(web, x => (string?)x["pmScheduleId"] == pm.ToString() || (string?)x["assetId"] == asset.ToString());

        var op = await fx.OperatorAsync(c.Org, "Olive Operator pre", $"op-pre@{c.X.O.Org.Code}.test");
        var code = await R5Labels.IssueBadgeAsync(await fx.AdminAsync(c.X.O), op, Pin);
        var access = await SignedInAccessAsync(await R8Push.MobileBadgeAsync(R8.Raw(fx), c.X.O.Org.Code, code, Pin));
        var res = await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/mobile/preuse");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var items = ((JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!["items"] as JsonArray)!;
        Assert.Contains(items, x => (string?)x!["assetId"] == asset.ToString());
    }

    [Fact] // R4b K8-65: the workstation partition is keyed by the user GET /api/v1/auth/me names for a BADGE mobile bearer - it must answer that operator
    public async Task K865_GivenBadgeMobileBearer_WhenAuthMeRead_ThenItNamesThatOperator()
    {
        var (o, op, code) = await OperatorAsync("r8-badge-me", "m1");
        var access = await SignedInAccessAsync(await R8Push.MobileBadgeAsync(R8.Raw(fx), o.Org.Code, code, Pin));
        var res = await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/auth/me");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"/auth/me with a badge bearer: {(int)res.StatusCode} {text}");
        Assert.Equal(op.ToString(), (string?)JsonNode.Parse(text)!["user"]!["id"]);
    }

    [Fact] // PLT-53-R8-AC2 + MOB-22-AC3: QR alone (no PIN), a wrong PIN and an unknown badge all get the SAME generic 401 and no tokens
    public async Task PLT53R8_AC2_GivenNoPinWrongPinUnknownBadge_WhenTried_ThenSameGenericRefusal()
    {
        var (o, _, code) = await OperatorAsync("r8-badge", "a2");
        var http = R8.Raw(fx);
        // control: the route exists and the right PIN works (so the refusals below are the rule, not a missing route)
        await SignedInAccessAsync(await R8Push.MobileBadgeAsync(http, o.Org.Code, code, Pin));

        foreach (var (label, res) in new[]
        {
            ("no pin", await R8Push.MobileBadgeAsync(http, o.Org.Code, code, null)),
            ("wrong pin", await R8Push.MobileBadgeAsync(http, o.Org.Code, code, "9999")),
            ("unknown badge", await R8Push.MobileBadgeAsync(http, o.Org.Code, "WWB:" + new string('Q', 20), Pin)),
        })
        {
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.Unauthorized, $"{label}: 401 ({(int)res.StatusCode}: {text})");
            Assert.Equal(R8Push.WebBadgeRefusal, (string?)JsonNode.Parse(text)!["detail"]);
            Assert.DoesNotContain("accessToken", text, StringComparison.Ordinal);
        }
    }

    [Fact] // K8-47 / R8-43: the device lockout is the WEB threshold + security/badge.lockout_minutes (no number of its own); a locked badge issues no tokens, even with the right PIN
    public async Task PLT53R8_GivenThresholdWrongPins_WhenTried_ThenLockedWithWebValues()
    {
        var (o, op, code) = await OperatorAsync("r8-badge-lock", "a3");
        var threshold = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<int>(c, "SELECT lockout_threshold FROM app.tenant_configuration LIMIT 1"));
        Assert.InRange(threshold, 1, 20);
        var http = R8.Raw(fx);
        var device = Guid.CreateVersion7();
        // control first: the route exists (one right PIN, which also resets the counter)
        await SignedInAccessAsync(await R8Push.MobileBadgeAsync(http, o.Org.Code, code, Pin, device));
        for (var i = 0; i < threshold; i++) await R8Push.MobileBadgeAsync(http, o.Org.Code, code, "0000", device);

        var lockedUntil = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<DateTime?>(c, "SELECT locked_until FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL", ("u", op)));
        Assert.NotNull(lockedUntil);
        var minutes = (new DateTimeOffset(DateTime.SpecifyKind(lockedUntil!.Value, DateTimeKind.Utc)) - DateTimeOffset.UtcNow).TotalMinutes;
        Assert.InRange(minutes, 1440 - 10, 1440 + 1); // the seeded security/badge.lockout_minutes
        Assert.NotEmpty(await R8Push.AuditAsync(fx, o.Org.OrgId, "security.lockout"));

        var right = await R8Push.MobileBadgeAsync(http, o.Org.Code, code, Pin, Guid.CreateVersion7());
        Assert.True(right.StatusCode is HttpStatusCode.Locked or HttpStatusCode.Unauthorized, $"locked badge refused ({(int)right.StatusCode})");
        Assert.DoesNotContain("accessToken", await right.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact] // PLT-53-R8: an ineligible person (no longer an Operator and Driver) and another organization's badge are refused generically
    public async Task PLT53R8_GivenIneligibleUserOrOtherOrgBadge_WhenTried_ThenGenericRefusal()
    {
        var (o, op, code) = await OperatorAsync("r8-badge-inelig", "a4");
        var http = R8.Raw(fx);
        await SignedInAccessAsync(await R8Push.MobileBadgeAsync(http, o.Org.Code, code, Pin)); // control

        var (b, _, codeB) = await OperatorAsync("r8-badge-inelig-b", "b4");
        var cross = await R8Push.MobileBadgeAsync(http, o.Org.Code, codeB, Pin); // B's badge presented at A
        Assert.Equal(HttpStatusCode.Unauthorized, cross.StatusCode);
        Assert.Equal(R8Push.WebBadgeRefusal, (string?)JsonNode.Parse(await cross.Content.ReadAsStringAsync())!["detail"]);
        Assert.NotEqual(Guid.Empty, b.Org.OrgId);

        await fx.SuperExecWithoutTriggersAsync("UPDATE app.app_user SET is_operator_driver = false WHERE id = @u", ("u", op));
        var res = await R8Push.MobileBadgeAsync(http, o.Org.Code, code, Pin);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal(R8Push.WebBadgeRefusal, (string?)JsonNode.Parse(await res.Content.ReadAsStringAsync())!["detail"]);
    }

    [Fact] // PLT-19-R8-AC2 / R8-44: the IP allow-list is enforced on mobile sign-in, on refresh AND on the badge route - generic refusal, no tokens
    public async Task PLT19R8_AC2_GivenAllowList_WhenOutsideOnSignInRefreshAndBadge_ThenGenericRefusal()
    {
        const string inside = "203.0.113.20", outside = "198.51.100.77";
        var (o, op, code) = await OperatorAsync("r8-badge-ip", "a5");
        var admin = await fx.AdminAsync(o);
        var tech = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "ip1");
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{tech.Id}/ip-ranges", new { range = "203.0.113.0/24", description = "Plant network" }));
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{op}/ip-ranges", new { range = "203.0.113.0/24", description = "Plant network" }));
        var host = R6.Host(fx);

        // mobile sign-in: outside refused, inside works
        var (outRes, outTokens) = await R8Push.MobileSignInOnAsync(fx, R8Push.HostClient(host, outside), o.Org.Code, tech, Guid.CreateVersion7());
        Assert.Null(outTokens);
        // Developer amendment (R4a, disclosed): a refused mobile sign-in answers the ESTABLISHED generic refusal - 200 with
        // status "failed", exactly as a wrong password does (R1aReviewFixTests; the app's session.ts reads 'failed') - so an
        // allow-list denial is indistinguishable from bad credentials. The QA pin assumed 401. Proof that it was the ALLOW-LIST
        // (not a credential slip): the same user signs in from inside just below, and the IP denial is audited for this user.
        var outText = await outRes.Content.ReadAsStringAsync();
        Assert.True(outRes.StatusCode == HttpStatusCode.OK && (string?)JsonNode.Parse(outText)!["status"] == "failed",
            $"mobile sign-in outside the allow-list must be the generic refusal, got {(int)outRes.StatusCode}: {outText}");
        Assert.DoesNotContain("accessToken", outText, StringComparison.Ordinal);
        Assert.NotEmpty(await R8Push.AuditAsync(fx, o.Org.OrgId, "security.sign_in_ip_denied", tech.Id));
        var (_, inTokens) = await R8Push.MobileSignInOnAsync(fx, R8Push.HostClient(host, inside), o.Org.Code, tech, Guid.CreateVersion7());
        Assert.NotNull(inTokens);

        // refresh from outside: refused, no new pair
        var refresh = await R8Push.HostClient(host, outside).PostAsync("/api/v1/mobile/auth/refresh",
            System.Net.Http.Json.JsonContent.Create(new { refreshToken = (string)inTokens!["refreshToken"]!, deviceId = Guid.Parse((string)inTokens["deviceId"]!) }));
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);

        // badge from inside works (control); from outside: the same generic refusal as a wrong PIN, and the denial is audited
        await SignedInAccessAsync(await R8Push.MobileBadgeAsync(R8Push.HostClient(host, inside), o.Org.Code, code, Pin));
        var badge = await R8Push.MobileBadgeAsync(R8Push.HostClient(host, outside), o.Org.Code, code, Pin);
        var text = await badge.Content.ReadAsStringAsync();
        Assert.True(badge.StatusCode == HttpStatusCode.Unauthorized, $"badge outside the allow-list refused ({(int)badge.StatusCode}: {text})");
        Assert.Equal(R8Push.WebBadgeRefusal, (string?)JsonNode.Parse(text)!["detail"]);
        Assert.DoesNotContain("accessToken", text, StringComparison.Ordinal);
        Assert.NotEmpty(await R8Push.AuditAsync(fx, o.Org.OrgId, "security.sign_in_ip_denied", op));
    }
}
