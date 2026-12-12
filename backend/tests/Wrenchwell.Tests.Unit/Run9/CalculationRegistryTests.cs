using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Tests.Unit.Run9;

/// <summary>
/// Run 9 R1a (QA, red first): the calculation registry (PEN-06-AC1 old version stays callable after a v2, PEN-06-AC9 duplicate registration
/// stops startup naming the duplicate, unknown name answers null so the API can refuse 422 "Unknown calculation"). The registry is built the way
/// DI builds it (an IEnumerable of ICalculation). A test-only v2 stands in for a later release; it lives in this test assembly only (the
/// structural "all implementations live in the Calculations assembly" scan covers product assemblies). Red until CalculationRegistry is built.
/// </summary>
public sealed class CalculationRegistryTests
{
    /// <summary>A stand-in "ratio_annualized" v2 (test only): a released v2 must not change what v1 answers.</summary>
    private sealed class RatioAnnualizedV2Probe : ICalculation
    {
        public string Name => "ratio_annualized";

        public int Version => 2;

        public CalcDescriptor Descriptor { get; } = new RatioAnnualizedV1().Descriptor;

        public IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors) =>
            new Dictionary<string, string> { ["rate_percent"] = "99.99" };
    }

    private static readonly Dictionary<string, string> Ac1Inputs = new()
    {
        ["quantity_added"] = "6.000", ["charge"] = "120.000", ["period_start"] = "2027-01-01", ["period_end"] = "2027-03-15",
    };

    private static readonly Dictionary<string, string> Ac1Params = new() { ["limit"] = "20.00", ["rounding_mode"] = "half_away_from_zero", ["rounding_scale"] = "2" };

    [Fact] // PEN-06 registry: (name, version) resolves the shipped implementation; the three pack-neutral calculations are registered
    public void PEN06_GivenShippedRegistry_WhenFindingByNameAndVersion_ThenShippedImplementation()
    {
        var r = new CalculationRegistry([new RatioAnnualizedV1(), new DifferenceFromReferenceV1(), new RunningTotalV1()]);
        Assert.IsType<RatioAnnualizedV1>(r.Find("ratio_annualized", 1));
        Assert.IsType<DifferenceFromReferenceV1>(r.Find("difference_from_reference", 1));
        Assert.IsType<RunningTotalV1>(r.Find("running_total", 1));
        Assert.Equal(3, r.All.Count);
    }

    [Fact] // PEN-06-AC1: after a v2 is released, v1 is still callable by (name, 1) and still gives "25.00"; no version given resolves the latest (v2)
    public void PEN06_AC1_GivenV2Released_WhenV1Requested_ThenOldVersionStaysCallableAndUnchanged()
    {
        var r = new CalculationRegistry([new RatioAnnualizedV1(), new RatioAnnualizedV2Probe(), new RunningTotalV1()]);
        var v1 = r.Find("ratio_annualized", 1);
        Assert.NotNull(v1);
        Assert.Equal(1, v1!.Version);
        var result = v1.Calculate(new CalcArgs(Ac1Inputs, v1.Descriptor.Inputs), new CalcArgs(Ac1Params, v1.Descriptor.Parameters), []);
        Assert.Equal("25.00", result["rate_percent"]);
        Assert.Equal(2, r.Find("ratio_annualized")!.Version);
        Assert.Equal(2, r.Find("ratio_annualized", 2)!.Version);
    }

    [Theory] // PEN-06-AC9 (negative): an unknown name or an unknown version of a known name resolves nothing (the API refuses 422 "Unknown calculation")
    [InlineData("no_such_calc", null)]
    [InlineData("no_such_calc", 1)]
    [InlineData("ratio_annualized", 7)]
    public void PEN06_AC9_GivenUnknownCalculation_WhenFound_ThenNull(string name, int? version)
    {
        var r = new CalculationRegistry([new RatioAnnualizedV1(), new DifferenceFromReferenceV1(), new RunningTotalV1()]);
        Assert.Null(r.Find(name, version));
    }

    [Fact] // PEN-06-AC9: registering ratio_annualized v1 twice stops startup (the registry refuses to build) with a message naming the duplicate
    public void PEN06_AC9_GivenDuplicateRegistration_WhenRegistryBuilt_ThenStopsNamingDuplicate()
    {
        var ex = Record.Exception(() =>
        {
            var r = new CalculationRegistry([new RatioAnnualizedV1(), new RatioAnnualizedV1(), new RunningTotalV1()]);
            _ = r.All;
        });

        Assert.True(ex is not null and not NotImplementedException, $"a duplicate (name, version) stops the registry when it is built; got {ex?.GetType().Name ?? "no exception"}");
        Assert.Contains("ratio_annualized", ex!.Message, StringComparison.Ordinal);
        Assert.Contains("1", ex.Message, StringComparison.Ordinal);
    }

    [Fact] // control: two versions of one name and two names at one version are not duplicates (the duplicate rule is on the pair)
    public void PEN06_AC9_Control_GivenDistinctPairs_WhenRegistryBuilt_ThenNoError()
    {
        var r = new CalculationRegistry([new RatioAnnualizedV1(), new RatioAnnualizedV2Probe(), new DifferenceFromReferenceV1(), new RunningTotalV1()]);
        Assert.Equal(4, r.All.Count);
        Assert.NotNull(r.Find("difference_from_reference", 1));
    }
}
