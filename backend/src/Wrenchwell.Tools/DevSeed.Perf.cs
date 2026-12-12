using System.Globalization;
using System.Security.Cryptography;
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
using Wrenchwell.Modules.Locations;
using Wrenchwell.Modules.Locations.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tools;

/// <summary>
/// Run 8 MR8-27 (performance pass, not shipped in the product, local run-scoped dev database only): ONE dedicated
/// performance organization (default code "perf8") with a technician whose mobile download is larger than the volume
/// assumptions - 200 open work orders assigned to that technician (each with one asset line and two catalogue part lines),
/// 300 assets, 25 000 parts stocked across the technician's two storerooms, and 500 registered devices. Synthetic data only,
/// never mixed with the demo organizations: every generated record carries the "PF8" tag (asset tags PF8-A-nnnn, part
/// numbers PF8-P-nnnnnn, storerooms PF8-SA / PF8-SB, work order titles "PF8 perf job nnn", device names "PF8 device nnn",
/// users perf.tech@perf8.test and perf.admin@perf8.test). Built through the product services (sites, users, structure,
/// assets, the parts and stock_levels imports, work order create / approve / assign / part lines), so every row passes the
/// same checks and audit as a real one; devices are registry rows written in the tenant scope (no service creates a device
/// without a sign-in). Idempotent: each part tops up to the asked count and leaves what exists; one failed work order rolls
/// back alone (its own unit of work) and the next run retries it. Nothing is ever deleted. The users' password is read from
/// the development password file (never printed). The technician has no second factor yet: scripts/perf/run8-measure.mjs
/// enrols one on its first run through the public enrolment routes (the organization keeps mfa.required_for_staff).
/// </summary>
public static class DevSeedPerf
{
    public const string DefaultOrgCode = "perf8";
    public const string TechEmail = "perf.tech@perf8.test";
    public const string AdminEmail = "perf.admin@perf8.test";
    private const string Tag = "PF8";
    private const string Reason = "Performance data set (MR8-27)";
    private const int ImportChunk = 5000; // rule inventory.import max_rows (5000 by default)
    private static readonly string[] Rooms = ["PF8-SA", "PF8-SB"];
    private static readonly string[] Bins = ["B01", "B02", "B03", "B04"];

    public sealed record Options(string OrgCode, int WorkOrders, int Assets, int Parts, int Devices);

    public static Options ParseOptions(string[] args)
    {
        string? Arg(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        int Count(string name, int fallback, int max)
        {
            var v = Arg(name);
            if (v is null) return fallback;
            if (!int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 0 || n > max)
                throw new InvalidOperationException($"{name} takes a whole number from 0 to {max}.");
            return n;
        }

        var org = Arg("--org") ?? DefaultOrgCode;
        if (!System.Text.RegularExpressions.Regex.IsMatch(org, "^perf[a-z0-9]{0,12}$"))
            throw new InvalidOperationException("--org must be a dedicated performance organization code (perf followed by letters or digits).");
        return new Options(org, Count("--work-orders", 200, 2000), Count("--assets", 300, 9999), Count("--parts", 25000, 200000), Count("--devices", 500, 5000));
    }

    public static async Task RunAsync(IServiceProvider root, string passwordFile, Options o, CancellationToken ct = default)
    {
        var password = DatabaseOptions.ReadSecretFile(passwordFile);
        var uow = root.GetRequiredService<IUnitOfWork>();
        var orgId = await EnsureOrganizationAsync(root, o.OrgCode, ct);

        // 1. baseline, two sites and the two people (the DevSeed path: invited, made active, password from the file)
        await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            if (!await db.Set<Site>().AnyAsync(ct))
            {
                await sp.GetRequiredService<ITenantProvisioning>().EnsureTenantBaselineAsync("Performance organization (MR8-27, generated)", ct);
                var sites = sp.GetRequiredService<ISiteService>();
                await sites.CreateAsync(new SiteInput("PF8 Plant", "PFP", "100 Main Street", null, "Springfield", "IL", null, "US", "America/Chicago", null, null), ct);
                await sites.CreateAsync(new SiteInput("PF8 Depot", "PFD", "100 Main Street", null, "Carbondale", "IL", null, "US", "America/Chicago", null, null), ct);
            }

            var users = sp.GetRequiredService<UserService>();
            var provisioning = sp.GetRequiredService<ITenantProvisioning>();
            foreach (var (name, email, role, employee) in new[]
                     {
                         ("PF8 Admin", AdminEmail, BaselineRoles.Administrator, "PF8-001"), ("PF8 Technician", TechEmail, BaselineRoles.Technician, "PF8-002"),
                     })
            {
                if (await db.Set<AppUser>().AnyAsync(x => x.EmailNormalized == email, ct)) continue;
                var invited = await users.InviteAsync(new InviteUserRequest(name, email, employee, await provisioning.RoleIdAsync(role, ct), true, null, Reason, null), ct);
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
                Console.WriteLine($"perf: user {email} created");
            }

            return true;
        }, ct);

        var (adminId, techId) = await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return (await db.Set<AppUser>().Where(u => u.EmailNormalized == AdminEmail).Select(u => u.Id).SingleAsync(ct),
                await db.Set<AppUser>().Where(u => u.EmailNormalized == TechEmail).Select(u => u.Id).SingleAsync(ct));
        }, ct);

        await StructureAsync(uow, orgId, ct);
        await AssetsAsync(uow, orgId, o.Assets, ct);
        await StoreroomsAsync(uow, orgId, ct);
        await PartsAsync(uow, orgId, o.Parts, ct);
        await StockAsync(uow, orgId, ct);
        await WorkOrdersAsync(uow, orgId, adminId, techId, o.WorkOrders, ct);
        await DevicesAsync(uow, orgId, adminId, o.Devices, ct);
        Console.WriteLine($"perf: organization {o.OrgCode} done; run scripts/perf/run8-scale.ps1 -VerifyOnly for the per-organization counts");
    }

    private static async Task<Guid> EnsureOrganizationAsync(IServiceProvider root, string code, CancellationToken ct)
    {
        await using var scope = root.CreateAsyncScope();
        var platform = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var existing = await platform.Set<Organization>().SingleOrDefaultAsync(x => x.Code == code, ct);
        if (existing is not null) return existing.Id;
        var id = Ids.New();
        platform.Add(new Organization
        {
            Id = id, Code = code, Name = "PF8 Performance (generated, MR8-27)", Status = "active", DeploymentMode = "installed", DefaultTimeZone = "America/Chicago",
            CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
        });
        await platform.SaveChangesAsync(ct);
        Console.WriteLine($"perf: organization {code} created");
        return id;
    }

    // ------------------------------------------------------------------ 2. structure: Building > Room types, 10 rooms per site, two classes

    private static async Task StructureAsync(IUnitOfWork uow, Guid orgId, CancellationToken ct) =>
        await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var types = sp.GetRequiredService<LocationTypeService>();
            var locations = sp.GetRequiredService<Wrenchwell.Modules.Locations.LocationService>();
            var site = await types.EnsureRootTypeAsync(ct);
            async Task<Guid> TypeAsync(string name, Guid parent) =>
                await db.Set<LocationNodeType>().Where(t => t.Name == name).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct)
                ?? (await types.CreateAsync(new SaveLocationType(name, $"{name} (performance data set)", [parent], null, Reason), ct)).Id;
            var building = await TypeAsync("Building", site.Id);
            var room = await TypeAsync("Room", building);

            var roots = await db.Set<LocationNode>().Where(n => n.IsRoot).OrderBy(n => n.ShortCode).Select(n => new { n.ShortCode, n.Id }).ToListAsync(ct);
            foreach (var root in roots)
            {
                var (code, siteId) = (root.ShortCode ?? "PF", root.Id);
                var bCode = $"{code}-B1";
                var b = await db.Set<LocationNode>().Where(n => n.ParentId == siteId && n.ShortCode == bCode).Select(n => (Guid?)n.Id).SingleOrDefaultAsync(ct)
                        ?? (await locations.CreateAsync(new LocationInput($"PF8 building {code}", building, siteId, bCode, null, null), ct)).Id;
                for (var r = 1; r <= 10; r++)
                {
                    var rCode = $"{code}-R{r:D2}";
                    if (await db.Set<LocationNode>().AnyAsync(n => n.ParentId == b && n.ShortCode == rCode, ct)) continue;
                    await locations.CreateAsync(new LocationInput($"PF8 room {code} {r:D2}", room, b, rCode, null, null), ct);
                }
            }

            var classes = sp.GetRequiredService<AssetClassService>();
            foreach (var (name, description) in new[] { ("PF8 Pumps", "Generated pumps (performance data set)"), ("PF8 Motors", "Generated motors (performance data set)") })
            {
                if (await db.Set<AssetClass>().AnyAsync(c => c.Name == name, ct)) continue;
                await classes.CreateAsync(new SaveAssetClass(name, description, null, null, null, null, [], null, Reason), ct);
            }

            return true;
        }, ct);

    // ------------------------------------------------------------------ 3. assets (AssetService: closure rows, tag history, audit)

    private static async Task AssetsAsync(IUnitOfWork uow, Guid orgId, int target, CancellationToken ct)
    {
        var made = 0;
        while (true)
        {
            // batches of 50 per unit of work keep each transaction short
            var created = await uow.RunAsync<int>(orgId, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var have = (await db.Set<Asset>().Where(a => a.TagNormalized.StartsWith("pf8-a-")).Select(a => a.TagNormalized).ToListAsync(ct)).ToHashSet();
                var todo = Enumerable.Range(1, target).Where(i => !have.Contains($"pf8-a-{i:D4}")).Take(50).ToList();
                if (todo.Count == 0) return 0;
                var rooms = await db.Set<LocationNode>().Where(x => !x.IsRoot && x.ShortCode != null && x.ShortCode.Contains("-R"))
                    .OrderBy(x => x.ShortCode).Select(x => x.Id).ToListAsync(ct);
                var classIds = await db.Set<AssetClass>().Where(c => c.Name.StartsWith("PF8 ")).OrderBy(c => c.Name).Select(c => c.Id).ToListAsync(ct);
                if (rooms.Count == 0 || classIds.Count == 0) throw new InvalidOperationException("perf structure is missing (rooms or classes)");
                var svc = sp.GetRequiredService<AssetService>();
                foreach (var i in todo)
                {
                    await svc.CreateAsync(new CreateAsset(null, $"PF8 generated asset {i:D4}", classIds[i % classIds.Count], rooms[i % rooms.Count], null, $"{Tag}-A-{i:D4}", null,
                        "Perfline", $"PL-{i % 7}", $"PF8-SN-{i:D6}", null, false, new DateOnly(2025, 3, 1), new DateOnly(2025, 2, 10), null, null, null, false, false,
                        [AssetWarningCodes.ParentInOtherLocation, AssetWarningCodes.SimilarName, AssetWarningCodes.DuplicateSerial, AssetWarningCodes.NamingConvention], null, null), ct);
                }

                return todo.Count;
            }, ct);
            if (created == 0) break;
            made += created;
        }

        Console.WriteLine($"perf: assets created this run: {made} (target {target})");
    }

    // ------------------------------------------------------------------ 4. storerooms (one per site) with four bins each

    private static async Task StoreroomsAsync(IUnitOfWork uow, Guid orgId, CancellationToken ct) =>
        await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var locations = sp.GetRequiredService<Wrenchwell.Modules.Inventory.LocationService>();
            var sites = await db.Set<Site>().OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(ct);
            for (var i = 0; i < Rooms.Length && i < sites.Count; i++)
            {
                var key = Rooms[i].ToLowerInvariant();
                var room = await db.Set<StockLocation>().Where(l => l.Kind == "storeroom" && l.CodeKey == key && l.Status == "active").Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct)
                           ?? (await locations.CreateAsync(new LocationBody("storeroom", sites[i], null, Rooms[i], $"PF8 stores {i + 1}", "Performance data set storeroom", null), ct)).Id;
                foreach (var bin in Bins)
                {
                    var binKey = bin.ToLowerInvariant();
                    if (await db.Set<StockLocation>().AnyAsync(l => l.Kind == "bin" && l.ParentId == room && l.CodeKey == binKey && l.Status == "active", ct)) continue;
                    await locations.CreateAsync(new LocationBody("bin", null, room, bin, null, null, null), ct);
                }
            }

            return true;
        }, ct);

    // ------------------------------------------------------------------ 5. parts (the parts import, 5000 rows per committed batch)

    private static async Task PartsAsync(IUnitOfWork uow, Guid orgId, int target, CancellationToken ct)
    {
        while (true)
        {
            var report = await uow.RunAsync<string?>(orgId, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var have = (await db.Set<Part>().Where(p => p.PartNumberKey.StartsWith("pf8-p-")).Select(p => p.PartNumberKey).ToListAsync(ct)).ToHashSet();
                var missing = Enumerable.Range(1, target).Select(i => $"{Tag}-P-{i:D6}").Where(n => !have.Contains(n.ToLowerInvariant())).Take(ImportChunk).ToList();
                if (missing.Count == 0) return null;
                var svc = sp.GetRequiredService<ImportService>();
                var columns = svc.Template("parts").Columns.Select(c => c.Name).ToList();
                var csv = Csv(columns, missing.Select(n => new Dictionary<string, string>
                {
                    ["part_number"] = n, ["description"] = $"PF8 generated part {n[^6..]}", ["base_unit_code"] = "each", ["manufacturer"] = "Perfline",
                }));
                return await ImportAsync(svc, "parts", $"pf8-parts-{missing[0]}.csv", csv, ct);
            }, ct);
            if (report is null) break;
            Console.WriteLine($"perf: parts import {report}");
        }
    }

    // ------------------------------------------------------------------ 6. opening stock (stock_levels import) for every PF8 part without a ledger row

    private static async Task StockAsync(IUnitOfWork uow, Guid orgId, CancellationToken ct)
    {
        while (true)
        {
            var report = await uow.RunAsync<string?>(orgId, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var unstocked = await db.Set<Part>().Where(p => p.PartNumberKey.StartsWith("pf8-p-") && !db.Set<StockTransaction>().Any(t => t.PartId == p.Id))
                    .OrderBy(p => p.PartNumberKey).Select(p => p.PartNumber).Take(ImportChunk).ToListAsync(ct);
                if (unstocked.Count == 0) return null;
                var svc = sp.GetRequiredService<ImportService>();
                var columns = svc.Template("stock_levels").Columns.Select(c => c.Name).ToList();
                var csv = Csv(columns, unstocked.Select(n =>
                {
                    var k = int.Parse(n[^6..], CultureInfo.InvariantCulture);
                    return new Dictionary<string, string>
                    {
                        ["part_number"] = n, ["storeroom_code"] = Rooms[k % Rooms.Length], ["bin_code"] = Bins[(k / Rooms.Length) % Bins.Length],
                        ["quantity"] = (1 + k % 50).ToString(CultureInfo.InvariantCulture), ["unit_cost_usd"] = (1m + k % 100).ToString("0.0000", CultureInfo.InvariantCulture),
                        ["reason"] = "Opening count (performance data set)",
                    };
                }));
                return await ImportAsync(svc, "stock_levels", $"pf8-stock-{unstocked[0]}.csv", csv, ct);
            }, ct);
            if (report is null) break;
            Console.WriteLine($"perf: stock_levels import {report}");
        }
    }

    private static string Csv(IReadOnlyList<string> columns, IEnumerable<Dictionary<string, string>> rows)
    {
        var sb = new StringBuilder().Append(string.Join(",", columns)).Append('\n');
        foreach (var row in rows) sb.Append(string.Join(",", columns.Select(c => row.GetValueOrDefault(c, string.Empty)))).Append('\n');
        return sb.ToString();
    }

    private static async Task<string> ImportAsync(ImportService svc, string kind, string fileName, string csv, CancellationToken ct)
    {
        var (staged, _) = await svc.UploadAsync(new UploadImport(kind, fileName, Convert.ToBase64String(Encoding.UTF8.GetBytes(csv))), ct);
        var dry = await svc.DryRunAsync(staged.Id, new RunImport(ImportModes.CreateOnly, false, staged.RowVersion), ct);
        var done = await svc.CommitAsync(staged.Id, new RunImport(ImportModes.CreateOnly, false, dry.RowVersion), ct);
        return $"{done.BatchNumber} {done.Status}: {done.Counts.Created.ToString(CultureInfo.InvariantCulture)} created";
    }

    // ------------------------------------------------------------------ 7. work orders: create (one asset), two part lines, approve, assign to the technician

    private static async Task WorkOrdersAsync(IUnitOfWork uow, Guid orgId, Guid adminId, Guid techId, int target, CancellationToken ct)
    {
        var (have, assets, typeId, priorityId) = await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var titles = (await db.Set<WorkOrder>().Where(w => w.Title.StartsWith("PF8 perf job ")).Select(w => w.Title).ToListAsync(ct)).ToHashSet();
            var a = await db.Set<Asset>().Where(x => x.TagNormalized.StartsWith("pf8-a-")).OrderBy(x => x.TagNormalized).Select(x => new { x.Id, x.LocationId }).ToListAsync(ct);
            var type = await db.Set<WorkOrderTypeSetting>().Where(t => !t.Regulated && !t.ApprovalRequired && t.CloseoutLevel == CloseoutLevels.Routine)
                           .OrderBy(t => t.Id).Select(t => (Guid?)t.TypeValueId).FirstOrDefaultAsync(ct)
                       ?? await db.Set<WorkOrderTypeSetting>().Where(t => !t.Regulated && t.CloseoutLevel != CloseoutLevels.RegulatedInspection)
                           .OrderBy(t => t.Id).Select(t => (Guid?)t.TypeValueId).FirstOrDefaultAsync(ct)
                       ?? throw new InvalidOperationException("perf: no non-regulated work order type in the baseline");
            var priority = await db.Set<WorkOrderPrioritySetting>().OrderBy(p => p.Id).Select(p => (Guid?)p.PriorityValueId).FirstOrDefaultAsync(ct)
                           ?? throw new InvalidOperationException("perf: no work order priority in the baseline");
            return (titles, a.Select(x => (x.Id, x.LocationId)).ToList(), type, priority);
        }, ct);
        if (assets.Count == 0) throw new InvalidOperationException("perf: generate the assets before the work orders");

        int made = 0, failed = 0;
        for (var i = 1; i <= target; i++)
        {
            var title = $"PF8 perf job {i:D3}";
            if (have.Contains(title)) continue;
            var (assetId, locationId) = assets[(i - 1) % assets.Count];
            try
            {
                // one unit of work per order: a refusal rolls back that order alone and the next run retries it
                await uow.RunAsync(orgId, async sp =>
                {
                    var db = sp.GetRequiredService<AppDbContext>();
                    sp.GetRequiredService<ActorContext>().SetUser(orgId, adminId, "PF8 Admin", null);
                    var orders = sp.GetRequiredService<WorkOrderService>();
                    var today = DateOnly.FromDateTime(DateTime.UtcNow);
                    DateOnly? due = i % 5 == 0 ? null : today.AddDays(i % 6); // inside the default 7-day download horizon, some undated
                    var (view, _) = await orders.CreateAsync(new CreateWorkOrder(null, title, $"Generated work order {i:D3} for the MR8-27 performance pass.", typeId, priorityId,
                        locationId, [assetId], due, 1.5m, null, null, null, null, null), ct);

                    // two catalogue part lines from the order's own site storeroom; part k is stocked in Rooms[k % 2] (StockAsync), so
                    // the parts are picked with the parity of that storeroom
                    var lines = sp.GetRequiredService<PartLineService>();
                    var room = await db.Set<StockLocation>().Where(l => l.Kind == "storeroom" && l.SiteId == view.SiteId && l.CodeKey.StartsWith("pf8-s"))
                        .Select(l => new { l.Id, l.CodeKey }).FirstOrDefaultAsync(ct);
                    var roomIndex = room is null ? -1 : Array.IndexOf(Rooms.Select(r => r.ToLowerInvariant()).ToArray(), room.CodeKey);
                    foreach (var m in roomIndex < 0 ? Array.Empty<int>() : new[] { (2 * i - 1) % 12500 + 1, (2 * i) % 12500 + 1 })
                    {
                        var k = roomIndex == 0 ? 2 * m : 2 * m - 1;
                        var key = $"pf8-p-{k:D6}";
                        var part = await db.Set<Part>().Where(p => p.PartNumberKey == key).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
                        if (part is null) continue;
                        await lines.AddAsync(view.Id, new AddPartLineRequest(null, null, null, 2m, null, null, false, part, null, room!.Id, false), ct);
                    }

                    var current = await orders.GetAsync(view.Id, ct);
                    var approved = await orders.TransitionAsync(view.Id, new TransitionRequest(WorkOrderTransitions.Approve, current.RowVersion, null, null, null, null, null), ct);
                    await orders.AssignAsync(view.Id, new AssignRequest([techId], null, true, Reason), ct);
                    return approved.Id;
                }, ct);
                made++;
            }
            catch (Exception ex) when (ex is DomainException or InvalidOperationException or DbUpdateException)
            {
                failed++;
                Console.WriteLine($"perf: work order {title} refused ({ex.GetType().Name}: {ex.Message})");
                if (made == 0 && failed >= 3) throw new InvalidOperationException("perf: the first three work orders were refused; fix the cause before generating more", ex);
            }
        }

        Console.WriteLine($"perf: work orders created this run: {made}, refused: {failed} (target {target}, assigned to {TechEmail})");
    }

    // ------------------------------------------------------------------ 8. devices: registry rows (installs that are not signed in)

    private static async Task DevicesAsync(IUnitOfWork uow, Guid orgId, Guid adminId, int target, CancellationToken ct)
    {
        var made = await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var existing = await db.Set<MobileDevice>().CountAsync(d => d.DeviceName != null && d.DeviceName.StartsWith("PF8 device "), ct);
            var now = DateTimeOffset.UtcNow;
            var n = 0;
            for (var i = existing + 1; i <= target; i++, n++)
            {
                db.Add(new MobileDevice
                {
                    OrgId = orgId, Id = Ids.New(), InstallId = Guid.CreateVersion7(), RegisteredByUserId = adminId,
                    SecretHash = SHA256.HashData(RandomNumberGenerator.GetBytes(32)), // never a usable secret: nothing holds its preimage
                    Platform = i % 3 == 0 ? "ios" : "android", DeviceName = $"PF8 device {i:D3}", OsVersion = "15", AppVersion = "99.0.0", Build = "9900",
                    LastSeenAt = now.AddMinutes(-i), LastSyncAt = now.AddMinutes(-i),
                });
                if (n % 250 == 249) await db.SaveChangesAsync(ct);
            }

            await db.SaveChangesAsync(ct);
            return n;
        }, ct);
        Console.WriteLine($"perf: devices registered this run: {made} (target {target})");
    }
}
