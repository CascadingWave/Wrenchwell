using System.Globalization;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run9;

/// <summary>
/// Run 9 R1a, PEN-08 (verify and test, tag REUSE): exact decimal quantities over the EXISTING stock arithmetic (StockMath, Run 5 M059) and the
/// calculation rounding (CalcMath). Test names pinned by the entry design: TenTimesPointOneLbIsExactlyOne, SixteenOzIsExactlyOneLb,
/// OneOzIsRefusedAsInexactAtScale3, RoundingModesHalfAwayAndHalfEven. The stock code exists, so these tests are EXPECTED TO PASS at once (they
/// add the named evidence SAF-K1-22 found missing); the rounding test pins that the calculation module's half_away_from_zero is the same
/// rounding as StockMath.RoundHalfAway and half_even is banker's rounding (no second implementation that could drift). Base unit lb at scale 3
/// (InventoryBaseline lb, kg, oz scale 3); oz to lb factor 0.062500 held as data (a fixture conversion, nothing seeded, D30). Decimal only.
/// </summary>
public sealed class ExactDecimalTests
{
    private const int LbScale = 3;
    private const decimal OzToLb = 0.062500m;

    [Fact] // PEN-08-AC1: ten receipts of 0.1 lb (base lb, scale 3) sum to exactly 1 (never 0.9999999)
    public void PEN08_AC1_TenTimesPointOneLbIsExactlyOne()
    {
        var onHand = 0m;
        for (var i = 0; i < 10; i++) onHand += StockMath.ToBase(0.1m, 1m, LbScale, allowInexact: false);

        Assert.Equal(1m, onHand);
        Assert.Equal("1.0000", StockMath.RoundHalfAway(onHand, StockMath.QuantityScale).ToString("F4", CultureInfo.InvariantCulture));
        Assert.True(StockMath.FitsScale(onHand, LbScale));
    }

    [Fact] // PEN-08-AC2: 16 oz with factor_to_base 0.062500 converts to exactly 1 lb (no rounding needed, so allowed with allow_inexact_conversion off)
    public void PEN08_AC2_SixteenOzIsExactlyOneLb()
    {
        var lb = StockMath.ToBase(16m, OzToLb, LbScale, allowInexact: false);

        Assert.Equal(1m, lb);
        Assert.Equal("1.0000", lb.ToString("F4", CultureInfo.InvariantCulture));
    }

    [Fact] // PEN-08-AC3 (negative): 1 oz = 0.0625 lb needs 4 decimals at base scale 3: refused 422 conversion_not_exact with the plain message, never rounded silently
    public void PEN08_AC3_OneOzIsRefusedAsInexactAtScale3()
    {
        var ex = Assert.Throws<CodedException>(() => StockMath.ToBase(1m, OzToLb, LbScale, allowInexact: false));

        Assert.Equal(422, ex.Status);
        Assert.Equal("conversion_not_exact", ex.Code);
        Assert.Equal("This quantity does not convert exactly to the base unit of the part (it would need more than 3 decimals).", ex.Message);
    }

    [Fact] // PEN-08-AC3 control: the same 1 oz is accepted when allow_inexact_conversion is on (then rounded half away from zero at scale 3: 0.063)
    public void PEN08_AC3_Control_GivenInexactAllowed_WhenOneOz_ThenRoundedHalfAway()
    {
        Assert.Equal(0.063m, StockMath.ToBase(1m, OzToLb, LbScale, allowInexact: true));
    }

    public static TheoryData<string, int, string, string> RoundingSet() => new()
    {
        // value, scale, half_away_from_zero, half_even (the PEN-08-AC4 pair first)
        { "0.0025", 3, "0.003", "0.002" },
        { "0.0035", 3, "0.004", "0.004" },
        { "-0.0025", 3, "-0.003", "-0.002" },
        { "2.5", 0, "3", "2" },
        { "3.5", 0, "4", "4" },
        { "-2.5", 0, "-3", "-2" },
        { "0.125", 2, "0.13", "0.12" },
        { "0.135", 2, "0.14", "0.14" },
        { "1.00005", 4, "1.0001", "1.0000" },
        { "1.4999", 0, "1", "1" },
        { "0", 2, "0.00", "0.00" },
    };

    [Theory] // PEN-08-AC4: the calculation rounding modes over one input set: half_away_from_zero equals StockMath.RoundHalfAway, half_even equals MidpointRounding.ToEven; formatting keeps the declared scale
    [MemberData(nameof(RoundingSet))]
    public void PEN08_AC4_RoundingModesHalfAwayAndHalfEven(string value, int scale, string halfAway, string halfEven)
    {
        var x = decimal.Parse(value, CultureInfo.InvariantCulture);

        var away = CalcMath.Round(x, scale, CalcRoundingModes.HalfAwayFromZero);
        var even = CalcMath.Round(x, scale, CalcRoundingModes.HalfEven);

        Assert.Equal(StockMath.RoundHalfAway(x, scale), away); // the same rounding as the stock code (no drift between modules)
        Assert.Equal(Math.Round(x, scale, MidpointRounding.ToEven), even);
        Assert.Equal(halfAway, CalcMath.Format(away, scale));
        Assert.Equal(halfEven, CalcMath.Format(even, scale));
    }

    [Theory] // PEN-08-AC4 (negative): an unknown rounding mode is refused (422 at parameter set save), never defaulted
    [InlineData("half_up")]
    [InlineData("")]
    [InlineData("HALF_EVEN")]
    public void PEN08_AC4_GivenUnknownRoundingMode_WhenRounding_ThenRefused(string mode)
    {
        var ex = Assert.Throws<CalcInputException>(() => CalcMath.Round(0.0025m, 3, mode));
        Assert.Equal("rounding", ex.Field);
    }

    [Theory] // D3 / PEN-06-AC3: a decimal string must carry exactly the declared scale ("120.500" at 3); "120.5" and "120.5000" are refused with the plain message
    [InlineData("120.500", true)]
    [InlineData("-2.000", true)]
    [InlineData("120.5", false)]
    [InlineData("120.5000", false)]
    [InlineData("120", false)]
    [InlineData("1.2e2", false)]
    [InlineData("", false)]
    public void PEN08_D3_GivenDecimalText_WhenParsedAtScale3_ThenExactScaleOnly(string raw, bool ok)
    {
        if (ok)
        {
            Assert.Equal(decimal.Parse(raw, CultureInfo.InvariantCulture), CalcMath.ParseDecimal("charge", raw, 3));
            return;
        }

        var ex = Assert.Throws<CalcInputException>(() => CalcMath.ParseDecimal("charge", raw, 3));
        Assert.Equal("Send quantities as text with 3 decimals", ex.Message);
        Assert.Equal("charge", ex.Field);
    }
}
