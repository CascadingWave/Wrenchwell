using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// The one grant ceiling of the Identity module (R6j C1, D90; made shared in R6k, D91). Every path that widens what a
/// person may do calls it: a user role assignment and an invitation with a role (UserService), a team role grant and
/// adding a member to a team that carries roles (TeamService), and adding permissions to a role (RoleService).
/// Only the actor's OWN grants count (role assignments and team roles); delegated rights are approve-only and are never
/// a right to grant (PLT-17). Applies to evaluated actors (persons and service accounts, ActorKinds.IsEvaluated); system
/// jobs and the operator console (provisioning the first administrator) are not checked. An organization-wide
/// Administrator (every permission on all sites) always passes. Refusals are 403 and are raised before anything is
/// written. Module-internal: not part of Identity.Contracts; public only because the services' constructors take it and
/// the host registers it.
/// </summary>
public sealed class GrantCeiling(AppDbContext db, ActorContext actor, IClock clock, IAccessEvaluator access) : IGrantCeiling
{
    private static readonly string UsersAdminister = $"{Areas.Users}.{Actions.Administer}";
    private static readonly string RolesAdminister = $"{Areas.Roles}.{Actions.Administer}";

    /// <summary>
    /// Granting a role (to a user, to a team, or by joining a team that carries it). All sites: every permission of the role
    /// on all sites, plus users.administer on all sites. Named sites: every permission of the role on every requested site,
    /// plus users.administer on every requested site (R6k F3).
    /// </summary>
    public async Task EnsureRoleWithinAsync(Guid roleId, bool allSites, IReadOnlyList<Guid>? siteIds, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return;
        var now = clock.UtcNow;
        var keys = (await (from rp in db.Set<RolePermission>()
                           join p in db.Set<Permission>() on rp.PermissionId equals p.Id
                           where rp.RoleId == roleId && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                           select new { p.Area, p.Action }).ToListAsync(ct))
            .Select(k => $"{k.Area}.{k.Action}").Distinct(StringComparer.Ordinal).ToList();
        await EnsureKeysWithinAsync(keys, allSites, siteIds, ct);
    }

    /// <summary>
    /// Run 12 RF (r1c item 1, RS roles): the keys-based overload, for a grant whose role does not exist yet (a role template instance);
    /// the same rules and refusals as <see cref="EnsureRoleWithinAsync"/>.
    /// </summary>
    public async Task EnsureKeysWithinAsync(IReadOnlyCollection<string> keys, bool allSites, IReadOnlyList<Guid>? siteIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return;
        var mine = await OwnGrantsAsync(ct);
        var requested = (siteIds ?? []).Distinct().ToList();

        bool Covers(string key)
        {
            // Run 12 R1c (S22, F537): a template-only permission is held by no baseline role, so roles.administer at the sites is its ceiling
            if (TemplateOnlyPermissions.All.Contains(key)) key = RolesAdminister;
            if (!mine.TryGetValue(key, out var held)) return false;
            if (held.AllSites) return true;
            // CO-R7-18 row 18 (G1): a named-site grant naming no site is never covered (no vacuous pass); the assignment and
            // invitation entry points answer it 422 siteIds before calling here, so this refusal (403) is reached on the team join
            return !allSites && requested.Count > 0 && requested.All(held.SiteIds.Contains);
        }

        if (allSites && !(mine.TryGetValue(UsersAdminister, out var admin) && admin.AllSites))
        {
            throw new ForbiddenException("Granting a role on all sites needs the users administer permission on all sites. Choose your own sites, or ask an administrator.");
        }

        if (!allSites && !Covers(UsersAdminister))
        {
            throw new ForbiddenException("Granting a role on a site needs the users administer permission on that site. Choose your own sites, or ask an administrator.");
        }

        if (keys.FirstOrDefault(k => !Covers(k)) is { } missing)
        {
            // Run 13 R1 (FLT-57 AC3): the refusal names the first permission the person cannot grant
            throw new ForbiddenException($"You can grant only a role whose permissions you hold yourself on the chosen sites ({missing} is not yours to grant). Ask an administrator.");
        }
    }

    /// <summary>
    /// Adding permissions to a role (new or edited, R6k F2): a role has no site, so the widening applies to every holder on
    /// every site; each permission added must be one the actor holds on all sites. Narrowing needs no check.
    /// </summary>
    public async Task EnsureKeysHeldOnAllSitesAsync(IReadOnlyCollection<string> addedKeys, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind) || addedKeys.Count == 0) return;
        var mine = await OwnGrantsAsync(ct);
        // Run 12 R1c (S22, F537): a template-only permission is held by no baseline role, so roles.administer on all sites is its ceiling
        if (!addedKeys.All(k => mine.TryGetValue(TemplateOnlyPermissions.All.Contains(k) ? RolesAdminister : k, out var held) && held.AllSites))
        {
            throw new ForbiddenException("You can add to a role only permissions you hold yourself on all sites. Ask an administrator.");
        }
    }

    private async Task<IReadOnlyDictionary<string, SiteSet>> OwnGrantsAsync(CancellationToken ct) =>
        (await access.ForUserAsync(actor.ActorId, null, ct)).OwnGrants;
}
