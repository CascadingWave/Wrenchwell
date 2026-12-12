using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R1, INV-14c (valuation under the method in force; spec 3.6, 4.8; RC6, RC8, SA5): the stock value KPI (inv.stock_value) and the report
/// RW-PT-01 read app.part_valuation: under average the same figure as before (on hand x average), under FIFO the weighted cost of the open layers;
/// the report keeps average_unit_cost and gains valuation_unit_cost and costing_method; unpriced parts stay counted as unpriced; the count review
/// values a variance at the valuation cost; the cost-layers route and the part views are for work_orders.view_costs holders only (403
/// costs_not_visible; cost fields absent); another organization's part is 404 with the missing-part body; ledger rows carry costingMethod; the
/// layers route answers the last 50 consumptions newest first within the stated threshold. Red until the round exists. Each test owns its org.
/// QA seams: V1 the report row of a part is the item whose JSON contains its part number; numbers are read with Dec (number or numeric text).
/// V2 the KPI is computed through the registered IKpiCalculator "inv.stock_value" for site A at a fixed reference date (2099-12-31, never the run date).
/// </summary>
public sealed class Run16RoundR1ValuationReportTests(TestDatabase fx)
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

    private static async Task<string> PartNumberAsync(ApiClient c, Guid part) => (string)(await GetPartAsync(c, part))["partNumber"]!;

    [Fact] // INV-14c-AC1 (average): 5 at 2.00 and 5 at 2.80 on average (2.4000): KPI 24.00 and the report row stock_value 24.00 with average and valuation 2.4000, costing_method average (same figure as before the round)
    public async Task INV14c_AC1_GivenAverage_WhenValued_ThenSameFigureAsBefore()
    {
        var x = await CtxAsync(fx, "r16-val-avg");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 2.00m);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 2.80m);

        Assert.Equal(24.00m, (await StockValueKpiAsync(x)).Value);
        var row = await ReportRowAsync(x.Admin, x.SiteA, await PartNumberAsync(x.Admin, part));
        Assert.Equal(24.00m, Dec(row, "stock_value"));
        Assert.Equal(2.4m, Dec(row, "average_unit_cost"));
        Assert.Equal(2.4m, Dec(row, "valuation_unit_cost"));
        Assert.Equal("average", S(row, "costing_method"));
        Assert.Equal("average|2.4000", string.Join('|', (await ValuationAsync(fx, x.Org, part))!.Split('|')[..2]));
    }

    [Fact] // INV-14c-AC1 (FIFO): layers 5 at 2.00 and 5 at 2.80 (average 2.40): 24.00 at valuation 2.4000; after 5 issued (scrapped) the value is 14.00 at 2.8000 while the average column still shows 2.4000; an unpriced part on hand is counted as unpriced
    public async Task INV14c_AC1_GivenFifoLayers_WhenValuedBeforeAndAfterIssue_ThenOpenLayerValue()
    {
        var x = await CtxAsync(fx, "r16-val-fifo");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 2.00m);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 2.80m);
        var unpriced = await PartAsync(x);
        await ReceiveOkAsync(x.Admin, unpriced, main, 2m, x.Each);
        var number = await PartNumberAsync(x.Admin, part);

        var kpi = await StockValueKpiAsync(x);
        Assert.Equal(24.00m, kpi.Value);
        Assert.Equal(1, kpi.Excluded.TryGetValue(KpiExclusions.Unpriced, out var n) ? n : 0);
        var row = await ReportRowAsync(x.Admin, x.SiteA, number);
        Assert.Equal((24.00m, 2.4m, 2.4m, "fifo"), (Dec(row, "stock_value"), Dec(row, "valuation_unit_cost"), Dec(row, "average_unit_cost"), S(row, "costing_method")));

        await ScrapOkAsync(fx, x, part, main, 5m);

        Assert.Equal(14.00m, (await StockValueKpiAsync(x)).Value);
        row = await ReportRowAsync(x.Admin, x.SiteA, number);
        Assert.Equal((14.00m, 2.8m, 2.4m), (Dec(row, "stock_value"), Dec(row, "valuation_unit_cost"), Dec(row, "average_unit_cost")));
        Assert.Equal("fifo|2.8000|5.0000", await ValuationAsync(fx, x.Org, part));
        Assert.Null(Num(await ReportRowAsync(x.Admin, x.SiteA, await PartNumberAsync(x.Admin, unpriced)), "stock_value"));
    }

    [Fact] // INV-14c-AC3: under FIFO (5 left at 2.80, average 2.40) a count of 7 against 5 (variance +2) is valued at the valuation cost: 5.60, not 4.80
    public async Task INV14c_AC3_GivenFifo_WhenCountVarianceReviewed_ThenValuedAtValuationCost()
    {
        var x = await CtxAsync(fx, "r16-val-count");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 2.00m);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 2.80m);
        await ScrapOkAsync(fx, x, part, main, 5m);

        var (sheet, _) = await SubmittedCountAsync(x.Admin, room, _ => 7m, part);
        await StatusAsync(await CountReviewAsync(x.Admin2, sheet), HttpStatusCode.OK, "the approver opens the review");

        var value = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<decimal?>(c,
            "SELECT variance_value_usd FROM app.count_line WHERE sheet_id = @s AND part_id = @p", ("s", sheet), ("p", part)));
        Assert.Equal(5.60m, value);
    }

    [Fact] // INV-14c-AC2: Cara (inventory.view, no work_orders.view_costs) gets 403 costs_not_visible on the layers route and no cost field on the part; Dev (both) sees method, layers oldest first, valuation, next issue cost; Beta's part id answers 404 with the missing-part body
    public async Task INV14c_AC2_GivenCaraDevAndBeta_WhenLayersRead_ThenCostGateAndIsolation()
    {
        var x = await CtxAsync(fx, "r16-val-vis");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 2.00m);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 2.80m);
        var scrap = await ScrapOkAsync(fx, x, part, main, 2m);
        var cara = await x.RoleUserAsync(fx, "r16cara", "inventory.view");
        var dev = await x.RoleUserAsync(fx, "r16dev", "inventory.view", "work_orders.view_costs");

        await RefusedAsync(await cara.Client.GetAsync(CostLayers(part)), 403, "costs_not_visible", "Cara reads the layers");
        var caraKeys = AllKeys(await GetPartAsync(cara.Client, part)).ToHashSet();
        foreach (var k in new[] { "averageUnitCostUsd", "valuationUnitCostUsd", "nextIssueUnitCostUsd", "lastReceiptUnitCostUsd" })
            Assert.DoesNotContain(k, caraKeys);

        var view = await StatusAsync(await dev.Client.GetAsync(CostLayers(part)), HttpStatusCode.OK, "Dev reads the layers");
        Assert.Equal(part.ToString(), S(view, "partId"));
        Assert.Equal("fifo", S(view, "method"));
        Assert.Equal(2.5m, Dec(view, "valuationUnitCostUsd")); // (3 x 2.00 + 5 x 2.80) / 8
        Assert.Equal(2.4m, Dec(view, "averageUnitCostUsd"));
        Assert.Equal(2.0m, Dec(view, "nextIssueUnitCostUsd"));
        Assert.Equal(0m, Dec(view, "uncoveredQty"));
        var layers = Items(view["layers"]);
        Assert.Equal(["receive|5|3|2.0|open", "receive|5|5|2.8|open"],
            layers.Select(l => string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{S(l, "sourceKind")}|{Dec(l, "originalQty"):0.##}|{Dec(l, "remainingQty"):0.##}|{Dec(l, "unitCostUsd"):0.0###}|{S(l, "state")}")).ToList());
        Assert.True(Dec(layers[0], "seq") < Dec(layers[1], "seq"), "oldest first");
        var consumption = Assert.Single(Items(view["consumptions"]));
        Assert.Equal(scrap.ToString(), S(consumption, "transactionId"));
        Assert.Equal(2m, Dec(consumption, "quantityBase"));
        var detail = await GetPartAsync(dev.Client, part);
        Assert.Equal(("fifo", 2.5m, 2.0m), (S(detail, "costingMethod"), Dec(detail, "valuationUnitCostUsd"), Dec(detail, "nextIssueUnitCostUsd")));

        var beta = await CtxAsync(fx, "r16-val-visb");
        var betaPart = await PartAsync(beta);
        var other = await NotFoundBodyAsync(await dev.Client.GetAsync(CostLayers(betaPart)), "Dev reads Beta's part layers");
        var missing = await NotFoundBodyAsync(await dev.Client.GetAsync(CostLayers(Guid.CreateVersion7())), "Dev reads a missing part's layers");
        Assert.Equal(missing, other);
    }

    [Fact] // spec 4.8: ledger list rows carry costingMethod (fifo for rows posted under FIFO, average or null before) beside the cost for a cost viewer
    public async Task INV14c_GivenRowsBeforeAndAfterSwitch_WhenLedgerListed_ThenCostingMethodPerRow()
    {
        var x = await CtxAsync(fx, "r16-val-ledger");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        var before = await ReceiveOkAsync(x.Admin, part, main, 3m, x.Each, 2.00m);
        await SwitchAsync(x, "fifo");
        var after = await ReceiveOkAsync(x.Admin, part, main, 3m, x.Each, 3.00m);

        var rows = await ListAsync(x.Admin, $"{Transactions}?partId={part}");
        Assert.Equal("fifo", S(rows.Single(r => Id(r) == after), "costingMethod"));
        Assert.NotEqual("fifo", S(rows.Single(r => Id(r) == before), "costingMethod"));
    }

    [Fact] // performance floor (list endpoint with volume): 60 received and 55 single-unit scraps: the layers route answers 50 consumptions, newest first, within 2 seconds
    public async Task INV14c_GivenManyConsumptions_WhenLayersRead_ThenLastFiftyNewestFirstWithinThreshold()
    {
        var x = await CtxAsync(fx, "r16-val-perf");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 60m, x.Each, 1.50m);
        var reason = await ReasonAsync(fx, x.Org);
        var last = Guid.Empty;
        for (var i = 0; i < 55; i++)
            last = TxId(await StatusAsync(await ScrapAsync(x.Admin, AdjustBody(part, main, 1m, x.Each, reason)), HttpStatusCode.Created, $"scrap {i}"));

        var sw = Stopwatch.StartNew();
        var view = await StatusAsync(await x.Admin.GetAsync(CostLayers(part)), HttpStatusCode.OK, "layers");
        sw.Stop();

        var consumptions = Items(view["consumptions"]);
        Assert.Equal(50, consumptions.Length);
        Assert.Equal(last.ToString(), S(consumptions[0], "transactionId"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"the layers route answered in {sw.ElapsedMilliseconds} ms (threshold 2000 ms)");
    }
}
