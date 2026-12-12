using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tools;

/// <summary>
/// Round R5c development seed (synthetic data only), organization "acme": a pump manual with two revisions and two
/// parts-list lines on CWP-01, and a warranty on AHU-01 that expires soon (inside its alert lead time). Created through
/// the services as the planner, so files, revisions, audit events and timeline entries are real. Idempotent: each part
/// is skipped when it already exists.
/// </summary>
public static class DevSeedAssetRecords
{
    public static async Task RunAsync(IServiceProvider root, Guid orgId, string orgCode, CancellationToken ct = default)
    {
        if (orgCode != "acme") return;
        var uow = root.GetRequiredService<IUnitOfWork>();
        var made = await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var cwp = await db.Set<Asset>().Where(a => a.TagNormalized == "cwp-01").Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
            var ahu = await db.Set<Asset>().Where(a => a.TagNormalized == "ahu-01").Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
            var planner = await db.Set<AppUser>().Where(u => u.EmailNormalized == "planner@acme.test").Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
            if (cwp is null || ahu is null || planner is null) return new List<string> { "skipped: CWP-01, AHU-01 or the planner is missing (asset seed runs first)" };
            sp.GetRequiredService<ActorContext>().SetUser(orgId, planner.Value, "Pat Planner", null);
            var done = new List<string>();

            if (!await db.Set<Document>().AnyAsync(d => d.AssetId == cwp && d.Title == "Pump manual", ct))
            {
                var docs = sp.GetRequiredService<DocumentService>();
                var manual = await (from v in db.Set<ConfigListValue>()
                                    join l in db.Set<ConfigList>() on v.ListId equals l.Id
                                    where l.NameNormalized == DocumentService.CategoryList && v.Code == "manual"
                                    select v.Id).SingleAsync(ct);
                var doc = await docs.AddAsync(cwp.Value, new NewDocument("Pump manual", manual, "Installation and maintenance manual, NF-200 series", "As delivered", new DateOnly(2025, 3, 1)),
                    Pdf("Pump manual NF-200, revision 1", "pump-manual-rev1.pdf"), ct);
                await docs.AddRevisionAsync(doc.Id, new NewRevision("Seal replacement procedure corrected", new DateOnly(2026, 6, 1), doc.RowVersion),
                    Pdf("Pump manual NF-200, revision 2 (seal procedure corrected)", "pump-manual-rev2.pdf"), ct);
                done.Add("document Pump manual (2 revisions) on CWP-01");
            }

            if (!await db.Set<AssetBomLine>().AnyAsync(l => l.AssetId == cwp, ct))
            {
                var bom = sp.GetRequiredService<BomService>();
                await bom.AddAsync(cwp.Value, new NewBomLine("Mechanical seal 40 mm", 1m, "Northfield part NF-MS40 (catalog link arrives with parts)"), ct);
                await bom.AddAsync(cwp.Value, new NewBomLine("Coupling insert", 2m, null), ct);
                done.Add("2 parts-list lines on CWP-01");
            }

            if (!await db.Set<Warranty>().AnyAsync(w => w.AssetId == ahu, ct))
            {
                var today = await BusinessDate.TodayAsync(db, ct);
                await sp.GetRequiredService<WarrantyService>().AddAsync(ahu.Value, new NewWarranty("Airwise Service", today.AddMonths(-11), today.AddDays(20),
                    "Parts and labour; excludes filters and belts.", 30, null), ct);
                done.Add("warranty on AHU-01 expiring in 20 days");
            }

            return done;
        }, ct);
        Console.WriteLine(made.Count == 0 ? $"organization {orgCode}: asset records already seeded; left unchanged" : $"organization {orgCode}: seeded {string.Join(", ", made)}");
    }

    /// <summary>A minimal synthetic PDF (one page of text), enough to pass the upload content check.</summary>
    private static FileUpload Pdf(string text, string name)
    {
        var body = $"%PDF-1.4\n1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
                   $"3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >> endobj\n% {text}\ntrailer << /Root 1 0 R >>\n%%EOF\n";
        return new FileUpload(name, "application/pdf", new MemoryStream(Encoding.ASCII.GetBytes(body)));
    }
}
