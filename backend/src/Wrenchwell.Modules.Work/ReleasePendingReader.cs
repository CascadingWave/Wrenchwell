using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 15 R6 (FDA-13; spec Pack D R6 4.1; RC11): the release-pending read (R7's scan result consumes it). An asset waits for a release while it is
/// on a work order of the caller's sites that is not closed, cancelled or declined, whose checklist copy comes from a template whose pack item
/// says release_gate true, and that order still has a pending required step of that copy, or is Completed and awaiting verification. Read only,
/// under RLS; no pack, template or flag literal (release_gate is item data).
/// </summary>
public sealed class ReleasePendingReader(AppDbContext db, WorkAccess access) : IReleasePendingReader
{
    private static readonly string[] Finished = [WorkOrderStatuses.Closed, WorkOrderStatuses.Cancelled, WorkOrderStatuses.Declined];

    public async Task<IReadOnlyDictionary<Guid, bool>> ForAssetsAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assetIds);
        var result = assetIds.Distinct().ToDictionary(a => a, _ => false);
        if (result.Count == 0) return result;
        var ids = result.Keys.ToList();
        var sites = await access.SitesAsync(Areas.WorkOrders, Actions.View, ct);
        var orders = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                            join w in db.Set<WorkOrder>().AsNoTracking() on l.WorkOrderId equals w.Id
                            where l.RemovedAt == null && ids.Contains(l.AssetId) && !Finished.Contains(w.Status)
                            select new { l.AssetId, OrderId = w.Id, w.Status, w.SiteId }).ToListAsync(ct);
        if (sites is not null) orders = [.. orders.Where(o => sites.Contains(o.SiteId))];
        if (orders.Count == 0) return result;
        var orderIds = orders.Select(o => o.OrderId).Distinct().ToList();
        var steps = await db.Set<WorkOrderStep>().AsNoTracking().Where(s => orderIds.Contains(s.WorkOrderId))
            .Select(s => new { s.WorkOrderId, s.SourceTemplateId, s.Required, s.Result }).ToListAsync(ct);
        var gated = await ReleaseGateTemplates.OfAsync(db, steps.Select(s => s.SourceTemplateId), ct);
        var awaiting = await db.Set<WorkOrderCloseout>().AsNoTracking()
            .Where(c => orderIds.Contains(c.WorkOrderId) && c.State == CloseoutValues.StateAwaitingVerification).Select(c => c.WorkOrderId).ToListAsync(ct);
        foreach (var o in orders)
        {
            var copy = steps.Where(s => s.WorkOrderId == o.OrderId && gated.Contains(s.SourceTemplateId)).ToList();
            if (copy.Count == 0) continue;
            var pending = copy.Any(s => s.Required && (s.Result is null || s.Result == ChecklistValues.ResultPending));
            if (pending || (o.Status == WorkOrderStatuses.Completed && awaiting.Contains(o.OrderId))) result[o.AssetId] = true;
        }

        return result;
    }
}
