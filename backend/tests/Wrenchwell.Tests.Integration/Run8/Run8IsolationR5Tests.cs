using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R5a, MR8-23-AC3 completeness (decision register K8-67 (6); R8-52; DeviceRegistry spec section 10): the endpoint
/// isolation matrix for every Run 8 /devices and /mobile route that takes an id or answers tenant data and had no
/// cross-organization probe yet - GET /devices, GET /devices/{id}, revoke, cancel-wipe, mode, quarantine accept/reject,
/// /mobile/preuse, /mobile/config and /mobile/auth/*. For each: organization B's id answers EXACTLY like a never-existing id
/// (status, title and detail), a caller without the permission is 403, and where the route has a site dimension the answer
/// stays inside the caller's sites. NC1_ (read) and NC2_ (write) controls prove the probes can succeed, in the
/// Run8IsolationR4Tests idiom. Seeds go through the product's own routes (sign-in, registration, intake), never raw SQL.
/// Site dimension: the device registry and the quarantine queue are ORGANIZATION-level (D14: devices.view / devices.administer,
/// no site column on mobile_device or sync_quarantine_item), so "another site" is exercised where a site exists
/// (/mobile/preuse); this is surfaced in the R5a QA report rather than invented here.
/// Expected state: these routes exist since R1a-R4b, so this class is the completeness check (R8-52) - a red here is a real
/// isolation gap, not a missing route. Authored red-first, not run.
/// </summary>
public sealed class Run8IsolationR5Tests(TestDatabase fx)
{
    private sealed record Seed(ApprovalOrg O, R8.MobileUser U, R8.MobileSession S, Guid HeldItem);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    /// <summary>One organization with a signed-in, registered device and one held quarantine envelope (through the intake route).</summary>
    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var o = await R2.OrgAsync(fx, key);
            var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "iso5");
            var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
            var op = Guid.CreateVersion7();
            var intake = await R8.QuarantineIntakeAsync(fx, s.DeviceId, s.DeviceSecret,
                R8.Envelope(op, "time_entry", "POST", $"/api/v1/work-orders/{Guid.CreateVersion7()}/time", new { id = op, hours = 0.5m, note = "Iso5 held probe" }));
            Assert.True(intake.IsSuccessStatusCode, $"seed intake ({(int)intake.StatusCode}: {await intake.Content.ReadAsStringAsync()})");
            var item = Guid.Parse(await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c,
                "SELECT id::text FROM app.sync_quarantine_item WHERE device_id = @d ORDER BY created_at LIMIT 1", ("d", s.DeviceId))));
            var seed = new Seed(o, u, s, item);
            Seeded[key] = seed;
            return seed;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("r8-iso5-a"), await SeedAsync("r8-iso5-b"));

    /// <summary>What a refusal discloses: the status and the problem body's title and detail (trace ids differ by design).</summary>
    private static async Task<(HttpStatusCode Status, string? Title, string? Detail)> AnswerAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        var body = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject;
        return (res.StatusCode, (string?)body?["title"], (string?)body?["detail"]);
    }

    /// <summary>Calls the same route with org A's id and with a never-existing id as org B's administrator and requires identical answers.</summary>
    private async Task SameAsMissingAsync(Func<ApiClient, Guid, Task<HttpResponseMessage>> call, Guid foreignId, ApiClient bAdmin, string what)
    {
        var missing = await AnswerAsync(await call(bAdmin, Guid.CreateVersion7()));
        var foreign = await AnswerAsync(await call(bAdmin, foreignId));
        Assert.Equal(HttpStatusCode.NotFound, missing.Status);
        Assert.True(foreign == missing, $"{what}: org A's id must answer exactly like a never-existing id (foreign {foreign}, missing {missing})");
    }

    private Task<string> DeviceStatusAsync(Seed a) =>
        fx.AsAppAsync(a.O.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.mobile_device WHERE id = @d", ("d", a.S.DeviceId)));

    private Task<string> DeviceModeAsync(Seed a) =>
        fx.AsAppAsync(a.O.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT mode FROM app.mobile_device WHERE id = @d", ("d", a.S.DeviceId)));

    private Task<string> ItemStatusAsync(Seed a) =>
        fx.AsAppAsync(a.O.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.sync_quarantine_item WHERE id = @i", ("i", a.HeldItem)));

    // ============================================================================ /devices (list, detail)

    [Fact] // MR8-23-AC3: org B's device list never carries A's device; a technician (no devices.view) is 403
    public async Task X_DeviceList_GivenOrgADevice_WhenOrgBListsOrTechLists_ThenAbsentAnd403()
    {
        var (a, b) = await OrgsAsync();
        var res = await (await fx.AdminAsync(b.O)).GetAsync("/api/v1/devices?pageSize=200");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var text = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain(a.S.DeviceId.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(b.S.DeviceId.ToString(), text, StringComparison.OrdinalIgnoreCase); // B's own is there (the list is not just empty)
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.TechAsync(a.O)).GetAsync("/api/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R8.BearerAsync(fx, a.S.AccessToken, HttpMethod.Get, "/api/v1/devices")).StatusCode);
    }

    [Fact] // NC1 read control: A's administrator lists and reads A's own device
    public async Task NC1_X_Devices_GivenOwnDevice_WhenOwnAdminListsAndReads_ThenVisible()
    {
        var (a, _) = await OrgsAsync();
        var admin = await fx.AdminAsync(a.O);
        Assert.Contains(a.S.DeviceId.ToString(), await (await admin.GetAsync("/api/v1/devices?pageSize=200")).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/devices/{a.S.DeviceId}")).StatusCode);
        Assert.Contains(a.HeldItem.ToString(), await (await admin.GetAsync("/api/v1/devices/quarantine")).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // MR8-23-AC3: GET /devices/{id} - org B's read of A's device equals a never-existing id; a technician is 403
    public async Task X_DeviceDetail_GivenOrgADeviceId_WhenOrgBReads_ThenSameAsMissingAnd403()
    {
        var (a, b) = await OrgsAsync();
        await SameAsMissingAsync((c, id) => c.GetAsync($"/api/v1/devices/{id}"), a.S.DeviceId, await fx.AdminAsync(b.O), "GET /devices/{id}");
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.TechAsync(a.O)).GetAsync($"/api/v1/devices/{a.S.DeviceId}")).StatusCode);
    }

    // ============================================================================ revoke, cancel-wipe, mode

    [Fact] // MR8-23-AC3: revoke of A's device by org B equals a never-existing id and changes nothing; a technician is 403
    public async Task X_Revoke_GivenOrgADevice_WhenOrgBRevokes_ThenSameAsMissingAndUntouched()
    {
        var (a, b) = await OrgsAsync();
        await SameAsMissingAsync((c, id) => c.PostAsync($"/api/v1/devices/{id}/revoke", new { reason = "cross-org probe" }), a.S.DeviceId, await fx.AdminAsync(b.O), "revoke");
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.TechAsync(a.O)).PostAsync($"/api/v1/devices/{a.S.DeviceId}/revoke", new { reason = "no grant" })).StatusCode);
        Assert.Equal("active", await DeviceStatusAsync(a));
    }

    [Fact] // MR8-23-AC3: cancel-wipe of A's device by org B equals a never-existing id; a technician is 403
    public async Task X_CancelWipe_GivenOrgADevice_WhenOrgBCancels_ThenSameAsMissing()
    {
        var (a, b) = await OrgsAsync();
        await SameAsMissingAsync((c, id) => c.PostAsync($"/api/v1/devices/{id}/cancel-wipe", new { reason = "cross-org probe" }), a.S.DeviceId, await fx.AdminAsync(b.O), "cancel-wipe");
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.TechAsync(a.O)).PostAsync($"/api/v1/devices/{a.S.DeviceId}/cancel-wipe", new { reason = "no grant" })).StatusCode);
        Assert.Equal("active", await DeviceStatusAsync(a));
    }

    [Fact] // MR8-23-AC3: PUT mode on A's device by org B equals a never-existing id and the mode is unchanged; a technician and the device's own bearer are 403
    public async Task X_Mode_GivenOrgADevice_WhenOrgBSetsMode_ThenSameAsMissingAndUnchanged()
    {
        var (a, b) = await OrgsAsync();
        var before = await DeviceModeAsync(a);
        await SameAsMissingAsync((c, id) => c.PutAsync($"/api/v1/devices/{id}/mode", new { mode = "workstation" }), a.S.DeviceId, await fx.AdminAsync(b.O), "mode");
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fx.TechAsync(a.O)).PutAsync($"/api/v1/devices/{a.S.DeviceId}/mode", new { mode = "workstation" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R8.BearerAsync(fx, a.S.AccessToken, HttpMethod.Put, $"/api/v1/devices/{a.S.DeviceId}/mode", new { mode = "workstation" })).StatusCode);
        Assert.Equal(before, await DeviceModeAsync(a));
    }

    [Fact] // NC2 write control: A's administrator CAN set and restore the mode of A's own device (the refusals above are isolation, not a dead route)
    public async Task NC2_X_Mode_GivenOwnDevice_WhenOwnAdminSetsMode_ThenAccepted()
    {
        var (a, _) = await OrgsAsync();
        var admin = await fx.AdminAsync(a.O);
        Assert.True((int)(await admin.PutAsync($"/api/v1/devices/{a.S.DeviceId}/mode", new { mode = "workstation" })).StatusCode < 300);
        Assert.Equal("workstation", await DeviceModeAsync(a));
        Assert.True((int)(await admin.PutAsync($"/api/v1/devices/{a.S.DeviceId}/mode", new { mode = "personal" })).StatusCode < 300);
        Assert.Equal("personal", await DeviceModeAsync(a));
    }

    // ============================================================================ quarantine accept / reject

    [Fact] // MR8-23-AC3: accept and reject of A's held item by org B equal a never-existing id; a technician is 403; the item stays held
    public async Task X_Quarantine_GivenOrgAItem_WhenOrgBAcceptsOrRejects_ThenSameAsMissingAndHeld()
    {
        var (a, b) = await OrgsAsync();
        var bAdmin = await fx.AdminAsync(b.O);
        await SameAsMissingAsync((c, id) => c.PostAsync($"/api/v1/devices/quarantine/{id}/accept", new { reason = "cross-org probe" }), a.HeldItem, bAdmin, "quarantine accept");
        await SameAsMissingAsync((c, id) => c.PostAsync($"/api/v1/devices/quarantine/{id}/reject", new { reason = "cross-org probe" }), a.HeldItem, bAdmin, "quarantine reject");
        var tech = await fx.TechAsync(a.O);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsync($"/api/v1/devices/quarantine/{a.HeldItem}/accept", new { reason = "no grant" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsync($"/api/v1/devices/quarantine/{a.HeldItem}/reject", new { reason = "no grant" })).StatusCode);
        Assert.Equal("held", await ItemStatusAsync(a));
        Assert.DoesNotContain(a.HeldItem.ToString(), await (await bAdmin.GetAsync("/api/v1/devices/quarantine")).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ /mobile/preuse (the one site-scoped route)

    [Fact] // MR8-23-AC3: /mobile/preuse answers inside the caller's sites and organization; a caller without checklists.execute is 403
    public async Task X_Preuse_GivenTwoSitesAndOrgB_WhenListedOnDevice_ThenOwnSiteOnlyAnd403()
    {
        var c = await Run4.R3Pm.CtxAsync(fx, "r8-iso5-preuse");
        await Run4.R5Ins.AllDaysWorkingAsync(c.Admin, c.Site);
        await Run4.R5Ins.AllDaysWorkingAsync(c.Admin, c.Site2);
        var checklist = await Run4.R5Ins.PreuseChecklistAsync(c);
        var assetA = await Run4.R3Pm.NewAssetAsync(c);
        var assetB = await Run4.R3Pm.NewAssetAsync(c, c.X.S.Site2Room);
        await Run4.R5Ins.PreusePmAsync(c, assetA, checklist);
        await Run4.R5Ins.PreusePmAsync(c, assetB, checklist, c.Site2);
        await Run4.R3Pm.SweepAsync(c.Org);
        var all = await Run4.R5Ins.PreuseListOkAsync(c.Admin); // NC1: both checks exist
        Assert.Contains(all, x => (string?)x["assetId"] == assetA.ToString());
        Assert.Contains(all, x => (string?)x["assetId"] == assetB.ToString());

        // a technician limited to site 1 (checklists.execute there only)
        var u = await R8.EnrolledUserAsync(fx, c.Org, c.X.O.Org.Code, "iso5pre", "Technician", [c.Site]);
        var s = await R8.MobileSignInAsync(fx, c.X.O.Org.Code, u);
        var res = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/preuse");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"device pre-use list ({(int)res.StatusCode}: {text})");
        Assert.Contains(assetA.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(assetB.ToString(), text, StringComparison.OrdinalIgnoreCase); // another site

        // organization B's device never lists A's checks
        var (_, b) = await OrgsAsync();
        var bText = await (await R8.BearerAsync(fx, b.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/preuse")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(assetA.ToString(), bText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(assetB.ToString(), bText, StringComparison.OrdinalIgnoreCase);

        // no checklists.execute: Storeroom is 403
        var store = await R8.EnrolledUserAsync(fx, c.Org, c.X.O.Org.Code, "iso5str", "Storeroom");
        var ss = await R8.MobileSignInAsync(fx, c.X.O.Org.Code, store);
        Assert.Equal(HttpStatusCode.Forbidden, (await R8.BearerAsync(fx, ss.AccessToken, HttpMethod.Get, "/api/v1/mobile/preuse")).StatusCode);
    }

    // ============================================================================ /mobile/config

    [Fact] // MR8-23-AC3: /mobile/config answers the calling device's own organization only; a cookie session and no credential are 401
    public async Task X_Config_GivenTwoOrgs_WhenEachDeviceReadsConfig_ThenOwnDataOnly()
    {
        var (a, b) = await OrgsAsync();
        // Developer amendment (R5a, disclosed): FRESH sessions - the class caches its org pair and other tests revoke or sign out
        // the cached devices (and access tokens live 15 minutes), so a cached bearer measured the cache's age, not isolation.
        var aSession = await R8.MobileSignInAsync(fx, a.O.Org.Code, a.U);
        var bSession = await R8.MobileSignInAsync(fx, b.O.Org.Code, b.U);
        var aRes = await R8.BearerAsync(fx, aSession.AccessToken, HttpMethod.Get, "/api/v1/mobile/config");
        Assert.Equal(HttpStatusCode.OK, aRes.StatusCode); // NC1 read control
        var bRes = await R8.BearerAsync(fx, bSession.AccessToken, HttpMethod.Get, "/api/v1/mobile/config");
        Assert.Equal(HttpStatusCode.OK, bRes.StatusCode);
        var bText = await bRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain(aSession.DeviceId.ToString(), bText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(a.O.Org.OrgId.ToString(), bText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(a.O.Org.Code, bText, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await (await fx.AdminAsync(a.O)).GetAsync("/api/v1/mobile/config")).StatusCode); // bearer-only
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.Raw(fx).GetAsync("/api/v1/mobile/config")).StatusCode);
    }

    // ============================================================================ /mobile/auth/*

    [Fact] // MR8-23-AC3: A's person signing in at organization B gets the SAME generic refusal as an unknown email (no existence oracle)
    public async Task X_AuthSignIn_GivenOrgAUser_WhenSigningInAtOrgB_ThenSameAsUnknown()
    {
        var (a, b) = await OrgsAsync();
        var http = R8.Raw(fx);
        async Task<(HttpStatusCode, string?, string?)> SignInAsync(string email) =>
            await AnswerAsync(await http.PostAsJsonAsync("/api/v1/mobile/auth/sign-in",
                new { organization = b.O.Org.Code, email, password = fx.Password, device = R8.Install(Guid.CreateVersion7()) }));
        // Developer amendment (R5a, disclosed): a refused mobile sign-in is the ESTABLISHED generic refusal - 200 with
        // status "failed", exactly as a wrong password (R1aReviewFixTests; the app's session.ts) - so a status-code check cannot
        // tell refusal from success. The isolation check is that A's email at B is INDISTINGUISHABLE from an unknown one.
        var unknownRes = await http.PostAsJsonAsync("/api/v1/mobile/auth/sign-in",
            new { organization = b.O.Org.Code, email = $"nobody-{Guid.NewGuid():N}@{b.O.Org.Code}.test", password = fx.Password, device = R8.Install(Guid.CreateVersion7()) });
        var unknownText = await unknownRes.Content.ReadAsStringAsync();
        Assert.Equal("failed", (string?)System.Text.Json.Nodes.JsonNode.Parse(unknownText)!["status"]); // the refusal itself
        Assert.DoesNotContain("accessToken", unknownText, StringComparison.Ordinal);
        var unknown = await SignInAsync($"nobody-{Guid.NewGuid():N}@{b.O.Org.Code}.test");
        var foreign = await SignInAsync(a.U.Email);
        Assert.True(foreign == unknown, $"A's email at B answers like an unknown one (foreign {foreign}, unknown {unknown})");
    }

    [Fact] // MR8-23-AC3: A's refresh token presented with B's device id answers like a random token; NC2: A's own refresh still rotates afterwards
    public async Task X_AuthRefresh_GivenOrgARefreshToken_WhenUsedWithOrgBDevice_ThenSameAsRandomAndAIntact()
    {
        var (a, b) = await OrgsAsync();
        var own = await R8.MobileSignInAsync(fx, a.O.Org.Code, a.U); // a dedicated session: the NC2 refresh below rotates it
        var random = await AnswerAsync(await R8.RefreshAsync(fx, Convert.ToBase64String(Guid.NewGuid().ToByteArray()), b.S.DeviceId));
        var foreign = await AnswerAsync(await R8.RefreshAsync(fx, own.RefreshToken, b.S.DeviceId));
        Assert.Equal(HttpStatusCode.Unauthorized, random.Item1);
        Assert.True(foreign == random, $"A's token on B's device answers like a random token (foreign {foreign}, random {random})");

        // B's bearer signing out with A's refresh token does not end A's family
        var signOut = await R8.BearerAsync(fx, b.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/auth/sign-out", new { refreshToken = own.RefreshToken });
        Assert.True(signOut.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity, $"cross-org sign-out ({(int)signOut.StatusCode})");
        await NC2_RefreshStillRotatesAsync(own);
    }

    /// <summary>NC2 write control: the owner's refresh on its own device rotates (so the refusals above are isolation, not a broken route).</summary>
    private async Task NC2_RefreshStillRotatesAsync(R8.MobileSession own)
    {
        var res = await R8.RefreshAsync(fx, own.RefreshToken, own.DeviceId);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"A's own refresh rotates ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
    }

    [Fact] // NC2 write control (named in the house idiom): the owner's own refresh token on its own device rotates
    public async Task NC2_X_AuthRefresh_GivenOwnTokenAndDevice_WhenRefreshed_ThenRotates()
    {
        var (a, _) = await OrgsAsync();
        var own = await R8.MobileSignInAsync(fx, a.O.Org.Code, a.U);
        await NC2_RefreshStillRotatesAsync(own);
    }
}
