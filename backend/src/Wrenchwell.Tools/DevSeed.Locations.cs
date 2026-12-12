using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Catalog;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.Modules.Locations;
using Wrenchwell.Modules.Locations.Contracts;

namespace Wrenchwell.Tools;

/// <summary>
/// R4 development seed for the acme organization (synthetic data only): location node types (Building, Floor, Room), a
/// small building/floor/room tree under the existing sites, a written criticality scale A/B/C and three generic asset
/// classes. Idempotent: what exists is left as is. Runs through the product services, so every row is audited.
/// </summary>
public static class DevSeedLocations
{
    private const string OrgCode = "acme";

    public static async Task RunAsync(IServiceProvider root, CancellationToken ct = default)
    {
        Guid orgId;
        await using (var scope = root.CreateAsyncScope())
        {
            var org = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<Organization>().SingleOrDefaultAsync(o => o.Code == OrgCode, ct);
            if (org is null) return;
            orgId = org.Id;
        }

        var summary = await root.GetRequiredService<IUnitOfWork>().RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var types = sp.GetRequiredService<LocationTypeService>();
            var locations = sp.GetRequiredService<LocationService>();
            var criticality = sp.GetRequiredService<CriticalityService>();
            var classes = sp.GetRequiredService<AssetClassService>();
            var done = new List<string>();

            // node types: Site (root) > Building > Floor > Room (a room may also sit directly in a building)
            var site = await types.EnsureRootTypeAsync(ct);
            async Task<Guid> TypeAsync(string name, string guidance, params Guid[] parents)
            {
                var existing = await db.Set<LocationNodeType>().SingleOrDefaultAsync(t => t.Name == name, ct);
                if (existing is not null) return existing.Id;
                done.Add($"type {name}");
                return (await types.CreateAsync(new SaveLocationType(name, guidance, parents, null, "Development seed"), ct)).Id;
            }

            var building = await TypeAsync("Building", "A building on a site", site.Id);
            var floor = await TypeAsync("Floor", "A floor or area of a building", building);
            var room = await TypeAsync("Room", "A room on a floor, or directly in a building", floor, building);

            // tree under the existing sites (North Plant NP, South Depot SD)
            async Task<Guid?> NodeAsync(Guid? parent, string name, string code, Guid type, string? description = null)
            {
                if (parent is null) return null;
                var existing = await db.Set<LocationNode>().SingleOrDefaultAsync(n => n.ParentId == parent && n.ShortCode == code, ct);
                if (existing is not null) return existing.Id;
                done.Add($"location {name}");
                return (await locations.CreateAsync(new LocationInput(name, type, parent, code, description, null), ct)).Id;
            }

            async Task<Guid?> SiteIdAsync(string code) => await db.Set<LocationNode>().Where(n => n.IsRoot && n.ShortCode == code).Select(n => (Guid?)n.Id).SingleOrDefaultAsync(ct);
            var north = await SiteIdAsync("NP");
            var bldA = await NodeAsync(north, "Building A", "BLDA", building, "Main production building");
            var f1 = await NodeAsync(bldA, "Floor 1", "F1", floor);
            await NodeAsync(f1, "Pump room", "PR", room, "Transfer and coolant pumps");
            await NodeAsync(f1, "Boiler room", "BR", room);
            var f2 = await NodeAsync(bldA, "Floor 2", "F2", floor);
            await NodeAsync(f2, "Plant office", "OF2", room);
            await NodeAsync(bldA, "Roof", "ROOF", room, "Rooftop plant");
            var bldB = await NodeAsync(north, "Building B", "BLDB", building, "Warehouse");
            await NodeAsync(bldB, "Loading dock", "DOCK", room);
            var garage = await NodeAsync(await SiteIdAsync("SD"), "Garage", "GAR", building, "Vehicle garage");
            await NodeAsync(garage, "Bay 1", "B1", room);
            await NodeAsync(garage, "Bay 2", "B2", room);

            // criticality: write the consequence text of the default levels while they still carry the pending text
            await criticality.EnsureAsync(ct);
            var consequences = new Dictionary<string, string>
            {
                ["A"] = "Failure stops production or a critical service; no workaround is available.",
                ["B"] = "Production slows; a spare or a workaround is available.",
                ["C"] = "Little or no effect on operations; repair when convenient.",
            };
            var scale = await criticality.GetAsync(ct);
            foreach (var level in scale.Levels)
            {
                if (consequences.TryGetValue(level.Label, out var text) && level.ConsequenceText == CriticalityService.PendingConsequence(level.Label))
                {
                    await criticality.UpdateLevelAsync(level.Id, new SaveCriticalityLevel(level.Label, text, level.RowVersion, "Development seed"), ct);
                    done.Add($"criticality {level.Label}");
                }
            }

            // three generic classes (no regulatory values; the rates are a customer's own figures)
            var levels = (await criticality.GetAsync(ct)).Levels.ToDictionary(l => l.Label, l => l.Id);
            async Task ClassAsync(string name, string description, string? naming, string level, decimal? rate)
            {
                if (await db.Set<AssetClass>().AnyAsync(c => c.Name == name, ct)) return;
                await classes.CreateAsync(new SaveAssetClass(name, description, null, naming, levels.GetValueOrDefault(level), rate, [], null, "Development seed"), ct);
                done.Add($"class {name}");
            }

            await ClassAsync("Pumps", "Centrifugal and positive displacement pumps", "PMP-{site}-{nnn}", "B", 120.00m);
            await ClassAsync("Air handling units", "Air handling and ventilation units", "AHU-{building}-{nn}", "A", 300.00m);
            await ClassAsync("Vehicles", "Fleet vehicles and mobile equipment", "VEH-{nnnn}", "C", null);
            await ClassAsync("Motors", "Electric motors and drives", null, "B", null);
            await ClassAsync("Fans", "Supply, return and exhaust fans", null, "C", null);
            await ClassAsync("Compressors", "Air compressors", null, "B", null);
            return done;
        }, ct);
        Console.WriteLine(summary.Count == 0 ? $"organization {OrgCode}: locations, classes and criticality already seeded; left unchanged"
            : $"organization {OrgCode}: seeded {summary.Count} structure item(s) ({string.Join(", ", summary)})");
    }
}
