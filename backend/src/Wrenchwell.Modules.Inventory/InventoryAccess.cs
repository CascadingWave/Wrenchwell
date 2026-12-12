using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// Site scope of the inventory and purchasing areas (Functional Spec Inventory v1 section 2.1, Addendum D23, D26): a permission is
/// "area.action" limited to the holder's sites; a storeroom, bin or ledger row outside the caller's view sites answers 404 with the
/// same body as a missing one, never 403. Organization-wide objects (parts, units, conversions) need the verb at all sites to write
/// (the route's OnAllSites filter). A system actor (seed, worker, import) has every site.
/// </summary>
public sealed class InventoryAccess(IActorContext actor, IAccessEvaluator access)
{
    private EffectiveAccess? _access;

    public bool IsSystem => !ActorKinds.IsEvaluated(actor.ActorKind);

    public Guid ActorId => actor.ActorId;

    /// <summary>Run 9 R2 (PEN-18, D30): a person (not AI, an import or a service account).</summary>
    public bool IsPerson => actor.ActorKind == ActorKind.User;

    public string? OperationKey => actor.ClientOperationKey;

    public async Task<EffectiveAccess?> AccessAsync(CancellationToken ct)
    {
        if (IsSystem) return null;
        return _access ??= await access.ForUserAsync(actor.ActorId, null, ct);
    }

    /// <summary>The sites the actor holds area.action on; null means every site.</summary>
    public async Task<IReadOnlySet<Guid>?> SitesAsync(string area, string action, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        if (a is null) return null;
        if (!a.Grants.TryGetValue($"{area}.{action}", out var set)) return new HashSet<Guid>();
        return set.AllSites ? null : set.SiteIds;
    }

    public async Task<bool> HasAsync(string area, string action, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        return a is null || a.Has(area, action);
    }

    public async Task<bool> HasForSiteAsync(string area, string action, Guid siteId, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        return a is null || a.HasForSite(area, action, siteId);
    }

    /// <summary>Costs are omitted from every answer unless the caller holds work_orders.view_costs (spec 2.13, A7).</summary>
    public Task<bool> CanSeeCostsAsync(CancellationToken ct) => HasAsync(Areas.WorkOrders, Actions.ViewCosts, ct);

    /// <summary>
    /// CSE16-1 / OR50 (security, conservative): work_orders.view_costs on ALL sites, for the organization-wide FIFO figures (the cost layers, the
    /// next-issue and valuation unit costs: one site's receipt price can decide them).
    /// </summary>
    public async Task<bool> CanSeeCostsEverywhereAsync(CancellationToken ct) => await SitesAsync(Areas.WorkOrders, Actions.ViewCosts, ct) is null;

    /// <summary>Not found unless the actor may view the inventory area at the site (no existence leak).</summary>
    public async Task EnsureVisibleAsync(Guid siteId, string entity, CancellationToken ct)
    {
        if (!await HasForSiteAsync(Areas.Inventory, Actions.View, siteId, ct)) throw new NotFoundException(entity);
    }

    /// <summary>404 when the site is out of view, 403 when it is in view but the verb is missing there.</summary>
    public async Task EnsureAsync(string action, Guid siteId, string entity, string message, CancellationToken ct)
    {
        await EnsureVisibleAsync(siteId, entity, ct);
        if (!await HasForSiteAsync(Areas.Inventory, action, siteId, ct)) throw new ForbiddenException(message);
    }
}
