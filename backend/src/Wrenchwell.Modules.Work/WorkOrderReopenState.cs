using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 3 R6b: the sealed-record parts of the work order core - the refusal of an edit of a sealed order (F105 / F117: a Closed order
/// answers 409 wo_sealed offering an addendum; Cancelled and Declined are terminal) and the reopen state of a Closed order as the
/// view shows it (F108: the window is rule data closeout.reopen_window_days, the regulated snapshot of F91 governs).
/// </summary>
public sealed partial class WorkOrderService
{
    /// <summary>409 wo_sealed; on a Closed order the body offers the addendum ("offer": "addendum").</summary>
    internal static CodedException SealedRefusal(WorkOrder w, string message) =>
        w.Status == S.Closed
            ? new CodedException(409, WorkOrderCodes.Sealed, "This work order is closed. A change to a closed order is a dated addendum with a reason.",
                new Dictionary<string, object?> { [AddendumCodes.OfferKey] = AddendumCodes.OfferAddendum })
            : new CodedException(409, WorkOrderCodes.Sealed, message);

    /// <summary>The reopen window in days (rule data workorders.closeout / closeout.reopen_window_days).</summary>
    [RuleGoverned]
    internal Task<int> ReopenWindowDaysAsync(CancellationToken ct) => rules.IntAsync(CloseoutRuleKeys.RuleSet, CloseoutRuleKeys.ReopenWindowDays, ct);

    /// <summary>The reopen facts of an order (the type's live regulated flag is read only for orders closed before M041).</summary>
    internal async Task<ReopenFacts> ReopenFactsAsync(WorkOrder w, CancellationToken ct)
    {
        var typeRegulated = w.SealedRegulated is null && await db.Set<WorkOrderTypeSetting>().AsNoTracking().AnyAsync(s => s.TypeValueId == w.TypeId && s.Regulated, ct);
        // R7a F132: an imported Closed order is sealed on load and never reopened (the database refuses it too): it is given no close
        // time, so the reopen rule fails closed ("record an addendum")
        // Run 4 R1b CO-1: the window counts from the FIRST close, by business date in the order's site zone
        var zone = await db.Set<Site>().AsNoTracking().Where(x => x.Id == w.SiteId).Select(x => x.TimeZone).SingleOrDefaultAsync(ct);
        return new ReopenFacts(w.Status, w.SealedRegulated, w.CloseoutLevel, typeRegulated, w.Imported ? null : w.LastClosedAt,
            w.Imported ? null : w.FirstClosedAt ?? w.LastClosedAt, zone);
    }

    /// <summary>F108: on a Closed order, whether it may be reopened now, why not, the last allowed date and the days left; null otherwise.</summary>
    private async Task<ReopenStateView?> ReopenStateAsync(WorkOrder w, CancellationToken ct)
    {
        if (w.Status != S.Closed) return null;
        var window = await ReopenWindowDaysAsync(ct);
        var now = clock.UtcNow;
        var verdict = ReopenRules.Check(await ReopenFactsAsync(w, ct), window, now);
        var left = w.LastClosedAt is { } closed && verdict.Allowed ? ReopenRules.DaysLeft(closed, window, now) : 0;
        var may = !access.IsSystem && await access.HasForSiteAsync(Areas.WorkOrders, Actions.Reopen, w.SiteId, ct);
        return new ReopenStateView(verdict.Allowed, verdict.Code, verdict.Reason, verdict.LastAllowedDate, left, window, may);
    }
}
