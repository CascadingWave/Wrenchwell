using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Catalog;

/// <summary>
/// Run 7 R3 ONB-R7-6 (RB-12, BR-26, BR-27): the asset class CSV export in the asset_classes import template's own columns, so the file
/// re-imports. Classes are organization-wide (no site), so the route's asset_classes.export is the whole check. The ExportPlan steps: count,
/// cap max_rows of rule set exports before the first byte (422 export_too_large, no event), ONE catalog.assetclass.export_created (filter,
/// row count, costs false; never rows) committed before the first byte, then the rows streamed with every cell neutralised. A class has no
/// external key column: the key is the one its last committed import used (the import key map), blank when none. No cost, rate or custom
/// field column. Retired classes only with includeRetired.
/// </summary>
public sealed class AssetClassExport(AppDbContext db, IAuditWriter audit, RuleLookup rules)
{
    public async Task<CsvStream> ExportAsync(bool includeRetired, CancellationToken ct = default)
    {
        await ExportPlan.BeginSnapshotAsync(db, ct); // fix round 3 FR-R7-2: count, event and read in one REPEATABLE READ snapshot
        var q = db.Set<AssetClass>().AsNoTracking();
        if (!includeRetired) q = q.Where(c => c.Status == "active");
        var count = await q.CountAsync(ct);
        var max = await ExportPlan.EnsureCapAsync(rules, ExportPlan.ExportsRuleSet, count, ct);
        await ExportPlan.AfterCountAsync(db, ct); // fix round 3 FR-R7-2: the event in a short default transaction, the read adopts the snapshot
        var rows = from c in q
                   join p in db.Set<AssetClass>() on c.ParentClassId equals p.Id into ps
                   from p in ps.DefaultIfEmpty()
                   join l in db.Set<CriticalityLevel>() on c.DefaultCriticalityLevelId equals l.Id into ls
                   from l in ls.DefaultIfEmpty()
                   orderby c.NameNormalized, c.Id
                   select new
                   {
                       c.Name, c.Description, Parent = p == null ? null : p.Name, c.NamingConvention, Level = l == null ? null : l.Label,
                       Key = (from r in db.Set<ImportRowResult>()
                              join b in db.Set<ImportBatch>() on r.BatchId equals b.Id
                              join t in db.Set<ImportTemplate>() on b.ImportTemplateId equals t.Id
                              where r.TargetRecordId == c.Id && t.TargetKind == AssetClassImportTemplate.Kind && b.Status == ImportBatchStatuses.Committed
                                    && (r.Outcome == ImportOutcomes.Created || r.Outcome == ImportOutcomes.Updated || r.Outcome == ImportOutcomes.Unchanged)
                              orderby b.CommittedAt descending
                              select r.ExternalKey).FirstOrDefault(),
                   };
        await audit.WriteAsync(new AuditEntry(CatalogR7Events.ExportCreated, "export", Ids.New(), null, new
        {
            report = "asset_classes", filter = new { includeRetired }, rowCount = count, costs = false,
        }), ct);
        var header = AssetClassImportTemplate.TemplateColumns.Select(c => c.Name).ToList();
        return await ExportPlan.StreamAsync(db, "asset-classes.csv", header,
            ExportPlan.Rows(rows, r => [r.Key, r.Name, r.Description, r.Parent, r.NamingConvention, r.Level], ct, max), ct, rules: rules);
    }
}
