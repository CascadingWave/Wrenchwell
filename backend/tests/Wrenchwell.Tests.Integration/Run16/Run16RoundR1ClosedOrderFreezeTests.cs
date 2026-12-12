using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R1, INV-14b (the cost on a closed work order is never altered; spec 4.2 rule 1, 4.7; RS3, SA1): an order closed on average with parts
/// issued is byte-identical (cost columns, part lines, closeout rounds) after the switch to FIFO, a receipt of the same part at a higher price and
/// an issue to another order; an issue or a return on the closed order is 409 use_addendum and posts nothing; the switch itself changes no
/// existing row of the ledger, the part lines or the closeouts (row counts and content hashes); app.part_cost_layer refuses a change of
/// unit_cost_usd (WW001) and the ledger refuses any update; Beta's closed order is untouched by Alpha's cut-over. Red until the round exists.
/// </summary>
public sealed class Run16RoundR1ClosedOrderFreezeTests(TestDatabase fx)
{
    private const string OrderCost = """
        SELECT jsonb_build_object('parts_cost', w.parts_cost, 'total_cost', w.total_cost, 'cost_frozen_at', w.cost_frozen_at, 'labor_cost', w.labor_cost,
                                  'other_cost', w.other_cost, 'status', w.status)::text
        FROM app.work_order w WHERE w.id = @w
        """;

    private const string OrderLines = "SELECT to_jsonb(l)::text FROM app.work_order_part_line l WHERE l.work_order_id = @w";

    private const string OrderCloseouts = "SELECT to_jsonb(c)::text FROM app.work_order_closeout c WHERE c.work_order_id = @w";

    private async Task<(string Cost, string Lines, string Closeouts)> SnapshotAsync(Guid org, Guid wo) =>
        (await HashAsync(fx, org, OrderCost, ("w", wo)), await HashAsync(fx, org, OrderLines, ("w", wo)), await HashAsync(fx, org, OrderCloseouts, ("w", wo)));

    /// <summary>An order closed on average with <paramref name="qty"/> of a new part issued (stock received at <paramref name="cost"/>); returns the order, its line, the part and bin.</summary>
    private async Task<(Guid Wo, Guid Line, Guid Part, Guid Room, Guid Main)> ClosedWithPartsAsync(Wo w, decimal qty, decimal cost)
    {
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, qty + 5m, cost: cost);
        Guid line = default;
        var wo = await ClosedOrderAsync(fx, w, async o =>
        {
            line = await CatalogueLineAsync(w.Admin, o, part, qty, room);
            await OkAsync(await IssueAsync(w.Admin, o, line, main, qty), "issue before closing");
        });
        return (wo, line, part, room, main);
    }

    [Fact] // INV-14b-AC1: WO closed with parts 5 at 3.70 (18.50) on average; the switch to FIFO, a receipt at 9.00 and an issue to another order leave its parts cost, total cost, cost_frozen_at, part lines and closeout rounds byte-identical; issue and return on it are 409 use_addendum and post nothing
    public async Task INV14b_AC1_GivenClosedOrder_WhenSwitchReceiptAndOtherIssue_ThenByteIdenticalAndUseAddendum()
    {
        var w = await WoAsync(fx, "r16-freeze");
        var (wo, line, part, room, main) = await ClosedWithPartsAsync(w, 5m, 3.70m);
        Assert.Equal(18.50m, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<decimal>(c, "SELECT parts_cost FROM app.work_order WHERE id = @w", ("w", wo))));
        var before = await SnapshotAsync(w.Org, wo);

        await SwitchAsync(w.I, "fifo");
        Assert.Equal(before, await SnapshotAsync(w.Org, wo));
        await ReceiveOkAsync(w.Admin, part, main, 4m, w.I.Each, 9.00m);
        var other = await OrderAsync(fx, w, title: "Replace pump seal, second line (R16 QA)");
        var otherLine = await CatalogueLineAsync(w.Admin, other, part, 7m, room);
        await OkAsync(await IssueAsync(w.Admin, other, otherLine, main, 7m), "issue to another order");
        Assert.Equal("fifo", (await RowCostAsync(fx, w.Org, await IssueRowAsync(fx, w.Org, otherLine))).Split('|')[1]);

        Assert.Equal(before, await SnapshotAsync(w.Org, wo));
        var ledger = await OrderLedgerAsync(fx, w.Org, wo);
        await RefusedAsync(await IssueAsync(w.Admin, wo, line, main, 1m), 409, "use_addendum", "issue on the closed order");
        await RefusedAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "restock", main)), 409, "use_addendum", "return on the closed order");
        Assert.Equal(ledger, await OrderLedgerAsync(fx, w.Org, wo));
        Assert.Equal(before, await SnapshotAsync(w.Org, wo));
    }

    [Fact] // INV-14b-AC3 / spec 4.2 rule 1: the switch itself writes one cut-over row and changes no existing ledger row, part line or closeout (counts and content hashes)
    public async Task INV14b_GivenPostedHistory_WhenSwitched_ThenNoExistingRowChanges()
    {
        var w = await WoAsync(fx, "r16-freeze-sw");
        await ClosedWithPartsAsync(w, 2m, 1.25m);
        const string Ledger = "SELECT to_jsonb(t)::text FROM app.stock_transaction t";
        const string Lines = "SELECT to_jsonb(l)::text FROM app.work_order_part_line l";
        const string Closeouts = "SELECT to_jsonb(c)::text FROM app.work_order_closeout c";
        const string Costs = "SELECT to_jsonb(p)::text FROM app.part_cost p";
        var hashes = new[] { await HashAsync(fx, w.Org, Ledger), await HashAsync(fx, w.Org, Lines), await HashAsync(fx, w.Org, Closeouts), await HashAsync(fx, w.Org, Costs) };
        var counts = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT (SELECT count(*) FROM app.stock_transaction)::text || '|' || (SELECT count(*) FROM app.work_order_part_line)::text || '|'
                || (SELECT count(*) FROM app.work_order_closeout)::text || '|' || (SELECT count(*) FROM app.part_cost_layer)::text
            """));

        await SwitchAsync(w.I, "fifo");

        Assert.Equal(hashes, new[] { await HashAsync(fx, w.Org, Ledger), await HashAsync(fx, w.Org, Lines), await HashAsync(fx, w.Org, Closeouts), await HashAsync(fx, w.Org, Costs) });
        Assert.Equal(counts, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT (SELECT count(*) FROM app.stock_transaction)::text || '|' || (SELECT count(*) FROM app.work_order_part_line)::text || '|'
                || (SELECT count(*) FROM app.work_order_closeout)::text || '|' || (SELECT count(*) FROM app.part_cost_layer)::text
            """)));
        Assert.Single(await CutoverRowsAsync(fx, w.Org));
    }

    [Fact] // INV-14b-AC3: as ww_app, a change of a layer's unit_cost_usd (or original_qty, part_id) raises WW001; an UPDATE or DELETE of a ledger row or a consumption row is refused (trigger or no grant); a DELETE of a layer has no grant
    public async Task INV14b_AC3_GivenLayerAndRows_WhenRewrittenAsApp_ThenRefused()
    {
        var w = await WoAsync(fx, "r16-freeze-db");
        await SwitchAsync(w.I, "fifo");
        var part = await PartAsync(w.I);
        var (_, main) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        var receipt = await ReceiveOkAsync(w.Admin, part, main, 5m, w.I.Each, 2.00m);
        var scrap = await ScrapOkAsync(fx, w.I, part, main, 1m);
        var layer = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.part_cost_layer WHERE part_id = @p", ("p", part)));

        var cost = await TryAsAppAsync(fx, w.Org, "UPDATE app.part_cost_layer SET unit_cost_usd = 9.0000 WHERE id = @l", ("l", layer));
        Assert.True(cost?.SqlState == "WW001", $"a layer's unit cost is never rewritten (WW001): {cost?.SqlState} {cost?.MessageText}");
        var qty = await TryAsAppAsync(fx, w.Org, "UPDATE app.part_cost_layer SET original_qty = 50 WHERE id = @l", ("l", layer));
        Assert.True(qty?.SqlState == "WW001", $"original_qty is immutable (WW001): {qty?.SqlState} {qty?.MessageText}");
        var del = await TryAsAppAsync(fx, w.Org, "DELETE FROM app.part_cost_layer WHERE id = @l", ("l", layer));
        Assert.True(del?.SqlState is "WW001" or PostgresErrorCodes.InsufficientPrivilege, $"a layer is never deleted: {del?.SqlState} {del?.MessageText}");

        var ledger = await TryAsAppAsync(fx, w.Org, "UPDATE app.stock_transaction SET unit_cost_usd = 9.0000 WHERE id = @t", ("t", receipt));
        Assert.True(ledger is not null, "the ledger refuses an update of a posted row's cost");
        var consumption = await TryAsAppAsync(fx, w.Org, "UPDATE app.part_cost_layer_consumption SET unit_cost_usd = 9.0000 WHERE transaction_id = @t", ("t", scrap));
        Assert.True(consumption?.SqlState is "WW001" or PostgresErrorCodes.InsufficientPrivilege, $"a consumption row is never rewritten: {consumption?.SqlState} {consumption?.MessageText}");
        var consumptionDelete = await TryAsAppAsync(fx, w.Org, "DELETE FROM app.part_cost_layer_consumption WHERE transaction_id = @t", ("t", scrap));
        Assert.True(consumptionDelete?.SqlState is "WW001" or PostgresErrorCodes.InsufficientPrivilege, $"a consumption row is never deleted: {consumptionDelete?.SqlState}");
        var cutover = await TryAsAppAsync(fx, w.Org, "UPDATE app.costing_cutover SET reason = 'rewritten (QA)'");
        Assert.True(cutover?.SqlState is "WW001" or PostgresErrorCodes.InsufficientPrivilege, $"a cut-over row is append-only: {cutover?.SqlState} {cutover?.MessageText}");

        // control: the ledger's own maintenance of a layer (remaining_qty) is allowed for ww_app (the post writes it)
        var remaining = await TryAsAppAsync(fx, w.Org, "UPDATE app.part_cost_layer SET remaining_qty = remaining_qty, row_version = row_version + 1 WHERE id = @l" /* F1826: the row-version trigger requires the bump */, ("l", layer));
        Assert.True(remaining is null, $"remaining_qty stays writable by the ledger: {remaining?.SqlState} {remaining?.MessageText}");
    }

    [Fact] // INV-14b-AC3 (cross-org): Beta's closed order is byte-identical while Alpha switches to FIFO, receives and issues the same part number
    public async Task INV14b_AC3_GivenBetaClosedOrder_WhenAlphaSwitchesAndPosts_ThenBetaUntouched()
    {
        var beta = await WoAsync(fx, "r16-freeze-beta");
        var (betaWo, _, betaPart, _, _) = await ClosedWithPartsAsync(beta, 3m, 2.00m);
        var number = (string)(await GetPartAsync(beta.Admin, betaPart))["partNumber"]!;
        var before = await SnapshotAsync(beta.Org, betaWo);
        var betaLedger = await HashAsync(fx, beta.Org, "SELECT to_jsonb(t)::text FROM app.stock_transaction t");

        var alpha = await WoAsync(fx, "r16-freeze-alpha");
        await SwitchAsync(alpha.I, "fifo");
        var alphaPart = await PartAsync(alpha.I, number: number);
        var (room, main) = await StoreroomAsync(fx, alpha.I, alpha.I.SiteA);
        await ReceiveOkAsync(alpha.Admin, alphaPart, main, 6m, alpha.I.Each, 9.00m);
        var wo = await OrderAsync(fx, alpha);
        var line = await CatalogueLineAsync(alpha.Admin, wo, alphaPart, 2m, room);
        await OkAsync(await IssueAsync(alpha.Admin, wo, line, main, 2m), "Alpha issues");

        Assert.Equal(before, await SnapshotAsync(beta.Org, betaWo));
        Assert.Equal(betaLedger, await HashAsync(fx, beta.Org, "SELECT to_jsonb(t)::text FROM app.stock_transaction t"));
        Assert.Equal(0L, await fx.CountAsync(beta.Org, "SELECT count(*) FROM app.part_cost_layer"));
        Assert.Equal("average", (string?)(await SettingsAsync(beta.Admin))["costingMethod"]);
    }
}
