using Wrenchwell.Modules.Inventory;

namespace Wrenchwell.Tests.Unit.Inventory;

/// <summary>
/// Run 17 R2 (FX17-16, OR61; FifoMath.cs:35): the shortfall slice of one FIFO plan takes <c>parts[^1].UnitCost ?? shortfallUnitCost</c>, so when the
/// last consumed slice is unpriced the shortfall falls to the caller's fallback even though THIS plan consumed a priced layer just before it. The
/// caller then splits the same shortfall differently over two posts (FifoCosting Consume :178 / Receive :190 overwrite last_layer_unit_cost_usd
/// with null). CONTRACT: an unpriced layer never overwrites the last priced layer cost: the shortfall after an unpriced last slice is costed at
/// the last PRICED slice of the plan; only when the plan consumed no priced slice does the caller's fallback (the last priced layer cost before
/// this post, else the average) decide. Red first (QA Engineer); direct calls (FifoMath is public in Wrenchwell.Modules.Inventory).
/// </summary>
public sealed class Run17RoundR2FifoMathTests
{
    private static readonly Guid L1 = Guid.Parse("01938a00-0000-7000-8000-000000000011");
    private static readonly Guid L2 = Guid.Parse("01938a00-0000-7000-8000-000000000012");
    private static readonly Guid L3 = Guid.Parse("01938a00-0000-7000-8000-000000000013");

    private static FifoPart Shortfall(FifoPlan plan) => Assert.Single(plan.Parts, p => p.LayerId is null);

    // Expected red (2fcf0ee9): the shortfall is costed at the fallback 9.99 (the last slice is unpriced).
    [Fact] // OR61: 1 at 4.00 then 1 unpriced, an issue of 3 with a fallback of 9.99: the 1 uncovered is costed at 4.00 (the last priced slice of this plan), the row stays null
    public void OR61_GivenPricedThenUnpricedSlices_WhenShortfall_ThenShortfallAtLastPricedSlice()
    {
        var plan = FifoMath.Consume([(L1, 1m, 4.00m), (L2, 1m, null)], 3m, 9.99m);

        Assert.Equal((1m, (decimal?)4.00m), (Shortfall(plan).Quantity, Shortfall(plan).UnitCost));
        Assert.Equal(1m, plan.Uncovered);
        Assert.Null(plan.RowUnitCost);
    }

    // Expected red (2fcf0ee9): 6.00 (the fallback) instead of 10.00.
    [Fact] // OR61: 2 at 4.00, 1 at 10.00, then 2 unpriced layers, an issue of 6 with a fallback of 6.00 (the average): the uncovered unit at 10.00, the last priced slice
    public void OR61_GivenSeveralUnpricedTailSlices_WhenShortfall_ThenShortfallAtLastPricedSliceNotFallback()
    {
        var plan = FifoMath.Consume([(L1, 2m, 4.00m), (L2, 1m, 10.00m), (L3, 2m, null)], 6m, 6.00m);

        Assert.Equal((1m, (decimal?)10.00m), (Shortfall(plan).Quantity, Shortfall(plan).UnitCost));
    }

    // Expected red (2fcf0ee9): one post prices the uncovered unit at the fallback 6.00, two posts (the caller carrying the last priced cost) at 10.00.
    [Fact] // OR61 split property: one issue of 5 over [2@4, 1@10, 1@null] equals the same units issued as 4 then 1 when the second post's fallback is the last priced layer cost of the first (10.00)
    public void OR61_GivenSameUnits_WhenIssuedInOneOrTwoPosts_ThenShortfallPricedTheSame()
    {
        List<(Guid, decimal, decimal?)> layers = [(L1, 2m, 4.00m), (L2, 1m, 10.00m), (L3, 1m, null)];
        var one = FifoMath.Consume(layers, 5m, 6.00m);

        var firstOfTwo = FifoMath.Consume(layers, 4m, 6.00m);
        var lastPriced = firstOfTwo.Parts.Last(p => p.UnitCost is not null).UnitCost; // what the caller keeps after the fix (OR61 contract)
        var secondOfTwo = FifoMath.Consume([], 1m, lastPriced);

        Assert.Equal(Shortfall(secondOfTwo).UnitCost, Shortfall(one).UnitCost);
        Assert.Equal(10.00m, Shortfall(one).UnitCost);
    }

    // Controls (green at 2fcf0ee9 and after the fix)
    [Fact] // OR61 control (OR54): only an unpriced layer consumed, fallback 4.00: the shortfall at the fallback 4.00
    public void OR61_Control_GivenOnlyUnpricedSlice_WhenShortfall_ThenFallback()
    {
        var plan = FifoMath.Consume([(L1, 1m, null)], 3m, 4.00m);
        Assert.Equal((2m, (decimal?)4.00m), (Shortfall(plan).Quantity, Shortfall(plan).UnitCost));
    }

    [Fact] // OR61 control (OR49): the last slice priced: the shortfall at that slice's cost, not the fallback; the row is the exact weighted cost
    public void OR61_Control_GivenPricedLastSlice_WhenShortfall_ThenLastSliceCost()
    {
        var plan = FifoMath.Consume([(L1, 1m, null), (L2, 1m, 4.00m)], 3m, 9.99m);
        Assert.Equal((1m, (decimal?)4.00m), (Shortfall(plan).Quantity, Shortfall(plan).UnitCost));
        Assert.Null(plan.RowUnitCost);

        var priced = FifoMath.Consume([(L1, 1m, 2.00m), (L2, 1m, 4.00m)], 3m, 9.99m);
        Assert.Equal(4.00m, Shortfall(priced).UnitCost);
        Assert.Equal(3.3333m, priced.RowUnitCost); // (2 + 4 + 4) / 3
    }

    [Fact] // OR61 control: nothing priced in the plan and no fallback: the shortfall stays unpriced (never 0)
    public void OR61_Control_GivenNoPricedSliceAndNoFallback_WhenShortfall_ThenUnpriced()
    {
        var plan = FifoMath.Consume([(L1, 1m, null)], 2m, null);
        Assert.Null(Shortfall(plan).UnitCost);
        Assert.Null(plan.RowUnitCost);
    }
}
