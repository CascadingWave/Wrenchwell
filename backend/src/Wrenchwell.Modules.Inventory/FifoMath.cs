using Wrenchwell.Modules.Inventory.Contracts;

namespace Wrenchwell.Modules.Inventory;

/// <summary>One consumed slice of a FIFO plan: a layer (null = an uncovered shortfall), the base quantity taken and its unit cost (null = unpriced).</summary>
public sealed record FifoPart(Guid? LayerId, decimal Quantity, decimal? UnitCost);

/// <summary>A FIFO consumption plan: the slices oldest first, the ledger row unit cost (null when any slice is unpriced) and the uncovered quantity.</summary>
public sealed record FifoPlan(IReadOnlyList<FifoPart> Parts, decimal? RowUnitCost, decimal Uncovered);

/// <summary>
/// Run 16 R1 (INV-14a; spec 4.4, 4.5; RS2): the pure FIFO arithmetic. Decimal only; the row unit cost is the exact weighted cost of the slices
/// rounded half away from zero to 4 decimals (StockMath.UnitCostScale). Quantity the open layers cannot cover is a shortfall slice (layer null)
/// at <c>shortfallUnitCost</c> (the last layer cost, else the average, else unpriced; chosen by the caller).
/// </summary>
public static class FifoMath
{
    public static FifoPlan Consume(IReadOnlyList<(Guid LayerId, decimal Remaining, decimal? UnitCost)> openLayersOldestFirst, decimal quantity, decimal? shortfallUnitCost)
    {
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity), "A consumed quantity is positive.");
        var parts = new List<FifoPart>();
        var needed = quantity;
        foreach (var (layerId, remaining, unitCost) in openLayersOldestFirst)
        {
            if (needed == 0) break;
            if (remaining <= 0) continue;
            var take = Math.Min(remaining, needed);
            parts.Add(new FifoPart(layerId, take, unitCost));
            needed -= take;
        }

        // OR49: the quantity the layers cannot cover is costed at the LAST layer this consumption took (the cost "the last layer" means after
        // consuming); only when no layer was taken does the caller's fallback (the last layer cost before, else the average) apply. OR54: an unpriced
        // last layer never unprices the shortfall when a fallback price exists
        // Run 17 R2 (FX17-16, OR61): after an unpriced last slice the shortfall takes the last PRICED slice of this plan; the caller's fallback
        // (the stored last priced layer cost, else the average) applies only when the plan took no priced slice
        if (needed > 0) parts.Add(new FifoPart(null, needed, parts.LastOrDefault(p => p.UnitCost is not null)?.UnitCost ?? shortfallUnitCost));
        return new FifoPlan(parts, RowCost(parts), needed);
    }

    /// <summary>round(sum(q x c) / sum(q), 4) half away; null when any slice is unpriced (never a 0 fallback).</summary>
    public static decimal? RowCost(IReadOnlyList<FifoPart> parts)
    {
        if (parts.Count == 0 || parts.Any(p => p.UnitCost is null)) return null;
        var total = parts.Sum(p => p.Quantity);
        if (total == 0) return null;
        return StockMath.RoundHalfAway(parts.Sum(p => p.Quantity * p.UnitCost!.Value) / total, StockMath.UnitCostScale);
    }
}
