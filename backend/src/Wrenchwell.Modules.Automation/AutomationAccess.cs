using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Automation;

/// <summary>
/// Site scope of the automation routes (spec 2.1, 8; K141; E7): a permission automation.action is limited to the holder's sites. A rule is
/// visible when the caller's automation.view sites cover ALL its sites (an organization-wide rule needs the all-sites grant); a run when they
/// cover its site (a run with no site needs the all-sites grant). Anything else answers 404 like another organization's record.
/// </summary>
public sealed class AutomationAccess(IActorContext actor, IAccessEvaluator evaluator)
{
    private EffectiveAccess? _access;

    public bool IsSystem => !ActorKinds.IsEvaluated(actor.ActorKind);

    public Guid ActorId => actor.ActorId;

    public async Task<EffectiveAccess?> AccessAsync(CancellationToken ct)
    {
        if (IsSystem) return null;
        return _access ??= await evaluator.ForUserAsync(actor.ActorId, null, ct);
    }

    /// <summary>The caller's sites for automation.action: null = every site, empty = none.</summary>
    public async Task<SiteSet?> SitesAsync(string action, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        if (a is null) return null;
        return a.Grants.TryGetValue($"{Areas.Automation}.{action}", out var set) ? set.AllSites ? null : set : new SiteSet(false, new HashSet<Guid>());
    }

    public static bool Covers(SiteSet? sites, IReadOnlyCollection<Guid>? scope) =>
        sites is null || (scope is not null && scope.Count > 0 && scope.All(sites.SiteIds.Contains));

    public static bool CoversSite(SiteSet? sites, Guid? site) => sites is null || (site is { } s && sites.SiteIds.Contains(s));

    public async Task<bool> MayAsync(string action, IReadOnlyCollection<Guid>? scope, CancellationToken ct) => Covers(await SitesAsync(action, ct), scope);
}
