using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Imports;
using Wrenchwell.Modules.Imports.Contracts;

namespace Wrenchwell.Tools;

/// <summary>
/// Round R5a development seed (synthetic data only), organization "acme": one small committed asset import batch (three
/// spare pumps in the Pump room) made through the import framework itself, so the import list, the batch detail, the
/// row results and the asset timeline have a real example. Idempotent: skipped when the first seeded key exists.
/// </summary>
public static class DevSeedImports
{
    public const string FirstKey = "SEED-IMP-001";

    private static readonly string Csv = string.Join("\n",
        "external_key,name,class,location,tag,serial_number,manufacturer,model,description,criticality,safety_critical,install_date,purchase_date,purchase_cost,replacement_value,supplier_name,parent_external_key,catch_all",
        "SEED-IMP-001,PMP-NP-101,Pumps,NP/BLDA/F1/PR,SPR-101,NFP-30101,Northfield Pumps,NF-150,Spare transfer pump,,no,2025-03-01,2025-02-10,9800.00,,Valley Supply,,no",
        "SEED-IMP-002,PMP-NP-102,Pumps,NP/BLDA/F1/PR,SPR-102,NFP-30102,Northfield Pumps,NF-150,Spare transfer pump,,no,2025-03-01,2025-02-10,9800.00,,Valley Supply,,no",
        "SEED-IMP-003,PMP-NP-103,Pumps,NP/BLDA/F1/PR,SPR-103,NFP-30103,Northfield Pumps,NF-150,Spare coolant pump,,no,2025-03-01,2025-02-10,9800.00,,Valley Supply,,no") + "\n";

    public static async Task RunAsync(IServiceProvider root, Guid orgId, string orgCode, CancellationToken ct = default)
    {
        if (orgCode != "acme") return;
        var result = await root.GetRequiredService<IUnitOfWork>().RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            if (await db.Set<Asset>().AnyAsync(a => a.ExternalKey == FirstKey, ct)) return null;
            var svc = sp.GetRequiredService<ImportService>();
            var (staged, _) = await svc.UploadAsync(new UploadImport("assets", "acme-spare-pumps.csv", Convert.ToBase64String(Encoding.UTF8.GetBytes(Csv))), ct);
            var dry = await svc.DryRunAsync(staged.Id, new RunImport(ImportModes.CreateOnly, false, staged.RowVersion), ct);
            var done = await svc.CommitAsync(staged.Id, new RunImport(ImportModes.CreateOnly, false, dry.RowVersion), ct);
            return $"{done.BatchNumber} {done.Status}: {done.Counts.Created} created";
        }, ct);
        Console.WriteLine(result is null ? $"organization {orgCode}: import batch already seeded; left unchanged" : $"organization {orgCode}: import batch {result}");
    }
}
