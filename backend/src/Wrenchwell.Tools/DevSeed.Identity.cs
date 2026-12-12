using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;

namespace Wrenchwell.Tools;

/// <summary>
/// Round R6c development seed (synthetic data only), organization "acme": qualification types (Forklift operator,
/// Refrigerant handling, First aid) with three records on Toni Tech (expiring in 20 days, expired yesterday, valid for a
/// year: the three computed states), a team "North Plant crew" (Toni Tech, Pat Planner) at North Plant, and a service
/// account "Meter gateway" (owner Avery Admin, scope meters.create + meters.view) with one key. The key value is shown
/// once: it is written to dev_apikey.txt next to the development password file (outside the repository). Idempotent:
/// each part is skipped when present.
/// </summary>
public static class DevSeedIdentity
{
    public static async Task RunAsync(IServiceProvider root, Guid orgId, string orgCode, string secretsFolder, CancellationToken ct = default)
    {
        if (orgCode != "acme") return;
        var summary = await root.GetRequiredService<IUnitOfWork>().RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var parts = new List<string>();
            var today = await BusinessDate.TodayAsync(db, ct);
            var tech = await db.Set<AppUser>().Where(u => u.Email == "ops@x.test").Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
            var planner = await db.Set<AppUser>().Where(u => u.EmailNormalized == "planner@acme.test").Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
            var admin = await db.Set<AppUser>().Where(u => u.EmailNormalized == "admin@acme.test").Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
            if (tech is null || planner is null || admin is null) return parts;

            var quals = sp.GetRequiredService<QualificationService>();
            foreach (var (name, days) in new[] { ("Forklift operator", 20), ("Refrigerant handling", -1), ("First aid", 365) })
            {
                var type = await db.Set<QualificationType>().Where(t => t.NameNormalized == name.ToLowerInvariant()).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct)
                    ?? await quals.SaveTypeAsync(null, new SaveQualificationType(name, "Issuing body named on the certificate", true, true, null), ct);
                if (await db.Set<Qualification>().AnyAsync(q => q.UserId == tech && q.QualificationTypeId == type, ct)) continue;
                await quals.AddAsync(tech.Value, new SaveQualification(type, $"DEV-{name[..3].ToUpperInvariant()}-01", "Synthetic Training Co.", today.AddDays(-300), today.AddDays(days), true, null), ct);
                parts.Add($"qualification {name} on Toni Tech");
            }

            if (!await db.Set<Team>().AnyAsync(t => t.NameNormalized == "north plant crew", ct))
            {
                var site = await db.Set<LocationNode>().Where(n => n.Name == "North Plant").Select(n => n.Id).FirstAsync(ct);
                var teams = sp.GetRequiredService<TeamService>();
                var team = await teams.SaveAsync(null, new SaveTeam("North Plant crew", "Maintenance crew of North Plant", site, null), ct);
                await teams.AddMemberAsync(team, new AddTeamMember(tech), ct);
                await teams.AddMemberAsync(team, new AddTeamMember(planner), ct);
                parts.Add("team North Plant crew (2 members)");
            }

            if (!await db.Set<ServiceAccount>().AnyAsync(a => a.NameNormalized == "meter gateway", ct))
            {
                var svc = sp.GetRequiredService<ServiceAccountService>();
                var account = await svc.SaveAsync(null, new SaveServiceAccount("Meter gateway", "Posts hour-meter readings from the plant data gateway", admin, ["meters.create", "meters.view"], null), ct);
                var key = await svc.CreateKeyAsync(account, new CreateApiKey("Gateway key", null, today.AddDays(180)), ct);
                Directory.CreateDirectory(secretsFolder);
                await File.WriteAllTextAsync(Path.Combine(secretsFolder, "dev_apikey.txt"),
                    $"API key of service account Meter gateway (organization acme), header X-Api-Key\nkey: {key.Key}\nexpires: {key.ExpiresAt:yyyy-MM-dd}\n", ct);
                parts.Add("service account Meter gateway with one key (value in dev_apikey.txt beside the password file)");
            }

            return parts;
        }, ct);
        Console.WriteLine(summary.Count == 0 ? "identity demo data for acme already seeded; left unchanged" : "acme identity demo data seeded: " + string.Join(", ", summary));
    }
}
