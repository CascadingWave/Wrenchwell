using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// Run 5 R4 purchasing exports (INV-33; Functional Spec Purchasing v1 section 11; fork K234): vendors, purchase orders (one row per line),
/// requisitions and receipts (one row per receipt line). Each needs purchasing.export (the route); site-scoped records only at the caller's
/// export sites (purchasing.view intersected with purchasing.export). Vendor contact email and phone only for a caller who also holds
/// purchasing.edit; the tax id never. Prices only for holders of purchasing.order at the record's site (the column is in the file when the
/// caller holds it at any export site; a row at another site leaves it empty). Run 6 R3a (CO-R6-6, <see cref="ExportPlan"/>): a site filter
/// outside the caller's export sites is 404 (K314); counted and capped (purchasing.export max_rows) before the first byte; ONE
/// purchasing.export.created with the report, the filter and the row count (never a row) committed before streaming; the rows streamed by
/// CsvStreamWriter with every lookup a join or subquery of the one query.
/// </summary>
public sealed class PurchasingExports(AppDbContext db, PurchasingAccess access, PurchasingLookups lookups, IAuditWriter audit, RuleLookup rules)
{
    public async Task<CsvStream> VendorsAsync(string? status, CancellationToken ct)
    {
        var sites = await SitesAsync(ct);
        var contacts = await access.HasAllSitesAsync(Actions.Edit, ct); // Gate 4 (K262): vendors are organization-wide; the same all-sites edit gate as the tax id
        var q = db.Set<Vendor>().AsNoTracking();
        var state = string.IsNullOrWhiteSpace(status) ? VendorStates.Active : status.Trim();
        if (state != "all") q = q.Where(v => v.Status == state);
        var count = await q.CountAsync(ct);
        var max = await CapAsync(count, ct);
        var today = lookups.TodayUtc;
        var open = PurchaseOrderStates.Open;
        var rows = q.OrderBy(v => v.NameKey).ThenBy(v => v.Id).Select(v => new
        {
            v.Name, v.Status, v.PaymentTerms,
            InsuranceExpires = db.Set<VendorInsuranceCertificate>().Where(c => c.VendorId == v.Id && c.SupersededAt == null).Max(c => (DateOnly?)c.ExpiresOn),
            Contact = db.Set<VendorContact>().Where(c => c.VendorId == v.Id && c.IsPrimary && c.RemovedAt == null).OrderBy(c => c.Id).Select(c => c.Name).FirstOrDefault(),
            Email = db.Set<VendorContact>().Where(c => c.VendorId == v.Id && c.IsPrimary && c.RemovedAt == null).OrderBy(c => c.Id).Select(c => c.Email).FirstOrDefault(),
            Phone = db.Set<VendorContact>().Where(c => c.VendorId == v.Id && c.IsPrimary && c.RemovedAt == null).OrderBy(c => c.Id).Select(c => c.Phone).FirstOrDefault(),
            Parts = db.Set<PartVendor>().Count(l => l.VendorId == v.Id && l.Active),
            OpenOrders = db.Set<PurchaseOrder>().Count(o => o.VendorId == v.Id && open.Contains(o.State) && (sites == null || sites.Contains(o.SiteId))),
        });
        List<string> header = ["Vendor", "Status", "Payment terms", "Insurance status", "Insurance expires on", "Primary contact"];
        if (contacts) header.AddRange(["Contact email", "Contact phone"]);
        header.AddRange(["Parts supplied", "Open orders (your sites)"]);
        await AuditAsync("vendors", new { status = state, contacts, sites = SitesText(sites) }, count, ct);
        return await ExportPlan.StreamAsync(db, "vendors.csv", header, ExportPlan.Rows(rows, v =>
        {
            var insurance = v.InsuranceExpires is not { } e ? InsuranceStatuses.None : e >= today ? InsuranceStatuses.Current : InsuranceStatuses.Expired;
            List<object?> cells = [v.Name, v.Status, v.PaymentTerms, insurance, v.InsuranceExpires, v.Contact];
            if (contacts) cells.AddRange([v.Email, v.Phone]);
            cells.AddRange([v.Parts, v.OpenOrders]);
            return cells;
        }, ct, max), ct, rules: rules);
    }

    public async Task<CsvStream> OrdersAsync(string? state, Guid? vendorId, Guid? siteId, CancellationToken ct)
    {
        var sites = await SitesAsync(ct);
        await ExportPlan.EnsureSiteInViewAsync(db, siteId, sites, ct); // K314: another organization's or a not-visible site is 404, never an empty file
        var priceSites = await PriceSitesAsync(ct);
        var q = from l in db.Set<PurchaseOrderLine>().AsNoTracking()
                join o in db.Set<PurchaseOrder>() on l.PurchaseOrderId equals o.Id
                join v in db.Set<Vendor>() on o.VendorId equals v.Id
                join room in db.Set<StockLocation>() on o.ShipToStoreroomId equals room.Id
                join p in db.Set<Part>() on l.PartId equals (Guid?)p.Id into ps
                from p in ps.DefaultIfEmpty()
                select new { l, o, Vendor = v.Name, Room = room.Code, PartNumber = p == null ? null : p.PartNumber, BaseUnitId = p == null ? (Guid?)null : p.BaseUnitId };
        if (sites is not null) q = q.Where(x => sites.Contains(x.o.SiteId));
        if (!string.IsNullOrWhiteSpace(state)) { var s = state.Trim(); q = q.Where(x => x.o.State == s); }
        if (vendorId is { } vid) q = q.Where(x => x.o.VendorId == vid);
        if (siteId is { } sid) q = q.Where(x => x.o.SiteId == sid);
        var count = await q.CountAsync(ct);
        var max = await CapAsync(count, ct);
        var rows = q.OrderBy(x => x.o.Number).ThenBy(x => x.l.LineNo).Select(x => new
        {
            x.l, x.o, x.Vendor, x.Room, x.PartNumber,
            Site = db.Set<LocationNode>().Where(n => n.Id == x.o.SiteId).Select(n => n.Name).FirstOrDefault(),
            Unit = db.Set<UnitOfMeasure>().Where(u => u.Id == (x.l.PurchaseUnitId ?? x.BaseUnitId)).Select(u => u.Code).FirstOrDefault(),
        });
        var prices = priceSites is null || (sites is null ? priceSites.Count > 0 : sites.Any(priceSites.Contains));
        List<string> header = ["Purchase order", "State", "Revision", "Vendor", "Site", "Ship to", "Order expected date", "Line", "Part number", "Description", "Quantity", "Unit"];
        if (prices) header.AddRange(["Unit price (USD)", "Line amount (USD)"]);
        header.AddRange(["Line expected date", "Received", "Short-closed", "Open", "Cancelled"]);
        await AuditAsync("purchase_orders", new { state, vendorId, siteId, prices, sites = SitesText(sites) }, count, ct);
        return await ExportPlan.StreamAsync(db, "purchase-orders.csv", header, ExportPlan.Rows(rows, r =>
        {
            List<object?> cells = [r.o.Number, r.o.State, r.o.RevisionNo, r.Vendor, r.Site, r.Room, r.o.ExpectedDate, r.l.LineNo, r.PartNumber, r.l.Description,
                r.l.QuantityOrdered, r.Unit];
            if (prices)
            {
                var show = priceSites is null || priceSites.Contains(r.o.SiteId);
                cells.AddRange([show ? r.l.UnitPriceUsd : null, show ? r.l.AmountUsd : null]);
            }

            var openQty = r.l.Cancelled ? 0m : Math.Max(0m, r.l.QuantityOrdered - r.l.ReceivedQty - r.l.ShortClosedQty);
            cells.AddRange([r.l.ExpectedDate, r.l.ReceivedQty, r.l.ShortClosedQty, openQty, r.l.Cancelled]);
            return cells;
        }, ct, max), ct, rules: rules);
    }

    public async Task<CsvStream> RequisitionsAsync(string? state, Guid? siteId, Guid? vendorId, CancellationToken ct)
    {
        var sites = await SitesAsync(ct);
        await ExportPlan.EnsureSiteInViewAsync(db, siteId, sites, ct); // K314
        var q = from r in db.Set<Requisition>().AsNoTracking()
                join v in db.Set<Vendor>() on r.VendorId equals (Guid?)v.Id into vs
                from v in vs.DefaultIfEmpty()
                select new { r, Vendor = v == null ? null : v.Name };
        if (sites is not null) q = q.Where(x => sites.Contains(x.r.SiteId));
        if (!string.IsNullOrWhiteSpace(state)) { var s = state.Trim(); q = q.Where(x => x.r.State == s); }
        if (siteId is { } sid) q = q.Where(x => x.r.SiteId == sid);
        if (vendorId is { } vid) q = q.Where(x => x.r.VendorId == vid);
        var count = await q.CountAsync(ct);
        var max = await CapAsync(count, ct);
        // G4 CSE-R5-41 (K250): the estimated total only to the requester and to holders of purchasing.create, approve or order at the site;
        // the column is in the file when the caller could see at least one row's figure (asked of the database), a row the caller may not see stays empty
        var me = access.ActorId;
        var estimateSites = Union(Union(await access.SitesAsync(Actions.Create, ct), await access.SitesAsync(Actions.Approve, ct)), await access.SitesAsync(Actions.Order, ct));
        bool SeesEstimate(Guid requester, Guid site) => access.IsSystem || requester == me || estimateSites is null || estimateSites.Contains(site);
        var estimates = access.IsSystem || estimateSites is null
            ? count > 0
            : await q.AnyAsync(x => x.r.RequesterUserId == me || estimateSites.Contains(x.r.SiteId), ct);
        var rows = q.OrderBy(x => x.r.Number).ThenBy(x => x.r.Id).Select(x => new
        {
            x.r, x.Vendor,
            Site = db.Set<LocationNode>().Where(n => n.Id == x.r.SiteId).Select(n => n.Name).FirstOrDefault(),
            Requester = db.Set<AppUser>().Where(u => u.Id == x.r.RequesterUserId).Select(u => u.FullName).FirstOrDefault(),
            Lines = db.Set<RequisitionLine>().Count(l => l.RequisitionId == x.r.Id && l.RemovedAt == null),
        });
        List<string> header = ["Requisition", "Kind", "Source", "State", "Site", "Vendor", "Requester", "Required by", "Lines"];
        if (estimates) header.Add("Estimated total (USD)");
        header.AddRange(["Created at (UTC)", "Submitted at (UTC)", "Approved at (UTC)", "Ordered at (UTC)"]);
        await AuditAsync("requisitions", new { state, siteId, vendorId, estimates, sites = SitesText(sites) }, count, ct);
        return await ExportPlan.StreamAsync(db, "requisitions.csv", header, ExportPlan.Rows(rows, x =>
        {
            List<object?> cells = [x.r.Number, x.r.Kind, x.r.Source, x.r.State, x.Site, x.Vendor, x.Requester, x.r.RequiredBy, x.Lines];
            if (estimates) cells.Add(SeesEstimate(x.r.RequesterUserId, x.r.SiteId) ? x.r.TotalUsd : null);
            cells.AddRange([x.r.CreatedAt, x.r.SubmittedAt, x.r.ApprovedAt, x.r.OrderedAt]);
            return cells;
        }, ct, max), ct, rules: rules);
    }

    public async Task<CsvStream> ReceiptsAsync(Guid? orderId, Guid? vendorId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var sites = await SitesAsync(ct);
        var priceSites = await PriceSitesAsync(ct);
        var q = from l in db.Set<PoReceiptLine>().AsNoTracking()
                join r in db.Set<PoReceipt>() on l.PoReceiptId equals r.Id
                join o in db.Set<PurchaseOrder>() on r.PurchaseOrderId equals (Guid?)o.Id into os
                from o in os.DefaultIfEmpty()
                join v in db.Set<Vendor>() on o.VendorId equals v.Id into vs
                from v in vs.DefaultIfEmpty()
                join p in db.Set<Part>() on l.PartId equals (Guid?)p.Id into ps
                from p in ps.DefaultIfEmpty()
                join b in db.Set<StockLocation>() on l.BinId equals (Guid?)b.Id into bs
                from b in bs.DefaultIfEmpty()
                select new
                {
                    l, r, Order = o == null ? null : o.Number, VendorId = v == null ? (Guid?)null : v.Id, Vendor = v == null ? null : v.Name,
                    PartNumber = p == null ? null : p.PartNumber, Bin = b == null ? null : b.Code,
                };
        if (sites is not null) q = q.Where(x => sites.Contains(x.r.SiteId));
        if (orderId is { } oid) q = q.Where(x => x.r.PurchaseOrderId == oid);
        if (vendorId is { } vid) q = q.Where(x => x.VendorId == vid);
        if (from is { } f) q = q.Where(x => x.r.ReceivedAt >= f);
        if (to is { } t) q = q.Where(x => x.r.ReceivedAt < t);
        var count = await q.CountAsync(ct);
        var max = await CapAsync(count, ct);
        var rows = q.OrderBy(x => x.r.ReceivedAt).ThenBy(x => x.r.Number).ThenBy(x => x.l.LineNo).Select(x => new
        {
            x.l, x.r, x.Order, x.Vendor, x.PartNumber, x.Bin,
            Site = db.Set<LocationNode>().Where(n => n.Id == x.r.SiteId).Select(n => n.Name).FirstOrDefault(),
            ReceivedBy = db.Set<AppUser>().Where(u => u.Id == x.r.ReceivedBy).Select(u => u.FullName).FirstOrDefault(),
        });
        var prices = priceSites is null || (sites is null ? priceSites.Count > 0 : sites.Any(priceSites.Contains));
        List<string> header = ["Receipt", "Receipt kind", "Purchase order", "Vendor", "Site", "Received at (UTC)", "Received by", "Packing slip", "Line", "Part number", "Line kind",
            "Quantity", "Base quantity", "Bin", "State", "Hold reason"];
        if (prices) header.AddRange(["Received unit price (USD)", "Ordered unit price (USD)"]);
        await AuditAsync("receipts", new { orderId, vendorId, from, to, prices, sites = SitesText(sites) }, count, ct);
        return await ExportPlan.StreamAsync(db, "receipts.csv", header, ExportPlan.Rows(rows, x =>
        {
            List<object?> cells = [x.r.Number, x.r.Kind, x.Order, x.Vendor, x.Site, x.r.ReceivedAt, x.ReceivedBy, x.r.PackingSlipRef, x.l.LineNo, x.PartNumber, x.l.Kind,
                x.l.Quantity, x.l.BaseQuantity, x.Bin, x.l.State, x.l.HoldReason];
            if (prices)
            {
                var show = priceSites is null || priceSites.Contains(x.r.SiteId);
                cells.AddRange([show ? x.l.ReceivedUnitPriceUsd : null, show ? x.l.OrderedUnitPriceUsd : null]);
            }

            return cells;
        }, ct, max), ct, rules: rules);
    }

    /// <summary>The caller's export sites: purchasing.view intersected with purchasing.export (null = every site).</summary>
    private async Task<IReadOnlySet<Guid>?> SitesAsync(CancellationToken ct)
    {
        var view = await access.SitesAsync(Actions.View, ct);
        var export = await access.SitesAsync(Actions.Export, ct);
        return view is null ? export : export is null ? view : view.Where(export.Contains).ToHashSet();
    }

    /// <summary>K250: prices on order and receipt rows go to holders of purchasing.order or purchasing.approve at the record's site (null = every site).</summary>
    private async Task<IReadOnlySet<Guid>?> PriceSitesAsync(CancellationToken ct) =>
        Union(await access.SitesAsync(Actions.Order, ct), await access.SitesAsync(Actions.Approve, ct));

    private static IReadOnlySet<Guid>? Union(IReadOnlySet<Guid>? a, IReadOnlySet<Guid>? b) => a is null || b is null ? null : a.Union(b).ToHashSet();

    /// <summary>
    /// G4 CSE-R5-20 (K253): the row cap of every purchasing export (rule purchasing.export max_rows, orchestrator default 50000 to confirm), counted
    /// before anything is read into memory; above it 422 export_too_large (nothing is written).
    /// </summary>
    private async Task<int> CapAsync(int rowCount, CancellationToken ct)
    {
        var max = await rules.IntAsync(ExportRuleSet, ExportMaxRows, ct);
        if (rowCount > max)
            throw SizeRefusal.ExportRows(rowCount, max, "Narrow the filter (state, site, vendor or dates) and export again."); // Run 7 ONB-R7-7 (RB-17)
        return max; // Run 7 CO-R7-2: also the LIMIT of the export's one read statement
    }

    public const string ExportRuleSet = "purchasing.export";
    public const string ExportMaxRows = "max_rows";
    public const string ExportTooLarge = "export_too_large";
    private static string SitesText(IReadOnlySet<Guid>? sites) => sites is null ? "all" : "export sites";

    private Task<AuditRef> AuditAsync(string report, object filter, int rowCount, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(PurchasingEvents.ExportCreated, PurchasingEntityTypes.Export, Ids.New(), null, new { report, filter, rowCount }), ct);
}
