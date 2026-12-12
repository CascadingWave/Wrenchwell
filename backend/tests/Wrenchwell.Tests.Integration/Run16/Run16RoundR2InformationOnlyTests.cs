using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16R2;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R2, INV-25b-AC2 (spec 4.3 last rule, P7; RC4): the invoice status is information only: with a "differs" invoice recorded, receiving,
/// closing, cancelling and sending the order work exactly as without one, and none of these actions writes an invoice event; receiving never
/// reads invoice data (the received value follows the receipt; the invoice row is unchanged). Red until the round exists.
/// </summary>
public sealed class Run16RoundR2InformationOnlyTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r16-r2-info");

    private Task<long> InvoiceEventsSinceAsync(Guid org, long seq) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action LIKE 'purchasing.invoice.%'", ("s", seq));

    [Fact] // INV-25b-AC2: a sent PO of 10 with a differs invoice (goods 200.00, nothing received): the receipt of 6 and then 4 is accepted, the PO becomes received then closes; the invoice row is unchanged and no invoice event is written by the actions
    public async Task INV25b_AC2_GivenDiffersInvoice_WhenReceivedAndClosed_ThenNotBlocked()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 12.00m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 200.00m);
        Assert.Equal("differs", (string?)(await SummaryOkAsync(x.Admin, chain.Po))["status"]);
        var row = await InvoiceRowAsync(fx, x.Org, inv);
        var receiver = await ReceiverAsync(fx, x);
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 6m, chain.Main)), "receive 6");
        Assert.Equal("partially_received", await PoStateAsync(fx, x.Org, chain.Po));
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 4m, chain.Main)), "receive 4");
        Assert.Equal("received", await PoStateAsync(fx, x.Org, chain.Po));
        Assert.Equal(10m, await OnHandAsync(fx, x.Org, chain.Part, chain.Main));
        await OkAsync(await ClosePoAsync(x.Admin, chain.Po), "close");
        Assert.Equal("closed", await PoStateAsync(fx, x.Org, chain.Po));

        Assert.Equal(row, await InvoiceRowAsync(fx, x.Org, inv));
        Assert.Equal(0L, await InvoiceEventsSinceAsync(x.Org, seq));
        Assert.Equal(120.00m, Money(await SummaryOkAsync(x.Admin, chain.Po), "receivedValueUsd"));
    }

    [Fact] // INV-25b-AC2: a sent PO with a recorded invoice and nothing received is cancelled as without one; the invoice stays (recorded, information only) and no invoice event is written
    public async Task INV25b_AC2_GivenInvoice_WhenPoCancelled_ThenNotBlocked()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 4m, 10.00m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m);
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await CancelPoAsync(x.Admin, chain.Po), "cancel with an invoice recorded");
        Assert.Equal("cancelled", await PoStateAsync(fx, x.Org, chain.Po));
        Assert.StartsWith("recorded|", await InvoiceRowAsync(fx, x.Org, inv));
        Assert.Equal(0L, await InvoiceEventsSinceAsync(x.Org, seq));
    }

    [Fact] // INV-25b-AC2: an approved (not yet sent) PO with an invoice recorded is sent as without one
    public async Task INV25b_AC2_GivenInvoiceOnApprovedPo_WhenSent_ThenNotBlocked()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 4m, 10.00m, upTo: "approved");
        await RecordIdAsync(x.Admin, chain.Po, Number(), 99.00m);
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await SendPoAsync(x.Admin, chain.Po), "send with an invoice recorded");
        Assert.Equal("sent", await PoStateAsync(fx, x.Org, chain.Po));
        Assert.Equal(0L, await InvoiceEventsSinceAsync(x.Org, seq));
    }

    [Fact] // P7: a held line decided and a return to vendor on an order with an invoice work as without one; the receipt lines do not reference the invoice
    public async Task INV25b_AC2_GivenInvoice_WhenHeldDecidedAndReturned_ThenNotBlocked()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 12m); // 10 accepted, 2 held
        await RecordIdAsync(x.Admin, chain.Po, Number(), 144.00m);
        var receiver = await ReceiverAsync(fx, x);
        var held = Assert.Single(await ReceiptLinesOfAsync(fx, x.Org, chain.Po, "receive", "held"));
        var accepted = Assert.Single(await ReceiptLinesOfAsync(fx, x.Org, chain.Po, "receive", "accepted"));

        await OkAsync(await DeclineHeldAsync(x.Admin2, Id(held)), "decline held");
        await OkAsync(await ReturnToVendorAsync(receiver.Client, Id(accepted), 1m), "return 1");
        Assert.Equal(108.00m, Money(await SummaryOkAsync(x.Admin, chain.Po), "receivedValueUsd"));
    }
}
