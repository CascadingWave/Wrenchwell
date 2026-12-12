using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16R2;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R2, INV-25 (spec 4.1, 5; RC1, RC5, RC7): record a vendor invoice against a purchase order: the lines form (goods, freight, tax and other
/// lines, totals computed on the server from the lines; a client total is ignored), the amount-only form (one goods line "Invoice total" and a
/// "Tax" line when tax is above zero), the validation list (422 with the field named, nothing stored), the future-date check against the PO
/// site's business date pinned at 2027-03-15 (Q4), a line of another order refused 422 invoice_line_not_on_order, draft and cancelled orders
/// 409 invoice_po_state, a closed order accepted (RC1), the operation id required. Red until the round exists.
/// </summary>
public sealed class Run16RoundR2RecordInvoiceTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r16-r2-record");

    [Fact] // INV-25-AC1: lines form on a received PO: goods 96.00 + 24.00 (line 1 linked to the PO line, qty 8), freight 15.00, tax 9.60 -> goods 120.00, other 15.00, tax 9.60, total 144.60; lines numbered 1..4; vendor = PO vendor; recorded by the caller
    public async Task INV25_AC1_GivenReceivedPo_WhenLinesRecorded_ThenServerTotalsAndView()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var number = Number();
        var body = LinesBody(number, [
            Line("goods", 96.00m, "Bearing 6204 x 8", chain.PoLine, 8m), Line("goods", 24.00m, "Bearing 6204 x 2"), Line("freight", 15.00m, "Freight"), Line("tax", 9.60m, "Sales tax"),
        ], receivedOn: "2026-11-21", dueDate: "2026-12-20", note: "Paper invoice in the vendor folder (QA)");

        var v = await RecordOkAsync(x.Admin, chain.Po, body);

        Assert.Equal(number, (string?)v["invoiceNumber"]);
        Assert.Equal("recorded", (string?)v["state"]);
        Assert.Equal([120.00m, 15.00m, 9.60m, 144.60m], new[] { Money(v, "goodsTotalUsd"), Money(v, "otherTotalUsd"), Money(v, "taxTotalUsd"), Money(v, "totalUsd") });
        Assert.Equal(chain.Po.ToString(), (string?)v["purchaseOrderId"]);
        Assert.Equal(await PoNumberAsync(fx, x.Org, chain.Po), (string?)v["purchaseOrderNumber"]);
        Assert.Equal(chain.Vendor.ToString(), (string?)v["vendorId"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)v["vendorName"]));
        Assert.Equal(["2026-11-20", "2026-11-21", "2026-12-20"], new[] { (string?)v["invoiceDate"], (string?)v["receivedOn"], (string?)v["dueDate"] });
        Assert.Equal(x.O.Org.AdminId.ToString(), (string?)v["recordedBy"]);
        Assert.NotNull((string?)v["recordedAt"]);
        Assert.False((bool?)v["hasDocument"] ?? true);
        var lines = Items(v["lines"]);
        Assert.Equal([1, 2, 3, 4], lines.Select(l => (int?)l["lineNo"] ?? 0).ToArray());
        Assert.Equal(["goods", "goods", "freight", "tax"], lines.Select(l => (string?)l["kind"]).ToArray());
        Assert.Equal(chain.PoLine.ToString(), (string?)lines[0]["purchaseOrderLineId"]);

        var inv = Id(v);
        Assert.Equal("recorded|120.00|15.00|9.60|144.60|false|null|null|1", await InvoiceRowAsync(fx, x.Org, inv));
        Assert.Equal([
            $"1|goods|Bearing 6204 x 8|96.00|{chain.PoLine}|8.0000", "2|goods|Bearing 6204 x 2|24.00|null|null", "3|freight|Freight|15.00|null|null", "4|tax|Sales tax|9.60|null|null",
        ], await LinesAsync(fx, x.Org, inv));
        Assert.Equal(chain.Vendor, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT vendor_id FROM app.vendor_invoice WHERE id = @i", ("i", inv))));
        Assert.Equal(x.O.Org.AdminId, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT created_by FROM app.vendor_invoice WHERE id = @i", ("i", inv))));
        // the read routes answer the same invoice
        Assert.Equal(number, (string?)(await InvoiceViewAsync(x.Admin, chain.Po, inv))["invoiceNumber"]);
        Assert.Contains(await OrderInvoicesAsync(x.Admin, chain.Po), r => Id(r) == inv);
    }

    [Fact] // INV-25-AC1 / RC5: the amount-only form 120.00 + tax 9.60 -> one goods line "Invoice total" 120.00 and one tax line "Tax" 9.60, total 129.60; without tax (or tax 0) one line only
    public async Task INV25_AC1_GivenAmountOnlyForm_WhenRecorded_ThenGoodsLineAndTaxLine()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);

        var v = await RecordOkAsync(x.Admin, chain.Po, AmountBody(Number(), 120.00m, 9.60m));
        Assert.Equal(129.60m, Money(v, "totalUsd"));
        Assert.Equal(["1|goods|Invoice total|120.00|null|null", "2|tax|Tax|9.60|null|null"], await LinesAsync(fx, x.Org, Id(v)));

        var noTax = await RecordOkAsync(x.Admin, chain.Po, AmountBody(Number(), 50.00m));
        Assert.Equal(["1|goods|Invoice total|50.00|null|null"], await LinesAsync(fx, x.Org, Id(noTax)));
        var zeroTax = await RecordOkAsync(x.Admin, chain.Po, AmountBody(Number(), 50.00m, 0.00m));
        Assert.Equal(["1|goods|Invoice total|50.00|null|null"], await LinesAsync(fx, x.Org, Id(zeroTax)));
        Assert.Equal(0m, Money(zeroTax, "taxTotalUsd"));
    }

    [Fact] // spec 4.1 rule 4 / Q6: a client total in the body is ignored; the stored total is the sum of the lines
    public async Task INV25_GivenClientTotal_WhenRecorded_ThenServerTotalStored()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var body = GoodsBody(Number(), 100.00m);
        body["totalUsd"] = 999.99m;
        body["goodsTotalUsd"] = 999.99m;
        var v = await RecordOkAsync(x.Admin, chain.Po, body);
        Assert.Equal(100.00m, Money(v, "totalUsd"));
        Assert.StartsWith("recorded|100.00|0.00|0.00|100.00|", await InvoiceRowAsync(fx, x.Org, Id(v)));
    }

    public static TheoryData<string, string?> Refusals() => new()
    {
        { "blank number", "invoiceNumber" },
        { "number of 61", "invoiceNumber" },
        { "no invoice date", "invoiceDate" },
        { "invoice date 1999-12-31", "invoiceDate" },
        { "received before invoice date", "receivedOn" },
        { "due before invoice date", "dueDate" },
        { "three decimals", null },
        { "negative amount", null },
        { "amount above 999,999,999.99", null },
        { "only a tax line", null },
        { "total zero", null },
        { "no lines", null },
        { "51 lines", null },
        { "unknown kind", null },
        { "blank description", null },
        { "neither form", null },
        { "amount-only three decimals", null },
        { "amount-only negative tax", null },
    };

    private static Dictionary<string, object?> RefusalBody(string what) => what switch
    {
        "blank number" => GoodsBody("   ", 10m),
        "number of 61" => GoodsBody(new string('N', 61), 10m),
        "no invoice date" => GoodsBody(Number(), 10m, invoiceDate: null),
        "invoice date 1999-12-31" => GoodsBody(Number(), 10m, invoiceDate: "1999-12-31"),
        "received before invoice date" => LinesBody(Number(), [Line("goods", 10m)], receivedOn: "2026-11-19"),
        "due before invoice date" => LinesBody(Number(), [Line("goods", 10m)], dueDate: "2026-11-19"),
        "three decimals" => LinesBody(Number(), [Line("goods", 10.005m)]),
        "negative amount" => LinesBody(Number(), [Line("goods", 20m), Line("other", -5m, "Discount")]),
        "amount above 999,999,999.99" => LinesBody(Number(), [Line("goods", 1_000_000_000.00m)]),
        "only a tax line" => LinesBody(Number(), [Line("tax", 9.60m, "Sales tax")]),
        "total zero" => LinesBody(Number(), [Line("goods", 0.00m)]),
        "no lines" => LinesBody(Number(), []),
        "51 lines" => LinesBody(Number(), Enumerable.Range(1, 51).Select(i => Line("goods", 1.00m, $"Item {i}"))),
        "unknown kind" => LinesBody(Number(), [Line("discount", 5m)]),
        "blank description" => LinesBody(Number(), [Line("goods", 5m, "   ")]),
        "neither form" => new Dictionary<string, object?> { ["invoiceNumber"] = Number(), ["invoiceDate"] = FixedDay },
        "amount-only three decimals" => AmountBody(Number(), 120.001m),
        "amount-only negative tax" => AmountBody(Number(), 120.00m, -1.00m),
        _ => throw new ArgumentOutOfRangeException(nameof(what)),
    };

    [Theory] // INV-25-AC2 / spec 4.1 rule 3: each invalid body is 422 (the header field named in errors where it is a header field) and nothing is stored (no invoice, no line)
    [MemberData(nameof(Refusals))]
    public async Task INV25_AC2_GivenInvalidBody_WhenRecorded_Then422AndNothingStored(string what, string? field)
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var res = await RecordAsync(x.Admin, chain.Po, RefusalBody(what));
        var body = await StatusAsync(res, HttpStatusCode.UnprocessableEntity, what);
        if (field is not null) Assert.True(body["errors"]?[field] is not null, $"{what}: a field error on {field}: {body.ToJsonString()}");
        Assert.Equal(0L, await InvoiceCountAsync(fx, x.Org, chain.Po));
        Assert.Equal(0L, await LineCountAsync(fx, x.Org, chain.Po));
    }

    [Fact] // spec 4.1: sending both the lines and the amount-only form is 422 invoice_form_ambiguous; nothing stored
    public async Task INV25_AC2_GivenBothForms_WhenRecorded_Then422Ambiguous()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var body = GoodsBody(Number(), 120.00m);
        body["amountUsd"] = 120.00m;
        await RefusedAsync(await RecordAsync(x.Admin, chain.Po, body), 422, "invoice_form_ambiguous", "both forms");
        Assert.Equal(0L, await InvoiceCountAsync(fx, x.Org, chain.Po));
    }

    [Fact] // INV-25-AC2 / spec 4.1 rule 3: a line naming a PO line of ANOTHER order is 422 invoice_line_not_on_order; nothing stored; the own PO line is accepted
    public async Task INV25_AC2_GivenLineOfAnotherOrder_WhenRecorded_Then422NotOnOrder()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var other = await PoChainAsync(fx, x, 3m, 4.00m, vendor: chain.Vendor);

        await RefusedAsync(await RecordAsync(x.Admin, chain.Po, LinesBody(Number(), [Line("goods", 12.00m, poLine: other.PoLine, quantity: 3m)])), 422,
            "invoice_line_not_on_order", "a line of another order");
        Assert.Equal(0L, await InvoiceCountAsync(fx, x.Org, chain.Po));
        await RecordOkAsync(x.Admin, chain.Po, LinesBody(Number(), [Line("goods", 12.00m, poLine: chain.PoLine, quantity: 1m)]));
    }

    [Fact] // INV-25-AC2 / spec 4.1 rule 3 / Q4: with the PO site's business date pinned at 2027-03-15, an invoice dated 2027-03-16 is 422 naming invoiceDate (nothing stored) and one dated 2027-03-15 is accepted
    public async Task INV25_AC2_GivenPinnedSiteDate_WhenFutureInvoiceDate_Then422AndTodayAccepted()
    {
        var x = await CtxAsync(fx, "r16-r2-pinned");
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var pinned = await PinnedAdminAsync(fx, x, new DateTimeOffset(2027, 3, 15, 18, 0, 0, TimeSpan.Zero));
        Run9.R9Clk.Now = new DateTimeOffset(2027, 3, 15, 18, 0, 0, TimeSpan.Zero); // 13:00 in Chicago (CDT): the site date is 2027-03-15

        var future = await StatusAsync(await RecordAsync(pinned, chain.Po, GoodsBody(Number(), 120.00m, invoiceDate: "2027-03-16")), HttpStatusCode.UnprocessableEntity, "dated tomorrow");
        Assert.True(future["errors"]?["invoiceDate"] is not null, $"invoiceDate named: {future.ToJsonString()}");
        Assert.Equal(0L, await InvoiceCountAsync(fx, x.Org, chain.Po));

        var today = await RecordOkAsync(pinned, chain.Po, GoodsBody(Number(), 120.00m, invoiceDate: "2027-03-15"));
        Assert.Equal("2027-03-15", (string?)today["invoiceDate"]);
    }

    [Fact] // INV-25-AC2 / spec 4.1 rule 2: a draft PO and a cancelled PO answer 409 invoice_po_state and store nothing
    public async Task INV25_AC2_GivenDraftOrCancelledPo_WhenRecorded_Then409PoState()
    {
        var x = await XAsync();
        var draft = await PoChainAsync(fx, x, 2m, 5.00m, upTo: "draft");
        await RefusedAsync(await RecordAsync(x.Admin, draft.Po, GoodsBody(Number(), 10.00m)), 409, "invoice_po_state", "draft PO");
        Assert.Equal(0L, await InvoiceCountAsync(fx, x.Org, draft.Po));

        var cancelled = await PoChainAsync(fx, x, 2m, 5.00m);
        await OkAsync(await CancelPoAsync(x.Admin, cancelled.Po), "cancel PO");
        Assert.Equal("cancelled", await PoStateAsync(fx, x.Org, cancelled.Po));
        await RefusedAsync(await RecordAsync(x.Admin, cancelled.Po, GoodsBody(Number(), 10.00m)), 409, "invoice_po_state", "cancelled PO");
        Assert.Equal(0L, await InvoiceCountAsync(fx, x.Org, cancelled.Po));
    }

    [Fact] // RC1 / spec 4.1 rule 2: approved, partially received, received and closed orders all accept an invoice (a late invoice on a closed order changes no cost); the PO state is unchanged
    public async Task INV25_RC1_GivenApprovedPartialReceivedAndClosedPo_WhenRecorded_ThenAccepted()
    {
        var x = await XAsync();
        var approved = await PoChainAsync(fx, x, 2m, 5.00m, upTo: "approved");
        await RecordOkAsync(x.Admin, approved.Po, GoodsBody(Number(), 10.00m));
        Assert.Equal("approved", await PoStateAsync(fx, x.Org, approved.Po));

        var partial = await ReceivedPoAsync(fx, x, 10m, 5.00m, 4m);
        Assert.Equal("partially_received", await PoStateAsync(fx, x.Org, partial.Po));
        await RecordOkAsync(x.Admin, partial.Po, GoodsBody(Number(), 20.00m));
        Assert.Equal("partially_received", await PoStateAsync(fx, x.Org, partial.Po));

        var closed = await ReceivedPoAsync(fx, x, 2m, 5.00m, 2m);
        Assert.Equal("received", await PoStateAsync(fx, x.Org, closed.Po));
        await RecordOkAsync(x.Admin, closed.Po, GoodsBody(Number(), 10.00m));
        await OkAsync(await ClosePoAsync(x.Admin, closed.Po), "close PO");
        Assert.Equal("closed", await PoStateAsync(fx, x.Org, closed.Po));
        await RecordOkAsync(x.Admin, closed.Po, GoodsBody(Number(), 1.50m)); // a late invoice on the closed order (RC1)
        Assert.Equal("closed", await PoStateAsync(fx, x.Org, closed.Po));
        Assert.Equal(2L, await InvoiceCountAsync(fx, x.Org, closed.Po));
    }

    [Fact] // spec 5 / P2: the record route requires an operation id (400 operation_id_required, nothing stored); a missing order is 404
    public async Task INV25_GivenNoOperationIdOrMissingPo_WhenRecorded_ThenRefused()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 2m, 5.00m, 2m);
        var res = await OpPostAsync(x.Admin, Invoices(chain.Po), GoodsBody(Number(), 10.00m), noOp: true);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(0L, await InvoiceCountAsync(fx, x.Org, chain.Po));
        Assert.Equal(HttpStatusCode.NotFound, (await RecordAsync(x.Admin, Guid.CreateVersion7(), GoodsBody(Number(), 10.00m))).StatusCode);
    }

    [Fact] // spec 4.1 rule 3 boundaries: a number of exactly 60 characters (after trim), amounts of 0.01 and 999,999,999.99, and 50 lines are accepted; the stored number is trimmed
    public async Task INV25_GivenBoundaryValues_WhenRecorded_ThenAccepted()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 2m, 5.00m, 2m);
        var sixty = "B" + Guid.NewGuid().ToString("N").ToUpperInvariant() + new string('9', 27);
        Assert.Equal(60, sixty.Length);
        var v = await RecordOkAsync(x.Admin, chain.Po, GoodsBody("  " + sixty + " ", 0.01m));
        Assert.Equal(sixty, (string?)v["invoiceNumber"]);
        Assert.Equal(0.01m, Money(v, "totalUsd"));
        Assert.Equal(999_999_999.99m, Money(await RecordOkAsync(x.Admin, chain.Po, GoodsBody(Number(), 999_999_999.99m)), "totalUsd"));
        var fifty = await RecordOkAsync(x.Admin, chain.Po, LinesBody(Number(), Enumerable.Range(1, 50).Select(i => Line("goods", 1.00m, $"Item {i}"))));
        Assert.Equal(50, Items(fifty["lines"]).Length);
        Assert.Equal(50.00m, Money(fifty, "totalUsd"));
    }
}
