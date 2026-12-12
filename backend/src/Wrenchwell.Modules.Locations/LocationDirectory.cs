using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Locations.Contracts;

namespace Wrenchwell.Modules.Locations;

/// <summary>
/// The location tree read model (amendment A23): adjacency list (parent_id) is the source of truth and app.location_closure
/// holds every ancestor-descendant pair with its depth, so ancestors, descendants and the site of a node are one indexed
/// query each (PDM section 5 H11). Organization-scoped; the user's site scope is applied by the callers.
/// </summary>
public sealed class LocationDirectory(AppDbContext db) : ILocationDirectory
{
    public async Task<LocationRef?> FindAsync(Guid locationId, CancellationToken ct = default)
    {
        var row = await (from n in db.Set<LocationNode>()
                         join t in db.Set<LocationNodeType>() on n.NodeTypeId equals t.Id
                         where n.Id == locationId
                         select new { n, TypeName = t.Name }).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var site = await SiteOfAsync(locationId, ct) ?? locationId;
        var level = await db.Set<LocationClosure>().CountAsync(c => c.DescendantId == locationId, ct);
        return new LocationRef(row.n.Id, row.n.Name, row.n.ShortCode, row.n.NodeTypeId, row.TypeName, row.n.ParentId, row.n.IsRoot, row.n.Status, site, level);
    }

    public async Task<Guid?> SiteOfAsync(Guid locationId, CancellationToken ct = default) =>
        await (from c in db.Set<LocationClosure>()
               join r in db.Set<LocationNode>() on c.AncestorId equals r.Id
               where c.DescendantId == locationId && r.IsRoot
               select (Guid?)r.Id).FirstOrDefaultAsync(ct);

    public async Task<bool> IsOpenForNewAssetsAsync(Guid locationId, CancellationToken ct = default)
    {
        var chain = await (from c in db.Set<LocationClosure>()
                           join a in db.Set<LocationNode>() on c.AncestorId equals a.Id
                           where c.DescendantId == locationId
                           select a.Status).ToListAsync(ct);
        return chain.Count > 0 && chain.All(s => s == "active");
    }

    public async Task<IReadOnlyList<LocationPathItem>> AncestorPathAsync(Guid locationId, CancellationToken ct = default)
    {
        var rows = await (from c in db.Set<LocationClosure>()
                          join a in db.Set<LocationNode>() on c.AncestorId equals a.Id
                          join t in db.Set<LocationNodeType>() on a.NodeTypeId equals t.Id
                          where c.DescendantId == locationId
                          orderby c.Depth descending
                          select new { a.Id, a.Name, a.ShortCode, a.NodeTypeId, TypeName = t.Name, a.Status }).ToListAsync(ct);
        return rows.Select((r, i) => new LocationPathItem(r.Id, r.Name, r.ShortCode, r.NodeTypeId, r.TypeName, r.Status, i + 1)).ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, string>> PathTextsAsync(IEnumerable<Guid> locationIds, CancellationToken ct = default)
    {
        var ids = locationIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, string>();
        var rows = await (from c in db.Set<LocationClosure>()
                          join a in db.Set<LocationNode>() on c.AncestorId equals a.Id
                          where ids.Contains(c.DescendantId)
                          select new { c.DescendantId, c.Depth, a.Name }).ToListAsync(ct);
        return rows.GroupBy(r => r.DescendantId)
            .ToDictionary(g => g.Key, g => string.Join(" / ", g.OrderByDescending(r => r.Depth).Select(r => r.Name)));
    }

    public async Task<IReadOnlyList<Guid>> DescendantIdsAsync(Guid locationId, bool includeSelf = true, CancellationToken ct = default) =>
        await db.Set<LocationClosure>()
            .Where(c => c.AncestorId == locationId && (includeSelf || c.Depth > 0))
            .OrderBy(c => c.Depth)
            .Select(c => c.DescendantId)
            .ToListAsync(ct);
}
