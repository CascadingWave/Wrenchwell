using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R2b K309 (Developer, sibling tests of the builder's own server additions): GET /reports/access carries budgets (reports.administer AND
/// work_orders.view_costs at one site or more); GET /reports/budgets/vs-actual without siteId is the roll-up of the caller's budget sites with
/// a scope label ("All sites" or "Your sites (n of m)") and the variance rule actual minus budget; the three WOM-46 data-quality tiles carry
/// the exact label "Not set up (WOM-46)" with the longer explanation in detail. Synthetic data only.
/// </summary>
public sealed class R2bServerTests(TestDatabase fx)
{
    private static readonly DateOnly March = new(2026, 3, 1);

    private static Dictionary<string, object?> Body(Guid site, decimal amount) => new()
    {
        ["siteId"] = site, ["periodStart"] = Day(March), ["category"] = "labor", ["amountUsd"] = amount, ["note"] = "Plant plan (QA K309)", ["reason"] = null,
    };

    private static JsonObject Labor(JsonObject view) =>
        Inv.Items(view["rows"]).SingleOrDefault(r => S(r, "category") == "labor") ?? throw new Xunit.Sdk.XunitException("labor row: " + view.ToJsonString());

    [Fact] // K309 (1): budgets is true for an administrator, true for a user holding administer + view_costs at Site A only, false without view_costs
    public async Task K309_GivenUsers_WhenAccessRead_ThenBudgetsFlagFollowsAdministerAndViewCosts()
    {
        var c = await CtxAsync(fx, "r2b-k309-access");
        var siteA = await c.PermsAsync(fx, "k309a", [c.SiteA], "reports.view", "reports.administer", "work_orders.view", "work_orders.view_costs");
        var noCost = await c.PermsAsync(fx, "k309n", [], "reports.view", "reports.administer", "work_orders.view");

        Assert.Equal(true, B(await AccessOkAsync(c.Admin), "budgets"));
        Assert.Equal(true, B(await AccessOkAsync(siteA.Client), "budgets"));
        Assert.Equal(false, B(await AccessOkAsync(noCost.Client), "budgets"));
    }

    [Fact] // K309 (2): without siteId the variance is the roll-up of the caller's budget sites: the administrator reads "All sites" (labor 1000 + 500, variance actual minus budget), a Site A user "Your sites (1 of n)" with Site A's line only
    public async Task K309_GivenBudgetsAtTwoSites_WhenVsActualReadWithoutSite_ThenRollUpOfTheCallersSites()
    {
        var c = await CtxAsync(fx, "r2b-k309-rollup");
        await Inv.OkAsync(await WriteAsync(c.Admin, Budgets, Body(c.SiteA, 1000.00m)), "Site A budget");
        await Inv.OkAsync(await WriteAsync(c.Admin, Budgets, Body(c.SiteB, 500.00m)), "Site B budget");
        var siteA = await c.PermsAsync(fx, "k309r", [c.SiteA], "reports.view", "reports.administer", "work_orders.view", "work_orders.view_costs");

        var all = await Inv.StatusAsync(await c.Admin.GetAsync($"{VsActual}?month={Day(March)}"), HttpStatusCode.OK, "roll-up (administrator)");
        Assert.Equal("All sites", S(all, "scopeLabel"));
        var labor = Labor(all);
        Assert.True(N(labor, "budgetUsd") == 1500.00m && N(labor, "varianceUsd") == N(labor, "actualUsd") - 1500.00m, $"all sites labor: {labor.ToJsonString()}");

        var mine = await Inv.StatusAsync(await siteA.Client.GetAsync($"{VsActual}?month={Day(March)}"), HttpStatusCode.OK, "roll-up (Site A)");
        Assert.StartsWith("Your sites (1 of ", S(mine, "scopeLabel"), StringComparison.Ordinal);
        Assert.Equal(1000.00m, N(Labor(mine), "budgetUsd"));
    }

    [Fact] // K309 (3): each WOM-46 tile's label is exactly "Not set up (WOM-46)"; the explanation is in detail; no figure
    public async Task K309_GivenNoWom46_WhenDashboardRead_ThenExactNotSetUpLabelAndDetail()
    {
        var c = await CtxAsync(fx, "r2b-k309-dq");
        var board = await Inv.StatusAsync(await c.Admin.GetAsync(DataQuality), HttpStatusCode.OK, "GET /reports/data-quality");

        var tiles = Inv.Items(board["notSetUp"]);
        Assert.Equal(3, tiles.Length);
        Assert.All(tiles, t => Assert.True(S(t, "label") == "Not set up (WOM-46)" && (S(t, "detail") ?? string.Empty).Contains("placeholder", StringComparison.Ordinal)
                                          && t["open"] is null && t["value"] is null, $"tile: {t.ToJsonString()}"));
    }
}
