using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Access to the records that hang off an asset (R5c: documents, warranties, parts list, cost, class fields). Reading
/// needs the asset to be visible (assets.view at its site) and the section's area at that site; anything else is "not
/// found", exactly like another organization's record. Changing needs the area's action at the site (403), the edit
/// restriction's role (AST-26), and a live asset: a retired asset is read only until reactivated, a disposed one for good.
/// </summary>
public sealed class AssetRecordGuard(AssetService assets, AssetAccess access, RestrictionEvaluator restrictions)
{
    public async Task<(Asset Asset, LocationFacts Location)> ViewAsync(Guid assetId, string area, CancellationToken ct)
    {
        var (asset, loc) = await assets.LoadAsync(assetId, ct);
        if (area != Areas.Assets) await access.EnsureVisibleAsync(area, loc.SiteId, "Asset", ct);
        return (asset, loc);
    }

    public async Task EnsureChangeAsync(Asset asset, LocationFacts loc, string area, string action, CancellationToken ct)
    {
        await access.EnsureAsync(area, action, loc.SiteId, "You do not have permission to change this section at this site.", ct);
        await restrictions.EnsureCanEditAsync(asset, ct);
        if (asset.Status == AssetStatuses.Disposed) throw new ConflictException("A disposed asset is terminal and cannot be changed.");
        if (asset.Status == AssetStatuses.Retired) throw new ConflictException("This asset is retired. Its records stay readable; reactivate it with a reason to make changes.");
    }

    /// <summary>Null when the actor may change the section; otherwise the reason shown next to the disabled action.</summary>
    public async Task<string?> WhyNotAsync(Asset asset, LocationFacts loc, string area, string action, CancellationToken ct)
    {
        if (!await access.HasForSiteAsync(area, action, loc.SiteId, ct)) return "Your role can view this section but not change it.";
        var r = await restrictions.ForAssetAsync(asset, ct);
        if (r.Restricted && !r.UserHoldsRole) return RestrictionEvaluator.Message(r);
        if (asset.Status == AssetStatuses.Disposed) return "A disposed asset is terminal and read only.";
        if (asset.Status == AssetStatuses.Retired) return "Retired: the records stay readable; reactivate the asset with a reason to change them.";
        return null;
    }

    public static async Task<Dictionary<Guid, string>> NamesAsync(AppDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        var names = await db.Set<AppUser>().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        if (list.Contains(SystemActor.Id)) names[SystemActor.Id] = SystemActor.Name;
        return names;
    }

    internal static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
