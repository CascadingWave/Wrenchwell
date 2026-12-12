using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;
using T = Wrenchwell.Modules.Work.Contracts.WorkOrderTransitions;
using CV = Wrenchwell.Data.Entities.CloseoutValues;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// WO15 / SL5 reopen (Run 3 R6b: WOM-31 AC1-AC5, WOM-30 AC4; Functional Spec Closeout v1 sections 6.1 V6, 6.3 SL5, 9.1; contract F90, F91,
/// F108). work_orders.reopen at the site and a reason; refused 409 wo_sealed_regulated "Regulated records take addenda only" for a
/// sealed regulated record (the F91 snapshot, or the live rule for orders closed before M041) and 409 wo_reopen_window with the last
/// allowed date after closeout.reopen_window_days (rule data) from the last close. WRITE ORDER (M042, the mirror of the M041 close):
/// (1) the order to In progress with reopen_count + 1 and its status event (the freeze trigger allows exactly these columns; first and
/// latest completed and closed times, the cost columns and sealed_regulated stay); (2) the live closeout round superseded (its frozen
/// cost snapshot stays on it); (3) its signatures superseded (marker, never erased). Time and cost after the reopen go into the next
/// round's snapshot; the order's cost columns keep the first close (INV-14). The previous verifier of a safety-critical (or
/// safety-flagged) order is told (work_order_reopened).
/// </summary>
public sealed partial class CloseoutService
{
    public async Task<WorkOrderView> ReopenAsync(Guid workOrderId, ReopenRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Reopen, w.SiteId, "You cannot reopen work orders at this site.", ct);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can reopen a work order.");
        var reason = WorkOrderService.Clean(req.Reason) ?? throw new ValidationException("reason", "Give the reason for reopening.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != w.RowVersion) throw new ConcurrencyException(await orders.ViewOfAsync(w, ct));

        var window = await orders.ReopenWindowDaysAsync(ct);
        var now = clock.UtcNow;
        var verdict = ReopenRules.Check(await orders.ReopenFactsAsync(w, ct), window, now);
        if (!verdict.Allowed)
        {
            var extra = new Dictionary<string, object?> { ["windowDays"] = window };
            if (verdict.LastAllowedDate is { } last) extra["lastAllowedDate"] = last.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (verdict.Code == ReopenRules.SealedRegulatedCode) extra[AddendumCodes.OfferKey] = AddendumCodes.OfferAddendum;
            log.LogInformation("Reopen of work order {WorkOrderId} refused ({Code})", w.Id, verdict.Code);
            throw new CodedException(Conflict, verdict.Code!, verdict.Reason!, extra);
        }

        // (1) the order first: In progress, reopen_count + 1, the reopen status event and workorders.workorder.reopened with the reason
        var rounds = await RoundsAsync(w.Id, false, ct);
        var live = rounds.Where(r => ReopenRules.SupersededAtReopen(r.State)).ToList();
        var verifiers = live.Where(r => r.VerifierUserId != null).Select(r => r.VerifierUserId!.Value).Distinct().ToList();
        w.ReopenCount += 1;
        await orders.CommitCloseoutStepAsync(w, T.Reopen, S.InProgress, now, false, null, reason,
            new Dictionary<string, object?>
            {
                ["reopen_count"] = w.ReopenCount, ["window_days"] = window, ["first_completed_at"] = w.FirstCompletedAt, ["last_completed_at"] = w.LastCompletedAt,
                ["first_closed_at"] = w.FirstClosedAt, ["last_closed_at"] = w.LastClosedAt, ["superseded_round_ids"] = live.Select(r => r.Id).ToArray(),
            }, ct);

        // (2) then the live round (allowed now that the order is open) and (3) its signatures (V6, SG2)
        var tracked = await RoundsAsync(w.Id, true, ct);
        var supersede = tracked.Where(r => ReopenRules.SupersededAtReopen(r.State)).ToList();
        foreach (var r in supersede)
        {
            r.State = CV.StateSuperseded;
            r.SupersededAt = now;
        }

        await db.SaveChangesAsync(ct);
        var ids = supersede.Select(r => r.Id).ToList();
        var sigs = await db.Set<Signature>().Where(s => s.SubjectType == SignatureValues.SubjectWorkOrderCloseout && ids.Contains(s.SubjectId)).ToListAsync(ct);
        await signatures.SupersedeAsync(w, sigs, "Reopened: " + reason, ct);
        foreach (var r in supersede)
        {
            await audit.WriteAsync(new AuditEntry(CloseoutEvents.Superseded, CloseoutEntityTypes.Closeout, r.Id, null,
                new { work_order_id = w.Id, number = w.Number, round_no = r.RoundNo, superseded_at = now, cause = T.Reopen, cost_frozen_at = r.CostFrozenAt }, reason,
                SiteId: w.SiteId), ct);
        }

        // spec 6.3 SL5: the previous verifier of a safety-critical order is told
        if (w.CloseoutLevel == CloseoutLevels.SafetyCritical || w.SafetyFlag)
        {
            var person = (await orders.NamesAsync([Me], ct)).GetValueOrDefault(Me, string.Empty);
            await notices.TimeEntryNoticeAsync(w, AddendumNotices.Reopened, verifiers, $"{w.Id:N}:{w.ReopenCount}", false, ct, ("person", person), ("reason", reason));
        }

        log.LogInformation("Work order {WorkOrderId} reopened (reopen {Count}, {Rounds} round(s) superseded)", w.Id, w.ReopenCount, supersede.Count);
        return await orders.ViewOfAsync(w, ct);
    }
}
