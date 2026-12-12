using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R2 QA helpers (INV-25, 25a, 25b, 25c: light vendor invoices recorded against a purchase order; Functional Spec R2 sections 3 to 9).
/// Written BEFORE the round exists (red first): every new route is HTTP with dictionaries in and JsonNode out, the new tables
/// (app.vendor_invoice M289, app.vendor_invoice_line M290) are SQL text, so the project compiles before the service lands. Synthetic data only.
/// Contract (the Developer's PurchasingViews.cs of 2026-12-04, as on disk when these tests were written):
/// V1. POST /purchasing/orders/{id}/invoices body {invoiceNumber, invoiceDate, receivedOn, dueDate, note, lines[{kind, description, amountUsd,
///     purchaseOrderLineId, quantity}] | amountUsd + taxUsd} -> 201 VendorInvoiceView; a replay (same operation id, PO and person) 200 the first.
/// V2. VendorInvoiceView (camelCase): id, purchaseOrderId, purchaseOrderNumber, vendorId, vendorName, invoiceNumber, invoiceDate, receivedOn, dueDate,
///     goodsTotalUsd, otherTotalUsd, taxTotalUsd, totalUsd, note, state (recorded|voided), hasDocument, documentName, recordedAt, recordedBy,
///     recordedByName, voidedAt, voidedBy, voidedByName, voidReason, lines[{id, lineNo, kind, description, purchaseOrderLineId, quantity, amountUsd}],
///     summary (InvoiceSummaryView), rowVersion.
/// V3. PurchaseOrderView.invoiceSummary {status none|recorded|differs, count, goodsInvoicedUsd, otherInvoicedUsd, taxInvoicedUsd, totalInvoicedUsd,
///     receivedValueUsd, differenceUsd, differencePct} omitted (null) without order prices; PurchaseOrderListRow.invoiceStatus likewise.
/// V4. GET /purchasing/invoices -> InvoicePage {items[InvoiceListRow], page, pageSize, total}; pageSize default 50, cap 100 (F1810).
/// QA assumptions (each lives here once; the Developer honours them or raises them at Gate 4):
/// Q1. Attach (POST .../invoices/{invoiceId}/document, form field "file") answers 2xx with the invoice view (hasDocument true); its status is
///     not asserted beyond 2xx.
/// Q2. Void (POST .../invoices/{invoiceId}/void {reason}) answers 200 with the voided invoice view; a replay of the same operation id 200 the same.
/// Q3. The PO view gains "record_invoice" in allowedActions when the caller may record (purchasing.order at the site, PO state approved..closed),
///     and blockedReasons["record_invoice"] (the plain reason) when the state blocks it (draft, cancelled); the frontend shows that reason.
/// Q4. The business date checked by "invoiceDate not after today" is the PO site's date of the injected IClock (PurchasingLookups.TodayAtSiteAsync),
///     pinned in the test through the R9Clk mutable-clock host at 2027-03-15 (America/Chicago sites).
/// Q5. The audit store keeps payload keys in snake_case (F1831); payload assertions read values, not key spellings.
/// Q6. A client "totalUsd" in the body is ignored (System.Text.Json drops unknown members): 201 with the server's total.
/// Dates are fixed calendar dates (FixedDay, before the real business date for every run from 2026-12-04) or the pinned clock (Q4).
/// </summary>
public static class R16R2
{
    public const string V1 = "/api/v1"; // the namespace Wrenchwell.Tests.Integration.Api hides Inv.Api inside this namespace
    public const string AllInvoices = V1 + "/purchasing/invoices";

    public const string Recorded = "purchasing.invoice.recorded";
    public const string DocumentAttached = "purchasing.invoice.document_attached";
    public const string Voided = "purchasing.invoice.voided";
    public const string EntityType = "vendor_invoice";

    /// <summary>The fixed invoice date of the non-pinned tests (a calendar date before every run's business date).</summary>
    public const string FixedDay = "2026-11-20";

    public static string Order(Guid po) => $"{V1}/purchasing/orders/{po}";

    public static string Invoices(Guid po) => $"{Order(po)}/invoices";

    public static string Invoice(Guid po, Guid inv) => $"{Invoices(po)}/{inv}";

    public static string Document(Guid po, Guid inv) => $"{Invoice(po, inv)}/document";

    public static string Content(Guid po, Guid inv) => $"{Document(po, inv)}/content";

    public static string VoidPath(Guid po, Guid inv) => $"{Invoice(po, inv)}/void";

    public static string Number(string prefix = "NS") => $"{prefix}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";

    // ------------------------------------------------------------------------------------------- bodies (V1)

    public static Dictionary<string, object?> Line(string kind, decimal amountUsd, string description = "Deep groove ball bearing 6204 (synthetic)", Guid? poLine = null,
        decimal? quantity = null) => new()
    {
        ["kind"] = kind, ["description"] = description, ["amountUsd"] = amountUsd, ["purchaseOrderLineId"] = poLine, ["quantity"] = quantity,
    };

    public static Dictionary<string, object?> LinesBody(string number, IEnumerable<Dictionary<string, object?>> lines, string? invoiceDate = FixedDay, string? receivedOn = null,
        string? dueDate = null, string? note = null) => new()
    {
        ["invoiceNumber"] = number, ["invoiceDate"] = invoiceDate, ["receivedOn"] = receivedOn, ["dueDate"] = dueDate, ["note"] = note, ["lines"] = lines.ToList(),
    };

    public static Dictionary<string, object?> AmountBody(string number, decimal amountUsd, decimal? taxUsd = null, string? invoiceDate = FixedDay, string? dueDate = null) => new()
    {
        ["invoiceNumber"] = number, ["invoiceDate"] = invoiceDate, ["receivedOn"] = null, ["dueDate"] = dueDate, ["note"] = null, ["amountUsd"] = amountUsd, ["taxUsd"] = taxUsd,
    };

    /// <summary>One goods line of <paramref name="goods"/> (the common case).</summary>
    public static Dictionary<string, object?> GoodsBody(string number, decimal goods, string? invoiceDate = FixedDay) => LinesBody(number, [Line("goods", goods)], invoiceDate);

    // ------------------------------------------------------------------------------------------- routes

    public static Task<HttpResponseMessage> RecordAsync(ApiClient c, Guid po, Dictionary<string, object?> body, string? op = null) => OpPostAsync(c, Invoices(po), body, op);

    public static async Task<JsonObject> RecordOkAsync(ApiClient c, Guid po, Dictionary<string, object?> body, string? op = null) =>
        await StatusAsync(await RecordAsync(c, po, body, op), HttpStatusCode.Created, $"record invoice {body["invoiceNumber"]}");

    public static async Task<Guid> RecordIdAsync(ApiClient c, Guid po, string number, decimal goods) => Id(await RecordOkAsync(c, po, GoodsBody(number, goods)));

    public static Task<HttpResponseMessage> VoidAsync(ApiClient c, Guid po, Guid inv, string? reason = "Vendor sent a corrected invoice (QA)", string? op = null) =>
        OpPostAsync(c, VoidPath(po, inv), new Dictionary<string, object?> { ["reason"] = reason }, op);

    public static async Task<JsonObject> VoidOkAsync(ApiClient c, Guid po, Guid inv, string reason = "Vendor sent a corrected invoice (QA)") =>
        await StatusAsync(await VoidAsync(c, po, inv, reason), HttpStatusCode.OK, "void invoice");

    public static Task<HttpResponseMessage> GetInvoiceAsync(ApiClient c, Guid po, Guid inv) => c.GetAsync(Invoice(po, inv));

    public static async Task<JsonObject> InvoiceViewAsync(ApiClient c, Guid po, Guid inv) => await StatusAsync(await GetInvoiceAsync(c, po, inv), HttpStatusCode.OK, "GET invoice");

    public static async Task<JsonObject[]> OrderInvoicesAsync(ApiClient c, Guid po) => await ListAsync(c, Invoices(po));

    /// <summary>A small synthetic PDF (or the given bytes) posted as the form field "file" with an operation id.</summary>
    public static async Task<HttpResponseMessage> AttachAsync(ApiClient c, Guid po, Guid inv, byte[]? content = null, string name = "invoice-ns.pdf",
        string contentType = "application/pdf", string? op = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content ?? Pdf("vendor invoice NS (synthetic)"));
        file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        form.Add(file, "file", name);
        using (ApiClient.FlowScope(ApiClient.Op(op ?? Guid.NewGuid().ToString(), OpHeader))) // FX13b-7: never the shared Headers
        {
            return await c.SendAsync(HttpMethod.Post, Document(po, inv), form);
        }
    }

    /// <summary>The PO view's invoice summary (null when the view carries none, V3).</summary>
    public static async Task<JsonObject?> SummaryAsync(ApiClient c, Guid po) => (await PoViewAsync(c, po))["invoiceSummary"] as JsonObject;

    public static async Task<JsonObject> SummaryOkAsync(ApiClient c, Guid po) =>
        await SummaryAsync(c, po) ?? throw new Xunit.Sdk.XunitException("the purchase order view carries an invoiceSummary for a price viewer (spec 4.3)");

    public static decimal Money(JsonObject o, string key) =>
        Num(o, key) ?? throw new Xunit.Sdk.XunitException($"{key} is a number in {o.ToJsonString()}");

    // ------------------------------------------------------------------------------------------- set-up

    /// <summary>A sent PO of <paramref name="qty"/> at <paramref name="price"/> (fresh part, storeroom and vendor unless given) and, when
    /// <paramref name="receive"/> is above zero, a receipt of that quantity at the order price by the receiver (the requester never receives).</summary>
    public static async Task<Chain> ReceivedPoAsync(TestDatabase fx, Ctx x, decimal qty, decimal price, decimal receive, Guid? vendor = null, string upTo = "sent")
    {
        var chain = await PoChainAsync(fx, x, qty, price, vendor: vendor, upTo: upTo);
        if (receive > 0m)
        {
            var receiver = await ReceiverAsync(fx, x);
            await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, receive, chain.Main)), $"receive {receive}");
        }

        return chain;
    }

    /// <summary>A user holding a custom role with exactly <paramref name="permissions"/> (all sites), or null when the role is refused by the
    /// role model (a combination it does not allow); the raw role response is returned for the caller to assert on.</summary>
    public static async Task<(U? User, HttpStatusCode RoleStatus)> TryRoleUserAsync(TestDatabase fx, Ctx x, string key, params string[] permissions)
    {
        var res = await x.Admin.PostAsync($"{V1}/roles",
            new { name = $"QA R16 {key} {Guid.NewGuid():N}"[..28], description = "R16 R2 QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null });
        if (!res.IsSuccessStatusCode) return (null, res.StatusCode);
        var role = await OkAsync(res, "create role");
        var email = $"{key}.{Guid.NewGuid():N}"[..20].ToLowerInvariant() + $"@{x.Code}.test";
        var name = $"{key} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserWithRoleAsync(x.Org, name, email, Id(role));
        return (new U(id, await fx.SessionAsync(x.Code, email), name, email), res.StatusCode);
    }

    /// <summary>An Administrator limited to <paramref name="site"/> (the out-of-site caller when the PO is elsewhere).</summary>
    public static Task<U> SiteAdminAsync(TestDatabase fx, Ctx x, Guid site, string key = "siteadmin") => x.UserAsync(fx, key, BaselineRoles.Administrator, site);

    /// <summary>Q4: an Administrator signed in on the R9Clk mutable-clock host with the clock pinned at <paramref name="at"/>; sessions kept.</summary>
    public static async Task<ApiClient> PinnedAdminAsync(TestDatabase fx, Ctx x, DateTimeOffset at)
    {
        Run9.R9Clk.Now = at;
        var email = $"pin.{Run9.R9Clk.Hex(8)}@{x.Code}.test";
        await fx.CreateUserAsync(x.Org, "Pat Pinned " + Run9.R9Clk.Hex(4), email, BaselineRoles.Administrator);
        var c = await Run9.R9Clk.SignInAsync(fx, x.Code, email);
        await Run9.R9Clk.KeepSessionsAsync(fx, x.Org);
        return c;
    }

    // ------------------------------------------------------------------------------------------- database reads (ww_app in the org's scope)

    public static Task<long> InvoiceCountAsync(TestDatabase fx, Guid org, Guid po) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.vendor_invoice WHERE purchase_order_id = @p", ("p", po));

    public static Task<long> LineCountAsync(TestDatabase fx, Guid org, Guid po) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.vendor_invoice_line l JOIN app.vendor_invoice i ON i.org_id = l.org_id AND i.id = l.vendor_invoice_id WHERE i.purchase_order_id = @p", ("p", po));

    /// <summary>"state|goods|other|tax|total|file set|voided_by|void_reason|row_version" of one invoice row ("null" for absent).</summary>
    public static Task<string> InvoiceRowAsync(TestDatabase fx, Guid org, Guid inv) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT state || '|' || goods_total_usd::text || '|' || other_total_usd::text || '|' || tax_total_usd::text || '|' || total_usd::text || '|'
                || (file_object_id IS NOT NULL)::text || '|' || coalesce(voided_by::text, 'null') || '|' || coalesce(void_reason, 'null') || '|' || row_version::text
            FROM app.vendor_invoice WHERE id = @i
            """, ("i", inv)));

    /// <summary>The lines of one invoice in line order: "line_no|kind|description|amount|po line or null|quantity or null".</summary>
    public static Task<List<string>> LinesAsync(TestDatabase fx, Guid org, Guid inv) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT line_no::text || '|' || kind || '|' || description || '|' || amount_usd::text || '|' || coalesce(purchase_order_line_id::text, 'null') || '|'
                || coalesce(quantity::text, 'null')
            FROM app.vendor_invoice_line WHERE vendor_invoice_id = @i ORDER BY line_no
            """, ("i", inv)));

    public static Task<Guid?> FileIdAsync(TestDatabase fx, Guid org, Guid inv) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid?>(c, "SELECT file_object_id FROM app.vendor_invoice WHERE id = @i", ("i", inv)));

    /// <summary>Every audit row of <paramref name="action"/> about the invoice: "entity_type|site_id|new_value|reason".</summary>
    public static Task<List<string>> AuditRowsAsync(TestDatabase fx, Guid org, string action, Guid inv) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT entity_type || '|' || coalesce(site_id::text, 'null') || '|' || coalesce(new_value::text, 'null') || '|' || coalesce(reason, 'null')
            FROM audit.audit_event WHERE action = @a AND entity_id = @e ORDER BY seq
            """, ("a", action), ("e", inv)));

    public static Task<Guid> PoSiteAsync(TestDatabase fx, Guid org, Guid po) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT site_id FROM app.purchase_order WHERE id = @p", ("p", po)));

    /// <summary>The receipt lines of the order of one kind and state (oldest first), as rows (Inv.ReceiptLinesAsync filtered).</summary>
    public static async Task<JsonObject[]> ReceiptLinesOfAsync(TestDatabase fx, Guid org, Guid po, string kind, string state) =>
        [.. (await ReceiptLinesAsync(fx, org, po)).Where(l => (string?)l["kind"] == kind && (string?)l["state"] == state)];
}
