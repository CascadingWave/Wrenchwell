using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Config.Contracts;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// Run 14 R2 (REF-21, RR8; spec R2 2.8, 3.5, 4): the Calculations side of the pack-neutral setting lock seam. A setting is locked at a site when
/// any stored run (current or superseded) of a listed calculation exists at that site; at the organization scope when one exists at any site.
/// The exclusive form first takes the scope's advisory lock (every site of the organization, in id order, for the organization scope); a writer
/// storing a first run takes the shared form of the same key (<see cref="EnterSharedAsync"/>), so an approval and a first run are serialized.
/// Read under the caller's tenant scope (RLS); writes nothing.
/// </summary>
public sealed class CalculationSettingLock(AppDbContext db) : IPackSettingLock
{
    public async Task<bool> IsLockedAsync(IReadOnlyList<string> calculations, Guid? siteId, bool exclusive, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(calculations);
        if (calculations.Count == 0) return false;
        if (exclusive)
        {
            var org = OrgId();
            List<Guid> sites = siteId is { } s ? [s] : await db.Set<Site>().AsNoTracking().Select(x => x.Id).OrderBy(x => x).ToListAsync(ct);
            foreach (var site in sites)
            {
                var key = PackSettingLocks.SiteKey(org, site);
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
            }
        }

        var names = calculations.ToList();
        var q = db.Set<CalcRun>().AsNoTracking().Where(r => names.Contains(r.CalculationName));
        if (siteId is { } only) q = q.Where(r => r.SiteId == only);
        return await q.AnyAsync(ct);
    }

    public async Task EnterSharedAsync(Guid siteId, CancellationToken ct = default)
    {
        var key = PackSettingLocks.SiteKey(OrgId(), siteId);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({key}, 0))", ct);
    }

    private Guid OrgId() => db.ScopeOrgId ?? throw new InvalidOperationException("The setting lock needs an organization in context.");
}
