using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 4 R2 (PMS-14 AC4; fork K34): the Work side of <see cref="IPmOrderPort"/>. Open = not Closed, Cancelled or Declined. A decision runs
/// through the order's and the clock's own paths and guards: cancel = the WO16 transition with the Cancel reason "other" and the retire reason
/// (the caller's work_orders rights apply); an open deadline clock is closed with the reason (DC8); keep and convert leave the order open
/// (convert also ends its PM link for the generated cycle in R3: the cycle outcome becomes cancelled, "converted to manual").
/// </summary>
public sealed class PmOrderPort(AppDbContext db, WorkOrderService orders, DeadlineClocks clocks) : IPmOrderPort
{
    private static readonly string[] Open = [S.Closed, S.Cancelled, S.Declined];

    public async Task<IReadOnlyList<PmRetireItem>> OpenItemsAsync(Guid pmScheduleId, CancellationToken ct = default)
    {
        var wos = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.PmScheduleId == pmScheduleId && !Open.Contains(w.Status))
            .OrderBy(w => w.Number).Select(w => new { w.Id, w.Number, w.Title, w.Status }).ToListAsync(ct);
        var ids = wos.Select(w => w.Id).ToList();
        var openClocks = await db.Set<WorkOrderClock>().AsNoTracking()
            .Where(c => c.WorkOrderId != null && ids.Contains(c.WorkOrderId.Value) && c.RuleType == DeadlineClocks.Kind && c.DeadlineStatus != null && ClockPauseStatus.OpenOrPaused.Contains(c.DeadlineStatus))
            .Select(c => new { c.Id, c.WorkOrderId, c.DeadlineStatus, c.DueLocalDate }).ToListAsync(ct);
        var items = wos.Select(w => new PmRetireItem(PmRetireItemTypes.WorkOrder, w.Id, $"{w.Number} {w.Title}", w.Status)).ToList();
        items.AddRange(openClocks.Select(c => new PmRetireItem(PmRetireItemTypes.Clock, c.Id,
            $"Clock on {wos.Single(w => w.Id == c.WorkOrderId).Number}, due {c.DueLocalDate:yyyy-MM-dd}", c.DeadlineStatus!)));
        return items;
    }

    public Task<int> OpenOrderCountAsync(Guid pmScheduleId, CancellationToken ct = default) =>
        db.Set<WorkOrder>().CountAsync(w => w.PmScheduleId == pmScheduleId && !Open.Contains(w.Status), ct);

    public async Task ApplyRetireDecisionAsync(Guid pmScheduleId, PmRetireDecision decision, string reason, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.Decision is not (PmRetireDecisions.Cancel or PmRetireDecisions.Convert)) return; // keep: nothing changes
        if (decision.ItemType == PmRetireItemTypes.Clock)
        {
            var clock = await db.Set<WorkOrderClock>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == decision.ItemId, ct) ?? throw new NotFoundException("Clock");
            await clocks.CloseAsync(clock.WorkOrderId ?? throw new NotFoundException("Clock"), clock.Id, new CloseDeadlineClock($"PM retired: {reason}"), ct);
            return;
        }

        if (decision.Decision == PmRetireDecisions.Convert) return; // the order stays open as ordinary work (K34); the cycle side is R3
        await CancelAsync(pmScheduleId, decision.ItemId, $"PM retired: {reason}", ct);
    }

    /// <summary>R3 IN6: the order of a skipped cycle is cancelled with the Cancel reason "other" and the text "PM skipped: ..." (the caller's rights apply).</summary>
    public Task CancelForSkipAsync(Guid pmScheduleId, Guid workOrderId, string reason, CancellationToken ct = default) =>
        CancelAsync(pmScheduleId, workOrderId, $"PM skipped: {reason}", ct);

    private const int ReasonTextMax = 200;

    private async Task CancelAsync(Guid pmScheduleId, Guid workOrderId, string text, CancellationToken ct)
    {
        var w = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == workOrderId && x.PmScheduleId == pmScheduleId, ct)
                ?? throw new NotFoundException("Work order");
        if (Open.Contains(w.Status)) return; // already closed, cancelled or declined
        var other = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                           join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                           where l.NameNormalized == WorkOrderLists.CancelReason.ToLowerInvariant() && v.Code == WorkOrderLists.OtherCode && v.Active
                           select (Guid?)v.Id).FirstOrDefaultAsync(ct) ?? throw new ConflictException("The cancel reason list has no \"other\" entry.");
        var reasonText = text.Length > ReasonTextMax ? text[..ReasonTextMax] : text;
        await orders.TransitionAsync(w.Id, new TransitionRequest(WorkOrderTransitions.Cancel, w.RowVersion, other, reasonText, null, null, null), ct);
    }
}
