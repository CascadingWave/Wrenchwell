using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

public sealed record CostLayerRow(Guid Id, long Seq, string SourceKind, Guid? SourceTransactionId, DateTimeOffset CreatedAt, decimal OriginalQty, decimal RemainingQty, decimal? UnitCostUsd, string State);

public sealed record CostConsumptionRow(Guid Id, Guid? LayerId, Guid TransactionId, decimal QuantityBase, decimal? UnitCostUsd, DateTimeOffset CreatedAt);

/// <summary>Run 16 R1 (INV-14c, spec 4.8): the cost layers of one part (read only; work_orders.view_costs holders).</summary>
public sealed record CostLayersView(Guid PartId, string Method, decimal? ValuationUnitCostUsd, decimal? AverageUnitCostUsd, decimal? NextIssueUnitCostUsd, decimal UncoveredQty,
    IReadOnlyList<CostLayerRow> Layers, IReadOnlyList<CostConsumptionRow> Consumptions);

/// <summary>Run 16 R1 (INV-14c): one part's valuation figures (from app.part_valuation, the one place a valuation cost is read).</summary>
public sealed record PartValuationFigures(string Method, decimal? ValuationUnitCostUsd, decimal? NextIssueUnitCostUsd);

/// <summary>
/// Run 16 R1 (INV-14c; spec 4.8, 7, 8): read side of FIFO costing. Costs are shown only to work_orders.view_costs holders (SA5, as the average
/// is today); a part of another organization is invisible under RLS and answers 404 with the missing-part body.
/// </summary>
public sealed class CostingReadService(AppDbContext db, InventoryAccess access)
{
    public async Task<CostLayersView> LayersAsync(Guid partId, CancellationToken ct)
    {
        if (!await db.Set<Part>().AnyAsync(p => p.Id == partId, ct)) throw new NotFoundException("Part");
        // CSE16-1 (security, conservative): the layers and their consumptions span every site and carry receipt prices, so the costs are shown
        // only to a work_orders.view_costs holder on ALL sites (as the route's inventory.view OnAllSites, OR3)
        if (!await access.CanSeeCostsEverywhereAsync(ct))
            throw new CodedException(403, InventoryErrors.CostsNotVisible, "The cost layers are shown only to people who may see work order costs at every site.");
        var cutover = await FifoCosting.LatestCutoverAsync(db, ct);
        var cost = await db.Set<PartCost>().AsNoTracking().SingleOrDefaultAsync(c => c.PartId == partId, ct);
        var valuation = await db.Set<PartValuation>().AsNoTracking().SingleOrDefaultAsync(v => v.PartId == partId, ct);
        var current = cutover is { Method: CostingMethods.Fifo } && cost?.FifoCutoverId == cutover.Id;
        var layers = current
            ? await db.Set<PartCostLayer>().AsNoTracking().Where(l => l.PartId == partId && l.CutoverId == cutover!.Id && l.State == "open").OrderBy(l => l.LayerSeq)
                .Select(l => new CostLayerRow(l.Id, l.LayerSeq, l.SourceKind, l.SourceTransactionId, l.CreatedAt, l.OriginalQty, l.RemainingQty, l.UnitCostUsd, l.State)).ToListAsync(ct)
            : [];
        // SR-5: only the consumptions of the current cut-over: of its layers (any state), and the uncovered ones (no layer) posted under it, so every
        // listed consumption traces to this cut-over; under the average method there is none to show
        var cutoverLayers = current ? db.Set<PartCostLayer>().Where(l => l.PartId == partId && l.CutoverId == cutover!.Id).Select(l => l.Id) : null;
        var consumed = current
            ? await db.Set<PartCostLayerConsumption>().AsNoTracking()
                // Run 17 R2 (FX17-15, OR58): an uncovered consumption belongs to this cut-over by the post that wrote it (a FIFO-costed ledger row
                // recorded at or after the cut-over took effect), not by the consumption row's own clock time
                .Where(c => c.PartId == partId && (c.LayerId == null
                    ? db.Set<StockTransaction>().Any(t => t.Id == c.TransactionId && ((t.CostingMethod == CostingMethods.Fifo && t.CreatedAt >= cutover!.EffectiveAt)
                        // Run 17 R2 fix (R2F-2): a transit loss written after the cut-over sits on the line's transfer-out row, which may have been
                        // posted before the cut-over (shipped under the average method): it belongs to this cut-over by its own time
                        || (t.Kind == LedgerKinds.TransferOut && c.CreatedAt >= cutover!.EffectiveAt)))
                    : cutoverLayers!.Contains(c.LayerId.Value)))
                .OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).Take(50)
                .Select(c => new CostConsumptionRow(c.Id, c.LayerId, c.TransactionId, c.QuantityBase, c.UnitCostUsd, c.CreatedAt)).ToListAsync(ct)
            : [];
        // OR48: the valuation cost is the view's (null when the FIFO valuation is unpriced, M292); the average only when the part has no valuation row
        return new CostLayersView(partId, cutover?.Method ?? CostingMethods.Average, valuation is not null ? valuation.ValuationUnitCostUsd : cost?.AverageUnitCostUsd, cost?.AverageUnitCostUsd,
            current ? valuation?.NextIssueUnitCostUsd : null, current ? cost!.UncoveredQty : 0m, layers, consumed);
    }

    /// <summary>The valuation figures of parts (no cost gate here: callers apply CanSeeCostsAsync).</summary>
    public static async Task<IReadOnlyDictionary<Guid, PartValuationFigures>> FiguresAsync(AppDbContext db, IReadOnlyCollection<Guid> partIds, CancellationToken ct)
    {
        if (partIds.Count == 0) return new Dictionary<Guid, PartValuationFigures>();
        return await db.Set<PartValuation>().AsNoTracking().Where(v => partIds.Contains(v.PartId))
            .ToDictionaryAsync(v => v.PartId, v => new PartValuationFigures(v.Method, v.ValuationUnitCostUsd, v.NextIssueUnitCostUsd), ct);
    }
}
