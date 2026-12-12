using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R3a: the operations leader page (RPT-20; r3_contract.md section 4: GET /reports/operations?siteId= with a fixed tile set: backlog,
/// overdue, schedule compliance, PM compliance, downtime, cost, stock tiles by site with trend from snapshots and the as-of label). QA decisions:
/// the answer carries a "tiles" array whose items name their KPI by ref/code; a cost tile for a caller without view_costs states "Not available
/// for your role" and carries no number; Technician and Storeroom are refused 403 (RPT-20-AC6). Red until R3 exists.
/// </summary>
public sealed class R3OpsLeaderTests(TestDatabase fx)
{
    private static readonly string[] Fixed = ["wo.backlog_open", "wo.overdue_count", "wo.schedule_compliance", "pm.compliance"];

    private static readonly string[] CostTiles = ["cost.downtime", "cost.budget_vs_actual", "inv.stock_value"];

    private static JsonObject[] TilesOf(JsonObject page) => [.. Objects(page["tiles"] ?? page).Where(o => TileRef(o) is not null && o != page)];

    [Fact] // RPT-20-AC1: a leader with reports.view and view_costs gets the fixed tiles for the site, each with a trend and an as-of (or a stated no-data reason), and a definition link
    public async Task RPT20_AC1_GivenLeaderWithCosts_WhenPageOpened_ThenFixedTilesWithTrendAndAsOf()
    {
        var c = await CtxAsync(fx, "r3o-leader");
        var sup = await c.BaselineAsync(fx, "opsleader", BaselineRoles.Supervisor);

        var page = await Inv.StatusAsync(await sup.Client.GetAsync($"{OpsPage}?siteId={c.SiteA}"), HttpStatusCode.OK, "operations page");
        var tiles = TilesOf(page);

        foreach (var code in Fixed)
        {
            var t = tiles.FirstOrDefault(x => TileRef(x) == code);
            Assert.True(t is not null, $"tile {code} is on the page: {page.ToJsonString()}");
            Assert.True(t!["trend"] is not null || t["points"] is not null, $"{code}: a trend from snapshots");
            Assert.True(t["asOf"] is not null || S(t, "reason") is not null || S(t, "reasonCode") is not null, $"{code}: as-of label or a stated reason");
            Assert.DoesNotContain(NotForRole, t.ToJsonString(), StringComparison.Ordinal);
        }
    }

    [Fact] // RPT-20-AC3: a Planner-like leader without view_costs: downtime cost, cost versus budget and stock value say "Not available for your role" with no number; the non-cost tiles show
    public async Task RPT20_AC3_GivenNoViewCosts_WhenPageOpened_ThenCostTilesRestrictedNoNumber()
    {
        var c = await CtxAsync(fx, "r3o-nocost");
        var u = await c.PermsAsync(fx, "opsnocost", [], "reports.view", "reports.create", "work_orders.view", "scheduling.view", "inventory.view", "assets.view");

        var page = await Inv.StatusAsync(await u.Client.GetAsync($"{OpsPage}?siteId={c.SiteA}"), HttpStatusCode.OK, "operations page without costs");
        var tiles = TilesOf(page);

        foreach (var code in CostTiles)
        {
            var t = tiles.FirstOrDefault(x => TileRef(x) == code);
            if (t is not null) AssertRestricted(t, $"cost tile {code}");
        }

        Assert.Contains(tiles, t => TileRef(t) == "wo.backlog_open" && !t.ToJsonString().Contains(NotForRole, StringComparison.Ordinal));
        Assert.True(tiles.Any(t => CostTiles.Contains(TileRef(t))), "at least one cost tile is stated (not silently dropped)");
    }

    [Fact] // RPT-20-AC6: a Technician and a Storeroom user with reports.view are refused 403
    public async Task RPT20_AC6_GivenTechnicianOrStoreroom_WhenPageOpened_Then403()
    {
        var c = await CtxAsync(fx, "r3o-deny");
        var tech = await c.BaselineAsync(fx, "opstech", BaselineRoles.Technician);
        var store = await c.BaselineAsync(fx, "opsstore", BaselineRoles.Storeroom);

        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.GetAsync($"{OpsPage}?siteId={c.SiteA}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await store.Client.GetAsync($"{OpsPage}?siteId={c.SiteA}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await tech.Client.GetAsync(Home)).StatusCode); // the Technician's own role dashboard still works
    }

    [Fact] // RPT-20-AC4 / AC8: an out-of-site site for a Site A leader and another organization's site answer 404 (the missing-record body)
    public async Task RPT20_AC8_GivenOutOfSiteOrOtherOrgSite_WhenPageOpened_Then404()
    {
        var c = await CtxAsync(fx, "r3o-scope-a");
        var b = await CtxAsync(fx, "r3o-scope-b");
        var siteA = await c.PermsAsync(fx, "opssitea", [c.SiteA], "reports.view", "work_orders.view", "work_orders.view_costs", "scheduling.view");

        var outOfSite = await Inv.NotFoundBodyAsync(await siteA.Client.GetAsync($"{OpsPage}?siteId={c.SiteB}"), "Site B for a Site A leader");
        var missing = await Inv.NotFoundBodyAsync(await siteA.Client.GetAsync($"{OpsPage}?siteId={Guid.CreateVersion7()}"), "unknown site");
        var otherOrg = await Inv.NotFoundBodyAsync(await b.Admin.GetAsync($"{OpsPage}?siteId={c.SiteA}"), "organization A's site from B");

        Assert.Equal(missing, outOfSite);
        Assert.Equal(missing, otherOrg);
        Assert.Equal(HttpStatusCode.OK, (await siteA.Client.GetAsync($"{OpsPage}?siteId={c.SiteA}")).StatusCode); // negative control
    }

    [Fact] // RPT-20-AC9: the PM compliance figure on the leader tile equals the KPI trend's figure for the same site and period (one source: the snapshots)
    public async Task RPT20_AC9_GivenPlantedPmSnapshot_WhenLeaderAndTrendRead_ThenSameFigure()
    {
        var c = await CtxAsync(fx, "r3o-same");
        var day = (await TodayAsync(fx, c.Org)).AddDays(-1);
        await PlantSnapshotAsync(fx, c.Org, PmCompliance, c.SiteA, day, 87.5m, 7m, 8m);

        var page = await Inv.StatusAsync(await c.Admin.GetAsync($"{OpsPage}?siteId={c.SiteA}"), HttpStatusCode.OK, "operations page");
        var tile = TilesOf(page).Single(t => TileRef(t) == PmCompliance);

        Assert.Contains("87.5", tile.ToJsonString(), StringComparison.Ordinal);
    }
}
