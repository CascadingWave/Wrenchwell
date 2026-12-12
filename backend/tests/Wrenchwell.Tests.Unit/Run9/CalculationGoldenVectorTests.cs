using System.Globalization;
using System.Text.Json;
using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Tests.Unit.Run9;

/// <summary>
/// Run 9 R1a (QA, red first): golden vectors per released calculation version (PEN-06-AC1 "the golden vector file for v1 still passes",
/// PEN-08-AC4 rounding per parameter set, PEN-09-AC1 series arithmetic). The vectors are DATA FILES (Run9/Data/calc_&lt;name&gt;_v&lt;n&gt;.json,
/// copied to the output): a changed row is a changed calculation, which D2 forbids for a released version. Each case is evaluated against the
/// shipped implementation with the contract types (CalcArgs over the descriptor's declared fields); an "error" case expects a
/// CalcInputException (a 422 at the API) and never a DivideByZeroException or a silent result. Synthetic values only; no float or double.
/// Red until the Developer implements Calculate (today: NotImplementedException).
/// </summary>
public sealed class CalculationGoldenVectorTests
{
    private static readonly ICalculation[] Shipped = [new RatioAnnualizedV1(), new DifferenceFromReferenceV1(), new RunningTotalV1()];

    // Run 14 R2 (F1328, RR10; disclosed amendment of a Run 9 test): the leak-rate calculations and the seasonal check keep their test vectors in the
    // pack content (content.calculation_test_vectors, run by Run14/RefrigerantR2CalculationTests on every build), not in a Run9/Data file; they are
    // excluded from the one-file-per-version scan only. The rule for every other calculation is unchanged.
    private static readonly HashSet<string> PackVectored = new(StringComparer.Ordinal) { "leak_rate_annualized", "leak_rate_rolling", "seasonal_variance_check", "leak_rate_annualized_shadow", "leak_rate_rolling_shadow", "chronic_leaker_annual", "chronic_leaker_annual_shadow" /* Run 14 R5 (disclosed, F1440): vectors in the pack content */,
        "tolerance_compare" /* Run 15 R6 (disclosed amendment, F1686): the tolerance_compare vectors live in the food pack content (calculation_test_vectors) */ };

    private static string DataDir => Path.Combine(AppContext.BaseDirectory, "Run9", "Data");

    private static string FileOf(string name, int version) => Path.Combine(DataDir, $"calc_{name}_v{version.ToString(CultureInfo.InvariantCulture)}.json");

    private sealed record Case(string Id, Dictionary<string, string> Inputs, Dictionary<string, string> Parameters, List<CalcPriorRun> Priors,
        Dictionary<string, string>? Results, string? Error);

    private static Dictionary<string, string> Strings(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object ? e.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal) : [];

    private static List<Case> Load(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var list = new List<Case>();
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var priors = new List<CalcPriorRun>();
            if (c.TryGetProperty("priors", out var ps))
            {
                foreach (var p in ps.EnumerateArray())
                {
                    priors.Add(new CalcPriorRun(Guid.CreateVersion7(), DateTimeOffset.Parse(p.GetProperty("occurredAt").GetString()!, CultureInfo.InvariantCulture),
                        Strings(p.GetProperty("inputs")), Strings(p.GetProperty("results"))));
                }
            }

            list.Add(new Case(c.GetProperty("id").GetString()!, Strings(c.GetProperty("inputs")), Strings(c.GetProperty("parameters")), priors,
                c.TryGetProperty("results", out var r) ? Strings(r) : null, c.TryGetProperty("error", out var err) ? err.GetString() : null));
        }

        return list;
    }

    private static ICalculation Calc(string name) => Shipped.Single(c => c.Name == name);

    private static IReadOnlyDictionary<string, string> Evaluate(ICalculation calc, Case c) =>
        calc.Calculate(new CalcArgs(c.Inputs, calc.Descriptor.Inputs), new CalcArgs(c.Parameters, calc.Descriptor.Parameters), c.Priors);

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var calc in Shipped)
        foreach (var c in Load(FileOf(calc.Name, calc.Version)))
            data.Add(calc.Name, c.Id);
        return data;
    }

    // ============================================================================ golden vectors (PEN-06-AC1, PEN-08-AC4, PEN-09-AC1)

    [Theory] // PEN-06-AC1 / PEN-08-AC4 / PEN-09-AC1: every golden vector of every shipped version gives exactly the stored result strings (or the stated refusal)
    [MemberData(nameof(Cases))]
    public void PEN06_AC1_GivenGoldenVector_WhenCalculated_ThenExactStoredResultOrRefusal(string calculation, string caseId)
    {
        var calc = Calc(calculation);
        var c = Load(FileOf(calc.Name, calc.Version)).Single(x => x.Id == caseId);
        if (c.Error is { } expected)
        {
            var ex = Record.Exception(() => Evaluate(calc, c));
            Assert.True(ex is CalcInputException, $"{caseId}: expected a CalcInputException (422), got {ex?.GetType().Name ?? "no exception"}: {ex?.Message}");
            if (expected != "*") Assert.Contains(expected, ex!.Message, StringComparison.Ordinal);
            return;
        }

        var results = Evaluate(calc, c);
        Assert.Equal(c.Results!.OrderBy(k => k.Key, StringComparer.Ordinal), results.OrderBy(k => k.Key, StringComparer.Ordinal));
    }

    [Theory] // PEN-06-AC1 replay equality (unit half): the same inputs, parameters and priors always give the same results, on a fresh instance too (Calculate is pure)
    [MemberData(nameof(Cases))]
    public void PEN06_AC1_GivenGoldenVector_WhenCalculatedTwice_ThenIdenticalResults(string calculation, string caseId)
    {
        var calc = Calc(calculation);
        var c = Load(FileOf(calc.Name, calc.Version)).Single(x => x.Id == caseId);
        if (c.Error is not null) return; // refusals are covered above

        var first = Evaluate(calc, c);
        var fresh = (ICalculation)Activator.CreateInstance(calc.GetType())!;
        var second = Evaluate(fresh, c);
        Assert.Equal(first.OrderBy(k => k.Key, StringComparer.Ordinal), second.OrderBy(k => k.Key, StringComparer.Ordinal));
    }

    [Fact] // PEN-08-AC4: the same unrounded result 0.0025 gives "0.003" with half_away_from_zero and "0.002" with half_even at scale 3 (the rounding rule is parameter data)
    public void PEN08_AC4_GivenUnroundedQuarterThousandth_WhenRoundedByEachMode_ThenThreeAndTwoThousandths()
    {
        var calc = new RatioAnnualizedV1();
        var inputs = new Dictionary<string, string> { ["quantity_added"] = "0.001", ["charge"] = "40.000", ["period_start"] = "2027-01-01", ["period_end"] = "2028-01-01" };
        string Rate(string mode) => calc.Calculate(new CalcArgs(inputs, calc.Descriptor.Inputs),
            new CalcArgs(new Dictionary<string, string> { ["limit"] = "20.000", ["rounding_mode"] = mode, ["rounding_scale"] = "3" }, calc.Descriptor.Parameters), [])["rate_percent"];

        Assert.Equal("0.003", Rate(CalcRoundingModes.HalfAwayFromZero));
        Assert.Equal("0.002", Rate(CalcRoundingModes.HalfEven));
    }

    // ============================================================================ the files themselves (one per shipped version, D2)

    [Fact] // PEN-06-AC1 / D2: every ICalculation in the Calculations assembly has its golden vector file, naming its own name and version, with at least one result case
    public void PEN06_AC1_GivenShippedCalculations_WhenGoldenFilesRead_ThenOneFilePerVersion()
    {
        var types = typeof(RatioAnnualizedV1).Assembly.GetTypes().Where(t => typeof(ICalculation).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false }).ToList();
        Assert.True(types.Count >= 3, $"the three pack-neutral calculations ship (found {types.Count})"); // detector control
        foreach (var t in types)
        {
            var calc = (ICalculation)Activator.CreateInstance(t)!;
            if (PackVectored.Contains(calc.Name)) continue; // F1328: vectors in the pack content
            var file = FileOf(calc.Name, calc.Version);
            Assert.True(File.Exists(file), $"{calc.Name} v{calc.Version}: golden vector file {Path.GetFileName(file)}");
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            Assert.Equal(calc.Name, doc.RootElement.GetProperty("calculation").GetString());
            Assert.Equal(calc.Version, doc.RootElement.GetProperty("version").GetInt32());
            Assert.Contains(Load(file), c => c.Results is not null);
        }
    }

    [Fact] // PEN-06 descriptor: each result case names exactly the declared result fields; inputs and parameters name only declared fields (D3 rounding_mode and rounding_scale are parameters of every calculation)
    public void PEN06_GivenGoldenFiles_WhenComparedToDescriptors_ThenFieldsMatch()
    {
        foreach (var calc in Shipped)
        {
            var declaredResults = calc.Descriptor.Results.Select(f => f.Name).Order(StringComparer.Ordinal).ToList();
            var declaredInputs = calc.Descriptor.Inputs.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            var declaredParams = calc.Descriptor.Parameters.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("rounding_mode", declaredParams);
            Assert.Contains("rounding_scale", declaredParams);
            foreach (var c in Load(FileOf(calc.Name, calc.Version)))
            {
                Assert.All(c.Inputs.Keys, k => Assert.Contains(k, declaredInputs));
                Assert.All(c.Parameters.Keys, k => Assert.Contains(k, declaredParams));
                if (c.Results is not null) Assert.Equal(declaredResults, c.Results.Keys.Order(StringComparer.Ordinal).ToList());
            }
        }
    }

    [Fact] // control: the vector comparison can fail (a changed expected string is not the computed one) - proves the theory is not vacuous
    public void Control_GivenAlteredExpectedResult_WhenCompared_ThenDiffers()
    {
        var calc = new RatioAnnualizedV1();
        var c = Load(FileOf(calc.Name, calc.Version)).Single(x => x.Id == "PEN06_AC1_leak_default_25");
        var results = Evaluate(calc, c);
        Assert.NotEqual("25.0", results["rate_percent"]); // scale is part of the value: "25.0" is not "25.00"
        Assert.Equal("25.00", results["rate_percent"]);
    }

    [Fact] // PEN-09 descriptor: running_total is the series calculation and declares the limit_exceeded event on total (gt limit); ratio_annualized declares it on rate_percent
    public void PEN09_GivenDescriptors_WhenRead_ThenSeriesScopeAndEvents()
    {
        Assert.Equal(CalcSeriesScopes.Series, new RunningTotalV1().Descriptor.SeriesScope);
        Assert.Equal(CalcSeriesScopes.None, new RatioAnnualizedV1().Descriptor.SeriesScope);
        Assert.Contains(new RunningTotalV1().Descriptor.Events, e => e is { EventName: "limit_exceeded", ResultName: "total", Comparison: CalcComparisons.Gt, LimitParameter: "limit" });
        Assert.Contains(new RatioAnnualizedV1().Descriptor.Events, e => e is { EventName: "limit_exceeded", ResultName: "rate_percent", Comparison: CalcComparisons.Gt });
    }
}
