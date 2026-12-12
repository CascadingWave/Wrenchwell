using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Meters;

/// <summary>The asset a meter belongs to, as the meter module needs it: label, status, site and the site's time zone.</summary>
public sealed record MeterAsset(Guid Id, string Label, string Tag, string Status, Guid LocationId, Guid SiteId, string TimeZone)
{
    public bool Live => AssetStatuses.IsLive(Status);
}

/// <summary>
/// Site-scoped access on meters (fn-ast-site-role-access applied to the meters area). Viewing needs meters.view at the
/// asset's site; recording a reading needs meters.create; defining, editing, retiring and replacing a meter, and giving
/// a reason for or correcting a reading, need meters.edit. A meter or asset outside the viewer's site scope answers
/// "not found" exactly like another organization's (no existence leak). A system actor (seed, worker, import tests)
/// has every site.
/// </summary>
public sealed class MeterAccess(AppDbContext db, IActorContext actor, IAccessEvaluator access)
{
    private EffectiveAccess? _access;

    public bool IsSystem => !ActorKinds.IsEvaluated(actor.ActorKind);

    public Guid ActorId => actor.ActorId;

    private async Task<EffectiveAccess?> AccessAsync(CancellationToken ct)
    {
        if (IsSystem) return null;
        return _access ??= await access.ForUserAsync(actor.ActorId, null, ct);
    }

    public async Task<bool> HasForSiteAsync(string action, Guid siteId, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        return a is null || a.HasForSite(Areas.Meters, action, siteId);
    }

    /// <summary>The sites the actor holds meters.view on; null means every site.</summary>
    public async Task<IReadOnlyCollection<Guid>?> ViewSitesAsync(CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        if (a is null) return null;
        if (!a.Grants.TryGetValue($"{Areas.Meters}.{Actions.View}", out var set)) return [];
        return set.AllSites ? null : set.SiteIds.ToList();
    }

    /// <summary>The asset, or not found when it does not exist, belongs to another organization or lies outside the actor's meters.view sites.</summary>
    public async Task<MeterAsset> AssetAsync(Guid assetId, CancellationToken ct)
    {
        var a = await FindAssetAsync(assetId, ct) ?? throw new NotFoundException("Asset");
        if (!await HasForSiteAsync(Actions.View, a.SiteId, ct)) throw new NotFoundException("Asset");
        return a;
    }

    /// <summary>The asset without the view check (callers that answer per item, such as the import template).</summary>
    public async Task<MeterAsset?> FindAssetAsync(Guid assetId, CancellationToken ct)
    {
        var a = await db.Set<Asset>().Where(x => x.Id == assetId)
            .Select(x => new { x.Id, x.ShortCode, x.Tag, x.Name, x.Status, x.LocationId }).SingleOrDefaultAsync(ct);
        if (a is null) return null;
        var site = await (from c in db.Set<LocationClosure>()
                          join s in db.Set<Site>() on c.AncestorId equals s.Id
                          where c.DescendantId == a.LocationId
                          select new { s.Id, s.TimeZone }).FirstOrDefaultAsync(ct);
        if (site is null) return null;
        return new MeterAsset(a.Id, $"{a.ShortCode} {a.Name}", a.Tag, a.Status, a.LocationId, site.Id, site.TimeZone);
    }

    /// <summary>The meter and its asset, or not found (another organization, outside the actor's sites, or never existed).</summary>
    public async Task<(Meter Meter, MeterAsset Asset)> MeterAsync(Guid meterId, CancellationToken ct, bool forUpdate = false)
    {
        // one writer per meter at a time: neighbour checks, epochs and idempotency are decided under this row lock (RLS keeps it in the organization)
        if (forUpdate) await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM app.meter WHERE id = {0} FOR UPDATE", [meterId], ct);
        var meter = await db.Set<Meter>().SingleOrDefaultAsync(m => m.Id == meterId, ct);
        if (meter is null) throw new NotFoundException("Meter");
        var asset = await FindAssetAsync(meter.AssetId, ct);
        if (asset is null || !await HasForSiteAsync(Actions.View, asset.SiteId, ct)) throw new NotFoundException("Meter");
        return (meter, asset);
    }

    public async Task EnsureAsync(string action, MeterAsset asset, string message, CancellationToken ct)
    {
        if (!await HasForSiteAsync(action, asset.SiteId, ct)) throw new ForbiddenException(message);
    }
}
