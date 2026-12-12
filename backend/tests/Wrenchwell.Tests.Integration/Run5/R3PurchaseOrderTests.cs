using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R3a, purchase orders (INV-24-AC1, AC2, AC4, AC10, AC17 partly; r3_design.md section 3, PO1-PO10 without the increase sub-flow, K216): a PO
/// only from an Approved requisition, idempotent create (one PO per requisition, vendor and ship-to storeroom), approve within the approved total
/// (409 exceeds_requisition_approval), a recorded send (method stored; a reference holding "@" refused: never an email address), receiving before
/// the send (409 po_not_sent), cancel with receipts (409 po_has_receipts), close only when Received with no Held line, the print view (HTML,
/// PO number, no approver names, purchasing.export.created) and the CSV. Assumptions Q15-Q20 (R5R3Support). Red until R3a exists.
/// </summary>
public sealed class R3PurchaseOrderTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r3-po");

    [Fact] // INV-24-AC1 / PO1: a Submitted (not yet Approved) requisition gives no PO (409); once Approved one Draft PO- carries the line and the requisition is Ordered; created and ordered audited
    public async Task INV24_AC1_GivenApprovedOnly_WhenPoCreated_ThenDraftPoAndRequisitionOrdered()
    {
        var x = await XAsync();
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var v = await VendorAsync(x);
        var part = await PartAsync(x);
        var req = await ReqAsync(x.Admin, ReqBody(x.SiteA, v, ReqLine(part, 10m, 5m, room)));
        await OkAsync(await SubmitAsync(x.Admin, req), "submit");

        Assert.Equal(HttpStatusCode.Conflict, (await CreatePoAsync(x.Admin, req)).StatusCode);
        Assert.Empty(await PoIdsAsync(fx, x.Org, req));

        await OkAsync(await ApproveReqAsync(x.Admin2, req), "approve");
        var seq = await MaxSeqAsync(fx, x.Org);
        await OkAsync(await CreatePoAsync(x.Admin, req), "create PO");

        var po = Assert.Single(await PoIdsAsync(fx, x.Org, req));
        var row = await RowAsync(fx, x.Org, "purchase_order", po);
        Assert.StartsWith("PO-", S(row, "number"), StringComparison.Ordinal);
        Assert.Equal("draft|" + v + "|" + room, S(row, "state") + "|" + S(row, "vendor_id") + "|" + S(row, "ship_to_storeroom_id"));
        var line = await RowAsync(fx, x.Org, "purchase_order_line", Assert.Single(await PoLineIdsAsync(fx, x.Org, po)));
        Assert.Equal(part.ToString(), S(line, "part_id"));
        Assert.Equal(10m, Dec(line, "quantity_ordered"));
        Assert.Equal("ordered", await ReqStateAsync(fx, x.Org, req));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, OrderCreated, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, RequisitionOrdered, seq));
    }

    [Fact] // PO1 idempotent create: the same create retried with the same X-Client-Operation-Id answers the first PO; a second create with a new id makes no second PO
    public async Task INV24_AC1_GivenCreateRetried_WhenSent_ThenOnePo()
    {
        var x = await XAsync();
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var req = await ApprovedReqAsync(x, await VendorAsync(x), ReqLine(await PartAsync(x), 3m, 5m, room));
        var op = Guid.NewGuid().ToString();

        var first = await OkAsync(await CreatePoAsync(x.Admin, req, op), "create");
        var retry = await OkAsync(await CreatePoAsync(x.Admin, req, op), "retry");
        Assert.Equal(PoIdOf(first), PoIdOf(retry));
        var again = await CreatePoAsync(x.Admin, req);
        Assert.True(again.IsSuccessStatusCode || again.StatusCode == HttpStatusCode.Conflict, $"a second create: {(int)again.StatusCode}");

        Assert.Single(await PoIdsAsync(fx, x.Org, req));
    }

    /// <summary>The single PO id of a create answer: "id", or the only element of "orders" / "items" / a bare array.</summary>
    private static string PoIdOf(System.Text.Json.Nodes.JsonObject answer) =>
        S(answer, "id") ?? (Items(answer["orders"]).Length > 0 ? Id(Items(answer["orders"]).Single()).ToString() : Id(Items(answer).Single()).ToString());

    [Fact] // INV-24 PO3: a draft whose total exceeds the requisition's approved total is refused 409 exceeds_requisition_approval (at the edit or at approve); the PO stays Draft
    public async Task INV24_PO3_GivenTotalAboveApproved_WhenApproved_Then409ExceedsRequisitionApproval()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 5m, upTo: "draft");
        var rv = (int?)(await PoViewAsync(x.Admin, chain.Po))["rowVersion"] ?? 1;

        var edit = await PutPoLineAsync(x.Admin, chain.Po, chain.PoLine, 10m, 6m, rv);
        if (edit.IsSuccessStatusCode)
        {
            await RefusedAsync(await ApprovePoAsync(x.Admin2, chain.Po), 409, "exceeds_requisition_approval", "approve above the approved total");
        }
        else
        {
            await RefusedAsync(edit, 409, "exceeds_requisition_approval", "edit above the approved total");
        }

        Assert.Equal("draft", await PoStateAsync(fx, x.Org, chain.Po));
    }

    [Fact] // INV-24-AC2 / PO4: the send is recorded with method, who and when (Sent, sent audited); a reference holding "@" is refused (never an email address) and records nothing
    public async Task INV24_AC2_GivenApprovedPo_WhenSendRecorded_ThenMethodStoredAndEmailReferenceRefused()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 5m, 5m, upTo: "approved");

        var bad = await SendPoAsync(x.Admin, chain.Po, "emailed_outside", "buyer@vendor-qa.test");
        Assert.True((int)bad.StatusCode is 400 or 422, $"a reference with @: {(int)bad.StatusCode}");
        Assert.Equal("approved", await PoStateAsync(fx, x.Org, chain.Po));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.purchase_order_send_record WHERE purchase_order_id = @p", ("p", chain.Po)));
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await SendPoAsync(x.Admin, chain.Po, "handed_over", "Counter at North Depot"), "record send");

        var row = await RowAsync(fx, x.Org, "purchase_order", chain.Po);
        Assert.Equal("sent|handed_over|" + x.O.Org.AdminId, S(row, "state") + "|" + S(row, "sent_method") + "|" + S(row, "sent_by"));
        Assert.NotNull(S(row, "sent_at"));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.purchase_order_send_record WHERE purchase_order_id = @p AND method = 'handed_over'", ("p", chain.Po)));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, OrderSent, seq));
    }

    [Fact] // RL1 guard: receiving against an Approved (not sent) PO is 409 po_not_sent; nothing is stored and no ledger row posts
    public async Task INV24_RL1_GivenUnsentPo_WhenReceived_Then409PoNotSent()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 5m, 5m, upTo: "approved");
        var receiver = await ReceiverAsync(fx, x);

        await RefusedAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 5m, chain.Main)), 409, "po_not_sent", "receive before send");

        Assert.Equal(0L, await ReceiptCountAsync(fx, x.Org, chain.Po));
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, chain.Part));
    }

    [Fact] // PO9: a PO with a receipt cannot be cancelled (409 po_has_receipts); it stays Partially received
    public async Task INV24_PO9_GivenReceipt_WhenCancelled_Then409PoHasReceipts()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 5m);
        var receiver = await ReceiverAsync(fx, x);
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 4m, chain.Main)), "receive 4");

        await RefusedAsync(await CancelPoAsync(x.Admin, chain.Po), 409, "po_has_receipts", "cancel with receipts");

        Assert.Equal("partially_received", await PoStateAsync(fx, x.Org, chain.Po));
    }

    [Fact] // INV-24-AC4 / PO8: close is refused while Partially received and while a Held line exists (409 po_has_held_lines); after the held excess is declined the PO is Received and closes
    public async Task INV24_AC4_GivenOpenOrHeld_WhenClosed_ThenRefusedUntilReceivedWithoutHeld()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 5m);
        var receiver = await ReceiverAsync(fx, x);
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 4m, chain.Main)), "receive 4");
        Assert.Equal(HttpStatusCode.Conflict, (await ClosePoAsync(x.Admin, chain.Po)).StatusCode);

        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 8m, chain.Main)), "receive 8 (6 accepted, 2 held)");
        await RefusedAsync(await ClosePoAsync(x.Admin, chain.Po), 409, "po_has_held_lines", "close with a held line");

        var held = (await ReceiptLinesAsync(fx, x.Org, chain.Po)).Single(l => S(l, "state") == "held");
        await OkAsync(await DeclineHeldAsync(x.Admin2, Id(held)), "decline the held excess"); // Gate 4 disclosed edit (K260): the requester cannot decide a held line (CSE-R5-27)
        Assert.Equal("received", await PoStateAsync(fx, x.Org, chain.Po));
        await OkAsync(await ClosePoAsync(x.Admin, chain.Po), "close");
        Assert.Equal("closed", await PoStateAsync(fx, x.Org, chain.Po));
    }

    [Fact] // INV-24-AC10: a Closed and a Cancelled PO refuse a receipt with 409 (po_closed); nothing stored, no ledger row
    public async Task INV24_AC10_GivenClosedOrCancelledPo_WhenReceived_Then409PoClosed()
    {
        var x = await XAsync();
        var receiver = await ReceiverAsync(fx, x);
        var cancelled = await PoChainAsync(fx, x, 3m, 5m);
        await OkAsync(await CancelPoAsync(x.Admin, cancelled.Po), "cancel the sent PO");
        var closed = await PoChainAsync(fx, x, 3m, 5m);
        await OkAsync(await PoReceiveAsync(receiver.Client, closed.Po, null, RcvLine(closed.PoLine, 3m, closed.Main)), "receive all");
        await OkAsync(await ClosePoAsync(x.Admin, closed.Po), "close");

        await RefusedAsync(await PoReceiveAsync(receiver.Client, cancelled.Po, null, RcvLine(cancelled.PoLine, 1m, cancelled.Main)), 409, "po_closed", "receive on cancelled");
        await RefusedAsync(await PoReceiveAsync(receiver.Client, closed.Po, null, RcvLine(closed.PoLine, 1m, closed.Main)), 409, "po_closed", "receive on closed");

        Assert.Equal(0L, await ReceiptCountAsync(fx, x.Org, cancelled.Po));
        Assert.Equal(1L, await ReceiptCountAsync(fx, x.Org, closed.Po));
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, cancelled.Part));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, closed.Part));
    }

    [Fact] // INV-24-AC2 / section 3: the print view is self-contained HTML with the PO number and no approver name, and writes one purchasing.export.created; the CSV download carries the number and writes another
    public async Task INV24_AC2_GivenSentPo_WhenPrintAndCsvRead_ThenHtmlWithoutApproverAndExportsAudited()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 5m, 5m);
        var number = await PoNumberAsync(fx, x.Org, chain.Po);
        var seq = await MaxSeqAsync(fx, x.Org);

        var print = await x.Admin.GetAsync($"{PurchaseOrders}/{chain.Po}/print");
        var html = await print.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, print.StatusCode);
        Assert.StartsWith("text/html", print.Content.Headers.ContentType?.MediaType ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains(number, html, StringComparison.Ordinal);
        Assert.DoesNotContain(x.O.Admin2Name, html, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"<script[^>]+src=|<link[^>]+href=""https?://", html);
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, ExportCreatedPurchasing, seq));

        var csv = await x.Admin.GetAsync($"{PurchaseOrders}/{chain.Po}/csv");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        Assert.Contains(number, await csv.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(2L, await AuditSinceAsync(fx, x.Org, ExportCreatedPurchasing, seq));
    }

    [Fact] // INV-24-AC16: another organization reads, receives against and prints the PO as 404 with the body of a missing PO; nothing stored
    public async Task INV24_AC16_GivenOtherOrg_WhenPoReadReceivedOrPrinted_Then404()
    {
        var x = await XAsync();
        var other = await CtxAsync(fx, "r3-po-b");
        var chain = await PoChainAsync(fx, x, 5m, 5m);
        var missing = await NotFoundBodyAsync(await other.Admin.GetAsync($"{PurchaseOrders}/{Guid.CreateVersion7()}"), "missing");

        Assert.Equal(missing, await NotFoundBodyAsync(await other.Admin.GetAsync($"{PurchaseOrders}/{chain.Po}"), "other org read"));
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.GetAsync($"{PurchaseOrders}/{chain.Po}/print")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PoReceiveAsync(other.Admin, chain.Po, null, RcvLine(chain.PoLine, 1m, chain.Main))).StatusCode);
        Assert.Equal(0L, await ReceiptCountAsync(fx, x.Org, chain.Po));
    }
}
