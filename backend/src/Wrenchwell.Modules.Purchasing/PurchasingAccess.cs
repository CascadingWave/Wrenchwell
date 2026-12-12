using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// Site scope of the purchasing area (Functional Spec Purchasing v1 section 2.1, Addendum D23, D26; the InventoryAccess pattern):
/// a requisition by its site, an order by the site of its ship-to storeroom, a receipt by its order. A record outside the caller's
/// purchasing.view sites answers 404 with the same body as a missing one, never 403. Vendors, part links and prices are
/// organization-wide: viewing needs purchasing.view at any site (the route), writing needs the verb at ALL sites (the route's
/// OnAllSites filter). A system actor (worker, seed) has every site.
/// </summary>
public sealed class PurchasingAccess(IActorContext actor, IAccessEvaluator access) : IRequisitionPriceVisibility
{
    private EffectiveAccess? _access;

    public bool IsSystem => !ActorKinds.IsEvaluated(actor.ActorKind);

    public Guid ActorId => actor.ActorId == Guid.Empty ? SystemActor.Id : actor.ActorId;

    public string? OperationKey => actor.ClientOperationKey;

    public async Task<EffectiveAccess?> AccessAsync(CancellationToken ct)
    {
        if (IsSystem) return null;
        return _access ??= await access.ForUserAsync(actor.ActorId, null, ct);
    }

    /// <summary>The sites the actor holds purchasing.action on; null means every site.</summary>
    public async Task<IReadOnlySet<Guid>?> SitesAsync(string action, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        if (a is null) return null;
        if (!a.Grants.TryGetValue($"{Areas.Purchasing}.{action}", out var set)) return new HashSet<Guid>();
        return set.AllSites ? null : set.SiteIds;
    }

    public async Task<bool> HasAsync(string action, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        return a is null || a.Has(Areas.Purchasing, action);
    }

    public async Task<bool> HasForSiteAsync(string action, Guid siteId, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        return a is null || a.HasForSite(Areas.Purchasing, action, siteId);
    }

    /// <summary>
    /// True when the actor holds purchasing.action at every site (an organization-wide object) by an OWN grant: a delegated grant never
    /// satisfies an all-sites requirement (Run 7 fix round 3 ruling RS, item A).
    /// </summary>
    public async Task<bool> HasAllSitesAsync(string action, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        return a is null || a.OwnSitesFor($"{Areas.Purchasing}.{action}") is { AllSites: true };
    }

    /// <summary>
    /// K250 (CSE-R5-12): purchase order and receipt prices (unit prices, line totals, order totals) are shown only to holders of purchasing.order
    /// or purchasing.approve at the order's site, the same people the print view and the CSV show them to.
    /// </summary>
    public async Task<bool> SeesOrderPricesAsync(Guid siteId, CancellationToken ct) =>
        await HasForSiteAsync(Actions.Order, siteId, ct) || await HasForSiteAsync(Actions.Approve, siteId, ct);

    /// <summary>K250: requisition estimates and totals are shown to the requester and to holders of purchasing.create, approve or order at the site.</summary>
    public async Task<bool> SeesRequisitionPricesAsync(Guid requesterId, Guid siteId, CancellationToken ct) =>
        requesterId == ActorId || await HasForSiteAsync(Actions.Create, siteId, ct) || await HasForSiteAsync(Actions.Approve, siteId, ct)
        || await HasForSiteAsync(Actions.Order, siteId, ct);

    /// <summary>Not found unless the actor may view purchasing at the site (no existence leak).</summary>
    public async Task EnsureVisibleAsync(Guid siteId, string entity, CancellationToken ct)
    {
        if (!await HasForSiteAsync(Actions.View, siteId, ct)) throw new NotFoundException(entity);
    }

    /// <summary>404 when the site is out of view, 403 when it is in view but the verb is missing there.</summary>
    public async Task EnsureAsync(string action, Guid siteId, string entity, string message, CancellationToken ct)
    {
        await EnsureVisibleAsync(siteId, entity, ct);
        if (!await HasForSiteAsync(action, siteId, ct)) throw new ForbiddenException(message);
    }

    /// <summary>The request's X-Client-Operation-Id (the route requires it; a retry replays the first answer).</summary>
    public string RequireOperationKey() => OperationKey
        ?? throw new CodedException(400, PurchasingErrors.OperationIdRequired, "This change needs a client operation id so that a retry never posts it twice.");
}

/// <summary>
/// Run 7 CO-R7-13 (CSE-R6-28): the requisition price-visibility decision (K250) as a seam the approve path consults, so the server answers
/// 403 amount_unavailable (never the total) to a caller who cannot see the amount. The one implementation is
/// <see cref="PurchasingAccess.SeesRequisitionPricesAsync"/> (the requester, or purchasing.create, approve or order at the site).
/// </summary>
public interface IRequisitionPriceVisibility
{
    Task<bool> SeesRequisitionPricesAsync(Guid requesterId, Guid siteId, CancellationToken ct);
}
