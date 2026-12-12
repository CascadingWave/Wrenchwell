using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run17.R17C;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R2 (carried Run 16 FIFO findings; FX17-13 OR55, F1904 RS; FX17-17 OR62). Red first (QA Engineer), tests only; grounded at 2fcf0ee9.
/// OR55 (StockLedger.cs:27-36 ConsumeTransitLossAsync -> FifoCosting.cs:146-151 consumes the head layers at receive time; TransferService.cs:269):
///      CONTRACT (F1904): the lost units of a transfer received short are costed at the shipped row's unit cost: open layers AT that cost first
///      (oldest first), then the head. Arranged so the head layer changes between the ship and the receipt.
/// OR62 (FifoCosting.cs:80-85 joins the line's out_transaction_id; null falls through to the head cost; TransferService.cs:269 skips the
///      transit loss when it is null): CONTRACT: fall back to the earliest non-reversal transfer_out row with source transfer_line and source id =
///      the line. The null out_transaction_id is forged as superuser (the bookkeeping columns stay writable, M061 tg_a_stock_transfer_line_rules).
/// </summary>
public sealed class Run17RoundR2TransferCostTests(TestDatabase fx)
{
    private sealed record Shipped(Ctx X, Guid Part, Guid Transfer, Guid Line, Guid OutRow, Guid Main1, Guid Main2);

    /// <summary>FIFO, layers in Site A storeroom 1 received in order; a transfer of 4 to storeroom 2 shipped (its row costed at the head layer).</summary>
    private async Task<Shipped> ShippedAsync(string key, params (decimal Q, decimal C)[] receipts)
    {
        var x = await CtxAsync(fx, key);
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (room1, main1) = await StoreroomAsync(fx, x, x.SiteA);
        var (room2, main2) = await StoreroomAsync(fx, x, x.SiteA);
        foreach (var (q, c) in receipts) await ReceiveOkAsync(x.Admin, part, main1, q, x.Each, c);
        var t = await CreateTransferOkAsync(x.Admin, room1, room2, TransferLine(part, main1, main2, 4m));
        await OkAsync(await ShipAsync(x.Admin, Id(t)), "ship 4");
        var line = FirstLineId(t);
        return new Shipped(x, part, Id(t), line, await OutRowAsync(fx, x.Org, line), main1, main2);
    }

    /// <summary>Layers 2 at 2.00, 5 at 3.00, 5 at 2.00; 4 shipped at 2.0000 (head); then a scrap of 2 empties the 2.00 head: open 5@3.00, 5@2.00.</summary>
    private async Task<Shipped> HeadMovedAsync(string key)
    {
        var s = await ShippedAsync(key, (2m, 2.00m), (5m, 3.00m), (5m, 2.00m));
        Assert.Equal("2.0000|fifo", await RowCostAsync(fx, s.X.Org, s.OutRow)); // premise: shipped at the head layer cost
        await ScrapOkAsync(fx, s.X, s.Part, s.Main1, 2m);
        Assert.Equal(["receive 5.0000@3.0000", "receive 5.0000@2.0000"], await OpenLayersAsync(fx, s.X.Org, s.Part)); // premise: the head is now 3.00
        await AssertInvariantAsync(fx, s.X.Org, s.Part, "before the short receipt");
        return s;
    }

    // Expected red (2fcf0ee9): the 3 lost units are consumed from the head at receive time (3 at 3.00): open 2@3.00, 5@2.00; consumption
    // "receive#2|3.0000|3.0000".
    [Fact] // OR55 (F1904): shipped at 2.00, the head moved to 3.00 before the receipt; 1 of 4 received (3 lost): the 3 lost leave the 2.00 layer (open 5@3.00, 2@2.00), the consumption rows on the shipping row at 2.0000; invariant holds
    public async Task OR55_GivenHeadChangedBetweenShipAndReceive_WhenReceivedShort_ThenLostUnitsAtShippedRowCost()
    {
        var s = await HeadMovedAsync("r17-r2-or55");

        await OkAsync(await ReceiveTransferAsync(s.X.Admin, s.Transfer, s.Line, 1m, await ReasonAsync(fx, s.X.Org)), "receive 1 of 4 with a shortfall reason");

        Assert.Equal("received", await TransferStateAsync(fx, s.X.Org, s.Transfer));
        Assert.Equal(["receive 5.0000@3.0000", "receive 2.0000@2.0000"], await OpenLayersAsync(fx, s.X.Org, s.Part));
        Assert.Equal(["receive#3|3.0000|2.0000"], await ConsumptionsAsync(fx, s.X.Org, s.OutRow));
        await AssertInvariantAsync(fx, s.X.Org, s.Part, "after the short receipt");
    }

    [Fact] // OR55 cross-org: organization B receiving A's transfer short answers 404; A's transfer stays in transit, layers and consumptions unchanged
    public async Task OR55_CrossOrg_GivenOtherOrgTransfer_WhenReceivedShort_Then404AndNothingChanges()
    {
        var s = await HeadMovedAsync("r17-r2-or55x");
        var layers = await LayersAsync(fx, s.X.Org, s.Part);
        var beta = await CtxAsync(fx, "r17-r2-or55x-beta");

        Assert.Equal(HttpStatusCode.NotFound, (await ReceiveTransferAsync(beta.Admin, s.Transfer, s.Line, 1m, await ReasonAsync(fx, beta.Org))).StatusCode);

        Assert.Equal("in_transit", await TransferStateAsync(fx, s.X.Org, s.Transfer));
        Assert.Equal(layers, await LayersAsync(fx, s.X.Org, s.Part));
        Assert.Empty(await ConsumptionsAsync(fx, s.X.Org, s.OutRow));
    }

    [Fact] // OR55 replay: the short receipt sent twice with one operation id answers the first result: one transfer_in row, the loss consumed once
    public async Task OR55_Replay_GivenSameOperationId_WhenReceivedShortTwice_ThenOneEffect()
    {
        var s = await HeadMovedAsync("r17-r2-or55r");
        var reason = await ReasonAsync(fx, s.X.Org);
        var op = Guid.NewGuid().ToString();

        var first = await ReceiveTransferAsync(s.X.Admin, s.Transfer, s.Line, 1m, reason, op);
        var firstText = await BodyAsync(first);
        var layers = await LayersAsync(fx, s.X.Org, s.Part);
        var consumed = await ConsumptionsAsync(fx, s.X.Org, s.OutRow);
        var second = await ReceiveTransferAsync(s.X.Admin, s.Transfer, s.Line, 1m, reason, op);

        Assert.True(first.IsSuccessStatusCode, $"receive: {(int)first.StatusCode} {firstText}");
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(firstText), JsonNode.Parse(await BodyAsync(second))), "the replay answers the first body");
        Assert.Equal(1L, await LedgerRowsAsync(fx, s.X.Org, s.Part, "transfer_in"));
        Assert.Equal(layers, await LayersAsync(fx, s.X.Org, s.Part));
        Assert.Equal(consumed, await ConsumptionsAsync(fx, s.X.Org, s.OutRow));
        Assert.Equal(3m, (decimal)consumed.Sum(c => decimal.Parse(c.Split('|')[1], System.Globalization.CultureInfo.InvariantCulture))); // the 3 lost, once
        await AssertInvariantAsync(fx, s.X.Org, s.Part, "after the replay");
    }

    // Expected red (2fcf0ee9): with out_transaction_id NULL the receiving leg takes the head cost (3.0000) and the transit loss is skipped, so
    // the open layers keep 4 while on hand is 1 (invariant 4 vs 1).
    [Fact] // OR62: layers 6 at 2.00, 4 at 3.00; 4 shipped at 2.0000; a scrap of 6 empties the 2.00 layer; the line's out_transaction_id is NULL: 1 of 4 received: the transfer_in row is costed at the shipping row (2.0000, found by source) and the 3 lost leave the layers (open 1@3.00); invariant holds
    public async Task OR62_GivenLineWithoutOutTransactionId_WhenReceivedShort_ThenShippingRowFoundBySourceAndLossConsumed()
    {
        var s = await ShippedAsync("r17-r2-or62", (6m, 2.00m), (4m, 3.00m));
        Assert.Equal("2.0000|fifo", await RowCostAsync(fx, s.X.Org, s.OutRow)); // premise
        await ScrapOkAsync(fx, s.X, s.Part, s.Main1, 6m);
        Assert.Equal(["receive 4.0000@3.0000"], await OpenLayersAsync(fx, s.X.Org, s.Part)); // premise: the 4 in transit are the 3.00 layer
        await fx.SuperExecAsync("UPDATE app.stock_transfer_line SET out_transaction_id = NULL, row_version = row_version + 1 WHERE org_id = @o AND id = @l", ("o", s.X.Org), ("l", s.Line));
        Assert.Equal(Guid.Empty, await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT out_transaction_id FROM app.stock_transfer_line WHERE id = @l", ("l", s.Line)))); // premise: NULL

        await OkAsync(await ReceiveTransferAsync(s.X.Admin, s.Transfer, s.Line, 1m, await ReasonAsync(fx, s.X.Org)), "receive 1 of 4 with a shortfall reason");

        Assert.Equal("2.0000|fifo", await ReceivedRowCostAsync(fx, s.X.Org, s.Line));
        Assert.Equal(["receive 1.0000@3.0000"], await OpenLayersAsync(fx, s.X.Org, s.Part));
        await AssertInvariantAsync(fx, s.X.Org, s.Part, "after the short receipt of a line without its shipping row id");
    }
}
