using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using AP = Wrenchwell.Modules.Work.Contracts.WorkOrderApprovalStates;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;
using T = Wrenchwell.Modules.Work.Contracts.WorkOrderTransitions;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Approval before work (Run 3 R3b: WOM-34; Functional Spec Work Orders v1 sections 6.1 WO2/WO4/WO5/WO18 and 6.3 AP1-AP7;
/// contract F49, F6). One row per approval round in app.work_order_approval, with the threshold and estimate snapshotted at
/// the request. The threshold and the after-the-fact window are rule data (rule set workorders.approval; no value = none:
/// no threshold, no exemption). Submit opens round 1 (AP1); approve and decline, by the R1a transition route or by the
/// approval routes, decide it (AP2, AP3) and move the order (WO4, WO5); an emergency order may be approved with exemption
/// (WO18, AP4: exempt_pending with a due-by), approved after the fact (AP5) or lapse (AP6, the job); raising the estimate
/// across the threshold after approval opens a re-approval round that blocks start (AP7). Separation (F49): neither the
/// creator nor the requester approves their own order, also not as a delegate standing in for them; the delegated approve
/// right counts (the access evaluator picks the delegation that started most recently, F6). Approval events are written on
/// the approval row (entity work_order_approval).
/// </summary>
public sealed partial class WorkOrderService
{
    private const int QueueMax = 500;

    // ------------------------------------------------------------------------------------------------ rule data

    /// <summary>Rule workorders.approval.threshold_default_usd (USD; null = no threshold).</summary>
    [RuleGoverned]
    private async Task<decimal?> ThresholdAsync(CancellationToken ct) =>
        (await rules.TryGetAsync(RuleSets.WorkOrderApproval, RuleSets.WorkOrderApprovalThresholdUsd, null, ct))?.Number;

    /// <summary>Rule workorders.approval.after_fact_approval_hours (null = the emergency exemption is not configured).</summary>
    [RuleGoverned]
    private async Task<decimal?> AfterFactHoursAsync(CancellationToken ct) =>
        (await rules.TryGetAsync(RuleSets.WorkOrderApproval, RuleSets.WorkOrderAfterFactApprovalHours, null, ct))?.Number;

    // ------------------------------------------------------------------------------------------------ rounds

    private async Task<WorkOrderApproval?> OpenRoundAsync(Guid workOrderId, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<WorkOrderApproval>() : db.Set<WorkOrderApproval>().AsNoTracking();
        return await q.Where(a => a.WorkOrderId == workOrderId && AP.Open.Contains(a.State)).OrderByDescending(a => a.Round).FirstOrDefaultAsync(ct);
    }

    private async Task<WorkOrderApproval?> LatestRoundAsync(Guid workOrderId, CancellationToken ct) =>
        await db.Set<WorkOrderApproval>().AsNoTracking().Where(a => a.WorkOrderId == workOrderId).OrderByDescending(a => a.Round).FirstOrDefaultAsync(ct);

    /// <summary>F49 separation (403 approve_own_order): uses the real person and, through a delegation, the approver stood in for.</summary>
    private bool SeparationRefused(WorkOrder w) =>
        !access.IsSystem && WorkOrderApprovalRules.SeparationRefusal(actor.ActorId, access.OnBehalfOfId, w.CreatedBy, w.RequesterUserId) is not null;

    private void EnsureSeparation(WorkOrder w)
    {
        if (SeparationRefused(w))
        {
            throw new CodedException(403, WorkOrderCodes.ApproveOwnOrder, "You created or requested this work order, so someone else must approve it.");
        }
    }

    private async Task<bool> StartBlockedAsync(Guid workOrderId, CancellationToken ct)
    {
        var latest = await LatestRoundAsync(workOrderId, ct);
        return latest is not null && (WorkOrderApprovalRules.StartBlocked(latest.State, latest.Round) || (latest.Round > 1 && latest.State == AP.Declined));
    }

    /// <summary>WO9 / AP7: start is refused while a re-approval round is pending (409 reapproval_pending) or was declined.</summary>
    private async Task EnsureNoReapprovalPendingAsync(Guid workOrderId, CancellationToken ct)
    {
        var latest = await LatestRoundAsync(workOrderId, ct);
        if (latest is null) return;
        if (WorkOrderApprovalRules.StartBlocked(latest.State, latest.Round))
        {
            throw new CodedException(409, WorkOrderCodes.ReapprovalPending, "Approved - re-approval pending: the estimate was raised, so the order needs approval again before work starts.");
        }

        if (latest.Round > 1 && latest.State == AP.Declined)
        {
            throw new CodedException(409, WorkOrderCodes.ReapprovalDeclined, "The raised estimate was declined. Lower the estimate or cancel the order.");
        }
    }

    /// <summary>AP1 (submit) and AP7 (estimate raised): a new pending round with the snapshots, audited and announced to the approvers.</summary>
    private async Task<WorkOrderApproval> RequestRoundAsync(WorkOrder w, OrderRules r, WorkOrderApproval? previous, CancellationToken ct)
    {
        var latest = previous ?? await LatestRoundAsync(w.Id, ct);
        var row = new WorkOrderApproval
        {
            Id = Ids.New(), WorkOrderId = w.Id, Round = WorkOrderApprovalRules.NextRound(latest?.Round), State = AP.Pending, TypeRequired = r.TypeRequired,
            ThresholdSnapshot = r.ThresholdUsd, EstimateSnapshot = w.EstimatedCost, PreviousApprovalId = latest?.Id, RequestedAt = clock.UtcNow,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await ApprovalAuditAsync(WorkOrderEvents.ApprovalRequested, row, w, null, null, ct);
        await notices.ApprovalNeededAsync(w, row.Id, false, ct);
        return row;
    }

    /// <summary>AP2, AP3, AP5: decides an open round as the real person (decided_for = the delegator whose right was used).</summary>
    private async Task DecideRoundAsync(WorkOrder w, WorkOrderApproval round, string state, Guid? declineReasonId, string? reasonText, CancellationToken ct)
    {
        var old = round.State;
        round.State = state;
        round.DecidedBy = actor.ActorId;
        round.DecidedForUserId = access.OnBehalfOfId is { } principal && principal != actor.ActorId ? principal : null;
        round.DecidedAt = clock.UtcNow;
        round.DeclineReasonId = state == AP.Declined ? declineReasonId : null;
        round.Reason = reasonText;
        await db.SaveChangesAsync(ct);
        await ApprovalAuditAsync(state == AP.Declined ? WorkOrderEvents.ApprovalDeclined : WorkOrderEvents.ApprovalApproved, round, w, new { state = old }, reasonText, ct);
        log.LogInformation("Work order {WorkOrderId} approval round {Round} {State}", w.Id, round.Round, state);
    }

    /// <summary>AP7: after an estimate edit, a new pending round when the latest round is approved and the new estimate crossed the threshold.</summary>
    private async Task ReapprovalIfNeededAsync(WorkOrder w, CancellationToken ct)
    {
        if (S.IsSealed(w.Status) || w.Status is S.Draft or S.PendingApproval or S.Completed) return;
        var latest = await LatestRoundAsync(w.Id, ct);
        var r = await RulesOfAsync(w, ct);
        if (latest is null || !WorkOrderApprovalRules.NeedsReapproval(latest.State, latest.EstimateSnapshot, w.EstimatedCost, r.ThresholdUsd)) return;
        await RequestRoundAsync(w, r, latest, ct);
    }

    private async Task<WorkOrderApprovalView?> ApprovalViewAsync(Guid workOrderId, bool costs, CancellationToken ct)
    {
        var a = await LatestRoundAsync(workOrderId, ct);
        if (a is null) return null;
        var ids = new[] { a.DecidedBy ?? Guid.Empty, a.DecidedForUserId ?? Guid.Empty };
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return new WorkOrderApprovalView(a.Id, a.Round, a.State, a.TypeRequired, costs ? a.ThresholdSnapshot : null, costs ? a.EstimateSnapshot : null, a.RequestedAt, a.DueBy,
            a.DecidedBy, a.DecidedBy is { } d ? names.GetValueOrDefault(d) : null, a.DecidedForUserId is { } f ? names.GetValueOrDefault(f) : null, a.DecidedAt, a.Reason);
    }

    private async Task ApprovalAuditAsync(string action, WorkOrderApproval a, WorkOrder w, object? old, string? reason, CancellationToken ct) =>
        await audit.WriteAsync(new AuditEntry(action, WorkEntityTypes.Approval, a.Id, old, new
        {
            work_order_id = w.Id, number = w.Number, approval_id = a.Id, round = a.Round, state = a.State, type_required = a.TypeRequired,
            threshold_usd = a.ThresholdSnapshot, estimate_usd = a.EstimateSnapshot, due_by = a.DueBy, decided_by = a.DecidedBy, decided_for_user_id = a.DecidedForUserId,
            decline_reason_id = a.DeclineReasonId,
        }, reason, SiteId: w.SiteId), ct);

    // ------------------------------------------------------------------------------------------------ the approval routes (B8)

    /// <summary>
    /// POST /work-orders/{id}/approval/approve: the open round. Round 1 pending moves the order Pending approval -> Approved (WO4,
    /// the transition route's path); a re-approval round (AP7) is decided and the order stays Approved; an exemption (exempt_pending
    /// or exempt_lapsed) becomes exempt_approved (AP5).
    /// </summary>
    public async Task<WorkOrderView> ApproveRoundAsync(Guid id, ApprovalDecisionRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Approve, w.SiteId, "You cannot approve work orders at this site.", ct);
        if (!IsPerson) throw new ForbiddenException("Only a person can decide an approval.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != w.RowVersion) throw new ConcurrencyException(await ViewAsync(w, ct));
        var round = await OpenRoundAsync(w.Id, true, ct) ?? throw new CodedException(409, WorkOrderCodes.NoOpenApproval, "This work order has no approval waiting.");
        EnsureSeparation(w);
        if (round.State == AP.Pending && w.Status == S.PendingApproval)
        {
            return await TransitionAsync(id, new TransitionRequest(T.Approve, rv, null, null, null, null, null), ct);
        }

        if (round.State == AP.Pending && (S.IsSealed(w.Status) || w.Status == S.Draft))
        {
            throw new CodedException(409, WorkOrderCodes.NoOpenApproval, "This work order has no approval waiting.");
        }

        await DecideRoundAsync(w, round, round.State == AP.Pending ? AP.Approved : AP.ExemptApproved, null, null, ct);
        return await ViewAsync(w, ct);
    }

    /// <summary>
    /// POST /work-orders/{id}/approval/decline: a reason is required (a Decline reason list value; Other needs the text). Round 1
    /// pending declines the order (WO5); a re-approval round is declined and start stays blocked. An exemption cannot be declined.
    /// </summary>
    public async Task<WorkOrderView> DeclineRoundAsync(Guid id, ApprovalDeclineRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Approve, w.SiteId, "You cannot decline work orders at this site.", ct);
        if (!IsPerson) throw new ForbiddenException("Only a person can decide an approval.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (req.ReasonId is null) throw new CodedException(422, WorkOrderCodes.ReasonRequired, "Choose a reason.");
        if (rv != w.RowVersion) throw new ConcurrencyException(await ViewAsync(w, ct));
        var round = await OpenRoundAsync(w.Id, true, ct) ?? throw new CodedException(409, WorkOrderCodes.NoOpenApproval, "This work order has no approval waiting.");
        if (round.State != AP.Pending)
        {
            throw new CodedException(409, WorkOrderCodes.InvalidTransition, "An emergency exemption is approved after the fact or lapses; it cannot be declined.");
        }

        if (w.Status == S.PendingApproval)
        {
            return await TransitionAsync(id, new TransitionRequest(T.Decline, rv, req.ReasonId, req.ReasonText, null, null, null), ct);
        }

        var reason = await ListValueAsync(req.ReasonId.Value, WorkOrderLists.DeclineReason, ct);
        if (reason is not { Active: true }) throw new CodedException(422, WorkOrderCodes.ReasonInvalid, "Choose a reason from the list.");
        var text = Clean(req.ReasonText);
        if (reason.Code == WorkOrderLists.OtherCode && text is null) throw new CodedException(422, WorkOrderCodes.ReasonTextRequired, "Describe the reason.");
        if (text is { Length: > ReasonTextMax }) throw new ValidationException("reasonText", $"Keep the reason to {ReasonTextMax} characters.");
        await DecideRoundAsync(w, round, AP.Declined, reason.Id, text ?? reason.Label, ct);
        return await ViewAsync(w, ct);
    }

    /// <summary>
    /// POST /work-orders/{id}/approval/exempt (WO18, AP4): a Draft order of an emergency priority, when the organization has set the
    /// after-the-fact window, is approved with exemption: Draft -> Approved (payload exemption true), round exempt_pending due by now
    /// plus the window; work may start; the approvers are told the approval is due after the fact.
    /// </summary>
    public async Task<WorkOrderView> ExemptAsync(Guid id, ApprovalDecisionRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, "You cannot approve work orders with exemption at this site.", ct);
        if (!IsPerson) throw new ForbiddenException("Only a person can approve with exemption.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != w.RowVersion) throw new ConcurrencyException(await ViewAsync(w, ct));
        var r = await RulesOfAsync(w, ct);
        if (w.Status != S.Draft || r.Hidden.Contains(S.Approved))
        {
            throw new CodedException(409, WorkOrderCodes.InvalidTransition, "Only a draft work order can be approved with exemption.",
                new Dictionary<string, object?> { ["allowed"] = await AllowedAsync(w, r, ct) });
        }

        var hours = await AfterFactHoursAsync(ct);
        switch (WorkOrderApprovalRules.ExemptionRefusal(await notices.IsEmergencyAsync(w.PriorityId, ct), hours))
        {
            case WorkOrderCodes.ExemptionNotEmergency:
                throw new CodedException(409, WorkOrderCodes.ExemptionNotEmergency, "Only an emergency work order can start before approval.");
            case WorkOrderCodes.ExemptionNotConfigured:
                throw new CodedException(409, WorkOrderCodes.ExemptionNotConfigured, "No after-the-fact approval window is set for this organization, so emergency work needs approval first.");
        }

        if (!r.ApprovalApplies) throw new CodedException(409, WorkOrderCodes.ApprovalNotRequired, "No approval needed; approve instead.");
        var now = clock.UtcNow;
        await CommitTransitionAsync(w, T.Approve, S.Approved, new Timing(now, false, null), now, null, null, true, true, ct);
        var latest = await LatestRoundAsync(w.Id, ct);
        var round = new WorkOrderApproval
        {
            Id = Ids.New(), WorkOrderId = w.Id, Round = WorkOrderApprovalRules.NextRound(latest?.Round), State = AP.ExemptPending, TypeRequired = r.TypeRequired,
            ThresholdSnapshot = r.ThresholdUsd, EstimateSnapshot = w.EstimatedCost, PreviousApprovalId = latest?.Id, RequestedAt = now,
            DueBy = WorkOrderApprovalRules.DueBy(now, hours!.Value),
        };
        db.Add(round);
        await db.SaveChangesAsync(ct);
        await ApprovalAuditAsync(WorkOrderEvents.ApprovalExempted, round, w, null, "Emergency exemption: approval after the fact", ct);
        await notices.ApprovalNeededAsync(w, round.Id, true, ct);
        log.LogInformation("Work order {WorkOrderId} approved with exemption, after-the-fact approval due {DueBy}", w.Id, round.DueBy);
        return await ViewAsync(w, ct);
    }

    /// <summary>
    /// GET /work-orders/approvals?tab=pending|reapproval|after_fact|lapsed (scr-wom-approval): open rounds of orders at the sites the
    /// caller may approve (and see), oldest first. Estimate and threshold only for holders of view_costs at the order's site.
    /// </summary>
    public async Task<ApprovalQueuePage> ApprovalQueueAsync(string? tab, CancellationToken ct = default)
    {
        var t = string.IsNullOrWhiteSpace(tab) ? ApprovalQueueTabs.Pending : tab.Trim();
        if (!ApprovalQueueTabs.All.Contains(t)) throw new ValidationException("tab", "Choose pending, reapproval, after_fact or lapsed.");
        var approveSites = await access.SitesAsync(Areas.WorkOrders, Actions.Approve, ct);
        var viewSites = await access.SitesAsync(Areas.WorkOrders, Actions.View, ct);
        var q = from a in db.Set<WorkOrderApproval>().AsNoTracking()
                join w in db.Set<WorkOrder>().AsNoTracking() on a.WorkOrderId equals w.Id
                select new { a, w };
        q = t switch
        {
            ApprovalQueueTabs.Pending => q.Where(x => x.a.State == AP.Pending && x.a.Round == 1),
            ApprovalQueueTabs.Reapproval => q.Where(x => x.a.State == AP.Pending && x.a.Round > 1),
            ApprovalQueueTabs.AfterFact => q.Where(x => x.a.State == AP.ExemptPending),
            _ => q.Where(x => x.a.State == AP.ExemptLapsed),
        };
        if (approveSites is not null) q = q.Where(x => approveSites.Contains(x.w.SiteId));
        if (viewSites is not null) q = q.Where(x => viewSites.Contains(x.w.SiteId));
        var total = await q.CountAsync(ct);
        var rows = await q.OrderBy(x => x.a.RequestedAt).ThenBy(x => x.a.Id).Take(QueueMax).ToListAsync(ct);
        if (rows.Count == 0) return new ApprovalQueuePage([], total);

        var siteIds = rows.Select(x => x.w.SiteId).Distinct().ToList();
        var siteNames = await db.Set<LocationNode>().AsNoTracking().Where(n => siteIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var labels = await LabelsAsync(rows.Select(x => x.w.PriorityId), ct);
        var priorityIds = rows.Select(x => x.w.PriorityId).Distinct().ToList();
        var emergency = await db.Set<WorkOrderPrioritySetting>().AsNoTracking().Where(s => priorityIds.Contains(s.PriorityValueId) && s.Emergency)
            .Select(s => s.PriorityValueId).ToListAsync(ct);
        var creatorIds = rows.Select(x => x.w.CreatedBy).Distinct().ToList();
        var creators = await db.Set<AppUser>().AsNoTracking().Where(u => creatorIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var costSites = await access.SitesAsync(Areas.WorkOrders, Actions.ViewCosts, ct);
        bool Costs(Guid site) => costSites is null || costSites.Contains(site);
        var items = rows.Select(x => new ApprovalQueueItem(x.w.Id, x.a.Id, x.w.Number, x.w.Title, x.w.Status, x.w.SiteId, siteNames.GetValueOrDefault(x.w.SiteId, string.Empty),
            labels.GetValueOrDefault(x.w.PriorityId, string.Empty), emergency.Contains(x.w.PriorityId), x.a.Round, x.a.State,
            Costs(x.w.SiteId) ? x.a.ThresholdSnapshot : null, Costs(x.w.SiteId) ? x.a.EstimateSnapshot : null, x.a.RequestedAt, x.a.DueBy,
            creators.GetValueOrDefault(x.w.CreatedBy, string.Empty), x.w.RowVersion)).ToList();
        return new ApprovalQueuePage(items, total);
    }
}
