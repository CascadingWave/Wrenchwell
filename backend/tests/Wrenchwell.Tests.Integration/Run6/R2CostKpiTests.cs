using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;
using Machine = Wrenchwell.Tests.Integration.Infrastructure.R6;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R2, RPT-11 (cost KPIs; contract 0 and 1). Frozen order costs only; a null parts cost is NOT AVAILABLE (never 0) and counted
/// (pre_cutover when the order has a used part line); cost per order 475.00 / 3 = 158.33; planned share 400 / 1000 = 40.0 percent; downtime cost
/// 12 h x 85.00 (asset rate) + 6 h x 40.00 (class rate) = 1260.00 with the open and the unrated interval not costed and counted, and the flat
/// rate setting (RPT-13) replacing the rates for later periods; a cost belongs to the site-local month of cost_frozen_at; the stricter per-site
/// view_costs rule (contract 0): a caller with view_costs at Site A only reads "restricted" for the roll-up and values for Site A alone; a key
/// never. Months moved to 2025 (R2Q2). Red until R2 exists.
/// </summary>
public sealed class R2CostKpiTests(TestDatabase fx)
{
    private async Task PartLineAsync(Fx f, Guid order) =>
        await InsertAsync(fx, "work_order_part_line", new JsonObject
        {
            ["org_id"] = f.Org, ["id"] = Guid.CreateVersion7(), ["work_order_id"] = order, ["description"] = "Mechanical seal (QA)", ["quantity"] = 1m, ["state"] = "used",
            ["entered_by"] = f.C.AdminId, ["created_by"] = f.C.AdminId, ["updated_by"] = f.C.AdminId,
        });

    private static JsonObject Cost(DateTimeOffset frozen, decimal? labor, decimal? parts, decimal? other, decimal total, JsonObject? extra = null) => Merge(new JsonObject
    {
        ["labor_cost"] = labor, ["parts_cost"] = parts, ["other_cost"] = other, ["total_cost"] = total, ["cost_frozen_at"] = frozen,
        ["first_completed_at"] = frozen.AddHours(-2), ["first_closed_at"] = frozen,
    }, extra);

    // ================================================================================================ AC1 / AC2

    private async Task<Fx> ThreeOrdersAsync(string key)
    {
        var f = await FixtureAsync(fx, key);
        var (a, _) = await AssetAsync(fx, f, "Cost pump");
        await OrderAsync(fx, f, Cost(Chi(2025, 11, 8, 10), 200.00m, 50.00m, 25.00m, 275.00m), Line(a));
        var pre = await OrderAsync(fx, f, Cost(Chi(2025, 11, 5, 10), 100.00m, null, 0.00m, 100.00m), Line(a));
        await PartLineAsync(f, pre);
        await OrderAsync(fx, f, Cost(Chi(2025, 11, 6, 10), 80.00m, null, 20.00m, 100.00m), Line(a));
        return f;
    }

    [Fact] // RPT-11-AC1: labor 380.00, parts 50.00 known (not available for the order with a used part line: counted pre_cutover, never 0), other 45.00: the known components total 475.00
    public async Task RPT11_AC1_GivenThreeFrozenOrders_WhenCostByTypeComputed_ThenKnownTotalAndPartsNotAvailableCounted()
    {
        var f = await ThreeOrdersAsync("cost-type");

        var snap = await ComputeAsync(f.Admin, CostByType, f.Site, Nov);

        Value(snap, null, null, 475.00m, 2, "cost by type, known components");
        Assert.Equal(1, Count(await ExcludedAsync(fx, f.Org, snap), "pre_cutover"));
    }

    [Fact] // RPT-11-AC2: cost per work order 475.00 / 3 = 158.33 (Version 1); a month with no frozen order reads no_data
    public async Task RPT11_AC2_GivenThreeFrozenOrders_WhenCostPerOrderComputed_ThenOneFiftyEightThirtyThree()
    {
        var f = await ThreeOrdersAsync("cost-per-wo");

        var snap = await ComputeAsync(f.Admin, CostPerWo, f.Site, Nov);

        Value(snap, 475.00m, 3m, 158.33m, 2, "cost per work order");
        Assert.Equal(1, I(snap, "versionNo"));
        NoFigure(await ComputeAsync(f.Admin, CostPerWo, f.Site, new DateOnly(2025, 9, 1)), "no_data", "cost per order of an empty month");
    }

    // ================================================================================================ AC3 / AC4

    [Fact] // RPT-11-AC3: 300.00 over two asset lines and 100.00 over three (one removed line ignored): the allocated amounts add up to the order totals exactly (400.00)
    public async Task RPT11_AC3_GivenOrdersOnSeveralAssets_WhenCostPerAssetComputed_ThenAllocationSumsToTotals()
    {
        var f = await FixtureAsync(fx, "cost-asset");
        var assets = new List<Guid>();
        for (var i = 0; i < 4; i++) assets.Add((await AssetAsync(fx, f, "Alloc pump " + i)).Id);
        await OrderAsync(fx, f, Cost(Chi(2025, 11, 7, 10), 300.00m, 0m, 0m, 300.00m), Line(assets[0]), Line(assets[1]));
        await OrderAsync(fx, f, Cost(Chi(2025, 11, 8, 10), 100.00m, 0m, 0m, 100.00m), Line(assets[0]), Line(assets[1]), Line(assets[2]),
            Line(assets[3], removed: Chi(2025, 11, 8, 9)));

        var snap = await ComputeAsync(f.Admin, CostPerAsset, f.Site, Nov);

        Assert.True(N(snap, "numerator") == 400.00m, $"the allocation adds up to the order totals: {snap.ToJsonString()}");
    }

    [Fact] // RPT-11-AC4: frozen totals 400.00 planned and 600.00 reactive (one planned order that broke into the schedule counts reactive): planned share 400 / 1000 = 40.0 percent
    public async Task RPT11_AC4_GivenPlannedAndReactiveCost_WhenComputed_ThenFortyPercentPlanned()
    {
        var f = await FixtureAsync(fx, "cost-planned");
        var (a, _) = await AssetAsync(fx, f, "Planned cost pump");
        await OrderAsync(fx, f, Cost(Chi(2025, 11, 7, 10), 400.00m, 0m, 0m, 400.00m, new JsonObject { ["planned_work"] = true, ["broke_into_schedule"] = false }), Line(a));
        await OrderAsync(fx, f, Cost(Chi(2025, 11, 8, 10), 350.00m, 0m, 0m, 350.00m), Line(a));
        await OrderAsync(fx, f, Cost(Chi(2025, 11, 9, 10), 250.00m, 0m, 0m, 250.00m, new JsonObject { ["planned_work"] = true, ["broke_into_schedule"] = true }), Line(a));

        Value(await ComputeAsync(f.Admin, CostPlannedVsReactive, f.Site, Nov), 400.00m, 1000.00m, 40.0m, 1, "planned cost share");
    }

    // ================================================================================================ AC5 downtime cost and the rate source setting

    [Fact] // RPT-11-AC5 / RPT-13 (rate source): 12 h at the asset rate 85.00 + 6 h at the class rate 40.00 = 1260.00; the open interval and the interval without a rate are not costed and counted (2); a version with rate_source flat 50.00 in force for December costs every completed interval at 50.00 (12 + 6 + 3 = 21 h = 1050.00) while November keeps 1260.00
    public async Task RPT11_AC5_GivenRatedUnratedAndOpenIntervals_WhenDowntimeCostComputed_ThenTwelveSixtyAndFlatSettingLater()
    {
        var f = await FixtureAsync(fx, "cost-down");
        var (x, _) = await AssetAsync(fx, f, "Rated pump X");
        var (y, _) = await AssetAsync(fx, f, "Class-rated pump Y");
        var (z, _) = await AssetAsync(fx, f, "Open pump Z");
        var motorTag = "R2-" + Hex(8);
        var w = await R4Assets.CreateAssetAsync(f.Admin, R4Assets.NewAsset(f.C.X.S.MotorClass, f.Loc, "Unrated motor W", motorTag));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET created_at = TIMESTAMPTZ '2025-01-01 06:00:00+00' WHERE org_id = @o AND id = @a", ("o", f.Org), ("a", w));
        await RateAsync(f, "asset", x, null, 85.00m);
        await RateAsync(f, "asset_class", null, f.C.X.S.PumpClass, 40.00m);
        foreach (var month in new[] { 11, 12 })
        {
            await IntervalAsync(fx, f, x, Chi(2025, month, 10, 6), Chi(2025, month, 10, 18));
            await IntervalAsync(fx, f, y, Chi(2025, month, 12, 6), Chi(2025, month, 12, 12));
            await IntervalAsync(fx, f, w, Chi(2025, month, 14, 6), Chi(2025, month, 14, 9));
        }

        await IntervalAsync(fx, f, z, Chi(2025, 11, 20, 6), null);

        var nov = await ComputeAsync(f.Admin, CostDowntime, f.Site, Nov);
        Value(nov, null, null, 1260.00m, 2, "downtime cost November");
        var ex = await ExcludedAsync(fx, f.Org, nov);
        Assert.True(ex.Sum(kv => (int?)kv.Value ?? 0) >= 2 && Count(ex, "no_rate") == 1, $"the unrated and the open interval are counted: {ex.ToJsonString()}");

        var v2 = await DraftOkAsync(f.Admin, CostDowntime, Merge(await ParamsAsync(f.Admin, CostDowntime), new JsonObject { ["rate_source"] = "flat", ["flat_usd_per_hour"] = 50.00m }),
            await TodayAsync(fx, f.Org));
        var no = I(v2, "versionNo")!.Value;
        await Inv.OkAsync(await ApproveAsync(f.C.Admin2, CostDowntime, no), "approve the flat rate");
        var v1Id = await VersionIdAsync(fx, f.Org, CostDowntime, 1);
        var vnId = await VersionIdAsync(fx, f.Org, CostDowntime, no);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = DATE '2025-12-01' WHERE org_id = @o AND id = @v", ("o", f.Org), ("v", vnId));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = DATE '2025-01-01', effective_to = DATE '2025-11-30' WHERE org_id = @o AND id = @v",
            ("o", f.Org), ("v", v1Id));

        var dec = await ComputeAsync(f.Admin, CostDowntime, f.Site, new DateOnly(2025, 12, 1));
        Value(dec, null, null, 1050.00m, 2, "downtime cost December at the flat rate");
        Assert.Equal(no, I(dec, "versionNo"));
        Value(await ComputeAsync(f.Admin, CostDowntime, f.Site, Nov), null, null, 1260.00m, 2, "November still under version 1");
    }

    private Task RateAsync(Fx f, string appliesTo, Guid? asset, Guid? cls, decimal rate) =>
        InsertAsync(fx, "downtime_cost_rate", new JsonObject
        {
            ["org_id"] = f.Org, ["id"] = Guid.CreateVersion7(), ["applies_to"] = appliesTo, ["asset_id"] = asset, ["asset_class_id"] = cls, ["rate_per_hour"] = rate,
            ["effective_from"] = "2025-01-01", ["created_by"] = f.C.AdminId, ["updated_by"] = f.C.AdminId,
        });

    // ================================================================================================ AC6

    [Fact] // RPT-11-AC6: trailing 12 months of frozen cost 18000.00 over in-service replacement values 100000.00 + 50000.00 (one asset without a value excluded and counted) = 12.0 percent
    public async Task RPT11_AC6_GivenReplacementValues_WhenPctOfRavComputed_ThenTwelvePercentAndOneExcluded()
    {
        var f = await FixtureAsync(fx, "cost-rav");
        var (a, _) = await AssetAsync(fx, f, "RAV pump A");
        var (b, _) = await AssetAsync(fx, f, "RAV pump B");
        var (c, _) = await AssetAsync(fx, f, "RAV pump C");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET replacement_value = 100000.00 WHERE org_id = @o AND id = @a", ("o", f.Org), ("a", a));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET replacement_value = 50000.00 WHERE org_id = @o AND id = @a", ("o", f.Org), ("a", b));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET replacement_value = NULL WHERE org_id = @o AND id = @a", ("o", f.Org), ("a", c));
        await OrderAsync(fx, f, Cost(Chi(2025, 6, 10, 10), 10000.00m, 0m, 0m, 10000.00m), Line(a));
        await OrderAsync(fx, f, Cost(Chi(2025, 11, 10, 10), 8000.00m, 0m, 0m, 8000.00m), Line(b));

        var snap = await ComputeAsync(f.Admin, CostPctRav, f.Site, Nov);

        Value(snap, 18000.00m, 150000.00m, 12.0m, 1, "maintenance cost as percent of replacement value");
        Assert.True((await ExcludedAsync(fx, f.Org, snap)).Sum(kv => (int?)kv.Value ?? 0) >= 1, "the asset without a replacement value is counted");
    }

    // ================================================================================================ AC9 period attribution

    [Fact] // RPT-11-AC9: an order frozen at 2025-12-01 05:30 UTC (30 November 23:30 CST) belongs to November at the site; December has nothing (no_data)
    public async Task RPT11_AC9_GivenCostFrozenNearMidnightUtc_WhenMonthsComputed_ThenSiteLocalMonth()
    {
        var f = await FixtureAsync(fx, "cost-month");
        var (a, _) = await AssetAsync(fx, f, "Midnight pump");
        await OrderAsync(fx, f, Cost(new DateTimeOffset(2025, 12, 1, 5, 30, 0, TimeSpan.Zero), 100.00m, 0m, 0m, 100.00m), Line(a));

        Value(await ComputeAsync(f.Admin, CostByType, f.Site, Nov), null, null, 100.00m, 2, "November cost");
        NoFigure(await ComputeAsync(f.Admin, CostByType, f.Site, new DateOnly(2025, 12, 1)), "no_data", "December cost");
    }

    // ================================================================================================ AC8 disclosure (contract 0: per-site view_costs)

    private static readonly string[] CostSources = ["reports.view", "reports.export", "work_orders.view", "assets.view"];

    [Fact] // RPT-11-AC8 / contract 0: costs at both sites in November; a caller with the source verbs everywhere and view_costs at Site A only reads the roll-up trend restricted (no figure, never 0) and the Site A trend with its value; a caller with no view_costs reads Site A restricted; the snapshot recompute answer of an administrator carries the value
    public async Task RPT11_AC8_GivenMixedSiteCostCaller_WhenTrendRead_ThenRollupRestrictedAndPermittedSiteValued()
    {
        var f = await FixtureAsync(fx, "cost-gate", ownSite: false);
        var c = f.C;
        var (a, _) = await AssetAsync(fx, f, "Gate pump A");
        await OrderAsync(fx, f, Cost(Chi(2025, 11, 7, 10), 120.00m, 0m, 0m, 120.00m), Line(a));
        await OrderAsync(fx, f, Cost(Chi(2025, 11, 7, 10), 80.00m, 0m, 0m, 80.00m, new JsonObject { ["site_id"] = c.SiteB, ["location_id"] = c.X.S.Site2Room }), Line(c.X.Site2Asset));
        await ComputeAsync(c.Admin, CostByType, c.SiteA, Nov);
        await ComputeAsync(c.Admin, CostByType, c.SiteB, Nov);
        var all = await ComputeAsync(c.Admin, CostByType, null, Nov);
        Assert.Equal(200.00m, N(all, "value"));

        var mixed = await c.MixedAsync(fx, "costmix", CostSources, ["work_orders.view_costs"]);
        var none = await c.PermsAsync(fx, "costnone", [], CostSources);

        var rollup = Point(await Inv.StatusAsync(await TrendAsync(mixed.Client, CostByType, null, "month", 13), HttpStatusCode.OK, "roll-up trend"), Nov);
        Assert.True(rollup is not null && rollup["value"] is null && S(rollup, "reasonCode") == "restricted", $"mixed-site roll-up restricted: {rollup?.ToJsonString()}");
        var siteA = Point(await Inv.StatusAsync(await TrendAsync(mixed.Client, CostByType, c.SiteA, "month", 13), HttpStatusCode.OK, "Site A trend"), Nov);
        Assert.True(N(siteA, "value") == 120.00m, $"view_costs at Site A: the Site A figure shows: {siteA?.ToJsonString()}");
        var noneA = Point(await Inv.StatusAsync(await TrendAsync(none.Client, CostByType, c.SiteA, "month", 13), HttpStatusCode.OK, "no cost right"), Nov);
        Assert.True(noneA is not null && noneA["value"] is null && S(noneA, "reasonCode") == "restricted", $"no view_costs: restricted: {noneA?.ToJsonString()}");
    }

    [Fact] // RPT-11-AC8 / D16: a service-account key with the source verbs reads every cost KPI restricted on the live route (no value, numerator or denominator; never 0)
    public async Task RPT11_AC8_GivenServiceAccountKey_WhenCostKpisLive_ThenRestricted()
    {
        var c = await CtxAsync(fx, "r2-cost-key");
        var account = await Machine.ServiceAccountAsync(c.Admin, c.AdminId, "Cost BI " + Hex(6), CostSources);
        var key = (string)(await Machine.KeyAsync(c.Admin, account, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), CostSources))["key"]!;
        using var http = Machine.Machine(fx, key);

        foreach (var code in new[] { CostByType, CostPerWo, CostPlannedVsReactive, CostPerAsset, CostDowntime, CostPctRav })
        {
            var res = await http.GetAsync($"{Kpis}/{code}/live?siteId={c.SiteA}");
            var body = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"{code}: {(int)res.StatusCode} {body.ToJsonString()}");
            Assert.True(body["value"] is null && body["numerator"] is null && body["denominator"] is null && S(body, "reasonCode") == "restricted", $"{code}: {body.ToJsonString()}");
        }
    }

    // ================================================================================================ AC7 scrap (CO-R6-1) in the definitions

    [Fact] // RPT-11-AC7 / RPT-12-AC6 / contract 1: a cost or inventory KPI states the scrap cost rule in its built definition text: scrap rows at their booked cost, and the rows booked before the CO-R6-1 fix (at the average) named
    public async Task RPT11_AC7_GivenKpiLibrary_WhenDefinitionsRead_ThenScrapRuleStated()
    {
        var c = await CtxAsync(fx, "r2-cost-scrap");
        var items = await KpiListAsync(c.Admin);
        var texts = items.Where(k => S(k, "family") is "cost" or "inventory")
            .Select(k => (k["current"] as JsonObject) is { } cur ? $"{S(cur, "formulaText")} {S(cur, "inclusionRules")}" : string.Empty).ToList();
        Assert.Contains(texts, t => t.Contains("scrap", StringComparison.OrdinalIgnoreCase) && t.Contains("before", StringComparison.OrdinalIgnoreCase));
    }
}
