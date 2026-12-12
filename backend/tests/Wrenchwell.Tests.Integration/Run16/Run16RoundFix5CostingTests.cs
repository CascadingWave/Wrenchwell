using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 fix-delta review at 73a23985 (Runs/Run16/work/reviews/review_fix5_73a23985.md), finding OR57 (FifoCosting.cs:79, the SR-4 lookup of the
/// shipping row): the receiving leg takes the cost of the LATEST transfer_out row of the line, with no ReversesTransactionId filter and without
/// the line's out_transaction_id. CONTRACT (review disposition): the receiving leg carries the cost of the line's original shipping row (the
/// line's out_transaction_id; a reversal row is never it). Red first; written directly by the Developer (disclosed adaptation of the QA Engineer
/// pattern: two tests, one line of production code). The API cannot post a second transfer_out row for a line (a transfer cancel and a reversal
/// post adjust rows), so each test forges the decoy row as ww_app (the Run 6 CO-R6-7 forge pattern) and commits it. Synthetic data; no clock.
/// </summary>
public sealed class Run16RoundFix5CostingTests(TestDatabase fx)
{
    /// <summary>FIFO, layers 6 at 2.00 then 4 at 3.00, a transfer of 4 shipped (the shipping row costed at the head layer, 2.0000).</summary>
    private async Task<(Ctx X, Guid Transfer, Guid Line, Guid OutRow)> ShippedAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (room1, main1) = await StoreroomAsync(fx, x, x.SiteA);
        var (room2, main2) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main1, 6m, x.Each, 2.00m);
        await ReceiveOkAsync(x.Admin, part, main1, 4m, x.Each, 3.00m);
        var t = await CreateTransferOkAsync(x.Admin, room1, room2, TransferLine(part, main1, main2, 4m));
        await OkAsync(await ShipAsync(x.Admin, Id(t)), "ship 4");
        var line = FirstLineId(t);
        var outRow = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT out_transaction_id FROM app.stock_transfer_line WHERE id = @l", ("l", line)));
        Assert.Equal("2.0000|fifo", await RowCostAsync(fx, x.Org, outRow)); // premise: the shipping row carries the head layer cost
        return (x, Id(t), line, outRow);
    }

    /// <summary>Forges (committed, as ww_app) a later transfer_out row of the same line from the shipping row with the given overrides.</summary>
    private async Task ForgeAsync(Guid org, Guid outRow, string overrides)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = (await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'stock_transaction' AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """)).Select(c => c.Trim('"')).ToArray();
        var list = string.Join(", ", cols);
        var tag = Guid.NewGuid().ToString("N");
        await fx.AsAppAsync(org, c => Sql.ExecAsync(c, $"""
            INSERT INTO app.stock_transaction ({list})
            SELECT {list} FROM jsonb_populate_record(NULL::app.stock_transaction, (SELECT to_jsonb(s) || jsonb_build_object(
              'id', uuidv7(), 'idempotency_key', 'qa-or57-{tag}', 'recorded_at', s.recorded_at + interval '1 second') || {overrides}
              FROM app.stock_transaction s WHERE s.id = @src))
            """, ("src", outRow)), commit: true);
    }

    private Task<string> ReceivedRowCostAsync(Guid org, Guid line) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(unit_cost_usd::text, 'null') || '|' || coalesce(costing_method, 'null') FROM app.stock_transaction WHERE kind = 'transfer_in' AND source_id = @l AND reverses_transaction_id IS NULL",
            ("l", line)));

    // Not a red (red proof at 85201bf4, F1880): M059 ck_stock_transaction_reverses lets only an adjust row reverse another, so a transfer_out row
    // that reverses the shipping row cannot exist; the ReversesTransactionId filter is defence in depth. This pins the constraint and the receipt.
    [Fact] // OR57 pin: a transfer_out row that reverses the shipping row is refused by the database (23514 ck_stock_transaction_reverses); the receipt of 4 is costed at the shipping row's 2.0000
    public async Task OR57_GivenTransferOutReversalForged_WhenInserted_ThenRefusedAndReceiptCarriesShippingCost()
    {
        var (x, transfer, line, outRow) = await ShippedAsync("r16-fix5-or57a");
        var ex = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            ForgeAsync(x.Org, outRow, $"jsonb_build_object('reverses_transaction_id', '{outRow}', 'quantity_base', 1, 'entered_quantity', 1, 'unit_cost_usd', NULL)"));
        Assert.Equal(("23514", "ck_stock_transaction_reverses"), (ex.SqlState, ex.ConstraintName));

        await OkAsync(await ReceiveTransferAsync(x.Admin, transfer, line, 4m), "receive 4 of 4");

        Assert.Equal("2.0000|fifo", await ReceivedRowCostAsync(x.Org, line));
    }

    // Expected red (73a23985): the lookup takes the latest transfer_out row of the line (9.9900), not the line's out_transaction_id.
    [Fact] // OR57 (prefer the line's out_transaction_id): a later non-reversal transfer_out row of the same line at 9.99: the receipt is costed at the line's own shipping row (2.0000)
    public async Task OR57_GivenLaterTransferOutRowOfSameLine_WhenReceived_ThenReceiptCarriesTheLinesOutTransactionCost()
    {
        var (x, transfer, line, outRow) = await ShippedAsync("r16-fix5-or57b");
        await ForgeAsync(x.Org, outRow, "jsonb_build_object('quantity_base', -1, 'entered_quantity', 1, 'unit_cost_usd', 9.99)");

        await OkAsync(await ReceiveTransferAsync(x.Admin, transfer, line, 4m), "receive 4 of 4");

        Assert.Equal("2.0000|fifo", await ReceivedRowCostAsync(x.Org, line));
    }
}
