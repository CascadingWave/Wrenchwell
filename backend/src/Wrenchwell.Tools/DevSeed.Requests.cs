using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tools;

/// <summary>
/// Run 3 round R2b development seed (synthetic data only), organization "acme": every site gets a default request queue
/// (North Plant: the existing "North Plant crew"; another site: a "&lt;site&gt; maintenance" team made for it), so an intake
/// link can be enabled under the routing-queue precondition (F34), and one routing rule for the demo: category "Plumbing or
/// leak" at North Plant to a "Plumbing crew" team (Pat Planner a member). The starter categories are ensured first (an
/// organization seeded before R2b gets them as the release upgrade would). Written through the routing service, so audited.
/// Idempotent: each part is skipped when present.
/// </summary>
public static class DevSeedRequests
{
    public static async Task RunAsync(IServiceProvider root, Guid orgId, string orgCode, CancellationToken ct = default)
    {
        if (orgCode != "acme") return;
        var summary = await root.GetRequiredService<IUnitOfWork>().RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var parts = new List<string>();
            var added = await sp.GetRequiredService<ConfigBaseline>().EnsureRequestCategoriesAsync(ct);
            if (added > 0) parts.Add($"{added} starter request categories");

            var teams = sp.GetRequiredService<TeamService>();
            var routing = sp.GetRequiredService<RequestRoutingService>();
            var sites = await (from s in db.Set<Site>() join n in db.Set<LocationNode>() on s.Id equals n.Id orderby n.Name select new { s.Id, n.Name }).ToListAsync(ct);
            foreach (var site in sites)
            {
                if (await db.Set<RequestSiteQueue>().AnyAsync(q => q.SiteId == site.Id, ct)) continue;
                var crew = await db.Set<Team>().Where(t => t.Status == "active" && t.SiteId == site.Id && t.NameNormalized == "north plant crew").Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct)
                    ?? await TeamAsync(db, teams, $"{site.Name} maintenance", "Default request queue of the site", site.Id, ct);
                await routing.SetQueueAsync(site.Id, new SaveSiteQueue(crew), ct);
                parts.Add($"default request queue at {site.Name}");
            }

            var north = sites.FirstOrDefault(s => s.Name == "North Plant");
            var plumbing = await db.Set<RequestCategory>().Where(c => c.Active && c.Name == "Plumbing or leak").Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
            if (north is not null && plumbing is { } cat && !await db.Set<RequestRoutingRule>().AnyAsync(r => r.SiteId == north.Id && r.CategoryId == cat && r.Active, ct))
            {
                var team = await TeamAsync(db, teams, "Plumbing crew", "Plumbing and leak requests of North Plant", north.Id, ct);
                var planner = await db.Set<AppUser>().Where(u => u.EmailNormalized == "planner@acme.test").Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
                if (planner is { } p && !await db.Set<TeamMember>().AnyAsync(m => m.TeamId == team && m.UserId == p && m.LeftOn == null, ct))
                {
                    await teams.AddMemberAsync(team, new AddTeamMember(p), ct);
                }

                await routing.CreateRuleAsync(new SaveRoutingRule(north.Id, cat, null, team, null), ct);
                parts.Add("routing rule Plumbing or leak at North Plant -> Plumbing crew");
            }

            return parts;
        }, ct);
        Console.WriteLine(summary.Count == 0 ? "request routing demo data for acme already seeded; left unchanged" : "acme request routing demo data seeded: " + string.Join(", ", summary));
    }

    private static async Task<Guid> TeamAsync(AppDbContext db, TeamService teams, string name, string description, Guid site, CancellationToken ct)
    {
        var normalized = name.ToLowerInvariant();
        return await db.Set<Team>().Where(t => t.NameNormalized == normalized).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct)
               ?? await teams.SaveAsync(null, new SaveTeam(name, description, site, null), ct);
    }
}
