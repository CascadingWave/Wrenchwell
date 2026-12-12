using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Gate 4 fix loop, fixer F2 (Purchasing): CSE-R5-04, 05, 09, 10, 11, 12, 17, 18, 27, 28, 29, 30, 31, 32, 45 under rulings K250, K254, K255,
/// K256 (g4_fix_brief.md). Each test failed against the R4 head (b4b1790) and pins the exact server decision after the fix; a sibling path shows
/// the allowed case still works. Synthetic data only.
/// </summary>
public sealed class G4PurchasingTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "g4-pur");

    private static Dictionary<string, object?> D(params (string K, object? V)[] kv) => kv.ToDictionary(p => p.K, p => p.V);

    private Task<U> ApproverAsync(Ctx x) => x.RoleUserAsync(fx, "g4approver", "purchasing.view", "purchasing.approve");

    /// <summary>Edits, submits and approves requisitions (purchasing.view, create, edit, approve at all sites), like a storeroom lead who also approves.</summary>
    private Task<U> EditorAsync(Ctx x) => x.RoleUserAsync(fx, "g4editor", "purchasing.view", "purchasing.create", "purchasing.edit", "purchasing.approve");

    private async Task<(Guid Req, Guid Line)> SubmittedReqAsync(Ctx x, ApiClient by, decimal qty = 10m, decimal price = 5m)
    {
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var req = await ReqAsync(by, ReqBody(x.SiteA, await VendorAsync(x), ReqLine(await PartAsync(x), qty, price, room)));
        await OkAsync(await SubmitAsync(by, req), "submit");
        return (req, (await ReqLineIdsAsync(fx, x.Org, req))[0]);
    }

    // ------------------------------------------------------------------------------------------- K255: CSE-R5-04, CSE-R5-09

    [Fact] // CSE-R5-04 / K255: an approver who changed the quantities cannot approve the changed version after the requester resubmits (409 editor_cannot_approve); another approver can
    public async Task CSE04_GivenApproverChangedLines_WhenTheyApproveResubmitted_Then409EditorCannotApprove()
    {
        var x = await XAsync();
        var (req, line) = await SubmittedReqAsync(x, x.Admin);
        await OkAsync(await ChangeAsync(x.Admin2, req, line, 1000m, "Raise to a year's stock (QA)"), "approver changes the quantity");
        await OkAsync(await ReqActionAsync(x.Admin, req, "resubmit"), "requester resubmits");

        Assert.Equal("editor_cannot_approve", S(await DecisionAsync(x.Admin2, req), "reasonCode"));
        await RefusedAsync(await ApproveReqAsync(x.Admin2, req), 409, "editor_cannot_approve", "the changer approves the changed version");
        Assert.Equal("submitted", await ReqStateAsync(fx, x.Org, req));

        var other = await ApproverAsync(x);
        await OkAsync(await ApproveReqAsync(other.Client, req), "another approver approves");
        Assert.Equal("approved", await ReqStateAsync(fx, x.Org, req));
    }

    [Fact] // CSE-R5-04 / K255: an edit holder who uses "edit after approval" on someone else's requisition cannot then approve it (409 editor_cannot_approve)
    public async Task CSE04_GivenEditAfterApprovalByEditor_WhenEditorApproves_Then409EditorCannotApprove()
    {
        var x = await XAsync();
        var (req, line) = await SubmittedReqAsync(x, x.Admin);
        await OkAsync(await ApproveReqAsync(x.Admin2, req), "first approval");
        var editor = await EditorAsync(x);
        await OkAsync(await EditApprovedAsync(editor.Client, req, line, 40m), "editor edits after approval");
        Assert.Equal("submitted", await ReqStateAsync(fx, x.Org, req));

        await RefusedAsync(await ApproveReqAsync(editor.Client, req), 409, "editor_cannot_approve", "the editor approves their own edit");
        await OkAsync(await ApproveReqAsync(x.Admin2, req), "an approver who did not edit it approves");
    }

    [Fact] // CSE-R5-09 / K255: a person who drafted a requisition that someone else submitted cannot approve it (409 editor_cannot_approve)
    public async Task CSE09_GivenDraftSubmittedByAnother_WhenDrafterApproves_Then409EditorCannotApprove()
    {
        var x = await XAsync();
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var req = await ReqAsync(x.Admin, ReqBody(x.SiteA, await VendorAsync(x), ReqLine(await PartAsync(x), 3m, 5m, room)));
        var editor = await EditorAsync(x);
        await OkAsync(await SubmitAsync(editor.Client, req), "another person submits the draft");

        await RefusedAsync(await ApproveReqAsync(x.Admin, req), 409, "editor_cannot_approve", "the drafter approves");
        await OkAsync(await ApproveReqAsync(x.Admin2, req), "a third person approves");
    }

    // ------------------------------------------------------------------------------------------- K254: CSE-R5-05, CSE-R5-32

    private async Task<(Wo W, Guid Wo, Guid Req)> ApprovedDirectAsync(Guid? vendor = null, string key = "g4-direct")
    {
        var w = await WoAsync(fx, key);
        var wo = await OrderAsync(fx, w);
        var v = vendor is null ? (Guid?)null : await VendorAsync(w.I);
        var req = await ReqAsync(w.Admin, KindBody("direct", w.I.SiteA, v, wo, [DirectLine()]));
        await OkAsync(await SubmitAsync(w.Admin, req), "submit direct");
        await OkAsync(await ApproveReqAsync(w.I.Admin2, req), "approve direct");
        return (w, wo, req);
    }

    private Task<long> DirectLinesAsync(Wo w, Guid wo) => fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_part_line WHERE work_order_id = @w AND source = 'direct'", ("w", wo));

    [Fact] // CSE-R5-05 / K254: recording more than the approved quantity or above the approved estimate is refused 409 exceeds_requisition_approval and nothing is stored; the approved figures record
    public async Task CSE05_GivenAboveApproved_WhenPurchaseRecorded_Then409AndNothingStored()
    {
        var (w, wo, req) = await ApprovedDirectAsync();

        await RefusedAsync(await RecordPurchaseAsync(w.Admin, req, 42.5m, quantity: 100m), 409, "exceeds_requisition_approval", "100 recorded against 1 approved");
        await RefusedAsync(await RecordPurchaseAsync(w.Admin, req, 5000m), 409, "exceeds_requisition_approval", "5000.00 recorded against 42.50 approved");
        Assert.Equal(0L, await DirectLinesAsync(w, wo));
        Assert.Equal("approved", await ReqStateAsync(fx, w.Org, req));

        await OkAsync(await RecordPurchaseAsync(w.Admin, req, 42.5m), "the approved quantity at the approved price");
        Assert.Equal(1L, await DirectLinesAsync(w, wo));
    }

    [Fact] // CSE-R5-05 / K254: a requisition approved for a vendor is recorded from that vendor only (409 vendor_mismatch for a free-text other vendor)
    public async Task CSE05_GivenApprovedVendor_WhenRecordedFromAnother_Then409VendorMismatch()
    {
        var (w, wo, req) = await ApprovedDirectAsync(vendor: Guid.Empty, key: "g4-direct-v");
        var vendor = Guid.Parse(S((await ReqViewAsync(w.Admin, req)), "vendorId")!);

        await RefusedAsync(await RecordPurchaseAsync(w.Admin, req, 42.5m), 409, "vendor_mismatch", "a free-text other vendor");
        Assert.Equal(0L, await DirectLinesAsync(w, wo));

        await OkAsync(await ReqActionAsync(w.Admin, req, "record-purchase", D(("vendorId", vendor), ("vendorName", null), ("quantity", 1m), ("unitPriceUsd", 42.5m),
            ("purchasedOn", Day(Today)), ("reference", "INV-5520"))), "recorded from the approved vendor");
        Assert.Equal(1L, await DirectLinesAsync(w, wo));
    }

    [Fact] // CSE-R5-32: a direct quantity with a 4th decimal is refused (422) instead of storing 3 decimals and costing 4; nothing is stored
    public async Task CSE32_GivenFourDecimals_WhenPurchaseRecorded_Then422()
    {
        var (w, wo, req) = await ApprovedDirectAsync(key: "g4-direct-q");

        var res = await RecordPurchaseAsync(w.Admin, req, 42.5m, quantity: 0.5005m);
        Assert.Equal(422, (int)res.StatusCode);
        Assert.Equal(0L, await DirectLinesAsync(w, wo));
        await OkAsync(await RecordPurchaseAsync(w.Admin, req, 42.5m, quantity: 0.5m), "three decimals record");
    }

    // ------------------------------------------------------------------------------------------- K256: CSE-R5-11

    [Fact] // CSE-R5-11 / K256: the creator of a purchase order cannot approve it (409 po_creator_cannot_approve); another person can
    public async Task CSE11_GivenPoCreator_WhenApproving_Then409PoCreatorCannotApprove()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 5m, upTo: "draft");

        await RefusedAsync(await ApprovePoAsync(x.Admin, chain.Po), 409, "po_creator_cannot_approve", "the creator approves");
        Assert.Equal("draft", await PoStateAsync(fx, x.Org, chain.Po));
        await OkAsync(await ApprovePoAsync(x.Admin2, chain.Po), "another person approves");
    }

    [Fact] // CSE-R5-11 / K256: trading quantity for a higher unit price within the total (10 x 5.00 -> 5 x 10.00) is refused 409 exceeds_requisition_approval; a lower quantity at the approved price is saved
    public async Task CSE11_GivenUnitPriceAboveEstimate_WhenPoEdited_Then409()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 5m, upTo: "draft");
        var rv = (int?)(await PoViewAsync(x.Admin, chain.Po))["rowVersion"] ?? 1;

        await RefusedAsync(await PutPoLineAsync(x.Admin, chain.Po, chain.PoLine, 5m, 10m, rv), 409, "exceeds_requisition_approval", "unit price above the estimate");
        Assert.Equal(5m, Dec(await RowAsync(fx, x.Org, "purchase_order_line", chain.PoLine), "unit_price_usd"));

        await OkAsync(await PutPoLineAsync(x.Admin, chain.Po, chain.PoLine, 8m, 5m, rv), "8 at the approved 5.00");
        Assert.Equal(8m, Dec(await RowAsync(fx, x.Org, "purchase_order_line", chain.PoLine), "quantity_ordered"));
    }

    // ------------------------------------------------------------------------------------------- K250: CSE-R5-12

    [Fact] // CSE-R5-12 / K250: a purchasing.view-only user reads purchase orders and requisitions without prices or totals; a holder of purchasing.order sees them
    public async Task CSE12_GivenViewOnlyUser_WhenReadingOrderAndRequisition_ThenNoPrices()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 5m, upTo: "approved");
        var viewer = await x.RoleUserAsync(fx, "g4viewer", "purchasing.view");

        var theirs = await PoViewAsync(viewer.Client, chain.Po);
        foreach (var key in new[] { "unitPriceUsd", "amountUsd", "totalUsd", "approvedTotalUsd" }) Assert.DoesNotContain(key, AllKeys(theirs));
        var req = await ReqViewAsync(viewer.Client, chain.Req);
        foreach (var key in new[] { "estimatedUnitPriceUsd", "lineTotalUsd", "totalUsd", "amountUsd" }) Assert.DoesNotContain(key, AllKeys(req));

        var mine = await PoViewAsync(x.Admin, chain.Po);
        Assert.Equal(50m, Dec(mine, "totalUsd"));
        Assert.Contains("unitPriceUsd", AllKeys(mine));
    }

    // ------------------------------------------------------------------------------------------- receiving: CSE-R5-10, 27, 28, 29

    [Fact] // CSE-R5-10: a price-held line is not accepted beyond what is still open (409 held_exceeds_open_quantity) once a later receipt filled the line; within the open it is accepted
    public async Task CSE10_GivenOpenFilledLater_WhenPriceHeldApproved_Then409HeldExceedsOpen()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 5m);
        var receiver = await ReceiverAsync(fx, x);
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 10m, chain.Main, 5.25m)), "10 at another price: held");
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 10m, chain.Main, 5m)), "10 at the order price: accepted");
        var held = (await ReceiptLinesAsync(fx, x.Org, chain.Po)).First(l => S(l, "state") == "held");

        await RefusedAsync(await ApproveHeldAsync(x.Admin2, Id(held)), 409, "held_exceeds_open_quantity", "approving the price-held 10 on a filled line");
        Assert.Equal(10m, Dec(await RowAsync(fx, x.Org, "purchase_order_line", chain.PoLine), "received_qty"));

        var other = await PoChainAsync(fx, x, 10m, 5m);
        await OkAsync(await PoReceiveAsync(receiver.Client, other.Po, null, RcvLine(other.PoLine, 10m, other.Main, 5.25m)), "held on a fresh line");
        var held2 = (await ReceiptLinesAsync(fx, x.Org, other.Po)).First(l => S(l, "state") == "held");
        await OkAsync(await ApproveHeldAsync(x.Admin2, Id(held2)), "within the open quantity");
        Assert.Equal(10m, Dec(await RowAsync(fx, x.Org, "purchase_order_line", other.PoLine), "received_qty"));
    }

    [Fact] // CSE-R5-27: the requisition's requester cannot decide a held line of its goods (409 requester_cannot_decide); another approver can
    public async Task CSE27_GivenRequester_WhenDecidingHeldLine_Then409RequesterCannotDecide()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 10m, 5m);
        var receiver = await ReceiverAsync(fx, x);
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 12m, chain.Main)), "12 of 10: 2 held");
        var held = (await ReceiptLinesAsync(fx, x.Org, chain.Po)).First(l => S(l, "state") == "held");

        await RefusedAsync(await ApproveHeldAsync(x.Admin, Id(held)), 409, "requester_cannot_decide", "the requester approves the excess");
        await RefusedAsync(await DeclineHeldAsync(x.Admin, Id(held)), 409, "requester_cannot_decide", "the requester declines the excess");
        await OkAsync(await DeclineHeldAsync(x.Admin2, Id(held)), "another approver declines");
    }

    [Fact] // CSE-R5-28: an operation id already used for a receipt of one order does not answer that receipt on another order; nothing is received on the second order
    public async Task CSE28_GivenKeyOfAnotherOrder_WhenReceiving_ThenRefusedAndNothingPosted()
    {
        var x = await XAsync();
        var first = await PoChainAsync(fx, x, 5m, 5m);
        var second = await PoChainAsync(fx, x, 5m, 5m);
        var receiver = await ReceiverAsync(fx, x);
        var op = Guid.NewGuid().ToString();
        await OkAsync(await PoReceiveAsync(receiver.Client, first.Po, op, RcvLine(first.PoLine, 2m, first.Main)), "receive on the first order");

        var reused = await PoReceiveAsync(receiver.Client, second.Po, op, RcvLine(second.PoLine, 2m, second.Main));
        Assert.True((int)reused.StatusCode is 409 or 422, $"the same key on another order: {(int)reused.StatusCode}");
        Assert.Equal(0L, await ReceiptCountAsync(fx, x.Org, second.Po));

        var retry = await PoReceiveAsync(receiver.Client, first.Po, op, RcvLine(first.PoLine, 2m, first.Main));
        Assert.True(retry.IsSuccessStatusCode, $"the retry of the first receipt: {(int)retry.StatusCode}");
        Assert.Equal(1L, await ReceiptCountAsync(fx, x.Org, first.Po));
    }

    [Fact] // CSE-R5-29 (ruled by the R3 race contract, INV-24 RL2): goods arriving on a fully received order are recorded but every line is HELD as over_receipt; nothing posts until another person decides
    public async Task CSE29_GivenReceivedOrder_WhenReceivingMore_ThenRecordedAllHeldNothingPosted()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 5m, 5m);
        var receiver = await ReceiverAsync(fx, x);
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 5m, chain.Main)), "all 5");
        Assert.Equal("received", await PoStateAsync(fx, x.Org, chain.Po));

        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 1m, chain.Main)), "one more on a received order");
        var lines = await ReceiptLinesAsync(fx, x.Org, chain.Po);
        var extra = lines.Last();
        Assert.Equal("held|over_receipt", S(extra, "state") + "|" + S(extra, "hold_reason"));
        Assert.Null(S(extra, "ledger_transaction_id"));
        Assert.Equal(5m, Dec(await RowAsync(fx, x.Org, "purchase_order_line", chain.PoLine), "received_qty"));
    }

    // ------------------------------------------------------------------------------------------- vendors: CSE-R5-30, CSE-R5-31

    [Fact] // CSE-R5-30: a vendor PUT that omits the tax id keeps it; a one-site edit holder does not see the tax id of an organization-wide vendor
    public async Task CSE30_GivenPutWithoutTaxId_WhenSaved_ThenTaxIdKeptAndHiddenFromOneSiteEditor()
    {
        var x = await XAsync();
        var name = VendorName();
        var v = Id(await OkAsync(await CreateVendorAsync(x.Admin, name, taxId: "77-1234567"), "create vendor"));
        var rv = (int?)(await VendorViewAsync(x.Admin, v))["rowVersion"];

        await OkAsync(await OpPutAsync(x.Admin, $"{Vendors}/{v}", D(("name", name), ("paymentTerms", "Net 60"), ("notes", null), ("rowVersion", rv))), "edit terms without the tax id");
        var row = await RowAsync(fx, x.Org, "vendor", v);
        Assert.Equal("77-1234567", S(row, "tax_id"));
        Assert.Equal("Net 60", S(row, "payment_terms"));

        var oneSite = await x.StoreroomAAsync(fx);
        Assert.DoesNotContain("taxId", AllKeys(await VendorViewAsync(oneSite.Client, v)));
    }

    [Fact] // CSE-R5-31: the free-text send reference stays on the send record and never reaches an audit payload
    public async Task CSE31_GivenReferenceWithPhone_WhenSendRecorded_ThenNotInAudit()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 2m, 5m, upTo: "approved");
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await SendPoAsync(x.Admin, chain.Po, "handed_over", "Phoned Dana on 555-0142"), "record send");
        Assert.DoesNotContain("555-0142", await PurchasingAuditTextSinceAsync(fx, x.Org, seq), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.purchase_order_send_record WHERE purchase_order_id = @p AND reference LIKE '%555-0142%'",
            ("p", chain.Po)));
    }

    // ------------------------------------------------------------------------------------------- vendor import: CSE-R5-17, 18, 45

    [Fact] // CSE-R5-17: an update row whose tax id cell is the error-file mask "(hidden)" keeps the stored tax id; the other cells apply
    public async Task CSE17_GivenMaskedTaxId_WhenUpdateImported_ThenTaxIdKept()
    {
        var x = await XAsync();
        var name = VendorName("Masked Tax Supplies");
        var v = Id(await OkAsync(await CreateVendorAsync(x.Admin, name, taxId: "55-7654321"), "create vendor"));
        var csv = await TemplateCsvAsync(x.Admin, "vendors", Cells(("vendor_name", name), ("status", "active"), ("payment_terms", "Net 90"), ("tax_id", "(hidden)")));

        var batch = R5Imports.Id(await R5Imports.StageAsync(x.Admin, "vendors", csv, "vendors-errors.csv"));
        await R5Imports.DryRunAsync(x.Admin, batch, "update");
        await R5Imports.CommitAsync(x.Admin, batch, "update");

        var row = await RowAsync(fx, x.Org, "vendor", v);
        Assert.Equal("55-7654321", S(row, "tax_id"));
        Assert.Equal("Net 90", S(row, "payment_terms"));
    }

    [Fact] // CSE-R5-18: a create+import user without purchasing.edit cannot create a vendor with contacts, part links or prices (row error, nothing stored); with edit the row imports
    public async Task CSE18_GivenNoEdit_WhenNewVendorWithContactImported_ThenRowRefused()
    {
        var x = await XAsync();
        var importer = await x.RoleUserAsync(fx, "g4importer", "purchasing.view", "purchasing.create", "purchasing.import", "imports.view", "imports.create");
        var name = VendorName("Contact Carrying Supplies");
        var csv = await TemplateCsvAsync(x.Admin, "vendors", Cells(("vendor_name", name), ("status", "active"), ("contact_name", "Lee Orders (synthetic)")));

        var batch = R5Imports.Id(await R5Imports.StageAsync(importer.Client, "vendors", csv, "vendors.csv"));
        await R5Imports.DryRunAsync(importer.Client, batch);
        Assert.Single(await R5Imports.RowsAsync(importer.Client, batch, "error")); // the row is refused at the dry run (before the fix it was "created")
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.vendor WHERE name = @n", ("n", name)));

        await ImportOkAsync(x.Admin, "vendors", csv);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.vendor_contact c JOIN app.vendor v ON v.org_id = c.org_id AND v.id = c.vendor_id WHERE v.name = @n",
            ("n", name)));
    }

    [Fact] // CSE-R5-45: undoing a vendor import that took the preferred flag of a part gives the flag back to the vendor it displaced
    public async Task CSE45_GivenImportTookPreferred_WhenUndone_ThenPreferredRestored()
    {
        var x = await XAsync();
        var number = "G4-PREF-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var part = await PartAsync(x, number: number);
        var original = await VendorAsync(x);
        var originalLink = await PreferredLinkAsync(fx, x, original, part);
        var name = VendorName("Preferred Taker Supplies");
        var csv = await TemplateCsvAsync(x.Admin, "vendors", Cells(("vendor_name", name), ("status", "active"), ("part_number", number), ("preferred", "yes")));

        var (batch, _) = await ImportOkAsync(x.Admin, "vendors", csv);
        Assert.Equal("false", S(await RowAsync(fx, x.Org, "part_vendor", originalLink), "preferred"));

        Assert.True((await UndoImportAsync(x.Admin, batch)).IsSuccessStatusCode, "undo of the import");
        Assert.Equal("true", S(await RowAsync(fx, x.Org, "part_vendor", originalLink), "preferred"));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.part_vendor WHERE part_id = @p AND preferred AND active", ("p", part)));
    }
}
