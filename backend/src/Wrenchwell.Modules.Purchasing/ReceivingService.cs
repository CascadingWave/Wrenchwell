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
/// Receiving (INV-24, INV-11 caller side; Functional Spec Purchasing v1 section 7, RL1-RL5; D5, D6, D29). The purchase order row is
/// locked (SELECT ... FOR UPDATE) for the whole receipt, so two receipts of one order serialize and over-receipt is computed on the
/// settled balance. Within open x (1 + over_receipt_tolerance_pct) a line is Accepted and posts a receive row through IStockService in
/// the same transaction (unit cost = received price / frozen factor, 4 decimals); the excess is a separate Held line (over_receipt); a
/// price beyond price_variance_tolerance_pct holds the whole line. Held lines post nothing until another person (purchasing.approve, not
/// the receiver) approves them. Return to vendor is a NEW return line with a compensating ledger row linked to the receive row. The
/// receiver is never the requester or the approver of the requisition (409 receiver_conflict). The X-Client-Operation-Id is the
/// receipt's idempotency key: a retried receive returns the first receipt. Purchasing never edits a quantity: the ledger does.
/// </summary>
public sealed class ReceivingService(
    AppDbContext db, PurchasingAccess access, IAuditWriter audit, INumberingService numbering, PurchasingLookups lookups, PurchasingRuleValues rules, IStockService stock,
    IDirectPurchaseCost directCost, PriceHistory prices, PurchaseOrderService orders, RequisitionService requisitions, PurchasingNotices notices, IClock clock, InsuranceCheck insurance,
    Wrenchwell.Modules.Inventory.Contracts.IPartAttributeCheck partChecks)
{
    private const string Entity = "Receipt";
    private const int DirectQuantityScale = 3;

    private sealed record Tolerances(decimal OverReceiptPct, decimal PriceVariancePct);

    // ------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<ReceiptListRow>> ListAsync(Guid? orderId, Guid? vendorId, bool? held, CancellationToken ct)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var q = from r in db.Set<PoReceipt>().AsNoTracking()
                join o in db.Set<PurchaseOrder>() on r.PurchaseOrderId equals o.Id into os
                from o in os.DefaultIfEmpty()
                select new { r, Number = o == null ? null : o.Number, VendorId = o == null ? (Guid?)null : o.VendorId };
        if (sites is not null) q = q.Where(x => sites.Contains(x.r.SiteId));
        if (orderId is { } oid) q = q.Where(x => x.r.PurchaseOrderId == oid);
        if (vendorId is { } vid) q = q.Where(x => x.VendorId == vid);
        if (held == true) q = q.Where(x => db.Set<PoReceiptLine>().Any(l => l.PoReceiptId == x.r.Id && l.State == ReceiptLineStates.Held));
        var rows = await q.OrderByDescending(x => x.r.ReceivedAt).Take(500).ToListAsync(ct);
        var ids = rows.Select(x => x.r.Id).ToList();
        var lines = await db.Set<PoReceiptLine>().AsNoTracking().Where(l => ids.Contains(l.PoReceiptId)).Select(l => new { l.PoReceiptId, l.State }).ToListAsync(ct);
        var vendorIds = rows.Where(x => x.VendorId != null).Select(x => x.VendorId!.Value).Distinct().ToList();
        var vendors = await db.Set<Vendor>().AsNoTracking().Where(v => vendorIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Name, ct);
        var names = await lookups.UserNamesAsync(rows.Select(x => (Guid?)x.r.ReceivedBy), ct);
        return rows.Select(x => new ReceiptListRow(x.r.Id, x.r.Number, x.r.Kind, x.r.PurchaseOrderId, x.Number, x.VendorId is { } v ? vendors.GetValueOrDefault(v) : null, x.r.SiteId,
            names.GetValueOrDefault(x.r.ReceivedBy), x.r.ReceivedAt, lines.Count(l => l.PoReceiptId == x.r.Id),
            lines.Count(l => l.PoReceiptId == x.r.Id && l.State == ReceiptLineStates.Held), x.r.PackingSlipRef)).ToList();
    }

    public async Task<IReadOnlyList<HeldLineRow>> HeldAsync(CancellationToken ct)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var q = from l in db.Set<PoReceiptLine>().AsNoTracking().Where(l => l.State == ReceiptLineStates.Held)
                join r in db.Set<PoReceipt>() on l.PoReceiptId equals r.Id
                select new { l, r };
        if (sites is not null) q = q.Where(x => sites.Contains(x.r.SiteId));
        var rows = await q.OrderBy(x => x.r.ReceivedAt).Take(500).ToListAsync(ct);
        var result = new List<HeldLineRow>();
        foreach (var g in rows.GroupBy(x => x.r.Id))
        {
            var view = await ViewAsync(g.First().r, ct);
            foreach (var x in g)
                result.Add(new HeldLineRow(view.Id, view.Number, view.PurchaseOrderId, view.PurchaseOrderNumber, view.VendorName, view.ReceivedByName, view.ReceivedAt,
                    view.Lines.First(v => v.Id == x.l.Id)));
        }

        return result;
    }

    public async Task<ReceiptView> GetAsync(Guid id, CancellationToken ct)
    {
        var r = await db.Set<PoReceipt>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        await access.EnsureVisibleAsync(r.SiteId, Entity, ct);
        return await ViewAsync(r, ct);
    }

    // ------------------------------------------------------------------ RL1 / RL2 receive against a purchase order

    public async Task<ReceiptView> ReceiveAsync(Guid orderId, ReceiptBody body, CancellationToken ct)
    {
        var key = access.RequireOperationKey();
        var po = await LockOrderAsync(orderId, ct); // 404 outside the caller's sites, before any replay answer (CSE-R5-28)
        await access.EnsureAsync(Actions.Receive, po.SiteId, "Purchase order", "You cannot receive goods at this site.", ct);
        if (await ReplayAsync(key, po.Id, null, ct) is { } replay) return await ViewAsync(replay, ct); // a retried receive of this order by this person
        if (po.State is PurchaseOrderStates.Closed or PurchaseOrderStates.Cancelled)
            throw new CodedException(409, PurchasingErrors.PoClosed, $"Purchase order {po.Number} is {po.State}; nothing more is received on it.");
        // CSE-R5-29, ruled by the R3 race contract (INV-24 RL2): a receipt on a Received order is RECORDED and every line is Held as over_receipt
        // (open is 0), posting nothing until another person decides. A receipt racing the one that completed the order (the PO lock serializes
        // them) is therefore held, not refused, and goods that physically arrived are never left unrecorded. The threat model states this.
        if (po.State is PurchaseOrderStates.Draft or PurchaseOrderStates.Approved)
            throw new CodedException(409, PurchasingErrors.PoNotSent, $"Purchase order {po.Number} is not recorded as sent yet. Record the send first.");
        var req = await db.Set<Requisition>().AsNoTracking().SingleAsync(r => r.Id == po.RequisitionId, ct);
        EnsureNotRequesterOrApprover(req);
        var input = body.Lines ?? [];
        if (input.Count == 0 || input.All(l => l.Quantity <= 0)) throw new CodedException(422, PurchasingErrors.NothingToReceive, "Enter what arrived on at least one line.");
        var tol = await TolerancesAsync(ct);
        var poLines = await orders.LinesAsync(po.Id, ct);
        // Run 9 R6 (PEN-46-AC2): a receipt into a flagged storeroom warns first (no receipt line is stored without the reason)
        var checkContext = new PartCheckContext(R6Values.EventReceipt, R6Values.MovementPurchaseReceipt, po.SiteId);
        var checkItems = new List<PartCheckItem>();
        foreach (var b in input.Where(l => l.Quantity > 0))
        {
            var pl = poLines.SingleOrDefault(l => l.Id == b.PoLineId && !l.Cancelled);
            if (pl?.PartId is not { } partId) continue;
            Guid? room = b.BinId is { } binId
                ? await db.Set<StockLocation>().AsNoTracking().Where(x => x.Id == binId).Select(x => x.ParentId).SingleOrDefaultAsync(ct)
                : pl.StoreroomId ?? po.ShipToStoreroomId;
            if (room is { } r) checkItems.Add(new PartCheckItem(partId, R6Values.AppliesStoreroom, r));
        }

        var warnings = await partChecks.EvaluateAsync(checkContext, [.. checkItems.Distinct()], body.WarningReason, ct);
        var receipt = await NewReceiptAsync(ReceiptLineStates.ReceiptStandard, po.Id, null, po.SiteId, body.PackingSlipRef, body.Note, key, ct);
        var lineNo = 0;
        var seq = 0;
        var events = new List<(string Event, PoReceiptLine Line)>();
        for (var i = 0; i < input.Count; i++)
        {
            var b = input[i];
            if (b.Quantity <= 0) continue;
            var pl = poLines.SingleOrDefault(l => l.Id == b.PoLineId && !l.Cancelled) ?? throw new ValidationException($"lines[{i}].poLineId", "This line is not on the order.");
            await ReceiveLineAsync(po, receipt, pl, b, i, tol, key, events, () => ++lineNo, () => ++seq, ct);
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.ReceiptCreated, PurchasingEntityTypes.Receipt, receipt.Id, null,
            new { number = receipt.Number, kind = receipt.Kind, orderId = po.Id, order = po.Number, lines = events.Count, packingSlipRef = receipt.PackingSlipRef }, null, po.SiteId), ct);
        foreach (var (ev, line) in events) await LineAuditAsync(ev, line, null, null, ct);
        await orders.RecalculateAsync(po, receipt.Number, ct);
        await partChecks.RecordAsync(checkContext, warnings, body.WarningReason, ct);
        var heldCount = events.Count(e => e.Line.State == ReceiptLineStates.Held);
        if (heldCount > 0) await notices.ReceiptHeldAsync(receipt, po.Number, heldCount, ct);
        return await ViewAsync(receipt, ct);
    }

    private async Task ReceiveLineAsync(PurchaseOrder po, PoReceipt receipt, PurchaseOrderLine pl, ReceiptLineBody b, int i, Tolerances tol, string key,
        List<(string, PoReceiptLine)> events, Func<int> nextLine, Func<int> nextSeq, CancellationToken ct)
    {
        if (decimal.Round(b.Quantity, 4) != b.Quantity) throw new ValidationException($"lines[{i}].quantity", "A quantity has at most 4 decimals.");
        var price = b.UnitPriceUsd ?? pl.UnitPriceUsd;
        if (!VendorService.PriceFits(price)) throw new ValidationException($"lines[{i}].unitPriceUsd", "Enter a price of 0 or more with at most 4 decimals.");
        var bin = await BinAsync(b.BinId, pl.StoreroomId ?? po.ShipToStoreroomId, $"lines[{i}].binId", ct);
        var accept = Math.Min(b.Quantity, PurchasingMath.WithinTolerance(PurchaseOrderService.OpenQty(pl), tol.OverReceiptPct));
        var excess = b.Quantity - accept;
        var variance = PurchasingMath.VariancePct(price, pl.UnitPriceUsd);
        var priceHeld = PurchasingMath.PriceHeld(variance, tol.PriceVariancePct);
        if (accept > 0)
        {
            var line = NewLine(receipt, pl, nextLine(), accept, price, variance, bin.Id);
            line.ExpiresOn = b.ExpiresOn; // review fix C5 (M068): a held line keeps its expiry date for the approval
            if (priceHeld)
            {
                Hold(line, ReceiptLineStates.HoldPriceVariance, overReceipt: false);
                events.Add((PurchasingEvents.ReceiptHeld, line));
            }
            else
            {
                await AcceptAsync(po, pl, line, b.ExpiresOn, key, nextSeq(), ct);
                events.Add((PurchasingEvents.ReceiptAccepted, line));
            }
        }

        if (excess > 0)
        {
            var over = NewLine(receipt, pl, nextLine(), excess, price, variance, bin.Id);
            over.ExpiresOn = b.ExpiresOn; // review fix C5 (M068)
            Hold(over, ReceiptLineStates.HoldOverReceipt, overReceipt: true);
            events.Add((PurchasingEvents.ReceiptHeld, over));
        }
    }

    /// <summary>Posts the receive row (base quantity, unit cost per base unit), stores the line with its ledger id, counts it on the order line and records the price.</summary>
    private async Task AcceptAsync(PurchaseOrder po, PurchaseOrderLine pl, PoReceiptLine line, DateOnly? expiresOn, string key, int seq, CancellationToken ct,
        Action<PoReceiptLine>? decide = null)
    {
        var partId = line.PartId ?? throw new ValidationException("lines", "A received order line names a catalogue part.");
        var binId = line.BinId ?? throw new ValidationException("binId", "Choose the bin to put the goods away in.");
        var price = line.ReceivedUnitPriceUsd ?? 0m;
        var posted = await stock.PostAsync(new StockPost(LedgerKinds.Receive, partId, binId, line.BaseQuantity, null, LedgerSources.PoReceiptLine, SourceId: line.Id,
            UnitCostUsd: PurchasingMath.UnitPrice(price / line.ConversionFactor), ExpiresOn: expiresOn, ActorKind: LedgerActorKinds.Human), key, seq, ct);
        line.State = ReceiptLineStates.Accepted;
        line.LedgerTransactionId = posted.Id;
        decide?.Invoke(line); // a held line's decision is written with its move to accepted (ck_po_receipt_line_decided)
        if (db.Entry(line).State == EntityState.Detached) db.Add(line);
        pl.ReceivedQty += line.Quantity;
        await db.SaveChangesAsync(ct);
        await prices.AppendAsync(partId, po.VendorId, price, pl.PurchaseUnitId, lookups.TodayUtc, PriceSources.Receipt, line.Id, ct);
    }

    // ------------------------------------------------------------------ RL3 approve held, RL4 decline held

    public async Task<ReceiptView> ApproveHeldAsync(Guid lineId, ReasonBody body, CancellationToken ct)
    {
        var (line, receipt) = await HeldForDecisionAsync(lineId, true, ct);
        var reason = PurchasingText.Reason(body.Reason);
        var now = clock.UtcNow;
        if (receipt.Kind == ReceiptLineStates.ReceiptDirect)
        {
            var req = await db.Set<Requisition>().AsNoTracking().SingleAsync(r => r.Id == receipt.RequisitionId, ct);
            var reqLine = (await requisitions.LiveLinesAsync(req.Id, ct)).First();
            line.WorkOrderPartLineId = await directCost.AddDirectCostAsync(req.WorkOrderId!.Value, reqLine.Description, line.Quantity, reqLine.UnitText,
                line.ReceivedUnitPriceUsd ?? 0m, line.PartId, ct); // 409 use_addendum while the order stays closed
            line.State = ReceiptLineStates.Accepted;
            Decide(line, reason, now);
            await db.SaveChangesAsync(ct);
        }
        else
        {
            var po = await LockOrderAsync(receipt.PurchaseOrderId!.Value, ct);
            // Run 7 CO-R7-9 (b): the level of the PO line's whole open held value is decided UNDER the order lock, so two approvers of two
            // held lines of one order line cannot each see a below-band value
            await EnsureHeldLevelAsync(line, receipt, ct);
            if (po.State is PurchaseOrderStates.Closed or PurchaseOrderStates.Cancelled)
                throw new CodedException(409, PurchasingErrors.PoClosed, $"Purchase order {po.Number} is {po.State}; the held goods cannot be accepted on it.");
            var pl = await db.Set<PurchaseOrderLine>().FirstAsync(l => l.Id == line.PurchaseOrderLineId, ct);
            // CSE-R5-10: a price-held line is accepted only within what is still open on the order line now (under the order lock); an excess
            // that arrived meanwhile would otherwise become an unflagged over-receipt. Decline it and receive the open quantity again instead.
            if (line.HoldReason == ReceiptLineStates.HoldPriceVariance)
            {
                var tol = await TolerancesAsync(ct);
                var allowed = PurchasingMath.WithinTolerance(PurchaseOrderService.OpenQty(pl), tol.OverReceiptPct);
                if (line.Quantity > allowed)
                    throw new CodedException(409, PurchasingErrors.HeldExceedsOpen,
                        $"Only {allowed:0.####} are still open on order line {pl.LineNo}; decline this held line and receive the open quantity again.",
                        new Dictionary<string, object?> { ["open"] = allowed, ["held"] = line.Quantity });
            }

            await AcceptAsync(po, pl, line, line.ExpiresOn, access.RequireOperationKey(), 1, ct, l => Decide(l, reason, now)); // review fix C5: the held line's expiry date
            await orders.RecalculateAsync(po, receipt.Number, ct);
        }

        await LineAuditAsync(PurchasingEvents.ReceiptAccepted, line, PurchasingEventKinds.HeldApproved, reason, ct);
        return await ViewAsync(receipt, ct);
    }

    public async Task<ReceiptView> DeclineHeldAsync(Guid lineId, ReasonBody body, CancellationToken ct)
    {
        var (line, receipt) = await HeldForDecisionAsync(lineId, false, ct); // CO-R6-7 item 2: a decline is not level-gated
        var reason = PurchasingText.Reason(body.Reason);
        line.State = ReceiptLineStates.Returned;
        Decide(line, reason, clock.UtcNow);
        await db.SaveChangesAsync(ct);
        await LineAuditAsync(PurchasingEvents.ReceiptReturned, line, PurchasingEventKinds.HeldDeclined, reason, ct);
        if (receipt.PurchaseOrderId is { } oid) await orders.RecalculateAsync(await LockOrderAsync(oid, ct), null, ct);
        return await ViewAsync(receipt, ct);
    }

    private async Task<(PoReceiptLine Line, PoReceipt Receipt)> HeldForDecisionAsync(Guid lineId, bool approving, CancellationToken ct)
    {
        var line = await db.Set<PoReceiptLine>().SingleOrDefaultAsync(l => l.Id == lineId, ct) ?? throw new NotFoundException("Receipt line");
        var receipt = await db.Set<PoReceipt>().SingleAsync(r => r.Id == line.PoReceiptId, ct);
        await access.EnsureAsync(Actions.Approve, receipt.SiteId, "Receipt line", "You cannot decide held receipt lines at this site.", ct);
        if (line.State != ReceiptLineStates.Held) throw new CodedException(409, PurchasingErrors.ReceiptLineNotHeld, "This receipt line is not held.");
        if (line.CreatedBy == access.ActorId)
            throw new CodedException(409, PurchasingErrors.ReceiverConflict, "You received these goods; another person must decide the held line.");
        // CSE-R5-27: the requisition's requester never decides goods held on it
        var requisitionId = receipt.RequisitionId ?? await db.Set<PurchaseOrder>().AsNoTracking().Where(o => o.Id == receipt.PurchaseOrderId).Select(o => (Guid?)o.RequisitionId)
            .FirstOrDefaultAsync(ct);
        if (requisitionId is { } rid && await db.Set<Requisition>().AsNoTracking().AnyAsync(r => r.Id == rid && r.RequesterUserId == access.ActorId, ct))
            throw new CodedException(409, PurchasingErrors.RequesterCannotDecide, "You raised the requisition of these goods; another person must decide the held line.");
        // Run 6 CO-R6-7 item 2 (CSE-R5-27 amount half, D24, RS11): approving a held line needs the approval level its value reaches in the
        // purchasing.approval rows (the requisition bands); checked in the decision's transaction, after the duty-separation conflicts. Run 7
        // CO-R7-9 (b): a PO receipt's level is decided in ApproveHeldAsync under the order lock; a direct purchase (one line, no order) here.
        if (approving && receipt.PurchaseOrderId is null) await EnsureHeldLevelAsync(line, receipt, ct);
        return (line, receipt);
    }

    private async Task EnsureHeldLevelAsync(PoReceiptLine line, PoReceipt receipt, CancellationToken ct)
    {
        if (await HeldLevelAsync(line, ct) == ApprovalLevels.Administer && !await access.HasForSiteAsync(Actions.Administer, receipt.SiteId, ct))
            throw new CodedException(403, DecisionReasons.NeedsAdminister, "This held value needs approval by a purchasing administrator.");
    }

    /// <summary>
    /// CO-R6-7 item 2: the value of the WHOLE held line (quantity x received price, else the ordered price; conservative: not only the
    /// excess or the variance) and the level it needs (<see cref="RequisitionService.HeldValueLevelAsync"/>). G4 R4_04: a line with neither
    /// price has an unknown value, which needs the administer level (never the approve floor). Run 7 CO-R7-9 (ruling RS): the amount tested
    /// is max(this line, the open held value of its PO line: every line of the same order line still Held, this one included; accepted and
    /// returned lines do not count), so several small held lines cannot slip under a band one large line meets; any held line of the group
    /// without a price makes the sum unknown (administer). The rows that apply are "any" and the goods' category (the requisition line's).
    /// The receipt view uses this same function, so the level shown is the level the decision applies.
    /// </summary>
    private async Task<string> HeldLevelAsync(PoReceiptLine line, CancellationToken ct)
    {
        if ((line.ReceivedUnitPriceUsd ?? line.OrderedUnitPriceUsd) is not { } price) return ApprovalLevels.Administer;
        var own = line.Quantity * price;
        var amount = own;
        Guid? categoryId;
        if (line.PurchaseOrderLineId is { } orderLineId)
        {
            var group = await db.Set<PoReceiptLine>().AsNoTracking()
                .Where(l => l.PurchaseOrderLineId == orderLineId && l.State == ReceiptLineStates.Held)
                .Select(l => new { l.Id, l.Quantity, Price = l.ReceivedUnitPriceUsd ?? l.OrderedUnitPriceUsd }).ToListAsync(ct);
            if (group.Any(g => g.Price is null)) return ApprovalLevels.Administer;
            var sum = group.Where(g => g.Id != line.Id).Sum(g => g.Quantity * g.Price!.Value) + own;
            amount = Math.Max(own, sum);
            categoryId = await (from pl in db.Set<PurchaseOrderLine>().AsNoTracking()
                                join rl in db.Set<RequisitionLine>().AsNoTracking() on pl.RequisitionLineId equals rl.Id
                                where pl.Id == orderLineId
                                select rl.CategoryId).FirstOrDefaultAsync(ct);
        }
        else
        {
            var requisitionId = await db.Set<PoReceipt>().AsNoTracking().Where(r => r.Id == line.PoReceiptId).Select(r => r.RequisitionId).FirstOrDefaultAsync(ct);
            categoryId = requisitionId is { } rid ? (await requisitions.LiveLinesAsync(rid, ct)).FirstOrDefault()?.CategoryId : null;
        }

        return await requisitions.HeldValueLevelAsync(amount, categoryId, ct);
    }

    private void Decide(PoReceiptLine line, string reason, DateTimeOffset now)
    {
        line.DecidedBy = access.ActorId;
        line.DecidedAt = now;
        line.DecisionReason = reason;
    }

    // ------------------------------------------------------------------ RL5 return to vendor

    public async Task<ReceiptView> ReturnAsync(Guid lineId, ReturnBody body, CancellationToken ct)
    {
        var key = access.RequireOperationKey();
        var original = await db.Set<PoReceiptLine>().SingleOrDefaultAsync(l => l.Id == lineId, ct) ?? throw new NotFoundException("Receipt line");
        var receipt = await db.Set<PoReceipt>().SingleAsync(r => r.Id == original.PoReceiptId, ct);
        await access.EnsureAsync(Actions.Receive, receipt.SiteId, "Receipt line", "You cannot return goods at this site.", ct);
        if (original.Kind != ReceiptLineStates.KindReceive || original.State != ReceiptLineStates.Accepted || original.LedgerTransactionId is not { } receivedTx
            || receipt.PurchaseOrderId is not { } orderId)
            throw new CodedException(409, PurchasingErrors.ReceiptLineNotAccepted, "Only goods accepted into stock on a purchase order can be returned to the vendor.");
        var po = await LockOrderAsync(orderId, ct);
        if (po.State is PurchaseOrderStates.Closed or PurchaseOrderStates.Cancelled)
            throw new CodedException(409, PurchasingErrors.PoClosed, $"Purchase order {po.Number} is {po.State}; returns are recorded while the order is open.");
        var reason = PurchasingText.Reason(body.Reason);
        var returned = await db.Set<PoReceiptLine>().Where(l => l.ReturnsReceiptLineId == original.Id).SumAsync(l => (decimal?)l.Quantity, ct) ?? 0m;
        if (body.Quantity <= 0 || decimal.Round(body.Quantity, 4) != body.Quantity) throw new ValidationException("quantity", "Enter a quantity greater than zero (at most 4 decimals).");
        if (body.Quantity > original.Quantity - returned)
            throw new CodedException(409, PurchasingErrors.ReturnExceedsAccepted, $"At most {original.Quantity - returned} can still be returned from this line.");
        var line = new PoReceiptLine
        {
            OrgId = receipt.OrgId, Id = Ids.New(), PoReceiptId = receipt.Id, LineNo = await db.Set<PoReceiptLine>().Where(l => l.PoReceiptId == receipt.Id).MaxAsync(l => l.LineNo, ct) + 1,
            PurchaseOrderLineId = original.PurchaseOrderLineId, PartId = original.PartId, Kind = ReceiptLineStates.KindReturn, Quantity = body.Quantity,
            ConversionFactor = original.ConversionFactor, BaseQuantity = BaseQty(body.Quantity, original.ConversionFactor, "quantity"),
            ReceivedUnitPriceUsd = original.ReceivedUnitPriceUsd, OrderedUnitPriceUsd = original.OrderedUnitPriceUsd, State = ReceiptLineStates.Returned,
            BinId = original.BinId, ReturnsReceiptLineId = original.Id, ReturnReason = reason,
        };
        // the compensating row at the receipt's cost (reverses_transaction_id = the receive row); 409 insufficient_stock when it is no longer on hand
        var posted = await stock.PostAsync(new StockPost(LedgerKinds.Adjust, original.PartId!.Value, original.BinId!.Value, -line.BaseQuantity, null, LedgerSources.PoReceiptLine,
            SourceId: line.Id, ReasonText: reason, ReversesTransactionId: receivedTx), key, 1, ct);
        line.LedgerTransactionId = posted.Id;
        db.Add(line);
        var pl = await db.Set<PurchaseOrderLine>().SingleAsync(l => l.Id == original.PurchaseOrderLineId, ct);
        pl.ReceivedQty = Math.Max(0m, pl.ReceivedQty - body.Quantity); // the returned quantity is open again (backorder) until short-closed
        await db.SaveChangesAsync(ct);
        await LineAuditAsync(PurchasingEvents.ReceiptReturned, line, PurchasingEventKinds.Rtv, reason, ct);
        await orders.RecalculateAsync(po, receipt.Number, ct);
        return await ViewAsync(receipt, ct);
    }

    // ------------------------------------------------------------------ RQ11 record a direct purchase (no stock; cost to the work order)

    public async Task<RequisitionView> RecordPurchaseAsync(Guid requisitionId, RecordPurchaseBody body, CancellationToken ct)
    {
        var key = access.RequireOperationKey();
        var r = await requisitions.VisibleAsync(requisitionId, ct);
        await access.EnsureAsync(Actions.Order, r.SiteId, "Requisition", "You cannot record purchases at this site.", ct);
        if (await ReplayAsync(key, null, r.Id, ct) is not null) return await requisitions.ViewAsync(r, ct); // a retried record of this requisition by this person
        if (r.Kind != RequisitionStates.KindDirect || r.State != RequisitionStates.Approved)
            throw new CodedException(409, PurchasingErrors.RequisitionNotInState, $"Requisition {r.Number} is not an approved direct purchase.");
        // K223: recording a direct purchase is not a stock receipt: the requester (or any holder of purchasing.order) may record it; no receiver_conflict here.
        // requester != approver stays (ck_requisition_approver at the approval).
        var order = await db.Set<WorkOrder>().AsNoTracking().SingleAsync(w => w.Id == r.WorkOrderId, ct);
        if (Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses.IsSealed(order.Status)) // nothing to hold: there is no receipt yet
            throw new CodedException(409, PurchasingErrors.UseAddendum, $"Work order {order.Number} is {order.Status}; record the late cost as a dated addendum instead.");
        var (vendorId, vendorName) = await DirectVendorAsync(r, body, ct);
        // CSE-R5-32: the work order part line keeps 3 decimals, so the recorded quantity has at most 3 (the cost is computed from the stored quantity)
        if (body.Quantity <= 0 || decimal.Round(body.Quantity, DirectQuantityScale) != body.Quantity)
            throw new ValidationException("quantity", "Enter a quantity greater than zero (at most 3 decimals).");
        if (!VendorService.PriceFits(body.UnitPriceUsd)) throw new ValidationException("unitPriceUsd", "Enter a price of 0 or more with at most 4 decimals.");
        var reqLine = (await requisitions.LiveLinesAsync(r.Id, ct)).First();
        await EnsureWithinDirectApprovalAsync(r, reqLine, body, ct); // K254
        if (vendorId is not null) await insurance.CheckAsync(vendorId, r.SiteId, body.InsuranceOverrideReason ?? r.InsuranceOverrideReason, ct); // K254: as on a purchase order
        var purchasedOn = body.PurchasedOn ?? await lookups.TodayAtSiteAsync(r.SiteId, ct);
        var note = PurchasingText.Optional($"Vendor: {vendorName}; purchased on {purchasedOn:yyyy-MM-dd}", 500, "vendorName", "The vendor name");
        var receipt = await NewReceiptAsync(ReceiptLineStates.ReceiptDirect, null, r.Id, r.SiteId, body.Reference, note, key, ct);
        var line = new PoReceiptLine
        {
            OrgId = r.OrgId, Id = Ids.New(), PoReceiptId = receipt.Id, LineNo = 1, PartId = reqLine.PartId, Kind = ReceiptLineStates.KindReceive, Quantity = body.Quantity,
            ConversionFactor = reqLine.ConversionFactor, BaseQuantity = BaseQty(body.Quantity, reqLine.ConversionFactor, "quantity"), ReceivedUnitPriceUsd = body.UnitPriceUsd,
            OrderedUnitPriceUsd = reqLine.EstimatedUnitPriceUsd, PriceVariancePct = PurchasingMath.VariancePct(body.UnitPriceUsd, reqLine.EstimatedUnitPriceUsd),
            State = ReceiptLineStates.Accepted,
        };
        line.WorkOrderPartLineId = await directCost.AddDirectCostAsync(order.Id, reqLine.Description, body.Quantity, reqLine.UnitText, body.UnitPriceUsd, reqLine.PartId, ct);
        db.Add(line);
        r.State = RequisitionStates.Ordered;
        r.OrderedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        if (line.State == ReceiptLineStates.Accepted && line.PartId is { } pid && vendorId is { } vid)
            await prices.AppendAsync(pid, vid, body.UnitPriceUsd, reqLine.PurchaseUnitId, purchasedOn, PriceSources.Receipt, line.Id, ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.RequisitionOrdered, PurchasingEntityTypes.Requisition, r.Id, new { state = RequisitionStates.Approved },
            new { kind = PurchasingEventKinds.DirectRecorded, state = r.State, receipt = receipt.Number, vendorId, quantity = body.Quantity, unitPriceUsd = body.UnitPriceUsd, purchasedOn },
            null, r.SiteId), ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.ReceiptCreated, PurchasingEntityTypes.Receipt, receipt.Id, null,
            new { number = receipt.Number, kind = receipt.Kind, requisitionId = r.Id, lines = 1 }, null, r.SiteId), ct);
        await LineAuditAsync(line.State == ReceiptLineStates.Held ? PurchasingEvents.ReceiptHeld : PurchasingEvents.ReceiptAccepted, line, null, null, ct);
        if (line.State == ReceiptLineStates.Held) await notices.ReceiptHeldAsync(receipt, null, 1, ct);
        return await requisitions.ViewAsync(r, ct);
    }

    private const int DirectConflictStatus = 409; // Gate 4: the status code is not a threshold (RuleGovernedLiteralTests)

    /// <summary>
    /// K254 (CSE-R5-05): a recorded direct purchase stays within what was approved: quantity at most the approved line quantity, unit price at
    /// most the approved estimate x (1 + purchasing.receiving price_variance_tolerance_pct); else 409 exceeds_requisition_approval, nothing stored.
    /// </summary>
    [RuleGoverned]
    private async Task EnsureWithinDirectApprovalAsync(Requisition r, RequisitionLine line, RecordPurchaseBody body, CancellationToken ct)
    {
        var tol = await TolerancesAsync(ct);
        if (body.Quantity > line.Quantity)
            throw new CodedException(DirectConflictStatus, PurchasingErrors.ExceedsApproval, $"Requisition {r.Number} approved {line.Quantity:0.####}; raise a new requisition for more.",
                new Dictionary<string, object?> { ["approvedQuantity"] = line.Quantity, ["quantity"] = body.Quantity });
        var estimate = line.EstimatedUnitPriceUsd ?? 0m;
        if (body.UnitPriceUsd > PurchasingMath.WithinTolerance(estimate, tol.PriceVariancePct))
            throw new CodedException(DirectConflictStatus, PurchasingErrors.ExceedsApproval,
                $"The unit price is above the approved estimate of {estimate:0.00##} USD; raise a new requisition for the difference.",
                new Dictionary<string, object?> { ["approvedUnitPriceUsd"] = estimate, ["unitPriceUsd"] = body.UnitPriceUsd });
    }

    /// <summary>
    /// CSE-R5-28: the receipt a retried request already made, matched on the key AND the same order (or requisition) AND the same receiver, after the
    /// visibility check; the same key with another order, requisition or person answers 422 operation_id_reused (never another receipt).
    /// </summary>
    private async Task<PoReceipt?> ReplayAsync(string key, Guid? orderId, Guid? requisitionId, CancellationToken ct)
    {
        var hit = await db.Set<PoReceipt>().FirstOrDefaultAsync(x => x.IdempotencyKey == key, ct);
        if (hit is null) return null;
        if (hit.PurchaseOrderId != orderId || (orderId is null && hit.RequisitionId != requisitionId) || hit.ReceivedBy != access.ActorId)
            throw new CodedException(422, PurchasingErrors.OperationIdReused, "This client operation id was already used for another receipt; send the request with a new one.");
        return hit;
    }

    private async Task<(Guid? VendorId, string Name)> DirectVendorAsync(Requisition r, RecordPurchaseBody body, CancellationToken ct)
    {
        // K254: the vendor of an approved requisition is the vendor of the purchase (409 vendor_mismatch for another one or a free-text name)
        if (r.VendorId is { } approved)
        {
            var named = await db.Set<Vendor>().AsNoTracking().Where(x => x.Id == approved).Select(x => x.Name).FirstAsync(ct);
            if ((body.VendorId is { } given && given != approved)
                || (body.VendorId is null && body.VendorName is { } text && !string.Equals(text.Trim(), named, StringComparison.OrdinalIgnoreCase)))
                throw new CodedException(409, PurchasingErrors.VendorMismatch, $"This purchase was approved from {named}; record it from that vendor or raise a new requisition.");
        }

        var id = body.VendorId ?? r.VendorId;
        if (id is { } vid)
        {
            var v = await db.Set<Vendor>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == vid, ct) ?? throw new ValidationException("vendorId", "Choose a vendor from the list.");
            if (v.Status != VendorStates.Active) throw new CodedException(409, PurchasingErrors.VendorInactive, $"Vendor {v.Name} is inactive.");
            return (v.Id, v.Name);
        }

        return (null, PurchasingText.Required(body.VendorName, 2, 120, "vendorName", "The vendor name"));
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The order row FOR UPDATE for the whole receipt (D29): two receipts of one order serialize.</summary>
    private Task<PurchaseOrder> LockOrderAsync(Guid orderId, CancellationToken ct) => LockOrderAsync(db, access, orderId, ct);

    /// <summary>
    /// The order row FOR UPDATE, then the visibility check (404 outside the caller's sites). Run 16 R2 (F1808): shared with the vendor invoice
    /// service (record, attach and void serialize with receipts, cancel and close on the same order row); not copied.
    /// </summary>
    internal static async Task<PurchaseOrder> LockOrderAsync(AppDbContext db, PurchasingAccess access, Guid orderId, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var po = await db.Set<PurchaseOrder>().FromSqlInterpolated($"SELECT * FROM app.purchase_order WHERE org_id = {org} AND id = {orderId} FOR UPDATE").SingleOrDefaultAsync(ct)
                 ?? throw new NotFoundException("Purchase order");
        await access.EnsureVisibleAsync(po.SiteId, "Purchase order", ct);
        return po;
    }

    /// <summary>Duty separation (spec 5.6): the receiver is neither the requester nor the approver of the requisition.</summary>
    private void EnsureNotRequesterOrApprover(Requisition r)
    {
        if (access.IsSystem) return;
        if (r.RequesterUserId == access.ActorId || r.ApprovedBy == access.ActorId)
            throw new CodedException(409, PurchasingErrors.ReceiverConflict, "You raised or approved this requisition; another person must receive the goods.");
    }

    private async Task<Tolerances> TolerancesAsync(CancellationToken ct) => new(
        await rules.NumberAsync(PurchasingRules.ReceivingSet, PurchasingRules.OverReceiptTolerancePct, ct),
        await rules.NumberAsync(PurchasingRules.ReceivingSet, PurchasingRules.PriceVarianceTolerancePct, ct));

    private async Task<StockLocation> BinAsync(Guid? binId, Guid storeroomId, string field, CancellationToken ct)
    {
        var bin = binId is { } id ? await db.Set<StockLocation>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == id && l.Kind == Run5InventoryValues.LocationBin, ct) : null;
        if (bin is null || bin.ParentId != storeroomId) throw new ValidationException(field, "Choose a bin in the ship-to storeroom of the order.");
        if (bin.Status != Run5InventoryValues.LocationActive) throw new CodedException(409, PurchasingErrors.BinClosed, $"Bin {bin.Code} is closed; choose another bin.");
        return bin;
    }

    private async Task<PoReceipt> NewReceiptAsync(string kind, Guid? orderId, Guid? requisitionId, Guid siteId, string? packingSlip, string? note, string key, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var receipt = new PoReceipt
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), Number = await numbering.NextAsync(InventoryNumbering.Receipt, null, ct), Kind = kind,
            PurchaseOrderId = orderId, RequisitionId = requisitionId, SiteId = siteId, ReceivedBy = access.ActorId, ReceivedAt = now,
            PackingSlipRef = PurchasingText.Optional(packingSlip, 60, "packingSlipRef", "The packing slip reference"), Note = PurchasingText.Optional(note, 500, "note", "The note"),
            IdempotencyKey = key.Length > 220 ? key[..220] : key, CreatedAt = now, CreatedBy = access.ActorId,
        };
        db.Add(receipt);
        await db.SaveChangesAsync(ct);
        return receipt;
    }

    private PoReceiptLine NewLine(PoReceipt receipt, PurchaseOrderLine pl, int lineNo, decimal qty, decimal price, decimal? variance, Guid binId) => new()
    {
        OrgId = receipt.OrgId, Id = Ids.New(), PoReceiptId = receipt.Id, LineNo = lineNo, PurchaseOrderLineId = pl.Id, PartId = pl.PartId, Kind = ReceiptLineStates.KindReceive,
        Quantity = qty, ConversionFactor = pl.ConversionFactor, BaseQuantity = BaseQty(qty, pl.ConversionFactor, "quantity"), ReceivedUnitPriceUsd = price,
        OrderedUnitPriceUsd = pl.UnitPriceUsd, PriceVariancePct = variance, BinId = binId, State = ReceiptLineStates.Held,
    };

    private void Hold(PoReceiptLine line, string reason, bool overReceipt)
    {
        line.State = ReceiptLineStates.Held;
        line.HoldReason = reason;
        line.OverReceipt = overReceipt;
        if (db.Entry(line).State == EntityState.Detached) db.Add(line);
    }

    /// <summary>base quantity = quantity x the frozen factor, exactly (spec 2.5); 422 when it needs more than 4 decimals.</summary>
    private static decimal BaseQty(decimal qty, decimal factor, string field)
    {
        var b = qty * factor;
        if (decimal.Round(b, 4) != b) throw new ValidationException(field, "This quantity does not convert exactly into the part's base unit.");
        return b;
    }

    private Task<AuditRef> LineAuditAsync(string ev, PoReceiptLine line, string? kind, string? reason, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(ev, PurchasingEntityTypes.ReceiptLine, line.Id, null,
            new
            {
                kind, receiptId = line.PoReceiptId, lineNo = line.LineNo, orderLineId = line.PurchaseOrderLineId, partId = line.PartId, quantity = line.Quantity,
                baseQuantity = line.BaseQuantity, unitPrice = line.ReceivedUnitPriceUsd, variancePct = line.PriceVariancePct, holdReason = line.HoldReason, state = line.State,
                ledgerTransactionId = line.LedgerTransactionId, workOrderPartLineId = line.WorkOrderPartLineId, returnsReceiptLineId = line.ReturnsReceiptLineId,
            }, reason), ct);

    private async Task<ReceiptView> ViewAsync(PoReceipt r, CancellationToken ct)
    {
        var lines = await db.Set<PoReceiptLine>().AsNoTracking().Where(l => l.PoReceiptId == r.Id).OrderBy(l => l.LineNo).ToListAsync(ct);
        var po = r.PurchaseOrderId is { } oid ? await db.Set<PurchaseOrder>().AsNoTracking().SingleOrDefaultAsync(o => o.Id == oid, ct) : null;
        var vendorName = po is null ? null : await db.Set<Vendor>().AsNoTracking().Where(v => v.Id == po.VendorId).Select(v => v.Name).SingleOrDefaultAsync(ct);
        var partIds = lines.Where(l => l.PartId != null).Select(l => l.PartId!.Value).Distinct().ToList();
        var parts = await db.Set<Part>().AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var binIds = lines.Where(l => l.BinId != null).Select(l => l.BinId!.Value).Distinct().ToList();
        var bins = await db.Set<StockLocation>().AsNoTracking().Where(b => binIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Code, ct);
        var names = await lookups.UserNamesAsync(lines.Select(l => l.DecidedBy).Append(r.ReceivedBy), ct);
        var canApprove = await access.HasForSiteAsync(Actions.Approve, r.SiteId, ct);
        var seesPrices = await access.SeesOrderPricesAsync(r.SiteId, ct); // K250
        var requisitionId = r.RequisitionId ?? po?.RequisitionId;
        var requester = requisitionId is { } rqid
            ? await db.Set<Requisition>().AsNoTracking().Where(x => x.Id == rqid).Select(x => (Guid?)x.RequesterUserId).FirstOrDefaultAsync(ct)
            : null;
        // CO-R6-7 item 2: the level each held line's value needs, computed by the same rule as the approve call
        var levels = new Dictionary<Guid, string>();
        foreach (var held in lines.Where(l => l.State == ReceiptLineStates.Held)) levels[held.Id] = await HeldLevelAsync(held, ct);
        var canAdminister = levels.ContainsValue(ApprovalLevels.Administer) && await access.HasForSiteAsync(Actions.Administer, r.SiteId, ct);
        var views = lines.Select(l =>
        {
            var returned = lines.Where(x => x.ReturnsReceiptLineId == l.Id).Sum(x => x.Quantity);
            var level = seesPrices || canApprove ? levels.GetValueOrDefault(l.Id) : null; // CSE-R6-14: the band bounds the value; only for price viewers or approvers
            var decision = l.State != ReceiptLineStates.Held ? new ReceiptLineDecision(false, DecisionReasons.NotHeld)
                : l.CreatedBy == access.ActorId ? new ReceiptLineDecision(false, DecisionReasons.ReceiverCannotDecide, level)
                : requester == access.ActorId ? new ReceiptLineDecision(false, DecisionReasons.RequesterCannotDecide, level) // CSE-R5-27
                : !canApprove ? new ReceiptLineDecision(false, DecisionReasons.MissingApprovePermission, level)
                : level == ApprovalLevels.Administer && !canAdminister ? new ReceiptLineDecision(false, DecisionReasons.NeedsAdminister, level) // CO-R6-7 item 2
                : new ReceiptLineDecision(true, null, level);
            var part = l.PartId is { } pid ? parts.GetValueOrDefault(pid) : null;
            return new ReceiptLineView(l.Id, l.LineNo, l.PurchaseOrderLineId, l.PartId, part?.PartNumber, part?.Description, l.Kind, l.Quantity, l.ConversionFactor, l.BaseQuantity,
                seesPrices ? l.ReceivedUnitPriceUsd : null, seesPrices ? l.OrderedUnitPriceUsd : null, l.PriceVariancePct, l.OverReceipt, l.State, l.HoldReason, l.BinId,
                l.BinId is { } b ? bins.GetValueOrDefault(b) : null,
                l.LedgerTransactionId, l.ReturnsReceiptLineId, l.DecidedBy is { } d ? names.GetValueOrDefault(d) : null, l.DecidedAt, l.DecisionReason, l.ReturnReason,
                l.Kind == ReceiptLineStates.KindReceive && l.State == ReceiptLineStates.Accepted && l.LedgerTransactionId != null ? l.Quantity - returned : 0m, decision);
        }).ToList();
        return new ReceiptView(r.Id, r.Number, r.Kind, r.PurchaseOrderId, po?.Number, po?.State, r.RequisitionId, vendorName, r.SiteId, r.ReceivedBy, names.GetValueOrDefault(r.ReceivedBy),
            r.ReceivedAt, r.PackingSlipRef, r.Note, views);
    }
}
