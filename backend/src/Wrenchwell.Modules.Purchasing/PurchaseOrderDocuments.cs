using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// The purchase order view, the print view and the single-order CSV (spec 6.6, RS4: no PDF library, no email): the print view is a
/// self-contained HTML document (the LabelDocuments approach: every value HTML-encoded, no script, nothing loaded from anywhere) in
/// states Approved, Sent, Partially received and Received; prices and totals only for holders of purchasing.order at the site; no
/// approver names. Both write purchasing.export.created (kind print / csv_po).
/// </summary>
public sealed partial class PurchaseOrderService
{
    private sealed record DocLine(PurchaseOrderLine Line, string? PartNumber, string? VendorPartNumber, string? UnitCode, string? WorkOrderNumber);

    public async Task<PrintDocument> PrintAsync(Guid id, CancellationToken ct)
    {
        var po = await VisibleAsync(id, ct);
        if (!PurchaseOrderStates.Printable.Contains(po.State))
            throw new CodedException(409, PurchasingErrors.PrintNotAvailable, "The print view is available once the order is approved.");
        var prices = await access.HasForSiteAsync(Actions.Order, po.SiteId, ct);
        var lines = await DocLinesAsync(po, ct);
        var vendor = await db.Set<Vendor>().AsNoTracking().SingleAsync(v => v.Id == po.VendorId, ct);
        var contact = await db.Set<VendorContact>().AsNoTracking().Where(c => c.VendorId == vendor.Id && c.IsPrimary && c.RemovedAt == null).Select(c => c.Name).FirstOrDefaultAsync(ct);
        var org = await db.Set<Organization>().AsNoTracking().Where(o => o.Id == po.OrgId).Select(o => o.Name).SingleOrDefaultAsync(ct) ?? string.Empty;
        var site = await db.Set<Site>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == po.SiteId, ct);
        var siteName = (await lookups.SiteNamesAsync([po.SiteId], ct)).GetValueOrDefault(po.SiteId);
        var room = await db.Set<StockLocation>().AsNoTracking().Where(s => s.Id == po.ShipToStoreroomId).Select(s => s.Code).SingleAsync(ct);
        var html = Html(po, org, vendor.Name, contact, siteName, room, site, lines, prices);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.ExportCreated, PurchasingEntityTypes.Export, Ids.New(), null,
            new { kind = PurchasingEventKinds.Print, orderId = po.Id, order = po.Number, revisionNo = po.RevisionNo, rowCount = lines.Count, prices }, null, po.SiteId), ct);
        return new PrintDocument("text/html; charset=utf-8", html);
    }

    /// <summary>The single-order CSV (Run 6 R3a, CO-R6-6: streamed through the writer after its event is committed; bounded by the order's lines).</summary>
    public async Task<CsvStream> CsvAsync(Guid id, CancellationToken ct)
    {
        var po = await VisibleAsync(id, ct);
        var prices = await access.HasForSiteAsync(Actions.Order, po.SiteId, ct);
        var lines = await DocLinesAsync(po, ct);
        IReadOnlyList<string> header = prices
            ? ["Purchase order", "Line", "Part number", "Vendor part number", "Description", "Quantity", "Unit", "Unit price (USD)", "Line total (USD)", "Expected date", "Received", "Open"]
            : ["Purchase order", "Line", "Part number", "Vendor part number", "Description", "Quantity", "Unit", "Expected date", "Received", "Open"];
        var rows = lines.Select(d => prices
            ? (IReadOnlyList<object?>)[po.Number, d.Line.LineNo, d.PartNumber, d.VendorPartNumber, d.Line.Description, d.Line.QuantityOrdered, d.UnitCode, d.Line.UnitPriceUsd, d.Line.AmountUsd,
                d.Line.ExpectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), d.Line.ReceivedQty, Math.Max(0m, OpenQty(d.Line))]
            : [po.Number, d.Line.LineNo, d.PartNumber, d.VendorPartNumber, d.Line.Description, d.Line.QuantityOrdered, d.UnitCode,
                d.Line.ExpectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), d.Line.ReceivedQty, Math.Max(0m, OpenQty(d.Line))]);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.ExportCreated, PurchasingEntityTypes.Export, Ids.New(), null,
            new { kind = PurchasingEventKinds.CsvPo, orderId = po.Id, order = po.Number, rowCount = lines.Count, prices }, null, po.SiteId), ct);
        return await ExportPlan.StreamAsync(db, $"{po.Number}.csv", header, CsvStream.FromList(rows.ToList()), ct, rules: new RuleLookup(db, clock));
    }

    private async Task<List<DocLine>> DocLinesAsync(PurchaseOrder po, CancellationToken ct)
    {
        var lines = (await LinesAsync(po.Id, ct)).Where(l => !l.Cancelled).ToList();
        var partIds = lines.Where(l => l.PartId != null).Select(l => l.PartId!.Value).Distinct().ToList();
        var parts = await db.Set<Part>().AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var vendorNumbers = await db.Set<PartSupplierNumber>().AsNoTracking().Where(s => partIds.Contains(s.PartId) && s.VendorId == po.VendorId && s.RetiredAt == null)
            .ToListAsync(ct);
        var unitIds = lines.Select(l => l.PurchaseUnitId).Concat(parts.Values.Select(p => (Guid?)p.BaseUnitId)).Where(u => u != null).Select(u => u!.Value).Distinct().ToList();
        var units = await db.Set<UnitOfMeasure>().AsNoTracking().Where(u => unitIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Code, ct);
        var woIds = lines.Where(l => l.WorkOrderId != null).Select(l => l.WorkOrderId!.Value).Distinct().ToList();
        var wos = await db.Set<WorkOrder>().AsNoTracking().Where(w => woIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Number, ct);
        return lines.Select(l =>
        {
            var part = l.PartId is { } pid ? parts.GetValueOrDefault(pid) : null;
            var unit = l.PurchaseUnitId ?? part?.BaseUnitId;
            return new DocLine(l, part?.PartNumber, vendorNumbers.FirstOrDefault(s => s.PartId == l.PartId)?.SupplierPartNumber, unit is { } u ? units.GetValueOrDefault(u) : null,
                l.WorkOrderId is { } w ? wos.GetValueOrDefault(w) : null);
        }).ToList();
    }

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);

    private static string Money(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Qty(decimal v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    private static string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Html(PurchaseOrder po, string org, string vendor, string? contact, string? siteName, string room, Site? site, IReadOnlyList<DocLine> lines, bool prices)
    {
        var title = po.RevisionNo > 0 ? $"{po.Number} revision {po.RevisionNo}" : po.Number;
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Purchase order ").Append(H(title)).Append("</title><style>")
          .Append("@page{size:auto;margin:15mm}*{box-sizing:border-box}body{margin:0;font-family:Arial,Helvetica,sans-serif;color:#000;background:#fff;font-size:10pt}")
          .Append("h1{font-size:16pt;margin:0 0 2mm}table{width:100%;border-collapse:collapse;margin-top:4mm}th,td{border:0.2mm solid #000;padding:1.5mm;text-align:left;vertical-align:top}")
          .Append("td.n,th.n{text-align:right}.meta{display:flex;gap:10mm;flex-wrap:wrap}.meta div{min-width:50mm}.rev{font-weight:700}")
          .Append("</style></head><body>");
        sb.Append("<h1>Purchase order ").Append(H(po.Number)).Append("</h1>");
        if (po.RevisionNo > 0) sb.Append("<p class=\"rev\">Revision ").Append(po.RevisionNo.ToString(CultureInfo.InvariantCulture)).Append("</p>");
        sb.Append("<div class=\"meta\"><div><strong>From</strong><br>").Append(H(org)).Append("</div>")
          .Append("<div><strong>Vendor</strong><br>").Append(H(vendor));
        if (contact is not null) sb.Append("<br>Attention: ").Append(H(contact));
        sb.Append("</div><div><strong>Ship to</strong><br>").Append(H(siteName)).Append(", storeroom ").Append(H(room));
        if (site is not null)
        {
            sb.Append("<br>").Append(H(site.AddressLine1));
            if (site.AddressLine2 is not null) sb.Append("<br>").Append(H(site.AddressLine2));
            sb.Append("<br>").Append(H(string.Join(" ", new[] { site.PostalCode, site.City, site.Region }.Where(x => !string.IsNullOrWhiteSpace(x))))).Append("<br>").Append(H(site.Country));
        }

        sb.Append("</div><div><strong>Date</strong><br>").Append(H(Day(DateOnly.FromDateTime((po.ApprovedAt ?? po.CreatedAt).UtcDateTime))))
          .Append("<br><strong>Terms</strong><br>").Append(H(po.PaymentTermsSnapshot)).Append("</div></div>");
        sb.Append("<table><thead><tr><th>Line</th><th>Part number</th><th>Vendor part number</th><th>Description</th><th class=\"n\">Quantity</th><th>Unit</th>");
        if (prices) sb.Append("<th class=\"n\">Unit price (USD)</th>");
        sb.Append("<th>Expected</th>");
        if (prices) sb.Append("<th class=\"n\">Line total (USD)</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var d in lines)
        {
            sb.Append("<tr><td>").Append(d.Line.LineNo.ToString(CultureInfo.InvariantCulture)).Append("</td><td>").Append(H(d.PartNumber)).Append("</td><td>")
              .Append(H(d.VendorPartNumber)).Append("</td><td>").Append(H(d.Line.Description)).Append("</td><td class=\"n\">").Append(Qty(d.Line.QuantityOrdered))
              .Append("</td><td>").Append(H(d.UnitCode)).Append("</td>");
            if (prices) sb.Append("<td class=\"n\">").Append(d.Line.UnitPriceUsd.ToString("0.00##", CultureInfo.InvariantCulture)).Append("</td>");
            sb.Append("<td>").Append(H(Day(d.Line.ExpectedDate ?? po.ExpectedDate))).Append("</td>");
            if (prices) sb.Append("<td class=\"n\">").Append(Money(d.Line.AmountUsd)).Append("</td>");
            sb.Append("</tr>");
        }

        sb.Append("</tbody>");
        if (prices) sb.Append("<tfoot><tr><th colspan=\"8\" class=\"n\">Total (USD)</th><th class=\"n\">").Append(Money(po.TotalUsd)).Append("</th></tr></tfoot>");
        sb.Append("</table>");
        if (po.Notes is not null) sb.Append("<p><strong>Notes</strong><br>").Append(H(po.Notes)).Append("</p>");
        var orders = lines.Where(l => l.WorkOrderNumber is not null).Select(l => l.WorkOrderNumber!).Distinct().ToList();
        if (orders.Count > 0) sb.Append("<p><strong>Linked work orders</strong><br>").Append(H(string.Join(", ", orders))).Append("</p>");
        sb.Append("</body></html>");
        return sb.ToString();
    }

    // ------------------------------------------------------------------ the view

    internal async Task<PurchaseOrderView> ViewAsync(PurchaseOrder po, CancellationToken ct)
    {
        var docLines = await DocLinesAsync(po, ct);
        var all = await LinesAsync(po.Id, ct);
        var held = await (from l in db.Set<PoReceiptLine>().AsNoTracking()
                          join r in db.Set<PoReceipt>() on l.PoReceiptId equals r.Id
                          where r.PurchaseOrderId == po.Id && l.State == ReceiptLineStates.Held && l.PurchaseOrderLineId != null
                          select new { LineId = l.PurchaseOrderLineId!.Value, l.Quantity }).ToListAsync(ct);
        var vendor = await db.Set<Vendor>().AsNoTracking().SingleAsync(v => v.Id == po.VendorId, ct);
        var req = await db.Set<Requisition>().AsNoTracking().Where(r => r.Id == po.RequisitionId).Select(r => r.Number).SingleAsync(ct);
        var room = await db.Set<StockLocation>().AsNoTracking().Where(s => s.Id == po.ShipToStoreroomId).Select(s => s.Code).SingleAsync(ct);
        var revisions = await db.Set<PurchaseOrderRevision>().AsNoTracking().Where(r => r.PurchaseOrderId == po.Id).OrderBy(r => r.RevisionNo).ToListAsync(ct);
        var sends = await db.Set<PurchaseOrderSendRecord>().AsNoTracking().Where(s => s.PurchaseOrderId == po.Id).OrderBy(s => s.SentAt).ToListAsync(ct);
        var names = await lookups.UserNamesAsync(revisions.Select(r => (Guid?)r.ChangedBy).Concat(sends.Select(s => (Guid?)s.SentBy)).Append(po.ApprovedBy), ct);
        var insuranceStatus = (await lookups.InsuranceAsync([vendor.Id], await lookups.TodayAtSiteAsync(po.SiteId, ct), ct))[vendor.Id].Status;
        var receipts = await ReceiptRowsAsync(po.Id, ct);
        var prices = await access.SeesOrderPricesAsync(po.SiteId, ct); // K250
        var lineViews = all.Select(l =>
        {
            var d = docLines.FirstOrDefault(x => x.Line.Id == l.Id);
            return new PoLineView(l.Id, l.LineNo, l.RequisitionLineId, l.PartId, d?.PartNumber, d?.VendorPartNumber, l.Description, l.QuantityOrdered, l.PurchaseUnitId, d?.UnitCode,
                l.ConversionFactor, prices ? l.UnitPriceUsd : null, prices ? l.AmountUsd : null, l.ExpectedDate, l.WorkOrderId, l.StoreroomId, l.ReceivedQty, l.ShortClosedQty, l.ShortCloseReason,
                Math.Max(0m, OpenQty(l)), held.Where(h => h.LineId == l.Id).Sum(h => h.Quantity), l.Cancelled);
        }).ToList();
        var lastSent = sends.Count == 0 ? (int?)null : sends.Max(s => s.RevisionNo);
        var unsent = po.State is PurchaseOrderStates.Sent or PurchaseOrderStates.PartiallyReceived or PurchaseOrderStates.Received && lastSent < po.RevisionNo;
        var (allowed, blocked) = await AllowedAsync(po, held.Count, receipts.Count, ct);
        return new PurchaseOrderView(po.Id, po.Number, po.State, vendor.Id, vendor.Name, insuranceStatus, po.RequisitionId, req, po.ShipToStoreroomId, room, po.SiteId,
            (await lookups.SiteNamesAsync([po.SiteId], ct)).GetValueOrDefault(po.SiteId), po.RevisionNo, prices ? po.ApprovedTotalUsd ?? 0m : null, prices ? po.TotalUsd : null, po.ExpectedDate,
            po.PaymentTermsSnapshot, po.Notes, po.InsuranceOverrideReason, po.ApprovedBy is { } ab ? names.GetValueOrDefault(ab) : null, po.ApprovedAt, po.SentAt, po.SentMethod,
            unsent, po.CancelReason, po.CloseNote, po.ClosedAt, po.CancelledAt, lineViews,
            revisions.Select(r => new PoRevisionView(r.RevisionNo, r.Reason, names.GetValueOrDefault(r.ChangedBy), r.ChangedAt, prices ? r.TotalBeforeUsd : null,
                prices ? r.TotalAfterUsd : null, Snapshot(r.Before, prices), Snapshot(r.After, prices))).ToList(), // S1: no price in a revision for a view-only caller
            sends.Select(s => new PoSendView(s.RevisionNo, s.Method, s.Reference, names.GetValueOrDefault(s.SentBy), s.SentAt)).ToList(),
            receipts, allowed, blocked, po.RowVersion)
        {
            InvoiceSummary = prices ? await PurchaseOrderInvoiceService.SummaryAsync(db, po.Id, ct) : null, // Run 16 R2 (INV-25b, RS2)
        };
    }

    /// <summary>
    /// S1 (K250): a revision snapshot as the caller may see it: whole for a caller with order prices, else a typed price-less projection.
    /// Run 6 CO-R6-3 RF-D7: an ALLOW-LIST of the members a view-only caller may see (the line identity, quantity, expected date and
    /// cancel flag) replaces the key-name heuristic, so a future member such as a cost or a rate is dropped by default. RF-D8: the
    /// projection is converted to an element once (no re-serialise and re-parse).
    /// </summary>
    private static System.Text.Json.JsonElement? Snapshot(string? json, bool prices)
    {
        if (prices || json is null) return PurchasingText.Json(json);
        var node = System.Text.Json.Nodes.JsonNode.Parse(json);
        if (node is null) return null;
        return System.Text.Json.JsonSerializer.SerializeToElement(PriceLess(node));
    }

    private static readonly HashSet<string> PriceLessMembers = new(StringComparer.Ordinal) { "lines", "id", "lineNo", "quantityOrdered", "expectedDate", "cancelled" };

    private static System.Text.Json.Nodes.JsonNode? PriceLess(System.Text.Json.Nodes.JsonNode? node) => node switch
    {
        System.Text.Json.Nodes.JsonObject o => new System.Text.Json.Nodes.JsonObject(o.Where(p => PriceLessMembers.Contains(p.Key))
            .Select(p => KeyValuePair.Create(p.Key, PriceLess(p.Value)))),
        System.Text.Json.Nodes.JsonArray a => new System.Text.Json.Nodes.JsonArray(a.Select(PriceLess).ToArray()),
        null => null,
        _ => node.DeepClone(),
    };

    private async Task<List<ReceiptListRow>> ReceiptRowsAsync(Guid orderId, CancellationToken ct)
    {
        var rows = await db.Set<PoReceipt>().AsNoTracking().Where(r => r.PurchaseOrderId == orderId).OrderBy(r => r.ReceivedAt).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var lines = await db.Set<PoReceiptLine>().AsNoTracking().Where(l => ids.Contains(l.PoReceiptId)).Select(l => new { l.PoReceiptId, l.State }).ToListAsync(ct);
        var names = await lookups.UserNamesAsync(rows.Select(r => (Guid?)r.ReceivedBy), ct);
        return rows.Select(r => new ReceiptListRow(r.Id, r.Number, r.Kind, r.PurchaseOrderId, null, null, r.SiteId, names.GetValueOrDefault(r.ReceivedBy), r.ReceivedAt,
            lines.Count(l => l.PoReceiptId == r.Id), lines.Count(l => l.PoReceiptId == r.Id && l.State == ReceiptLineStates.Held), r.PackingSlipRef)).ToList();
    }

    /// <summary>The actions the caller may take now and, for the main disabled ones, the reason shown next to the control.</summary>
    private async Task<(IReadOnlyList<string>, IReadOnlyDictionary<string, string>)> AllowedAsync(PurchaseOrder po, int heldLines, int receiptCount, CancellationToken ct)
    {
        var order = await access.HasForSiteAsync(Actions.Order, po.SiteId, ct);
        var receive = await access.HasForSiteAsync(Actions.Receive, po.SiteId, ct);
        var list = new List<string>();
        var blocked = new Dictionary<string, string>();
        if (PurchaseOrderStates.Printable.Contains(po.State)) list.Add("print");
        list.Add("csv");
        if (!order) blocked["approve"] = "Needs the purchase order permission at this site";
        switch (po.State)
        {
            case PurchaseOrderStates.Draft when order:
                list.Add("edit");
                if (po.CreatedBy == access.ActorId) blocked["approve"] = "You created this purchase order; another person must approve it."; // K256: the view matches the server refusal
                else if (po.TotalUsd <= (po.ApprovedTotalUsd ?? 0m)) list.Add("approve");
                else blocked["approve"] = "The total is above the approved requisition amount";
                break;
            case PurchaseOrderStates.Approved when order:
                list.Add("send");
                break;
            case PurchaseOrderStates.Sent or PurchaseOrderStates.PartiallyReceived:
                if (order) list.AddRange(["send", "revise", "short_close"]);
                if (receive) list.Add("receive");
                break;
            case PurchaseOrderStates.Received:
                if (receive) list.Add("receive");
                if (order && heldLines == 0) list.Add("close");
                else if (heldLines > 0) blocked["close"] = "Decide the held receipt lines first";
                break;
            case PurchaseOrderStates.Draft or PurchaseOrderStates.Approved when receive:
                blocked["receive"] = "Record the send first";
                break;
        }

        if (po.State is PurchaseOrderStates.Draft or PurchaseOrderStates.Approved or PurchaseOrderStates.Sent && order)
        {
            if (receiptCount == 0) list.Add("cancel");
            else blocked["cancel"] = "Goods were received on this order";
        }

        // Run 16 R2 (INV-25d): record an invoice (purchasing.order at the site); a closed order accepts a late invoice (RC1); draft and cancelled do not
        if (order)
        {
            if (po.State is PurchaseOrderStates.Draft) blocked["record_invoice"] = "Approve the order first; an invoice is recorded on an approved, sent, received or closed order";
            else if (po.State is PurchaseOrderStates.Cancelled) blocked["record_invoice"] = "The order is cancelled; no invoice is recorded on it";
            else list.Add("record_invoice");
        }

        if (po.State is PurchaseOrderStates.Closed or PurchaseOrderStates.Cancelled) blocked["all"] = $"The order is {po.State}";
        return (list, blocked);
    }
}
