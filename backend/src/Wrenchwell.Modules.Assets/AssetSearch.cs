using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Quick find over assets and their label codes (UX1, UI Standard v2 rule 9.2) and the open check of recent assets
/// (rule 9.7). Scope is exactly the asset record page's: assets.view at the asset's site (AssetAccess), the tenant by
/// row-level security. Matching is literal (string Contains / StartsWith are translated with escaped patterns, so
/// % and _ are never wildcards).
/// </summary>
public sealed class AssetSearchScope(AppDbContext db, AssetAccess access, IAssetStructureReader structure)
{
    /// <summary>Assets in the caller's assets.view site scope, retired ones included (their record page opens).</summary>
    public async Task<IQueryable<Asset>> VisibleAsync(CancellationToken ct)
    {
        var sites = await access.SitesAsync(Areas.Assets, Actions.View, ct);
        if (sites is null) return db.Set<Asset>();
        if (sites.Count == 0) return db.Set<Asset>().Where(_ => false);
        var locations = structure.LocationsUnderSites(sites);
        return db.Set<Asset>().Where(a => locations.Contains(a.LocationId));
    }

    public Task<bool> CanViewAsync(CancellationToken ct) => access.HasAsync(Areas.Assets, Actions.View, ct);

    public async Task<IReadOnlyDictionary<Guid, string>> PathsAsync(IEnumerable<Guid> locationIds, CancellationToken ct) =>
        (await structure.PathsAsync(locationIds, ct)).ToDictionary(p => p.Key, p => p.Value.Path);

    public static string Title(Asset a) => $"{a.Tag} {a.Name}";
}

/// <summary>The "assets" group: tag, name or short code contains the text (case-insensitive).</summary>
public sealed class AssetSearchProvider(AssetSearchScope scope) : ISearchProvider
{
    public string Key => "assets";

    public int Order => 100;

    public Task<bool> AllowedAsync(CancellationToken ct) => scope.CanViewAsync(ct);

    public async Task<(IReadOnlyList<SearchHit> Items, bool More)> SearchAsync(string text, int limit, CancellationToken ct)
    {
        var t = text.ToLowerInvariant();
        var rows = await (await scope.VisibleAsync(ct))
            .Where(a => a.Name.ToLower().Contains(t) || a.Tag.ToLower().Contains(t) || a.ShortCode.ToLower().Contains(t))
            .OrderBy(a => a.Tag).ThenBy(a => a.Id)
            .Take(limit + 1)
            .ToListAsync(ct);
        var paths = await scope.PathsAsync(rows.Select(r => r.LocationId), ct);
        var items = rows.Take(limit)
            .Select(a => new SearchHit("asset", a.Id, AssetSearchScope.Title(a), paths.TryGetValue(a.LocationId, out var p) ? p : null))
            .ToList();
        return (items, rows.Count > limit);
    }
}

/// <summary>
/// The "labels" group: a label code is the asset's permanent short code, its current tag or a historical tag
/// (the same codes the scan resolver accepts, LabelService.ResolveAsync); prefix match, case-insensitive. The item id
/// is the asset id; the title is the matched code.
/// </summary>
public sealed class LabelCodeSearchProvider(AssetSearchScope scope, AppDbContext db) : ISearchProvider
{
    public string Key => "labels";

    public int Order => 200;

    public Task<bool> AllowedAsync(CancellationToken ct) => scope.CanViewAsync(ct);

    public async Task<(IReadOnlyList<SearchHit> Items, bool More)> SearchAsync(string text, int limit, CancellationToken ct)
    {
        var upper = text.ToUpperInvariant();
        var tag = AssetService.NormalizeTag(text);
        var visible = await scope.VisibleAsync(ct);

        var byCode = await visible.Where(a => a.ShortCode.ToUpper().StartsWith(upper) || a.TagNormalized.StartsWith(tag))
            .OrderBy(a => a.ShortCode).ThenBy(a => a.Id).Take(limit + 1).ToListAsync(ct);
        var hits = byCode.Select(a => (Asset: a, Code: a.ShortCode.ToUpperInvariant().StartsWith(upper, StringComparison.Ordinal) ? a.ShortCode : a.Tag)).ToList();

        if (hits.Count <= limit)
        {
            var seen = hits.Select(h => h.Asset.Id).ToHashSet();
            var old = await (from h in db.Set<AssetTagHistory>()
                             join a in visible on h.AssetId equals a.Id
                             where h.ValidTo != null && h.TagNormalized.StartsWith(tag)
                             orderby h.Tag, a.Id
                             select new { Asset = a, h.Tag }).Take(limit + 1).ToListAsync(ct);
            foreach (var o in old)
            {
                if (seen.Add(o.Asset.Id)) hits.Add((o.Asset, o.Tag));
            }
        }

        var items = hits.Take(limit).Select(h => new SearchHit("label", h.Asset.Id, h.Code, $"Asset {h.Asset.Tag}")).ToList();
        return (items, hits.Count > limit);
    }
}

/// <summary>Recent assets (rule 9.7): openable when inside the caller's assets.view site scope, as on the record page.</summary>
public sealed class AssetOpenCheck(AssetSearchScope scope) : IRecordOpenCheck
{
    public string Kind => "asset";

    public async Task<IReadOnlyDictionary<Guid, SearchHit>> OpenableAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0 || !await scope.CanViewAsync(ct)) return new Dictionary<Guid, SearchHit>();
        var list = ids.ToList();
        var rows = await (await scope.VisibleAsync(ct)).Where(a => list.Contains(a.Id)).ToListAsync(ct);
        var paths = await scope.PathsAsync(rows.Select(r => r.LocationId), ct);
        return rows.ToDictionary(a => a.Id, a => new SearchHit("asset", a.Id, AssetSearchScope.Title(a), paths.TryGetValue(a.LocationId, out var p) ? p : null));
    }
}
