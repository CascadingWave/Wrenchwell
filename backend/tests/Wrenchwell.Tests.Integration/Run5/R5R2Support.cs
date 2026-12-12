using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R2a QA helpers (work order part lines with reserve / issue / return / substitute, parts to review, PM parts through the real adapter,
/// readiness, catalogue context: alternates, suitability, attachments, transfers; WOM-21, INV-02, 03, 04, 13, 15, 16, 17, PMS-17, PLN-06,
/// AST-20). Contract: Runs/Run5/work/dev_scratch/r2_design.md (binding). Everything new is reached through HTTP (dictionaries in, JsonNode out)
/// and SQL text, so the project compiles before the round exists (red). Assumptions where the contract names no JSON field (each lives here once,
/// on top of Q1-Q7 of R5Support):
/// Q8.  A part line view (GET /work-orders/{id}/part-lines answers {items, notice} or a bare array) carries id, partId, state, reservedQuantity,
///      backorderQuantity, issuedQuantity, returnedQuantity, hazardous, sdsFileId, stock {state available|short|reserved|issued|not_tracked, available, short,
///      text} (the Developer's PartLineAvailability; "availability" stays the Run 3 text), allowedActions (string[]),
///      reviewState and, with work_orders.view_costs only, unitCostUsd / lineCostUsd. The add answers the line view (201 or 200).
/// Q9.  Line action bodies: reserve {}, unreserve {reasonCode}, issue {binId, quantity, unitId, override: {reason} | null}, return {quantity,
///      mode restock|scrap, binId, reasonCodeId, reasonText}, substitute {partId, reason}, not-used {reasonCode}; every one is sent with
///      X-Client-Operation-Id. An issue is allowed from Planned as well as Reserved (an unreserved catalogue line can be issued).
/// Q10. A catalogue line body is the Run 3 body plus partId, unitId, storeroomId, reserve; description and unit are sent null (they default
///      from the part). Tests pass storeroomId explicitly so the site's default storeroom (the first made at the site) never decides a result.
/// Q11. Review rows (GET /inventory/review?state=open|decided, bare array or {items}) carry lineId; link {partId, unitId}, dismiss {reason},
///      create-part {part: the R1 part body, reason} (PartReviewService.ReviewCreateRequest).
/// Q12. Alternates, suitability, attachments, hazardous and currentSdsId are read from GET /parts/{id}/context (CatalogueService.PartContextView;
///      alternate rows {id, partId = the other part, direction, approved, approvedByName}). Alternate add answers 2xx; suitability PUT answers 2xx (row ids are read from SQL when
///      absent); an attachment upload is multipart (file + fields kind, title) and answers {id, fileId|fileObjectId, ...}.
/// Q13. Transfer create {fromStoreroomId, toStoreroomId, reference, note, lines: [{partId, fromBinId, toBinId, quantity}]} answers 201 with
///      {id, number, state, lines: [{id, ...}]}; ship / receive / cancel are sent with X-Client-Operation-Id and answer 200 with the view.
/// Q14. The part list row (GET /parts) carries "inTransit" (sum of shipped - received of in-transit transfers).
/// </summary>
public static partial class Inv
{
    public const string WorkOrders = Api + "/work-orders";
    public const string Review = Api + "/inventory/review";
    public const string Transfers = Api + "/inventory/transfers";

    // ------------------------------------------------------------------------------------------- R2 audit names (contract 3-7, InventoryEvents / ExecutionEvents)

    public const string ReservationCreated = "inventory.reservation.created";
    public const string ReservationFulfilled = "inventory.reservation.fulfilled";
    public const string ReservationReleased = "inventory.reservation.released";
    public const string Issued = "inventory.stock.issued";
    public const string Returned = "inventory.stock.returned";
    public const string Substituted = "inventory.stock.substituted";
    public const string AlternateAdded = "inventory.alternate.added";
    public const string AlternateApproved = "inventory.alternate.approved";
    public const string AlternateRemoved = "inventory.alternate.removed";
    public const string SuitabilitySet = "inventory.suitability.set";
    public const string SuitabilityCleared = "inventory.suitability.cleared";
    public const string AttachmentAdded = "inventory.attachment.added";
    public const string TransferCreated = "inventory.transfer.created";
    public const string TransferShipped = "inventory.transfer.shipped";
    public const string TransferReceived = "inventory.transfer.received";
    public const string TransferCancelled = "inventory.transfer.cancelled";
    public const string ReviewLinked = "inventory.review.linked";
    public const string ReviewCreated = "inventory.review.created";
    public const string ReviewDismissed = "inventory.review.dismissed";
    public const string ReviewDecided = "inventory.review.decided";
    public const string LineAdded = "workorders.partline.added";
    public const string LineReserved = "workorders.partline.reserved";
    public const string LineIssued = "workorders.partline.issued";
    public const string LineReturned = "workorders.partline.returned";
    public const string LineSubstituted = "workorders.partline.substituted";
    public const string LineReleased = "workorders.partline.released";

    // ------------------------------------------------------------------------------------------- a work order organization with inventory

    /// <summary>The Run 3 work order context (org, sites, rooms, pump and motor classes, plain / safety / site 2 assets) and the R5 inventory view of the same org.</summary>
    public sealed record Wo(Ctx I, WoQa.Ctx X)
    {
        public Guid Org => X.Org;

        public ApiClient Admin => X.Admin;
    }

    private static readonly SemaphoreSlim WoGate = new(1, 1);
    private static readonly Dictionary<Guid, Ctx> ByOrg = [];

    /// <summary>The inventory context of an existing Run 3 work order organization (units Each, Pound, Case created once per org).</summary>
    public static async Task<Ctx> ForWoAsync(TestDatabase fx, WoQa.Ctx x)
    {
        await WoGate.WaitAsync();
        try
        {
            if (ByOrg.TryGetValue(x.Org, out var hit)) return hit;
            var admin2 = await fx.Admin2Async(x.O);
            var c = new Ctx
            {
                O = x.O, SiteA = x.O.Org.SiteId, SiteB = x.S.Site2, Admin = x.Admin, Admin2 = admin2,
                Each = await UnitAsync(x.Admin, "Each (QA R2)", "count", 0), Lb = await UnitAsync(x.Admin, "Pound (QA R2)", "weight", 4),
                Case = await UnitAsync(x.Admin, "Case (QA R2)", "count", 0),
            };
            ByOrg[x.Org] = c;
            return c;
        }
        finally
        {
            WoGate.Release();
        }
    }

    public static async Task<Wo> WoAsync(TestDatabase fx, string key)
    {
        var x = await WoQa.SetupAsync(fx, "r5r2-" + key);
        return new Wo(await ForWoAsync(fx, x), x);
    }

    public static async Task<string> UnitCodeAsync(ApiClient c, Guid unit) => (string)(await ListAsync(c, Units)).Single(u => Id(u) == unit)["code"]!;

    /// <summary>A new part of <paramref name="x"/> (base unit Each) and a new storeroom at <paramref name="site"/> holding <paramref name="onHand"/> in its MAIN bin at 2.5000.</summary>
    public static async Task<(Guid Part, Guid Room, Guid Main)> StockedAsync(TestDatabase fx, Ctx x, Guid site, decimal onHand, bool hazardous = false, decimal cost = 2.5m)
    {
        var part = Id(await PartOkAsync(x.Admin, PartBody(x.Each, hazardous: hazardous)));
        var (room, main) = await StoreroomAsync(fx, x, site);
        if (onHand > 0) await ReceiveOkAsync(x.Admin, part, main, onHand, x.Each, cost);
        return (part, room, main);
    }

    // ------------------------------------------------------------------------------------------- orders

    /// <summary>A corrective order on <paramref name="assets"/> (default the plain asset, site A) driven by the administrator to <paramref name="status"/>.</summary>
    public static async Task<Guid> OrderAsync(TestDatabase fx, Wo w, string status = "in_progress", Guid[]? assets = null, string title = "Replace seal on transfer pump 2 (R5 R2)",
        Guid? location = null)
    {
        var (wo, _) = await WoQa.OrderInAsync(fx, w.X, status, WoQa.NewWo(w.X, title: title, type: w.X.TypeCorrective, assets: assets ?? [w.X.PlainAsset], location: location));
        return wo;
    }

    public static async Task CancelOrderAsync(TestDatabase fx, Wo w, Guid wo) =>
        await WoQa.StepAsync(w.Admin, wo, "cancel", reasonId: await R4Assets.ListValueAsync(fx, w.Org, WoQa.ListCancel, "duplicate"), reasonText: "Raised twice (QA R2)");

    /// <summary>
    /// An order on a low-risk pump, In progress by a signing technician; <paramref name="withLines"/> runs as the administrator before completion;
    /// then completed through the closeout and closed (the Run 3 R6b path). Returns the order id.
    /// </summary>
    public static async Task<Guid> ClosedOrderAsync(TestDatabase fx, Wo w, Func<Guid, Task> withLines)
    {
        var tec = await R6aQa.SignerAsync(fx, w.X, "TEC", "r5r2c", w.X.O.Org.SiteId);
        var asset = await R6aQa.LowRiskAssetAsync(fx, w.X, "Low-risk fan R5");
        var wo = await R6aQa.InProgressAsync(fx, w.X, tec, w.X.TypeRoutinePm, [asset]);
        await withLines(wo);
        await R6aQa.CompleteOkAsync(tec.Client, wo, await R6aQa.CloseoutBodyForAsync(tec.Client, wo));
        if (await fx.DbStatusAsync(w.Org, wo) != "closed") await WoQa.OkAsync(await R6aQa.CloseAsync(w.Admin, wo), "close");
        Assert.Equal("closed", await fx.DbStatusAsync(w.Org, wo));
        return wo;
    }

    // ------------------------------------------------------------------------------------------- part lines (Q8-Q10)

    public static Dictionary<string, object?> LineBody(Guid? part, decimal quantity, Guid? storeroom = null, Guid? unit = null, bool reserve = false, string? description = null,
        bool nonCatalogue = false) => new()
    {
        ["workOrderAssetId"] = null, ["itemRef"] = null, ["partId"] = part, ["unitId"] = unit, ["storeroomId"] = storeroom, ["reserve"] = reserve,
        ["description"] = description, ["quantity"] = quantity, ["unit"] = part is null ? "each" : null, ["unitCostUsd"] = null, ["nonCatalogue"] = nonCatalogue,
    };

    public static Task<HttpResponseMessage> AddLineAsync(ApiClient c, Guid wo, Dictionary<string, object?> body, string? op = null) =>
        OpPostAsync(c, $"{WorkOrders}/{wo}/part-lines", body, op);

    public static async Task<Guid> CatalogueLineAsync(ApiClient c, Guid wo, Guid part, decimal quantity, Guid storeroom, bool reserve = false) =>
        Id(await OkAsync(await AddLineAsync(c, wo, LineBody(part, quantity, storeroom, reserve: reserve)), "add catalogue line"));

    public static async Task<Guid> TextLineAsync(ApiClient c, Guid wo, string description = "Teflon tape, 1/2 in (synthetic)", decimal quantity = 1m) =>
        Id(await OkAsync(await AddLineAsync(c, wo, LineBody(null, quantity, description: description, nonCatalogue: true)), "add text line"));

    public static Task<HttpResponseMessage> LineActionAsync(ApiClient c, Guid wo, Guid line, string action, object? body = null, string? op = null, bool noOp = false) =>
        OpPostAsync(c, $"{WorkOrders}/{wo}/part-lines/{line}/{action}", body ?? new Dictionary<string, object?>(), op, noOp);

    public static Task<HttpResponseMessage> ReserveAsync(ApiClient c, Guid wo, Guid line, string? op = null) => LineActionAsync(c, wo, line, "reserve", null, op);

    public static Dictionary<string, object?> IssueBody(Guid bin, decimal quantity, Guid? unit = null, string? overrideReason = null, bool withOverride = false) => new()
    {
        ["binId"] = bin, ["quantity"] = quantity, ["unitId"] = unit,
        ["override"] = withOverride ? new Dictionary<string, object?> { ["reason"] = overrideReason } : null,
    };

    public static Task<HttpResponseMessage> IssueAsync(ApiClient c, Guid wo, Guid line, Guid bin, decimal quantity, string? op = null) =>
        LineActionAsync(c, wo, line, "issue", IssueBody(bin, quantity), op);

    public static Dictionary<string, object?> ReturnBody(decimal quantity, string mode, Guid? bin = null, Guid? reasonCodeId = null, string? reasonText = "Not needed after all (QA)") => new()
    {
        ["quantity"] = quantity, ["mode"] = mode, ["binId"] = bin, ["reasonCodeId"] = reasonCodeId, ["reasonText"] = reasonText,
    };

    public static Task<HttpResponseMessage> ReturnAsync(ApiClient c, Guid wo, Guid line, Dictionary<string, object?> body, string? op = null) =>
        LineActionAsync(c, wo, line, "return", body, op);

    public static Task<HttpResponseMessage> SubstituteAsync(ApiClient c, Guid wo, Guid line, Guid part, string? reason = "Planned part out of stock (QA)") =>
        LineActionAsync(c, wo, line, "substitute", new Dictionary<string, object?> { ["partId"] = part, ["reason"] = reason });

    public static Task<HttpResponseMessage> NotUsedAsync(ApiClient c, Guid wo, Guid line) =>
        LineActionAsync(c, wo, line, "not-used", new Dictionary<string, object?> { ["reasonCode"] = null });

    public static async Task<JsonNode?> LinesNodeAsync(ApiClient c, Guid wo)
    {
        var res = await c.GetAsync($"{WorkOrders}/{wo}/part-lines");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET part lines: expected 200, got {(int)res.StatusCode}: {text}");
        return JsonNode.Parse(text);
    }

    public static async Task<JsonObject> LineViewAsync(ApiClient c, Guid wo, Guid line) => Items(await LinesNodeAsync(c, wo)).Single(l => Id(l) == line);

    public static string[] AllowedOf(JsonObject line) => line["allowedActions"] is JsonArray a ? [.. a.Select(n => (string)n!)] : [];

    /// <summary>The R2 stock state of a line (Q8: "stock"; "availability" when the Developer moves it there as an object).</summary>
    public static JsonObject StockOf(JsonObject line) => (line["stock"] as JsonObject) ?? (line["availability"] as JsonObject) ?? throw new Xunit.Sdk.XunitException("the line carries no stock object: " + line.ToJsonString());

    public static async Task<JsonObject> PartContextAsync(ApiClient c, Guid part) => await StatusAsync(await c.GetAsync($"{Parts}/{part}/context"), HttpStatusCode.OK, "GET part context");

    // ------------------------------------------------------------------------------------------- database reads (ww_app in the org's scope)

    public static async Task<JsonObject> RowAsync(TestDatabase fx, Guid org, string table, Guid id)
    {
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE id = @i", ("i", id)));
        Assert.False(string.IsNullOrEmpty(text), $"app.{table} row {id} exists");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static Task<JsonObject> LineRowAsync(TestDatabase fx, Guid org, Guid line) => RowAsync(fx, org, "work_order_part_line", line);

    public static async Task<JsonObject[]> ReservationsAsync(TestDatabase fx, Guid org, Guid line) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT to_jsonb(r)::text FROM app.stock_reservation r WHERE work_order_part_line_id = @l ORDER BY created_at", ("l", line))))
            .Select(t => (JsonNode.Parse(t) as JsonObject)!)];

    /// <summary>Quantity still held (active or flagged_aged, quantity - fulfilled) for a part in a storeroom.</summary>
    public static Task<decimal> HeldAsync(TestDatabase fx, Guid org, Guid part, Guid room) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<decimal>(c, """
            SELECT coalesce(sum(quantity - fulfilled_quantity), 0) FROM app.stock_reservation
            WHERE part_id = @p AND storeroom_id = @r AND state IN ('active','flagged_aged')
            """, ("p", part), ("r", room)));

    public static Task<long> ActiveForLineAsync(TestDatabase fx, Guid org, Guid line) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.stock_reservation WHERE work_order_part_line_id = @l AND state IN ('active','flagged_aged')", ("l", line));

    public static Task<long> OrderLedgerAsync(TestDatabase fx, Guid org, Guid wo, string? kind = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.stock_transaction WHERE work_order_id = @w AND (@k::text IS NULL OR kind = @k::text)", ("w", wo), ("k", kind));

    public static decimal Dec(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : decimal.Parse(o[key]!.ToString(), System.Globalization.CultureInfo.InvariantCulture);

    public static string? S(JsonObject o, string key) => o[key] is JsonValue v ? v.ToString() : null;

    // ------------------------------------------------------------------------------------------- parts to review (Q11)

    public static async Task<JsonObject[]> ReviewAsync(ApiClient c, string state = "open") => await ListAsync(c, $"{Review}?state={state}");

    public static Task<HttpResponseMessage> ReviewLinkAsync(ApiClient c, Guid line, Guid part) =>
        c.PostAsync($"{Review}/{line}/link", new Dictionary<string, object?> { ["partId"] = part, ["unitId"] = null });

    public static Task<HttpResponseMessage> ReviewDismissAsync(ApiClient c, Guid line, string? reason) =>
        c.PostAsync($"{Review}/{line}/dismiss", new Dictionary<string, object?> { ["reason"] = reason });

    public static Task<HttpResponseMessage> ReviewCreatePartAsync(ApiClient c, Guid line, Dictionary<string, object?> part) =>
        c.PostAsync($"{Review}/{line}/create-part", new Dictionary<string, object?> { ["part"] = part, ["reason"] = null });

    // ------------------------------------------------------------------------------------------- catalogue context (Q12)

    public static Task<HttpResponseMessage> AddAlternateAsync(ApiClient c, Guid part, Guid alternate, string direction = "one_way", string? note = "Same bore and width (QA)") =>
        c.PostAsync($"{Parts}/{part}/alternates", new Dictionary<string, object?> { ["alternatePartId"] = alternate, ["direction"] = direction, ["note"] = note });

    public static Task<HttpResponseMessage> ApproveAlternateAsync(ApiClient c, Guid part, Guid alt) => c.PostAsync($"{Parts}/{part}/alternates/{alt}/approve", new Dictionary<string, object?>());

    public static Task<HttpResponseMessage> RemoveAlternateAsync(ApiClient c, Guid part, Guid alt) => c.PostAsync($"{Parts}/{part}/alternates/{alt}/remove", new Dictionary<string, object?>());

    /// <summary>The live pair row id for (part, alternate) from SQL (the response may not carry it).</summary>
    public static Task<Guid> AlternateIdAsync(TestDatabase fx, Guid org, Guid part, Guid alternate) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.part_alternate WHERE part_id = @p AND alternate_part_id = @a AND removed_at IS NULL", ("p", part), ("a", alternate)));

    /// <summary>Adds <paramref name="alternate"/> for <paramref name="part"/> as the first administrator and approves it as the second (two-person rule).</summary>
    public static async Task<Guid> ApprovedAlternateAsync(TestDatabase fx, Ctx x, Guid part, Guid alternate, string direction = "one_way")
    {
        await OkAsync(await AddAlternateAsync(x.Admin, part, alternate, direction), "add alternate");
        var alt = await AlternateIdAsync(fx, x.Org, part, alternate);
        await OkAsync(await ApproveAlternateAsync(x.Admin2, part, alt), "approve alternate");
        return alt;
    }

    public static Task<HttpResponseMessage> SetSuitabilityAsync(ApiClient c, Guid part, Guid assetClass, bool suitable) =>
        c.PutAsync($"{Parts}/{part}/suitability", new Dictionary<string, object?> { ["assetClassId"] = assetClass, ["suitable"] = suitable });

    public static Task<HttpResponseMessage> ClearSuitabilityAsync(ApiClient c, Guid part, Guid row) => c.PostAsync($"{Parts}/{part}/suitability/{row}/clear", new Dictionary<string, object?>());

    public static Task<Guid> SuitabilityIdAsync(TestDatabase fx, Guid org, Guid part, Guid assetClass) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.part_class_suitability WHERE part_id = @p AND asset_class_id = @k AND removed_at IS NULL", ("p", part), ("k", assetClass)));

    public static byte[] Pdf(string text) => R5Records.Pdf(text);

    public static async Task<HttpResponseMessage> UploadAsync(ApiClient c, Guid part, string kind, byte[] bytes, string fileName = "sds.pdf", string contentType = "application/pdf",
        string? title = "Safety data sheet (synthetic)")
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        form.Add(file, "file", fileName);
        form.Add(new StringContent(kind), "kind");
        if (title is not null) form.Add(new StringContent(title), "title");
        using (ApiClient.FlowScope(ApiClient.Op(Guid.NewGuid().ToString(), OpHeader))) // FX13b-7: never the shared Headers
        {
            return await c.SendAsync(HttpMethod.Post, $"{Parts}/{part}/attachments", form);
        }
    }

    public static async Task<Guid> SdsAsync(ApiClient c, Guid part, string text = "sheet v1") => Id(await OkAsync(await UploadAsync(c, part, "sds", Pdf(text)), "upload SDS"));

    public static Task<HttpResponseMessage> AttachmentContentAsync(ApiClient c, Guid part, Guid att) => c.GetAsync($"{Parts}/{part}/attachments/{att}/content");

    // ------------------------------------------------------------------------------------------- transfers (Q13)

    public static Dictionary<string, object?> TransferLine(Guid part, Guid fromBin, Guid toBin, decimal quantity) => new()
    {
        ["partId"] = part, ["fromBinId"] = fromBin, ["toBinId"] = toBin, ["quantity"] = quantity,
    };

    public static Task<HttpResponseMessage> CreateTransferAsync(ApiClient c, Guid fromRoom, Guid toRoom, params Dictionary<string, object?>[] lines) =>
        c.PostAsync(Transfers, new Dictionary<string, object?>
        {
            ["fromStoreroomId"] = fromRoom, ["toStoreroomId"] = toRoom, ["reference"] = "QA-TRF", ["note"] = null, ["lines"] = lines.ToList(),
        });

    public static async Task<JsonObject> CreateTransferOkAsync(ApiClient c, Guid fromRoom, Guid toRoom, params Dictionary<string, object?>[] lines) =>
        await StatusAsync(await CreateTransferAsync(c, fromRoom, toRoom, lines), HttpStatusCode.Created, "create transfer");

    public static Task<HttpResponseMessage> ShipAsync(ApiClient c, Guid transfer, string? op = null) => OpPostAsync(c, $"{Transfers}/{transfer}/ship", new Dictionary<string, object?>(), op);

    public static Task<HttpResponseMessage> ReceiveTransferAsync(ApiClient c, Guid transfer, Guid line, decimal received, Guid? shortfallReason = null, string? op = null) =>
        OpPostAsync(c, $"{Transfers}/{transfer}/receive", new Dictionary<string, object?>
        {
            ["lines"] = new List<Dictionary<string, object?>> { new() { ["lineId"] = line, ["quantityReceived"] = received, ["shortfallReasonCodeId"] = shortfallReason } },
        }, op);

    public static Task<HttpResponseMessage> CancelTransferAsync(ApiClient c, Guid transfer, string? reason = "Sent to the wrong depot (QA)") =>
        OpPostAsync(c, $"{Transfers}/{transfer}/cancel", new Dictionary<string, object?> { ["reason"] = reason });

    public static Guid FirstLineId(JsonObject transfer) => Id(Items(transfer["lines"]).First());

    public static Task<string> TransferStateAsync(TestDatabase fx, Guid org, Guid transfer) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.stock_transfer WHERE id = @t", ("t", transfer)));
}
