using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Site and role access of the Work module (fork F15; spec 2.1), shaped like Modules.Assets AssetAccess: a permission is
/// "area.action" limited to the holder's sites, and a record outside the caller's sites answers "not found" exactly like
/// another organization's (never 403, never a hint it exists). A system actor (job, seed) has every site.
/// </summary>
public sealed class WorkAccess(IActorContext actor, IAccessEvaluator access)
{
    private EffectiveAccess? _access;

    public bool IsSystem => !ActorKinds.IsEvaluated(actor.ActorKind);

    public Guid ActorId => actor.ActorId;

    /// <summary>PLT-17: the delegator whose approve right the actor used in this request (null when the actor's own right applied).</summary>
    public Guid? OnBehalfOfId => (actor as ActorContext)?.OnBehalfOfId;

    /// <summary>Another person's effective access now (R3b: an assignee's site access, AS1).</summary>
    public Task<EffectiveAccess> OfUserAsync(Guid userId, CancellationToken ct) => access.ForUserAsync(userId, null, ct);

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
        if (!a.Grants.TryGetValue($"{area}.{action}", out var set)) return [];
        return set.AllSites ? null : set.SiteIds.ToList();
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

    /// <summary>
    /// Run 4 R1b CO-3, Run 9 Gate 4 H3 and review R1-5: the ONE signer-role rule (step signatures and permit slot signatures): whether the actor
    /// may sign in <paramref name="role"/> at the site. Completer and acknowledger: anyone signing; verifier needs work_orders.verify, approver
    /// work_orders.approve, inspector work_orders.execute; any other role: no.
    /// </summary>
    public async Task<bool> MayHoldSignerRoleAsync(string role, Guid siteId, CancellationToken ct) => role switch
    {
        SignatureValues.RoleCompleter or SignatureValues.RoleAcknowledger => true,
        SignatureValues.RoleVerifier => await HasForSiteAsync(Areas.WorkOrders, Actions.Verify, siteId, ct),
        SignatureValues.RoleApprover => await HasForSiteAsync(Areas.WorkOrders, Actions.Approve, siteId, ct),
        SignatureValues.RoleInspector => await HasForSiteAsync(Areas.WorkOrders, Actions.Execute, siteId, ct),
        _ => false,
    };
}
