using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R3a, receiving (INV-24-AC3, AC6-AC9, AC11, AC13, AC14, INV-22-AC4; r3_design.md section 3 RL1-RL5): partial receipts keep a backorder,
/// over-receipt beyond tolerance 0 is a separate Held line, a price variance holds the whole line, a held line approved by another person posts
/// its ledger row then (the receiver's own approval is 409), a decline posts nothing, a return to vendor posts a compensating row and is refused
/// when the stock is not on hand, the requester and the approver cannot receive (409 receiver_conflict), a duplicate receipt with the same
/// X-Client-Operation-Id answers the first and posts once, two parallel receipts for the last 5 units give one accepted and one held, the
/// moving average and the purchase-unit cost per base unit, and the receipt price appended to part_price. Every PO is requested by the
/// administrator and approved by the second administrator; a third person receives (R5R3Support.ReceiverAsync). Red until R3a exists.
/// </summary>
public sealed class R3ReceivingTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r3-rcv");

    private static JsonObject[] Of(JsonObject[] lines, string state) => [.. lines.Where(l => S(l, "state") == state)];

    [Fact] // INV-24-AC3: 6 of 10 received: one accepted line, one receive ledger row of 6 on the bin, the PO Partially received, the line's received_qty 6 (4 open as backorder)
    public async Task INV24_AC3_GivenPoOfTen_WhenSixReceived_ThenPartiallyReceivedWithBackorder()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 5m);
        var receiver = await ReceiverAsync(fx, x);

        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 6m, chain.Main)), "receive 6");

        var line = Assert.Single(await ReceiptLinesAsync(fx, x.Org, chain.Po));
        Assert.Equal("accepted", S(line, "state"));
        Assert.NotNull(S(line, "ledger_transaction_id"));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, chain.Part, "receive"));
        Assert.Equal(6m, await OnHandAsync(fx, x.Org, chain.Part, chain.Main));
        Assert.Equal("partially_received", await PoStateAsync(fx, x.Org, chain.Po));
        Assert.Equal(6m, Dec(await RowAsync(fx, x.Org, "purchase_order_line", chain.PoLine), "received_qty"));
    }

    [Fact] // RL2 / INV-24-AC6: 12 received on a line of 10 with tolerance 0: 10 accepted and a separate held line of 2 (over_receipt); one ledger row of 10; receipt.held audited
    public async Task INV24_AC6_GivenTenOrdered_WhenTwelveReceived_ThenTenAcceptedTwoHeld()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 5m);
        var receiver = await ReceiverAsync(fx, x);
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 12m, chain.Main)), "receive 12");

        var lines = await ReceiptLinesAsync(fx, x.Org, chain.Po);
        Assert.Equal(10m, Dec(Assert.Single(Of(lines, "accepted")), "quantity"));
        var held = Assert.Single(Of(lines, "held"));
        Assert.Equal("2.0000|over_receipt", Dec(held, "quantity").ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) + "|" + S(held, "hold_reason"));
        Assert.Null(S(held, "ledger_transaction_id"));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, chain.Part));
        Assert.Equal(10m, await OnHandAsync(fx, x.Org, chain.Part, chain.Main));
        Assert.True(await AuditSinceAsync(fx, x.Org, ReceiptHeld, seq) >= 1);
    }

    [Fact] // INV-24-AC8: a line ordered at 5.0000 received at 5.2500 with tolerance 0 is held whole (price_variance), the variance stored, nothing posted
    public async Task INV24_AC8_GivenPriceAboveOrdered_WhenReceived_ThenLineHeldForPriceVariance()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 4m, 5m);
        var receiver = await ReceiverAsync(fx, x);

        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 4m, chain.Main, 5.25m)), "receive at 5.25");

        var line = Assert.Single(await ReceiptLinesAsync(fx, x.Org, chain.Po));
        Assert.Equal("held|price_variance", S(line, "state") + "|" + S(line, "hold_reason"));
        Assert.Equal(5.25m, Dec(line, "received_unit_price_usd"));
        Assert.Equal(5m, Dec(line, "ordered_unit_price_usd"));
        Assert.Equal(5m, Dec(line, "price_variance_pct"));
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, chain.Part));
        Assert.Equal(0m, await OnHandAsync(fx, x.Org, chain.Part, chain.Main));
    }

    [Fact] // RL3 / INV-24-AC7 / AC8: the receiver's own approval of a held line is 409; another person's approval accepts it, posts the receive row at the RECEIVED price then (receipt.accepted)
    public async Task INV24_AC7_GivenHeldLine_WhenApprovedByReceiverThenByAnother_Then409ThenPosted()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 4m, 5m);
        var receiver = await ReceiverAsync(fx, x);
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 4m, chain.Main, 5.25m)), "receive at 5.25");
        var held = Id(Assert.Single(await ReceiptLinesAsync(fx, x.Org, chain.Po)));

        Assert.Equal(HttpStatusCode.Conflict, (await ApproveHeldAsync(receiver.Client, held)).StatusCode);
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, chain.Part));
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await ApproveHeldAsync(x.Admin2, held), "approve held by another person"); // Gate 4 disclosed edit (K260)

        var line = await RowAsync(fx, x.Org, "po_receipt_line", held);
        Assert.Equal("accepted", S(line, "state"));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, chain.Part, "receive"));
        Assert.Equal(4m, await OnHandAsync(fx, x.Org, chain.Part, chain.Main));
        Assert.Equal(5.25m, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<decimal>(c, "SELECT unit_cost_usd FROM app.stock_transaction WHERE part_id = @p", ("p", chain.Part))));
        Assert.True(await AuditSinceAsync(fx, x.Org, ReceiptAccepted, seq) >= 1);
    }

    [Fact] // RL4: a declined held line is Returned and posts nothing
    public async Task INV24_AC7_GivenHeldLine_WhenDeclined_ThenReturnedAndNothingPosted()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 4m, 5m);
        var receiver = await ReceiverAsync(fx, x);
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 4m, chain.Main, 5.25m)), "receive at 5.25");
        var held = Id(Assert.Single(await ReceiptLinesAsync(fx, x.Org, chain.Po)));

        await OkAsync(await DeclineHeldAsync(x.Admin2, held), "decline"); // Gate 4 disclosed edit (K260)

        Assert.Equal("returned", S(await RowAsync(fx, x.Org, "po_receipt_line", held), "state"));
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, chain.Part));
        Assert.Equal(0m, await OnHandAsync(fx, x.Org, chain.Part, chain.Main));
    }

    [Fact] // RL5 / INV-24-AC9: a return of 2 of 6 received is a new return line linked to the original and a compensating adjust row (reverses the receive row); on hand 4; a return when the stock is no longer on hand is 409 insufficient_stock
    public async Task INV24_AC9_GivenReceivedLine_WhenReturnedToVendor_ThenCompensatingRowAndRefusedWhenNotOnHand()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 6m, 5m);
        var receiver = await ReceiverAsync(fx, x);
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 6m, chain.Main)), "receive 6");
        var accepted = Assert.Single(await ReceiptLinesAsync(fx, x.Org, chain.Po));

        await OkAsync(await ReturnToVendorAsync(receiver.Client, Id(accepted), 2m), "return 2");

        var ret = Assert.Single(await ReceiptLinesAsync(fx, x.Org, chain.Po), l => S(l, "kind") == "return");
        Assert.Equal(Id(accepted).ToString(), S(ret, "returns_receipt_line_id"));
        Assert.Equal(4m, await OnHandAsync(fx, x.Org, chain.Part, chain.Main));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_transaction WHERE part_id = @p AND kind = 'adjust' AND reverses_transaction_id = @t",
            ("p", chain.Part), ("t", Guid.Parse(S(accepted, "ledger_transaction_id")!))));
        Assert.Equal(4m, Dec(await RowAsync(fx, x.Org, "purchase_order_line", chain.PoLine), "received_qty"));

        var reason = await ReasonAsync(fx, x.Org);
        await StatusAsync(await ScrapAsync(x.Admin, AdjustBody(chain.Part, chain.Main, 3m, x.Each, reason)), HttpStatusCode.Created, "scrap 3 (1 left)");
        await RefusedAsync(await ReturnToVendorAsync(receiver.Client, Id(accepted), 2m), 409, "insufficient_stock", "return more than on hand");
        Assert.Equal(1m, await OnHandAsync(fx, x.Org, chain.Part, chain.Main));
    }

    [Fact] // INV-24-AC13: the requester and the requisition approver are refused (409 receiver_conflict); a third person receives
    public async Task INV24_AC13_GivenRequesterOrApprover_WhenReceiving_Then409ReceiverConflict()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 3m, 5m);

        await RefusedAsync(await PoReceiveAsync(x.Admin, chain.Po, null, RcvLine(chain.PoLine, 3m, chain.Main)), 409, "receiver_conflict", "requester receives");
        await RefusedAsync(await PoReceiveAsync(x.Admin2, chain.Po, null, RcvLine(chain.PoLine, 3m, chain.Main)), 409, "receiver_conflict", "approver receives");
        Assert.Equal(0L, await ReceiptCountAsync(fx, x.Org, chain.Po));

        var receiver = await ReceiverAsync(fx, x);
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 3m, chain.Main)), "third person receives");
        Assert.Equal(1L, await ReceiptCountAsync(fx, x.Org, chain.Po));
    }

    [Fact] // INV-24-AC11: a receipt retried with the same X-Client-Operation-Id answers the first receipt; one receipt, one ledger row, on hand rose once
    public async Task INV24_AC11_GivenSameOperationId_WhenReceiptRetried_ThenFirstAnswerAndOnePost()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 5m, 5m);
        var receiver = await ReceiverAsync(fx, x);
        var op = Guid.NewGuid().ToString();

        var first = await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, op, RcvLine(chain.PoLine, 3m, chain.Main)), "receive");
        var retry = await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, op, RcvLine(chain.PoLine, 3m, chain.Main)), "retry");

        Assert.Equal(Id(first), Id(retry));
        Assert.Equal(1L, await ReceiptCountAsync(fx, x.Org, chain.Po));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, chain.Part));
        Assert.Equal(3m, await OnHandAsync(fx, x.Org, chain.Part, chain.Main));
    }

    [Fact] // PUR s.7 test note: two parallel receipts of 5 for the last 5 open units (PO row FOR UPDATE): one accepted 5, the other held 5 as over-receipt; one ledger row
    public async Task INV24_RL2_GivenFiveOpen_WhenTwoReceiptsOfFiveRace_ThenOneAcceptedOneHeld()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 5m, 5m);
        var r1 = await ReceiverAsync(fx, x, "receiver");
        var r2 = await ReceiverAsync(fx, x, "receiver2");

        var answers = await Task.WhenAll(
            PoReceiveAsync(r1.Client, chain.Po, null, RcvLine(chain.PoLine, 5m, chain.Main)),
            PoReceiveAsync(r2.Client, chain.Po, null, RcvLine(chain.PoLine, 5m, chain.Main)));

        Assert.All(answers, a => Assert.True(a.IsSuccessStatusCode, $"each receipt is recorded: {(int)a.StatusCode}"));
        var lines = await ReceiptLinesAsync(fx, x.Org, chain.Po);
        Assert.Equal(5m, Dec(Assert.Single(Of(lines, "accepted")), "quantity"));
        var held = Assert.Single(Of(lines, "held"));
        Assert.Equal("over_receipt", S(held, "hold_reason"));
        Assert.Equal(5m, Dec(held, "quantity"));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, chain.Part));
        Assert.Equal(5m, await OnHandAsync(fx, x.Org, chain.Part, chain.Main));
    }

    [Fact] // PUR 7.4 test: 10 received at 2.00 then 10 at 4.00 (two POs) give a moving average of 3.0000
    public async Task INV24_AC8_GivenTwoReceiptsAtTwoPrices_WhenReceived_ThenMovingAverageThree()
    {
        var x = await XAsync();
        var part = await PartAsync(x);
        var store = await StoreroomAsync(fx, x, x.SiteA);
        var receiver = await ReceiverAsync(fx, x);
        var a = await PoChainAsync(fx, x, 10m, 2m, part, store);
        await OkAsync(await PoReceiveAsync(receiver.Client, a.Po, null, RcvLine(a.PoLine, 10m, store.Main)), "receive 10 at 2.00");
        var b = await PoChainAsync(fx, x, 10m, 4m, part, store);
        await OkAsync(await PoReceiveAsync(receiver.Client, b.Po, null, RcvLine(b.PoLine, 10m, store.Main)), "receive 10 at 4.00");

        Assert.Equal(3.0000m, await AverageCostAsync(fx, x.Org, part));
        Assert.Equal(20m, await OnHandAsync(fx, x.Org, part, store.Main));
    }

    [Fact] // INV-24-AC14 / PUR 7.4: one case of 12 at 24.00 posts 12 each at 2.0000 per base unit (exact decimals; entered quantity 1 in the case unit)
    public async Task INV24_AC14_GivenCaseOfTwelve_WhenReceived_ThenTwelveEachAtTwo()
    {
        var x = await XAsync();
        var part = await PartAsync(x);
        await OkAsync(await ConversionAsync(x.Admin, part, x.Case, 12m), "case = 12 each");
        var chain = await PoChainAsync(fx, x, 1m, 24m, part, purchaseUnit: x.Case);
        var receiver = await ReceiverAsync(fx, x);

        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 1m, chain.Main)), "receive 1 case");

        var tx = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT quantity_base::text || '|' || unit_cost_usd::text FROM app.stock_transaction WHERE part_id = @p AND kind = 'receive'", ("p", part)));
        Assert.Equal("12.0000|2.0000", tx);
        Assert.Equal(12m, Dec(Assert.Single(await ReceiptLinesAsync(fx, x.Org, chain.Po)), "base_quantity"));
    }

    [Fact] // INV-22-AC4 / PUR 7.4: an accepted receipt line appends a part_price row (source receipt, linked to the receipt line) and purchasing.price.recorded is audited
    public async Task INV22_AC4_GivenAcceptedReceipt_WhenPosted_ThenPartPriceAppendedFromReceipt()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 2m, 4.8m);
        var receiver = await ReceiverAsync(fx, x);
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 2m, chain.Main)), "receive");

        var line = Assert.Single(await ReceiptLinesAsync(fx, x.Org, chain.Po));
        var price = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT unit_price_usd::text || '|' || vendor_id::text || '|' || coalesce(receipt_line_id::text, '') FROM app.part_price WHERE part_id = @p AND source = 'receipt'", ("p", chain.Part)));
        Assert.Equal([$"4.8000|{chain.Vendor}|{Id(line)}"], price);
        Assert.True(await AuditSinceAsync(fx, x.Org, PriceRecorded, seq) >= 1);
    }
}
