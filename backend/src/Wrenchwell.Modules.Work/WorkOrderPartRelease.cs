using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using V = Wrenchwell.Data.Entities.ExecutionDataValues;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 3 R7a F129 (WOM-21 AC2; SF-31 built the conservative way): cancelling an order releases its planned part lines. In the cancel's
/// own transaction, before the status changes, every planned line is marked not_used (M043), the parts seam
/// <see cref="IWorkOrderParts.ReleaseAsync"/> is called once per line (a no-op until the inventory run) and one
/// workorders.partline.released is audited per line. Used lines are untouched. The seam is resolved when needed because its
/// implementation (PartLineService) depends on WorkOrderService.
/// </summary>
public sealed class WorkOrderPartRelease(AppDbContext db, IAuditWriter audit, IServiceProvider services, ILogger<WorkOrderPartRelease> log)
{
    public async Task<int> ReleaseForCancelAsync(WorkOrder w, Guid? bulkOperationId, CancellationToken ct)
    {
        // Run 5 R2: Reserved lines are released too (their reservations end in the same transaction); issued lines stay as used
        var lines = await db.Set<WorkOrderPartLine>().Where(l => l.WorkOrderId == w.Id && (l.State == V.PartPlanned || l.State == PartLineStates.Reserved))
            .OrderBy(l => l.CreatedAt).ToListAsync(ct);
        var before = lines.ToDictionary(l => l.Id, l => l.State); // Gate 4 review R3: captured BEFORE the release changes a Reserved line back to Planned
        var parts = services.GetRequiredService<IWorkOrderParts>();
        foreach (var l in lines)
        {
            await parts.ReleaseAsync(new WorkOrderPartLineSeam(l.Id, l.WorkOrderId, l.ItemRef, l.Description, l.Quantity, l.Unit, l.State, l.PartId), ct);
        }

        // Gate 4 review R1: the unissued remainder held by a partly issued line ends too (each release audited as inventory.reservation.released)
        await ReleaseRemaindersAsync(w, Wrenchwell.Modules.Inventory.Contracts.ReservationReasons.OrderCancelled, ct);
        if (lines.Count == 0) return 0;
        foreach (var l in lines) l.State = V.PartNotUsed;
        await db.SaveChangesAsync(ct);
        foreach (var l in lines)
        {
            var payload = new Dictionary<string, object?>
            {
                ["work_order_id"] = w.Id, ["number"] = w.Number, ["state"] = l.State, ["quantity"] = l.Quantity, ["description"] = l.Description, ["item_ref"] = l.ItemRef,
            };
            if (bulkOperationId is { } op) payload[WorkOrderService.BulkPayloadKey] = op;
            await audit.WriteAsync(new AuditEntry(ExecutionEvents.PartLineReleased, ExecutionEntityTypes.PartLine, l.Id, new { state = before[l.Id] }, payload,
                "Work order cancelled: the planned part is not used", SiteId: w.SiteId), ct);
        }

        log.LogInformation("Work order {WorkOrderId} cancelled: {Count} planned part line(s) released", w.Id, lines.Count);
        return lines.Count;
    }

    /// <summary>
    /// Run 5 R2 (spec 9.5, D10): closing an order releases the reservations of its catalogue lines that were never issued (Planned or
    /// Reserved become not_used, reason order_closed) BEFORE the seal (tg_work_order_child_sealed). Nothing here blocks the close
    /// (domain rule 5); text lines are untouched.
    /// </summary>
    public async Task<int> ReleaseForCloseAsync(WorkOrder w, CancellationToken ct)
    {
        var lines = await db.Set<WorkOrderPartLine>().Where(l => l.WorkOrderId == w.Id && l.PartId != null && (l.State == V.PartPlanned || l.State == PartLineStates.Reserved))
            .OrderBy(l => l.CreatedAt).ToListAsync(ct);
        var before = lines.ToDictionary(l => l.Id, l => l.State); // Gate 4 review R3: captured BEFORE the release changes a Reserved line back to Planned
        var reservations = services.GetRequiredService<Wrenchwell.Modules.Inventory.Contracts.IStockReservations>();
        foreach (var l in lines) await reservations.ReleaseForLineAsync(l.Id, Wrenchwell.Modules.Inventory.Contracts.ReservationReasons.OrderClosed, ct);
        // Gate 4 review R1: the unissued remainder held by a partly issued line ends before the seal too (audited per reservation)
        await ReleaseRemaindersAsync(w, Wrenchwell.Modules.Inventory.Contracts.ReservationReasons.OrderClosed, ct);
        if (lines.Count == 0) return 0;
        foreach (var l in lines) l.State = V.PartNotUsed;
        await db.SaveChangesAsync(ct);
        foreach (var l in lines)
        {
            await audit.WriteAsync(new AuditEntry(ExecutionEvents.PartLineReleased, ExecutionEntityTypes.PartLine, l.Id, new { state = before[l.Id] },
                new { work_order_id = w.Id, number = w.Number, state = l.State }, "Work order closed: the part was not issued", SiteId: w.SiteId), ct);
        }

        return lines.Count;
    }

    /// <summary>Every active reservation still held by any line of the order (Issued lines included) is released with the reason.</summary>
    private async Task ReleaseRemaindersAsync(WorkOrder w, string reason, CancellationToken ct)
    {
        var reservations = services.GetRequiredService<Wrenchwell.Modules.Inventory.Contracts.IStockReservations>();
        var n = await reservations.ReleaseForOrderAsync(w.Id, reason, ct);
        if (n > 0) log.LogInformation("Work order {WorkOrderId}: {Count} reservation remainder(s) released ({Reason})", w.Id, n, reason);
    }
}
