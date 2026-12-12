using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Assets;

/// <summary>The location-first browser, site scope and the timeline with roll-up (AST-03, AST-04, AST-25, AST-26 S1/S5). Round R4Assets.</summary>
public sealed class BrowserAndTimelineTests(TestDatabase fx, ITestOutputHelper output)
{
    private static string[] Ids(JsonObject page) => page["items"]!.AsArray().Select(i => (string)i!["id"]!).ToArray();

    [Fact] // AST-04 S1, S3: tree first (counts per subtree), filters and the empty vs no-results distinction
    public async Task AST04_GivenAssets_WhenBrowsingAndFiltering_ThenTreeCountsAndNoResultsDifferFromEmpty()
    {
        var o = await R2.OrgAsync(fx, "ast-browse");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var empty = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/assets"));
        Assert.False((bool)empty["anyAssets"]!); // "No assets yet"

        var shelf = await fx.LocationAsync(o.Org.OrgId, s.Room1, "Shelf A");
        var p1 = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Booster pump", "BP-1"));
        var p2 = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, shelf, "Spare impeller", "SI-1"));
        var m1 = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Room2, "Drive motor", "DM-1"));

        var roots = await R2.OkArrayAsync(await admin.GetAsync("/api/v1/assets/browse/locations"));
        var main = roots.Single(r => (string)r!["id"]! == o.Org.SiteId.ToString())!;
        Assert.Equal(3, (int)main["assetCount"]!);
        Assert.True((bool)main["hasChildren"]!);
        var children = await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/assets/browse/locations?parentId={o.Org.SiteId}"));
        Assert.Equal(2, (int)children.Single(c => (string)c!["id"]! == s.Room1.ToString())!["assetCount"]!);

        Assert.Equal(new[] { p1, p2 }.Select(x => x.ToString()).Order(), Ids(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets?locationId={s.Room1}"))).Order());
        Assert.Equal([p1.ToString()], Ids(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets?locationId={s.Room1}&includeBelow=false"))));
        Assert.Equal([m1.ToString()], Ids(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets?classId={s.MotorClass}"))));
        Assert.Equal([p2.ToString()], Ids(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/assets?search=impel"))));
        Assert.Equal([m1.ToString()], Ids(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/assets?search=dm-1"))));

        var none = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/assets?search=zzzqqq"));
        Assert.Empty(none["items"]!.AsArray());
        Assert.True((bool)none["anyAssets"]!); // "No assets match these filters", not "No assets yet"
        var row = (await R2.OkJsonAsync(await admin.GetAsync("/api/v1/assets?search=BP-1")))["items"]!.AsArray().Single()!;
        Assert.Equal("Booster pump", (string)row["name"]!);
        Assert.EndsWith("Room 1", (string)row["locationPath"]!);
        Assert.Equal("in_service", (string)row["status"]!);
    }

    [Fact] // AST-26 S1, S5 + site scope: a user assigned to site 1 lists and reads only site 1 assets; another site's asset is 404; creating there is refused; a new site does not widen a named list
    public async Task AST26_S1_S5_GivenSiteScopedPlanner_WhenListingReadingAndCreating_ThenLimitedToScope()
    {
        var o = await R2.OrgAsync(fx, "ast-scope");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var here = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Site 1 pump", "S1-P"));
        var there = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Site2Room, "Site 2 pump", "S2-P"));
        var email = "planner@qa-ast-scope.test";
        await fx.CreateUserAsync(o.Org.OrgId, "Pat Planner", email, BaselineRoles.Planner, [o.Org.SiteId]);
        var planner = await fx.SessionAsync(o.Org.Code, email);

        Assert.Equal([here.ToString()], Ids(await R2.OkJsonAsync(await planner.GetAsync("/api/v1/assets"))));
        var notFound = await R4Assets.ProblemAsync(await planner.GetAsync($"/api/v1/assets/{there}"), HttpStatusCode.NotFound);
        Assert.Equal("The record was not found.", (string)notFound["detail"]!);
        await R4Assets.ProblemAsync(await planner.GetAsync($"/api/v1/timeline/assets/{there}"), HttpStatusCode.NotFound);
        var create = await planner.PostAsync("/api/v1/assets", R4Assets.NewAsset(s.PumpClass, s.Site2Room, "Sneaky pump", "S2-X"));
        Assert.NotNull((await R4Assets.ProblemAsync(create, (HttpStatusCode)422))["errors"]!["locationId"]);
        var roots = await R2.OkArrayAsync(await planner.GetAsync("/api/v1/assets/browse/locations"));
        Assert.Equal([o.Org.SiteId.ToString()], roots.Select(r => (string)r!["id"]!).ToArray());

        // S5: a site created later is not added to a named list
        var site3 = await fx.CreateSiteAsync(o.Org.OrgId, "Third Yard", "TY3");
        var room3 = await fx.LocationAsync(o.Org.OrgId, site3, "Yard shed");
        var later = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, room3, "Yard pump", "S3-P"));
        Assert.DoesNotContain(later.ToString(), Ids(await R2.OkJsonAsync(await planner.GetAsync("/api/v1/assets"))));
    }

    [Fact] // AST-25 S1-S5, AST-03 S1, S2, S4: one ordered timeline per asset; unavailable sources named; filters; roll-up from components; this item only
    public async Task AST25_AST03_GivenSystemWithComponents_WhenTimelineRead_ThenOrderedRolledUpFilteredAndSourcesNamed()
    {
        var o = await R2.OrgAsync(fx, "ast-timeline");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var system = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Chiller system", "CH-1"));
        var c1 = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Room1, "Chiller motor", "CH-1-M", parent: system));
        var c2 = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Room1, "Chiller fan", "CH-1-F", parent: system));
        var breakdown = await fx.ListValueAsync(o.Org.OrgId, "Out-of-service reason", "breakdown");
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{c1}/status", new { status = "out_of_service", reasonValueId = breakdown, rowVersion = await R4Assets.RowVersionAsync(admin, c1) }));
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{c2}/tag", new { tag = "CH-1-FAN", reason = "Relabelled", rowVersion = await R4Assets.RowVersionAsync(admin, c2) }));
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{system}/status", new { status = "standby", rowVersion = await R4Assets.RowVersionAsync(admin, system) }));

        var self = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/timeline/assets/{system}?level=self"));
        Assert.All(self["items"]!.AsArray(), i => Assert.Equal(system.ToString(), (string)i!["subjectId"]!));
        // Developer fix after green run 1: Run 13 R3 (FLT-19 AC2, structural Y9) registers the work order timeline source, so work_order is available now;
        // a planned type still without a source (inspection) keeps the "not yet available" check
        Assert.Contains("inspection", self["notYetAvailableTypes"]!.AsArray().Select(x => (string)x!));
        Assert.Contains("status_change", self["availableTypes"]!.AsArray().Select(x => (string)x!));

        var below = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/timeline/assets/{system}?level=below"));
        var items = below["items"]!.AsArray();
        var subjects = items.Select(i => (string)i!["subjectId"]!).Distinct().ToList();
        Assert.Contains(c1.ToString(), subjects);
        Assert.Contains(c2.ToString(), subjects);
        var times = items.Select(i => (DateTimeOffset)i!["occurredAt"]!).ToList();
        Assert.Equal(times.OrderByDescending(t => t).ToList(), times);
        Assert.Contains("current equipment tree", (string)below["basisNote"]!);
        Assert.Contains(items, i => (string)i!["eventType"]! == "status_change" && ((string)i["summary"]!).Contains("Out of service (Breakdown)") && (string?)i["actorName"] == "Ada Admin");
        Assert.Contains(items, i => (string)i!["eventType"]! == "tag_change" && ((string)i["summary"]!).Contains("CH-1-FAN"));

        // S3: filter by event type and date range
        var onlyStatus = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/timeline/assets/{system}?level=below&eventType=status_change"));
        Assert.All(onlyStatus["items"]!.AsArray(), i => Assert.Equal("status_change", (string)i!["eventType"]!));
        Assert.Equal(2, onlyStatus["items"]!.AsArray().Count);
        var future = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/timeline/assets/{system}?level=below&from=2099-01-01"));
        Assert.Empty(future["items"]!.AsArray());

        // the timeline has no write route (AST-25 S5)
        var write = await admin.PostAsync($"/api/v1/timeline/assets/{system}", new { });
        Assert.True(write.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound, $"POST answered {(int)write.StatusCode}");
    }

    [Fact] // AST-03 S3, S5: a room roll-up under the current tree excludes an asset moved out; as at the event it includes its events from while it was in the room; site scope hides another site's events
    public async Task AST03_S3_S5_GivenAssetMovedOutOfRoom_WhenRoomRollUpRead_ThenBasisDecidesAndSiteScopeLimits()
    {
        var o = await R2.OrgAsync(fx, "ast-rollup");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var admin2 = await fx.Admin2Async(o);
        var stays = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Staying pump", "ST-1"));
        var moves = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Moving pump", "MV-1"));
        var breakdown = await fx.ListValueAsync(o.Org.OrgId, "Out-of-service reason", "breakdown");
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{moves}/status", new { status = "out_of_service", reasonValueId = breakdown, rowVersion = await R4Assets.RowVersionAsync(admin, moves) }));
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{stays}/status", new { status = "standby", rowVersion = await R4Assets.RowVersionAsync(admin, stays) }));
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Transfer reason", "relocation");
        var t = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/transfers", new { assetId = moves, toLocationId = s.Site2Room, reasonValueId = reason, childrenFollow = false }));
        var a1 = await R2.OkJsonAsync(await admin2.PostAsync($"/api/v1/transfers/{t["id"]}/approve", new { rowVersion = 1 }));
        await R2.OkJsonAsync(await admin2.PostAsync($"/api/v1/transfers/{t["id"]}/complete", new { rowVersion = (int)a1["rowVersion"]! }));

        var current = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/timeline/locations/{s.Room1}?level=below&basis=current&eventType=status_change"));
        Assert.Equal([stays.ToString()], current["items"]!.AsArray().Select(i => (string)i!["subjectId"]!).Distinct().ToArray());
        var asAt = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/timeline/locations/{s.Room1}?level=below&basis=as_at_event&eventType=status_change"));
        Assert.Equal(new[] { stays.ToString(), moves.ToString() }.Order(), asAt["items"]!.AsArray().Select(i => (string)i!["subjectId"]!).Distinct().Order());
        Assert.Contains("as at each event", (string)asAt["basisNote"]!);

        // S5: a user scoped to site 1 does not see the moved asset's site-2 events in its own timeline
        var email = "planner@qa-ast-rollup.test";
        await fx.CreateUserAsync(o.Org.OrgId, "Pat Planner", email, BaselineRoles.Planner, [o.Org.SiteId]);
        var planner = await fx.SessionAsync(o.Org.Code, email);
        var site1View = await R2.OkJsonAsync(await planner.GetAsync($"/api/v1/timeline/locations/{s.Room1}?level=below&basis=as_at_event"));
        Assert.DoesNotContain(site1View["items"]!.AsArray(), i => ((string?)i!["locationPathAtTime"] ?? string.Empty).Contains("Garage"));
        var adminView = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/timeline/assets/{moves}"));
        Assert.Contains(adminView["items"]!.AsArray(), i => ((string?)i!["locationPathAtTime"] ?? string.Empty).Contains("Garage"));
    }

    /// <summary>
    /// Volume (Standards Guide #4/#5, QA performance coverage): 50,000 assets seeded with set-based batch inserts in one
    /// organization; the browser's first page, a location-subtree page and a search page are timed through the API.
    /// The measured figures are written to the test output; the assertion is a generous bound only.
    /// </summary>
    [Fact]
    public async Task AST04_Volume_Given50000Assets_WhenFirstPageAndSubtreeRequested_ThenWithinBound()
    {
        var o = await R2.OrgAsync(fx, "ast-volume");
        var cls = await fx.ClassAsync(o.Org.OrgId, "Bulk item");
        var buildings = new List<Guid>();
        var rooms = new List<Guid>();
        for (var b = 1; b <= 5; b++)
        {
            var building = await fx.LocationAsync(o.Org.OrgId, o.Org.SiteId, $"Building {b}");
            buildings.Add(building);
            for (var r = 1; r <= 10; r++) rooms.Add(await fx.LocationAsync(o.Org.OrgId, building, $"B{b} room {r}"));
        }

        var sw = Stopwatch.StartNew();
        await using (var c = await fx.OpenAsync(DbRole.Super))
        {
            await Sql.ExecAsync(c, "SET session_replication_role = replica"); // bulk test data: per-row triggers off; closure rows are written consistently below
            await Sql.ExecAsync(c, """
                INSERT INTO app.asset (org_id, id, short_code, tag, name, asset_class_id, location_id, status, retired_at, created_by, updated_by)
                SELECT @o, uuidv7(), 'VOL-' || lpad(g::text, 6, '0'), 'V-' || g, 'Bulk asset ' || g, @c, (@rooms::uuid[])[1 + (g % 50)],
                       CASE WHEN g % 20 = 0 THEN 'retired' ELSE 'in_service' END, CASE WHEN g % 20 = 0 THEN now() END, @u, @u
                FROM generate_series(1, 50000) g
                """, ("o", o.Org.OrgId), ("c", cls), ("rooms", rooms.ToArray()), ("u", o.Org.AdminId));
            await Sql.ExecAsync(c, "INSERT INTO app.asset_closure (org_id, ancestor_id, descendant_id, depth) SELECT org_id, id, id, 0 FROM app.asset WHERE org_id = @o AND short_code LIKE 'VOL-%'", ("o", o.Org.OrgId));
            await Sql.ExecAsync(c, "SET session_replication_role = origin");
            await Sql.ExecAsync(c, "ANALYZE app.asset");
            await Sql.ExecAsync(c, "ANALYZE app.asset_closure");
        }

        var seedMs = sw.ElapsedMilliseconds;
        var admin = await fx.AdminAsync(o);
        await admin.GetAsync("/api/v1/assets?pageSize=25"); // warm-up (connection pool, query plans)

        async Task<(long Ms, JsonNode Page)> TimeAsync(string path)
        {
            var w = Stopwatch.StartNew();
            var res = await admin.GetAsync(path);
            var ms = w.ElapsedMilliseconds;
            await R2.AssertStatusAsync(HttpStatusCode.OK, res);
            return (ms, JsonNode.Parse(await res.Content.ReadAsStringAsync())!);
        }

        var (firstMs, first) = await TimeAsync("/api/v1/assets?pageSize=25");
        var (subtreeMs, subtree) = await TimeAsync($"/api/v1/assets?locationId={buildings[2]}&pageSize=25");
        var (searchMs, search) = await TimeAsync("/api/v1/assets?search=bulk%20asset%204999&pageSize=25");
        var (lastPageMs, _) = await TimeAsync("/api/v1/assets?pageSize=25&page=1900");
        var (treeMs, tree) = await TimeAsync($"/api/v1/assets/browse/locations?parentId={o.Org.SiteId}");

        Assert.Equal(47500, (int)first["total"]!); // 1 in 20 retired, hidden by default
        Assert.Equal(25, first["items"]!.AsArray().Count);
        Assert.Equal(9500, (int)subtree["total"]!);
        Assert.True((int)search["total"]! >= 1);
        Assert.Equal(47500, tree.AsArray().Sum(n => (int)n!["assetCount"]!));
        output.WriteLine($"R4 volume (50,000 assets): seed {seedMs} ms; first page {firstMs} ms; building subtree page {subtreeMs} ms; search page {searchMs} ms; page 1900 {lastPageMs} ms; tree level with counts {treeMs} ms");
        foreach (var ms in new[] { firstMs, subtreeMs, searchMs, treeMs }) Assert.True(ms < 5000, $"a browser query took {ms} ms (bound 5000 ms)");
    }
}
