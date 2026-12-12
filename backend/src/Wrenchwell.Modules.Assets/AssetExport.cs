using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 7 R3 ONB-R7-6 (RB-12, BR-26, BR-27): the assets CSV export in the assets import template's own columns minus the cost columns
/// (purchase_cost, replacement_value: no cost or price is exported; custom-field values are not exported either), so the file re-imports
/// (the import keeps a stored cost when the cell is blank). The ExportPlan steps: (0) a site filter outside the caller's export sites, or
/// not a site of the organization, answers 404; (1) count; (2) cap max_rows of rule set exports before the first byte; (3) ONE
/// assets.export.created (filter, row count, costs false; never rows) committed before the first byte; (4) the rows streamed in one
/// statement with every cell neutralised. Rows are only those at the caller's export sites (assets.export and assets.view at the site); a
/// row elsewhere is absent, not masked. Retired and disposed assets only with includeRetired.
/// </summary>
public sealed class AssetExport(AppDbContext db, AssetAccess access, IAuditWriter audit, RuleLookup rules)
{
    public const string ExportCreated = "assets.export.created";

    private static readonly HashSet<string> CostColumns = new(StringComparer.Ordinal) { "purchase_cost", "replacement_value" };

    /// <summary>The export header: the import template columns in their order, without the cost columns.</summary>
    public static IReadOnlyList<string> Header { get; } = [.. AssetImportTemplate.TemplateColumns.Select(c => c.Name).Where(n => !CostColumns.Contains(n))];

    private sealed class Row
    {
        public Asset A { get; init; } = default!;
        public string ClassName { get; init; } = string.Empty;
        public string? LocationKey { get; init; }
        public string? Level { get; init; }
        public string? ParentKey { get; init; }
    }

    public async Task<CsvStream> ExportAsync(Guid? siteId, bool includeRetired, CancellationToken ct = default)
    {
        await ExportPlan.BeginSnapshotAsync(db, ct); // fix round 3 FR-R7-2: count, event and read in one REPEATABLE READ snapshot
        var sites = await ExportSitesAsync(ct);
        await ExportPlan.EnsureSiteInViewAsync(db, siteId, sites, ct);
        var q = from a in db.Set<Asset>().AsNoTracking()
                join c in db.Set<LocationClosure>() on a.LocationId equals c.DescendantId
                join r in db.Set<LocationNode>() on c.AncestorId equals r.Id
                where r.IsRoot
                select new { A = a, SiteId = r.Id };
        if (sites is not null) q = q.Where(x => sites.Contains(x.SiteId));
        if (siteId is { } s) q = q.Where(x => x.SiteId == s);
        if (!includeRetired) q = q.Where(x => x.A.Status != AssetStatuses.Retired && x.A.Status != AssetStatuses.Disposed);
        var count = await q.CountAsync(ct);
        var max = await ExportPlan.EnsureCapAsync(rules, ExportPlan.ExportsRuleSet, count, ct);
        await ExportPlan.AfterCountAsync(db, ct); // fix round 3 FR-R7-2: the event in a short default transaction, the read adopts the snapshot
        // Gate 4 CSE-R7-G4-07: a parent at a site outside the caller's export sites is not named (blank key), like any row outside them
        var scoped = sites is not null;
        var scope = sites ?? [];
        var ordered = from x in q
                      join cls in db.Set<AssetClass>() on x.A.AssetClassId equals cls.Id
                      join loc in db.Set<LocationNode>() on x.A.LocationId equals loc.Id
                      join l in db.Set<CriticalityLevel>() on x.A.CriticalityLevelId equals l.Id into ls
                      from l in ls.DefaultIfEmpty()
                      join p in db.Set<Asset>() on x.A.ParentAssetId equals p.Id into ps
                      from p in ps.DefaultIfEmpty()
                      orderby x.A.TagNormalized, x.A.Id
                      select new Row { A = x.A, ClassName = cls.Name, LocationKey = loc.ExternalKey, Level = l == null ? null : l.Label, ParentKey = p == null ? null
                          : !scoped || db.Set<LocationClosure>().Any(pc => pc.DescendantId == p.LocationId && scope.Contains(pc.AncestorId)) ? p.ExternalKey : null };
        await audit.WriteAsync(new AuditEntry(ExportCreated, "export", Ids.New(), null, new
        {
            report = "assets", filter = new { siteId, includeRetired, sites = sites is null ? "all" : "export sites" }, rowCount = count, costs = false,
        }, SiteId: siteId), ct);
        return await ExportPlan.StreamAsync(db, "assets.csv", Header, RowsAsync(ordered, max, ct), ct, rules: rules);
    }

    /// <summary>One statement (ExportPlan.OneStatement), then per slice one lookup of the short-code paths of locations without an external key.</summary>
    private async IAsyncEnumerable<IReadOnlyList<object?>> RowsAsync(IQueryable<Row> ordered, int max, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var slice in ExportPlan.OneStatement(ordered, max, ct))
        {
            var paths = await LocationCodePaths.OfAsync(db, slice.Where(r => r.LocationKey is null).Select(r => r.A.LocationId), ct);
            foreach (var r in slice)
            {
                var a = r.A;
                yield return
                [
                    a.ExternalKey, a.Name, r.ClassName, r.LocationKey ?? paths.GetValueOrDefault(a.LocationId), a.Tag, a.SerialNumber, a.Manufacturer, a.Model,
                    a.Description, r.Level, a.InstallDate, a.PurchaseDate, a.SupplierName, r.ParentKey, a.IsCatchAll ? "yes" : "no",
                ];
            }
        }
    }

    /// <summary>The caller's export sites: assets.export intersected with assets.view; null = every site.</summary>
    private async Task<IReadOnlyCollection<Guid>?> ExportSitesAsync(CancellationToken ct)
    {
        var export = await access.SitesAsync(Areas.Assets, Actions.Export, ct);
        var view = await access.SitesAsync(Areas.Assets, Actions.View, ct);
        if (export is null) return view;
        if (view is null) return export;
        return [.. export.Intersect(view)];
    }
}
