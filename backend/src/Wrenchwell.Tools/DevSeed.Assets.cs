using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tools;

/// <summary>
/// Round R4 development seed for assets (synthetic data only), organization "acme": a chilled-water pump set with two
/// components, a condenser pump, two air handling units (one with two fans, one out of service with a reason), three
/// vehicles at the depot (one with a transfer pending), and one retired compressor. The classes and locations it needs
/// are created only when missing (matched by name: the Catalog and Locations seeds create some of the same). Assets
/// are created through AssetService so closure rows, tag history and audit events are real. Idempotent: skipped when
/// the first seeded tag already exists.
/// </summary>
public static class DevSeedAssets
{
    private sealed record SeedAsset(string Tag, string Name, string Class, string Location, string? Parent = null, string? Manufacturer = null, string? Model = null,
        string? Serial = null, bool Safety = false, decimal? Cost = null);

    private static readonly string[] Classes = ["Pumps", "Motors", "Fans", "Air handling units", "Vehicles", "Compressors"]; // created by DevSeed.Locations.cs

    // location paths below the site; the first segment is the site name from DevSeed
    private static readonly string[] Locations = ["Pump room", "Boiler room", "Roof", "Bay 1"]; // created by DevSeed.Locations.cs

    private static readonly SeedAsset[] Assets =
    [
        new("CWP-01", "Chilled water pump set 1", "Pumps", "Pump room", Manufacturer: "Northfield Pumps", Model: "NF-200", Serial: "NFP-20031", Safety: false, Cost: 18500m),
        new("CWP-01-M", "CWP-01 drive motor", "Motors", "Pump room", Parent: "CWP-01", Manufacturer: "Ohmline", Model: "OL-30", Serial: "OL3-7781"),
        new("CWP-01-P", "CWP-01 pump end", "Pumps", "Pump room", Parent: "CWP-01", Manufacturer: "Northfield Pumps", Model: "NF-200-PE", Serial: "NFP-20032"),
        new("CDP-01", "Condenser water pump", "Pumps", "Pump room", Manufacturer: "Northfield Pumps", Model: "NF-150", Serial: "NFP-15007", Cost: 12400m),
        new("AHU-01", "Air handling unit 1", "Air handling units", "Roof", Manufacturer: "Airwise", Model: "AW-12", Serial: "AW12-0091", Cost: 64000m),
        new("AHU-01-SF", "AHU-01 supply fan", "Fans", "Roof", Parent: "AHU-01", Manufacturer: "Airwise", Model: "AW-SF"),
        new("AHU-01-RF", "AHU-01 return fan", "Fans", "Roof", Parent: "AHU-01", Manufacturer: "Airwise", Model: "AW-RF"),
        new("AHU-02", "Air handling unit 2", "Air handling units", "Boiler room", Manufacturer: "Airwise", Model: "AW-08", Serial: "AW08-0144", Cost: 41000m),
        new("VAN-01", "Service van 1", "Vehicles", "Bay 1", Manufacturer: "Roadmaster", Model: "Transit 350", Serial: "RM-VIN-0001", Cost: 38000m),
        new("VAN-02", "Service van 2", "Vehicles", "Bay 1", Manufacturer: "Roadmaster", Model: "Transit 350", Serial: "RM-VIN-0002", Cost: 38000m),
        new("FLT-01", "Forklift 1", "Vehicles", "Bay 1", Manufacturer: "Liftco", Model: "LC-25", Serial: "LC25-3310", Safety: true, Cost: 29000m),
        new("CMP-OLD", "Old air compressor", "Compressors", "Boiler room", Manufacturer: "Pressline", Model: "PL-5"),
    ];

    public static async Task RunAsync(IServiceProvider root, Guid orgId, string orgCode, CancellationToken ct = default)
    {
        if (orgCode != "acme") return;
        var uow = root.GetRequiredService<IUnitOfWork>();
        var seeded = await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            if (await db.Set<Asset>().AnyAsync(a => a.TagNormalized == "cwp-01", ct)) return false;
            var classes = await EnsureClassesAsync(db, orgId, ct);
            var locations = await EnsureLocationsAsync(db, orgId, ct);
            var svc = sp.GetRequiredService<AssetService>();
            var ids = new Dictionary<string, Guid>();
            foreach (var a in Assets)
            {
                var created = await svc.CreateAsync(new CreateAsset(null, a.Name, classes[a.Class], locations[a.Location], a.Parent is null ? null : ids[a.Parent], a.Tag, null,
                    a.Manufacturer, a.Model, a.Serial, null, a.Safety, new DateOnly(2025, 3, 1), new DateOnly(2025, 2, 10), a.Cost, a.Cost is null ? null : a.Cost * 1.2m,
                    a.Cost is null ? null : "Example Supply Co", false, false,
                    [AssetWarningCodes.ParentInOtherLocation, AssetWarningCodes.SimilarName, AssetWarningCodes.DuplicateSerial, AssetWarningCodes.NamingConvention], null, null), ct);
                ids[a.Tag] = created.Id;
            }

            // AHU-02 out of service with a reason from the configured list
            var breakdown = await ListValueAsync(db, "out-of-service reason", "breakdown", ct);
            var ahu2 = await svc.DetailAsync(ids["AHU-02"], ct);
            await svc.ChangeStatusAsync(ahu2.Id, new ChangeStatus("out_of_service", breakdown, "Supply fan bearing seized", null, null, ahu2.RowVersion), ct);

            // the old compressor is retired (replaced)
            var replaced = await ListValueAsync(db, "retirement reason", "replaced", ct);
            var old = await svc.DetailAsync(ids["CMP-OLD"], ct);
            await svc.RetireAsync(old.Id, new RetireAsset(replaced, "Replaced by the plant air system", null, null, null, old.RowVersion), ct);

            // a transfer pending approval, requested by the planner: forklift from the depot to the plant
            var planner = await db.Set<AppUser>().Where(u => u.EmailNormalized == "planner@acme.test").Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
            if (planner is { } plannerId)
            {
                sp.GetRequiredService<ActorContext>().SetUser(orgId, plannerId, "Pat Planner", null);
                var relocation = await ListValueAsync(db, "transfer reason", "relocation", ct);
                await sp.GetRequiredService<TransferService>().RequestAsync(new RequestTransfer(ids["FLT-01"], locations["Boiler room"], relocation, "Needed for the plant shutdown", false), ct);
            }

            return true;
        }, ct);
        Console.WriteLine(seeded ? $"organization {orgCode}: {Assets.Length} asset(s) seeded" : $"organization {orgCode}: assets already seeded; left unchanged");
    }

    private static async Task<Dictionary<string, Guid>> EnsureClassesAsync(AppDbContext db, Guid orgId, CancellationToken ct)
    {
        var result = new Dictionary<string, Guid>();
        foreach (var name in Classes)
        {
            var n = name.ToLowerInvariant();
            var existing = await db.Set<AssetClass>().Where(c => c.NameNormalized == n).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct);
            if (existing is null) throw new InvalidOperationException($"seed class {name} is missing: the structure seed runs first");

            result[name] = existing.Value;
        }

        return result;
    }

    private static async Task<Dictionary<string, Guid>> EnsureLocationsAsync(AppDbContext db, Guid orgId, CancellationToken ct)
    {
        var result = new Dictionary<string, Guid>();
        foreach (var name in Locations)
        {
            var n = name.ToLowerInvariant();
            result[name] = await db.Set<LocationNode>().Where(x => x.NameNormalized == n && !x.IsRoot).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct)
                ?? throw new InvalidOperationException($"seed location {name} is missing: the structure seed runs first");
        }

        return result;
    }

    private static async Task<Guid?> ListValueAsync(AppDbContext db, string listName, string code, CancellationToken ct) =>
        await (from v in db.Set<ConfigListValue>()
               join l in db.Set<ConfigList>() on v.ListId equals l.Id
               where l.NameNormalized == listName && v.Code == code
               select (Guid?)v.Id).SingleOrDefaultAsync(ct);
}
