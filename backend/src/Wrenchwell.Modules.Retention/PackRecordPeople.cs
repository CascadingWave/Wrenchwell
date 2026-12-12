using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R6b (R6-D3, F1017, RS identity, conservative): the people a pack record's person fields (user_ref) offer at a site - the ACTIVE
/// people holding a live role assignment whose site scope covers the site, each as id and display name only (the R5b F868 query of
/// GET /lockout-records/{id}/people, shared). A read: no audit row, no users.view grant, nothing else about a user.
/// Run 12 review fix L2/L3 (fixitems_r5b 2-3, ruling F1036): a role held through a live team membership counts as a direct one (the
/// ReviewTaskService holders rule: the member has not left, the team is active, the team's role grant is live and its site scope covers the
/// site); past the cap the page says so (<see cref="PackPeoplePage.Truncated"/>), and the active people already named on the record (its
/// creator, the people its fields and entries name, the entries' actors) are always listed.
/// </summary>
internal static class PackRecordPeople
{
    private const int Max = 1000;

    public static async Task<PackPeoplePage> AtSiteAsync(AppDbContext db, Guid siteId, DateTimeOffset now, CancellationToken ct) =>
        await AtSiteAsync(db, siteId, now, [], ct);

    public static async Task<PackPeoplePage> AtSiteAsync(AppDbContext db, Guid siteId, DateTimeOffset now, IReadOnlyCollection<Guid> named, CancellationToken ct)
    {
        var page = await (from u in db.Set<AppUser>().AsNoTracking()
                          where u.Status == "active" && u.Id != SystemActor.Id
                                && ((from a in db.Set<RoleAssignment>().AsNoTracking()
                                     join r in db.Set<Role>().AsNoTracking() on a.RoleId equals r.Id
                                     join sc in db.Set<SiteScope>().AsNoTracking() on a.SiteScopeId equals sc.Id
                                     where a.UserId == u.Id && r.Status == "active" && a.EffectiveFrom <= now && (a.EffectiveTo == null || a.EffectiveTo > now)
                                           && (sc.AppliesToAll || db.Set<SiteScopeSite>().Any(x => x.SiteScopeId == sc.Id && x.SiteId == siteId))
                                     select a.Id).Any()
                                    || (from tm in db.Set<TeamMember>().AsNoTracking()
                                        join team in db.Set<Team>().AsNoTracking() on tm.TeamId equals team.Id
                                        join tra in db.Set<TeamRoleAssignment>().AsNoTracking() on tm.TeamId equals tra.TeamId
                                        join r in db.Set<Role>().AsNoTracking() on tra.RoleId equals r.Id
                                        join sc in db.Set<SiteScope>().AsNoTracking() on tra.SiteScopeId equals sc.Id
                                        where tm.UserId == u.Id && tm.LeftOn == null && team.Status == "active" && r.Status == "active"
                                              && tra.EffectiveFrom <= now && (tra.EffectiveTo == null || tra.EffectiveTo > now)
                                              && (sc.AppliesToAll || db.Set<SiteScopeSite>().Any(x => x.SiteScopeId == sc.Id && x.SiteId == siteId))
                                        select tra.Id).Any())
                          orderby u.FullName, u.Id
                          select new PackPersonView(u.Id, u.FullName)).Take(Max + 1).ToListAsync(ct);
        var truncated = page.Count > Max;
        var items = truncated ? page.Take(Max).ToList() : page;
        var missing = named.Where(id => id != SystemActor.Id && items.All(p => p.Id != id)).Distinct().ToList();
        if (missing.Count > 0)
        {
            items.AddRange(await db.Set<AppUser>().AsNoTracking().Where(u => missing.Contains(u.Id) && u.Status == "active")
                .OrderBy(u => u.FullName).ThenBy(u => u.Id).Select(u => new PackPersonView(u.Id, u.FullName)).ToListAsync(ct));
        }

        return new PackPeoplePage(items, truncated);
    }

    /// <summary>
    /// The people already named on <paramref name="row"/>: its creator, every id its fields name, and the actors of its entries and every id their
    /// fields name (ids that are not people are dropped by the caller's user lookup).
    /// </summary>
    /// <remarks>Run 12 Gate 4 (CSE-33): a field hidden from the caller (<paramref name="hidden"/>, top-level field codes) names nobody here.</remarks>
    public static async Task<IReadOnlyCollection<Guid>> NamedOnAsync(AppDbContext db, PackRecord row, IReadOnlySet<string> hidden, CancellationToken ct)
    {
        var ids = new HashSet<Guid> { row.CreatedBy };
        Collect(row.Fields, ids, hidden);
        foreach (var e in await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id).Select(e => new { e.ActorUserId, e.Fields }).ToListAsync(ct))
        {
            ids.Add(e.ActorUserId);
            Collect(e.Fields, ids, hidden);
        }

        return ids;
    }

    private static void Collect(string? json, HashSet<Guid> ids, IReadOnlySet<string> hidden)
    {
        if (string.IsNullOrEmpty(json)) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in doc.RootElement.EnumerateObject().Where(p => !hidden.Contains(p.Name))) Walk(p.Value, ids);
                return;
            }

            Walk(doc.RootElement, ids);
        }
        catch (JsonException)
        {
            // not JSON: nothing named
        }
    }

    private static void Walk(JsonElement e, HashSet<Guid> ids)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject()) Walk(p.Value, ids);
                break;
            case JsonValueKind.Array:
                foreach (var x in e.EnumerateArray()) Walk(x, ids);
                break;
            case JsonValueKind.String when Guid.TryParse(e.GetString(), out var g):
                ids.Add(g);
                break;
        }
    }
}
