using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tools;

/// <summary>
/// Local development seed (Standards Guide #2, decision D17): two organizations with identical-looking data for the
/// isolation demo, sites and users. Synthetic data only. Idempotent: an organization that exists is left as is.
/// Every dev user's password is read from a file (never committed, never printed).
/// </summary>
public static class DevSeed
{
    private sealed record SeedUser(string Name, string Email, string Role, string? Employee = null);

    private sealed record SeedOrg(string Code, string Name, string Zone, (string Name, string Code, string City, string Region, string Zone)[] Sites, SeedUser[] Users);

    private static readonly SeedOrg[] Orgs =
    [
        new("acme", "Acme Facilities", "America/Chicago",
            [("North Plant", "NP", "Springfield", "IL", "America/Chicago"), ("South Depot", "SD", "Carbondale", "IL", "America/Chicago")],
            [new("Avery Admin", "admin@acme.test", BaselineRoles.Administrator, "A-001"), new("Pat Planner", "planner@acme.test", BaselineRoles.Planner, "A-002"),
             new("Toni Tech", "ops@x.test", BaselineRoles.Technician, "A-003"), new("Audra Auditor", "auditor@acme.test", BaselineRoles.Auditor, "A-004")]),
        new("birch", "Birch Fleet Services", "America/New_York",
            [("Harbor Yard", "HY", "Norfolk", "VA", "America/New_York")],
            [new("Blake Admin", "admin@birch.test", BaselineRoles.Administrator, "B-001"), new("Sam Supervisor", "ops@x.test", BaselineRoles.Supervisor, "B-002")]),
    ];

    public static async Task RunAsync(IServiceProvider root, string passwordFile, CancellationToken ct = default)
    {
        var password = DatabaseOptions.ReadSecretFile(passwordFile);
        foreach (var o in Orgs)
        {
            Guid orgId;
            await using (var scope = root.CreateAsyncScope())
            {
                var platform = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
                var existing = await platform.Set<Organization>().SingleOrDefaultAsync(x => x.Code == o.Code, ct);
                if (existing is not null)
                {
                    orgId = existing.Id;
                }
                else
                {
                orgId = Ids.New();
                platform.Add(new Organization
                {
                    Id = orgId, Code = o.Code, Name = o.Name, Status = "active", DeploymentMode = "installed", DefaultTimeZone = o.Zone,
                    CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
                });
                await platform.SaveChangesAsync(ct);
                }
            }

            var uow = root.GetRequiredService<IUnitOfWork>();
            var seeded = await uow.RunAsync(orgId, async sp =>
            {
                if (await sp.GetRequiredService<AppDbContext>().Set<Credential>().AnyAsync(ct)) return false;
                await sp.GetRequiredService<ITenantProvisioning>().EnsureTenantBaselineAsync(o.Name, ct);
                var sites = sp.GetRequiredService<ISiteService>();
                foreach (var s in o.Sites)
                {
                    await sites.CreateAsync(new SiteInput(s.Name, s.Code, "100 Main Street", null, s.City, s.Region, null, "US", s.Zone, null, null), ct);
                }

                var db = sp.GetRequiredService<AppDbContext>();
                var users = sp.GetRequiredService<UserService>();
                var provisioning = sp.GetRequiredService<ITenantProvisioning>();
                foreach (var u in o.Users)
                {
                    var invited = await users.InviteAsync(new InviteUserRequest(u.Name, u.Email, u.Employee, await provisioning.RoleIdAsync(u.Role, ct), true, null, "Development seed", null), ct);
                    var user = await db.Set<AppUser>().SingleAsync(x => x.Id == invited.UserId, ct);
                    user.Status = "active";
                    var inv = await db.Set<Invitation>().SingleAsync(x => x.Id == invited.InvitationId, ct);
                    inv.Status = "accepted";
                    db.Add(new Credential
                    {
                        OrgId = orgId, Id = Ids.New(), UserId = user.Id, PasswordSetAt = DateTimeOffset.UtcNow,
                        PasswordVerifier = new Microsoft.AspNetCore.Identity.PasswordHasher<object>().HashPassword(user, password),
                    });
                    await db.SaveChangesAsync(ct);
                }

                return true;
            }, ct);
            Console.WriteLine(!seeded ? $"organization {o.Code} already seeded; left unchanged" : $"organization {o.Code} seeded: {o.Sites.Length} site(s), {o.Users.Length} user(s)");
        }

        await DevSeedLocations.RunAsync(root, ct); // R4: node types, location tree, criticality, classes (acme)
        // R4: assets on that structure, statuses, a pending transfer (DevSeed.Assets.cs); runs after the structure seed
        await using (var scope = root.CreateAsyncScope())
        {
            var acme = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<Organization>().Where(x => x.Code == "acme").Select(x => x.Id).SingleAsync(ct);
            await DevSeedAssets.RunAsync(root, acme, "acme", ct);
            await DevSeedMeters.RunAsync(root, acme, "acme", ct); // R5: meters with 30 days of readings on CWP-01 and VAN-01
            await DevSeedAssetRecords.RunAsync(root, acme, "acme", ct); // R5c: documents, parts list, warranty
            await DevSeedImports.RunAsync(root, acme, "acme", ct); // R5a: one committed import batch
            await DevSeedLabels.RunAsync(root, acme, "acme", Path.GetDirectoryName(Path.GetFullPath(passwordFile))!, ct); // R5b labels, operator badge
            await DevSeedIdentity.RunAsync(root, acme, "acme", Path.GetDirectoryName(Path.GetFullPath(passwordFile))!, ct); // R6c qualifications, team, service account
            await DevSeedRequests.RunAsync(root, acme, "acme", ct); // Run 3 R2b: default request queue per site, one routing rule (after the R6c team)
            await DevSeedInventory.RunAsync(root, acme, "acme", passwordFile, ct); // Run 5 R4 (K240): parts people, storerooms, parts, opening stock import, instrument
            await DevSeedRun9Fixtures.RunAsync(root, acme, "acme", ct); // Run 16 R3 (FX16-3): the Run 9 E2E fixtures (dev content, Press 4, manual, hot work)
            await DevSeedPurchasing.RunAsync(root, acme, "acme", ct); // Run 5 R4 (K240): vendors, a requisition awaiting approval, an open purchase order
        }
    }
}
