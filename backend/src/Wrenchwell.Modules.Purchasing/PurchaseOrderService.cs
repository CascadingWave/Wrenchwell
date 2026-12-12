using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// Purchase orders (INV-24; Functional Spec Purchasing v1 section 6, PO1-PO10): always created from an APPROVED standard requisition,
/// one order per (vendor, ship-to storeroom) group, idempotent (ux_purchase_order_requisition_group). Draft &gt; Approved &gt; Sent &gt;
/// Partially received &gt; Received &gt; Closed | Cancelled. The approved total is the requisition's approved amount of the group: approve
/// and revise refuse a total above it x (1 + purchasing.po over_approval_tolerance_pct) with 409 exceeds_requisition_approval (the
/// increase-approval request is deferred, r3_design.md section 0). Send is RECORDED only (Wrenchwell sends nothing). An order is scoped
/// by the site of its ship-to storeroom (404 outside). Cancelling releases the requisition (RQ10).
/// </summary>
public sealed partial class PurchaseOrderService(
    AppDbContext db, PurchasingAccess access, IAuditWriter audit, INumberingService numbering, PurchasingLookups lookups, PurchasingRuleValues rules,
    InsuranceCheck insurance, RequisitionService requisitions, IClock clock)
{
    private const string Entity = "Purchase order";

    // ------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<PurchaseOrderListRow>> ListAsync(string? state, Guid? vendorId, Guid? siteId, DateOnly? expectedFrom, DateOnly? expectedTo, bool? overdue,
        string? q, CancellationToken ct)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var query = from o in db.Set<PurchaseOrder>().AsNoTracking()
                    join v in db.Set<Vendor>() on o.VendorId equals v.Id
                    join s in db.Set<StockLocation>() on o.ShipToStoreroomId equals s.Id
                    join r in db.Set<Requisition>() on o.RequisitionId equals r.Id
                    select new { o, VendorName = v.Name, RoomCode = s.Code, ReqNumber = r.Number };
        if (sites is not null) query = query.Where(x => sites.Contains(x.o.SiteId));
        if (!string.IsNullOrWhiteSpace(state)) query = query.Where(x => x.o.State == state);
        if (vendorId is { } vid) query = query.Where(x => x.o.VendorId == vid);
        if (siteId is { } sid) query = query.Where(x => x.o.SiteId == sid);
        if (expectedFrom is { } f) query = query.Where(x => x.o.ExpectedDate >= f);
        if (expectedTo is { } t) query = query.Where(x => x.o.ExpectedDate <= t);
        if (!string.IsNullOrWhiteSpace(q)) { var text = q.Trim().ToLower(); query = query.Where(x => x.o.Number.ToLower().Contains(text) || x.VendorName.ToLower().Contains(text)); }
        var rows = await query.OrderByDescending(x => x.o.CreatedAt).ThenByDescending(x => x.o.Id).Take(500).ToListAsync(ct);
        var names = await lookups.SiteNamesAsync(rows.Select(r => r.o.SiteId), ct);
        var today = lookups.TodayUtc;
        var orderSites = await access.SitesAsync(Actions.Order, ct);
        var approveSites = await access.SitesAsync(Actions.Approve, ct);
        bool Prices(Guid site) => orderSites is null || approveSites is null || orderSites.Contains(site) || approveSites.Contains(site); // K250
        var invoiceStatus = await PurchaseOrderInvoiceService.StatusesAsync(db, rows.Where(r => Prices(r.o.SiteId)).Select(r => r.o.Id).ToList(), ct);
        var result = rows.Select(x => new PurchaseOrderListRow(x.o.Id, x.o.Number, x.o.State, x.o.VendorId, x.VendorName, x.o.SiteId, names.GetValueOrDefault(x.o.SiteId),
            x.RoomCode, Prices(x.o.SiteId) ? x.o.TotalUsd : null, x.o.ExpectedDate, IsOverdue(x.o, today), x.ReqNumber, x.o.CreatedAt)
        {
            InvoiceStatus = Prices(x.o.SiteId) ? invoiceStatus.GetValueOrDefault(x.o.Id, InvoiceStatuses.None) : null, // Run 16 R2 (INV-25b)
        });
        return (overdue == true ? result.Where(r => r.Overdue) : result).ToList();
    }

    public async Task<PurchaseOrderView> GetAsync(Guid id, CancellationToken ct) => await ViewAsync(await VisibleAsync(id, ct), ct);

    // ------------------------------------------------------------------ PO1 create (and RQ9)

    public async Task<IReadOnlyList<PurchaseOrderView>> CreateFromRequisitionAsync(Guid requisitionId, CreateOrdersBody body, CancellationToken ct)
    {
        var r = await requisitions.VisibleAsync(requisitionId, ct);
        await access.EnsureAsync(Actions.Order, r.SiteId, "Requisition", "You cannot raise purchase orders at this site.", ct);
        if (r.State != RequisitionStates.Approved || r.Kind != RequisitionStates.KindStandard)
            throw new CodedException(409, PurchasingErrors.RequisitionNotInState, $"Requisition {r.Number} is {r.State}; a purchase order is raised from an approved standard requisition.");
        var vendorId = r.VendorId ?? body.VendorId ?? throw new ValidationException("vendorId", "Choose the vendor to order from.");
        var reason = await insurance.CheckAsync(vendorId, r.SiteId, body.InsuranceOverrideReason ?? r.InsuranceOverrideReason, ct);
        var vendor = await db.Set<Vendor>().AsNoTracking().SingleAsync(v => v.Id == vendorId, ct);
        var lines = await requisitions.LiveLinesAsync(r.Id, ct);
        var live = await db.Set<PurchaseOrder>().Where(o => o.RequisitionId == r.Id && o.State != PurchaseOrderStates.Cancelled).ToListAsync(ct);
        var created = new List<PurchaseOrder>();
        foreach (var group in lines.GroupBy(l => l.StoreroomId!.Value))
        {
            if (live.Any(o => o.VendorId == vendorId && o.ShipToStoreroomId == group.Key)) continue; // idempotent create
            created.Add(await CreateOrderAsync(r, vendor, group.Key, group.ToList(), reason, ct));
        }

        await MarkOrderedIfCompleteAsync(r, ct);
        var all = await db.Set<PurchaseOrder>().Where(o => o.RequisitionId == r.Id && o.State != PurchaseOrderStates.Cancelled).OrderBy(o => o.Number).ToListAsync(ct);
        var views = new List<PurchaseOrderView>();
        foreach (var o in all) views.Add(await ViewAsync(o, ct));
        return views;
    }

    private async Task<PurchaseOrder> CreateOrderAsync(Requisition r, Vendor vendor, Guid storeroomId, IReadOnlyList<RequisitionLine> lines, string? insuranceReason,
        CancellationToken ct)
    {
        var room = await db.Set<StockLocation>().AsNoTracking().SingleAsync(s => s.Id == storeroomId, ct);
        if (room.Status != Run5InventoryValues.LocationActive) throw new CodedException(409, PurchasingErrors.BinClosed, $"Storeroom {room.Code} is closed; change the requisition first.");
        var partIds = lines.Where(l => l.PartId != null).Select(l => l.PartId!.Value).ToList();
        var retired = await db.Set<Part>().AsNoTracking().Where(p => partIds.Contains(p.Id) && p.Status != Run5InventoryValues.PartActive).Select(p => p.PartNumber).FirstOrDefaultAsync(ct);
        if (retired is not null) throw new CodedException(409, PurchasingErrors.PartRetired, $"Part {retired} is retired.");
        var po = new PurchaseOrder
        {
            OrgId = r.OrgId, Id = Ids.New(), Number = await numbering.NextAsync(InventoryNumbering.PurchaseOrder, null, ct), State = PurchaseOrderStates.Draft,
            VendorId = vendor.Id, RequisitionId = r.Id, ShipToStoreroomId = room.Id, SiteId = r.SiteId, PaymentTermsSnapshot = vendor.PaymentTerms,
            ExpectedDate = r.RequiredBy, InsuranceOverrideReason = insuranceReason,
        };
        db.Add(po);
        var no = 0;
        foreach (var l in lines)
        {
            var price = l.EstimatedUnitPriceUsd ?? 0m;
            db.Add(new PurchaseOrderLine
            {
                OrgId = po.OrgId, Id = Ids.New(), PurchaseOrderId = po.Id, LineNo = ++no, RequisitionLineId = l.Id, PartId = l.PartId, Description = l.Description,
                QuantityOrdered = l.Quantity, PurchaseUnitId = l.PurchaseUnitId, ConversionFactor = l.ConversionFactor, UnitPriceUsd = price,
                AmountUsd = PurchasingMath.Cents(l.Quantity * price), ExpectedDate = l.NeededBy ?? r.RequiredBy, WorkOrderId = r.WorkOrderId, StoreroomId = room.Id,
            });
        }

        po.TotalUsd = lines.Sum(l => PurchasingMath.Cents(l.Quantity * (l.EstimatedUnitPriceUsd ?? 0m)));
        po.ApprovedTotalUsd = po.TotalUsd; // the requisition's approved amount for this group
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.OrderCreated, PurchasingEntityTypes.PurchaseOrder, po.Id, null,
            new { number = po.Number, requisitions = new[] { r.Number }, vendorId = vendor.Id, vendor = vendor.Name, shipTo = room.Code, total = po.TotalUsd }, null, po.SiteId), ct);
        return po;
    }

    /// <summary>RQ9: the requisition is Ordered when every live line is on a live purchase order line.</summary>
    private async Task MarkOrderedIfCompleteAsync(Requisition r, CancellationToken ct)
    {
        var lineIds = (await requisitions.LiveLinesAsync(r.Id, ct)).Select(l => l.Id).ToList();
        var onOrder = await (from pl in db.Set<PurchaseOrderLine>()
                             join o in db.Set<PurchaseOrder>() on pl.PurchaseOrderId equals o.Id
                             where lineIds.Contains(pl.RequisitionLineId) && o.State != PurchaseOrderStates.Cancelled && !pl.Cancelled
                             select pl.RequisitionLineId).Distinct().CountAsync(ct);
        if (onOrder < lineIds.Count || r.State != RequisitionStates.Approved) return;
        r.State = RequisitionStates.Ordered;
        r.OrderedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        var orders = await db.Set<PurchaseOrder>().AsNoTracking().Where(o => o.RequisitionId == r.Id && o.State != PurchaseOrderStates.Cancelled)
            .Select(o => new { o.Id, o.Number }).ToListAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.RequisitionOrdered, PurchasingEntityTypes.Requisition, r.Id, new { state = RequisitionStates.Approved },
            new { state = r.State, orders }, null, r.SiteId), ct);
    }

    // ------------------------------------------------------------------ PO2 edit, PO3 approve

    public async Task<PurchaseOrderView> EditAsync(Guid id, PoEditBody body, CancellationToken ct)
    {
        var po = await OrderableAsync(id, ct);
        if (po.State != PurchaseOrderStates.Draft) throw NotInState(po, "be edited");
        if (body.RowVersion is { } rv && rv != po.RowVersion) throw new ConcurrencyException(await ViewAsync(po, ct));
        po.ExpectedDate = body.ExpectedDate ?? po.ExpectedDate;
        po.Notes = PurchasingText.Optional(body.Notes, 1000, "notes", "Notes");
        var lines = await LinesAsync(po.Id, ct);
        var approvedQty = await db.Set<RequisitionLine>().AsNoTracking().Where(l => lines.Select(x => x.RequisitionLineId).Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Quantity, ct);
        foreach (var e in body.Lines ?? [])
        {
            var line = lines.SingleOrDefault(l => l.Id == e.LineId) ?? throw new ValidationException("lines", "A changed line is not on the order.");
            if (e.Quantity is { } q && q > approvedQty.GetValueOrDefault(line.RequisitionLineId))
                throw new CodedException(409, PurchasingErrors.ExceedsApproval, $"Line {line.LineNo}: the quantity is above the approved {approvedQty[line.RequisitionLineId]}.");
            ApplyLineEdit(line, e);
        }

        await EnsureLinePricesWithinAsync(po, lines, ct); // K256
        po.TotalUsd = lines.Where(l => !l.Cancelled).Sum(l => l.AmountUsd);
        await db.SaveChangesAsync(ct);
        return await ViewAsync(po, ct); // PO2: no event; row_version records the change
    }

    public async Task<PurchaseOrderView> ApproveAsync(Guid id, PoApproveBody body, CancellationToken ct)
    {
        var po = await OrderableAsync(id, ct);
        if (po.State != PurchaseOrderStates.Draft) throw NotInState(po, "be approved");
        if (body.RowVersion is { } rv && rv != po.RowVersion) throw new ConcurrencyException(await ViewAsync(po, ct));
        // K256 (CSE-R5-11): the person who raised the order never approves it
        if (po.CreatedBy == access.ActorId)
            throw new CodedException(409, PurchasingErrors.PoCreatorCannotApprove, "You created this purchase order; another person must approve it.");
        await EnsureWithinApprovalAsync(po, po.TotalUsd, ct);
        var lines = await LinesAsync(po.Id, ct);
        await EnsureLinePricesWithinAsync(po, lines, ct);
        if (lines.All(l => l.Cancelled)) throw new CodedException(422, PurchasingErrors.NoLines, "The order has no line to approve.");
        var undated = lines.FirstOrDefault(l => !l.Cancelled && l.ExpectedDate is null && po.ExpectedDate is null);
        if (undated is not null) throw new ValidationException("expectedDate", $"Enter the expected date of line {undated.LineNo} (or of the order).");
        var reason = await insurance.CheckAsync(po.VendorId, po.SiteId, body.InsuranceOverrideReason ?? po.InsuranceOverrideReason, ct);
        if (reason is not null) po.InsuranceOverrideReason = reason;
        po.State = PurchaseOrderStates.Approved;
        po.ApprovedAt = clock.UtcNow;
        po.ApprovedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.OrderApproved, PurchasingEntityTypes.PurchaseOrder, po.Id, new { state = PurchaseOrderStates.Draft },
            new { state = po.State, total = po.TotalUsd, approvedTotal = po.ApprovedTotalUsd, lines = LineSnapshot(lines) }, null, po.SiteId), ct);
        return await ViewAsync(po, ct);
    }

    // ------------------------------------------------------------------ PO4 send (recorded), PO5 revise, PO10 short-close

    public async Task<PurchaseOrderView> SendAsync(Guid id, PoSendBody body, CancellationToken ct)
    {
        var po = await OrderableAsync(id, ct);
        if (po.State is not (PurchaseOrderStates.Approved or PurchaseOrderStates.Sent or PurchaseOrderStates.PartiallyReceived)) throw NotInState(po, "be recorded as sent");
        var method = body.Method?.Trim();
        if (method is null || !SendMethods.All.Contains(method)) throw new ValidationException("method", "Choose how you sent it: printed, handed over or emailed outside Wrenchwell.");
        var reference = PurchasingText.Optional(body.Reference, 200, "reference", "The reference");
        if (reference is not null && reference.Contains('@')) throw new ValidationException("reference", "The reference cannot be an email address.");
        var reason = await insurance.CheckAsync(po.VendorId, po.SiteId, body.InsuranceOverrideReason ?? po.InsuranceOverrideReason, ct);
        if (reason is not null) po.InsuranceOverrideReason = reason;
        var now = clock.UtcNow;
        var first = po.State == PurchaseOrderStates.Approved;
        if (first)
        {
            po.State = PurchaseOrderStates.Sent;
            po.SentAt = now;
            po.SentBy = access.ActorId;
            po.SentMethod = method;
        }

        db.Add(new PurchaseOrderSendRecord
        {
            OrgId = po.OrgId, Id = Ids.New(), PurchaseOrderId = po.Id, RevisionNo = po.RevisionNo, Method = method, Reference = reference, SentBy = access.ActorId, SentAt = now,
            CreatedAt = now, CreatedBy = access.ActorId,
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.OrderSent, PurchasingEntityTypes.PurchaseOrder, po.Id, first ? new { state = PurchaseOrderStates.Approved } : null,
            new { state = po.State, method, hasReference = reference is not null, revisionNo = po.RevisionNo }, null, po.SiteId), ct); // CSE-R5-31: the free text stays on the send record only
        return await ViewAsync(po, ct);
    }

    public async Task<PurchaseOrderView> ReviseAsync(Guid id, PoReviseBody body, CancellationToken ct)
    {
        var po = await OrderableAsync(id, ct);
        if (po.State is not (PurchaseOrderStates.Sent or PurchaseOrderStates.PartiallyReceived)) throw NotInState(po, "be revised");
        if (body.RowVersion is { } rv && rv != po.RowVersion) throw new ConcurrencyException(await ViewAsync(po, ct));
        var reason = PurchasingText.Reason(body.Reason);
        var edits = body.Lines ?? [];
        if (edits.Count == 0) throw new ValidationException("lines", "Change at least one line.");
        var lines = await LinesAsync(po.Id, ct);
        var before = LineSnapshot(lines);
        var totalBefore = po.TotalUsd;
        foreach (var e in edits)
        {
            var line = lines.SingleOrDefault(l => l.Id == e.LineId && !l.Cancelled) ?? throw new ValidationException("lines", "A changed line is not on the order.");
            if (e.Quantity is { } q && q < line.ReceivedQty + line.ShortClosedQty)
                throw new CodedException(409, PurchasingErrors.RevisionBelowReceived,
                    $"Line {line.LineNo}: {line.ReceivedQty + line.ShortClosedQty} are already received or short-closed; the quantity cannot go below that.");
            ApplyLineEdit(line, e);
        }

        var totalAfter = lines.Where(l => !l.Cancelled).Sum(l => l.AmountUsd);
        await EnsureWithinApprovalAsync(po, totalAfter, ct);
        await EnsureLinePricesWithinAsync(po, lines, ct); // K256
        po.TotalUsd = totalAfter;
        po.RevisionNo += 1;
        var now = clock.UtcNow;
        var after = LineSnapshot(lines);
        db.Add(new PurchaseOrderRevision
        {
            OrgId = po.OrgId, Id = Ids.New(), PurchaseOrderId = po.Id, RevisionNo = po.RevisionNo, Reason = reason, ChangedBy = access.ActorId, ChangedAt = now,
            Before = PurchasingText.ToJson(new { lines = before }), After = PurchasingText.ToJson(new { lines = after }), TotalBeforeUsd = totalBefore, TotalAfterUsd = totalAfter,
            CreatedAt = now, CreatedBy = access.ActorId,
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.OrderRevised, PurchasingEntityTypes.PurchaseOrder, po.Id, new { lines = before, total = totalBefore },
            new { revisionNo = po.RevisionNo, lines = after, total = totalAfter }, reason, po.SiteId), ct);
        await RecalculateAsync(po, null, ct);
        return await ViewAsync(po, ct);
    }

    public async Task<PurchaseOrderView> ShortCloseLineAsync(Guid id, ShortCloseBody body, CancellationToken ct)
    {
        var po = await OrderableAsync(id, ct);
        if (po.State is not (PurchaseOrderStates.Sent or PurchaseOrderStates.PartiallyReceived)) throw NotInState(po, "short-close a line");
        var reason = PurchasingText.Reason(body.Reason, 300);
        var line = await db.Set<PurchaseOrderLine>().SingleOrDefaultAsync(l => l.Id == body.LineId && l.PurchaseOrderId == po.Id && !l.Cancelled, ct)
                   ?? throw new NotFoundException("Order line");
        var open = OpenQty(line);
        if (open <= 0) throw new CodedException(409, PurchasingErrors.PoNotInState, $"Line {line.LineNo} has nothing open to short-close.");
        line.ShortClosedQty += open;
        line.ShortCloseReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.OrderRevised, PurchasingEntityTypes.PurchaseOrder, po.Id, null,
            new { kind = PurchasingEventKinds.ShortClose, lineId = line.Id, lineNo = line.LineNo, shortClosedQty = open }, reason, po.SiteId), ct);
        await RecalculateAsync(po, null, ct);
        return await ViewAsync(po, ct);
    }

    // ------------------------------------------------------------------ PO8 close, PO9 cancel (and RQ10)

    public async Task<PurchaseOrderView> CloseAsync(Guid id, CloseBody body, CancellationToken ct)
    {
        var po = await OrderableAsync(id, ct);
        // the held check comes before the state guard: a held line is the reason the order is not Received yet
        if (await HeldCountAsync(po.Id, ct) > 0) throw new CodedException(409, PurchasingErrors.PoHasHeldLines, "Decide the held receipt lines before closing the order.");
        if (po.State != PurchaseOrderStates.Received) throw NotInState(po, "be closed");
        po.State = PurchaseOrderStates.Closed;
        po.CloseNote = PurchasingText.Optional(body.Note, 300, "note", "The note");
        po.ClosedAt = clock.UtcNow;
        po.ClosedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.OrderClosed, PurchasingEntityTypes.PurchaseOrder, po.Id, new { state = PurchaseOrderStates.Received },
            new { state = po.State, note = po.CloseNote }, null, po.SiteId), ct);
        return await ViewAsync(po, ct);
    }

    public async Task<PurchaseOrderView> CancelAsync(Guid id, ReasonBody body, CancellationToken ct)
    {
        var po = await OrderableAsync(id, ct);
        // the receipt check comes before the state guard: a received order answers why it cannot be cancelled
        if (await db.Set<PoReceipt>().AnyAsync(x => x.PurchaseOrderId == po.Id, ct))
            throw new CodedException(409, PurchasingErrors.PoHasReceipts, "Goods were received on this order; short-close the open lines and close it instead.");
        if (po.State is not (PurchaseOrderStates.Draft or PurchaseOrderStates.Approved or PurchaseOrderStates.Sent)) throw NotInState(po, "be cancelled");
        var reason = PurchasingText.Reason(body.Reason, 300);
        var from = po.State;
        po.State = PurchaseOrderStates.Cancelled;
        po.CancelReason = reason;
        po.CancelledAt = clock.UtcNow;
        po.CancelledBy = access.ActorId;
        foreach (var l in await LinesAsync(po.Id, ct)) l.Cancelled = true;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.OrderCancelled, PurchasingEntityTypes.PurchaseOrder, po.Id, new { state = from }, new { state = po.State }, reason,
            po.SiteId), ct);
        await ReleaseRequisitionAsync(po, ct);
        return await ViewAsync(po, ct);
    }

    /// <summary>RQ10: an Ordered requisition returns to Approved when one of its orders is cancelled (its lines are free to order again).</summary>
    private async Task ReleaseRequisitionAsync(PurchaseOrder po, CancellationToken ct)
    {
        var r = await db.Set<Requisition>().SingleAsync(x => x.Id == po.RequisitionId, ct);
        if (r.State != RequisitionStates.Ordered) return;
        r.State = RequisitionStates.Approved;
        r.OrderedAt = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.RequisitionChanged, PurchasingEntityTypes.Requisition, r.Id, new { state = RequisitionStates.Ordered },
            new { kind = PurchasingEventKinds.PoCancelled, state = r.State, orderId = po.Id, order = po.Number }, null, r.SiteId), ct);
    }

    // ------------------------------------------------------------------ PO6, PO7: the state after a receipt (system)

    /// <summary>
    /// Recalculates a Sent / Partially received / Received order after a receipt, a return or a short-close: Received when every open
    /// quantity is 0 and no line is Held, Partially received when something was received, otherwise unchanged. Audits PO6 (with the
    /// receipt number) and PO7.
    /// </summary>
    internal async Task RecalculateAsync(PurchaseOrder po, string? receiptNumber, CancellationToken ct)
    {
        if (po.State is not (PurchaseOrderStates.Sent or PurchaseOrderStates.PartiallyReceived or PurchaseOrderStates.Received)) return;
        var lines = (await LinesAsync(po.Id, ct)).Where(l => !l.Cancelled).ToList();
        var allSettled = lines.All(l => OpenQty(l) <= 0);
        var held = await HeldCountAsync(po.Id, ct);
        var netReceived = lines.Sum(l => l.ReceivedQty);
        var from = po.State;
        var to = allSettled && held == 0 ? PurchaseOrderStates.Received : netReceived > 0 ? PurchaseOrderStates.PartiallyReceived : from;
        if (to == from && !(to == PurchaseOrderStates.PartiallyReceived && receiptNumber is not null)) return;
        po.State = to;
        await db.SaveChangesAsync(ct);
        if (to == PurchaseOrderStates.Received)
            await audit.WriteAsync(new AuditEntry(PurchasingEvents.OrderReceived, PurchasingEntityTypes.PurchaseOrder, po.Id, new { state = from },
                new { state = to, receipt = receiptNumber }, null, po.SiteId), ct);
        else if (to == PurchaseOrderStates.PartiallyReceived)
            await audit.WriteAsync(new AuditEntry(PurchasingEvents.OrderReceivedPartial, PurchasingEntityTypes.PurchaseOrder, po.Id, new { state = from },
                new { state = to, receipt = receiptNumber, netReceived }, null, po.SiteId), ct);
    }

    // ------------------------------------------------------------------ helpers

    internal static decimal OpenQty(PurchaseOrderLine l) => l.QuantityOrdered - l.ReceivedQty - l.ShortClosedQty;

    internal async Task<PurchaseOrder> VisibleAsync(Guid id, CancellationToken ct)
    {
        var po = await db.Set<PurchaseOrder>().SingleOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException(Entity);
        await access.EnsureVisibleAsync(po.SiteId, Entity, ct);
        return po;
    }

    private async Task<PurchaseOrder> OrderableAsync(Guid id, CancellationToken ct)
    {
        var po = await VisibleAsync(id, ct);
        if (!await access.HasForSiteAsync(Actions.Order, po.SiteId, ct)) throw new ForbiddenException("You cannot change purchase orders at this site.");
        return po;
    }

    internal async Task<List<PurchaseOrderLine>> LinesAsync(Guid orderId, CancellationToken ct) =>
        await db.Set<PurchaseOrderLine>().Where(l => l.PurchaseOrderId == orderId).OrderBy(l => l.LineNo).ToListAsync(ct);

    private async Task<int> HeldCountAsync(Guid orderId, CancellationToken ct) =>
        await (from l in db.Set<PoReceiptLine>()
               join r in db.Set<PoReceipt>() on l.PoReceiptId equals r.Id
               where r.PurchaseOrderId == orderId && l.State == ReceiptLineStates.Held
               select l.Id).CountAsync(ct);

    /// <summary>409 exceeds_requisition_approval above the approved total x (1 + over_approval_tolerance_pct).</summary>
    private const int ConflictStatus = 409;

    [RuleGoverned]
    private async Task EnsureWithinApprovalAsync(PurchaseOrder po, decimal total, CancellationToken ct)
    {
        var tolerance = await rules.NumberAsync(PurchasingRules.PoSet, PurchasingRules.OverApprovalTolerancePct, ct);
        var ceiling = PurchasingMath.WithinTolerance(po.ApprovedTotalUsd ?? 0m, tolerance);
        if (total > ceiling)
            throw new CodedException(ConflictStatus, PurchasingErrors.ExceedsApproval,
                $"The order total {total:0.00} USD is above the approved {(po.ApprovedTotalUsd ?? 0m):0.00} USD; raise a new requisition for the difference.",
                new Dictionary<string, object?> { ["approvedTotalUsd"] = po.ApprovedTotalUsd, ["totalUsd"] = total });
    }

    /// <summary>
    /// K256 (CSE-R5-11): each live line's unit price is at most its requisition line's approved estimate x (1 + purchasing.po
    /// over_approval_tolerance_pct), so a unit price cannot be inflated by trading quantity under the total; else 409
    /// exceeds_requisition_approval naming the line.
    /// </summary>
    [RuleGoverned]
    private async Task EnsureLinePricesWithinAsync(PurchaseOrder po, IReadOnlyList<PurchaseOrderLine> lines, CancellationToken ct)
    {
        var tolerance = await rules.NumberAsync(PurchasingRules.PoSet, PurchasingRules.OverApprovalTolerancePct, ct);
        var reqLineIds = lines.Select(l => l.RequisitionLineId).ToList();
        var estimates = await db.Set<RequisitionLine>().AsNoTracking().Where(l => reqLineIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.EstimatedUnitPriceUsd ?? 0m, ct);
        foreach (var l in lines.Where(x => !x.Cancelled))
        {
            var estimate = estimates.GetValueOrDefault(l.RequisitionLineId);
            if (l.UnitPriceUsd > PurchasingMath.WithinTolerance(estimate, tolerance))
                throw new CodedException(ConflictStatus, PurchasingErrors.ExceedsApproval,
                    $"Line {l.LineNo}: the unit price {l.UnitPriceUsd:0.00##} USD is above the approved estimate {estimate:0.00##} USD; raise a new requisition for the difference.",
                    new Dictionary<string, object?> { ["lineId"] = l.Id, ["approvedUnitPriceUsd"] = estimate, ["unitPriceUsd"] = l.UnitPriceUsd, ["orderNumber"] = po.Number });
        }
    }

    private static void ApplyLineEdit(PurchaseOrderLine line, PoLineEdit e)
    {
        if (e.Quantity is { } q)
        {
            if (q <= 0 || decimal.Round(q, 4) != q) throw new ValidationException("lines", $"Line {line.LineNo}: enter a quantity greater than zero (at most 4 decimals).");
            line.QuantityOrdered = q;
        }

        if (e.UnitPriceUsd is { } p)
        {
            if (!VendorService.PriceFits(p)) throw new ValidationException("lines", $"Line {line.LineNo}: enter a price of 0 or more with at most 4 decimals.");
            line.UnitPriceUsd = p;
        }

        if (e.ExpectedDate is { } d) line.ExpectedDate = d;
        line.AmountUsd = PurchasingMath.Cents(line.QuantityOrdered * line.UnitPriceUsd);
    }

    private static object LineSnapshot(IEnumerable<PurchaseOrderLine> lines) =>
        lines.Select(l => new { l.Id, l.LineNo, l.QuantityOrdered, l.UnitPriceUsd, l.AmountUsd, l.ExpectedDate, l.Cancelled }).ToList();

    private static bool IsOverdue(PurchaseOrder o, DateOnly today) =>
        o.ExpectedDate is { } d && d < today && o.State is PurchaseOrderStates.Approved or PurchaseOrderStates.Sent or PurchaseOrderStates.PartiallyReceived;

    private static CodedException NotInState(PurchaseOrder po, string what) =>
        new(409, PurchasingErrors.PoNotInState, $"Purchase order {po.Number} is {po.State.Replace('_', ' ')}; it cannot {what} now.",
            new Dictionary<string, object?> { ["state"] = po.State });
}
