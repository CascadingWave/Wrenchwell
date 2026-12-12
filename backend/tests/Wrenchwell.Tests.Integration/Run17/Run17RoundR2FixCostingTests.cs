using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run17.R17C;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R2 fix round (orchestrator review, QA red first; tests only, grounded at c337c588). Synthetic data; no clock enters an assertion.
/// Item 2 (CostingReads.cs:46-49, OR58 follow-on): the current cut-over's UNCOVERED consumptions are chosen only by their posting transaction (FIFO
///      costed, created at or after the cut-over). A transit loss (FifoCosting.ConsumeTransitLossAsync) writes its consumption rows on the line's
///      transfer-out row, which may have been posted BEFORE the cut-over (shipped under the average method, received short after the switch to
///      FIFO); those rows are then never listed. CONTRACT: an uncovered consumption is listed when its posting transaction is FIFO costed at/after
///      the cut-over OR the consumption's own created_at is at/after the cut-over.
///      NOTE for the Developer: Run17RoundR2CostingTests.OR58 forges an uncovered consumption of an EARLIER cut-over's SCRAP row, created after
///      the new cut-over, and asserts it is NOT listed. The rule as worded here ("OR created_at at/after") lists it, so that test would turn red;
///      a rule narrowed to the transit-loss shape (the posting row is a transfer_out) satisfies both. Orchestrator ruling owed if not narrowed.
/// Item 4 (FifoCosting.cs ShippingRowAsync fallback, OR62 follow-on): with no out_transaction_id on the line, the fallback takes the EARLIEST
///      non-reversal transfer_out row of the line, even when a reversal row points to it. CONTRACT: a transfer_out row that has itself been
///      reversed is excluded, and the latest live row is preferred. No product path reverses and re-ships one line today (a cancel of an
///      in-transit transfer ends it), so the reversal (an adjust row with reverses_transaction_id, the shape CancelAsync writes) and the second
///      live shipping row are FORGED as superuser with the replica role (no balance trigger; the product never does this), and the line's
///      out_transaction_id is set NULL (the OR62 test's technique).
/// </summary>
public sealed class Run17RoundR2FixCostingTests(TestDatabase fx)
{
    // ============================================================================ item 2: transit loss of a row shipped before the cut-over

    /// <summary>Average method, negative stock allowed: 4 received at 2.00 in storeroom 1, a transfer of 4 to storeroom 2 shipped (out row under average).</summary>
    private async Task<(Ctx X, Guid Part, Guid Transfer, Guid Line, Guid OutRow, Guid Main1)> ShippedUnderAverageAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        await SwitchAsync(x, "average", "Average for the shipment (QA R17 fix)");
        if ((bool?)(await SettingsAsync(x.Admin))["allowNegativeStock"] != true) await SetNegativeStockAsync(x, true);
        var part = await PartAsync(x);
        var (room1, main1) = await StoreroomAsync(fx, x, x.SiteA);
        var (room2, main2) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main1, 4m, x.Each, 2.00m);
        var t = await CreateTransferOkAsync(x.Admin, room1, room2, TransferLine(part, main1, main2, 4m));
        await OkAsync(await ShipAsync(x.Admin, Id(t)), "ship 4 under the average method");
        var line = FirstLineId(t);
        var outRow = await OutRowAsync(fx, x.Org, line);
        Assert.EndsWith("|average", await RowCostAsync(fx, x.Org, outRow), StringComparison.Ordinal); // premise: shipped before any FIFO cut-over
        return (x, part, Id(t), line, outRow, main1);
    }

    // Expected red (c337c588): the out row is costed under the average method and posted before the cut-over, so its uncovered consumption
    // rows (written by the short receipt after the cut-over) are not in the cost-layers consumptions list.
    [Fact] // item 2 (red first): shipped 4 under average; switch to FIFO; an override scrap empties the layers; 1 of 4 received short: the 3 lost are uncovered consumptions on the (pre-cut-over) shipping row, written after the cut-over: the cost-layers view lists them
    public async Task R2Fix_Item2_GivenTransitLossOnRowShippedBeforeCutover_WhenCostLayersRead_ThenUncoveredConsumptionListed()
    {
        var s = await ShippedUnderAverageAsync("r17-r2f-tl");
        await SwitchAsync(s.X, "fifo", "FIFO after the shipment (QA R17 fix)");
        Assert.Equal(true, (bool?)(await SettingsAsync(s.X.Admin))["allowNegativeStock"]);
        await OverrideScrapAsync(fx, s.X, s.Part, s.Main1, 4m);
        Assert.Empty(await OpenLayersAsync(fx, s.X.Org, s.Part)); // premise: nothing can cover the loss

        await OkAsync(await ReceiveTransferAsync(s.X.Admin, s.Transfer, s.Line, 1m, await ReasonAsync(fx, s.X.Org)), "receive 1 of 4 with a shortfall reason");

        var loss = await ConsumptionsAsync(fx, s.X.Org, s.OutRow);
        Assert.NotEmpty(loss); // premise: the transit loss was written on the shipping row
        Assert.All(loss, c => Assert.StartsWith("uncovered|", c, StringComparison.Ordinal));
        Assert.Equal(3m, loss.Sum(c => decimal.Parse(c.Split('|')[1], System.Globalization.CultureInfo.InvariantCulture)));

        var view = await StatusAsync(await s.X.Admin.GetAsync(CostLayers(s.Part)), HttpStatusCode.OK, "GET cost layers");
        Assert.Contains(Items(view["consumptions"]), c => S(c, "transactionId") == s.OutRow.ToString());
    }

    [Fact] // item 2 (control, green today): the same loss with the shipment made under FIFO (the cut-over before the ship): the uncovered consumption on the shipping row is listed
    public async Task R2Fix_Item2_GivenTransitLossOnRowShippedAfterCutover_WhenCostLayersRead_ThenListed()
    {
        var x = await CtxAsync(fx, "r17-r2f-tlc");
        await NegativeFifoAsync(x);
        var part = await PartAsync(x);
        var (room1, main1) = await StoreroomAsync(fx, x, x.SiteA);
        var (room2, main2) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main1, 4m, x.Each, 2.00m);
        var t = await CreateTransferOkAsync(x.Admin, room1, room2, TransferLine(part, main1, main2, 4m));
        await OkAsync(await ShipAsync(x.Admin, Id(t)), "ship 4 under FIFO");
        var line = FirstLineId(t);
        var outRow = await OutRowAsync(fx, x.Org, line);
        Assert.EndsWith("|fifo", await RowCostAsync(fx, x.Org, outRow), StringComparison.Ordinal); // premise
        await OverrideScrapAsync(fx, x, part, main1, 4m);
        Assert.Empty(await OpenLayersAsync(fx, x.Org, part)); // premise

        await OkAsync(await ReceiveTransferAsync(x.Admin, Id(t), line, 1m, await ReasonAsync(fx, x.Org)), "receive 1 of 4 with a shortfall reason");

        Assert.Contains(await ConsumptionsAsync(fx, x.Org, outRow), c => c.StartsWith("uncovered|", StringComparison.Ordinal)); // premise
        var view = await StatusAsync(await x.Admin.GetAsync(CostLayers(part)), HttpStatusCode.OK, "GET cost layers");
        Assert.Contains(Items(view["consumptions"]), c => S(c, "transactionId") == outRow.ToString());
    }

    // ============================================================================ item 4: fallback shipping row excludes a reversed row

    /// <summary>FIFO, 6 received at 2.00; a transfer of 4 shipped (row 1 at 2.0000).</summary>
    private async Task<(Ctx X, Guid Part, Guid Transfer, Guid Line, Guid OutRow)> FifoShippedAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (room1, main1) = await StoreroomAsync(fx, x, x.SiteA);
        var (room2, main2) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main1, 6m, x.Each, 2.00m);
        var t = await CreateTransferOkAsync(x.Admin, room1, room2, TransferLine(part, main1, main2, 4m));
        await OkAsync(await ShipAsync(x.Admin, Id(t)), "ship 4");
        var line = FirstLineId(t);
        var outRow = await OutRowAsync(fx, x.Org, line);
        Assert.Equal("2.0000|fifo", await RowCostAsync(fx, x.Org, outRow)); // premise
        return (x, part, Id(t), line, outRow);
    }

    private Task NullOutRowAsync(Guid org, Guid line) =>
        fx.SuperExecAsync("UPDATE app.stock_transfer_line SET out_transaction_id = NULL, row_version = row_version + 1 WHERE org_id = @o AND id = @l", ("o", org), ("l", line));

    // Expected red (c337c588): the fallback takes the earliest non-reversal transfer_out row (the reversed row 1 at 2.0000).
    [Fact] // item 4 (red first): the line's first shipping row was reversed and the line re-shipped at 5.0000 (forged), out_transaction_id NULL: the 4 received are costed at the live row (5.0000), never at the reversed one
    public async Task R2Fix_Item4_GivenFirstShippingRowReversedAndReshipped_WhenReceivedWithoutOutTransactionId_ThenCostedAtLiveRow()
    {
        var s = await FifoShippedAsync("r17-r2f-rv");
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
            // the reversal of row 1 (an adjust row pointing to it, the shape TransferService.CancelAsync writes)
            await Sql.ExecAsync(super, """
                INSERT INTO app.stock_transaction
                SELECT (jsonb_populate_record(t, jsonb_build_object('id', uuidv7(), 'kind', 'adjust', 'quantity_base', -t.quantity_base, 'reverses_transaction_id', t.id,
                  'reason_text', 'Shipment reversed (QA R17 fix forge)', 'idempotency_key', 'qa-r17f-rev-' || gen_random_uuid()::text,
                  'created_at', t.created_at + interval '1 second', 'recorded_at', t.recorded_at + interval '1 second'))).*
                FROM app.stock_transaction t WHERE t.org_id = @o AND t.id = @r
                """, ("o", s.X.Org), ("r", s.OutRow));
            // the line shipped again: a live transfer_out row of the same line at 5.0000
            await Sql.ExecAsync(super, """
                INSERT INTO app.stock_transaction
                SELECT (jsonb_populate_record(t, jsonb_build_object('id', uuidv7(), 'unit_cost_usd', 5.0000, 'idempotency_key', 'qa-r17f-reship-' || gen_random_uuid()::text,
                  'created_at', t.created_at + interval '2 seconds', 'recorded_at', t.recorded_at + interval '2 seconds'))).*
                FROM app.stock_transaction t WHERE t.org_id = @o AND t.id = @r
                """, ("o", s.X.Org), ("r", s.OutRow));
            await tx.CommitAsync();
        }

        Assert.Equal(1L, await ReversalsOfAsync(fx, s.X.Org, s.OutRow)); // premise: row 1 is reversed
        Assert.Equal(2L, await fx.CountAsync(s.X.Org,
            "SELECT count(*) FROM app.stock_transaction WHERE kind = 'transfer_out' AND source_id = @l AND reverses_transaction_id IS NULL", ("l", s.Line))); // premise
        await NullOutRowAsync(s.X.Org, s.Line);

        await OkAsync(await ReceiveTransferAsync(s.X.Admin, s.Transfer, s.Line, 4m), "receive 4 of 4");

        Assert.Equal("5.0000|fifo", await ReceivedRowCostAsync(fx, s.X.Org, s.Line));
    }

    [Fact] // item 4 (control, green today): one live shipping row, out_transaction_id NULL: the receipt is costed at that row (2.0000)
    public async Task R2Fix_Item4_GivenSingleLiveShippingRow_WhenReceivedWithoutOutTransactionId_ThenCostedAtIt()
    {
        var s = await FifoShippedAsync("r17-r2f-rc");
        await ScrapOkAsync(fx, s.X, s.Part, (await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT bin_id FROM app.stock_transaction WHERE id = @t", ("t", s.OutRow)))), 2m);
        await ReceiveOkAsync(s.X.Admin, s.Part, await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT bin_id FROM app.stock_transaction WHERE id = @t", ("t", s.OutRow))), 3m, s.X.Each, 7.00m);
        await NullOutRowAsync(s.X.Org, s.Line);

        await OkAsync(await ReceiveTransferAsync(s.X.Admin, s.Transfer, s.Line, 4m), "receive 4 of 4");

        Assert.Equal("2.0000|fifo", await ReceivedRowCostAsync(fx, s.X.Org, s.Line));
    }
}
