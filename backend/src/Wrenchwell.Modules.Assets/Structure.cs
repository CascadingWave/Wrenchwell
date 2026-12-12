using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Modules.Assets;

/// <summary>A location node as the asset module needs it: its site (the root of its tree), its path and whether it takes new assets.</summary>
public sealed record LocationFacts(Guid Id, string Name, Guid SiteId, string SiteName, string SiteTimeZone, string Path, bool Open);

public sealed record ClassFacts(Guid Id, string Name, bool Active, string? NamingConvention, Guid? DefaultCriticalityLevelId, string? PackConfig = null);

public sealed record CriticalityFacts(Guid Id, string Label, string Consequence, bool Active, int Rank);

/// <summary>
/// The asset module's read-only view of the location tree, asset classes, criticality levels and class-level downtime
/// rates. Round R4 builds Assets in parallel with the Locations and Catalog modules, so this reads their tables
/// (app.location_node, location_closure, site, asset_class, criticality_level, downtime_cost_rate) directly through
/// AppDbContext. The integrator can replace <see cref="DbAssetStructureReader"/> with an adapter over the Locations and
/// Catalog contracts without touching the asset services: this interface is the only seam they use.
/// </summary>
public interface IAssetStructureReader
{
    Task<LocationFacts?> LocationAsync(Guid locationId, CancellationToken ct = default);

    /// <summary>Path "Site / Building / Room" per location, and the site (root) of each.</summary>
    Task<IReadOnlyDictionary<Guid, (string Path, Guid SiteId)>> PathsAsync(IEnumerable<Guid> locationIds, CancellationToken ct = default);

    /// <summary>The node and all its current descendants (location_closure), as a composable query.</summary>
    IQueryable<Guid> LocationSubtree(Guid ancestorId);

    /// <summary>Every location node under the given sites (roots), as a composable query.</summary>
    IQueryable<Guid> LocationsUnderSites(IReadOnlyCollection<Guid> siteIds);

    Task<IReadOnlyList<BrowseNode>> ChildLocationsAsync(Guid? parentId, CancellationToken ct = default);

    Task<IReadOnlyList<LocationFacts>> AllLocationsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<(Guid Id, string Name, string TimeZone, bool Open)>> SitesAsync(CancellationToken ct = default);

    Task<ClassFacts?> ClassAsync(Guid classId, CancellationToken ct = default);

    Task<IReadOnlyList<ClassFacts>> ClassesAsync(CancellationToken ct = default);

    Task<CriticalityFacts?> CriticalityAsync(Guid levelId, CancellationToken ct = default);

    Task<IReadOnlyList<CriticalityFacts>> CriticalityLevelsAsync(CancellationToken ct = default);

    /// <summary>The class-level downtime cost rate in force on the date (AST-29), or null.</summary>
    Task<decimal?> ClassRateAsync(Guid classId, DateOnly asOf, CancellationToken ct = default);
}

public sealed record BrowseNode(Guid Id, Guid? ParentId, string Name, string? ShortCode, bool IsRoot, string Status, bool HasChildren);

public sealed class DbAssetStructureReader(AppDbContext db) : IAssetStructureReader
{
    private const string Separator = " / ";

    public async Task<LocationFacts?> LocationAsync(Guid locationId, CancellationToken ct = default)
    {
        var chain = await (from c in db.Set<LocationClosure>()
                           join n in db.Set<LocationNode>() on c.AncestorId equals n.Id
                           where c.DescendantId == locationId
                           orderby c.Depth descending
                           select new { n.Id, n.Name, n.Status, n.IsRoot }).ToListAsync(ct);
        if (chain.Count == 0) return null;
        var root = chain[0];
        var zone = await db.Set<Site>().Where(s => s.Id == root.Id).Select(s => s.TimeZone).SingleOrDefaultAsync(ct) ?? "UTC";
        return new LocationFacts(locationId, chain[^1].Name, root.Id, root.Name, zone, string.Join(Separator, chain.Select(x => x.Name)),
            chain.All(x => x.Status == "active"));
    }

    public async Task<IReadOnlyDictionary<Guid, (string Path, Guid SiteId)>> PathsAsync(IEnumerable<Guid> locationIds, CancellationToken ct = default)
    {
        var ids = locationIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, (string, Guid)>();
        var rows = await (from c in db.Set<LocationClosure>()
                          join n in db.Set<LocationNode>() on c.AncestorId equals n.Id
                          where ids.Contains(c.DescendantId)
                          select new { c.DescendantId, c.Depth, n.Id, n.Name }).ToListAsync(ct);
        return rows.GroupBy(r => r.DescendantId).ToDictionary(g => g.Key, g =>
        {
            var ordered = g.OrderByDescending(x => x.Depth).ToList();
            return (string.Join(Separator, ordered.Select(x => x.Name)), ordered[0].Id);
        });
    }

    public IQueryable<Guid> LocationSubtree(Guid ancestorId) =>
        db.Set<LocationClosure>().Where(c => c.AncestorId == ancestorId).Select(c => c.DescendantId);

    public IQueryable<Guid> LocationsUnderSites(IReadOnlyCollection<Guid> siteIds) =>
        db.Set<LocationClosure>().Where(c => siteIds.Contains(c.AncestorId)).Select(c => c.DescendantId);

    public async Task<IReadOnlyList<BrowseNode>> ChildLocationsAsync(Guid? parentId, CancellationToken ct = default)
    {
        var nodes = await db.Set<LocationNode>()
            .Where(n => parentId == null ? n.IsRoot : n.ParentId == parentId)
            .OrderBy(n => n.NameNormalized)
            .Select(n => new { n.Id, n.ParentId, n.Name, n.ShortCode, n.IsRoot, n.Status })
            .ToListAsync(ct);
        var ids = nodes.Select(n => n.Id).ToList();
        var withChildren = await db.Set<LocationNode>().Where(n => n.ParentId != null && ids.Contains(n.ParentId.Value)).Select(n => n.ParentId!.Value).Distinct().ToListAsync(ct);
        return nodes.Select(n => new BrowseNode(n.Id, n.ParentId, n.Name, n.ShortCode, n.IsRoot, n.Status, withChildren.Contains(n.Id))).ToList();
    }

    public async Task<IReadOnlyList<LocationFacts>> AllLocationsAsync(CancellationToken ct = default)
    {
        var nodes = await db.Set<LocationNode>().Select(n => new { n.Id, n.Name, n.Status }).ToListAsync(ct);
        var paths = await PathsAsync(nodes.Select(n => n.Id), ct);
        var closedAncestors = await (from c in db.Set<LocationClosure>()
                                     join n in db.Set<LocationNode>() on c.AncestorId equals n.Id
                                     where n.Status != "active"
                                     select c.DescendantId).Distinct().ToListAsync(ct);
        var sites = (await SitesAsync(ct)).ToDictionary(s => s.Id);
        return nodes.Where(n => paths.ContainsKey(n.Id)).Select(n =>
        {
            var (path, siteId) = paths[n.Id];
            sites.TryGetValue(siteId, out var site);
            return new LocationFacts(n.Id, n.Name, siteId, site.Name ?? string.Empty, site.TimeZone ?? "UTC", path, !closedAncestors.Contains(n.Id));
        }).OrderBy(l => l.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<(Guid Id, string Name, string TimeZone, bool Open)>> SitesAsync(CancellationToken ct = default)
    {
        var rows = await (from s in db.Set<Site>()
                          join n in db.Set<LocationNode>() on s.Id equals n.Id
                          orderby n.NameNormalized
                          select new { s.Id, n.Name, s.TimeZone, n.Status }).ToListAsync(ct);
        return rows.Select(r => (r.Id, r.Name, r.TimeZone, r.Status == "active")).ToList();
    }

    public async Task<ClassFacts?> ClassAsync(Guid classId, CancellationToken ct = default) =>
        await db.Set<AssetClass>().Where(c => c.Id == classId)
            .Select(c => new ClassFacts(c.Id, c.Name, c.Status == "active", c.NamingConvention, c.DefaultCriticalityLevelId, c.PackConfig)).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<ClassFacts>> ClassesAsync(CancellationToken ct = default) =>
        await db.Set<AssetClass>().OrderBy(c => c.NameNormalized)
            .Select(c => new ClassFacts(c.Id, c.Name, c.Status == "active", c.NamingConvention, c.DefaultCriticalityLevelId, c.PackConfig)).ToListAsync(ct);

    public async Task<CriticalityFacts?> CriticalityAsync(Guid levelId, CancellationToken ct = default) =>
        await db.Set<CriticalityLevel>().Where(l => l.Id == levelId)
            .Select(l => new CriticalityFacts(l.Id, l.Label, l.ConsequenceText, l.Active, l.Rank)).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<CriticalityFacts>> CriticalityLevelsAsync(CancellationToken ct = default)
    {
        // the default scale when one is marked, otherwise every level (the Catalog module owns scales)
        var defaultScale = await db.Set<CriticalityScale>().Where(s => s.IsDefault).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        return await db.Set<CriticalityLevel>().Where(l => defaultScale == null || l.ScaleId == defaultScale)
            .OrderBy(l => l.Rank).Select(l => new CriticalityFacts(l.Id, l.Label, l.ConsequenceText, l.Active, l.Rank)).ToListAsync(ct);
    }

    public async Task<decimal?> ClassRateAsync(Guid classId, DateOnly asOf, CancellationToken ct = default) =>
        await db.Set<DowntimeCostRate>()
            .Where(r => r.AppliesTo == "asset_class" && r.AssetClassId == classId && r.EffectiveFrom <= asOf && (r.EffectiveTo == null || r.EffectiveTo > asOf))
            .OrderByDescending(r => r.EffectiveFrom).Select(r => (decimal?)r.RatePerHour).FirstOrDefaultAsync(ct);
}
