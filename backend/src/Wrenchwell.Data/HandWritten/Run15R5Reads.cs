using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 15 R5 (FDA-05, spec Pack D R5 4.2): the live pack flags of assets in words (code and the flag's label), for the read-only display on the
/// scan result and the work order asset line. Read under the caller's organization (RLS); a cleared flag is not live. Generic: no pack named.
/// </summary>
public static class PackFlagReads
{
    public static async Task<Dictionary<Guid, List<(string Code, string Label)>>> LiveAsync(AppDbContext db, IReadOnlyCollection<Guid> assetIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(assetIds);
        if (assetIds.Count == 0) return [];
        var rows = await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                          join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                          where assetIds.Contains(f.AssetId) && f.ClearedAt == null
                          orderby d.Code
                          select new { f.AssetId, d.Code, d.Name }).ToListAsync(ct);
        return rows.GroupBy(r => r.AssetId).ToDictionary(g => g.Key, g => g.Select(r => (r.Code, r.Name)).ToList());
    }
}
