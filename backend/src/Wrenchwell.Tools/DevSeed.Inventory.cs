using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Catalog;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Imports;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tools;

/// <summary>
/// Run 5 round R4 development seed for the parts area (K240; synthetic data only), organization "acme", through the product services only (no
/// SQL), idempotent (each part is skipped when present): three users invited like the existing ones with the development password file
/// (Robin Storeroom, Storeroom at North Plant; Morgan Supervisor, Supervisor at every site; Riley Storeroom, Storeroom at South Depot only); a
/// storeroom per site with bins; about 25 parts across the categories with units and one case-of-12 conversion; stocking levels at North
/// Plant (one part below its minimum); the opening stock through ONE committed stock_levels import batch (ImportService), so the ledger
/// explains every quantity; and one measuring-instrument asset (a pressure gauge). Vendors, a requisition and an open purchase order come
/// from DevSeed.Purchasing.cs. No secret is written to the repository: passwords come from the development password file.
/// </summary>
public static class DevSeedInventory
{
    public const string NorthRoom = "NP-STORES";
    public const string SouthRoom = "SD-STORES";

    private sealed record SeedUser(string Name, string Email, string Role, string Employee, string? OnlySite);

    private static readonly SeedUser[] Users =
    [
        new("Robin Storeroom", "storeroom@acme.test", BaselineRoles.Storeroom, "A-005", "North Plant"),
        new("Morgan Supervisor", "supervisor@acme.test", BaselineRoles.Supervisor, "A-006", null),
        new("Riley Storeroom", "storeroom.south@acme.test", BaselineRoles.Storeroom, "A-007", "South Depot"),
    ];

    /// <summary>A seeded part: number, description, category code, base unit code, manufacturer, hazardous, shelf life days.</summary>
    internal sealed record SeedPart(string Number, string Description, string Category, string Unit, string? Manufacturer = null, bool Hazardous = false, int? ShelfLife = null);

    internal static readonly SeedPart[] Parts =
    [
        new("BRG-6204-2RS", "Deep groove ball bearing 6204-2RS", "bearings", "each", "Rollway"),
        new("BRG-6205-2RS", "Deep groove ball bearing 6205-2RS", "bearings", "each", "Rollway"),
        new("BRG-UCP205", "Pillow block bearing UCP205", "bearings", "each", "Rollway"),
        new("BLT-A42", "V-belt A42", "belts_and_chains", "each", "Beltco"),
        new("BLT-B55", "V-belt B55", "belts_and_chains", "each", "Beltco"),
        new("CHN-40-1", "Roller chain #40 connecting link", "belts_and_chains", "each", "Beltco"),
        new("FLT-AHU-2424", "Pleated air filter 24 x 24 x 2, MERV 8", "filters", "each", "Airwise"),
        new("FLT-AHU-2025", "Pleated air filter 20 x 25 x 2, MERV 8", "filters", "each", "Airwise"),
        new("FLT-HYD-10", "Hydraulic return filter, 10 micron", "filters", "each", "Liftco"),
        new("FLT-OIL-VAN", "Oil filter, service van", "filters", "each", "Roadmaster"),
        new("ELE-FUSE-30A", "Fuse 30 A, time delay", "electrical", "each", "Ohmline"),
        new("ELE-CONT-3P", "Contactor 3-pole 25 A", "electrical", "each", "Ohmline"),
        new("ELE-LAMP-LED4", "LED tube lamp 4 ft", "electrical", "each", "Ohmline"),
        new("ELE-WIRE-12", "Wire 12 AWG THHN, black", "electrical", "ft", "Ohmline"),
        new("FST-HB-M10-40", "Hex bolt M10 x 40, zinc", "fasteners", "each", "Boltline"),
        new("FST-NUT-M10", "Hex nut M10, zinc", "fasteners", "each", "Boltline"),
        new("FST-WSH-M10", "Flat washer M10, zinc", "fasteners", "each", "Boltline"),
        new("LUB-GRS-EP2", "EP2 grease cartridge 14 oz", "lubricants", "each", "Slickwell", ShelfLife: 1095),
        new("LUB-SPRAY-400", "Spray lubricant 400 ml can", "lubricants", "each", "Slickwell", Hazardous: true, ShelfLife: 730),
        new("LUB-HYD-46", "Hydraulic oil ISO VG 46", "lubricants", "gal", "Slickwell", Hazardous: true),
        new("SEA-MECH-NF200", "Mechanical seal kit for NF-200 pumps", "seals_and_gaskets", "each", "Northfield Pumps"),
        new("SEA-ORING-KIT", "O-ring assortment kit, nitrile", "seals_and_gaskets", "each", "Sealmark"),
        new("SEA-GSK-4IN", "Flange gasket 4 in, non-asbestos", "seals_and_gaskets", "each", "Sealmark"),
        new("OTH-GLOVE-NIT", "Nitrile gloves, box of 100", "other", "box", "Handsafe"),
        new("OTH-TAPE-PTFE", "PTFE thread seal tape", "other", "each", "Sealmark"),
    ];

    /// <summary>Opening stock (stock_levels rows): part, storeroom, bin, quantity, unit cost.</summary>
    private static readonly (string Part, string Room, string Bin, string Qty, string Cost)[] Opening =
    [
        ("BRG-6204-2RS", NorthRoom, "A-01", "12", "7.4000"), ("BRG-6205-2RS", NorthRoom, "A-01", "8", "8.1500"), ("BRG-UCP205", NorthRoom, "A-02", "4", "24.9000"),
        ("BLT-A42", NorthRoom, "A-02", "10", "11.2500"), ("BLT-B55", NorthRoom, "A-02", "6", "14.6000"), ("CHN-40-1", NorthRoom, "MAIN", "20", "1.1000"),
        ("FLT-AHU-2424", NorthRoom, "B-01", "8", "6.8500"), ("FLT-AHU-2025", NorthRoom, "B-01", "16", "6.4000"), ("FLT-HYD-10", SouthRoom, "MAIN", "3", "38.0000"),
        ("FLT-OIL-VAN", SouthRoom, "A-01", "6", "9.9000"), ("ELE-FUSE-30A", NorthRoom, "MAIN", "25", "3.2000"), ("ELE-CONT-3P", NorthRoom, "MAIN", "2", "64.0000"),
        ("ELE-LAMP-LED4", NorthRoom, "MAIN", "30", "5.7500"), ("ELE-WIRE-12", NorthRoom, "MAIN", "500", "0.1800"), ("FST-HB-M10-40", NorthRoom, "A-01", "200", "0.4200"),
        ("FST-NUT-M10", NorthRoom, "A-01", "300", "0.0900"), ("FST-WSH-M10", NorthRoom, "A-01", "300", "0.0500"), ("LUB-GRS-EP2", NorthRoom, "MAIN", "24", "4.6000"),
        ("LUB-SPRAY-400", NorthRoom, "MAIN", "36", "6.2000"), ("LUB-HYD-46", SouthRoom, "MAIN", "15", "21.5000"), ("SEA-MECH-NF200", NorthRoom, "A-02", "2", "189.0000"),
        ("SEA-ORING-KIT", NorthRoom, "A-02", "3", "29.0000"), ("OTH-GLOVE-NIT", NorthRoom, "MAIN", "10", "12.0000"), ("OTH-GLOVE-NIT", SouthRoom, "MAIN", "4", "12.0000"),
    ];

    public static async Task RunAsync(IServiceProvider root, Guid orgId, string orgCode, string passwordFile, CancellationToken ct = default)
    {
        if (orgCode != "acme") return;
        var password = DatabaseOptions.ReadSecretFile(passwordFile);
        var uow = root.GetRequiredService<IUnitOfWork>();
        var summary = await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var done = new List<string>();
            var sites = await (from s in db.Set<Site>() join n in db.Set<LocationNode>() on s.Id equals n.Id select new { s.Id, n.Name }).ToDictionaryAsync(x => x.Name, x => x.Id, ct);

            // 1. the parts people, invited like the existing dev users (password from the development password file, never printed)
            var users = sp.GetRequiredService<UserService>();
            var provisioning = sp.GetRequiredService<ITenantProvisioning>();
            foreach (var u in Users)
            {
                var email = u.Email.ToLowerInvariant();
                if (await db.Set<AppUser>().AnyAsync(x => x.EmailNormalized == email, ct)) continue;
                Guid[]? only = u.OnlySite is { } siteName && sites.TryGetValue(siteName, out var siteId) ? [siteId] : null;
                var invited = await users.InviteAsync(new InviteUserRequest(u.Name, u.Email, u.Employee, await provisioning.RoleIdAsync(u.Role, ct), only is null, only, "Development seed",
                    only?[0]), ct);
                var user = await db.Set<AppUser>().FirstAsync(x => x.Id == invited.UserId, ct);
                user.Status = "active";
                var inv = await db.Set<Invitation>().FirstAsync(x => x.Id == invited.InvitationId, ct);
                inv.Status = "accepted";
                db.Add(new Credential
                {
                    OrgId = orgId, Id = Ids.New(), UserId = user.Id, PasswordSetAt = DateTimeOffset.UtcNow,
                    PasswordVerifier = new Microsoft.AspNetCore.Identity.PasswordHasher<object>().HashPassword(user, password),
                });
                await db.SaveChangesAsync(ct);
                done.Add($"user {u.Name}");
            }

            // 2. a storeroom per site with bins (the storeroom's default bin MAIN comes with it)
            var locations = sp.GetRequiredService<LocationService>();
            foreach (var (siteName, code, name, bins) in new[]
                     {
                         ("North Plant", NorthRoom, "North Plant stores", new[] { "A-01", "A-02", "B-01" }), ("South Depot", SouthRoom, "South Depot stores", new[] { "A-01" }),
                     })
            {
                if (!sites.TryGetValue(siteName, out var siteId)) continue;
                var key = code.ToLowerInvariant();
                var room = await db.Set<StockLocation>().Where(l => l.Kind == "storeroom" && l.SiteId == siteId && l.CodeKey == key && l.Status == "active").Select(l => (Guid?)l.Id)
                    .FirstOrDefaultAsync(ct);
                if (room is null)
                {
                    room = (await locations.CreateAsync(new LocationBody("storeroom", siteId, null, code, name, "Development seed storeroom", null), ct)).Id;
                    done.Add($"storeroom {code}");
                }

                foreach (var bin in bins)
                {
                    var binKey = bin.ToLowerInvariant();
                    if (await db.Set<StockLocation>().AnyAsync(l => l.Kind == "bin" && l.ParentId == room && l.CodeKey == binKey && l.Status == "active", ct)) continue;
                    await locations.CreateAsync(new LocationBody("bin", null, room, bin, null, null, null), ct);
                }
            }

            // 3. the parts (organization-wide), one case-of-12 conversion, stocking levels at North Plant
            var parts = sp.GetRequiredService<PartService>();
            var units = await db.Set<UnitOfMeasure>().ToDictionaryAsync(u => u.CodeKey, u => u.Id, ct);
            var categories = (await (from v in db.Set<ConfigListValue>() join l in db.Set<ConfigList>() on v.ListId equals l.Id
                                    where l.OwningArea == "inventory" && l.Kind == "category" select new { v.Code, v.Id }).ToListAsync(ct))
                .GroupBy(x => x.Code).ToDictionary(g => g.Key, g => (Guid?)g.First().Id);
            var created = 0;
            foreach (var p in Parts)
            {
                var key = p.Number.ToLowerInvariant();
                if (await db.Set<Part>().AnyAsync(x => x.PartNumberKey == key, ct)) continue;
                await parts.CreateAsync(new PartBody(p.Number, p.Description, p.Manufacturer, null, categories.GetValueOrDefault(p.Category), units[p.Unit.ToLowerInvariant()], p.Hazardous,
                    p.ShelfLife, null, null), ct);
                created++;
            }

            if (created > 0) done.Add($"{created} parts");
            var spray = await db.Set<Part>().FirstAsync(x => x.PartNumberKey == "lub-spray-400", ct);
            if (!await db.Set<PartUomConversion>().AnyAsync(c => c.PartId == spray.Id && c.UnitId == units["case"] && c.RetiredAt == null, ct))
            {
                await parts.AddConversionAsync(spray.Id, new ConversionBody(units["case"], 12m, ForPurchase: true, ForIssue: false), ct);
                done.Add("conversion case of 12 on LUB-SPRAY-400");
            }

            if (sites.TryGetValue("North Plant", out var north))
            {
                var northKey = NorthRoom.ToLowerInvariant();
                var northRoom = await db.Set<StockLocation>().FirstAsync(l => l.Kind == "storeroom" && l.SiteId == north && l.CodeKey == northKey && l.Status == "active", ct);
                foreach (var (number, min, max, lead) in new[]
                         {
                             ("FLT-AHU-2424", 12m, 36m, 7), ("BRG-6204-2RS", 6m, 20m, 10), ("FST-HB-M10-40", 100m, 400m, 5), ("LUB-GRS-EP2", 12m, 48m, 5), ("BLT-A42", 4m, 12m, 14),
                         })
                {
                    var part = await db.Set<Part>().FirstAsync(x => x.PartNumberKey == number.ToLower(), ct);
                    if (await db.Set<PartStoreroomSetting>().AnyAsync(s => s.PartId == part.Id && s.StoreroomId == northRoom.Id, ct)) continue;
                    await parts.SetStoreroomAsync(part.Id, northRoom.Id, new StoreroomSettingBody(min, max, lead, null, true, null), ct);
                    done.Add($"stocking levels of {number} at {NorthRoom}");
                }
            }

            // 4. one measuring instrument (calibration demo), flagged through the calibration service
            if (!await db.Set<Asset>().AnyAsync(a => a.TagNormalized == "pg-01", ct))
            {
                var classes = sp.GetRequiredService<AssetClassService>();
                if (!await db.Set<AssetClass>().AnyAsync(c => c.Name == "Measuring instruments", ct))
                    await classes.CreateAsync(new SaveAssetClass("Measuring instruments", "Gauges, meters and test instruments that are calibrated", null, null, null, null, [], null,
                        "Development seed"), ct);
                var cls = await db.Set<AssetClass>().Where(c => c.Name == "Measuring instruments").Select(c => c.Id).FirstAsync(ct);
                var room = await db.Set<LocationNode>().Where(n => n.NameNormalized == "pump room" && !n.IsRoot).Select(n => (Guid?)n.Id).FirstOrDefaultAsync(ct);
                if (room is { } loc)
                {
                    var asset = await sp.GetRequiredService<AssetService>().CreateAsync(new CreateAsset(null, "Digital pressure gauge 1", cls, loc, null, "PG-01",
                        "Test gauge 0 to 300 psi used on pump checks", "Gaugeline", "DG-300", "GL-30017", null, false, new DateOnly(2025, 3, 1), new DateOnly(2025, 2, 10), 640m, 700m,
                        "Valley Supply", false, false, [AssetWarningCodes.SimilarName, AssetWarningCodes.NamingConvention, AssetWarningCodes.DuplicateSerial], null, null), ct);
                    await sp.GetRequiredService<CalibrationService>().SetInstrumentAsync(asset.Id, new MeasuringInstrumentBody(true), ct);
                    done.Add("measuring instrument PG-01");
                }
            }

            return done;
        }, ct);
        Console.WriteLine(summary.Count == 0 ? "parts demo data for acme already seeded; left unchanged" : "acme parts demo data seeded: " + string.Join(", ", summary));

        // 5. the opening stock through ONE committed stock_levels import batch (the ledger explains each quantity); skipped once any seeded part has a ledger row
        var batch = await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var keys = Parts.Select(p => p.Number.ToLowerInvariant()).ToList();
            var ids = await db.Set<Part>().Where(p => keys.Contains(p.PartNumberKey)).Select(p => p.Id).ToListAsync(ct);
            if (ids.Count == 0 || await db.Set<StockTransaction>().AnyAsync(t => ids.Contains(t.PartId), ct)) return null;
            var svc = sp.GetRequiredService<ImportService>();
            var columns = svc.Template("stock_levels").Columns.Select(c => c.Name).ToList();
            var sb = new StringBuilder().Append(string.Join(",", columns)).Append('\n');
            foreach (var o in Opening)
            {
                var row = new Dictionary<string, string>
                {
                    ["part_number"] = o.Part, ["storeroom_code"] = o.Room, ["bin_code"] = o.Bin, ["quantity"] = o.Qty, ["unit_cost_usd"] = o.Cost, ["reason"] = "Opening count (development seed)",
                };
                sb.Append(string.Join(",", columns.Select(c => row.GetValueOrDefault(c, string.Empty)))).Append('\n');
            }

            var (staged, _) = await svc.UploadAsync(new UploadImport("stock_levels", "acme-opening-stock.csv", Convert.ToBase64String(Encoding.UTF8.GetBytes(sb.ToString()))), ct);
            var dry = await svc.DryRunAsync(staged.Id, new RunImport(ImportModes.CreateOnly, false, staged.RowVersion), ct);
            var done = await svc.CommitAsync(staged.Id, new RunImport(ImportModes.CreateOnly, false, dry.RowVersion), ct);
            return $"{done.BatchNumber} {done.Status}: {done.Counts.Created.ToString(CultureInfo.InvariantCulture)} ledger rows";
        }, ct);
        Console.WriteLine(batch is null ? "acme opening stock already loaded; left unchanged" : $"acme opening stock import {batch}");
    }
}
