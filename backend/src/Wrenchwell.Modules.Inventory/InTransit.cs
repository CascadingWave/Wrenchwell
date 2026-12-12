using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// The ONE in-transit query (spec 7.2; Run 6 CO-R6-2 RF-D2): shipped minus received of the lines of transfers still in transit, per part and
/// DESTINATION storeroom. A line removed from the draft never shipped (review fix C3). Not site filtered: callers limit the storerooms.
/// Used by TransferService, AvailabilityService (part availability) and ReorderService, so the three figures cannot drift.
/// </summary>
internal static class InTransit
{
    public static async Task<IReadOnlyDictionary<(Guid PartId, Guid StoreroomId), decimal>> ByPartAndRoomAsync(AppDbContext db, IReadOnlyCollection<Guid> partIds,
        IReadOnlyCollection<Guid>? storeroomIds, CancellationToken ct)
    {
        if (partIds.Count == 0) return new Dictionary<(Guid, Guid), decimal>();
        var q = from l in db.Set<StockTransferLine>().AsNoTracking().Where(l => l.RemovedAt == null)
                join t in db.Set<StockTransfer>() on l.TransferId equals t.Id
                where t.State == TransferStates.InTransit && partIds.Contains(l.PartId)
                select new { l.PartId, t.ToStoreroomId, Open = l.QuantityShipped - (l.QuantityReceived ?? 0m) };
        if (storeroomIds is not null) q = q.Where(x => storeroomIds.Contains(x.ToStoreroomId));
        var rows = await q.GroupBy(x => new { x.PartId, x.ToStoreroomId }).Select(g => new { g.Key.PartId, g.Key.ToStoreroomId, Qty = g.Sum(x => x.Open) }).ToListAsync(ct);
        return rows.ToDictionary(r => (r.PartId, r.ToStoreroomId), r => r.Qty);
    }
}
