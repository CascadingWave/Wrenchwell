using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>The requisition view: lines with their order trace, decisions, orders, the caller's decision and the allowed actions.</summary>
public sealed partial class RequisitionService
{
    internal async Task<RequisitionView> ViewAsync(Requisition r, CancellationToken ct)
    {
        var lines = await db.Set<RequisitionLine>().AsNoTracking().Where(l => l.RequisitionId == r.Id).OrderBy(l => l.LineNo).ToListAsync(ct);
        var partIds = lines.Where(l => l.PartId != null).Select(l => l.PartId!.Value).Distinct().ToList();
        var parts = await db.Set<Part>().AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.PartNumber, ct);
        var unitIds = lines.Where(l => l.PurchaseUnitId != null).Select(l => l.PurchaseUnitId!.Value).Distinct().ToList();
        var units = await db.Set<UnitOfMeasure>().AsNoTracking().Where(u => unitIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Code, ct);
        var roomIds = lines.Where(l => l.StoreroomId != null).Select(l => l.StoreroomId!.Value).Distinct().ToList();
        var rooms = await db.Set<StockLocation>().AsNoTracking().Where(s => roomIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Code, ct);
        var lineIds = lines.Select(l => l.Id).ToList();
        var ordered = await (from pl in db.Set<PurchaseOrderLine>().AsNoTracking()
                             join o in db.Set<PurchaseOrder>() on pl.PurchaseOrderId equals o.Id
                             where lineIds.Contains(pl.RequisitionLineId) && o.State != PurchaseOrderStates.Cancelled && !pl.Cancelled
                             select new { pl.RequisitionLineId, pl.Id, o.Number }).ToListAsync(ct);
        var orders = await db.Set<PurchaseOrder>().AsNoTracking().Where(o => o.RequisitionId == r.Id).OrderBy(o => o.Number)
            .Select(o => new OrderRef(o.Id, o.Number, o.State)).ToListAsync(ct);
        var decisions = await db.Set<RequisitionDecision>().AsNoTracking().Where(d => d.RequisitionId == r.Id).OrderBy(d => d.RoundNo).ThenBy(d => d.DecidedAt).ToListAsync(ct);
        var names = await lookups.UserNamesAsync(decisions.Select(d => (Guid?)d.DecidedBy).Append(r.RequesterUserId).Append(r.ApprovedBy), ct);
        var vendor = r.VendorId is { } vid ? await db.Set<Vendor>().AsNoTracking().SingleOrDefaultAsync(v => v.Id == vid, ct) : null;
        var insurance = vendor is null ? null : (await lookups.InsuranceAsync([vendor.Id], await lookups.TodayAtSiteAsync(r.SiteId, ct), ct))[vendor.Id].Status;
        var woNumber = r.WorkOrderId is { } wid ? await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == wid).Select(w => w.Number).SingleOrDefaultAsync(ct) : null;
        var siteName = (await lookups.SiteNamesAsync([r.SiteId], ct)).GetValueOrDefault(r.SiteId);
        var prices = await access.SeesRequisitionPricesAsync(r.RequesterUserId, r.SiteId, ct); // K250
        var lineViews = lines.Select(l =>
        {
            var o = ordered.FirstOrDefault(x => x.RequisitionLineId == l.Id);
            return new RequisitionLineView(l.Id, l.LineNo, l.PartId, l.PartId is { } p ? parts.GetValueOrDefault(p) : null, l.Description, l.Quantity, l.PurchaseUnitId,
                l.PurchaseUnitId is { } u ? units.GetValueOrDefault(u) : null, l.ConversionFactor, l.UnitText, prices ? l.EstimatedUnitPriceUsd : null, prices ? l.LineTotalUsd : null,
                l.CategoryId, l.StoreroomId,
                l.StoreroomId is { } s ? rooms.GetValueOrDefault(s) : null, l.NeededBy, l.SuggestedByReorder, PurchasingText.Json(l.ReorderEvidence), l.RemovedAt != null,
                l.RemovedByApprover, o?.Id, o?.Number);
        }).ToList();
        var live = lines.Where(l => l.RemovedAt == null).ToList();
        var decision = await DecisionAsync(r, ct);
        return new RequisitionView(r.Id, r.Number, r.Kind, r.Source, r.State, r.SiteId, siteName, r.RequesterUserId, NameOf(names, r.RequesterUserId), r.DraftedByActorKind,
            r.VendorId, vendor?.Name, insurance, r.WorkOrderId, woNumber, r.RequiredBy, r.Justification, prices ? r.TotalUsd : null, r.SplitFlag, r.SplitSiblingCount,
            r.InsuranceOverrideReason, r.RejectedReason, r.CancelledReason, r.CopiedFromRequisitionId, r.CreatedAt, r.SubmittedAt, r.ApprovedAt,
            r.ApprovedBy is { } ab ? names.GetValueOrDefault(ab) : null, r.OrderedAt, lineViews,
            decisions.Select(d => new RequisitionDecisionRow(d.RoundNo, d.Decision, d.DecidedBy, names.GetValueOrDefault(d.DecidedBy), d.DecidedAt, d.Reason, prices ? d.AmountUsd : null,
                d.RequiredLevel, d.SplitAcknowledged)).ToList(),
            orders, live.Count(l => ordered.Any(o => o.RequisitionLineId == l.Id)), decision, await AllowedAsync(r, decision, orders, ct), r.RowVersion,
            decision.CanDecide && !prices ? DecisionReasons.AmountUnavailable : null); // CO-R6-7 item 7: the UI disables Approve with this reason
    }

    /// <summary>The actions the caller may take now (the screen enables controls from this list; the server checks again on the call).</summary>
    private async Task<IReadOnlyList<string>> AllowedAsync(Requisition r, DecisionView d, IReadOnlyList<OrderRef> orders, CancellationToken ct)
    {
        var list = new List<string>();
        var mine = r.RequesterUserId == access.ActorId;
        var create = await access.HasForSiteAsync(Actions.Create, r.SiteId, ct);
        var edit = await access.HasForSiteAsync(Actions.Edit, r.SiteId, ct);
        var order = await access.HasForSiteAsync(Actions.Order, r.SiteId, ct);
        var ownerOrEdit = (mine && create) || edit;
        var liveOrder = orders.Any(o => o.State != PurchaseOrderStates.Cancelled);
        switch (r.State)
        {
            case RequisitionStates.Draft:
                if (ownerOrEdit) list.Add("edit");
                if (create) list.Add("submit");
                break;
            case RequisitionStates.Submitted:
                if (d.CanDecide) list.AddRange(["approve", "reject", "change"]);
                break;
            case RequisitionStates.Changed:
                if (ownerOrEdit) list.Add("resubmit");
                break;
            case RequisitionStates.Approved:
                if (ownerOrEdit && !liveOrder) list.Add("edit_after_approval");
                if (order && r.Kind == RequisitionStates.KindStandard) list.Add("create_order");
                if (order && r.Kind == RequisitionStates.KindDirect) list.Add("record_purchase");
                break;
        }

        if (r.State is RequisitionStates.Draft or RequisitionStates.Submitted or RequisitionStates.Approved or RequisitionStates.Changed && !liveOrder
            && (mine || edit || await access.HasForSiteAsync(Actions.Administer, r.SiteId, ct)))
            list.Add("cancel");
        if (create) list.Add("copy");
        return list;
    }
}
