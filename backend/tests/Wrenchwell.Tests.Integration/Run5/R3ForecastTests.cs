using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R3a, the stock-aware PM parts forecast (PMS-17-R5-AC3, AC4, AC8, INV-19-AC5; r3_design.md section 4 "Scheduling"): per catalogue part the
/// demand over the horizon is set against available now plus on order (live PO lines, IOnOrderSource): enough | covered_by_order | short |
/// unknown (text lines), the stock label "tracked" when any catalogue line exists. One PM on a new asset, monthly from today + 5 with lead 3
/// (no generation in the test), so 60 days hold two cycles: part A needs 2 x 3 = 6 with 2 available and a Sent PO of 3 due in 20 days -> short
/// 1; part B needs 6 with 6 available -> enough; a text line -> unknown. Assumption Q22 (R5R3Support). Red until R3a exists.
/// </summary>
public sealed class R3ForecastTests(TestDatabase fx)
{
    private static DateOnly T => R3Pm.TodayIn(R1b.Chicago);

    private static Dictionary<string, object?> CatalogueLine(Guid part, string unitCode, string description) => new()
    {
        ["id"] = null, ["itemCode"] = null, ["description"] = description, ["quantity"] = 3m, ["unit"] = unitCode, ["partId"] = part,
    };

    private static JsonObject Item(JsonObject forecast, Guid? part, string description) =>
        R1b.Items(forecast).SingleOrDefault(i => part is { } p && R3Pm.S(i, "partId") == p.ToString())
        ?? R1b.Items(forecast).Single(i => (string?)i["description"] == description);

    [Fact] // PMS-17-R5-AC3 / AC4 / INV-19-AC5: 60 days: A short 1 (needs 6, available 2, on order 3 from a Sent PO), B enough (6 of 6), the text line unknown; stock "tracked"; the read writes nothing
    public async Task PMS17_R5_AC3_GivenDemandStockAndSentPo_WhenForecastRead_ThenShortEnoughUnknown()
    {
        var c = await R3Pm.CtxAsync(fx, "r5r3-forecast");
        var inv = await ForWoAsync(fx, c.X);
        var (a, room, main) = await StockedAsync(fx, inv, c.Site, 2m);
        var b = Id(await PartOkAsync(inv.Admin, PartBody(inv.Each)));
        await ReceiveOkAsync(inv.Admin, b, main, 6m, inv.Each, 2.5m);
        var po = await PoChainAsync(fx, inv, 3m, 4m, a, (room, main));
        Assert.Equal("sent", await PoStateAsync(fx, c.Org, po.Po));
        var code = await UnitCodeAsync(c.Admin, inv.Each);
        var body = R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 3);
        body["partLines"] = new List<Dictionary<string, object?>>
        {
            CatalogueLine(a, code, "Drive belt B-88 (synthetic R3)"), CatalogueLine(b, code, "V-belt A-42 (synthetic R3)"), R4Pm.PartLine("Thread sealant (synthetic R3)", 1m, "each"),
        };
        await R3Pm.ActivateAsync(fx, c, body);
        var ledger = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.stock_transaction");
        var reservations = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.stock_reservation");

        var f = await R4Pm.PartsForecastOkAsync(c.Admin, 60);

        Assert.Equal("tracked", (string?)f["stock"]);
        var ia = Item(f, a, "Drive belt B-88 (synthetic R3)");
        Assert.Equal(6m, R4Pm.Dec(ia["quantity"]));
        Assert.Equal(2m, Num(ia, "available"));
        Assert.Equal(3m, Num(ia, "onOrder"));
        Assert.Equal(1m, Num(ia, "shortage"));
        Assert.Equal("short", R3Pm.S(ia, "state"));
        var ib = Item(f, b, "V-belt A-42 (synthetic R3)");
        Assert.Equal(6m, Num(ib, "available"));
        Assert.Equal("enough", R3Pm.S(ib, "state"));
        Assert.Equal("unknown", R3Pm.S(Item(f, null, "Thread sealant (synthetic R3)"), "state"));
        Assert.Equal(ledger, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.stock_transaction")); // PMS-17-R5-AC8: the read writes nothing
        Assert.Equal(reservations, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.stock_reservation"));
    }
}
