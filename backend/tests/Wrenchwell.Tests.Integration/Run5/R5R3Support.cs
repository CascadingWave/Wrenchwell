using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R3a QA helpers (vendors, requisitions, purchase orders, receiving, direct purchase, reorder, stock-aware forecast, parts cost;
/// INV-18, 19, 20, 22, 23, 24, WOM-62, PMS-17-R5). Contract: Runs/Run5/work/dev_scratch/r3_design.md sections 0-4 (binding). The Purchasing
/// module did NOT exist when these tests were written: routes are JSON over HTTP (dictionaries in, JsonNode out), tables are SQL text, the
/// reorder job is found by reflection BY NAME, so the project compiles before the round exists (red). Assumptions where the contract names no
/// JSON field (each lives here once, on top of Q1-Q14 of R5Support / R5R2Support):
/// Q15. Every purchasing POST (and PUT) is sent with X-Client-Operation-Id (contract section 3: every state-changing POST requires it).
///      Views are camelCase with "id"; refusals carry the top-level "code" (Q6). Creates answer 2xx (200 or 201).
/// Q16. Vendor create {name, paymentTerms, taxId, notes}; contact POST {id}/contacts {name, role, email, phone, isPrimary, notes};
///      certificate POST {id}/certificates multipart (file + insurer, policyNumber, effectiveOn, expiresOn yyyy-MM-dd); the vendor view carries
///      "certificates" [{id, expiresOn, status current|expired|superseded}] and/or "insuranceStatus"; taxId is omitted without purchasing.edit.
/// Q17. Part link POST {id}/parts {partId, leadTimeDays, minOrderQty, orderMultiple, purchaseUnitId}; "Make preferred" POST
///      {id}/parts/{linkId}/preferred {}; price POST {id}/prices {partId, unitPriceUsd, effectiveOn}. Link ids are read from SQL (app.part_vendor).
/// Q18. Requisition create {kind, siteId, vendorId, workOrderId, requiredBy, justification, lines: [{partId, description, quantity, purchaseUnitId,
///      unitText, estimatedUnitPriceUsd, categoryId (null), storeroomId, neededBy}]}; the view carries id, number (REQ-), state (lower snake),
///      rowVersion, lines [{id, ...}] and decision {canDecide, reasonCode, requiredLevel, split {count, totalUsd, acknowledgeRequired}}.
///      Actions: submit {insuranceOverrideReason}, approve {splitAcknowledged, rowVersion, insuranceOverrideReason}, reject {reason},
///      change {reason, lines: [{lineId, quantity, remove}]}, resubmit {}, cancel {reason}, record-purchase {vendorId, vendorName, quantity,
///      unitPriceUsd, purchasedOn, reference}. A draft PUT {id} and the edit after approval (POST {id}/edit) send the RequisitionBody rebuilt
///      from the caller's view (lines carry lineId) with its rowVersion.
/// Q19. The PO expected date defaults from the requisition line's neededBy (the helper always sets it 20 days out), so a created PO can be
///      approved without a PUT. PO ids are read from SQL (app.purchase_order by requisition_id). PO actions: approve {insuranceOverrideReason},
///      send {method, reference}, revise {reason, lines: [{lineId, quantity}]}, close {note}, cancel {reason}; GET {id}/print (text/html),
///      GET {id}/csv (text/csv). A draft PUT {id} {expectedDate, notes, lines: [{lineId, quantity, unitPriceUsd, expectedDate}], rowVersion}.
/// Q20. Receipt POST /purchasing/orders/{id}/receipts {packingSlipRef, note, lines: [{poLineId, quantity, unitPriceUsd, binId, expiresOn}]}
///      answers 2xx with the receipt view {id, ...}; receipt lines are read from SQL (app.po_receipt_line); held-line approve / decline {reason},
///      return {quantity, reason} at /purchasing/receipt-lines/{id}/...
/// Q21. Reorder GET /inventory/reorder?storeroomId= lists every part x storeroom row with a stocking setting (triggered or not) in the
///      ReorderSuggestion shape (camelCase: partId, storeroomId, available, onOrder, openRequisition, min, max, reorderPoint, suggestedBase,
///      triggered, reasons []); the job class is InventoryReorderJobs (or InventoryReorderJob) in Wrenchwell.Hosting with
///      RunForOrganizationAsync(Guid[, bool force], CancellationToken), resolved from the test host's service provider (the Run 4 R3Pm way).
/// Q22. The stock-aware forecast item carries partId (catalogue lines), available, onOrder, shortage and state enough|covered_by_order|short|unknown;
///      the forecast "stock" label is "tracked" when any catalogue line is present.
/// Q23. Rule data the test sets is an organization rule set version (the R6bSupport.OrgRulesAsync pattern, next version number).
/// Synthetic data only.
/// </summary>
public static partial class Inv
{
    public const string Purchasing = Api + "/purchasing";
    public const string Vendors = Purchasing + "/vendors";
    public const string Requisitions = Purchasing + "/requisitions";
    public const string PurchaseOrders = Purchasing + "/orders";
    public const string Receipts = Purchasing + "/receipts";
    public const string ReceiptLines = Purchasing + "/receipt-lines";
    public const string ReorderPath = Api + "/inventory/reorder";

    // ------------------------------------------------------------------------------------------- R3 audit names (PurchasingEvents, contract section 3)

    public const string VendorCreated = "purchasing.vendor.created";
    public const string VendorUpdated = "purchasing.vendor.updated";
    public const string VendorDeactivated = "purchasing.vendor.deactivated";
    public const string RequisitionCreated = "purchasing.requisition.created";
    public const string RequisitionSubmitted = "purchasing.requisition.submitted";
    public const string RequisitionApproved = "purchasing.requisition.approved";
    public const string RequisitionRejected = "purchasing.requisition.rejected";
    public const string RequisitionChanged = "purchasing.requisition.changed";
    public const string RequisitionOrdered = "purchasing.requisition.ordered";
    public const string OrderCreated = "purchasing.order.created";
    public const string OrderSent = "purchasing.order.sent";
    public const string ReceiptHeld = "purchasing.receipt.held";
    public const string ReceiptAccepted = "purchasing.receipt.accepted";
    public const string ExportCreatedPurchasing = "purchasing.export.created";
    public const string PriceRecorded = "purchasing.price.recorded";
    public const string ReorderDrafted = "inventory.reorder.drafted";

    public static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    // ------------------------------------------------------------------------------------------- operation-id requests (Q15)

    public static async Task<HttpResponseMessage> OpPutAsync(ApiClient c, string path, object body, string? op = null)
    {
        using (ApiClient.FlowScope(ApiClient.Op(op ?? Guid.NewGuid().ToString(), OpHeader))) // FX13b-7: never the shared Headers
        {
            return await c.PutAsync(path, body);
        }
    }

    private static Dictionary<string, object?> D(params (string K, object? V)[] kv) => kv.ToDictionary(p => p.K, p => p.V);

    // ------------------------------------------------------------------------------------------- vendors (Q16, Q17)

    public static string VendorName(string prefix = "Acme Bearings Supply") => $"{prefix} QA-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";

    public static Task<HttpResponseMessage> CreateVendorAsync(ApiClient c, string name, string? taxId = "QA-TAX-001", string? op = null) =>
        OpPostAsync(c, Vendors, D(("name", name), ("paymentTerms", "Net 30"), ("taxId", taxId), ("notes", "Synthetic QA vendor")), op);

    public static async Task<JsonObject> VendorViewAsync(ApiClient c, Guid vendor) => await StatusAsync(await c.GetAsync($"{Vendors}/{vendor}"), HttpStatusCode.OK, "GET vendor");

    public static Task<HttpResponseMessage> AddContactAsync(ApiClient c, Guid vendor, string name, string? email, bool primary = false) =>
        OpPostAsync(c, $"{Vendors}/{vendor}/contacts", D(("name", name), ("role", "Sales desk"), ("email", email), ("phone", "+1 555 0100"), ("isPrimary", primary), ("notes", null)));

    public static async Task<HttpResponseMessage> AddCertificateAsync(ApiClient c, Guid vendor, DateOnly expiresOn, DateOnly? effectiveOn = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Pdf("certificate of insurance (synthetic)"));
        file.Headers.ContentType = MediaTypeHeaderValue.Parse("application/pdf");
        form.Add(file, "file", "coi.pdf");
        form.Add(new StringContent("QA Mutual Insurance"), "insurer");
        form.Add(new StringContent("POL-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()), "policyNumber");
        form.Add(new StringContent(Day(effectiveOn ?? expiresOn.AddYears(-1))), "effectiveOn");
        form.Add(new StringContent(Day(expiresOn)), "expiresOn");
        using (ApiClient.FlowScope(ApiClient.Op(Guid.NewGuid().ToString(), OpHeader))) // FX13b-7: never the shared Headers
        {
            return await c.SendAsync(HttpMethod.Post, $"{Vendors}/{vendor}/certificates", form);
        }
    }

    /// <summary>An Active vendor of <paramref name="x"/> created by the administrator with a certificate expiring on <paramref name="certExpires"/> (default a year out; null = none).</summary>
    public static async Task<Guid> VendorAsync(Ctx x, DateOnly? certExpires = default, bool noCertificate = false, string? name = null)
    {
        var v = Id(await OkAsync(await CreateVendorAsync(x.Admin, name ?? VendorName()), "create vendor"));
        if (!noCertificate) await OkAsync(await AddCertificateAsync(x.Admin, v, certExpires ?? Today.AddYears(1)), "add certificate");
        return v;
    }

    /// <summary>The vendor's insurance status as the view shows it: "insuranceStatus", else the status of the certificate with the latest expiresOn.</summary>
    public static string? InsuranceStatus(JsonObject vendor)
    {
        if (S(vendor, "insuranceStatus") is { } s) return s;
        var certs = Items(vendor["certificates"]);
        return certs.OrderByDescending(cert => S(cert, "expiresOn"), StringComparer.Ordinal).Select(cert => S(cert, "status")).FirstOrDefault();
    }

    public static Task<HttpResponseMessage> LinkPartAsync(ApiClient c, Guid vendor, Guid part, int? leadTimeDays = 14, decimal? minOrderQty = null, Guid? purchaseUnit = null) =>
        OpPostAsync(c, $"{Vendors}/{vendor}/parts",
            D(("partId", part), ("leadTimeDays", leadTimeDays), ("minOrderQty", minOrderQty), ("orderMultiple", null), ("purchaseUnitId", purchaseUnit)));

    public static Task<Guid> LinkIdAsync(TestDatabase fx, Guid org, Guid vendor, Guid part) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.part_vendor WHERE vendor_id = @v AND part_id = @p AND active", ("v", vendor), ("p", part)));

    /// <summary>Links the part to the vendor and makes it the preferred vendor; returns the link id.</summary>
    public static async Task<Guid> PreferredLinkAsync(TestDatabase fx, Ctx x, Guid vendor, Guid part, int? leadTimeDays = 14)
    {
        await OkAsync(await LinkPartAsync(x.Admin, vendor, part, leadTimeDays), "link part to vendor");
        var link = await LinkIdAsync(fx, x.Org, vendor, part);
        Assert.NotEqual(Guid.Empty, link);
        await OkAsync(await MakePreferredAsync(x.Admin, vendor, link), "make preferred");
        return link;
    }

    public static Task<HttpResponseMessage> MakePreferredAsync(ApiClient c, Guid vendor, Guid link) => OpPostAsync(c, $"{Vendors}/{vendor}/parts/{link}/preferred", D());

    public static Task<HttpResponseMessage> RecordPriceAsync(ApiClient c, Guid vendor, Guid part, decimal unitPriceUsd, DateOnly effectiveOn) =>
        OpPostAsync(c, $"{Vendors}/{vendor}/prices", D(("partId", part), ("unitPriceUsd", unitPriceUsd), ("effectiveOn", Day(effectiveOn))));

    public static Task<HttpResponseMessage> DeactivateVendorAsync(ApiClient c, Guid vendor, string? reason = "Vendor closed its depot (QA)") =>
        OpPostAsync(c, $"{Vendors}/{vendor}/deactivate", D(("reason", reason)));

    // ------------------------------------------------------------------------------------------- requisitions (Q18)

    public static Dictionary<string, object?> ReqLine(Guid? part, decimal quantity, decimal? priceUsd, Guid? storeroom, Guid? purchaseUnit = null, string description = "Deep groove ball bearing 6204 (synthetic)",
        string? unitText = null) => D(
        ("partId", part), ("description", description), ("quantity", quantity), ("purchaseUnitId", purchaseUnit), ("unitText", unitText),
        ("estimatedUnitPriceUsd", priceUsd), ("categoryId", null), ("storeroomId", storeroom), ("neededBy", Day(Today.AddDays(20))));

    public static Dictionary<string, object?> KindBody(string kind, Guid site, Guid? vendor, Guid? workOrder, IEnumerable<Dictionary<string, object?>> lines) => D(
        ("kind", kind), ("siteId", site), ("vendorId", vendor), ("workOrderId", workOrder), ("requiredBy", Day(Today.AddDays(20))),
        ("justification", "Restock for planned maintenance (QA)"), ("lines", lines.ToList()));

    /// <summary>A standard requisition body for site <paramref name="site"/> and vendor <paramref name="vendor"/>.</summary>
    public static Dictionary<string, object?> ReqBody(Guid site, Guid? vendor, params Dictionary<string, object?>[] lines) => KindBody("standard", site, vendor, null, lines);

    /// <summary>A direct requisition body for one work order (vendor none; the record-purchase step names it).</summary>
    public static Dictionary<string, object?> DirectBody(Guid site, Guid? workOrder, params Dictionary<string, object?>[] lines) => KindBody("direct", site, null, workOrder, lines);

    public static Dictionary<string, object?> DirectLine(decimal priceUsd = 42.5m, string description = "Hydraulic hose crimp 1/2 in (synthetic)") =>
        ReqLine(null, 1m, priceUsd, null, description: description, unitText: "each");

    public static Task<HttpResponseMessage> CreateReqAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => OpPostAsync(c, Requisitions, body, op);

    public static async Task<Guid> ReqAsync(ApiClient c, Dictionary<string, object?> body) => Id(await OkAsync(await CreateReqAsync(c, body), "create requisition"));

    public static async Task<JsonObject> ReqViewAsync(ApiClient c, Guid req) => await StatusAsync(await c.GetAsync($"{Requisitions}/{req}"), HttpStatusCode.OK, "GET requisition");

    public static Task<HttpResponseMessage> ReqActionAsync(ApiClient c, Guid req, string action, Dictionary<string, object?>? body = null, string? op = null) =>
        OpPostAsync(c, $"{Requisitions}/{req}/{action}", body ?? D(), op);

    public static Task<HttpResponseMessage> SubmitAsync(ApiClient c, Guid req, string? insuranceReason = null, string? op = null) =>
        ReqActionAsync(c, req, "submit", D(("insuranceOverrideReason", insuranceReason)), op);

    /// <summary>Approve with the caller's current row version (read through GET as the caller).</summary>
    public static async Task<HttpResponseMessage> ApproveReqAsync(ApiClient c, Guid req, bool splitAcknowledged = false, string? insuranceReason = null, string? op = null)
    {
        var view = await ReqViewAsync(c, req);
        var rv = (int?)view["rowVersion"];
        var amount = Num(view, "totalUsd"); // Run 6 K328: CO-R6-7 item 7 makes amountUsd mandatory (amended on purpose)
        return await ReqActionAsync(c, req, "approve", D(("splitAcknowledged", splitAcknowledged), ("rowVersion", rv), ("amountUsd", amount), ("insuranceOverrideReason", insuranceReason)), op);
    }

    public static Task<HttpResponseMessage> RejectAsync(ApiClient c, Guid req, string? reason) => ReqActionAsync(c, req, "reject", D(("reason", reason)));

    public static Task<HttpResponseMessage> ChangeAsync(ApiClient c, Guid req, Guid line, decimal quantity, string? reason = "Six is enough for this quarter (QA)") =>
        ReqActionAsync(c, req, "change", D(("reason", reason), ("lines", new List<Dictionary<string, object?>> { D(("lineId", line), ("quantity", quantity), ("remove", false)) })));

    /// <summary>The requisition body rebuilt from the caller's view (RequisitionBody: kind, siteId, vendorId, ..., lines with lineId, rowVersion), one line's quantity (and price) changed.</summary>
    public static async Task<Dictionary<string, object?>> BodyFromViewAsync(ApiClient c, Guid req, Guid line, decimal quantity, decimal? priceUsd = null)
    {
        var v = await ReqViewAsync(c, req);
        var lines = Items(v["lines"]).Where(l => (bool?)l["removed"] != true).Select(l => D(
            ("lineId", S(l, "id")), ("partId", S(l, "partId")), ("description", S(l, "description")),
            ("quantity", Id(l) == line ? quantity : Num(l, "quantity")), ("purchaseUnitId", S(l, "purchaseUnitId")), ("unitText", S(l, "unitText")),
            ("estimatedUnitPriceUsd", Id(l) == line && priceUsd is not null ? priceUsd : Num(l, "estimatedUnitPriceUsd")), ("categoryId", S(l, "categoryId")),
            ("storeroomId", S(l, "storeroomId")), ("neededBy", S(l, "neededBy")))).ToList();
        return D(("kind", S(v, "kind")), ("siteId", S(v, "siteId")), ("vendorId", S(v, "vendorId")), ("workOrderId", S(v, "workOrderId")), ("requiredBy", S(v, "requiredBy")),
            ("justification", S(v, "justification")), ("lines", lines), ("rowVersion", (int?)v["rowVersion"]));
    }

    /// <summary>RQ2: a person's draft edit (PUT {id}) of one line's quantity.</summary>
    public static async Task<HttpResponseMessage> EditDraftAsync(ApiClient c, Guid req, Guid line, decimal quantity) =>
        await OpPutAsync(c, $"{Requisitions}/{req}", await BodyFromViewAsync(c, req, line, quantity));

    /// <summary>RQ8: edit after approval (POST {id}/edit with the requisition body): back to Submitted.</summary>
    public static async Task<HttpResponseMessage> EditApprovedAsync(ApiClient c, Guid req, Guid line, decimal quantity, decimal? priceUsd = null) =>
        await ReqActionAsync(c, req, "edit", await BodyFromViewAsync(c, req, line, quantity, priceUsd));

    public static Task<HttpResponseMessage> RecordPurchaseAsync(ApiClient c, Guid req, decimal unitPriceUsd, decimal quantity = 1m, string? op = null) =>
        ReqActionAsync(c, req, "record-purchase", D(("vendorId", null), ("vendorName", "Hose Express (synthetic)"), ("quantity", quantity), ("unitPriceUsd", unitPriceUsd),
            ("purchasedOn", Day(Today)), ("reference", "INV-4471")), op);

    public static async Task<Guid[]> ReqLineIdsAsync(TestDatabase fx, Guid org, Guid req) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.requisition_line WHERE requisition_id = @r AND removed_at IS NULL ORDER BY line_no", ("r", req))))
            .Select(s => Guid.Parse(s.Trim('"')))];

    public static Task<string> ReqStateAsync(TestDatabase fx, Guid org, Guid req) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.requisition WHERE id = @r", ("r", req)));

    /// <summary>The caller's decision block of the requisition view (Q18).</summary>
    public static async Task<JsonObject> DecisionAsync(ApiClient c, Guid req) =>
        (await ReqViewAsync(c, req))["decision"] as JsonObject ?? throw new Xunit.Sdk.XunitException("the requisition view carries no decision object");

    /// <summary>A standard requisition by the administrator (Draft > Submitted), approved by the second administrator.</summary>
    public static async Task<Guid> ApprovedReqAsync(Ctx x, Guid vendor, params Dictionary<string, object?>[] lines)
    {
        var req = await ReqAsync(x.Admin, ReqBody(x.SiteA, vendor, lines));
        await OkAsync(await SubmitAsync(x.Admin, req), "submit requisition");
        await OkAsync(await ApproveReqAsync(x.Admin2, req, splitAcknowledged: true), "approve requisition");
        return req;
    }

    // ------------------------------------------------------------------------------------------- purchase orders (Q19)

    public static Task<HttpResponseMessage> CreatePoAsync(ApiClient c, Guid req, string? op = null) => OpPostAsync(c, $"{Requisitions}/{req}/orders", D(), op);

    public static async Task<Guid[]> PoIdsAsync(TestDatabase fx, Guid org, Guid req) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.purchase_order WHERE requisition_id = @r AND state <> 'cancelled' ORDER BY created_at", ("r", req))))
            .Select(s => Guid.Parse(s.Trim('"')))];

    public static async Task<Guid[]> PoLineIdsAsync(TestDatabase fx, Guid org, Guid po) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.purchase_order_line WHERE purchase_order_id = @p ORDER BY line_no", ("p", po))))
            .Select(s => Guid.Parse(s.Trim('"')))];

    public static Task<HttpResponseMessage> PoActionAsync(ApiClient c, Guid po, string action, Dictionary<string, object?>? body = null, string? op = null) =>
        OpPostAsync(c, $"{PurchaseOrders}/{po}/{action}", body ?? D(), op);

    public static Task<HttpResponseMessage> ApprovePoAsync(ApiClient c, Guid po, string? insuranceReason = null) => PoActionAsync(c, po, "approve", D(("insuranceOverrideReason", insuranceReason)));

    public static Task<HttpResponseMessage> SendPoAsync(ApiClient c, Guid po, string method = "handed_over", string? reference = "Handed to the driver at the counter") =>
        PoActionAsync(c, po, "send", D(("method", method), ("reference", reference)));

    public static Task<HttpResponseMessage> ClosePoAsync(ApiClient c, Guid po) => PoActionAsync(c, po, "close", D(("note", "All delivered (QA)")));

    public static Task<HttpResponseMessage> CancelPoAsync(ApiClient c, Guid po, string? reason = "Ordered by mistake (QA)") => PoActionAsync(c, po, "cancel", D(("reason", reason)));

    public static Task<HttpResponseMessage> RevisePoAsync(ApiClient c, Guid po, Guid line, decimal quantity, string? reason = "Vendor short on stock (QA)") =>
        PoActionAsync(c, po, "revise", D(("reason", reason), ("lines", new List<Dictionary<string, object?>> { D(("lineId", line), ("quantity", quantity)) })));

    public static Task<HttpResponseMessage> PutPoLineAsync(ApiClient c, Guid po, Guid line, decimal quantity, decimal unitPriceUsd, int rowVersion) =>
        OpPutAsync(c, $"{PurchaseOrders}/{po}", D(("expectedDate", Day(Today.AddDays(20))), ("notes", null),
            ("lines", new List<Dictionary<string, object?>> { D(("lineId", line), ("quantity", quantity), ("unitPriceUsd", unitPriceUsd), ("expectedDate", Day(Today.AddDays(20)))) }),
            ("rowVersion", rowVersion)));

    public static async Task<JsonObject> PoViewAsync(ApiClient c, Guid po) => await StatusAsync(await c.GetAsync($"{PurchaseOrders}/{po}"), HttpStatusCode.OK, "GET purchase order");

    public static Task<string> PoStateAsync(TestDatabase fx, Guid org, Guid po) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.purchase_order WHERE id = @p", ("p", po)));

    public static Task<string> PoNumberAsync(TestDatabase fx, Guid org, Guid po) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT number FROM app.purchase_order WHERE id = @p", ("p", po)));

    public sealed record Chain(Guid Vendor, Guid Req, Guid Po, Guid PoLine, Guid Part, Guid Room, Guid Main);

    /// <summary>
    /// Requested by the administrator, approved by the second administrator, PO created by the administrator, approved by the second
    /// administrator and recorded as sent (handed over) by the administrator - unless <paramref name="upTo"/> stops earlier (draft | approved).
    /// A new part and storeroom at site A unless given; a fresh vendor (current certificate) unless given, so no split check couples tests.
    /// </summary>
    public static async Task<Chain> PoChainAsync(TestDatabase fx, Ctx x, decimal quantity, decimal priceUsd, Guid? part = null, (Guid Room, Guid Main)? store = null,
        Guid? vendor = null, Guid? purchaseUnit = null, string upTo = "sent")
    {
        var p = part ?? await PartAsync(x);
        var (room, main) = store ?? await StoreroomAsync(fx, x, x.SiteA);
        var v = vendor ?? await VendorAsync(x);
        var req = await ApprovedReqAsync(x, v, ReqLine(p, quantity, priceUsd, room, purchaseUnit));
        await OkAsync(await CreatePoAsync(x.Admin, req), "create purchase order");
        var po = Assert.Single(await PoIdsAsync(fx, x.Org, req));
        var line = Assert.Single(await PoLineIdsAsync(fx, x.Org, po));
        if (upTo != "draft")
        {
            await OkAsync(await ApprovePoAsync(x.Admin2, po), "approve purchase order");
            if (upTo != "approved") await OkAsync(await SendPoAsync(x.Admin, po), "record send");
        }

        return new Chain(v, req, po, line, p, room, main);
    }

    // ------------------------------------------------------------------------------------------- receiving (Q20)

    public static Dictionary<string, object?> RcvLine(Guid poLine, decimal quantity, Guid bin, decimal? unitPriceUsd = null) => D(
        ("poLineId", poLine), ("quantity", quantity), ("unitPriceUsd", unitPriceUsd), ("binId", bin), ("expiresOn", null));

    public static Task<HttpResponseMessage> PoReceiveAsync(ApiClient c, Guid po, string? op = null, params Dictionary<string, object?>[] lines) =>
        OpPostAsync(c, $"{PurchaseOrders}/{po}/receipts", D(("packingSlipRef", "PS-" + (op ?? Guid.NewGuid().ToString("N"))[..6]), ("note", null), ("lines", lines.ToList())), op); // Developer: a retry with the same op id sends the same body

    public static Task<HttpResponseMessage> ReceiptLineActionAsync(ApiClient c, Guid line, string action, Dictionary<string, object?> body) =>
        OpPostAsync(c, $"{ReceiptLines}/{line}/{action}", body);

    public static Task<HttpResponseMessage> ApproveHeldAsync(ApiClient c, Guid line) => ReceiptLineActionAsync(c, line, "approve", D(("reason", "Vendor confirmed the extra units (QA)")));

    public static Task<HttpResponseMessage> DeclineHeldAsync(ApiClient c, Guid line) => ReceiptLineActionAsync(c, line, "decline", D(("reason", "Not ordered; sending back (QA)")));

    public static Task<HttpResponseMessage> ReturnToVendorAsync(ApiClient c, Guid line, decimal quantity) =>
        ReceiptLineActionAsync(c, line, "return", D(("quantity", quantity), ("reason", "Damaged in transit (QA)")));

    /// <summary>The receipt lines of a purchase order (as ww_app), oldest receipt first.</summary>
    public static async Task<JsonObject[]> ReceiptLinesAsync(TestDatabase fx, Guid org, Guid po) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT to_jsonb(l)::text FROM app.po_receipt_line l JOIN app.po_receipt r ON r.org_id = l.org_id AND r.id = l.po_receipt_id
            WHERE r.purchase_order_id = @p ORDER BY r.received_at, l.line_no
            """, ("p", po)))).Select(t => (JsonNode.Parse(t) as JsonObject)!)];

    public static Task<long> ReceiptCountAsync(TestDatabase fx, Guid org, Guid po) => fx.CountAsync(org, "SELECT count(*) FROM app.po_receipt WHERE purchase_order_id = @p", ("p", po));

    /// <summary>The receiver: purchasing view, receive and approve (so a self-approval of a held line reaches the duty-separation check, not 403), inventory view.</summary>
    public static Task<U> ReceiverAsync(TestDatabase fx, Ctx x, string key = "receiver") =>
        x.RoleUserAsync(fx, key, "purchasing.view", "purchasing.receive", "purchasing.approve", "inventory.view");

    public static Task<decimal?> AverageCostAsync(TestDatabase fx, Guid org, Guid part) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<decimal?>(c, "SELECT average_unit_cost_usd FROM app.part_cost WHERE part_id = @p", ("p", part)));

    // ------------------------------------------------------------------------------------------- stocking levels and reorder (Q21)

    public static Task<HttpResponseMessage> StockingAsync(ApiClient c, Guid part, Guid storeroom, decimal? min, decimal? max, int? leadTimeDays = null, decimal? safety = null, bool enabled = true) =>
        c.PutAsync($"{Parts}/{part}/storerooms/{storeroom}", D(("minQuantity", min), ("maxQuantity", max), ("leadTimeDays", leadTimeDays), ("safetyStock", safety),
            ("reorderEnabled", enabled), ("defaultBinId", null)));

    public static async Task<JsonObject?> SuggestionAsync(ApiClient c, Guid part, Guid storeroom) =>
        (await ListAsync(c, $"{ReorderPath}?storeroomId={storeroom}")).SingleOrDefault(r => S(r, "partId") == part.ToString() && S(r, "storeroomId") == storeroom.ToString());

    public static string[] ReasonsOf(JsonObject row) => row["reasons"] is JsonArray a ? [.. a.Select(n => n?.ToString() ?? string.Empty)] : [];

    /// <summary>One run of the reorder job for one organization, resolved from the test host's service provider (Q21; the R3Pm.SweepAsync way).</summary>
    public static async Task<object?> ReorderJobAsync(TestDatabase fx, Guid org)
    {
        Type? type = null;
        foreach (var asm in new[] { "Wrenchwell.Hosting", "Wrenchwell.Modules.Inventory" })
        {
            try
            {
                type = Assembly.Load(asm).GetTypes().FirstOrDefault(t => t.Name is "InventoryReorderJobs" or "InventoryReorderJob");
            }
            catch (FileNotFoundException)
            {
            }
            catch (ReflectionTypeLoadException)
            {
            }

            if (type is not null) break;
        }

        Assert.True(type is not null, "InventoryReorderJobs does not exist yet (r3_design.md section 4)");
        var jobType = type!;
        object[] args = [org, true, CancellationToken.None];
        var method = jobType.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(bool), typeof(CancellationToken)]);
        if (method is null)
        {
            method = jobType.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]);
            args = [org, CancellationToken.None];
        }

        Assert.True(method is not null, "InventoryReorderJobs has no RunForOrganizationAsync(Guid[, bool], CancellationToken)");
        await using var scope = fx.Services.CreateAsyncScope();
        var job = scope.ServiceProvider.GetService(jobType) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, jobType);
        var task = (Task)method!.Invoke(job, args)!;
        await task;
        return task.GetType().IsGenericType ? task.GetType().GetProperty("Result")?.GetValue(task) : null;
    }

    public static async Task<JsonObject[]> AutoDraftsAsync(TestDatabase fx, Guid org) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT to_jsonb(r)::text FROM app.requisition r WHERE source = 'reorder_draft' ORDER BY created_at")))
            .Select(t => (JsonNode.Parse(t) as JsonObject)!)];

    // ------------------------------------------------------------------------------------------- rule data (Q23)

    /// <summary>The organization's own approved next version of <paramref name="set"/> holding the given keys, in force since yesterday.</summary>
    public static async Task OrgRulesAsync(TestDatabase fx, Ctx x, string set, params (string Key, object Value)[] values)
    {
        var setId = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, @id, @n, (SELECT coalesce(max(version), 0) + 1 FROM rules.rule_set WHERE org_id = @o AND name = @n), 'QA organization purchasing rule (synthetic)',
                    current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", x.Org), ("id", setId), ("n", set), ("a", x.O.Admin2Id), ("c", x.O.Org.AdminId));
        foreach (var (key, value) in values)
        {
            var (kind, column, param) = value switch
            {
                bool b => ("bool", "value_bool", (object)b),
                int or decimal or double or long => ("number", "value_number", (object)Convert.ToDecimal(value, CultureInfo.InvariantCulture)),
                _ => ("json", "value_json", (object)JsonSerializer.Serialize(value)),
            };
            var cast = kind == "json" ? "@v::jsonb" : "@v";
            await fx.SuperExecAsync($"""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, {column}, citation, effective_from, created_by, updated_by)
                VALUES (@o, uuidv7(), @s, @k, '{kind}', {cast}, 'QA organization purchasing rule (synthetic)', current_date - 1, @c, @c)
                """, ("o", x.Org), ("s", setId), ("k", key), ("v", param), ("c", x.O.Org.AdminId));
        }
    }

    // ------------------------------------------------------------------------------------------- audit

    /// <summary>Every purchasing audit payload (old, new, reason) written after <paramref name="seq"/>, as one text.</summary>
    public static Task<string> PurchasingAuditTextSinceAsync(TestDatabase fx, Guid org, long seq) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(action || ' ' || coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE action LIKE 'purchasing.%' AND seq > @s
            """, ("s", seq)));
}
