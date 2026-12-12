using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Data;

/// <summary>
/// Run 15 R2/R3 (REC-20, REC-34, REC-35; RS-R2-2): who holds an area verb now, read inside the caller's tenant scope (RLS): an active, non-external
/// person holding it through an active role assignment or a live team's role (any site). One query for the credential request (signer target),
/// the periodic authenticator check and the access review snapshot.
/// </summary>
public static class SigningHoldersQuery
{
    /// <summary>The active people holding <paramref name="area"/>.<paramref name="action"/> now at any site (own role or live team).</summary>
    public static Task<HashSet<Guid>> HoldersAsync(AppDbContext db, string area, string action, DateTimeOffset now, CancellationToken ct) =>
        HoldersAsync(db, area, action, now, null, ct);

    /// <summary>OR18: the same rule narrowed to one person (<paramref name="onlyUser"/>), so a single check never loads the organization's signer set.</summary>
    public static async Task<HashSet<Guid>> HoldersAsync(AppDbContext db, string area, string action, DateTimeOffset now, Guid? onlyUser, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var own = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                         join r in db.Set<Role>().AsNoTracking() on ra.RoleId equals r.Id
                         join rp in db.Set<RolePermission>().AsNoTracking() on r.Id equals rp.RoleId
                         join p in db.Set<Permission>().AsNoTracking() on rp.PermissionId equals p.Id
                         where p.Area == area && p.Action == action && r.Status == "active" && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                               && (onlyUser == null || ra.UserId == onlyUser)
                               && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                         select ra.UserId).Distinct().ToListAsync(ct);
        var team = await (from tm in db.Set<TeamMember>().AsNoTracking()
                          join t in db.Set<Team>().AsNoTracking() on tm.TeamId equals t.Id
                          join tra in db.Set<TeamRoleAssignment>().AsNoTracking() on tm.TeamId equals tra.TeamId
                          join r in db.Set<Role>().AsNoTracking() on tra.RoleId equals r.Id
                          join rp in db.Set<RolePermission>().AsNoTracking() on r.Id equals rp.RoleId
                          join p in db.Set<Permission>().AsNoTracking() on rp.PermissionId equals p.Id
                          where p.Area == area && p.Action == action && tm.LeftOn == null && t.Status == "active" && r.Status == "active"
                                && (onlyUser == null || tm.UserId == onlyUser)
                                && tra.EffectiveFrom <= now && (tra.EffectiveTo == null || tra.EffectiveTo > now) && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                          select tm.UserId).Distinct().ToListAsync(ct);
        var ids = own.Concat(team).Distinct().ToList();
        var external = await db.Set<ExternalAccount>().AsNoTracking().Where(a => ids.Contains(a.UserId)).Select(a => a.UserId).ToListAsync(ct);
        var active = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id) && u.Status == "active" && u.Id != SystemActor.Id).Select(u => u.Id).ToListAsync(ct);
        return [.. active.Except(external)];
    }

    /// <summary>The holders of either signing permission (pack_records.sign or work_orders.sign) now.</summary>
    public static Task<HashSet<Guid>> SignersAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct) => SignersAsync(db, now, null, ct);

    /// <summary>OR18: the signing holders narrowed to one person (an empty set when they hold neither verb).</summary>
    public static async Task<HashSet<Guid>> SignersAsync(AppDbContext db, DateTimeOffset now, Guid? onlyUser, CancellationToken ct)
    {
        var a = await HoldersAsync(db, "pack_records", "sign", now, onlyUser, ct);
        a.UnionWith(await HoldersAsync(db, "work_orders", "sign", now, onlyUser, ct));
        return a;
    }
}
