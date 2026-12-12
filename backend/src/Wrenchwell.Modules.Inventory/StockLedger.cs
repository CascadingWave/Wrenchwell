using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// The append-only stock ledger (INV-10, INV-11, INV-12; Addendum D5, D6, D11, D29; Functional Spec Inventory v1 section 7).
/// Every quantity change is ONE new app.stock_transaction row; app.stock_balance is maintained by the database trigger from that
/// insert in the same transaction, so on hand is always the sum of the ledger. A correction is a new linked compensating row.
/// Lock order (spec 7.7): (1) the transaction advisory lock of (org, part, storeroom), which serializes two issues of the last unit
/// even when the balance row does not exist yet; (2) the balance row read; (3) the part cost row FOR UPDATE. The negative
/// check runs under those locks; the trigger refuses a negative result without negative_override as a backstop.
/// Permission to post a kind is checked by the caller (route or owning service); this class checks site visibility, part and
/// location state, units, the negative-stock rule (RS1) and writes the audit events in the caller's unit of work.
/// </summary>
public sealed class StockLedger(AppDbContext db, InventoryAccess access, IAuditWriter audit, RuleLookup rules, IClock clock) : IStockService
{
    /// <summary>
    /// OR47: a transfer received short under FIFO: the lost units leave the layers (oldest first) under the part cost row lock. A part not yet opened
    /// under the FIFO cut-over needs nothing: its opening is computed later from on hand + in transit, which no longer count the loss.
    /// </summary>
    public async Task ConsumeTransitLossAsync(Guid partId, decimal quantity, Guid transferOutTransactionId, CancellationToken ct)
    {
        if (quantity <= 0) return;
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var cutover = await FifoCosting.LatestCutoverAsync(db, ct);
        if (cutover?.Method != CostingMethods.Fifo) return;
        var cost = await db.Set<PartCost>().FromSqlInterpolated($"SELECT * FROM app.part_cost WHERE org_id = {org} AND part_id = {partId} FOR UPDATE").FirstOrDefaultAsync(ct);
        if (cost is null || cost.FifoCutoverId != cutover.Id) return;
        await new FifoCosting(db, org, access.ActorId).ConsumeTransitLossAsync(cost, cutover, quantity, transferOutTransactionId, ct);
    }

    // Run 6 CO-R6-1: average before a costed work order part line return, per (operation, line), for the paired scrap of a scrap-mode return
    private readonly Dictionary<(string Operation, Guid Line), decimal?> averageBeforeReturn = [];

    // Run 16 R1 (INV-14a, spec 4.6): the FIFO layer a costed work order part line return created, per (operation, line), for the paired scrap leg
    private readonly Dictionary<(string Operation, Guid Line), PartCostLayer> returnLayer = [];

    // Run 17 R2 (FX17-11, OR64): how much of that return covered the uncovered quantity, per (operation, line), for the same scrap leg
    private readonly Dictionary<(string Operation, Guid Line), decimal> returnCovered = [];

    public async Task<StockPostResult> PostAsync(StockPost post, string operationKey, int seq = 1, CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (string.IsNullOrWhiteSpace(operationKey))
            throw new CodedException(400, InventoryErrors.OperationIdRequired, "This change needs a client operation id so that a retry never posts it twice.");

        var part = await db.Set<Part>().SingleOrDefaultAsync(p => p.Id == post.PartId, ct) ?? throw new NotFoundException("Part");
        var bin = await db.Set<StockLocation>().SingleOrDefaultAsync(l => l.Id == post.BinId && l.Kind == LocationStates.Bin, ct) ?? throw new NotFoundException("Bin");
        await access.EnsureVisibleAsync(bin.SiteId, "Bin", ct);
        var storeroom = await db.Set<StockLocation>().SingleAsync(l => l.Id == bin.ParentId, ct);

        var isReversal = post.ReversesTransactionId is not null;
        if (part.Status == PartStates.Retired && !isReversal)
            throw new CodedException(409, InventoryErrors.PartRetired, $"Part {part.PartNumber} is retired; stock cannot be moved.");
        if ((bin.Status != LocationStates.Active || storeroom.Status != LocationStates.Active) && !isReversal)
            throw new CodedException(409, InventoryErrors.LocationClosed, $"Bin {storeroom.Code} / {bin.Code} is closed.");

        var qtyBase = await BaseQuantityAsync(part, post, ct);
        var reason = post.ReasonText?.Trim();
        if (reason is { Length: > 0 and < 3 } || reason is { Length: > 500 })
            throw new ValidationException("reasonText", "The reason is 3 to 500 characters.");

        // (1) serialize every movement of this part in this storeroom (spec 7.7)
        var lockKey = $"inventory:{org}:{part.Id}:{storeroom.Id}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        // (2) the balance row (absent = 0). Read without FOR UPDATE: ww_app holds SELECT only on the projection; the advisory lock above
        // serializes every writer of this part in this storeroom and the trigger's upsert row lock plus WW010 are the backstop.
        var onHand = await db.Set<StockBalance>().Where(b => b.PartId == part.Id && b.BinId == bin.Id).Select(b => (decimal?)b.OnHand).SingleOrDefaultAsync(ct) ?? 0m;
        // Gate 4 CSE-R5-02 / -06 (K258): a reversal undoes at most what is still un-reversed of its row, checked HERE under the advisory lock,
        // so two concurrent reversals (or a transfer cancel after another reversal) can never both post
        if (post.ReversesTransactionId is { } reverses)
        {
            var original = await db.Set<StockTransaction>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == reverses, ct) ?? throw new NotFoundException("Stock transaction");
            var reversedSoFar = await db.Set<StockTransaction>().Where(t => t.ReversesTransactionId == reverses).SumAsync(t => (decimal?)t.QuantityBase, ct) ?? 0m;
            var remaining = original.QuantityBase + reversedSoFar;
            if (remaining == 0 || Math.Sign(qtyBase) == Math.Sign(remaining) || Math.Abs(qtyBase) > Math.Abs(remaining))
                throw new CodedException(409, InventoryErrors.AlreadyReversed, "This movement has already been reversed.",
                    new Dictionary<string, object?> { ["remaining"] = remaining });
        }

        var after = onHand + qtyBase;
        var negativeOverride = false;
        // R2 (spec 7.4, D10): an issue or a transfer out may use stock held for OTHER lines of the storeroom only down to their reservations
        // Gate 4 review R7: the guard runs on override posts too (an override takes stock below zero, never other orders' reservations) and
        // counts the ACTIVE bins of the storeroom only (the AvailableAsync rule: a closed bin's stock is not available)
        if (post.Kind is LedgerKinds.Issue or LedgerKinds.TransferOut)
        {
            var roomOnHand = await (from b in db.Set<StockBalance>().Where(b => b.PartId == part.Id)
                                    join l in db.Set<StockLocation>() on b.BinId equals l.Id
                                    where l.ParentId == storeroom.Id && l.Status == LocationStates.Active
                                    select (decimal?)b.OnHand).SumAsync(ct) ?? 0m;
            var heldForOthers = await db.Set<StockReservation>()
                .Where(r => r.PartId == part.Id && r.StoreroomId == storeroom.Id && (r.State == ReservationStates.Active || r.State == ReservationStates.FlaggedAged)
                            && (post.ReservationLineId == null || r.WorkOrderPartLineId != post.ReservationLineId))
                .Select(r => new { r.WorkOrderPartLineId, Held = r.Quantity - r.FulfilledQuantity }).ToListAsync(ct);
            var held = heldForOthers.Sum(r => r.Held);
            if (held > 0 && roomOnHand + qtyBase < held)
                throw new CodedException(409, InventoryErrors.ReservedForOtherOrders,
                    $"The rest of the stock of {part.PartNumber} in {storeroom.Code} is reserved for other work orders.",
                    new Dictionary<string, object?> { ["otherOrders"] = heldForOthers.Select(r => r.WorkOrderPartLineId).Distinct().Count(), ["available"] = Math.Max(0m, roomOnHand - held) });
        }

        // Gate 4 CSE-R5-07 (K259): only a movement that LOWERS stock is refused below zero; a receipt into a negative bin raises it and is allowed
        if (after < 0 && qtyBase < 0)
        {
            if (post.OverrideReason is null) // no override asked for: the plain refusal with the bin quantity
            {
                var others = await (from b in db.Set<StockBalance>()
                                    join l in db.Set<StockLocation>() on b.BinId equals l.Id
                                    join s in db.Set<StockLocation>() on l.ParentId equals s.Id
                                    where b.PartId == part.Id && b.BinId != bin.Id && b.OnHand > 0 && l.Status == LocationStates.Active
                                    select new { b.BinId, l.SiteId, BinCode = l.Code, StoreroomCode = s.Code, b.OnHand }).ToListAsync(ct);
                var visible = await access.SitesAsync(Areas.Inventory, Actions.View, ct);
                throw new CodedException(409, InventoryErrors.InsufficientStock,
                    $"Not enough stock of {part.PartNumber} in bin {storeroom.Code} / {bin.Code}: {onHand.ToString(System.Globalization.CultureInfo.InvariantCulture)} on hand.",
                    new Dictionary<string, object?>
                    {
                        ["binOnHand"] = onHand,
                        ["otherBins"] = others.Where(o => visible is null || visible.Contains(o.SiteId))
                            .Select(o => new { binId = o.BinId, binCode = o.BinCode, storeroomCode = o.StoreroomCode, onHand = o.OnHand }).ToList(),
                    });
            }

            if (!await rules.BoolAsync(InventoryRules.StockSet, InventoryRules.AllowNegativeStock, ct))
                throw new CodedException(409, InventoryErrors.NegativeStockNotAllowed,
                    "Negative stock is not allowed in this organization; the override is off. Receive or transfer the stock first.");
            if (!await access.HasForSiteAsync(Areas.Inventory, Actions.Override, bin.SiteId, ct))
                throw new CodedException(409, InventoryErrors.OverrideNotPermitted, "Only a person with the stock override permission at this site can take stock below zero.");
            if (post.OverrideReason.Trim().Length is < 3 or > 500)
                throw new CodedException(422, InventoryErrors.ReasonRequired, "Give the reason for taking stock below zero (3 to 500 characters).");
            negativeOverride = true;
        }

        // (3) cost (D6): org-wide moving average per base unit, under the part cost row lock
        // Gate 4 CSE-R5-23: the first posting of a part creates its cost row with ON CONFLICT DO NOTHING, so two first postings never race on
        // uq_part_cost_part (23505); the row is then read FOR UPDATE
        if (!await db.Set<PartCost>().AnyAsync(c => c.PartId == part.Id, ct))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO app.part_cost (org_id, id, part_id, created_by, updated_by) VALUES ({org}, {Ids.New()}, {part.Id}, {access.ActorId}, {access.ActorId})
                ON CONFLICT (org_id, part_id) DO NOTHING
                """, ct);
        var cost = await db.Set<PartCost>().FromSqlInterpolated($"SELECT * FROM app.part_cost WHERE org_id = {org} AND part_id = {part.Id} FOR UPDATE").FirstAsync(ct);

        // Run 16 R1 (INV-14; RE1, RE4): the method in force is the latest cut-over of the organization, read fresh inside the part_cost lock for
        // every post (spec 9.5). Under the average method (no cut-over, or the latest is average) nothing below changes: FIFO is a no-op.
        var cutover = await FifoCosting.LatestCutoverAsync(db, ct);
        var fifo = cutover?.Method == CostingMethods.Fifo ? new FifoCosting(db, org, access.ActorId) : null;
        if (fifo is not null) await fifo.OpenIfNeededAsync(cost, cutover!, ct); // spec 4.2 rule 2: before this post moves the average

        decimal? unitCost;
        if (post.Kind == LedgerKinds.Receive || (post.Kind == LedgerKinds.Opening && post.UnitCostUsd is not null))
        {
            var price = post.UnitCostUsd ?? cost.AverageUnitCostUsd;
            if (price is { } p)
            {
                if (p < 0) throw new ValidationException("unitCostUsd", "A unit cost cannot be negative.");
                var totalBefore = await db.Set<StockBalance>().Where(b => b.PartId == part.Id).SumAsync(b => (decimal?)b.OnHand, ct) ?? 0m;
                cost.AverageUnitCostUsd = StockMath.MovingAverage(totalBefore, cost.AverageUnitCostUsd, qtyBase, p);
                if (post.UnitCostUsd is not null) cost.LastReceiptUnitCostUsd = StockMath.RoundHalfAway(p, StockMath.UnitCostScale);
                cost.UpdatedAt = clock.UtcNow;
            }

            unitCost = price is null ? null : StockMath.RoundHalfAway(price.Value, StockMath.UnitCostScale);
        }
        else if (post.Kind == LedgerKinds.Return && post.UnitCostUsd is { } returnCost)
        {
            // review fix C6: a return given its cost (the line's weighted average issued cost) re-enters stock at that cost, so the
            // moving average moves exactly as for a receipt at that price
            if (returnCost < 0) throw new ValidationException("unitCostUsd", "A unit cost cannot be negative.");
            // Run 6 CO-R6-1 (K272): the average before this costed return is kept for this unit of work, so a scrap of the same work order
            // part line in the same operation (a scrap-mode return) restores it exactly: the unit never rejoins usable stock
            if (post.SourceType == LedgerSources.WorkOrderPartLine && post.SourceId is { } returnedLine)
                averageBeforeReturn[(operationKey, returnedLine)] = cost.AverageUnitCostUsd;
            var totalBefore = await db.Set<StockBalance>().Where(b => b.PartId == part.Id).SumAsync(b => (decimal?)b.OnHand, ct) ?? 0m;
            cost.AverageUnitCostUsd = StockMath.MovingAverage(totalBefore, cost.AverageUnitCostUsd, qtyBase, returnCost);
            cost.UpdatedAt = clock.UtcNow;
            unitCost = StockMath.RoundHalfAway(returnCost, StockMath.UnitCostScale);
        }
        else if (post.Kind == LedgerKinds.Scrap && post.SourceType == LedgerSources.WorkOrderPartLine && post.UnitCostUsd is { } scrapCost)
        {
            // Run 6 CO-R6-1 (K272, ruling 5.1): the scrap leg of a scrap-mode return is booked at the cost the unit came back at (the line's
            // issued cost), so the work order credit and the scrap cost agree; the organization-wide average is left as it was before the
            // paired return (exact restore). A manual scrap never reaches this branch: StockService passes a cost only for receipts.
            if (scrapCost < 0) throw new ValidationException("unitCostUsd", "A unit cost cannot be negative.");
            // Run 7 CO-R7-17 (R4-7): an orphan scrap leg (no paired costed return in this operation) is refused rather than booked at the
            // current average with the restore silently skipped
            if (post.SourceId is not { } scrappedLine || !averageBeforeReturn.Remove((operationKey, scrappedLine), out var restored))
            {
                throw new CodedException(409, InventoryErrors.ScrapRestoreMissing, "The scrap leg has no paired return in this operation.");
            }

            cost.AverageUnitCostUsd = restored;
            cost.UpdatedAt = clock.UtcNow;

            unitCost = StockMath.RoundHalfAway(scrapCost, StockMath.UnitCostScale);
        }
        else if (post.Kind == LedgerKinds.Return && post.ReturnOfTransactionId is { } of)
        {
            unitCost = await db.Set<StockTransaction>().Where(t => t.Id == of).Select(t => t.UnitCostUsd).SingleOrDefaultAsync(ct) ?? cost.AverageUnitCostUsd;
        }
        else if (isReversal)
        {
            unitCost = await db.Set<StockTransaction>().Where(t => t.Id == post.ReversesTransactionId).Select(t => t.UnitCostUsd).SingleOrDefaultAsync(ct);
        }
        else
        {
            unitCost = cost.AverageUnitCostUsd;
        }

        if (fifo is not null)
        {
            var reversed = isReversal ? await db.Set<StockTransaction>().AsNoTracking().FirstAsync(t => t.Id == post.ReversesTransactionId, ct) : null;
            PartCostLayer? paired = null;
            var pairedCovered = 0m;
            if (post.Kind == LedgerKinds.Scrap && post.SourceType == LedgerSources.WorkOrderPartLine && post.UnitCostUsd is not null && post.SourceId is { } scrapLine)
            {
                returnLayer.Remove((operationKey, scrapLine), out paired);
                returnCovered.Remove((operationKey, scrapLine), out pairedCovered);
            }

            unitCost = await fifo.PlanAsync(cost, cutover!, post, qtyBase, unitCost, reversed, paired, ct, pairedCovered);
        }

        var now = clock.UtcNow;
        var row = new StockTransaction
        {
            OrgId = org, Id = Ids.New(), Kind = post.Kind, PartId = part.Id, BinId = bin.Id, SiteId = bin.SiteId, QuantityBase = qtyBase,
            EnteredQuantity = Math.Abs(post.Quantity), EnteredUnitId = post.UnitId ?? part.BaseUnitId, UnitCostUsd = unitCost,
            ReasonCodeId = post.ReasonCodeId, ReasonText = string.IsNullOrWhiteSpace(reason) ? null : reason,
            SourceType = post.SourceType, SourceId = post.SourceId, WorkOrderId = post.WorkOrderId, AssetId = post.AssetId,
            ReversesTransactionId = post.ReversesTransactionId, ReturnOfTransactionId = post.ReturnOfTransactionId,
            NegativeOverride = negativeOverride, ExpiresOn = post.ExpiresOn, ImportBatchId = post.ImportBatchId,
            // Run 6 CO-R6-7 item 1 (CSE-R5-25, M073): the override reason lives with the ledger row (ReasonText stays the movement reason)
            OverrideReason = negativeOverride ? post.OverrideReason!.Trim() : null,
            IdempotencyKey = $"{operationKey}:{seq}", RecordedAt = now, ActorUserId = access.ActorId, ActorKind = post.ActorKind,
            CreatedAt = now, CreatedBy = access.ActorId, PackTransactionTypeId = post.PackTransactionTypeId,
            CostingMethod = fifo is null ? CostingMethods.Average : CostingMethods.Fifo, // Run 16 R1 (spec 3.5)
        };
        db.Add(row);
        part.FirstTransactionAt ??= now;
        await db.SaveChangesAsync(ct);
        if (fifo is not null)
        {
            // phase 2: the new layer and the consumption rows reference the saved row (same transaction; a replayed post rolls them back with it)
            fifo.Write(row);
            if (post.Kind == LedgerKinds.Return && post.SourceType == LedgerSources.WorkOrderPartLine && post.UnitCostUsd is not null && post.SourceId is { } returnedLine2 && fifo.NewLayer is { } nl)
            {
                returnLayer[(operationKey, returnedLine2)] = nl;
                returnCovered[(operationKey, returnedLine2)] = fifo.NewLayerCovered;
            }
            await db.SaveChangesAsync(ct);
        }

        var payload = new
        {
            kind = row.Kind, partId = part.Id, partNumber = part.PartNumber, binId = bin.Id, storeroom = storeroom.Code, bin = bin.Code,
            quantityBase = qtyBase, enteredQuantity = row.EnteredQuantity, enteredUnitId = row.EnteredUnitId, balanceAfter = after,
            source = row.SourceType, sourceId = row.SourceId, workOrderId = row.WorkOrderId, reasonCodeId = row.ReasonCodeId,
            reversesTransactionId = row.ReversesTransactionId, actorKind = row.ActorKind, packTransactionTypeId = row.PackTransactionTypeId, assetId = row.AssetId,
            // Run 16 R1 (spec 6): payload gains the method, the layers consumed and whether this post opened the part's layers after a cut-over
            costingMethod = row.CostingMethod, layersConsumed = fifo?.LayersConsumed ?? 0, costLayerOpened = fifo?.Opened ?? false,
        };
        // a transfer row is audited once per transfer by TransferService (inventory.transfer.shipped / received) with every line in the payload
        if (row.Kind is not (LedgerKinds.TransferOut or LedgerKinds.TransferIn) || row.ReversesTransactionId is not null)
            await audit.WriteAsync(new AuditEntry(EventOf(row), InventoryEntityTypes.Transaction, row.Id, null, payload, row.ReasonText, bin.SiteId), ct);
        if (negativeOverride)
            await audit.WriteAsync(new AuditEntry(InventoryEvents.StockOverride, InventoryEntityTypes.Transaction, row.Id, new { balanceBefore = onHand },
                new { balanceAfter = after, partNumber = part.PartNumber, bin = bin.Code }, post.OverrideReason!.Trim(), bin.SiteId), ct);

        // Run 17 R2 (FX17-12, OR53, RS cost visibility): a FIFO-costed post's unit cost only for an all-sites work_orders.view_costs holder
        var seeCosts = await access.CanSeeCostsAsync(ct) && (row.CostingMethod != CostingMethods.Fifo || await access.CanSeeCostsEverywhereAsync(ct));
        return new StockPostResult(row.Id, row.Kind, part.Id, bin.Id, qtyBase, after, negativeOverride, seeCosts ? unitCost : null);
    }

    private static string EventOf(StockTransaction t) => t switch
    {
        { ReversesTransactionId: not null } => InventoryEvents.StockReversed,
        { PackTransactionTypeId: not null } => InventoryEvents.PackPosted, // Run 9 R2 (PEN-18)
        { Kind: LedgerKinds.Receive } => InventoryEvents.StockReceived,
        { Kind: LedgerKinds.Issue } => InventoryEvents.StockIssued,
        { Kind: LedgerKinds.Return } => InventoryEvents.StockReturned,
        { Kind: LedgerKinds.Scrap } => InventoryEvents.StockScrapped,
        { Kind: LedgerKinds.Opening } => InventoryEvents.StockOpened,
        { Kind: LedgerKinds.TransferOut } => InventoryEvents.TransferShipped,
        { Kind: LedgerKinds.TransferIn } => InventoryEvents.TransferReceived,
        _ => InventoryEvents.StockAdjusted,
    };

    /// <summary>The signed base quantity of a posting: exact conversion (spec 4.3), sign by kind, scale of the base unit.</summary>
    private async Task<decimal> BaseQuantityAsync(Part part, StockPost post, CancellationToken ct)
    {
        if (post.Quantity == 0 || (post.Kind != LedgerKinds.Adjust && post.Quantity < 0))
            throw new CodedException(422, InventoryErrors.QuantityNotPositive, "Enter a quantity greater than zero.");
        var baseUnit = await db.Set<UnitOfMeasure>().SingleAsync(u => u.Id == part.BaseUnitId, ct);
        var magnitude = Math.Abs(post.Quantity);
        decimal qty;
        if (post.UnitId is null || post.UnitId == part.BaseUnitId)
        {
            if (!StockMath.FitsScale(magnitude, baseUnit.Scale))
                throw new CodedException(422, InventoryErrors.ScaleExceeded, $"The unit {baseUnit.Code} takes at most {baseUnit.Scale} decimals.");
            qty = magnitude;
        }
        else
        {
            var conv = await db.Set<PartUomConversion>().SingleOrDefaultAsync(c => c.PartId == part.Id && c.UnitId == post.UnitId && c.RetiredAt == null, ct)
                       ?? throw new CodedException(422, InventoryErrors.UnitNotAllowedForPart, "This unit has no conversion for the part.");
            var entered = await db.Set<UnitOfMeasure>().SingleAsync(u => u.Id == conv.UnitId, ct);
            if (!StockMath.FitsScale(magnitude, entered.Scale))
                throw new CodedException(422, InventoryErrors.ScaleExceeded, $"The unit {entered.Code} takes at most {entered.Scale} decimals.");
            var inexact = await rules.BoolAsync(InventoryRules.StockSet, InventoryRules.AllowInexactConversion, ct);
            qty = StockMath.ToBase(magnitude, conv.FactorToBase, baseUnit.Scale, inexact);
        }

        if (qty == 0) throw new CodedException(422, InventoryErrors.QuantityNotPositive, "The quantity is zero in the base unit of the part.");
        var negative = LedgerKinds.IsDecrease(post.Kind) || (post.Kind == LedgerKinds.Adjust && post.Quantity < 0);
        return negative ? -qty : qty;
    }
}
