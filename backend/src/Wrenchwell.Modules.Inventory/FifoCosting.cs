using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// Run 16 R1 (INV-14a, INV-14b; Addendum RE2, RE3, RE4; spec 4.2 to 4.7): the FIFO layer bookkeeping of ONE ledger post. Called only from the
/// cost branch of <see cref="StockLedger.PostAsync"/>, under the (org, part, storeroom) advisory lock and the part_cost row lock (the part_cost
/// lock is the serializer of the organization-wide layers), and only while the latest cut-over of the organization is fifo; under the average
/// method nothing here runs (RE4). Layers are created and shrunk, never re-costed: a layer's unit cost, a ledger row's cost, a consumption row,
/// a work order part line and a closeout round are never rewritten (RE2; the layer rules trigger refuses it).
/// Phase 1 (<see cref="PlanAsync"/>, before the ledger row exists) moves remaining quantities of existing layers and decides the row cost;
/// phase 2 (<see cref="WriteAsync"/>, after the row is saved) inserts the new layer and the consumption rows that reference the row.
/// Invariant (tested): open layer quantity of the current cut-over + uncovered = on hand (all bins) + in transit.
/// </summary>
internal sealed class FifoCosting(AppDbContext db, Guid org, Guid actor)
{
    private readonly List<(Guid? LayerId, decimal Quantity, decimal? UnitCost)> consumptions = [];
    private PartCostLayer? newLayer;

    /// <summary>True when the first posting after the cut-over opened the part's layers in this post.</summary>
    public bool Opened { get; private set; }

    /// <summary>The number of layers this post consumed from (an uncovered shortfall slice is not a layer; Run 17 R2 fix nit 7).</summary>
    public int LayersConsumed => consumptions.Count(c => c.LayerId is not null && c.Quantity > 0); // Run 17 R2 fix (nit 7): uncovered rows are not layers

    /// <summary>The newly created layer of this post (for the scrap-mode return pairing).</summary>
    public PartCostLayer? NewLayer => newLayer;

    /// <summary>Run 17 R2 (FX17-11, OR64): how much of the new layer's quantity covered the uncovered quantity (0 when none).</summary>
    public decimal NewLayerCovered { get; private set; }

    /// <summary>The latest cut-over of the organization (RLS scoped), or null (average, never switched).</summary>
    public static Task<CostingCutover?> LatestCutoverAsync(AppDbContext db, CancellationToken ct) =>
        db.Set<CostingCutover>().AsNoTracking().OrderByDescending(c => c.EffectiveAt).ThenByDescending(c => c.Id).FirstOrDefaultAsync(ct);

    /// <summary>
    /// Spec 4.2 rule 2 (RS3): the first posting of a part after a FIFO cut-over retires the open layers of an earlier cut-over (kept, never
    /// consumed again) and opens one cutover_opening layer of (on hand, all bins) + (in transit) at the then-current average (null = unpriced).
    /// A zero or negative quantity creates no layer; a negative one is the uncovered quantity (spec 4.5). Runs BEFORE this post moves the average.
    /// </summary>
    public async Task OpenIfNeededAsync(PartCost cost, CostingCutover cutover, CancellationToken ct)
    {
        if (cost.FifoCutoverId == cutover.Id) return;
        var stale = await db.Set<PartCostLayer>().Where(l => l.PartId == cost.PartId && l.State == PartCostLayerStates.Open).ToListAsync(ct);
        foreach (var l in stale)
        {
            l.State = PartCostLayerStates.Retired;
            Touch(l);
        }

        var onHand = await db.Set<StockBalance>().Where(b => b.PartId == cost.PartId).SumAsync(b => (decimal?)b.OnHand, ct) ?? 0m;
        var transit = (await InTransit.ByPartAndRoomAsync(db, [cost.PartId], null, ct)).Values.Sum();
        var qty = onHand + transit;
        cost.FifoCutoverId = cutover.Id;
        cost.UncoveredQty = qty < 0 ? -qty : 0m;
        cost.LastLayerUnitCostUsd = cost.AverageUnitCostUsd;
        if (qty > 0)
        {
            db.Add(NewLayerRow(cost, cutover.Id, PartCostLayerKinds.CutoverOpening, null, qty, cost.AverageUnitCostUsd));
        }

        Opened = true;
    }

    /// <summary>
    /// Phase 1. Moves the layer quantities for this post and returns the row unit cost the FIFO method gives, or <paramref name="rowCost"/> unchanged
    /// when FIFO does not decide the cost of this kind (receipts, costed returns, the scrap leg, reversals keep the existing cost rules).
    /// </summary>
    public async Task<decimal?> PlanAsync(PartCost cost, CostingCutover cutover, StockPost post, decimal qtyBase, decimal? rowCost, StockTransaction? reversed,
        PartCostLayer? pairedReturnLayer, CancellationToken ct, decimal pairedReturnCovered = 0m)
    {
        if (reversed is not null) return await ReverseAsync(cost, cutover, reversed, qtyBase, rowCost, ct);

        switch (post.Kind)
        {
            case LedgerKinds.TransferOut or LedgerKinds.TransferIn:
                // SR-4: the receiving leg carries the cost its shipping leg was posted at (the same units, one cost), not the head layer of the moment
                // OR57: the line's own shipping row (stock_transfer_line.out_transaction_id), never a reversal row nor a later row of the line
                // Run 17 R2 (FX17-17, OR62): when the line holds no out_transaction_id, the line's LATEST live (not reversed, not a reversal) transfer-out row by source id (R2F-4)
                if (post.Kind == LedgerKinds.TransferIn && post.SourceType == LedgerSources.TransferLine && post.SourceId is { } line
                    && await ShippingRowAsync(db, line, ct) is { } shipped)
                    return shipped.UnitCostUsd;
                // RC5: layer neutral (the units stay in the organization-wide pool, in transit included); the row carries the head layer cost
                var head = await OpenLayersAsync(cost.PartId, cutover.Id, ct);
                return head.Count > 0 ? head[0].UnitCostUsd : cost.AverageUnitCostUsd;

            case LedgerKinds.Scrap when post.SourceType == LedgerSources.WorkOrderPartLine && post.UnitCostUsd is not null:
                // spec 4.6: the scrap leg of a scrap-mode return consumes exactly the layer its paired return created (net zero)
                if (pairedReturnLayer is null)
                    throw new CodedException(409, InventoryErrors.ScrapRestoreMissing, "The scrap leg has no paired return in this operation.");
                var take = Math.Min(pairedReturnLayer.RemainingQty, -qtyBase);
                Consume(cost, pairedReturnLayer, take);
                // Run 17 R2 (FX17-11, OR64): the part of the return that covered the uncovered quantity goes back to uncovered (net zero), never
                // out of other layers; only what is left after that comes from the head
                var rest = -qtyBase - take;
                var restore = Math.Min(rest, pairedReturnCovered);
                if (restore > 0) Uncover(cost, restore, pairedReturnLayer.UnitCostUsd);
                if (rest - restore > 0) await ConsumeHeadAsync(cost, cutover, rest - restore, ct);
                return rowCost;

            case LedgerKinds.Receive or LedgerKinds.Opening or LedgerKinds.Return:
                newLayer = Receive(cost, cutover.Id, post.Kind == LedgerKinds.Return ? PartCostLayerKinds.Return : post.Kind == LedgerKinds.Opening ? PartCostLayerKinds.Opening : PartCostLayerKinds.Receive, qtyBase, rowCost, record: true);
                return rowCost;

            case LedgerKinds.Adjust when qtyBase > 0:
                // RC4: found stock is a layer at the current average (the row cost under the existing rule)
                newLayer = Receive(cost, cutover.Id, PartCostLayerKinds.Adjust, qtyBase, rowCost, record: true);
                return rowCost;

            default:
                if (qtyBase >= 0) return rowCost;
                // issue, manual scrap, negative adjust (count variance down, shrink): oldest first across storerooms (spec 4.4)
                return await ConsumeHeadAsync(cost, cutover, -qtyBase, ct);
        }
    }

    /// <summary>Phase 2: the new layer and the consumption rows, referencing the saved ledger row.</summary>
    public void Write(StockTransaction row)
    {
        ArgumentNullException.ThrowIfNull(row);
        WriteFor(row.Id, row.PartId);
    }

    private void WriteFor(Guid transactionId, Guid partId)
    {
        if (newLayer is not null)
        {
            newLayer.SourceTransactionId = transactionId;
            db.Add(newLayer);
        }

        // F1828: ids ascending in plan order (UUIDv7 is random within one millisecond), so (created_at, id) reads back the consumption order
        var ids = consumptions.Select(_ => Ids.New()).OrderBy(g => g.ToString("N"), StringComparer.Ordinal).ToList();
        var i = 0;
        foreach (var (layerId, qty, unitCost) in consumptions)
        {
            db.Add(new PartCostLayerConsumption
            {
                OrgId = org, Id = ids[i++], PartId = partId, LayerId = layerId, TransactionId = transactionId, QuantityBase = qty, UnitCostUsd = unitCost, CreatedBy = actor,
            });
        }
    }

    /// <summary>
    /// OR47: units that left with a transfer and never arrived (a short receipt) leave the layers too: consumed oldest first like an issue, the
    /// consumption rows on the line's transfer-out ledger row (no ledger row is posted for the loss), so open layers keep matching on hand + in transit.
    /// </summary>
    public async Task ConsumeTransitLossAsync(PartCost cost, CostingCutover cutover, decimal quantity, Guid transferOutTransactionId, CancellationToken ct)
    {
        if (quantity <= 0) return;
        // Run 17 R2 (FX17-13, OR55, F1904, RS calculation): the lost units are the shipped units, so they leave the open layers at the shipped row's
        // cost first (oldest first), and only what those cannot cover comes from the head (oldest first, as before)
        var shippedCost = await db.Set<StockTransaction>().AsNoTracking().Where(t => t.Id == transferOutTransactionId).Select(t => t.UnitCostUsd).FirstOrDefaultAsync(ct);
        var left = quantity;
        if (shippedCost is { } sc)
        {
            foreach (var l in (await OpenLayersAsync(cost.PartId, cutover.Id, ct)).Where(l => l.UnitCostUsd == sc))
            {
                if (left == 0) break;
                var take = Math.Min(l.RemainingQty, left);
                Consume(cost, l, take);
                left -= take;
            }
        }

        if (left > 0) await ConsumeHeadAsync(cost, cutover, left, ct);
        WriteFor(transferOutTransactionId, cost.PartId);
    }

    private async Task<decimal?> ConsumeHeadAsync(PartCost cost, CostingCutover cutover, decimal quantity, CancellationToken ct)
    {
        var open = await OpenLayersAsync(cost.PartId, cutover.Id, ct);
        var plan = FifoMath.Consume(open.Select(l => (l.Id, l.RemainingQty, l.UnitCostUsd)).ToList(), quantity, cost.LastLayerUnitCostUsd ?? cost.AverageUnitCostUsd);
        foreach (var part in plan.Parts)
        {
            if (part.LayerId is { } id) Consume(cost, open.SingleOrDefault(l => l.Id == id) ?? throw new InvalidOperationException("The planned layer is not open."), part.Quantity); // not .Single: the PEN08/INV01 scan reads it as the type
            else
            {
                // RS2: the quantity the layers cannot cover is costed at the last layer cost (else the average, else unpriced) and is uncovered
                cost.UncoveredQty += part.Quantity;
                consumptions.Add((null, part.Quantity, part.UnitCost));
            }
        }

        return plan.RowUnitCost;
    }

    private void Consume(PartCost cost, PartCostLayer layer, decimal qty)
    {
        if (qty <= 0) return;
        if (qty > layer.RemainingQty) throw new CodedException(409, InventoryErrors.StockChangedRetry, "The stock changed while this was posted. Try again.");
        layer.RemainingQty -= qty;
        layer.State = layer.RemainingQty == 0 ? PartCostLayerStates.Exhausted : PartCostLayerStates.Open;
        Touch(layer);
        // Run 17 R2 (FX17-16, OR61): an unpriced layer never erases the last priced layer cost (one shortfall rule for every post)
        cost.LastLayerUnitCostUsd = layer.UnitCostUsd ?? cost.LastLayerUnitCostUsd;
        consumptions.Add((layer.Id, qty, layer.UnitCostUsd));
    }

    /// <summary>A post bringing stock in: covers the uncovered quantity first (spec 4.3, 4.5), the rest is a new tail layer.</summary>
    private PartCostLayer Receive(PartCost cost, Guid cutoverId, string kind, decimal qty, decimal? unitCost, bool record = false)
    {
        var covered = Math.Min(cost.UncoveredQty, qty);
        cost.UncoveredQty -= covered;
        var layer = NewLayerRow(cost, cutoverId, kind, null, qty, unitCost);
        layer.RemainingQty = qty - covered;
        layer.State = layer.RemainingQty == 0 ? PartCostLayerStates.Exhausted : PartCostLayerStates.Open;
        cost.LastLayerUnitCostUsd = unitCost ?? cost.LastLayerUnitCostUsd; // OR61
        // Run 17 R2 (FX17-11, OR64): the covered quantity is recorded (a negative uncovered consumption row on this post, the shape a reversal
        // already writes) so that the paired scrap leg and a reversal of this post can give it back to uncovered exactly
        if (record && covered > 0)
        {
            consumptions.Add((null, -covered, unitCost));
            NewLayerCovered = covered;
        }

        return layer;
    }

    /// <summary>Run 17 R2 (OR64): quantity goes back to uncovered (a positive uncovered consumption row).</summary>
    private void Uncover(PartCost cost, decimal qty, decimal? unitCost)
    {
        cost.UncoveredQty += qty;
        consumptions.Add((null, qty, unitCost));
    }

    /// <summary>
    /// Run 17 R2 (FX17-17, OR62): the shipping row of a transfer line: the line's out_transaction_id row, else the LATEST live (not reversed, not a reversal)
    /// transfer-out row whose source is the line (never a reversal row; OR57 kept).
    /// </summary>
    internal static async Task<StockTransaction?> ShippingRowAsync(AppDbContext db, Guid lineId, CancellationToken ct)
    {
        var byLink = await (from l in db.Set<StockTransferLine>().AsNoTracking().Where(l => l.Id == lineId)
                            join t in db.Set<StockTransaction>().AsNoTracking() on l.OutTransactionId equals t.Id
                            where t.Kind == LedgerKinds.TransferOut && t.ReversesTransactionId == null
                            select t).FirstOrDefaultAsync(ct);
        // Run 17 R2 fix (R2F-4): the fallback never takes a transfer-out row that was itself reversed, and prefers the latest live row
        return byLink ?? await db.Set<StockTransaction>().AsNoTracking()
            .Where(t => t.Kind == LedgerKinds.TransferOut && t.ReversesTransactionId == null && t.SourceType == LedgerSources.TransferLine && t.SourceId == lineId
                        && !db.Set<StockTransaction>().Any(r => r.ReversesTransactionId == t.Id))
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Spec 4.6 reversal, exact undo through the original's layer links (F1806, F1818): reversing a row that brought stock in shrinks the layer it
    /// created (what is already consumed comes from the head layers); reversing a consuming row gives the quantity back to the layers it consumed,
    /// newest first, uncovered first (negative consumption rows). Whatever has no live layer to go back to (a retired layer, a row posted before
    /// the cut-over) keeps the invariant: stock leaving is consumed from the head, stock returning is a new tail layer at the original's cost.
    /// The row cost stays the original's (existing rule). Transfer rows are layer neutral.
    /// </summary>
    private async Task<decimal?> ReverseAsync(PartCost cost, CostingCutover cutover, StockTransaction original, decimal qtyBase, decimal? rowCost, CancellationToken ct)
    {
        if (original.Kind is LedgerKinds.TransferOut or LedgerKinds.TransferIn) return rowCost;
        if (qtyBase < 0)
        {
            var leaving = -qtyBase;
            var own = await db.Set<PartCostLayer>().Where(l => l.SourceTransactionId == original.Id && l.CutoverId == cutover.Id && l.State != PartCostLayerStates.Retired)
                .ToListAsync(ct);
            foreach (var l in own)
            {
                var take = Math.Min(l.RemainingQty, leaving);
                if (take <= 0) continue;
                Consume(cost, l, take);
                leaving -= take;
            }

            // Run 17 R2 (FX17-11, OR64): what the original covered of the uncovered quantity (its negative uncovered rows, net of earlier
            // reversals of it) goes back to uncovered first, so other layers are untouched; only the rest comes from the head
            if (leaving > 0)
            {
                var chain = await db.Set<StockTransaction>().Where(t => t.ReversesTransactionId == original.Id).Select(t => t.Id).ToListAsync(ct);
                chain.Add(original.Id);
                var netUncovered = await db.Set<PartCostLayerConsumption>().Where(c => c.LayerId == null && chain.Contains(c.TransactionId)).SumAsync(c => (decimal?)c.QuantityBase, ct) ?? 0m;
                var restore = Math.Min(leaving, Math.Max(0m, -netUncovered));
                if (restore > 0)
                {
                    Uncover(cost, restore, original.UnitCostUsd);
                    leaving -= restore;
                }
            }

            if (leaving > 0) await ConsumeHeadAsync(cost, cutover, leaving, ct);
            return rowCost;
        }

        var coming = qtyBase;
        var related = await db.Set<StockTransaction>().Where(t => t.ReversesTransactionId == original.Id).Select(t => t.Id).ToListAsync(ct);
        related.Add(original.Id);
        var net = await db.Set<PartCostLayerConsumption>().Where(c => related.Contains(c.TransactionId))
            .GroupBy(c => c.LayerId).Select(g => new { LayerId = g.Key, Qty = g.Sum(c => c.QuantityBase) }).ToListAsync(ct);
        var uncovered = net.Where(n => n.LayerId == null).Sum(n => n.Qty);
        var back = Math.Min(Math.Min(uncovered, cost.UncoveredQty), coming);
        if (back > 0)
        {
            cost.UncoveredQty -= back;
            coming -= back;
            consumptions.Add((null, -back, null));
        }

        var layerIds = net.Where(n => n.LayerId != null && n.Qty > 0).Select(n => n.LayerId!.Value).ToList();
        var layers = await db.Set<PartCostLayer>().Where(l => layerIds.Contains(l.Id) && l.CutoverId == cutover.Id && l.State != PartCostLayerStates.Retired)
            .OrderByDescending(l => l.LayerSeq).ToListAsync(ct);
        foreach (var l in layers)
        {
            if (coming == 0) break;
            var give = Math.Min((net.SingleOrDefault(n => n.LayerId == l.Id) ?? throw new InvalidOperationException("The layer has no net consumption.")).Qty, coming);
            give = Math.Min(give, l.OriginalQty - l.RemainingQty);
            if (give <= 0) continue;
            l.RemainingQty += give;
            l.State = PartCostLayerStates.Open;
            Touch(l);
            consumptions.Add((l.Id, -give, l.UnitCostUsd));
            coming -= give;
        }

        if (coming > 0) newLayer = Receive(cost, cutover.Id, PartCostLayerKinds.Return, coming, rowCost);
        return rowCost;
    }

    /// <summary>Open layers oldest first, including a layer added in this post and not yet saved (the cut-over opening layer, F1829).</summary>
    private async Task<List<PartCostLayer>> OpenLayersAsync(Guid partId, Guid cutoverId, CancellationToken ct)
    {
        var saved = await db.Set<PartCostLayer>().Where(l => l.PartId == partId && l.CutoverId == cutoverId && l.State == PartCostLayerStates.Open).ToListAsync(ct);
        var added = db.ChangeTracker.Entries<PartCostLayer>().Where(e => e.State == EntityState.Added).Select(e => e.Entity)
            .Where(l => l.PartId == partId && l.CutoverId == cutoverId && l.State == PartCostLayerStates.Open);
        return [.. saved.Concat(added).DistinctBy(l => l.Id).OrderBy(l => l.LayerSeq)];
    }

    private PartCostLayer NewLayerRow(PartCost cost, Guid cutoverId, string kind, Guid? source, decimal qty, decimal? unitCost) => new()
    {
        OrgId = org, Id = Ids.New(), PartId = cost.PartId, CutoverId = cutoverId, LayerSeq = cost.NextLayerSeq++, SourceKind = kind, SourceTransactionId = source,
        OriginalQty = qty, RemainingQty = qty, UnitCostUsd = unitCost is null ? null : StockMath.RoundHalfAway(unitCost.Value, StockMath.UnitCostScale),
        State = PartCostLayerStates.Open, CreatedBy = actor, UpdatedBy = actor,
    };

    private void Touch(PartCostLayer l) => l.UpdatedBy = actor;
}

/// <summary>Run 16 R1: part_cost_layer.state values.</summary>
internal static class PartCostLayerStates
{
    public const string Open = "open";
    public const string Exhausted = "exhausted";
    public const string Retired = "retired";
}

/// <summary>Run 16 R1: part_cost_layer.source_kind values.</summary>
internal static class PartCostLayerKinds
{
    public const string CutoverOpening = "cutover_opening";
    public const string Receive = "receive";
    public const string Opening = "opening";
    public const string Return = "return";
    public const string Adjust = "adjust";
}
