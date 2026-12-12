using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R2a, stock transfers (INV-13; r2_design.md section 7, Gate 3 F-16 refined): create at the source (inventory.transfer at the SOURCE
/// site), ship posts one transfer_out per line, receive posts transfer_in of the received quantity at the destination; a short receipt needs a
/// shortfall reason, closes the transfer and records the loss on the line (no adjust is posted); cancel in transit posts compensating adjust rows
/// at the source (reverses_transaction_id = the transfer_out row); cross-site needs inventory.transfer at both sites (RS6). Assumptions Q13,
/// Q14 (R5R2Support). Each test makes its own part and storerooms. Red until R2a exists.
/// </summary>
public sealed class R2TransferTests(TestDatabase fx)
{
    private Task<Ctx> CtxAsync() => Inv.CtxAsync(fx, "r2-transfer");

    private async Task<(Ctx X, Guid Part, Guid FromRoom, Guid FromBin, Guid ToRoom, Guid ToBin)> SetupAsync(decimal onHand, Guid? toSite = null)
    {
        var x = await CtxAsync();
        var (part, fromRoom, fromBin) = await StockedAsync(fx, x, x.SiteA, onHand);
        var (toRoom, toBin) = await StoreroomAsync(fx, x, toSite ?? x.SiteA);
        return (x, part, fromRoom, fromBin, toRoom, toBin);
    }

    private Task<Guid> TxAsync(Guid org, Guid part, Guid bin, string kind) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.stock_transaction WHERE part_id = @p AND bin_id = @b AND kind = @k ORDER BY recorded_at DESC LIMIT 1",
            ("p", part), ("b", bin), ("k", kind)));

    private static async Task<decimal?> InTransitOnListAsync(ApiClient c, Guid part) => Num((await ListAsync(c, Parts)).Single(p => Id(p) == part), "inTransit");

    [Fact] // INV-13-AC1/AC2/AC3 / INV-13-AC10: 10 at S1; a transfer of 5 to S2 is created Draft (transfer.created); ship: one transfer_out of -5 at S1 (S1 5), In transit, 5 in transit on the part list (transfer.shipped); receive 5: one transfer_in of +5 at S2, Received, in transit 0, average cost unchanged (transfer.received)
    public async Task INV13_AC2_GivenDraftTransfer_WhenShippedAndReceived_ThenOutInRowsAndInTransitCloses()
    {
        var (x, part, fromRoom, fromBin, toRoom, toBin) = await SetupAsync(10m);
        var seq = await MaxSeqAsync(fx, x.Org);

        var made = await CreateTransferOkAsync(x.Admin, fromRoom, toRoom, TransferLine(part, fromBin, toBin, 5m));
        var transfer = Id(made);
        Assert.Equal("draft", S(made, "state"));
        Assert.StartsWith("TRF-", S(made, "number"), StringComparison.Ordinal);
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, TransferCreated, seq));
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, part, "transfer_out"));

        await OkAsync(await ShipAsync(x.Admin, transfer), "ship");
        Assert.Equal("in_transit", await TransferStateAsync(fx, x.Org, transfer));
        Assert.Equal("-5.0000|transfer_line", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT quantity_base::text || '|' || source_type FROM app.stock_transaction WHERE part_id = @p AND kind = 'transfer_out'", ("p", part))));
        Assert.Equal(5m, await OnHandAsync(fx, x.Org, part, fromBin));
        Assert.Equal(5m, await InTransitOnListAsync(x.Admin, part));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, TransferShipped, seq));

        await OkAsync(await ReceiveTransferAsync(x.Admin, transfer, FirstLineId(made), 5m), "receive");
        Assert.Equal("received", await TransferStateAsync(fx, x.Org, transfer));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part, "transfer_in"));
        Assert.Equal(5m, await OnHandAsync(fx, x.Org, part, toBin));
        Assert.Equal(0m, await InTransitOnListAsync(x.Admin, part) ?? 0m);
        Assert.Equal("2.5000", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT average_unit_cost_usd::text FROM app.part_cost WHERE part_id = @p", ("p", part))));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, TransferReceived, seq));
    }

    [Fact] // INV-13-AC4 (F-16 refined): 5 shipped, 3 received without a shortfall reason is 422; with a reason 3 land at S2, the transfer is Received, the line keeps quantity_received 3 and its reason, and NO adjust is posted (the 2 left the source at ship); receiving 6 of 5 is refused
    public async Task INV13_AC4_GivenShippedFive_WhenThreeReceived_ThenReasonRequiredAndShortfallRecorded()
    {
        var (x, part, fromRoom, fromBin, toRoom, toBin) = await SetupAsync(5m);
        var reason = await ReasonAsync(fx, x.Org);
        var made = await CreateTransferOkAsync(x.Admin, fromRoom, toRoom, TransferLine(part, fromBin, toBin, 5m));
        var transfer = Id(made);
        var line = FirstLineId(made);
        await OkAsync(await ShipAsync(x.Admin, transfer), "ship");

        var over = await ReceiveTransferAsync(x.Admin, transfer, line, 6m);
        Assert.True((int)over.StatusCode is 409 or 422, $"over-receipt refused: {(int)over.StatusCode}");
        await RefusedAsync(await ReceiveTransferAsync(x.Admin, transfer, line, 3m), 422, "shortfall_reason_required", "short without reason");
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, part, "transfer_in"));

        await OkAsync(await ReceiveTransferAsync(x.Admin, transfer, line, 3m, reason), "short with reason");

        Assert.Equal(3m, await OnHandAsync(fx, x.Org, part, toBin));
        Assert.Equal(0m, await OnHandAsync(fx, x.Org, part, fromBin));
        Assert.Equal("received", await TransferStateAsync(fx, x.Org, transfer));
        Assert.Equal($"3.0000|{reason}", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT quantity_received::text || '|' || shortfall_reason_code_id FROM app.stock_transfer_line WHERE id = @l", ("l", line))));
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, part, "adjust"));
    }

    [Fact] // INV-13-AC7: 2 on hand: shipping 3 is 409 insufficient_stock (state stays draft, nothing posted); a line to the same bin is refused at create (422)
    public async Task INV13_AC7_GivenTwoOnHand_WhenShippingThree_ThenInsufficientAndSameBinRefused()
    {
        var (x, part, fromRoom, fromBin, toRoom, toBin) = await SetupAsync(2m);

        var sameBin = await CreateTransferAsync(x.Admin, fromRoom, fromRoom, TransferLine(part, fromBin, fromBin, 1m));
        Assert.Equal((HttpStatusCode)422, sameBin.StatusCode);

        var transfer = Id(await CreateTransferOkAsync(x.Admin, fromRoom, toRoom, TransferLine(part, fromBin, toBin, 3m)));
        await RefusedAsync(await ShipAsync(x.Admin, transfer), 409, "insufficient_stock", "ship over on hand");

        Assert.Equal("draft", await TransferStateAsync(fx, x.Org, transfer));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part));
        Assert.Equal(2m, await OnHandAsync(fx, x.Org, part, fromBin));
    }

    [Fact] // INV-13-AC5: cancelling an In transit transfer with a reason posts one compensating adjust of +4 at the source bin reversing the transfer_out row; Cancelled; transfer.cancelled and stock.reversed audited; nothing edited
    public async Task INV13_AC5_GivenInTransit_WhenCancelled_ThenCompensatingRowAtSource()
    {
        var (x, part, fromRoom, fromBin, toRoom, toBin) = await SetupAsync(6m);
        var transfer = Id(await CreateTransferOkAsync(x.Admin, fromRoom, toRoom, TransferLine(part, fromBin, toBin, 4m)));
        await OkAsync(await ShipAsync(x.Admin, transfer), "ship");
        var outRow = await TxAsync(x.Org, part, fromBin, "transfer_out");
        var before = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(t)::text FROM app.stock_transaction t WHERE id = @t", ("t", outRow)));
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await CancelTransferAsync(x.Admin, transfer), "cancel in transit");

        Assert.Equal("cancelled", await TransferStateAsync(fx, x.Org, transfer));
        Assert.Equal($"4.0000|{outRow}", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT quantity_base::text || '|' || reverses_transaction_id FROM app.stock_transaction WHERE part_id = @p AND kind = 'adjust' AND bin_id = @b", ("p", part), ("b", fromBin))));
        Assert.Equal(before, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(t)::text FROM app.stock_transaction t WHERE id = @t", ("t", outRow))));
        Assert.Equal(6m, await OnHandAsync(fx, x.Org, part, fromBin));
        Assert.Equal(0m, await OnHandAsync(fx, x.Org, part, toBin));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, TransferCancelled, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Reversed, seq));
    }

    [Fact] // INV-13-AC6 / RS6: a storeroom user at Site A only cannot create A -> B (the Site B storeroom answers 404); a user at both sites creates and ships; a Site B-only user cannot receive the cross-site transfer; the both-sites user receives it
    public async Task INV13_AC6_GivenCrossSiteTransfer_WhenUsersOfOneOrBothSites_ThenTransferAtBothNeeded()
    {
        var (x, part, fromRoom, fromBin, toRoom, toBin) = await SetupAsync(5m, toSite: (await CtxAsync()).SiteB);
        var aOnly = await x.StoreroomAAsync(fx);
        var bOnly = await x.UserAsync(fx, "storeroomB", BaselineRoles.Storeroom, x.SiteB);
        var both = await x.UserAsync(fx, "storeroomAB", BaselineRoles.Storeroom, x.SiteA, x.SiteB);

        await StatusAsync(await CreateTransferAsync(aOnly.Client, fromRoom, toRoom, TransferLine(part, fromBin, toBin, 2m)), HttpStatusCode.NotFound, "Site A only, A -> B");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_transfer WHERE from_storeroom_id = @r AND to_storeroom_id = @t", ("r", fromRoom), ("t", toRoom)));

        var made = await CreateTransferOkAsync(both.Client, fromRoom, toRoom, TransferLine(part, fromBin, toBin, 2m));
        var transfer = Id(made);
        await OkAsync(await ShipAsync(both.Client, transfer), "ship by the both-sites user");

        var refused = await ReceiveTransferAsync(bOnly.Client, transfer, FirstLineId(made), 2m);
        Assert.True(refused.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"Site B only receive of a cross-site transfer: {(int)refused.StatusCode}");
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, part, "transfer_in"));

        await OkAsync(await ReceiveTransferAsync(both.Client, transfer, FirstLineId(made), 2m), "receive by the both-sites user");
        Assert.Equal(2m, await OnHandAsync(fx, x.Org, part, toBin));
    }

    [Fact] // INV-13-AC9: a ship retried with the same X-Client-Operation-Id answers the first result with one transfer_out row; a second ship (new key) is 409 (already In transit)
    public async Task INV13_AC9_GivenShipRetried_WhenSameKeyAndNewKey_ThenOneRowAndSecond409()
    {
        var (x, part, fromRoom, fromBin, toRoom, toBin) = await SetupAsync(3m);
        var transfer = Id(await CreateTransferOkAsync(x.Admin, fromRoom, toRoom, TransferLine(part, fromBin, toBin, 1m)));
        var op = Guid.NewGuid().ToString();

        var first = await ShipAsync(x.Admin, transfer, op);
        var firstText = await first.Content.ReadAsStringAsync();
        var replay = await ShipAsync(x.Admin, transfer, op);

        Assert.True(first.IsSuccessStatusCode, $"ship: {(int)first.StatusCode} {firstText}");
        Assert.Equal(first.StatusCode, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(firstText), JsonNode.Parse(await replay.Content.ReadAsStringAsync())), "the replay answers the first body");
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part, "transfer_out"));
        Assert.Equal(HttpStatusCode.Conflict, (await ShipAsync(x.Admin, transfer)).StatusCode);
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part, "transfer_out"));
    }

    [Fact] // INV-13-AC11: organization B requesting A's transfer by id answers 404 with the body of a missing record, and B's list never contains it
    public async Task INV13_AC11_GivenOtherOrg_WhenTransferRequested_Then404AndListOmits()
    {
        var (x, part, fromRoom, fromBin, toRoom, toBin) = await SetupAsync(2m);
        var transfer = Id(await CreateTransferOkAsync(x.Admin, fromRoom, toRoom, TransferLine(part, fromBin, toBin, 1m)));
        var y = await Inv.CtxAsync(fx, "r2-transfer-other");

        Assert.Equal(await NotFoundBodyAsync(await y.Admin.GetAsync($"{Transfers}/{Guid.CreateVersion7()}"), "missing"),
            await NotFoundBodyAsync(await y.Admin.GetAsync($"{Transfers}/{transfer}"), "A's transfer"));
        Assert.DoesNotContain(await ListAsync(y.Admin, Transfers), t => Id(t) == transfer);
        Assert.Contains(await ListAsync(x.Admin, Transfers), t => Id(t) == transfer); // control
    }
}
