using System.Collections;
using System.Reflection;

namespace Wrenchwell.Tests.Unit.Inventory;

/// <summary>
/// Run 16 R1 (INV-14a, spec 4.4, 4.5, 11; QA, red first): the pure FIFO consumption helper the ledger post uses. Contract (Developer-fixed):
/// <c>Wrenchwell.Modules.Inventory.FifoMath.Consume(IReadOnlyList&lt;(Guid LayerId, decimal Remaining, decimal? UnitCost)&gt; openLayersOldestFirst,
/// decimal quantity, decimal? shortfallUnitCost)</c> returning <c>FifoPlan(IReadOnlyList&lt;(Guid? LayerId, decimal Quantity, decimal? UnitCost)&gt; Parts,
/// decimal? RowUnitCost, decimal Uncovered)</c>; RowUnitCost = round(sum(q x c) / total, 4) half away from zero, null when any consumed quantity
/// (a layer or the shortfall) is unpriced.
/// QA seam U1: the helper is reached by REFLECTION (the type is looked up by name) so the unit project keeps compiling while FifoMath does not
/// exist yet; every test fails with "FifoMath.Consume exists" until it lands. The Developer may replace <see cref="Consume"/> by a direct call.
/// QA seam U2 (fork, not in the contract text): a quantity of zero or less is refused with an ArgumentException (ArgumentOutOfRangeException
/// included); the ledger never asks for one.
/// </summary>
public sealed class Run16FifoMathTests
{
    private sealed record Plan(IReadOnlyList<(Guid? LayerId, decimal Quantity, decimal? UnitCost)> Parts, decimal? RowUnitCost, decimal Uncovered);

    private static MethodInfo ConsumeMethod()
    {
        var type = Type.GetType("Wrenchwell.Modules.Inventory.FifoMath, Wrenchwell.Modules.Inventory", throwOnError: false);
        Assert.True(type is not null, "FifoMath.Consume exists: the type Wrenchwell.Modules.Inventory.FifoMath (assembly Wrenchwell.Modules.Inventory) is not built yet");
        var m = type!.GetMethod("Consume", BindingFlags.Public | BindingFlags.Static);
        Assert.True(m is not null, "FifoMath.Consume exists as a public static method");
        return m!;
    }

    private static Plan Consume(IReadOnlyList<(Guid LayerId, decimal Remaining, decimal? UnitCost)> layers, decimal quantity, decimal? shortfallUnitCost)
    {
        object? result;
        try
        {
            result = ConsumeMethod().Invoke(null, [layers, quantity, shortfallUnitCost]);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }

        Assert.NotNull(result);
        var t = result!.GetType();
        object? P(string name) => (t.GetProperty(name) ?? throw new Xunit.Sdk.XunitException($"FifoPlan.{name} exists")).GetValue(result);
        // F1824 (disclosed same-round adaptation): a slice is a record (LayerId, Quantity, UnitCost), read by property rather than cast to a tuple
        static object? Q(object o, string n) => (o.GetType().GetProperty(n) ?? throw new Xunit.Sdk.XunitException($"FifoPart.{n} exists")).GetValue(o);
        var parts = ((IEnumerable)P("Parts")!).Cast<object>().Select(o => ((Guid?)Q(o, "LayerId"), (decimal)Q(o, "Quantity")!, (decimal?)Q(o, "UnitCost"))).ToList();
        return new Plan(parts, (decimal?)P("RowUnitCost"), (decimal)P("Uncovered")!);
    }

    private static readonly Guid L1 = Guid.Parse("01938a00-0000-7000-8000-000000000001");
    private static readonly Guid L2 = Guid.Parse("01938a00-0000-7000-8000-000000000002");
    private static readonly Guid L3 = Guid.Parse("01938a00-0000-7000-8000-000000000003");

    private static List<(Guid, decimal, decimal?)> Seal10() => [(L1, 10m, 2.00m), (L2, 5m, 2.50m), (L3, 5m, 3.00m)];

    [Fact] // INV-14a-AC1 / spec 11: layers 10 at 2.00, 5 at 2.50, 5 at 3.00; an issue of 12 takes 10 at 2.00 and 2 at 2.50 (25.00), row cost 2.0833; nothing uncovered
    public void INV14a_AC1_GivenThreeLayers_WhenTwelveIssued_ThenOldestFirstAndWeightedRowCost()
    {
        var plan = Consume(Seal10(), 12m, null);
        Assert.Equal([(L1, 10m, 2.00m), (L2, 2m, 2.50m)], plan.Parts.Select(p => (p.LayerId!.Value, p.Quantity, p.UnitCost)).ToList());
        Assert.Equal(25.00m, plan.Parts.Sum(p => p.Quantity * p.UnitCost!.Value));
        Assert.Equal(2.0833m, plan.RowUnitCost);
        Assert.Equal(0m, plan.Uncovered);
    }

    [Fact] // INV-14a-AC1 / spec 11: after the issue of 12 (layer 1 exhausted, 3 left at 2.50) an issue of 3 takes exactly the rest of layer 2 at 2.5000; layer 3 untouched
    public void INV14a_AC1_GivenRemainingLayers_WhenThreeIssued_ThenSecondLayerExhaustedAtItsCost()
    {
        var plan = Consume([(L2, 3m, 2.50m), (L3, 5m, 3.00m)], 3m, null);
        Assert.Equal([(L2, 3m, 2.50m)], plan.Parts.Select(p => (p.LayerId!.Value, p.Quantity, p.UnitCost)).ToList());
        Assert.Equal(2.5000m, plan.RowUnitCost);
        Assert.Equal(0m, plan.Uncovered);
        Assert.DoesNotContain(plan.Parts, p => p.LayerId == L3);
    }

    [Fact] // spec 4.4: a quantity exactly equal to all open layers exhausts every one, no shortfall part, nothing uncovered
    public void INV14a_GivenExactQuantity_WhenConsumed_ThenEveryLayerExhaustedAndNoShortfall()
    {
        var plan = Consume(Seal10(), 20m, 9.99m);
        Assert.Equal(3, plan.Parts.Count);
        Assert.All(plan.Parts, p => Assert.NotNull(p.LayerId));
        Assert.Equal(20m, plan.Parts.Sum(p => p.Quantity));
        Assert.Equal(0m, plan.Uncovered);
        Assert.Equal(2.3750m, plan.RowUnitCost); // (20 + 12.5 + 15) / 20 = 2.375
    }

    [Fact] // spec 4.4: one layer of exactly the quantity: one part, the layer's own cost
    public void INV14a_GivenOneLayer_WhenExactlyItsQuantityIssued_ThenOnePartAtItsCost()
    {
        var plan = Consume([(L1, 10m, 2.00m)], 10m, null);
        Assert.Equal([(L1, 10m, 2.00m)], plan.Parts.Select(p => (p.LayerId!.Value, p.Quantity, p.UnitCost)).ToList());
        Assert.Equal(2.0000m, plan.RowUnitCost);
    }

    [Fact] // spec 4.4: any consumed quantity from an unpriced layer makes the row cost null (never zero); a later priced layer alone is priced
    public void INV14a_GivenUnpricedLayer_WhenConsumed_ThenRowCostNull_AndNotTouchedThenPriced()
    {
        var touched = Consume([(L1, 5m, null), (L2, 5m, 2.00m)], 7m, null);
        Assert.Null(touched.RowUnitCost);
        Assert.Equal([(L1, 5m, (decimal?)null), (L2, 2m, 2.00m)], touched.Parts.Select(p => (p.LayerId!.Value, p.Quantity, p.UnitCost)).ToList());

        var untouched = Consume([(L2, 5m, 2.00m), (L1, 5m, null)], 3m, null);
        Assert.Equal(2.0000m, untouched.RowUnitCost);
    }

    [Fact] // INV-14a-AC4 / RS2: 1 unit left at 4.00, an issue of 3 with the last layer cost 4.00: 1 from the layer, 2 uncovered (layer id null) at 4.00, row 4.0000
    public void INV14a_AC4_GivenShortfall_WhenIssuedBeyondLayers_ThenUncoveredPartAtShortfallCost()
    {
        var plan = Consume([(L1, 1m, 4.00m)], 3m, 4.00m);
        Assert.Equal([(L1, 1m, 4.00m)], plan.Parts.Where(p => p.LayerId is not null).Select(p => (p.LayerId!.Value, p.Quantity, p.UnitCost)).ToList());
        var shortfall = Assert.Single(plan.Parts, p => p.LayerId is null);
        Assert.Equal((2m, (decimal?)4.00m), (shortfall.Quantity, shortfall.UnitCost));
        Assert.Equal(2m, plan.Uncovered);
        Assert.Equal(4.0000m, plan.RowUnitCost);
    }

    // Expected red (73a23985): the shortfall slice takes the unpriced last layer's null cost although a fallback of 4.00 was given.
    [Fact] // Run 16 fix review OR54 (FifoMath.cs:34): 1 unit left in an UNPRICED layer, an issue of 3 with a fallback of 4.00: the 2 uncovered are costed at 4.00 (the unpriced layer never unprices the shortfall); the row stays null (one slice is unpriced)
    public void OR54_GivenUnpricedLastLayer_WhenIssuedBeyondLayers_ThenShortfallAtFallbackCost()
    {
        var plan = Consume([(L1, 1m, null)], 3m, 4.00m);
        var shortfall = Assert.Single(plan.Parts, p => p.LayerId is null);
        Assert.Equal((2m, (decimal?)4.00m), (shortfall.Quantity, shortfall.UnitCost));
        Assert.Equal(2m, plan.Uncovered);
        Assert.Null(plan.RowUnitCost);
    }

    [Fact] // RS2: no layers at all and a shortfall cost: everything uncovered at that cost; a null shortfall cost makes the row unpriced
    public void INV14a_AC4_GivenNoLayers_WhenIssued_ThenAllUncovered_AndNullShortfallUnpriced()
    {
        var priced = Consume([], 2m, 4.50m);
        var s = Assert.Single(priced.Parts);
        Assert.Equal(((Guid?)null, 2m, (decimal?)4.50m), (s.LayerId, s.Quantity, s.UnitCost));
        Assert.Equal((4.5000m, 2m), (priced.RowUnitCost!.Value, priced.Uncovered));

        // Disclosed amendment (Run 16 final review OR49, F1879): a shortfall after a consumed layer takes that layer's cost, so the null fallback
        // decides only when no layer is taken: no layers and a null shortfall cost make the row unpriced; one layer at 4.00 then 2 uncovered is 4.0000
        var unpriced = Consume([], 3m, null);
        Assert.Null(unpriced.RowUnitCost);
        Assert.Equal(3m, unpriced.Uncovered);
        var afterLayer = Consume([(L1, 1m, 4.00m)], 3m, null);
        Assert.Equal((4.0000m, 2m), (afterLayer.RowUnitCost!.Value, afterLayer.Uncovered));
    }

    [Theory] // spec 4.4 / StockMath: the weighted row cost is rounded to 4 decimals HALF AWAY from zero (0.00025 -> 0.0003, banker's would give 0.0002)
    [InlineData("0.0002", "0.0003", "0.0003")]
    [InlineData("1.0000", "1.0001", "1.0001")] // 1.00005 -> 1.0001
    [InlineData("2.0000", "2.0003", "2.0002")] // 2.00015 -> 2.0002 (even would also give 2.0002: control)
    public void INV14a_GivenMidpointWeightedCost_WhenRounded_ThenHalfAwayFromZero(string a, string b, string expected)
    {
        var ca = decimal.Parse(a, System.Globalization.CultureInfo.InvariantCulture);
        var cb = decimal.Parse(b, System.Globalization.CultureInfo.InvariantCulture);
        var plan = Consume([(L1, 1m, ca), (L2, 1m, cb)], 2m, null);
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), plan.RowUnitCost);
    }

    [Fact] // spec 4.4: one third splits are rounded, never truncated (3 units: 1 at 1.0000 and 2 at 1.0001 -> 1.000066.. -> 1.0001); fractional base quantities kept exact
    public void INV14a_GivenFractionalQuantities_WhenConsumed_ThenExactSplitAndRoundedRow()
    {
        Assert.Equal(1.0001m, Consume([(L1, 1m, 1.0000m), (L2, 2m, 1.0001m)], 3m, null).RowUnitCost);
        var plan = Consume([(L1, 0.2500m, 8.0000m), (L2, 10m, 9.0000m)], 0.7500m, null);
        Assert.Equal([(L1, 0.2500m, 8.0000m), (L2, 0.5000m, 9.0000m)], plan.Parts.Select(p => (p.LayerId!.Value, p.Quantity, p.UnitCost)).ToList());
        Assert.Equal(8.6667m, plan.RowUnitCost); // (2 + 4.5) / 0.75 = 8.66666..
    }

    [Theory] // U2 (boundary): a quantity of zero or a negative quantity is refused (the ledger never consumes nothing or a negative amount)
    [InlineData("0")]
    [InlineData("-1")]
    public void INV14a_GivenZeroOrNegativeQuantity_WhenConsumed_ThenArgumentException(string q)
    {
        _ = ConsumeMethod(); // red for the right reason while the helper is missing
        Assert.ThrowsAny<ArgumentException>(() => Consume(Seal10(), decimal.Parse(q, System.Globalization.CultureInfo.InvariantCulture), null));
    }

    [Fact] // spec 4.4: the input list is not changed (pure helper; the caller applies the plan under the part_cost lock)
    public void INV14a_GivenLayers_WhenConsumed_ThenInputUnchanged()
    {
        var layers = Seal10();
        var copy = layers.ToList();
        _ = Consume(layers, 12m, null);
        Assert.Equal(copy, layers);
    }
}
