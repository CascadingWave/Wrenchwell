using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// Run 5 R2 (PMS-17, INV-15, INV-19; Addendum D18; spec 8.4, 9.5): the inventory adapter of the PM parts port, replacing the Run 4
/// no-op NoPmPartsEvents (the ONE registration). Runs in the PM caller's unit of work. Generation (wo.parts_planned) reserves the
/// order's catalogue lines (lines copied from PM part lines carry the part); suspend and retire release the reservations of the
/// instances' NOT-STARTED orders (lines back to Planned); a skipped or cancelled order releases its lines; a reschedule keeps the
/// reservations (a moved date does not free stock; Gate fork). A line that cannot be reserved (retired part, no storeroom) stays
/// Planned and is logged, never failing the generation.
/// </summary>
public sealed class InventoryPmPartsEvents(AppDbContext db, IStockReservations reservations, ILogger<InventoryPmPartsEvents> log) : IPmPartsEvents
{
    private static readonly string[] NotStarted = ["draft", "pending_approval", "approved", "planned", "scheduled"];

    public async Task PartsPlannedAsync(PartsPlanned e, CancellationToken ct = default)
    {
        var lines = await db.Set<WorkOrderPartLine>().Where(l => l.WorkOrderId == e.WorkOrderId && l.PartId != null && l.State == "planned").Select(l => l.Id).ToListAsync(ct);
        foreach (var id in lines)
        {
            try
            {
                await reservations.ReserveForLineAsync(id, ct);
            }
            catch (Wrenchwell.SharedKernel.CodedException x) when (x.Code is InventoryErrors.PartRetired or InventoryErrors.StoreroomRequired)
            {
                log.LogInformation("PM order {WorkOrderId}: part line {LineId} not reserved ({Code})", e.WorkOrderId, id, x.Code);
            }
        }
    }

    public Task PmSuspendedAsync(PmInstancesChanged e, CancellationToken ct = default) => ReleaseNotStartedAsync(e.InstanceIds, ReservationReasons.PmSuspended, ct);

    public Task PmRetiredAsync(PmInstancesChanged e, CancellationToken ct = default) => ReleaseNotStartedAsync(e.InstanceIds, ReservationReasons.PmRetired, ct);

    public Task PmRescheduledAsync(PmRescheduled e, CancellationToken ct = default)
    {
        log.LogDebug("PM instance {InstanceId} rescheduled ({Cause}): reservations kept", e.InstanceId, e.Cause);
        return Task.CompletedTask;
    }

    public async Task OrderReleasedAsync(PmOrderReleased e, CancellationToken ct = default) =>
        await reservations.ReleaseForOrderAsync(e.WorkOrderId, e.Cause == "skipped" ? ReservationReasons.PmSkipped : ReservationReasons.OrderCancelled, ct);

    private async Task ReleaseNotStartedAsync(IReadOnlyList<Guid> instanceIds, string reason, CancellationToken ct)
    {
        var orders = await (from c in db.Set<PmCycle>().Where(c => instanceIds.Contains(c.InstanceId) && c.WorkOrderId != null)
                            join w in db.Set<WorkOrder>() on c.WorkOrderId equals w.Id
                            where NotStarted.Contains(w.Status)
                            select w.Id).Distinct().ToListAsync(ct);
        foreach (var w in orders) await reservations.ReleaseForOrderAsync(w, reason, ct);
    }
}
