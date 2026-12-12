using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory.Contracts;

/// <summary>
/// Run 5 R1 (INV-01, INV-11, PEN-08, CG-05; Addendum D3, D6; Functional Spec Inventory v1 sections 4.3 and 7.5): exact stock and cost
/// arithmetic. Decimal only (a structural test forbids binary floating-point types in the inventory and purchasing modules); quantities carry at
/// most 4 decimals (numeric(18,4)), conversion factors 6 (numeric(18,6)), unit costs 4 (numeric(14,4)) and line costs are cents.
/// Rounding is half away from zero (spec 2.4).
/// </summary>
public static class StockMath
{
    public const int QuantityScale = 4;
    public const int UnitCostScale = 4;
    public const int MoneyScale = 2;

    public static decimal RoundHalfAway(decimal x, int scale) => Math.Round(x, scale, MidpointRounding.AwayFromZero);

    /// <summary>
    /// The base quantity of <paramref name="quantity"/> entered units of a conversion (base units in one entered unit = factorToBase),
    /// at the base unit scale. An inexact conversion (the exact product has more decimals than the base scale) is refused with 422
    /// conversion_not_exact unless <paramref name="allowInexact"/>, when it is rounded half away from zero.
    /// </summary>
    public static decimal ToBase(decimal quantity, decimal factorToBase, int baseScale, bool allowInexact)
    {
        if (factorToBase <= 0) throw new CodedException(422, InventoryErrors.FactorNotPositive, "The conversion factor must be greater than zero.");
        var exact = quantity * factorToBase;
        var rounded = RoundHalfAway(exact, baseScale);
        if (rounded != exact && !allowInexact)
            throw new CodedException(422, InventoryErrors.ConversionNotExact,
                $"This quantity does not convert exactly to the base unit of the part (it would need more than {baseScale} decimals).");
        return rounded;
    }

    /// <summary>
    /// Moving-average unit cost after a receipt (D6, spec 7.5): (qtyBefore x avgBefore + received x price) / (qtyBefore + received),
    /// rounded to 4 decimals. With nothing (or less than nothing) on hand before, or no average yet, the receipt price is the average.
    /// </summary>
    public static decimal MovingAverage(decimal qtyBefore, decimal? avgBefore, decimal received, decimal price)
    {
        if (received <= 0) throw new ArgumentOutOfRangeException(nameof(received), "A receipt quantity is positive.");
        if (qtyBefore <= 0 || avgBefore is null) return RoundHalfAway(price, UnitCostScale);
        return RoundHalfAway((qtyBefore * avgBefore.Value + received * price) / (qtyBefore + received), UnitCostScale);
    }

    /// <summary>A line cost in cents (quantity x unit cost, half away from zero).</summary>
    public static decimal LineCostUsd(decimal qty, decimal unitCost) => RoundHalfAway(qty * unitCost, MoneyScale);

    /// <summary>True when the value has no more decimals than the scale allows.</summary>
    public static bool FitsScale(decimal value, int scale) => RoundHalfAway(value, scale) == value;
}
