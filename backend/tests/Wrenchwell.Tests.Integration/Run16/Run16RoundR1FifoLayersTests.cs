using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R1, INV-14a (FIFO layers; spec 4.2 to 4.6, 9; RS2, RS3, RC1, RC4, RC5) and INV-14b-AC2 (a held price-variance line gets its layer only
/// when approved): the lazy cut-over opening at the then-current average (on hand of every bin plus in transit), receipt layers, issue oldest
/// first across layers with the weighted 4-decimal row cost, the work order line cost from the row, the tail return layer, the net-zero scrap-mode
/// return, positive (at the average) and negative adjustments, layer-neutral transfers, reversals undone through the consumption rows, return to
/// vendor, the negative-stock override shortfall and its cover by the next receipt, switching back to average and to FIFO again, and the
/// invariant (open layers - uncovered = on hand + in transit, R16 H5) after every step. Red until the round exists. Synthetic data.
/// Organization "r16-fifo" is on FIFO for every test (each test owns its part and storeroom); tests that move the method own their organization.
/// </summary>
public sealed class Run16RoundR1FifoLayersTests(TestDatabase fx)
{
    private async Task<Wo> FifoAsync(string key = "r16-fifo")
    {
        var w = await WoAsync(fx, key);
        await SwitchAsync(w.I, "fifo");
        return w;
    }

    /// <summary>A new part and storeroom at site A of <paramref name="w"/> with one manual receipt per (quantity, cost) into MAIN, in order.</summary>
    private static async Task<(Guid Part, Guid Room, Guid Main, Guid[] Receipts)> LayeredAsync(TestDatabase fx, Wo w, params (decimal Q, decimal? C)[] receipts)
    {
        var part = await PartAsync(w.I);
        var (room, main) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        var ids = new List<Guid>();
        foreach (var (q, c) in receipts) ids.Add(await ReceiveOkAsync(w.Admin, part, main, q, w.I.Each, c));
        return (part, room, main, [.. ids]);
    }

    // ------------------------------------------------------------------------------------------- cut-over opening (spec 4.2, RS3)

    [Fact] // spec 4.2 rule 2-3 / RS3: 10 at 4.00 on average (8 on hand + 2 in transit) then the switch: no layer until the part's first post; the first post (a receipt of 5 at 4.50) opens one cutover_opening layer of 10 at 4.0000 (no source row) and then the receipt layer; rows before the switch keep costing_method NULL
    public async Task INV14a_RS3_GivenStockOnAverage_WhenFirstPostAfterSwitch_ThenLazyOpeningAtAverageIncludingInTransit()
    {
        var w = await WoAsync(fx, "r16-fifo-open");
        var part = await PartAsync(w.I);
        var (room1, main1) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        var (room2, main2) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        await ReceiveOkAsync(w.Admin, part, main1, 10m, w.I.Each, 4.00m);
        var transfer = await CreateTransferOkAsync(w.Admin, room1, room2, TransferLine(part, main1, main2, 2m));
        await OkAsync(await ShipAsync(w.Admin, Id(transfer)), "ship 2 (in transit)");
        var untouched = await PartAsync(w.I);
        await ReceiveOkAsync(w.Admin, untouched, main1, 3m, w.I.Each, 7.00m);

        await SwitchAsync(w.I, "fifo");
        Assert.Equal(0L, await LayerCountAsync(fx, w.Org, part)); // lazy: the switch writes the cut-over row and nothing else
        Assert.Equal("fifo|4.0000", string.Join('|', (await ValuationAsync(fx, w.Org, part))!.Split('|')[..2])); // the view values a part not yet posted at the average

        var receipt = await ReceiveOkAsync(w.Admin, part, main1, 5m, w.I.Each, 4.50m);

        Assert.Equal(["1|cutover_opening|10.0000|10.0000|4.0000|open", "2|receive|5.0000|5.0000|4.5000|open"], await LayersAsync(fx, w.Org, part));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.part_cost_layer WHERE part_id = @p AND source_kind = 'cutover_opening' AND source_transaction_id IS NOT NULL", ("p", part)));
        Assert.Equal(receipt, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT source_transaction_id FROM app.part_cost_layer WHERE part_id = @p AND source_kind = 'receive'", ("p", part))));
        Assert.Equal("4.5000|fifo", await RowCostAsync(fx, w.Org, receipt));
        // F1825 (disclosed same-round adaptation; spec 3.5: a new row records the method it was costed under): rows before the switch are average, never fifo
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.stock_transaction WHERE part_id = @p AND id <> @r AND costing_method IS DISTINCT FROM 'average'", ("p", part), ("r", receipt)));
        await AssertInvariantAsync(fx, w.Org, part, "after the opening (8 on hand + 2 in transit + 5 received)");
        // the part never posted after the switch has no layer and is valued at its average
        Assert.Equal(0L, await LayerCountAsync(fx, w.Org, untouched));
        Assert.Equal("fifo|7.0000", string.Join('|', (await ValuationAsync(fx, w.Org, untouched))!.Split('|')[..2]));
    }

    [Fact] // spec 4.2 rule 2: a part with no stock at the switch gets no opening layer (quantity 0 creates none); its first receipt is layer 1
    public async Task INV14a_RS3_GivenNoStockAtSwitch_WhenFirstReceived_ThenNoOpeningLayer()
    {
        var w = await FifoAsync();
        var (part, _, _, _) = await LayeredAsync(fx, w, (3m, 1.25m));
        Assert.Equal(["1|receive|3.0000|3.0000|1.2500|open"], await LayersAsync(fx, w.Org, part));
    }

    // ------------------------------------------------------------------------------------------- issue oldest first (spec 4.3, 4.4)

    [Fact] // INV-14a-AC1: SEAL-10 layers 10 at 2.00, 5 at 2.50, 5 at 3.00; a work order issues 12 then 3: rows 2.0833 and 2.5000 (costing_method fifo), remaining 0, 0, 5, line costs 25.00 and 7.50, consumption rows the exact split; audit payload carries costingMethod and layersConsumed
    public async Task INV14a_AC1_GivenThreeLayers_WhenTwelveThenThreeIssued_ThenOldestFirstWeightedCosts()
    {
        var w = await FifoAsync();
        var (part, room, main, _) = await LayeredAsync(fx, w, (10m, 2.00m), (5m, 2.50m), (5m, 3.00m));
        var wo = await OrderAsync(fx, w);
        var line1 = await CatalogueLineAsync(w.Admin, wo, part, 12m, room);
        var line2 = await CatalogueLineAsync(w.Admin, wo, part, 3m, room);
        var seq = await MaxSeqAsync(fx, w.Org);

        var first = await IssueOkAsync(fx, w, wo, line1, main, 12m);
        Assert.Equal("2.0833|fifo", await RowCostAsync(fx, w.Org, first));
        Assert.Equal(["receive#1|10.0000|2.0000", "receive#2|2.0000|2.5000"], await ConsumptionsAsync(fx, w.Org, first));
        Assert.Equal(25.00m, Dec(await LineRowAsync(fx, w.Org, line1), "line_cost_usd")); // StockMath.LineCostUsd(12, 2.0833) = 24.9996 -> 25.00
        var payload = await AuditTextSinceAsync(fx, w.Org, Issued, seq);
        // F1831 (disclosed same-round adaptation): the audit store keeps payload keys in snake_case (bin_id, costing_method)
        Assert.Contains("\"costing_method\": \"fifo\"", payload, StringComparison.Ordinal);
        Assert.Contains("\"layers_consumed\": 2", payload, StringComparison.Ordinal);
        await AssertInvariantAsync(fx, w.Org, part, "after the issue of 12");

        var second = await IssueOkAsync(fx, w, wo, line2, main, 3m);
        Assert.Equal("2.5000|fifo", await RowCostAsync(fx, w.Org, second));
        Assert.Equal(["receive#2|3.0000|2.5000"], await ConsumptionsAsync(fx, w.Org, second));
        Assert.Equal(7.50m, Dec(await LineRowAsync(fx, w.Org, line2), "line_cost_usd"));
        Assert.Equal(["1|receive|10.0000|0.0000|2.0000|exhausted", "2|receive|5.0000|0.0000|2.5000|exhausted", "3|receive|5.0000|5.0000|3.0000|open"],
            await LayersAsync(fx, w.Org, part));
        await AssertInvariantAsync(fx, w.Org, part, "after the issue of 3");
    }

    [Fact] // spec 4.4: a consumed unpriced layer (an opening without cost and no average) makes the row cost NULL (never 0); the line cost is "Not available" (null)
    public async Task INV14a_GivenUnpricedLayer_WhenIssued_ThenRowAndLineCostNull()
    {
        var w = await FifoAsync();
        var (part, room, main, _) = await LayeredAsync(fx, w, (2m, null));
        Assert.Equal(["1|receive|2.0000|2.0000|null|open"], await LayersAsync(fx, w.Org, part));
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 1m, room);

        var row = await IssueOkAsync(fx, w, wo, line, main, 1m);

        Assert.Equal("null|fifo", await RowCostAsync(fx, w.Org, row));
        Assert.Null(S(await LineRowAsync(fx, w.Org, line), "line_cost_usd"));
    }

    [Fact] // spec 4.4 / 4.6: a manual scrap and a negative adjust consume oldest first with the weighted row cost; a positive adjust (count gain, RC4) is a layer 'adjust' at the current average, the average unchanged
    public async Task INV14a_GivenScrapAndAdjusts_WhenPosted_ThenConsumeOldestFirstAndGainAtAverage()
    {
        var w = await FifoAsync();
        var (part, _, main, _) = await LayeredAsync(fx, w, (4m, 1.00m), (4m, 3.00m));
        var scrap = await ScrapOkAsync(fx, w.I, part, main, 2m);
        Assert.Equal("1.0000|fifo", await RowCostAsync(fx, w.Org, scrap));
        var shrink = await AdjustOkAsync(fx, w.I, part, main, -4m);
        Assert.Equal("2.0000|fifo", await RowCostAsync(fx, w.Org, shrink)); // 2 at 1.00 + 2 at 3.00
        Assert.Equal(["receive#1|2.0000|1.0000", "receive#2|2.0000|3.0000"], await ConsumptionsAsync(fx, w.Org, shrink));
        await AssertInvariantAsync(fx, w.Org, part, "after scrap and shrink");

        var average = (await PartCostAsync(fx, w.Org, part)).Split('|')[2];
        var gain = await AdjustOkAsync(fx, w.I, part, main, 1m);
        Assert.Equal($"adjust 1.0000@{average}", (await OpenLayersAsync(fx, w.Org, part)).Last());
        Assert.Equal(average, (await PartCostAsync(fx, w.Org, part)).Split('|')[2]);
        Assert.Equal(gain, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT source_transaction_id FROM app.part_cost_layer WHERE part_id = @p AND source_kind = 'adjust'", ("p", part))));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.part_cost_layer_consumption WHERE transaction_id = @t", ("t", gain)));
        await AssertInvariantAsync(fx, w.Org, part, "after the count gain");
    }

    // ------------------------------------------------------------------------------------------- return, scrap-mode return (spec 4.6, RC1)

    [Fact] // INV-14a-AC2: layers 10 at 2.00, 5 at 2.50; a line issued 4 at 2.00; 2 returned to stock: a 'return' layer of 2 at 2.0000 at the TAIL; then 1 returned in scrap mode: net zero open layers and the average restored; invariant after each step
    public async Task INV14a_AC2_GivenIssuedLine_WhenReturnedAndScrapReturned_ThenTailLayerAndNetZero()
    {
        var w = await FifoAsync();
        var (part, room, main, _) = await LayeredAsync(fx, w, (10m, 2.00m), (5m, 2.50m));
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 4m, room);
        var issue = await IssueOkAsync(fx, w, wo, line, main, 4m);
        Assert.Equal("2.0000|fifo", await RowCostAsync(fx, w.Org, issue));

        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(2m, "restock", main)), "return 2 to stock");
        Assert.Equal(["receive 6.0000@2.0000", "receive 5.0000@2.5000", "return 2.0000@2.0000"], await OpenLayersAsync(fx, w.Org, part));
        var ret = await LatestRowAsync(fx, w.Org, part, "return");
        Assert.Equal("2.0000|fifo", await RowCostAsync(fx, w.Org, ret));
        await AssertInvariantAsync(fx, w.Org, part, "after the restock return");

        var openBefore = await OpenLayersAsync(fx, w.Org, part);
        var averageBefore = (await PartCostAsync(fx, w.Org, part)).Split('|')[2];
        var layersBefore = await LayerCountAsync(fx, w.Org, part);
        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "scrap", reasonCodeId: await ReasonAsync(fx, w.Org), reasonText: "Damaged on fitting (QA)")), "return 1 as scrap");

        Assert.Equal(openBefore, await OpenLayersAsync(fx, w.Org, part)); // net zero
        Assert.Equal(averageBefore, (await PartCostAsync(fx, w.Org, part)).Split('|')[2]);
        Assert.Equal(layersBefore + 1, await LayerCountAsync(fx, w.Org, part)); // the paired return's layer, consumed exactly by the scrap leg
        var scrapLeg = await LatestRowAsync(fx, w.Org, part, "scrap");
        var consumed = Assert.Single(await ConsumptionsAsync(fx, w.Org, scrapLeg));
        Assert.StartsWith($"return#{layersBefore + 1}|1.0000|", consumed, StringComparison.Ordinal);
        await AssertInvariantAsync(fx, w.Org, part, "after the scrap-mode return");
    }

    // ------------------------------------------------------------------------------------------- reversals, return to vendor (spec 4.6)

    [Fact] // INV-14a-AC2 (H1): a manual scrap of 12 over two layers reversed: negative consumption rows restore 2 to layer 2 and 10 to layer 1 (reverse order), the layers are open again as before, the reversal row carries the original cost
    public async Task INV14a_AC2_GivenConsumingRow_WhenReversed_ThenNegativeConsumptionsRestoreLayers()
    {
        var w = await FifoAsync();
        var (part, _, main, _) = await LayeredAsync(fx, w, (10m, 2.00m), (5m, 2.50m));
        var before = await OpenLayersAsync(fx, w.Org, part);
        var scrap = await ScrapOkAsync(fx, w.I, part, main, 12m);
        Assert.Equal("2.0833|fifo", await RowCostAsync(fx, w.Org, scrap));

        var reversal = TxId(await StatusAsync(await ReverseAsync(w.Admin, scrap, await ReasonAsync(fx, w.Org)), HttpStatusCode.Created, "reverse the scrap"));

        Assert.Equal(["receive#2|-2.0000|2.5000", "receive#1|-10.0000|2.0000"], await ConsumptionsAsync(fx, w.Org, reversal));
        Assert.Equal(before, await OpenLayersAsync(fx, w.Org, part));
        Assert.Equal("2.0833", (await RowCostAsync(fx, w.Org, reversal)).Split('|')[0]);
        await AssertInvariantAsync(fx, w.Org, part, "after the reversal of the scrap");
    }

    [Fact] // spec 4.6: reversing an unconsumed manual receipt shrinks its own layer to 0 (no longer open); the other layer is untouched
    public async Task INV14a_GivenReceipt_WhenReversed_ThenItsLayerShrinks()
    {
        var w = await FifoAsync();
        var (part, _, _, receipts) = await LayeredAsync(fx, w, (5m, 2.00m), (4m, 3.00m));

        await StatusAsync(await ReverseAsync(w.Admin, receipts[1], await ReasonAsync(fx, w.Org)), HttpStatusCode.Created, "reverse the second receipt");

        Assert.Equal(["receive 5.0000@2.0000"], await OpenLayersAsync(fx, w.Org, part));
        Assert.Equal("0.0000", (await LayersAsync(fx, w.Org, part))[1].Split('|')[3]);
        await AssertInvariantAsync(fx, w.Org, part, "after the receipt reversal");
    }

    [Fact] // spec 4.6 / INV-24: a PO receipt of 6 at 5.00 is a layer of 6 at 5.0000; returning 2 to the vendor shrinks it to 4
    public async Task INV14a_GivenPoReceipt_WhenReturnedToVendor_ThenReceiptLayerShrinks()
    {
        var w = await FifoAsync();
        var chain = await PoChainAsync(fx, w.I, 6m, 5m);
        var receiver = await ReceiverAsync(fx, w.I);
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 6m, chain.Main)), "receive 6");
        Assert.Equal(["receive 6.0000@5.0000"], await OpenLayersAsync(fx, w.Org, chain.Part));
        var line = Id(Assert.Single(await ReceiptLinesAsync(fx, w.Org, chain.Po)));

        await OkAsync(await ReturnToVendorAsync(w.Admin, line, 2m), "return 2 to the vendor");

        Assert.Equal(["receive 4.0000@5.0000"], await OpenLayersAsync(fx, w.Org, chain.Part));
        await AssertInvariantAsync(fx, w.Org, chain.Part, "after the return to vendor");
    }

    // ------------------------------------------------------------------------------------------- transfers (spec 4.6, RC5)

    [Fact] // RC5: ship and receive of a transfer leave every layer byte-identical; the invariant holds while 4 are in transit; the transfer rows carry the head layer cost (2.0000)
    public async Task INV14a_RC5_GivenTransfer_WhenShippedAndReceived_ThenLayersUnchanged()
    {
        var w = await FifoAsync();
        var (part, room1, main1, _) = await LayeredAsync(fx, w, (6m, 2.00m), (4m, 3.00m));
        var (room2, main2) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        var layers = await LayersAsync(fx, w.Org, part);
        var t = await CreateTransferOkAsync(w.Admin, room1, room2, TransferLine(part, main1, main2, 4m));

        await OkAsync(await ShipAsync(w.Admin, Id(t)), "ship");
        Assert.Equal(layers, await LayersAsync(fx, w.Org, part));
        await AssertInvariantAsync(fx, w.Org, part, "4 in transit");
        Assert.Equal("2.0000|fifo", await RowCostAsync(fx, w.Org, await LatestRowAsync(fx, w.Org, part, "transfer_out")));

        await OkAsync(await ReceiveTransferAsync(w.Admin, Id(t), FirstLineId(t), 4m), "receive");
        Assert.Equal(layers, await LayersAsync(fx, w.Org, part));
        Assert.Equal(0L, await ConsumptionCountAsync(fx, w.Org, part));
        await AssertInvariantAsync(fx, w.Org, part, "after the transfer is received");
    }

    // ------------------------------------------------------------------------------------------- refusal, negative override (spec 4.5, RS2)

    [Fact] // INV-14a-AC3: 2 on hand, negative stock refused: an issue of 5 is 409 insufficient_stock; no layer touched, no consumption row
    public async Task INV14a_AC3_GivenTwoOnHand_WhenFiveIssued_Then409AndNoLayerTouched()
    {
        var w = await FifoAsync();
        var (part, room, main, _) = await LayeredAsync(fx, w, (2m, 3.00m));
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 5m, room);
        var layers = await LayersAsync(fx, w.Org, part);

        await RefusedAsync(await IssueAsync(w.Admin, wo, line, main, 5m), 409, "insufficient_stock", "issue 5 of 2");

        Assert.Equal(layers, await LayersAsync(fx, w.Org, part));
        Assert.Equal(0L, await ConsumptionCountAsync(fx, w.Org, part));
    }

    [Fact] // INV-14a-AC4 / RS2: 1 left at 4.00 (last layer cost 4.00), an override issue of 3: row 4.0000, 1 from the layer and 2 uncovered (layer null) at 4.00, uncovered_qty 2; a receipt of 5 at 4.50 covers it: layer original 5 remaining 3; the posted cost is not revised
    public async Task INV14a_AC4_GivenOverride_WhenIssuedBeyondLayersThenReceived_ThenUncoveredThenCovered()
    {
        var w = await WoAsync(fx, "r16-fifo-neg");
        await SwitchAsync(w.I, "fifo");
        if ((bool?)(await SettingsAsync(w.Admin))["allowNegativeStock"] != true) await SetNegativeStockAsync(w.I, true);
        Assert.Equal("fifo", (string?)(await SettingsAsync(w.Admin))["costingMethod"]); // the negative-stock draft (costingMethod null) kept the method
        var (part, room, main, _) = await LayeredAsync(fx, w, (1m, 4.00m));
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 3m, room);

        await OkAsync(await LineActionAsync(w.Admin, wo, line, "issue", IssueBody(main, 3m, overrideReason: "Breakdown on line 2, stock in transit (QA)", withOverride: true)), "override issue of 3");
        var issue = await IssueRowAsync(fx, w.Org, line);

        Assert.Equal("4.0000|fifo", await RowCostAsync(fx, w.Org, issue));
        Assert.Equal(["receive#1|1.0000|4.0000", "uncovered|2.0000|4.0000"], await ConsumptionsAsync(fx, w.Org, issue));
        Assert.Equal("2.0000", (await PartCostAsync(fx, w.Org, part)).Split('|')[0]);
        Assert.Equal(-2m, await OnHandAsync(fx, w.Org, part, main));
        await AssertInvariantAsync(fx, w.Org, part, "after the shortfall");
        var issueRow = await HashAsync(fx, w.Org, "SELECT to_jsonb(t)::text FROM app.stock_transaction t WHERE id = @t", ("t", issue));
        var consumptions = await HashAsync(fx, w.Org, "SELECT to_jsonb(k)::text FROM app.part_cost_layer_consumption k WHERE transaction_id = @t", ("t", issue));

        await ReceiveOkAsync(w.Admin, part, main, 5m, w.I.Each, 4.50m);

        Assert.Equal("2|receive|5.0000|3.0000|4.5000|open", (await LayersAsync(fx, w.Org, part)).Last());
        Assert.Equal("0.0000", (await PartCostAsync(fx, w.Org, part)).Split('|')[0]);
        Assert.Equal(issueRow, await HashAsync(fx, w.Org, "SELECT to_jsonb(t)::text FROM app.stock_transaction t WHERE id = @t", ("t", issue)));
        Assert.Equal(consumptions, await HashAsync(fx, w.Org, "SELECT to_jsonb(k)::text FROM app.part_cost_layer_consumption k WHERE transaction_id = @t", ("t", issue)));
        await AssertInvariantAsync(fx, w.Org, part, "after the covering receipt");
    }

    // ------------------------------------------------------------------------------------------- switch back and again (spec 4.2 rule 4, RS3)

    [Fact] // RS3 rule 4: under FIFO 10 at 2.00 (3 scrapped); back to average: posts write no layer and no consumption, costing_method 'average', the average maintained (5 at 4.00 -> 3.0000); FIFO again: the first post retires the old layer (remaining kept) and opens 10 at 3.0000; FIFO rows posted earlier are byte-identical
    public async Task INV14a_RS3_GivenFifoThenAverageThenFifo_WhenPosted_ThenLayersStopThenRetireAndReopen()
    {
        var w = await WoAsync(fx, "r16-fifo-back");
        await SwitchAsync(w.I, "fifo", "Move to FIFO (QA, first time)");
        var (part, _, main, _) = await LayeredAsync(fx, w, (10m, 2.00m));
        var fifoScrap = await ScrapOkAsync(fx, w.I, part, main, 3m);
        var fifoRows = await HashAsync(fx, w.Org, "SELECT to_jsonb(t)::text FROM app.stock_transaction t WHERE part_id = @p", ("p", part));

        await SwitchAsync(w.I, "average", "Back to average for the audit (QA)");
        var layers = await LayersAsync(fx, w.Org, part);
        var avgScrap = await ScrapOkAsync(fx, w.I, part, main, 2m);
        await ReceiveOkAsync(w.Admin, part, main, 5m, w.I.Each, 4.00m);
        Assert.Equal("2.0000|average", await RowCostAsync(fx, w.Org, avgScrap));
        Assert.Equal(layers, await LayersAsync(fx, w.Org, part));
        Assert.Equal(1L, await ConsumptionCountAsync(fx, w.Org, part)); // only the FIFO scrap's
        Assert.Equal("3.0000", (await PartCostAsync(fx, w.Org, part)).Split('|')[2]); // (5 x 2 + 5 x 4) / 10

        await SwitchAsync(w.I, "fifo", "FIFO again (QA)");
        var next = await ScrapOkAsync(fx, w.I, part, main, 1m);

        var all = await LayersAsync(fx, w.Org, part);
        Assert.Equal("1|receive|10.0000|7.0000|2.0000|retired", all[0]);
        Assert.Equal("2|cutover_opening|10.0000|9.0000|3.0000|open", all[1]);
        Assert.Equal("3.0000|fifo", await RowCostAsync(fx, w.Org, next));
        Assert.Equal(2L, await fx.CountAsync(w.Org, "SELECT count(DISTINCT cutover_id) FROM app.part_cost_layer WHERE part_id = @p", ("p", part)));
        Assert.Equal(fifoRows, await HashAsync(fx, w.Org, "SELECT to_jsonb(t)::text FROM app.stock_transaction t WHERE part_id = @p AND recorded_at <= (SELECT recorded_at FROM app.stock_transaction WHERE id = @s)",
            ("p", part), ("s", fifoScrap)));
        await AssertInvariantAsync(fx, w.Org, part, "after FIFO again");
    }

    // ------------------------------------------------------------------------------------------- INV-24 held price variance (INV-14b-AC2)

    [Fact] // INV-14b-AC2 / spec 4.7: a PO line at 10.00 received at 11.00 is held: no layer and no stock value; a manual receipt lands meanwhile; a different person approves: a layer of 4 at 11.0000 AFTER the manual one (sequence of the approval); the variance percent kept
    public async Task INV14b_AC2_GivenHeldPriceVariance_WhenApproved_ThenLayerAtApprovedPriceInApprovalOrder()
    {
        var w = await FifoAsync();
        var chain = await PoChainAsync(fx, w.I, 4m, 10m);
        var receiver = await ReceiverAsync(fx, w.I);
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 4m, chain.Main, 11m)), "receive at 11.00");
        var held = Assert.Single(await ReceiptLinesAsync(fx, w.Org, chain.Po));
        Assert.Equal("held|price_variance", S(held, "state") + "|" + S(held, "hold_reason"));
        Assert.Equal(0L, await LayerCountAsync(fx, w.Org, chain.Part));

        await ReceiveOkAsync(w.Admin, chain.Part, chain.Main, 1m, w.I.Each, 9.00m);
        await OkAsync(await ApproveHeldAsync(w.I.Admin2, Id(held)), "approve the held line (another person)");

        Assert.Equal(["1|receive|1.0000|1.0000|9.0000|open", "2|receive|4.0000|4.0000|11.0000|open"], await LayersAsync(fx, w.Org, chain.Part));
        Assert.Equal(10m, Dec(await RowAsync(fx, w.Org, "po_receipt_line", Id(held)), "price_variance_pct"));
        Assert.Equal("fifo|10.6000", string.Join('|', (await ValuationAsync(fx, w.Org, chain.Part))!.Split('|')[..2])); // (9 + 44) / 5
        await AssertInvariantAsync(fx, w.Org, chain.Part, "after the approval");
    }
}
