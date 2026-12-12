using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Access;

/// <summary>
/// Evaluates role assignments (dated, site-scoped) and role permissions (dated) into effective access (A11, PLT-16).
/// Round R6 adds three sources: roles granted to a team the person is a live member of (PLT-18 AC4, M024); approval
/// rights delegated to the person for a period (PLT-17, kept apart so their use is audited "on behalf of" the approver,
/// never re-delegated and never wider than the delegator's own rights); and, for a service account acting through an
/// API key, exactly the key's scope on every site (PLT-20).
/// </summary>
public sealed class AccessEvaluator(AppDbContext db, IClock clock, ActorContext actor) : IAccessEvaluator
{
    private readonly Dictionary<(Guid, DateTimeOffset?), EffectiveAccess> _cache = [];

    public async Task<EffectiveAccess> ForUserAsync(Guid userId, DateTimeOffset? at = null, CancellationToken ct = default)
    {
        if (_cache.TryGetValue((userId, at), out var cached)) return cached;

        if (actor.ActorKind == ActorKind.ServiceAccount && userId == actor.ActorId)
        {
            // the validator already intersected the key's scopes with the account's permissions
            var scoped = new EffectiveAccess((actor.CredentialScopes ?? []).ToDictionary(k => k, _ => SiteSet.All));
            _cache[(userId, at)] = scoped;
            return scoped;
        }

        var grants = await OwnGrantsAsync(userId, at, ct);
        var delegated = await DelegatedAsync(userId, at, ct);
        Action<DelegatedGrant>? onUse = userId == actor.ActorId && actor.ActorKind == ActorKind.User
            ? d =>
            {
                actor.OnBehalfOfId = d.DelegatorId;
                actor.OnBehalfOfName = d.DelegatorName;
            }
            : null;
        var access = new EffectiveAccess(grants, delegated, onUse);
        _cache[(userId, at)] = access;
        return access;
    }

    /// <summary>Grants from the person's own role assignments and from roles granted to their live teams.</summary>
    private async Task<Dictionary<string, SiteSet>> OwnGrantsAsync(Guid userId, DateTimeOffset? at, CancellationToken ct)
    {
        var t = at ?? clock.UtcNow;
        var rows = await (
            from ra in db.Set<RoleAssignment>()
            join r in db.Set<Role>() on ra.RoleId equals r.Id
            join rp in db.Set<RolePermission>() on r.Id equals rp.RoleId
            join p in db.Set<Permission>() on rp.PermissionId equals p.Id
            join sc in db.Set<SiteScope>() on ra.SiteScopeId equals sc.Id
            where ra.UserId == userId && ra.EffectiveFrom <= t && (ra.EffectiveTo == null || ra.EffectiveTo > t)
                  && rp.EffectiveFrom <= t && (rp.EffectiveTo == null || rp.EffectiveTo > t)
                  && (at != null || r.Status == "active")
            select new { p.Area, p.Action, sc.Id, sc.AppliesToAll })
            .ToListAsync(ct);

        // PLT-18 AC4: a live membership (left_on null) in an active team carries the team's effective role grants
        var teamRows = await (
            from tm in db.Set<TeamMember>()
            join team in db.Set<Team>() on tm.TeamId equals team.Id
            join tra in db.Set<TeamRoleAssignment>() on tm.TeamId equals tra.TeamId
            join r in db.Set<Role>() on tra.RoleId equals r.Id
            join rp in db.Set<RolePermission>() on r.Id equals rp.RoleId
            join p in db.Set<Permission>() on rp.PermissionId equals p.Id
            join sc in db.Set<SiteScope>() on tra.SiteScopeId equals sc.Id
            where tm.UserId == userId && tm.LeftOn == null && (at != null || team.Status == "active")
                  && tra.EffectiveFrom <= t && (tra.EffectiveTo == null || tra.EffectiveTo > t)
                  && rp.EffectiveFrom <= t && (rp.EffectiveTo == null || rp.EffectiveTo > t)
                  && (at != null || r.Status == "active")
            select new { p.Area, p.Action, sc.Id, sc.AppliesToAll })
            .ToListAsync(ct);
        // Run 9 Gate 4 V10: an external account holds only the role it was created with; a team grant never widens it
        if (!await ExternalAsync(userId, ct)) rows.AddRange(teamRows);

        var scopeIds = rows.Where(r => !r.AppliesToAll).Select(r => r.Id).Distinct().ToList();
        var scopeSites = await db.Set<SiteScopeSite>()
            .Where(s => scopeIds.Contains(s.SiteScopeId))
            .Select(s => new { s.SiteScopeId, s.SiteId })
            .ToListAsync(ct);

        var grants = new Dictionary<string, SiteSet>();
        foreach (var row in rows)
        {
            var sites = row.AppliesToAll
                ? SiteSet.All
                : new SiteSet(false, scopeSites.Where(s => s.SiteScopeId == row.Id).Select(s => s.SiteId).ToHashSet());
            var key = $"{row.Area}.{row.Action}";
            grants[key] = grants.TryGetValue(key, out var existing) ? existing.Union(sites) : sites;
        }

        return grants;
    }

    /// <summary>
    /// PLT-17: approval rights of each active delegator, for delegations whose period covers the organization's business
    /// date and that are not revoked, limited to the delegation's areas and sites. Only the delegator's own grants count,
    /// so a delegate cannot pass a delegation on. The list is ordered (most recent start first, then id; F6) and a check uses
    /// the first delegation that grants it, so the delegator reported "on behalf of" is deterministic.
    /// </summary>
    private async Task<IReadOnlyList<DelegatedGrant>> DelegatedAsync(Guid userId, DateTimeOffset? at, CancellationToken ct)
    {
        var t = at ?? clock.UtcNow;
        var candidates = await (
            from d in db.Set<Delegation>()
            join u in db.Set<AppUser>() on d.DelegatorId equals u.Id
            where d.DelegateId == userId && (d.RevokedAt == null || d.RevokedAt > t) && u.Status == "active"
            // Run 1 lead F6 (R3b): a deterministic pick when several delegations cover the delegate: the most recent start first, then id
            orderby d.StartsOn descending, d.Id descending
            select new { d.Id, d.DelegatorId, u.FullName, d.StartsOn, d.EndsOn, d.Scope })
            .ToListAsync(ct);
        // Run 9 Gate 4 V10: an external account is never a delegate (a delegated grant to one is ignored, whatever the row)
        if (candidates.Count == 0 || await ExternalAsync(userId, ct)) return [];

        var today = await BusinessDate.DateOfAsync(db, t, ct);
        var result = new List<DelegatedGrant>();
        foreach (var d in candidates.Where(c => c.StartsOn <= today && c.EndsOn >= today))
        {
            var scope = ParseScope(d.Scope);
            if (scope is null) continue;
            var own = await OwnGrantsAsync(d.DelegatorId, at, ct);
            foreach (var area in scope.Value.Areas)
            {
                var key = $"{area}.{Actions.Approve}";
                if (!own.TryGetValue(key, out var mine)) continue;
                var sites = Intersect(mine, scope.Value.AllSites, scope.Value.SiteIds);
                if (!sites.AllSites && sites.SiteIds.Count == 0) continue;
                result.Add(new DelegatedGrant(key, sites, d.Id, d.DelegatorId, d.FullName));
            }
        }

        return result;
    }

    /// <summary>Run 15 R2 (REC-19, RC5): the same delegation rows as <see cref="DelegatedAsync"/> (period, revocation, active delegator), by area only.</summary>
    public async Task<bool> HasActiveDelegationAsync(Guid userId, string area, CancellationToken ct = default)
    {
        var t = clock.UtcNow;
        var scopes = await (
            from d in db.Set<Delegation>().AsNoTracking()
            join u in db.Set<AppUser>().AsNoTracking() on d.DelegatorId equals u.Id
            where d.DelegateId == userId && (d.RevokedAt == null || d.RevokedAt > t) && u.Status == "active"
            select new { d.StartsOn, d.EndsOn, d.Scope }).ToListAsync(ct);
        if (scopes.Count == 0) return false;
        var today = await BusinessDate.DateOfAsync(db, t, ct);
        return scopes.Any(s => s.StartsOn <= today && s.EndsOn >= today && ParseScope(s.Scope) is { } sc && sc.Areas.Contains(area, StringComparer.Ordinal));
    }

    /// <summary>Run 9 Gate 4 V10: whether the person holds an external account of any kind (any status; read once per person and request).</summary>
    private async Task<bool> ExternalAsync(Guid userId, CancellationToken ct)
    {
        if (_external.TryGetValue(userId, out var hit)) return hit;
        var external = await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == userId, ct);
        _external[userId] = external;
        return external;
    }

    private readonly Dictionary<Guid, bool> _external = [];

    private static SiteSet Intersect(SiteSet own, bool allSites, IReadOnlyCollection<Guid> siteIds)
    {
        if (allSites) return own;
        if (own.AllSites) return new SiteSet(false, siteIds.ToHashSet());
        return new SiteSet(false, own.SiteIds.Intersect(siteIds).ToHashSet());
    }

    /// <summary>Reads app.delegation.scope: {"areas":[...],"allSites":bool,"siteIds":[...]}; null when unreadable (no grant).</summary>
    public static (IReadOnlyList<string> Areas, bool AllSites, IReadOnlyList<Guid> SiteIds)? ParseScope(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var areas = root.TryGetProperty("areas", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToList() : [];
            var all = root.TryGetProperty("allSites", out var al) && al.ValueKind == JsonValueKind.True;
            var sites = root.TryGetProperty("siteIds", out var si) && si.ValueKind == JsonValueKind.Array
                ? si.EnumerateArray().Select(x => x.GetGuid()).ToList() : [];
            return (areas, all, sites);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    public void Invalidate() => _cache.Clear();
}
