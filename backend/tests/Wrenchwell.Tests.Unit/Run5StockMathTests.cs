using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit;

/// <summary>
/// Run 5 R1a, INV-01-AC5/AC6, INV-10-AC3, INV-11-AC1 and CO-R5-1 (CO-1-AC5): exact decimal stock arithmetic in
/// <see cref="StockMath"/> (build contract r1_design.md section 5; signatures fixed by the Developer's QA brief):
///   RoundHalfAway(x, scale)                                   half away from zero (rule inventory.stock rounding)
///   ToBase(quantity, factorToBase, baseScale, allowInexact)   exact or CodedException 422 conversion_not_exact
///   MovingAverage(qtyBefore, avgBefore, received, price)      rounded to 4, half away; qtyBefore &lt;= 0 or avg null -> price
///   LineCostUsd(qty, unitCost)                                rounded to cents, half away
/// decimal only: no double or float anywhere in these tests either. Red until the Developer creates the class.
/// </summary>
public sealed class Run5StockMathTests
{
    // ------------------------------------------------------------------------------------------- exact decimals (INV-01-AC6, INV-10-AC3, CO-1-AC5)

    [Fact] // INV-01-AC6 / CO-1-AC5: ten conversions of 0.1 lb (factor 1, scale 4) sum to exactly 1.0000
    public void INV01_AC6_GivenTenScoopsOfPointOne_WhenConvertedAndSummed_ThenExactlyOne()
    {
        var sum = 0m;
        for (var i = 0; i < 10; i++) sum += StockMath.ToBase(0.1m, 1m, 4, false);

        Assert.Equal(1.0000m, sum);
        Assert.Equal(0.1m, StockMath.ToBase(0.1m, 1m, 4, false));
    }

    [Fact] // INV-01-AC6: a factor of 0.100000 lb per scoop: ten scoops convert to exactly 1 lb (quantity times factor, no drift)
    public void INV01_AC6_GivenScoopFactorPointOne_WhenTenScoopsConverted_ThenExactlyOnePound()
    {
        Assert.Equal(1.0000m, StockMath.ToBase(10m, 0.100000m, 4, false));
        var sum = 0m;
        for (var i = 0; i < 10; i++) sum += StockMath.ToBase(1m, 0.100000m, 4, false);
        Assert.Equal(1.0000m, sum);
    }

    [Theory] // INV-01-AC5: case-of-12 conversions are exact: 1 case = 12 each, 2 case = 24 each
    [InlineData(1, 12)]
    [InlineData(2, 24)]
    [InlineData(10, 120)]
    public void INV01_AC5_GivenCaseOfTwelve_WhenConverted_ThenExactBaseQuantity(int cases, int expectedEach)
    {
        Assert.Equal((decimal)expectedEach, StockMath.ToBase(cases, 12.000000m, 0, false));
    }

    [Fact] // INV-01-AC5: half a case of 12 into a scale-0 base is 6 (exact, allowed)
    public void INV01_AC5_GivenHalfCase_WhenConvertedToScaleZero_ThenSix()
    {
        Assert.Equal(6m, StockMath.ToBase(0.5m, 12m, 0, false));
    }

    [Theory] // INV-01-AC6 / rule allow_inexact_conversion=false: a result with more decimals than the base unit's scale is refused 422 conversion_not_exact, never silently rounded
    [InlineData("1", "0.083333", 0)]
    [InlineData("1", "0.5", 0)]
    [InlineData("0.12345", "1", 4)]
    [InlineData("3", "0.33333", 4)]
    public void INV01_AC6_GivenInexactConversion_WhenNotAllowed_ThenRefused422ConversionNotExact(string quantity, string factor, int scale)
    {
        var ex = Assert.Throws<CodedException>(() => StockMath.ToBase(decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture),
            decimal.Parse(factor, System.Globalization.CultureInfo.InvariantCulture), scale, false));

        Assert.Equal(422, ex.Status);
        Assert.Equal("conversion_not_exact", ex.Code);
    }

    [Fact] // INV-01-AC5: with inexact conversion allowed by rule data the result is rounded half away from zero at the unit's scale (12 x 0.083333 = 0.999996 -> 1.0000)
    public void INV01_AC5_GivenInexactAllowed_WhenConverted_ThenRoundedHalfAwayAtScale()
    {
        Assert.Equal(1.0000m, StockMath.ToBase(12m, 0.083333m, 4, true));
        Assert.Equal(0m, StockMath.ToBase(1m, 0.083333m, 0, true));
        Assert.Equal(1m, StockMath.ToBase(1m, 0.5m, 0, true)); // 0.5 -> 1 (away from zero, not banker's 0)
    }

    [Fact] // control: an exact result is never refused even with allowInexact false (the refusal is about decimals, not about the factor)
    public void INV01_AC6_GivenExactResult_WhenNotAllowedInexact_ThenNotRefused()
    {
        Assert.Equal(0.25m, StockMath.ToBase(0.5m, 0.5m, 4, false));
        Assert.Equal(7.5m, StockMath.ToBase(2.5m, 3m, 1, false));
    }

    // ------------------------------------------------------------------------------------------- rounding rule (half away from zero, scales 0-4)

    [Theory] // CO-1-AC5 / contract 3 rule inventory.stock rounding=half_away_from_zero, at every unit scale 0..4, positive and negative
    [InlineData("2.5", 0, "3")]
    [InlineData("-2.5", 0, "-3")]
    [InlineData("1.4999", 0, "1")]
    [InlineData("-1.4999", 0, "-1")]
    [InlineData("0.5", 0, "1")]
    [InlineData("-0.5", 0, "-1")]
    [InlineData("2.45", 1, "2.5")]
    [InlineData("-2.45", 1, "-2.5")]
    [InlineData("2.44", 1, "2.4")]
    [InlineData("0.125", 2, "0.13")]
    [InlineData("-0.125", 2, "-0.13")]
    [InlineData("0.135", 2, "0.14")]
    [InlineData("2.0005", 3, "2.001")]
    [InlineData("-2.0005", 3, "-2.001")]
    [InlineData("1.00005", 4, "1.0001")]
    [InlineData("-1.00005", 4, "-1.0001")]
    [InlineData("1.00004", 4, "1")]
    [InlineData("0", 4, "0")]
    public void CO1_AC5_GivenValue_WhenRoundedHalfAway_ThenExpected(string x, int scale, string expected)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal(decimal.Parse(expected, inv), StockMath.RoundHalfAway(decimal.Parse(x, inv), scale));
    }

    // ------------------------------------------------------------------------------------------- moving average (INV-11-AC1, F-14)

    [Fact] // INV-11-AC1: 12 on hand at 2.5000 plus 12 received at 3.5000 -> 3.0000
    public void INV11_AC1_GivenStockAtAverage_WhenReceivedAtNewPrice_ThenWeightedAverage()
    {
        Assert.Equal(3.0000m, StockMath.MovingAverage(12m, 2.5000m, 12m, 3.5000m));
        Assert.Equal(2.5000m, StockMath.MovingAverage(10m, 2m, 5m, 3.5m)); // (20 + 17.5) / 15
    }

    [Fact] // INV-11-AC1: the average is rounded to 4 decimals half away from zero ((1 x 1 + 2 x 2) / 3 = 1.66666.. -> 1.6667)
    public void INV11_AC1_GivenRepeatingAverage_WhenComputed_ThenRoundedToFourHalfAway()
    {
        Assert.Equal(1.6667m, StockMath.MovingAverage(1m, 1m, 2m, 2m));
        Assert.Equal(1.3333m, StockMath.MovingAverage(2m, 1m, 1m, 2m)); // 4 / 3
    }

    [Theory] // INV-11-AC1 / contract 5: nothing (or negative stock) on hand, or no average yet -> the receipt price
    [InlineData("0", "2.0000")]
    [InlineData("-3", "2.0000")]
    [InlineData("-0.0001", "9.9999")]
    public void INV11_AC1_GivenZeroOrNegativeOnHand_WhenReceived_ThenAverageIsPrice(string qtyBefore, string avgBefore)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal(4.1250m, StockMath.MovingAverage(decimal.Parse(qtyBefore, inv), decimal.Parse(avgBefore, inv), 5m, 4.1250m));
    }

    [Fact] // INV-11-AC1: no average yet (first priced receipt after unpriced stock) -> the receipt price
    public void INV11_AC1_GivenNullAverage_WhenReceived_ThenAverageIsPrice()
    {
        Assert.Equal(2.5000m, StockMath.MovingAverage(12m, null, 12m, 2.5000m));
    }

    // ------------------------------------------------------------------------------------------- line cost (cents)

    [Theory] // INV-11-AC2 cost snapshot: quantity x unit cost rounded to cents half away from zero
    [InlineData("3", "2.3333", "7.00")]
    [InlineData("0.5", "0.125", "0.06")]
    [InlineData("0.5", "0.13", "0.07")]
    [InlineData("12", "2.5", "30.00")]
    [InlineData("-5", "2.5", "-12.50")]
    [InlineData("-0.5", "0.13", "-0.07")]
    [InlineData("0", "4.1234", "0")]
    public void INV11_AC2_GivenQuantityAndUnitCost_WhenLineCost_ThenCentsHalfAway(string qty, string unitCost, string expected)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal(decimal.Parse(expected, inv), StockMath.LineCostUsd(decimal.Parse(qty, inv), decimal.Parse(unitCost, inv)));
    }

    // ------------------------------------------------------------------------------------------- audit names (contract 6, coordinator ruling: settings drafted/approved)

    [Fact] // contract 6: the R1 audit names exist as constants with these exact values (registry; the structural test checks shape and use)
    public void Contract6_GivenInventoryEvents_WhenRead_ThenR1NamesHaveRegistryValues()
    {
        Assert.Equal("inventory.part.created", InventoryEvents.PartCreated);
        Assert.Equal("inventory.part.updated", InventoryEvents.PartUpdated);
        Assert.Equal("inventory.part.retired", InventoryEvents.PartRetired);
        Assert.Equal("inventory.part.reactivated", InventoryEvents.PartReactivated);
        Assert.Equal("inventory.stock.received", InventoryEvents.StockReceived);
        Assert.Equal("inventory.stock.adjusted", InventoryEvents.StockAdjusted);
        Assert.Equal("inventory.stock.scrapped", InventoryEvents.StockScrapped);
        Assert.Equal("inventory.stock.reversed", InventoryEvents.StockReversed);
        Assert.Equal("inventory.stock.override", InventoryEvents.StockOverride);
    }
}
