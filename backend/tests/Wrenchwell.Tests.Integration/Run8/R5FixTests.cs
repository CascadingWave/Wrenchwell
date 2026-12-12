using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 register K8-82 (R5 review fix round; verify_c3bc098.md, verify_d0850a7.md), BACKEND half, written RED FIRST by the QA
/// Engineer. One fact (or more) per backend finding, named by finding id. Also the K8-81 side note (corrected time entry hours).
///
/// CONTRACT PINNED HERE (the implementer matches these names and codes; this header is the one place they live):
/// a2/a3. SyncManifestView gains <c>IReadOnlyList&lt;Guid&gt; Assets</c> (JSON manifest.assets: the ids of every asset the caller's
///     asset collection serves) and <c>IReadOnlyList&lt;Guid&gt; Counts</c> (JSON manifest.counts: the ids of every count sheet the
///     caller's count collection serves; empty without inventory.count). The device fetches every manifest id it lacks through
///     POST /mobile/sync/fetch and removes every id the manifest no longer lists.
/// a4. The K8-71 stamp sums app.meter_reading rows of the order's assets' meters.
/// a5. wo_lookups' stamp never goes DOWN when a site leaves the caller's scope; auth_me's stamp covers team grants
///     (team member, team role assignment).
/// a7. Developer ruling (K8-82): a component the caller may NOT read is legitimately empty (permission, not failure) - a caller
///     without meters.view gets the order WITH its detail, meters [], steps and closeout rules intact (control, pinned here so the
///     defensive fix never treats permission-empty as a failure). The unexpected-failure path (omit the order rather than send
///     partial detail) has no deterministic trigger without fault injection: fixed defensively, covered by review, no test.
/// b4. A comment re-posted under its client id after an edit compares with the revision-1 (posted) text: same -> replay 200;
///     different (a third text, or the edited text) -> 422 code client_id_conflict.
/// b5. An org's mobile.sync value above (or below) the int range is clamped in decimal before the cast: MobileSyncPurgeJob
///     and MobileTokenPurgeJob still purge (and return the purged count).
/// b6. The K8-71 stamp covers the order's site row (time zone) and the time entries' entered-by user rows (full name).
/// b8. SERVER half WITHDRAWN (Developer ruling under K8-82): the Run 3 time contract treats occurredAt as the user-entered time of
///     the work (a manual entry defaults occurredAt to now with hours), so "occurredAt + hours <= now" is not the contract; the
///     server rule broke 12 Run 3 tests and was reverted. No server test; the device keeps its own start/end check (r5fix-b8-time).
/// Session note (A3, A5 narrow, A7): revoking a role assignment ends the user's sessions on purpose (UserService.RevokeAssignmentAsync
///     -> SessionService.EndAllAsync "role_changed", which also kills the mobile access token and refresh family; Run 7
///     DisclosureTests pins it). Those facts re-sign the same install in (R8.MobileSignInAsync) and read from the new session.
///     A team role grant ends no session.
/// K8-81 note: GET /work-orders/{id}/time "hours" of a corrected entry equals the feed's timeEntries hours (green today: both
///     show the entry as entered; pinned so neither side drifts alone).
/// </summary>
public sealed class R5FixTests(TestDatabase fx)
{
    private const string ClientIdConflict = "client_id_conflict";

    private sealed record Tech(WoQa.Ctx X, R8.MobileUser U, R3bQa.U Web, R8.MobileSession S);

    private async Task<Tech> TechAsync(string key, string who = "tec", string role = "TEC", params Guid[] sites)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, who, WoQa.Roles(role), sites.Length == 0 ? null : sites);
        var web = new R3bQa.U(u.Id, u.Web, "Mo Bile " + who, u.Email);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, u, web, s);
    }

    // ============================================================================ feed helpers

    private sealed record Page(HttpStatusCode Status, JsonObject[] Items, string? Cursor, string Text);

    private async Task<Page> ChangesAsync(string access, string collection, string? cursor = null)
    {
        var url = $"/api/v1/mobile/sync/changes?collection={collection}" + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor));
        var res = await R8.BearerAsync(fx, access, HttpMethod.Get, url);
        var text = await res.Content.ReadAsStringAsync();
        if (res.StatusCode != HttpStatusCode.OK) return new Page(res.StatusCode, [], null, text);
        var body = (JsonNode.Parse(text) as JsonObject)!;
        var items = body["items"] is JsonArray a ? a.Select(n => n!.AsObject()).ToArray() : [];
        return new Page(res.StatusCode, items, (string?)body["cursor"], text);
    }

    private async Task<List<JsonObject>> AllAsync(string access, string collection)
    {
        var seen = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        string? cursor = null;
        for (var i = 0; i < 20; i++)
        {
            var page = await ChangesAsync(access, collection, cursor);
            Assert.True(page.Status == HttpStatusCode.OK, $"changes {collection} answers 200 ({(int)page.Status}: {page.Text})");
            foreach (var item in page.Items) seen[(string)item["id"]!] = item;
            if (page.Items.Length == 0 || page.Cursor == cursor || page.Items.Length < 500) break;
            cursor = page.Cursor;
        }

        return [.. seen.Values];
    }

    private async Task<JsonObject> RowAsync(Tech t, Guid wo)
    {
        var row = (await AllAsync(t.S.AccessToken, "work_order")).SingleOrDefault(r => (string?)r["id"] == wo.ToString());
        Assert.True(row is not null, $"the work order {wo} is in the caller's change feed");
        return row!;
    }

    private async Task<string> IdleCursorAsync(string access, string collection)
    {
        string? cursor = null;
        for (var i = 0; i < 40; i++)
        {
            var page = await ChangesAsync(access, collection, cursor);
            Assert.True(page.Status == HttpStatusCode.OK, $"changes {collection} ({(int)page.Status}: {page.Text})");
            cursor = page.Cursor;
            if (page.Items.Length == 0) return cursor!;
        }

        throw new Xunit.Sdk.XunitException($"{collection}: the feed never went idle");
    }

    private async Task<JsonObject> ResentAsync(string access, string collection, string cursor, string id, string what)
    {
        var page = await ChangesAsync(access, collection, cursor);
        Assert.True(page.Status == HttpStatusCode.OK, $"changes {collection} ({(int)page.Status}: {page.Text})");
        var row = page.Items.SingleOrDefault(r => (string?)r["id"] == id);
        Assert.True(row is not null, $"{what} re-sends the row '{id}' on the next pull from the stored cursor (got {page.Items.Length} rows)");
        return row!;
    }

    private static JsonObject Detail(JsonObject row)
    {
        Assert.True(row["detail"] is JsonObject, $"the work_order sync row carries a 'detail' object: {row.ToJsonString()}");
        return row["detail"]!.AsObject();
    }

    private static JsonObject[] Arr(JsonObject o, string key)
    {
        Assert.True(o[key] is JsonArray, $"'{key}' is an array: {o.ToJsonString()}");
        return [.. o[key]!.AsArray().Select(n => n!.AsObject())];
    }

    private static string[] Strings(JsonObject o, string key)
    {
        Assert.True(o[key] is JsonArray, $"'{key}' is an array: {o.ToJsonString()}");
        return [.. o[key]!.AsArray().Select(n => (string)n!)];
    }

    private static JsonObject Lookup(IEnumerable<JsonObject> rows, string id)
    {
        var row = rows.SingleOrDefault(r => (string?)r["id"] == id);
        Assert.True(row is not null, $"the lookup collection serves '{id}'");
        return row!;
    }

    private async Task<JsonObject> ManifestAsync(string access)
    {
        var res = await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/mobile/sync/manifest");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"manifest answers 200 ({(int)res.StatusCode}: {text})");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    /// <summary>K8-82 a2/a3: manifest.assets / manifest.counts as id strings (fails when the list is absent).</summary>
    private static HashSet<string> ManifestIds(JsonObject manifest, string key)
    {
        Assert.True(manifest[key] is JsonArray, $"K8-82 a2/a3: the manifest carries '{key}' (an array of ids): {manifest.ToJsonString()[..Math.Min(600, manifest.ToJsonString().Length)]}");
        return [.. manifest[key]!.AsArray().Select(n => n is JsonObject o ? (string?)o["id"] ?? string.Empty : (string?)n ?? string.Empty)];
    }

    private async Task<(HttpStatusCode Status, JsonObject[] Items, string Text)> FetchAsync(string access, string collection, params Guid[] ids)
    {
        var res = await R8.BearerAsync(fx, access, HttpMethod.Post, "/api/v1/mobile/sync/fetch", new { collection, ids });
        var text = await res.Content.ReadAsStringAsync();
        var items = res.StatusCode == HttpStatusCode.OK && JsonNode.Parse(text)?["items"] is JsonArray a ? a.Select(n => n!.AsObject()).ToArray() : [];
        return (res.StatusCode, items, text);
    }

    // ============================================================================ access helpers (the existing user/role/team routes)

    private static async Task<JsonObject[]> LiveAssignmentsAsync(ApiClient admin, Guid user)
    {
        var detail = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{user}"));
        return [.. Arr(detail, "assignments").Where(a => a["effectiveTo"] is null)];
    }

    private static async Task GrantAsync(ApiClient admin, Guid user, Guid role, Guid[]? sites, string reason = "QA K8-82 grant")
    {
        var res = await admin.PostAsync($"/api/v1/users/{user}/role-assignments", new { roleId = role, allSites = sites is null, siteIds = sites, reason });
        Assert.True((int)res.StatusCode < 300, $"role assignment ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
    }

    private static async Task RevokeAsync(ApiClient admin, Guid assignment)
    {
        var res = await admin.PostAsync($"/api/v1/users/role-assignments/{assignment}/revoke", new { reason = "QA K8-82 narrowed scope" });
        Assert.True((int)res.StatusCode < 300, $"revoke role assignment ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
    }

    /// <summary>Narrows the user's (single, site-limited) assignment to <paramref name="sites"/>: grant the narrower one, then revoke the old.</summary>
    private static async Task NarrowAsync(ApiClient admin, Guid user, params Guid[] sites)
    {
        var old = Assert.Single(await LiveAssignmentsAsync(admin, user));
        await GrantAsync(admin, user, Guid.Parse((string)old["roleId"]!), sites);
        await RevokeAsync(admin, Guid.Parse((string)old["id"]!));
    }

    private static async Task<Guid> RoleAsync(ApiClient admin, IEnumerable<string> permissions)
    {
        var res = await admin.PostAsync("/api/v1/roles", new
        {
            name = $"QA K882 {Guid.NewGuid():N}"[..24], description = "K8-82 QA role", sessionTimeoutOverrideMinutes = (int?)null,
            permissions = permissions.ToArray(), rowVersion = (int?)null,
        });
        return Guid.Parse((string)(await R2.OkJsonAsync(res))["id"]!);
    }

    private async Task<string[]> MyPermissionsAsync(string access) =>
        Strings(await R8.JsonAsync(await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/auth/me")), "permissions");

    /// <summary>Re-signs the same install in after an access change ended the user's sessions (role_changed, by design).</summary>
    private Task<R8.MobileSession> ResignAsync(Tech t) => R8.MobileSignInAsync(fx, t.X.O.Org.Code, t.U, t.S.InstallId);

    // ============================================================================ a2: records entering scope WITHOUT their own row changing

    [Fact] // K8-82 a2 (names): SyncManifestView.Assets and .Counts are IReadOnlyList<Guid>
    public void A2_GivenContracts_WhenReflected_ThenManifestCarriesAssetAndCountIds()
    {
        foreach (var name in new[] { "Assets", "Counts" })
        {
            var p = typeof(SyncManifestView).GetProperty(name);
            Assert.True(p is not null, $"K8-82 a2: SyncManifestView has a property '{name}'");
            Assert.Equal(typeof(IReadOnlyList<Guid>), p!.PropertyType);
        }
    }

    [Fact] // K8-82 a2: an order assigned to the technician AFTER their cursor passed it is in the manifest, and /sync/fetch returns it with its detail
    public async Task A2_GivenIdleCursor_WhenOrderAssignedLater_ThenManifestListsItAndFetchReturnsIt()
    {
        var t = await TechAsync("r8-k882-a2wo");
        var (late, _) = await WoQa.OrderInAsync(fx, t.X, "approved", WoQa.NewWo(t.X, title: "K8-82 a2 late assignment"));
        Assert.DoesNotContain(await AllAsync(t.S.AccessToken, "work_order"), r => (string?)r["id"] == late.ToString()); // control: not yet in scope
        _ = await IdleCursorAsync(t.S.AccessToken, "work_order"); // the device has passed the order's own updated_at

        await R3bQa.AssignOkAsync(t.X.Admin, late, [t.U.Id], ack: true, reason: "QA K8-82 a2 assigned after the cursor");

        var manifest = await ManifestAsync(t.S.AccessToken);
        Assert.Contains(late.ToString(), Arr(manifest, "workOrders").Select(w => (string?)w["id"]));
        var fetched = await FetchAsync(t.S.AccessToken, "work_order", late);
        Assert.True(fetched.Status == HttpStatusCode.OK, $"fetch the newly assigned order ({(int)fetched.Status}: {fetched.Text})");
        var row = Assert.Single(fetched.Items, i => (string?)i["id"] == late.ToString());
        Assert.Equal("K8-82 a2 late assignment", (string?)row["title"]);
        _ = Detail(row); // the full row the device stores

        // the manifest also lists the asset of the order (the asset collection serves it), so the device can fetch it too
        Assert.Contains(t.X.PlainAsset.ToString(), ManifestIds(manifest, "assets"));
    }

    [Fact] // K8-82 a2: an asset entering scope by a NEW SITE GRANT (its own row unchanged) is in manifest.assets and /sync/fetch asset returns it
    public async Task A2_GivenIdleAssetCursor_WhenSiteGranted_ThenManifestListsAssetAndFetchReturnsIt()
    {
        var x0 = await WoQa.SetupAsync(fx, "r8-k882-a2as");
        var t = await TechAsync("r8-k882-a2as", "teca2", "TEC", x0.O.Org.SiteId);
        Assert.DoesNotContain(await AllAsync(t.S.AccessToken, "asset"), r => (string?)r["id"] == t.X.Site2Asset.ToString()); // control
        Assert.DoesNotContain(t.X.Site2Asset.ToString(), ManifestIds(await ManifestAsync(t.S.AccessToken), "assets"));
        _ = await IdleCursorAsync(t.S.AccessToken, "asset");

        var role = Guid.Parse((string)Assert.Single(await LiveAssignmentsAsync(t.X.Admin, t.U.Id))["roleId"]!);
        await GrantAsync(t.X.Admin, t.U.Id, role, [t.X.S.Site2], "QA K8-82 a2 second site");

        var ids = ManifestIds(await ManifestAsync(t.S.AccessToken), "assets");
        Assert.Contains(t.X.Site2Asset.ToString(), ids);
        Assert.Contains(t.X.PlainAsset.ToString(), ids);
        var fetched = await FetchAsync(t.S.AccessToken, "asset", t.X.Site2Asset);
        Assert.True(fetched.Status == HttpStatusCode.OK, $"fetch the asset now in scope ({(int)fetched.Status}: {fetched.Text})");
        Assert.Equal(t.X.S.Site2.ToString(), (string?)Assert.Single(fetched.Items, i => (string?)i["id"] == t.X.Site2Asset.ToString())["siteId"]);
    }

    [Fact] // K8-82 a2: manifest.counts lists the sheets the count collection serves (a counter), and none for a technician without inventory.count
    public async Task A2_GivenStartedSheet_WhenManifestRead_ThenCountsListSheetForCounterOnly()
    {
        var x = await WoQa.SetupAsync(fx, "r8-k882-a2ct");
        var ic = await Inv.ForWoAsync(fx, x);
        var (part, room, _) = await Inv.StockedAsync(fx, ic, x.O.Org.SiteId, onHand: 5m);
        var sheet = await Inv.PlannedCountAsync(x.Admin, room, part);
        await Inv.OkAsync(await Inv.CountActionAsync(x.Admin, sheet, "start"), "start count");

        var counter = await TechAsync("r8-k882-a2ct", "strk", "STR", x.O.Org.SiteId);
        Assert.Contains(await AllAsync(counter.S.AccessToken, "count"), r => (string?)r["id"] == sheet.ToString()); // control: the collection serves it
        Assert.Contains(sheet.ToString(), ManifestIds(await ManifestAsync(counter.S.AccessToken), "counts"));

        var tech = await TechAsync("r8-k882-a2ct", "teck", "TEC", x.O.Org.SiteId);
        Assert.Empty(ManifestIds(await ManifestAsync(tech.S.AccessToken), "counts"));
    }

    // ============================================================================ a3: out-of-scope assets leave the manifest

    [Fact] // K8-82 a3: after the user loses view of a site, that site's asset is absent from manifest.assets (the device then removes it)
    public async Task A3_GivenTwoSites_WhenScopeNarrowed_ThenSite2AssetLeavesManifest()
    {
        var x0 = await WoQa.SetupAsync(fx, "r8-k882-a3");
        var t = await TechAsync("r8-k882-a3", "teca3", "TEC", x0.O.Org.SiteId, x0.S.Site2);
        var before = ManifestIds(await ManifestAsync(t.S.AccessToken), "assets");
        Assert.Contains(t.X.Site2Asset.ToString(), before); // control: in scope while the site is granted
        Assert.Contains(t.X.PlainAsset.ToString(), before);

        await NarrowAsync(t.X.Admin, t.U.Id, t.X.O.Org.SiteId);
        var s2 = await ResignAsync(t); // the revoke ends the user's sessions (role_changed) by design

        var after = ManifestIds(await ManifestAsync(s2.AccessToken), "assets");
        Assert.DoesNotContain(t.X.Site2Asset.ToString(), after);
        Assert.Contains(t.X.PlainAsset.ToString(), after);
        Assert.DoesNotContain(await AllAsync(s2.AccessToken, "asset"), r => (string?)r["id"] == t.X.Site2Asset.ToString()); // the collection agrees
    }

    // ============================================================================ a4: meter readings move the stamp

    [Fact] // K8-82 a4: a meter reading on an asset of an assigned order re-sends the order with a higher rowVersion and the new lastValue
    public async Task A4_GivenIdleCursor_WhenMeterReadingRecorded_ThenOrderResentHigherWithNewLastValue()
    {
        var t = await TechAsync("r8-k882-a4");
        var (asset, _) = await R4aQa.AssetAsync(t.X, "K8-82 metered pump");
        var bar = await R4aQa.BarAsync(fx, t.X);
        var meter = await R5Meters.CreateMeterAsync(t.X.Admin, asset, new
        {
            name = "Discharge pressure", kind = "gauge", unitValueId = bar, source = "manual", rolloverValue = (decimal?)null, plausibleMin = 0m, plausibleMax = 200m,
        });
        await R5Meters.ReadAsync(t.X.Admin, meter, 40.5m, DateTimeOffset.UtcNow.AddHours(-2));
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, assets: [asset], title: "K8-82 a4 meter stamp probe");
        var first = await RowAsync(t, wo);
        var v0 = (int)first["rowVersion"]!;
        Assert.Equal(40.5m, (decimal?)Arr(Detail(first), "meters").Single(m => (string?)m["id"] == meter.ToString())["lastValue"]); // control
        var cursor = await IdleCursorAsync(t.S.AccessToken, "work_order");

        await R5Meters.ReadAsync(t.X.Admin, meter, 88.25m, DateTimeOffset.UtcNow.AddMinutes(-1));

        var row = await ResentAsync(t.S.AccessToken, "work_order", cursor, wo.ToString(), "K8-82 a4: a new meter reading");
        var v1 = (int)row["rowVersion"]!;
        Assert.True(v1 > v0, $"K8-82 a4: rowVersion strictly higher after the reading ({v0} -> {v1})");
        Assert.Equal(88.25m, (decimal?)Arr(Detail(row), "meters").Single(m => (string?)m["id"] == meter.ToString())["lastValue"]);
    }

    // ============================================================================ a5: lookup stamps

    [Fact] // K8-82 a5: narrowing a user's site scope never lowers wo_lookups' rowVersion; the row is re-sent higher without the dropped site's locations
    public async Task A5_GivenSiteWithManyLocations_WhenScopeNarrowed_ThenWoLookupsResentHigher()
    {
        var x0 = await WoQa.SetupAsync(fx, "r8-k882-a5n");
        for (var i = 0; i < 4; i++) await fx.LocationAsync(x0.Org, x0.S.Site2, $"K8-82 bay {i} {Guid.NewGuid():N}"[..20]); // the dropped site holds > 2 locations
        var t = await TechAsync("r8-k882-a5n", "teca5", "TEC", x0.O.Org.SiteId, x0.S.Site2);
        var wol0 = Lookup(await AllAsync(t.S.AccessToken, "lookup"), "wo_lookups");
        var v0 = (int)wol0["rowVersion"]!;
        Assert.Contains(t.X.S.Site2Room.ToString(), Arr(wol0, "locations").Select(l => (string?)l["id"])); // control
        var cursor = await IdleCursorAsync(t.S.AccessToken, "lookup");

        await NarrowAsync(t.X.Admin, t.U.Id, t.X.O.Org.SiteId);
        var s2 = await ResignAsync(t); // the revoke ends the user's sessions (role_changed) by design

        var row = await ResentAsync(s2.AccessToken, "lookup", cursor, "wo_lookups", "K8-82 a5: a narrowed site scope");
        var v1 = (int)row["rowVersion"]!;
        Assert.True(v1 > v0, $"K8-82 a5: wo_lookups' rowVersion never goes down (the device applies only a higher one): {v0} -> {v1}");
        Assert.DoesNotContain(t.X.S.Site2Room.ToString(), Arr(row, "locations").Select(l => (string?)l["id"]));
    }

    [Fact] // K8-82 a5: a role granted to a TEAM the user belongs to moves auth_me's rowVersion and the row carries the new permission
    public async Task A5_GivenTeamMember_WhenTeamRoleGranted_ThenAuthMeResentHigher()
    {
        var t = await TechAsync("r8-k882-a5t");
        var role = await RoleAsync(t.X.Admin, ["work_orders.export"]);
        var team = await Rb.TeamAsync(t.X.Admin, "K8-82 crew", t.X.O.Org.SiteId, t.U.Id);
        var me0 = Lookup(await AllAsync(t.S.AccessToken, "lookup"), "auth_me");
        var v0 = (int)me0["rowVersion"]!;
        Assert.DoesNotContain("work_orders.export", Strings(me0, "permissions")); // control
        var cursor = await IdleCursorAsync(t.S.AccessToken, "lookup");

        var grant = await t.X.Admin.PostAsync($"/api/v1/teams/{team}/roles", new { roleId = role, allSites = true, siteIds = (Guid[]?)null, reason = "QA K8-82 team grant" });
        Assert.True((int)grant.StatusCode < 300, $"team role grant ({(int)grant.StatusCode}: {await grant.Content.ReadAsStringAsync()})");
        Assert.Contains("work_orders.export", await MyPermissionsAsync(t.S.AccessToken)); // source control: the team grant is effective

        var row = await ResentAsync(t.S.AccessToken, "lookup", cursor, "auth_me", "K8-82 a5: a team role grant");
        var v1 = (int)row["rowVersion"]!;
        Assert.True(v1 > v0, $"K8-82 a5: auth_me's rowVersion strictly higher after the team grant ({v0} -> {v1})");
        Assert.Contains("work_orders.export", Strings(row, "permissions"));
    }

    // ============================================================================ a7: permission-empty is NOT a failure (control)

    [Fact] // K8-82 a7 control (Developer ruling): a caller without meters.view still gets the order WITH detail - meters [], steps and closeout rules intact
    public async Task A7_GivenMetersUnreadable_WhenChangesRead_ThenOrderSentWithEmptyMetersAndOtherDetail()
    {
        var t = await TechAsync("r8-k882-a7");
        var (asset, _) = await R4aQa.AssetAsync(t.X, "K8-82 a7 pump");
        var bar = await R4aQa.BarAsync(fx, t.X);
        var meter = await R5Meters.CreateMeterAsync(t.X.Admin, asset, new
        {
            name = "Bearing temperature", kind = "gauge", unitValueId = bar, source = "manual", rolloverValue = (decimal?)null, plausibleMin = 0m, plausibleMax = 200m,
        });
        await R5Meters.ReadAsync(t.X.Admin, meter, 12m, DateTimeOffset.UtcNow.AddHours(-1));
        var (template, _) = await R4bQa.TemplateAsync(t.X, "K8-82 a7 checklist", [R4aQa.Step("check", "Inspect the bearing")]);
        var (wo, _) = await WoQa.OrderInAsync(fx, t.X, "approved",
            R4aQa.With(WoQa.NewWo(t.X, title: "K8-82 a7 permission-empty probe", assets: [asset]), template));
        await R3bQa.AssignOkAsync(t.X.Admin, wo, [t.U.Id], ack: true, reason: "QA K8-82 a7 set-up");
        await WoQa.OkAsync(await R4bQa.StartAsync(t.Web.Client, wo), "start as the technician");
        var before = Detail(await RowAsync(t, wo));
        Assert.Contains(Arr(before, "meters"), m => (string?)m["id"] == meter.ToString()); // control: readable now
        Assert.NotEmpty(Arr(before, "steps")); // control: the other components carry data
        Assert.True(before["closeoutRules"] is JsonObject, $"control: closeoutRules present: {before.ToJsonString()}");

        // the same person keeps the order and work_orders.view, but loses meters.view (role swapped for Technician minus meters.*)
        var keep = (await MyPermissionsAsync(t.S.AccessToken)).Where(p => !p.StartsWith("meters.", StringComparison.Ordinal)).ToArray();
        Assert.Contains("work_orders.view", keep);
        var old = Assert.Single(await LiveAssignmentsAsync(t.X.Admin, t.U.Id));
        await GrantAsync(t.X.Admin, t.U.Id, await RoleAsync(t.X.Admin, keep), null, "QA K8-82 a7 role without meters");
        await RevokeAsync(t.X.Admin, Guid.Parse((string)old["id"]!));
        var s2 = await ResignAsync(t); // the revoke ends the user's sessions (role_changed) by design
        var now = await MyPermissionsAsync(s2.AccessToken);
        Assert.DoesNotContain("meters.view", now); // trigger control
        Assert.Contains("work_orders.view", now);

        // permission, not failure: the order arrives with its detail; meters empty; steps and closeout rules as before
        var after = Detail(await RowAsync(t with { S = s2 }, wo));
        Assert.Empty(Arr(after, "meters"));
        var ids = (JsonObject[] steps) => steps.Select(s => (string?)s["id"]).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(ids(Arr(before, "steps")), ids(Arr(after, "steps")));
        Assert.True(after["closeoutRules"] is JsonObject, $"K8-82 a7: closeoutRules intact for a permission-empty meters list: {after.ToJsonString()}");
        Assert.True(JsonNode.DeepEquals(before["closeoutRules"], after["closeoutRules"]), $"closeoutRules unchanged: {before["closeoutRules"]?.ToJsonString()} vs {after["closeoutRules"]?.ToJsonString()}");
    }

    // ============================================================================ b4: comment client id after an edit

    [Fact] // K8-82 b4: post id X, edit, re-post id X: the ORIGINAL text replays (200); a third text or the edited text answers 422 client_id_conflict
    public async Task B4_GivenEditedComment_WhenRepostedUnderSameClientId_ThenComparedWithRevisionOneText()
    {
        var x = await WoQa.SetupAsync(fx, "r8-k882-b4");
        var wo = await R5bQa.OrderAsync(fx, x);
        var id = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.Created, (await R5bQa.PostWoAsync(x.Admin, wo, "Original posted text", id: id)).StatusCode);
        var edit = await R5bQa.EditAsync(fx, x.Org, x.Admin, id, "Edited text");
        Assert.True((int)edit.StatusCode < 300, $"edit the comment ({(int)edit.StatusCode}: {await edit.Content.ReadAsStringAsync()})");
        Assert.Equal(1L, await R5bQa.RevisionRowsAsync(fx, x.Org, id)); // control: revision 1 holds the posted text
        var rowAfterEdit = await R5bQa.RowAsync(fx, x.Org, id);

        // the legitimate retry: the original text replays
        var replay = await R5bQa.PostWoAsync(x.Admin, wo, "Original posted text", id: id);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.True(replay.Headers.TryGetValues("Idempotent-Replayed", out var h) && h.Contains("true"), "the replay carries Idempotent-Replayed: true");

        // a different text under the same id is refused, never silently dropped
        var third = await R5bQa.PostWoAsync(x.Admin, wo, "A third, different text", id: id);
        await WoQa.RefusedAsync(third, (HttpStatusCode)422, ClientIdConflict, "K8-82 b4: same client id, different text, comment edited");
        var edited = await R5bQa.PostWoAsync(x.Admin, wo, "Edited text", id: id);
        await WoQa.RefusedAsync(edited, (HttpStatusCode)422, ClientIdConflict, "K8-82 b4: same client id, the edited (not the posted) text");

        Assert.Equal(1L, await R5bQa.RowsOnAsync(fx, x.Org, wo));
        Assert.Equal(rowAfterEdit, await R5bQa.RowAsync(fx, x.Org, id)); // nothing changed
        Assert.Equal("Edited text", (await R5bQa.RowPartsAsync(fx, x.Org, id))[0]);
    }

    // ============================================================================ b5: rule values above the int range

    private async Task OrgMobileSyncRuleAsync(ApprovalOrg o, string key, decimal value)
    {
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), 'mobile.sync', 1, 'QA K8-82 b5 out-of-range retention', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", o.Org.OrgId), ("a", o.Admin2Id), ("c", o.Org.AdminId));
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
            SELECT @o, uuidv7(), s.id, @k, 'number', @v, 'days', 'QA K8-82 b5 out-of-range retention', current_date - 1, @c, @c
            FROM rules.rule_set s WHERE s.org_id = @o AND s.name = 'mobile.sync'
            """, ("o", o.Org.OrgId), ("k", key), ("v", value), ("c", o.Org.AdminId));
    }

    private async Task<long> SuperCountAsync(string sql, params (string Name, object? Value)[] p)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super, sql, p);
    }

    private async Task<int> RunJobAsync<TJob>(Guid org) where TJob : class
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var job = scope.ServiceProvider.GetService<TJob>() ?? ActivatorUtilities.CreateInstance<TJob>(scope.ServiceProvider);
        return job switch
        {
            MobileSyncPurgeJob s => await s.RunForOrganizationAsync(org, CancellationToken.None),
            MobileTokenPurgeJob m => await m.RunForOrganizationAsync(org, CancellationToken.None),
            _ => throw new InvalidOperationException(typeof(TJob).Name),
        };
    }

    [Theory] // K8-82 b5: sync_run_retention_days of +1e12 (clamps to the max) or -1e12 (clamps to the min) does not stop MobileSyncPurgeJob; the state purge still runs
    [InlineData("1000000000000", true)]
    [InlineData("-1000000000000", false)]
    public async Task B5_GivenRunRetentionOutsideIntRange_WhenSyncPurgeJobRuns_ThenBothPurgesStillRun(string value, bool runKept)
    {
        var o = await R2.OrgAsync(fx, runKept ? "r8-k882-b5hi" : "r8-k882-b5lo");
        var org = o.Org.OrgId;
        var u = await R8.EnrolledUserAsync(fx, org, o.Org.Code, "b5sync");
        var retired = (await R8.MobileSignInAsync(fx, o.Org.Code, u)).DeviceId;
        var live = (await R8.MobileSignInAsync(fx, o.Org.Code, u)).DeviceId;
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.mobile_device SET status = 'revoked', revoked_at = now() - interval '45 days', revoked_by = @u,
              revoked_reason = 'QA K8-82 b5 retired device', row_version = row_version + 1
            WHERE org_id = @o AND id = @d
            """, ("o", org), ("d", retired), ("u", u.Id));
        var state = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.mobile_sync_state (org_id, id, device_id, collection, cursor, created_by, updated_by)
            VALUES (@o, @id, @d, 'qa_k882_b5', 'qa-cursor', @u, @u)
            """, ("o", org), ("id", state), ("d", retired), ("u", u.Id));
        var run = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.mobile_sync_run (org_id, id, device_id, user_id, started_at, finished_at, result, created_by, updated_by)
            VALUES (@o, @id, @d, @u, now() - interval '500 days', now() - interval '500 days' + interval '1 minute', 'completed', @u, @u)
            """, ("o", org), ("id", run), ("d", live), ("u", u.Id));
        await OrgMobileSyncRuleAsync(o, "sync_run_retention_days", decimal.Parse(value, CultureInfo.InvariantCulture));

        var purged = await RunJobAsync<MobileSyncPurgeJob>(org); // returns normally (a failure is logged and answers 0)

        Assert.Equal(0L, await SuperCountAsync("SELECT count(*) FROM app.mobile_sync_state WHERE org_id = @o AND id = @i", ("o", org), ("i", state))); // the state purge ran (default 30 days)
        Assert.Equal(runKept ? 1L : 0L, await SuperCountAsync("SELECT count(*) FROM app.mobile_sync_run WHERE org_id = @o AND id = @i", ("o", org), ("i", run)));
        // +1e12 clamps to 3650 days (the 500-day run stays); -1e12 clamps to 30 (it goes); the job answers what it purged (0 = it failed)
        Assert.True(purged >= (runKept ? 1 : 2), $"K8-82 b5: the job purged and answered the count (got {purged})");
    }

    [Theory] // K8-82 b5: token_retention_days outside the int range does not stop MobileTokenPurgeJob (clamped: +1e12 -> 3650 days, -1e12 -> 30 days)
    [InlineData("1000000000000", 4000)]
    [InlineData("-1000000000000", 45)]
    public async Task B5_GivenTokenRetentionOutsideIntRange_WhenTokenPurgeJobRuns_ThenDeadTokensPurged(string value, int deadDays)
    {
        var o = await R2.OrgAsync(fx, deadDays > 1000 ? "r8-k882-b5thi" : "r8-k882-b5tlo");
        var org = o.Org.OrgId;
        var u = await R8.EnrolledUserAsync(fx, org, o.Org.Code, "b5tok");
        await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.mobile_refresh_token SET issued_at = now() - make_interval(days => @d + 2), expires_at = now() - make_interval(days => @d + 1),
              revoked_at = now() - make_interval(days => @d), row_version = row_version + 1 WHERE org_id = @o
            """, ("o", org), ("d", deadDays));
        var before = await SuperCountAsync("SELECT count(*) FROM app.mobile_refresh_token WHERE org_id = @o", ("o", org));
        Assert.True(before > 0, "detector: the org holds a dead token row");
        await OrgMobileSyncRuleAsync(o, "token_retention_days", decimal.Parse(value, CultureInfo.InvariantCulture));

        var purged = await RunJobAsync<MobileTokenPurgeJob>(org);

        Assert.Equal(0L, await SuperCountAsync("SELECT count(*) FROM app.mobile_refresh_token WHERE org_id = @o", ("o", org)));
        Assert.Equal((int)before, purged);
    }

    // ============================================================================ b6: site time zone and entered-by name move the stamp

    [Fact] // K8-82 b6: changing the order site's time zone, then the entered-by user's full name, each re-send the order higher with the new value
    public async Task B6_GivenIdleCursor_WhenSiteZoneThenEntererNameChanged_ThenEachResentHigher()
    {
        var t = await TechAsync("r8-k882-b6");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "K8-82 b6 zone and name probe");
        var entry = await R5aQa.AddTimeOkAsync(t.Web.Client, wo, 1m, DateTimeOffset.UtcNow.AddMinutes(-1));
        var first = await RowAsync(t, wo);
        var v0 = (int)first["rowVersion"]!;
        var zone0 = (string?)Detail(first)["siteTimeZone"];
        var site = t.X.O.Org.SiteId;

        // (a) the site's time zone
        var cursor = await IdleCursorAsync(t.S.AccessToken, "work_order");
        var target = zone0 == R1b.Auckland ? "America/New_York" : R1b.Auckland;
        var zone = await R1b.ZoneAsync(t.X.Admin, site);
        var put = await R1b.PutZoneAsync(t.X.Admin, site, target, "QA K8-82 b6 site relocated", (int)zone["rowVersion"]!);
        Assert.True(put.StatusCode == HttpStatusCode.OK, $"change the site time zone ({(int)put.StatusCode}: {await put.Content.ReadAsStringAsync()})");
        var zoned = await ResentAsync(t.S.AccessToken, "work_order", cursor, wo.ToString(), "K8-82 b6: a site time zone change");
        var v1 = (int)zoned["rowVersion"]!;
        Assert.True(v1 > v0, $"K8-82 b6: rowVersion strictly higher after the zone change ({v0} -> {v1})");
        Assert.Equal(target, (string?)Detail(zoned)["siteTimeZone"]);

        // (b) the entered-by person's full name
        cursor = await IdleCursorAsync(t.S.AccessToken, "work_order");
        var user = await R2.OkJsonAsync(await t.X.Admin.GetAsync($"/api/v1/users/{t.U.Id}"));
        var renamed = $"Renamed Tech {Guid.NewGuid():N}"[..20];
        var upd = await t.X.Admin.PutAsync($"/api/v1/users/{t.U.Id}", new
        {
            fullName = renamed, employeeNumber = (string?)user["employeeNumber"], primarySiteId = (string?)user["primarySiteId"],
            timeZone = (string?)user["timeZone"], rowVersion = (int)user["rowVersion"]!,
        });
        Assert.True(upd.StatusCode == HttpStatusCode.OK, $"rename the user ({(int)upd.StatusCode}: {await upd.Content.ReadAsStringAsync()})");
        var named = await ResentAsync(t.S.AccessToken, "work_order", cursor, wo.ToString(), "K8-82 b6: the entered-by person's name change");
        var v2 = (int)named["rowVersion"]!;
        Assert.True(v2 > v1, $"K8-82 b6: rowVersion strictly higher after the name change ({v1} -> {v2})");
        Assert.Equal(renamed, (string?)Arr(Detail(named), "timeEntries").Single(e => (string?)e["id"] == entry.ToString())["enteredBy"]);
    }

    // ============================================================================ K8-81 note: corrected entry hours agree

    [Fact] // K8-81 note: for a corrected entry, the feed's timeEntries hours equal GET /work-orders/{id}/time hours (green today; pins that the two never drift)
    public async Task K881_GivenCorrectedEntry_WhenFeedRead_ThenHoursEqualTimeView()
    {
        var t = await TechAsync("r8-k882-k881");
        var pln = await R3bQa.UserAsync(fx, t.X, "PLN", "k881pln");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "K8-81 corrected hours probe");
        var entry = await R5aQa.AddTimeOkAsync(t.Web.Client, wo, 2.0m, DateTimeOffset.UtcNow.AddMinutes(-1));
        await WoQa.OkAsync(await R5aQa.CorrectAsync(pln.Client, wo, entry, 1.5m, "Travel time was included by mistake"), "correct the entry");

        var source = R5aQa.Entry(await R5aQa.TimeAsync(t.Web.Client, wo), entry);
        var fed = Arr(Detail(await RowAsync(t, wo)), "timeEntries").Single(e => (string?)e["id"] == entry.ToString());
        Assert.Equal((decimal?)source["hours"], (decimal?)fed["hours"]);
    }
}
