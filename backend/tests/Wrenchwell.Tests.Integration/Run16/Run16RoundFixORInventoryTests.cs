using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round (orchestrator reviews R1 at 5ea3deeb: OR2, OR3, OR7), inventory valuation and cost-layer reads. Red first against
/// a8e11da8; each case states its expected red reason. Each test owns its organization (Inv.CtxAsync key). Synthetic data, USD.
/// OR2  app.part_valuation (M288) divides the priced open-layer value by the PRICED open quantity only, while the KPI and RW-PT-01 multiply by the
///      FULL on-hand quantity: an unpriced open layer is valued at the priced layers' cost (stock value overstated). Either fix the review allows
///      (divide by the whole open quantity, or value only the priced quantity and count the rest as unpriced) gives a stock value equal to the
///      priced open-layer value: that figure is asserted, never the mechanism.
/// OR3  GET /inventory/parts/{id}/cost-layers answers organization-wide layers and consumptions (with transaction ids of every site): the route
///      needs inventory.view on ALL sites (orchestrator ruling in review R2). Isolation with a control: a Site A only holder (inventory.view and
///      work_orders.view_costs) is 403; the same permissions on all sites is 200.
/// OR7  costing_method (ds_stock and ds_stock_movements) is a cost column like the USD columns: a report builder spec naming it without
///      work_orders.view_costs is 422 column_cost_forbidden (the R3BuilderTests answer for average_unit_cost), the Administrator gets it (control).
///      valuation_unit_cost was already a Usd (cost) column at 5ea3deeb: no test (does not reproduce).
/// </summary>
public sealed class Run16RoundFixORInventoryTests(TestDatabase fx)
{
    private static string Rows(Guid site) => $"{V1}/reports/RW-PT-01/rows?siteId={site}&pageSize=500";

    private async Task<KpiResult> StockValueKpiAsync(Ctx x) =>
        await fx.RunAsync(x.Org, async sp =>
        {
            var calc = sp.GetServices<IKpiCalculator>().Single(c => c.Code == "inv.stock_value");
            return await calc.ComputeAsync(new KpiSite(x.SiteA, "Main Plant", "UTC"), new KpiMoment(new DateOnly(2099, 12, 31), null), null!, CancellationToken.None);
        });

    private static async Task<JsonObject> ReportRowAsync(ApiClient c, Guid site, string partNumber)
    {
        var page = await StatusAsync(await c.GetAsync(Rows(site)), HttpStatusCode.OK, "GET RW-PT-01 rows");
        return Items(page["items"]).Single(r => r.ToJsonString().Contains(partNumber, StringComparison.Ordinal));
    }

    // ============================================================================ OR2

    // Expected red (a8e11da8): the KPI is 20.00 and the report row stock_value 20.00 (10 on hand x 2.0000, the valuation unit cost divided by the
    // 5 priced units only); the priced open-layer value is 10.00.
    [Fact] // OR2: FIFO, layers 5 at 2.00 and 5 unpriced (10 on hand): the stock value KPI and RW-PT-01 stock_value are 10.00 (the priced open value), never 20.00
    public async Task OR2_GivenFifoPricedAndUnpricedLayers_WhenValued_ThenStockValueIsThePricedOpenValue()
    {
        var x = await CtxAsync(fx, "r16-or2-mixed");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        // F1874 (disclosed same-round fix): a receipt without a price takes the part's running average, so an unpriced layer exists only while the
        // part has no average: the unpriced receipt comes FIRST (an opening without cost), then the priced one
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 2.00m);
        Assert.Equal(["receive 5.0000@null", "receive 5.0000@2.0000"], await OpenLayersAsync(fx, x.Org, part)); // premise: one unpriced, one priced open layer

        var kpi = await StockValueKpiAsync(x);
        Assert.True(kpi.Value == 10.00m, $"inv.stock_value is the priced open-layer value 10.00 (5 x 2.00; the 5 unpriced units add nothing), got {kpi.Value}");
        var number = (string)(await GetPartAsync(x.Admin, part))["partNumber"]!;
        var row = await ReportRowAsync(x.Admin, x.SiteA, number);
        Assert.True(Num(row, "stock_value") == 10.00m, $"RW-PT-01 stock_value is 10.00, got {row["stock_value"]?.ToJsonString() ?? "null"}");
    }

    // Expected red (a8e11da8): same overstatement after an issue: 3 unpriced and 5 at 2.00 left: the KPI is 16.00 (8 x 2.00, the priced cost
    // spread over the unpriced units too), not 10.00 (F1874: the unpriced receipt comes first, so the scrap consumes it oldest first)
    [Fact] // OR2 (after consumption, oldest first): 2 scrapped from the unpriced layer: 3 unpriced and 5 at 2.00 remain: the stock value is 10.00
    public async Task OR2_GivenFifoPricedLayerPartlyConsumed_WhenValued_ThenUnpricedRemainderAddsNothing()
    {
        var x = await CtxAsync(fx, "r16-or2-used");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 2.00m);
        await ScrapOkAsync(fx, x, part, main, 2m);
        Assert.Equal(["receive 3.0000@null", "receive 5.0000@2.0000"], await OpenLayersAsync(fx, x.Org, part)); // premise: the scrap took the oldest (unpriced)

        var kpi = await StockValueKpiAsync(x);
        Assert.True(kpi.Value == 10.00m, $"inv.stock_value is 5 x 2.00 = 10.00 (the 3 unpriced add nothing), got {kpi.Value}");
    }

    // ============================================================================ OR3

    // Expected red (a8e11da8): the Site A only holder gets 200 with the organization's layers and consumption transaction ids (the route has no
    // OnAllSites; CanSeeCostsAsync passes on any site).
    [Fact] // OR3 (security, isolation with a control): Site A only (inventory.view + work_orders.view_costs) is 403 on the cost-layers route and the body carries no layer or transaction id; the same permissions on all sites is 200
    public async Task OR3_GivenSingleSiteInventoryViewer_WhenCostLayersRead_Then403AndAllSitesControl200()
    {
        var x = await CtxAsync(fx, "r16-or3");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (_, mainA) = await StoreroomAsync(fx, x, x.SiteA);
        var (_, mainB) = await StoreroomAsync(fx, x, x.SiteB);
        await ReceiveOkAsync(x.Admin, part, mainA, 5m, x.Each, 2.00m);
        await ReceiveOkAsync(x.Admin, part, mainB, 5m, x.Each, 3.00m);
        var scrapB = await ScrapOkAsync(fx, x, part, mainB, 1m); // a Site B consumption: its transaction id must not reach a Site A only caller

        var siteA = await SiteRoleUserAsync(fx, x, "or3sitea", [x.SiteA], "inventory.view", "work_orders.view_costs");
        var all = await SiteRoleUserAsync(fx, x, "or3all", [], "inventory.view", "work_orders.view_costs");

        var refused = await siteA.Client.GetAsync(CostLayers(part));
        var body = await refused.Content.ReadAsStringAsync();
        Assert.True(refused.StatusCode == HttpStatusCode.Forbidden, $"a Site A only inventory.view holder is refused 403 on the organization-wide layers, got {(int)refused.StatusCode}: {body}");
        Assert.DoesNotContain(scrapB.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"layers\"", body, StringComparison.Ordinal);

        var view = await StatusAsync(await all.Client.GetAsync(CostLayers(part)), HttpStatusCode.OK, "control: the all-sites holder reads the layers");
        Assert.Equal(part.ToString(), S(view, "partId"));
        Assert.Contains(Items(view["consumptions"]), c => S(c, "transactionId") == scrapB.ToString());
    }

    // ============================================================================ OR7

    // Expected red (a8e11da8): costing_method is a plain Text column (no Cost flag): the builder answers 200 to a caller without
    // work_orders.view_costs, on both datasets.
    [Theory] // OR7: costing_method without work_orders.view_costs is 422 column_cost_forbidden on ds_stock and ds_stock_movements; the Administrator runs the same spec (control); the spec without it runs for the caller
    [InlineData("ds_stock", "on_hand", "r16-or7-st")]
    [InlineData("ds_stock_movements", "quantity_base", "r16-or7-mv")]
    public async Task OR7_GivenCostingMethodColumnWithoutCostVerb_WhenBuilderRuns_Then422CostForbidden(string dataset, string other, string key)
    {
        var x = await CtxAsync(fx, key);
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 2m, x.Each, 3.25m);
        var plain = await SiteRoleUserAsync(fx, x, "or7plain", [], "reports.view", "reports.create", "inventory.view");

        await Run6.R3Fix.RefusedCodeAsync(await Run6.R3Fix.BuildAsync(plain.Client, Run6.R3Fix.Spec(dataset, ["part", other, "costing_method"])), 422, "column_cost_forbidden",
            $"{dataset}.costing_method without work_orders.view_costs");
        await StatusAsync(await Run6.R3Fix.BuildAsync(x.Admin, Run6.R3Fix.Spec(dataset, ["part", other, "costing_method"])), HttpStatusCode.OK, "control: the Administrator");
        await StatusAsync(await Run6.R3Fix.BuildAsync(plain.Client, Run6.R3Fix.Spec(dataset, ["part", other])), HttpStatusCode.OK, "control: no cost column");
    }
}
