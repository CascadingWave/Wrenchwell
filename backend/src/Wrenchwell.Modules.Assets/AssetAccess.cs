using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Site and role access on assets (fn-ast-site-role-access, AST-26, PLT-11). A permission is "area.action" limited to
/// the holder's sites; a record outside the viewer's site scope is answered "not found" like another organization's.
/// Edit restrictions (app.asset_edit_restriction) further limit editing of covered assets to the named roles; viewing
/// is unaffected. A system actor (seed, worker) has every site.
/// </summary>
public sealed class AssetAccess(AppDbContext db, IActorContext actor, IAccessEvaluator access, IClock clock)
{
    private EffectiveAccess? _access;

    public bool IsSystem => !ActorKinds.IsEvaluated(actor.ActorKind);

    public Guid ActorId => actor.ActorId;

    /// <summary>PLT-17: the approver whose delegated rights the actor is using in this request, if any.</summary>
    public Guid? OnBehalfOfId => (actor as ActorContext)?.OnBehalfOfId;

    public async Task<EffectiveAccess?> AccessAsync(CancellationToken ct)
    {
        if (IsSystem) return null;
        return _access ??= await access.ForUserAsync(actor.ActorId, null, ct);
    }

    /// <summary>The sites the actor holds area.action on; null means every site.</summary>
    public async Task<IReadOnlyCollection<Guid>?> SitesAsync(string area, string action, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        if (a is null) return null;
        // fix round 3 FR-R7-4: the one rule (EffectiveAccess.SitesFor): a delegation counts only for the verb it delegates
        if (a.SitesFor($"{area}.{action}") is not { } set) return [];
        return set.AllSites ? null : set.SiteIds.ToList();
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

    /// <summary>Not found unless the actor may view the area at the site (no existence leak).</summary>
    public async Task EnsureVisibleAsync(string area, Guid siteId, string entity, CancellationToken ct)
    {
        if (!await HasForSiteAsync(area, Actions.View, siteId, ct)) throw new NotFoundException(entity);
    }

    public async Task EnsureAsync(string area, string action, Guid siteId, string message, CancellationToken ct)
    {
        if (!await HasForSiteAsync(area, action, siteId, ct)) throw new ForbiddenException(message);
    }

    /// <summary>Role ids the actor holds now (any site); used for edit restrictions.</summary>
    public async Task<IReadOnlySet<Guid>> RoleIdsAsync(CancellationToken ct)
    {
        if (IsSystem) return new HashSet<Guid>();
        var now = clock.UtcNow;
        var ids = await db.Set<RoleAssignment>()
            .Where(r => r.UserId == actor.ActorId && r.EffectiveFrom <= now && (r.EffectiveTo == null || r.EffectiveTo > now))
            .Select(r => r.RoleId).Distinct().ToListAsync(ct);
        return ids.ToHashSet();
    }
}
