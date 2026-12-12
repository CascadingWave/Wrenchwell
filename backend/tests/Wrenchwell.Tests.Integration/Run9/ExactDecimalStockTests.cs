using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1a, PEN-08 (verify and test, tag REUSE): exact decimal stock quantities against the database over the EXISTING Run 5 inventory code
/// (M059, StockMath, the receive route). No stock code is built in Run 9, so these tests are EXPECTED TO PASS at once; they are the named
/// evidence SAF-K1-22 found missing (oz to lb). A fixture part "R-410A cylinder (synthetic)" with base unit lb at scale 3 and an oz conversion
/// with factor_to_base 0.062500 (data, nothing seeded, D30), received into a storeroom at the organization's main site (the Run 5 Inv helpers,
/// default host, real clock). Synthetic data only.
/// </summary>
public sealed class ExactDecimalStockTests(TestDatabase fx)
{
    private sealed record Fixture(Inv.Ctx X, Guid Lb, Guid Oz, Guid Part, Guid Bin);

    private async Task<Fixture> FixtureAsync(string key)
    {
        var x = await Inv.CtxAsync(fx, key + "-" + R9Calc.Hex());
        var lb = await Inv.UnitAsync(x.Admin, "Pound scale 3 (QA)", "weight", 3);
        var oz = await Inv.UnitAsync(x.Admin, "Ounce (QA)", "weight", 4);
        var part = Inv.Id(await Inv.PartOkAsync(x.Admin, Inv.PartBody(lb, description: "R-410A cylinder (synthetic)")));
        await Inv.OkAsync(await Inv.ConversionAsync(x.Admin, part, oz, 0.062500m), "oz conversion 0.062500");
        var (_, bin) = await Inv.StoreroomAsync(fx, x, x.SiteA);
        return new Fixture(x, lb, oz, part, bin);
    }

    [Fact] // PEN-08-AC1: ten receipts of 0.1 lb into storeroom Main give on_hand exactly 1.0000 (numeric, never 0.9999999)
    public async Task PEN08_AC1_TenTimesPointOneLbIsExactlyOne()
    {
        var f = await FixtureAsync("r9p08a");
        for (var i = 0; i < 10; i++) await Inv.ReceiveOkAsync(f.X.Admin, f.Part, f.Bin, 0.1m, f.Lb);

        Assert.Equal("1.0000", await Inv.OnHandTextAsync(fx, f.X.Org, f.Part, f.Bin));
        Assert.Equal(1m, await Inv.OnHandAsync(fx, f.X.Org, f.Part, f.Bin));
    }

    [Fact] // PEN-08-AC2: 16 oz is received as quantity_base 1.0000 lb and entered_quantity 16.0000 oz, and inventory.stock.received is audited for the transaction
    public async Task PEN08_AC2_SixteenOzIsExactlyOneLb()
    {
        var f = await FixtureAsync("r9p08b");
        var seq = await Inv.MaxSeqAsync(fx, f.X.Org);
        var tx = await Inv.ReceiveOkAsync(f.X.Admin, f.Part, f.Bin, 16m, f.Oz);

        var row = await fx.AsAppAsync(f.X.Org, c => Sql.RowsAsync(c, "SELECT quantity_base::text, entered_quantity::text FROM app.stock_transaction WHERE id = @t", ("t", tx)));
        Assert.Equal(["1.0000|16.0000"], row);
        Assert.Equal("1.0000", await Inv.OnHandTextAsync(fx, f.X.Org, f.Part, f.Bin));
        Assert.Equal(1L, await Inv.AuditSinceAsync(fx, f.X.Org, Inv.Received, seq));
    }

    [Fact] // PEN-08-AC3 (negative): 1 oz (0.0625 lb needs 4 decimals at scale 3, allow_inexact_conversion off) is refused 422 conversion_not_exact with the plain message; nothing stored, no audit row
    public async Task PEN08_AC3_OneOzIsRefusedAsInexactAtScale3()
    {
        var f = await FixtureAsync("r9p08c");
        var seq = await Inv.MaxSeqAsync(fx, f.X.Org);
        var res = await Inv.ReceiveAsync(f.X.Admin, Inv.ReceiveBody(f.Part, f.Bin, 1m, f.Oz));

        var body = await Inv.RefusedAsync(res, 422, "conversion_not_exact", "1 oz receipt");
        Assert.Contains("This quantity does not convert exactly to the base unit of the part (it would need more than 3 decimals)", body.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(0L, await Inv.LedgerRowsAsync(fx, f.X.Org, f.Part));
        Assert.Equal(0L, await Inv.AuditSinceAsync(fx, f.X.Org, Inv.Received, seq));
    }

    [Fact] // PEN-08-AC6: a user of B cannot see A's stock transaction (404 for A's part, no row in B's ledger, none at the database floor); negative control: A reads it with the exact quantities
    public async Task PEN08_AC6_GivenOtherOrganization_WhenReadingTransaction_ThenNotFoundAndOwnerReads()
    {
        var a = await FixtureAsync("r9p08d");
        var b = await FixtureAsync("r9p08e");
        var tx = await Inv.ReceiveOkAsync(a.X.Admin, a.Part, a.Bin, 16m, a.Oz);
        await Inv.ReceiveOkAsync(b.X.Admin, b.Part, b.Bin, 16m, b.Oz);

        Assert.Equal(HttpStatusCode.NotFound, (await b.X.Admin.GetAsync($"{Inv.Parts}/{a.Part}")).StatusCode);
        var strangerLedger = await b.X.Admin.GetAsync($"{Inv.Transactions}?partId={a.Part}");
        var strangerText = await strangerLedger.Content.ReadAsStringAsync();
        Assert.True(strangerLedger.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.OK, $"B's ledger query: {(int)strangerLedger.StatusCode}");
        Assert.DoesNotContain(tx.ToString(), strangerText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.stock_transaction WHERE id = @t", ("t", tx)));

        var own = await Inv.ListAsync(a.X.Admin, $"{Inv.Transactions}?partId={a.Part}");
        Assert.Contains(own, t => Inv.Id(t) == tx); // negative control: the owner reads it
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.stock_transaction WHERE id = @t AND quantity_base = 1.0000 AND entered_quantity = 16.0000", ("t", tx)));
    }
}
