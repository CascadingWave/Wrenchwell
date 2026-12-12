using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Modules.Mobile;

/// <summary>
/// Run 8 W5a (MR8-14-AC1, K8-101 (1)): which offline-marked documents a caller may see - the D28 download-scope site test. An asset's
/// document is visible only where the caller holds work_orders.view at the asset's site (the root of its location); a document of an
/// asset class (no asset, no site) needs work_orders.view somewhere. One batched read for every asset; tenant scope applies to it.
/// Run 15 G4 (CR1-2; REC-46): a register document of a type in <c>hiddenTypes</c> (the restricted types the caller may not read) is never
/// visible here, exactly as on the list, picker, by-id and download paths (no existence oracle).
/// </summary>
internal static class OfflineMarkScope
{
    public static async Task<HashSet<Guid>> VisibleDocumentsAsync(AppDbContext db, EffectiveAccess my, IReadOnlyList<(Guid DocumentId, Guid? AssetId)> docs,
        IReadOnlyCollection<Guid> hiddenTypes, CancellationToken ct)
    {
        var restricted = await RestrictedAsync(db, [.. docs.Select(d => d.DocumentId)], hiddenTypes, ct);
        docs = [.. docs.Where(d => !restricted.Contains(d.DocumentId))];
        List<Guid> assetIds = [.. docs.Where(d => d.AssetId is not null).Select(d => d.AssetId!.Value).Distinct()];
        var siteOf = assetIds.Count == 0
            ? []
            : (await (from a in db.Set<Asset>().AsNoTracking()
                      where assetIds.Contains(a.Id)
                      join c in db.Set<LocationClosure>().AsNoTracking() on a.LocationId equals c.DescendantId
                      join n in db.Set<LocationNode>().AsNoTracking() on c.AncestorId equals n.Id
                      where n.IsRoot
                      select new { a.Id, SiteId = n.Id }).ToListAsync(ct))
                .DistinctBy(r => r.Id).ToDictionary(r => r.Id, r => r.SiteId);
        var siteAllowed = new Dictionary<Guid, bool>();
        bool MaySee(Guid site)
        {
            if (!siteAllowed.TryGetValue(site, out var ok)) siteAllowed[site] = ok = my.HasForSite(Areas.WorkOrders, Actions.View, site);
            return ok;
        }

        var anywhere = new Lazy<bool>(() => my.Has(Areas.WorkOrders, Actions.View));
        return [.. docs.Where(d => d.AssetId is { } asset
                ? siteOf.TryGetValue(asset, out var site) && MaySee(site)
                : anywhere.Value)
            .Select(d => d.DocumentId)];
    }

    /// <summary>Run 15 G4 (CR1-2): the given documents that are register documents of a restricted type the caller may not read (one read).</summary>
    public static async Task<HashSet<Guid>> RestrictedAsync(AppDbContext db, IReadOnlyCollection<Guid> documentIds, IReadOnlyCollection<Guid> hiddenTypes, CancellationToken ct)
    {
        if (hiddenTypes.Count == 0 || documentIds.Count == 0) return [];
        List<Guid> ids = [.. documentIds.Distinct()];
        List<Guid> hide = [.. hiddenTypes];
        return [.. await db.Set<ControlledDocument>().AsNoTracking()
            .Where(c => ids.Contains(c.DocumentId) && hide.Contains(c.DocumentTypeValueId)).Select(c => c.DocumentId).ToListAsync(ct)];
    }
}
