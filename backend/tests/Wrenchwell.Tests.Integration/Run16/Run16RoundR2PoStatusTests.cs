using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16R2;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R2, INV-25b and INV-25d reads (spec 4.3, 4.5; RC4; SA-R16-6, F1810): the PO's invoiceSummary, computed on read: none without a live
/// invoice; recorded when goods invoiced equals the received value to the cent; otherwise differs (a short delivery, an invoice ahead of the
/// receipt); the received value is accepted RECEIVE lines minus RETURN lines at received prices (held and declined lines excluded); freight,
/// other and tax are shown beside and never compared; a voided invoice is not live; differencePct is of the received value (null at 0); the
/// list row carries invoiceStatus; a caller without order prices gets no summary. The cross-order list: paged (default 50, cap 100), newest
/// invoice date first, q on the invoice number (escaped), filters by vendor and state; one volume case under a stated threshold. Red first.
/// </summary>
public sealed class Run16RoundR2PoStatusTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r16-r2-status");

    private static void AssertSummary(JsonObject s, string status, int count, decimal goods, decimal received, decimal difference)
    {
        Assert.True((string?)s["status"] == status, $"status {status}: {s.ToJsonString()}");
        Assert.Equal(count, (int?)s["count"]);
        Assert.Equal(goods, Money(s, "goodsInvoicedUsd"));
        Assert.Equal(received, Money(s, "receivedValueUsd"));
        Assert.Equal(difference, Money(s, "differenceUsd"));
    }

    [Fact] // INV-25b: a sent PO with no invoice: status none, count 0, received value 0.00; the list row says none
    public async Task INV25b_GivenNoInvoice_WhenRead_ThenNone()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 12.00m);
        AssertSummary(await SummaryOkAsync(x.Admin, chain.Po), "none", 0, 0m, 0m, 0m);
        var row = (await ListAsync(x.Admin, $"{PurchaseOrders}?vendorId={chain.Vendor}")).Single(r => Id(r) == chain.Po);
        Assert.Equal("none", (string?)row["invoiceStatus"]);
    }

    [Fact] // INV-25b-AC1: 10 received at 12.00 (120.00), goods invoiced 120.00 -> recorded, difference 0.00, pct 0; the list row says recorded
    public async Task INV25b_AC1_GivenGoodsEqualReceived_WhenRead_ThenRecorded()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        await RecordIdAsync(x.Admin, chain.Po, Number(), 120.00m);
        var s = await SummaryOkAsync(x.Admin, chain.Po);
        AssertSummary(s, "recorded", 1, 120.00m, 120.00m, 0.00m);
        Assert.Equal(0m, Num(s, "differencePct"));
        var row = (await ListAsync(x.Admin, $"{PurchaseOrders}?vendorId={chain.Vendor}")).Single(r => Id(r) == chain.Po);
        Assert.Equal("recorded", (string?)row["invoiceStatus"]);
    }

    [Fact] // INV-25b-AC1: short delivery: 6 of 10 received (72.00), goods invoiced 120.00 -> differs, difference 48.00, pct 66.67 of the received value; one cent off is already differs (no tolerance, RC4)
    public async Task INV25b_AC1_GivenShortDelivery_WhenRead_ThenDiffers()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 6m);
        await RecordIdAsync(x.Admin, chain.Po, Number(), 120.00m);
        var s = await SummaryOkAsync(x.Admin, chain.Po);
        AssertSummary(s, "differs", 1, 120.00m, 72.00m, 48.00m);
        Assert.Equal(66.67m, Num(s, "differencePct"));

        var cent = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        await RecordIdAsync(x.Admin, cent.Po, Number(), 120.01m);
        AssertSummary(await SummaryOkAsync(x.Admin, cent.Po), "differs", 1, 120.01m, 120.00m, 0.01m);
    }

    [Fact] // INV-25b: an invoice ahead of the receipt (nothing received yet) -> differs, received 0.00, difference 120.00, differencePct null
    public async Task INV25b_GivenInvoiceBeforeReceipt_WhenRead_ThenDiffersAndPctNull()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 12.00m);
        await RecordIdAsync(x.Admin, chain.Po, Number(), 120.00m);
        var s = await SummaryOkAsync(x.Admin, chain.Po);
        AssertSummary(s, "differs", 1, 120.00m, 0.00m, 120.00m);
        Assert.Null(Num(s, "differencePct"));
    }

    [Fact] // INV-25b / SA-R16-6: a return of 2 of 10 reduces the received value to 96.00 (accepted receive 120.00 minus return 24.00); goods 96.00 -> recorded
    public async Task INV25b_GivenReturn_WhenRead_ThenReceivedValueReduced()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var receiver = await ReceiverAsync(fx, x);
        var accepted = Assert.Single(await ReceiptLinesOfAsync(fx, x.Org, chain.Po, "receive", "accepted"));
        await OkAsync(await ReturnToVendorAsync(receiver.Client, Id(accepted), 2m), "return 2");
        await RecordIdAsync(x.Admin, chain.Po, Number(), 96.00m);
        AssertSummary(await SummaryOkAsync(x.Admin, chain.Po), "recorded", 1, 96.00m, 96.00m, 0.00m);
    }

    [Fact] // SA-R16-6: 12 received on 10 ordered -> 10 accepted (120.00) and 2 held: the held line is excluded; after the decline (kind receive, state returned) it stays excluded; goods 120.00 -> recorded
    public async Task INV25b_GivenHeldThenDeclinedLine_WhenRead_ThenExcluded()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 12m);
        var held = Assert.Single(await ReceiptLinesOfAsync(fx, x.Org, chain.Po, "receive", "held"));
        await RecordIdAsync(x.Admin, chain.Po, Number(), 120.00m);
        AssertSummary(await SummaryOkAsync(x.Admin, chain.Po), "recorded", 1, 120.00m, 120.00m, 0.00m);

        await OkAsync(await DeclineHeldAsync(x.Admin2, Id(held)), "decline the held 2");
        Assert.Single(await ReceiptLinesOfAsync(fx, x.Org, chain.Po, "receive", "returned"));
        AssertSummary(await SummaryOkAsync(x.Admin, chain.Po), "recorded", 1, 120.00m, 120.00m, 0.00m);
    }

    [Fact] // INV-25b / RC4: freight 15.00, other 5.00 and tax 9.60 beside goods 120.00 are shown (other 20.00, tax 9.60, total 149.60; F1836) and not compared: still recorded
    public async Task INV25b_GivenFreightOtherAndTax_WhenRead_ThenShownBesideNotCompared()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        await RecordOkAsync(x.Admin, chain.Po, LinesBody(Number(), [Line("goods", 120.00m), Line("freight", 15.00m, "Freight"), Line("other", 5.00m, "Handling"), Line("tax", 9.60m, "Tax")]));
        var s = await SummaryOkAsync(x.Admin, chain.Po);
        AssertSummary(s, "recorded", 1, 120.00m, 120.00m, 0.00m);
        Assert.Equal([20.00m, 9.60m, 149.60m], new[] { Money(s, "otherInvoicedUsd"), Money(s, "taxInvoicedUsd"), Money(s, "totalInvoicedUsd") });
    }

    [Fact] // INV-25b / spec 4.3: two live invoices add up (60.00 + 60.00 = 120.00 -> recorded, count 2); a voided one is not live (after the void: 60.00 -> differs, count 1); voiding the last -> none
    public async Task INV25b_GivenTwoInvoicesAndVoids_WhenRead_ThenOnlyLiveCount()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var a = await RecordIdAsync(x.Admin, chain.Po, Number(), 60.00m);
        var b = await RecordIdAsync(x.Admin, chain.Po, Number(), 60.00m);
        AssertSummary(await SummaryOkAsync(x.Admin, chain.Po), "recorded", 2, 120.00m, 120.00m, 0.00m);
        await VoidOkAsync(x.Admin, chain.Po, a);
        AssertSummary(await SummaryOkAsync(x.Admin, chain.Po), "differs", 1, 60.00m, 120.00m, -60.00m);
        await VoidOkAsync(x.Admin, chain.Po, b);
        AssertSummary(await SummaryOkAsync(x.Admin, chain.Po), "none", 0, 0m, 120.00m, -120.00m);
    }

    [Fact] // INV-25b-AC3 / RS2: a purchasing viewer without order prices gets no invoiceSummary on the PO view and no invoiceStatus on the list row; the approver (prices) gets both
    public async Task INV25b_AC3_GivenViewerWithoutPrices_WhenRead_ThenNoSummary()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        await RecordIdAsync(x.Admin, chain.Po, Number(), 120.00m);
        var viewer = await x.RoleUserAsync(fx, "r2viewer", "purchasing.view");
        var approver = await x.RoleUserAsync(fx, "r2approver", "purchasing.view", "purchasing.approve");

        Assert.Null(await SummaryAsync(viewer.Client, chain.Po));
        var row = (await ListAsync(viewer.Client, $"{PurchaseOrders}?vendorId={chain.Vendor}")).Single(r => Id(r) == chain.Po);
        Assert.Null((string?)row["invoiceStatus"]);
        Assert.Equal("recorded", (string?)(await SummaryOkAsync(approver.Client, chain.Po))["status"]);
    }

    [Fact] // Q3 / INV-25d-AC3: the PO view offers record_invoice on a sent PO to an administrator and gives the plain blocked reason on a draft PO
    public async Task INV25d_AC3_GivenPoStates_WhenViewed_ThenRecordInvoiceAllowedOrBlockedWithReason()
    {
        var x = await XAsync();
        var sent = await PoChainAsync(fx, x, 2m, 5.00m);
        Assert.Contains("record_invoice", (await PoViewAsync(x.Admin, sent.Po))["allowedActions"]!.AsArray().Select(n => (string?)n));
        var draft = await PoChainAsync(fx, x, 2m, 5.00m, upTo: "draft");
        var view = await PoViewAsync(x.Admin, draft.Po);
        Assert.DoesNotContain("record_invoice", view["allowedActions"]!.AsArray().Select(n => (string?)n));
        Assert.False(string.IsNullOrWhiteSpace((string?)view["blockedReasons"]?["record_invoice"]), $"a plain reason for record_invoice on a draft: {view["blockedReasons"]?.ToJsonString()}");
    }

    // ------------------------------------------------------------------------------------------- the cross-order list (spec 4.5, F1810)

    [Fact] // spec 4.5: GET /purchasing/invoices filters by vendor and state, newest invoice date first, q matches the invoice number; a "%" in q is a literal (escaped), not a wildcard
    public async Task INV25d_AC2_GivenInvoices_WhenListFiltered_ThenVendorStateQAndOrder()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var older = Id(await RecordOkAsync(x.Admin, chain.Po, GoodsBody($"LST-{tag}-A", 10.00m, invoiceDate: "2026-10-01")));
        var newer = Id(await RecordOkAsync(x.Admin, chain.Po, GoodsBody($"LST-{tag}-B", 10.00m, invoiceDate: "2026-11-01")));
        var voided = Id(await RecordOkAsync(x.Admin, chain.Po, GoodsBody($"LST-{tag}-C", 10.00m, invoiceDate: "2026-10-15")));
        await VoidOkAsync(x.Admin, chain.Po, voided);

        var byVendor = await ListAsync(x.Admin, $"{AllInvoices}?vendorId={chain.Vendor}");
        Assert.Equal([newer, voided, older], byVendor.Select(Id).ToArray());
        Assert.Equal([newer, older], (await ListAsync(x.Admin, $"{AllInvoices}?vendorId={chain.Vendor}&state=recorded")).Select(Id).ToArray());
        Assert.Equal([voided], (await ListAsync(x.Admin, $"{AllInvoices}?vendorId={chain.Vendor}&state=voided")).Select(Id).ToArray());
        Assert.Equal([older], (await ListAsync(x.Admin, $"{AllInvoices}?q=lst-{tag}-a")).Select(Id).ToArray());
        Assert.Empty(await ListAsync(x.Admin, $"{AllInvoices}?q={Uri.EscapeDataString($"LST-{tag}%")}"));
        Assert.Equal([older], (await ListAsync(x.Admin, $"{AllInvoices}?vendorId={chain.Vendor}&from=2026-09-01&to=2026-10-10")).Select(Id).ToArray());
        var row = byVendor[0];
        Assert.Equal(chain.Po.ToString(), (string?)row["purchaseOrderId"]);
        Assert.Equal(10.00m, Money(row, "totalUsd"));
    }

    [Fact] // F1810 / performance floor: 60 invoices of one vendor: page 1 holds 50 (default), total 60, pageSize above 100 is capped at 100, page 2 holds 10; the first page answers within 2 seconds
    public async Task INV25d_GivenSixtyInvoices_WhenListed_ThenPagedAndCappedWithinThreshold()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        for (var i = 0; i < 60; i++) await RecordOkAsync(x.Admin, chain.Po, GoodsBody($"VOL-{tag}-{i:000}", 1.00m));

        var clock = Stopwatch.StartNew();
        var page1 = await StatusAsync(await x.Admin.GetAsync($"{AllInvoices}?vendorId={chain.Vendor}"), HttpStatusCode.OK, "page 1");
        clock.Stop();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"page 1 of 60 within 2 s: {clock.Elapsed.TotalMilliseconds:0} ms");
        Assert.Equal(50, Items(page1).Length);
        Assert.Equal(60, (int?)page1["total"]);
        Assert.Equal(50, (int?)page1["pageSize"]);
        var page2 = await StatusAsync(await x.Admin.GetAsync($"{AllInvoices}?vendorId={chain.Vendor}&page=2"), HttpStatusCode.OK, "page 2");
        Assert.Equal(10, Items(page2).Length);
        var capped = await StatusAsync(await x.Admin.GetAsync($"{AllInvoices}?vendorId={chain.Vendor}&pageSize=500"), HttpStatusCode.OK, "pageSize 500");
        Assert.Equal(100, (int?)capped["pageSize"]);
        Assert.Equal(60, Items(capped).Length);
    }
}
