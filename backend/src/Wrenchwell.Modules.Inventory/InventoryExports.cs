using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// Run 5 R4 inventory exports (INV-33; Functional Spec Inventory v1 section 15.4; fork K234; the StockService.OverrideReportCsvAsync pattern):
/// the part list, stock by part and bin, and the stock ledger. Each needs inventory.export (the route) and shows only rows at the caller's
/// export sites (inventory.view intersected with inventory.export; parts are organization-wide, their on-hand column counts only those sites).
/// Cost columns only with the same cost gate PartService uses (work_orders.view_costs). Run 6 R3a (CO-R6-6): every export follows
/// <see cref="ExportPlan"/>: count, cap (inventory.export max_rows) before the first byte, ONE inventory.export.created with the report, the
/// filter and the row count (never a row) committed before streaming, then the rows streamed by CsvStreamWriter (lookups joined into the one
/// query, so nothing is held in memory). The count sheet and calibration exports live with those services.
/// </summary>
public sealed class InventoryExports(AppDbContext db, InventoryAccess access, IAuditWriter audit, RuleLookup rules)
{
    private const string Entity = "export";

    public async Task<CsvStream> PartsAsync(string? status, Guid? categoryId, string? q, CancellationToken ct)
    {
        var sites = await ImportLookups.UsableSitesAsync(access, Actions.Export, ct);
        var costs = await CostsAtEverySiteAsync(sites, ct); // Run 7 CO-R7-7 (CSE-R6-45)
        var query = db.Set<Part>().AsNoTracking();
        var state = string.IsNullOrWhiteSpace(status) ? PartStates.Active : status.Trim();
        if (state != "all") query = query.Where(p => p.Status == state);
        if (categoryId is { } cat) query = query.Where(p => p.CategoryId == cat);
        if (!string.IsNullOrWhiteSpace(q)) { var t = q.Trim().ToLower(); query = query.Where(p => p.PartNumberKey.Contains(t) || p.Description.ToLower().Contains(t)); }
        var count = await query.CountAsync(ct);
        var max = await InventoryExportCap.EnsureAsync(rules, count, ct);
        var rows = from p in query
                   join u in db.Set<UnitOfMeasure>() on p.BaseUnitId equals u.Id
                   join v in db.Set<ConfigListValue>() on p.CategoryId equals v.Id into cats
                   from v in cats.DefaultIfEmpty()
                   join c in db.Set<PartCost>() on p.Id equals c.PartId into pcs
                   from c in pcs.DefaultIfEmpty()
                   orderby p.PartNumberKey
                   select new
                   {
                       p, Unit = u.Code, Category = v == null ? null : v.Label,
                       OnHand = (from b in db.Set<StockBalance>()
                                 join l in db.Set<StockLocation>() on b.BinId equals l.Id
                                 where b.PartId == p.Id && (sites == null || sites.Contains(l.SiteId))
                                 select (decimal?)b.OnHand).Sum() ?? 0m,
                       Avg = c == null ? null : c.AverageUnitCostUsd, Last = c == null ? null : c.LastReceiptUnitCostUsd,
                   };
        List<string> header = ["Part number", "Description", "Manufacturer", "Manufacturer part number", "Category", "Base unit", "Hazardous", "Shelf life (days)", "Criticality",
            "Count tier", "Short code", "Status", "On hand (your sites)"];
        if (costs) header.AddRange(["Average unit cost (USD)", "Last receipt unit cost (USD)"]);
        await AuditAsync("parts", new { status = state, categoryId, q, sites = SitesText(sites), costs }, count, ct);
        return await ExportPlan.StreamAsync(db, "parts.csv", header, ExportPlan.Rows(rows, r =>
        {
            List<object?> cells = [r.p.PartNumber, r.p.Description, r.p.Manufacturer, r.p.ManufacturerPartNumber, r.Category, r.Unit, r.p.Hazardous, r.p.ShelfLifeDays,
                r.p.CriticalityOverride ?? r.p.CriticalityDerived, r.p.CountTier, r.p.ShortCode, r.p.Status, r.OnHand];
            if (costs) cells.AddRange([r.Avg, r.Last]);
            return cells;
        }, ct, max), ct, rules: rules);
    }

    public async Task<CsvStream> StockAsync(Guid? storeroomId, Guid? partId, CancellationToken ct)
    {
        var sites = await ImportLookups.UsableSitesAsync(access, Actions.Export, ct);
        var costs = await CostsAtEverySiteAsync(sites, ct); // Run 7 CO-R7-7 (CSE-R6-45)
        var q = from b in db.Set<StockBalance>().AsNoTracking()
                join bin in db.Set<StockLocation>() on b.BinId equals bin.Id
                join room in db.Set<StockLocation>() on bin.ParentId equals room.Id
                join p in db.Set<Part>() on b.PartId equals p.Id
                join u in db.Set<UnitOfMeasure>() on p.BaseUnitId equals u.Id
                where b.OnHand != 0
                select new { b.PartId, p.PartNumber, p.PartNumberKey, p.Description, StoreroomId = room.Id, Storeroom = room.Code, Bin = bin.Code, bin.SiteId, b.OnHand, Unit = u.Code };
        if (sites is not null) q = q.Where(x => sites.Contains(x.SiteId));
        if (storeroomId is { } sid) q = q.Where(x => x.StoreroomId == sid);
        if (partId is { } pid) q = q.Where(x => x.PartId == pid);
        var count = await q.CountAsync(ct);
        var max = await InventoryExportCap.EnsureAsync(rules, count, ct);
        var rows = from x in q
                   join n in db.Set<LocationNode>() on x.SiteId equals n.Id into ns
                   from n in ns.DefaultIfEmpty()
                   join c in db.Set<PartCost>() on x.PartId equals c.PartId into pcs
                   from c in pcs.DefaultIfEmpty()
                   orderby x.PartNumberKey, x.Storeroom, x.Bin
                   select new { x, Site = n == null ? null : n.Name, Avg = c == null ? null : c.AverageUnitCostUsd };
        List<string> header = ["Part number", "Description", "Site", "Storeroom", "Bin", "On hand", "Unit"];
        if (costs) header.AddRange(["Average unit cost (USD)", "Value (USD)"]);
        await AuditAsync("stock_by_bin", new { storeroomId, partId, sites = SitesText(sites), costs }, count, ct);
        return await ExportPlan.StreamAsync(db, "stock-by-bin.csv", header, ExportPlan.Rows(rows, r =>
        {
            List<object?> cells = [r.x.PartNumber, r.x.Description, r.Site, r.x.Storeroom, r.x.Bin, r.x.OnHand, r.x.Unit];
            if (costs) cells.AddRange([r.Avg, r.Avg is { } a ? StockMath.LineCostUsd(r.x.OnHand, a) : null]);
            return cells;
        }, ct, max), ct, rules: rules);
    }

    public async Task<CsvStream> LedgerAsync(Guid? partId, Guid? storeroomId, string? kind, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var sites = await ImportLookups.UsableSitesAsync(access, Actions.Export, ct);
        var costs = await CostsAtEverySiteAsync(sites, ct); // Run 7 CO-R7-7 (CSE-R6-45)
        var q = from t in db.Set<StockTransaction>().AsNoTracking()
                join p in db.Set<Part>() on t.PartId equals p.Id
                join bin in db.Set<StockLocation>() on t.BinId equals bin.Id
                join room in db.Set<StockLocation>() on bin.ParentId equals room.Id
                join u in db.Set<UnitOfMeasure>() on p.BaseUnitId equals u.Id
                join usr in db.Set<AppUser>() on t.ActorUserId equals usr.Id into users
                from usr in users.DefaultIfEmpty()
                join w in db.Set<WorkOrder>() on t.WorkOrderId equals w.Id into orders
                from w in orders.DefaultIfEmpty()
                join rc in db.Set<ConfigListValue>() on t.ReasonCodeId equals rc.Id into reasons
                from rc in reasons.DefaultIfEmpty()
                select new
                {
                    t, p.PartNumber, StoreroomId = room.Id, Storeroom = room.Code, Bin = bin.Code, Unit = u.Code, User = usr == null ? null : usr.FullName,
                    Order = w == null ? null : w.Number, Reason = rc == null ? null : rc.Label,
                };
        if (sites is not null) q = q.Where(x => sites.Contains(x.t.SiteId));
        if (partId is { } pid) q = q.Where(x => x.t.PartId == pid);
        if (storeroomId is { } sid) q = q.Where(x => x.StoreroomId == sid);
        if (!string.IsNullOrWhiteSpace(kind)) { var k = kind.Trim(); q = q.Where(x => x.t.Kind == k); }
        if (from is { } f) q = q.Where(x => x.t.RecordedAt >= f);
        if (to is { } tt) q = q.Where(x => x.t.RecordedAt < tt);
        var count = await q.CountAsync(ct);
        var max = await InventoryExportCap.EnsureAsync(rules, count, ct);
        List<string> header = ["Recorded at (UTC)", "Kind", "Part number", "Storeroom", "Bin", "Quantity (base unit)", "Unit"];
        if (costs) header.Add("Unit cost (USD)");
        header.AddRange(["Reason code", "Reason", "Source", "Work order", "User", "Actor kind", "Negative override", "Reverses movement", "Movement id"]);
        if (costs) header.Add("Costing method"); // Run 16 R1 (INV-14c): the method the row was costed under, cost viewers only
        await AuditAsync("ledger", new { partId, storeroomId, kind, from, to, sites = SitesText(sites), costs }, count, ct);
        return await ExportPlan.StreamAsync(db, "stock-ledger.csv", header, ExportPlan.Rows(q.OrderBy(x => x.t.RecordedAt).ThenBy(x => x.t.Id), r =>
        {
            List<object?> cells = [r.t.RecordedAt, r.t.Kind, r.PartNumber, r.Storeroom, r.Bin, r.t.QuantityBase, r.Unit];
            if (costs) cells.Add(r.t.UnitCostUsd);
            cells.AddRange([r.t.ReasonCodeId is null ? null : r.Reason, r.t.ReasonText, r.t.SourceType, r.Order, r.User, r.t.ActorKind, r.t.NegativeOverride,
                r.t.ReversesTransactionId, r.t.Id]);
            if (costs) cells.Add(r.t.CostingMethod);
            return cells;
        }, ct, max), ct, rules: rules);
    }

    /// <summary>
    /// Run 7 CO-R7-7 (CSE-R6-45; ruling RS): an inventory export carries cost columns only when work_orders.view_costs covers EVERY site of
    /// the export (its export sites; null = every site of the organization, inactive included), the every-site rule of the report engine
    /// (ReportAccess); a holder at some of the sites gets the cost-free layout, not a refusal. On-screen cost reads are unchanged.
    /// </summary>
    private async Task<bool> CostsAtEverySiteAsync(IReadOnlySet<Guid>? exportSites, CancellationToken ct)
    {
        var costSites = await access.SitesAsync(Areas.WorkOrders, Actions.ViewCosts, ct);
        if (costSites is null) return true;
        if (costSites.Count == 0) return false;
        IReadOnlyCollection<Guid> sites = exportSites is null ? await db.Set<Site>().AsNoTracking().Select(x => x.Id).ToListAsync(ct) : exportSites;
        return sites.All(costSites.Contains);
    }

    private Task<AuditRef> AuditAsync(string report, object filter, int rowCount, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(InventoryEvents.ExportCreated, Entity, Ids.New(), null, new { report, filter, rowCount }), ct);

    private static string SitesText(IReadOnlySet<Guid>? sites) => sites is null ? "all" : "export sites";
}

/// <summary>
/// G4 CSE-R5-20 (K253): the row cap of every inventory export (rule inventory.export max_rows, orchestrator default 50000 to confirm). The rows
/// are counted before anything is read into memory; above the cap the export answers 422 export_too_large and asks for a narrower filter
/// (nothing is written: the request's transaction rolls back, so no export event is recorded for a refused export).
/// </summary>
public static class InventoryExportCap
{
    public const string RuleSet = "inventory.export";
    public const string MaxRows = "max_rows";
    public const string TooLarge = "export_too_large";

    /// <summary>Returns the cap (Run 7 CO-R7-2: also the LIMIT of the export's one read statement).</summary>
    public static async Task<int> EnsureAsync(RuleLookup rules, int rowCount, CancellationToken ct)
    {
        var max = await rules.IntAsync(RuleSet, MaxRows, ct);
        if (rowCount > max)
            throw SizeRefusal.ExportRows(rowCount, max, "Narrow the filter (dates, storeroom, part or state) and export again."); // Run 7 ONB-R7-7 (RB-17)
        return max;
    }
}
