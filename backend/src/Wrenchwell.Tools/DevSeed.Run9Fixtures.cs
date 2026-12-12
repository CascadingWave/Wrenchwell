using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tools;

/// <summary>
/// Run 16 R3 (FX16-3, F1731 a, RS-R16-3): the fixtures the Run 9 E2E specs read, created by the committed dev seed (seed-dev) for organization
/// acme ONLY, find-or-create by exact name, through the product's loader and services (no raw SQL), idempotent (a second run calls no service
/// and writes no row, not even an audit row):
///   F1 asset "Press 4" (tag PRESS-4, in service) in the Pump room; F2 document "Press 4 manual" with revisions 1 to 3;
///   F3 and F5 permit template "Hot work (dev seed R7)" stamped under the Safety pack, its newest version published, requiring location_detail
///      "Work location" (created by the Safety pack switch-on from the dev content, then published by a person);
///   F4 test_pack switched on with the record types the specs drive; F6 the Safety pack's packet_required_items for record type asset.
/// The two pack files are DEV SEED content in Wrenchwell.Tools/DevPacks (never shipped content: they are not under Wrenchwell.Packs.Content)
/// and go through the one IPackContentLoader (a re-load of the same bytes answers Unchanged and writes nothing).
/// </summary>
public static class DevSeedRun9Fixtures
{
    public const string Press4 = "Press 4";
    public const string Press4Tag = "PRESS-4";
    public const string Manual = "Press 4 manual";
    public const string HotWork = "Hot work (dev seed R7)";
    private const string Reason = "Development seed: Run 9 E2E fixtures (FX16-3)";

    public static async Task RunAsync(IServiceProvider root, Guid orgId, string orgCode, CancellationToken ct = default)
    {
        if (orgCode != "acme") return;

        // 1. the dev content through the loader (global pack rows and content versions; Unchanged on a re-run)
        var folder = Path.Combine(Path.GetDirectoryName(typeof(DevSeedRun9Fixtures).Assembly.Location)!, "DevPacks");
        await using (var scope = root.CreateAsyncScope())
        {
            var loader = scope.ServiceProvider.GetRequiredService<IPackContentLoader>();
            foreach (var family in new[] { "test_pack", "safety" })
            {
                var report = await loader.LoadFolderAsync(Path.Combine(folder, family), ct);
                var refused = report.Files.Where(f => f.Outcome == PackFileOutcome.Refused).Select(f => $"{f.File} {f.Code}").ToList();
                if (refused.Count > 0) throw new InvalidOperationException("dev seed pack content refused: " + string.Join(", ", refused));
            }
        }

        // 2. the tenant fixtures, as the administrator (a person: permit publish and document revisions refuse a non-person)
        var made = await root.GetRequiredService<IUnitOfWork>().RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var admin = await db.Set<AppUser>().Where(u => u.EmailNormalized == "admin@acme.test").Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
            if (admin is null) return new List<string> { "skipped: the acme administrator is missing (the base seed runs first)" };
            sp.GetRequiredService<ActorContext>().SetUser(orgId, admin.Value, "Avery Admin", null);
            var done = new List<string>();

            foreach (var code in new[] { "test_pack", "safety" })
            {
                var packId = await db.Set<Pack>().Where(p => p.Code == code).Select(p => p.Id).SingleAsync(ct);
                var on = await db.Set<PackSwitch>().AnyAsync(s => s.PackId == packId && s.Scope == "organization" && s.SiteId == null && s.State == "on" && s.EffectiveTo == null, ct);
                if (on) continue;
                await sp.GetRequiredService<PackSwitchService>().SetAsync(packId, new SetPackSwitch("organization", null, "on", Reason), ct);
                done.Add($"pack {code} switched on");
            }

            // F3/F5: the switch-on provisioned the template under Safety with a draft version 1; a person publishes it once
            var safetyId = await db.Set<Pack>().Where(p => p.Code == "safety").Select(p => p.Id).SingleAsync(ct);
            var template = await db.Set<PermitTemplate>().Where(t => t.PackId == safetyId && t.Name == HotWork).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
            if (template is null) throw new InvalidOperationException($"the Safety switch-on did not provision {HotWork}");
            var versions = await db.Set<PermitTemplateVersion>().Where(v => v.PermitTemplateId == template).OrderByDescending(v => v.VersionNo).ToListAsync(ct);
            if (versions.Count > 0 && versions[0].State == R5Values.VersionDraft)
            {
                await sp.GetRequiredService<WorkOrderTemplateService>().PublishVersionAsync(versions[0].Id, null, ct);
                done.Add($"permit template {HotWork} published");
            }

            // F1: Press 4, in service (new assets start in service), in the Pump room
            var press = await db.Set<Asset>().Where(a => a.TagNormalized == Press4Tag.ToLowerInvariant()).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
            if (press is null)
            {
                var room = await db.Set<LocationNode>().Where(n => n.NameNormalized == "pump room" && !n.IsRoot).Select(n => (Guid?)n.Id).FirstOrDefaultAsync(ct)
                           ?? throw new InvalidOperationException("the Pump room location is missing (the location seed runs first)");
                var cls = await db.Set<AssetClass>().OrderBy(c => c.Name).Select(c => c.Id).FirstAsync(ct);
                var asset = await sp.GetRequiredService<AssetService>().CreateAsync(new CreateAsset(null, Press4, cls, room, null, Press4Tag,
                    "Hydraulic press used by the Run 9 E2E specs (development seed)", null, null, null, null, false, null, null, null, null, null, false, false,
                    [AssetWarningCodes.SimilarName, AssetWarningCodes.NamingConvention, AssetWarningCodes.DuplicateSerial], null, null), ct);
                press = asset.Id;
                done.Add($"asset {Press4}");
            }

            // F2: Press 4 manual with revisions 1, 2 and 3
            if (!await db.Set<Document>().AnyAsync(d => d.AssetId == press && d.Title == Manual, ct))
            {
                var docs = sp.GetRequiredService<DocumentService>();
                var manual = await (from v in db.Set<ConfigListValue>()
                                    join l in db.Set<ConfigList>() on v.ListId equals l.Id
                                    where l.NameNormalized == DocumentService.CategoryList && v.Code == "manual"
                                    select v.Id).SingleAsync(ct);
                var doc = await docs.AddAsync(press.Value, new NewDocument(Manual, manual, "Operator manual (development seed)", "Revision 1", new DateOnly(2025, 1, 6)),
                    Pdf("Press 4 manual, revision 1", "press-4-manual-rev1.pdf"), ct);
                var r2 = await docs.AddRevisionAsync(doc.Id, new NewRevision("Revision 2", new DateOnly(2025, 6, 2), doc.RowVersion), Pdf("Press 4 manual, revision 2", "press-4-manual-rev2.pdf"), ct);
                var row = await db.Set<Document>().AsNoTracking().Where(d => d.Id == doc.Id).Select(d => d.RowVersion).SingleAsync(ct);
                await docs.AddRevisionAsync(doc.Id, new NewRevision("Revision 3", new DateOnly(2026, 1, 5), row), Pdf("Press 4 manual, revision 3", "press-4-manual-rev3.pdf"), ct);
                _ = r2;
                done.Add($"document {Manual} (revisions 1 to 3)");
            }

            return done;
        }, ct);
        Console.WriteLine(made.Count == 0 ? $"organization {orgCode}: Run 9 fixtures already seeded; left unchanged" : $"organization {orgCode}: seeded {string.Join(", ", made)}");
    }

    private static FileUpload Pdf(string text, string name)
    {
        var body = $"%PDF-1.4\n1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
                   $"3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >> endobj\n% {text}\ntrailer << /Root 1 0 R >>\n%%EOF\n";
        return new FileUpload(name, "application/pdf", new MemoryStream(Encoding.ASCII.GetBytes(body)));
    }
}
