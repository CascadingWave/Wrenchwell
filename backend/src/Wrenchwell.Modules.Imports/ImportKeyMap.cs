using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Imports.Contracts;

namespace Wrenchwell.Modules.Imports;

/// <summary>
/// External key resolution (decision D58): a key applied earlier in the running batch first (kept in memory, so a dry
/// run that rolls back leaves nothing behind), then the newest committed, not undone batch of the same target kind
/// (app.import_row_result, index ix_import_row_result_key). Scoped: one map per request or unit of work.
/// </summary>
public sealed class ImportKeyMap(AppDbContext db) : IImportKeyMap
{
    private readonly Dictionary<(string Kind, string Key), Guid> _run = new();

    internal void BeginRun() => _run.Clear();

    internal void Register(string kind, string key, Guid id) => _run[(kind, key)] = id;

    public async Task<Guid?> FindAsync(string targetKind, string externalKey, CancellationToken ct = default)
    {
        if (_run.TryGetValue((targetKind, externalKey), out var id)) return id;
        return await (from r in db.Set<ImportRowResult>()
                      join b in db.Set<ImportBatch>() on r.BatchId equals b.Id
                      join t in db.Set<ImportTemplate>() on b.ImportTemplateId equals t.Id
                      where r.ExternalKey == externalKey && t.TargetKind == targetKind && b.Status == ImportBatchStatuses.Committed
                            && r.TargetRecordId != null && (r.Outcome == ImportOutcomes.Created || r.Outcome == ImportOutcomes.Updated || r.Outcome == ImportOutcomes.Unchanged)
                      orderby b.CommittedAt descending
                      select r.TargetRecordId).FirstOrDefaultAsync(ct);
    }
}
