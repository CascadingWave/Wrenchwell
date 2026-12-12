using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Tests.Unit.Run9;

/// <summary>
/// Run 9 R1-FIX (QA, red first): the pure-arithmetic review fix items. F7 (RS, compliance figure): within_tolerance of
/// difference_from_reference v1 compares the EXACT absolute difference with the tolerance, while the stored difference stays the rounded
/// one. Red until the fix (today the rounded difference is compared, so 0.014 rounded to 0.01 reads "within").
/// </summary>
public sealed class R1FixUnitTests
{
    private static IReadOnlyDictionary<string, string> Difference(string reading, string reference, string tolerance, string mode, string scale)
    {
        var calc = new DifferenceFromReferenceV1();
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal) { ["reading"] = reading, ["reference"] = reference };
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal) { ["tolerance"] = tolerance, ["rounding_mode"] = mode, ["rounding_scale"] = scale };
        return calc.Calculate(new CalcArgs(inputs, calc.Descriptor.Inputs), new CalcArgs(parameters, calc.Descriptor.Parameters), []);
    }

    [Fact] // R1FIX F7: reading 10.014, reference 10.000, tolerance 0.01, scale 2 half_even: the difference shown is "0.01" (rounded) but within_tolerance is "false" (|0.014| > 0.01)
    public void R1FIX_F7_GivenDifferenceJustOverToleranceThatRoundsToIt_WhenCalculated_ThenRoundedDifferenceAndNotWithin()
    {
        var r = Difference("10.014", "10.000", "0.01", "half_even", "2");
        Assert.Equal("0.01", r["difference"]);
        Assert.Equal("false", r["within_tolerance"]);
    }

    [Fact] // R1FIX F7 control: exactly on the tolerance (10.010) is within ("0.01", "true"); a negative difference uses its absolute value (9.986: "-0.01", "false")
    public void R1FIX_F7_Control_GivenExactlyOnToleranceOrNegative_WhenCalculated_ThenAbsoluteExactComparison()
    {
        var on = Difference("10.010", "10.000", "0.01", "half_even", "2");
        Assert.Equal("0.01", on["difference"]);
        Assert.Equal("true", on["within_tolerance"]);
        var below = Difference("9.986", "10.000", "0.01", "half_even", "2");
        Assert.Equal("-0.01", below["difference"]);
        Assert.Equal("false", below["within_tolerance"]);
    }
}
