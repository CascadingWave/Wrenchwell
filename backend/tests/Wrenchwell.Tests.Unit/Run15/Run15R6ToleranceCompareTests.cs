using System.Globalization;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run15;

/// <summary>
/// Run 15 R6 (QA, red first): the calculation registry entry tolerance_compare v1 (FDA-27; spec 3.5; PD26 "deterministic, formula shown, rounding
/// rule as DATA marked unverified"; RC8). The class is found BY TYPE NAME (Wrenchwell.Modules.Calculations.ToleranceCompareV1) through the unchanged
/// Run 9 contract ICalculation.Calculate(CalcArgs inputs, CalcArgs parameters, priors), so this file compiles before it exists. Decimal only.
/// QA decisions (each lives here once; the Developer builds to them or raises them at Gate 4):
/// V1. Inputs: reading, reference, tolerance_value (decimal strings at scale 6), tolerance_mode (text: absolute | percent_of_reading |
///     percent_of_span, NO default), span (decimal scale 6, Required false). Parameters: compare_rounding (exact | round_half_away |
///     round_half_even), rounding_scale (integer 0..12). Results: difference (signed), abs_difference, limit, within_tolerance ("true"/"false"),
///     formula_text.
/// V2. Exact results are formatted at scale 12 ("0.511500000000"). With compare_rounding exact the difference is reading - reference unrounded.
/// V3. AMBIGUITY RESOLVED BY THE VECTORS (spec 3.5 steps 2 and 4 disagree with vectors 11 and 12): the comparison uses the difference AFTER the
///     rounding set (difference_cmp), against the exact limit; that is the only reading under which vector 11 (round_half_away, scale 1: 0.05 rounds
///     to 0.1 > 0.05) is false and vector 12 (exact) is true. The golden file is the spreadsheet (FDA-27-AC1); raised at Gate 4.
/// V4. A refusal is a CalcInputException (a 422 at the API) whose Field names the input: span (percent_of_span with no span or span &lt;= 0),
///     tolerance_value (negative; a percentage above 100 or with more than 4 decimals), tolerance_mode (missing or unknown), reading / reference
///     (not at scale 6, CalcArgs).
/// V5. The rounding rule is DATA: the food content parameter set food.calibration.tolerance_compare ships compare_rounding "exact" and
///     rounding_scale "6" with a citation saying unverified; the content calculation_test_vectors for tolerance_compare (status draft) pass.
/// </summary>
public sealed class Run15R6ToleranceCompareTests
{
    private const string TypeName = "Wrenchwell.Modules.Calculations.ToleranceCompareV1";

    private static ICalculation Calc()
    {
        var t = typeof(RatioAnnualizedV1).Assembly.GetType(TypeName);
        Assert.True(t is not null, $"spec 3.5: the class {TypeName} exists");
        Assert.True(typeof(ICalculation).IsAssignableFrom(t), "ToleranceCompareV1 implements ICalculation");
        return (ICalculation)Activator.CreateInstance(t!)!;
    }

    private static IReadOnlyDictionary<string, string> Eval(ICalculation calc, Dictionary<string, string> inputs, string rounding = "exact", string scale = "6") =>
        calc.Calculate(new CalcArgs(inputs, calc.Descriptor.Inputs),
            new CalcArgs(new Dictionary<string, string> { ["compare_rounding"] = rounding, ["rounding_scale"] = scale }, calc.Descriptor.Parameters), []);

    private static Dictionary<string, string> In(string mode, string reading, string reference, string tolerance, string? span = null)
    {
        var d = new Dictionary<string, string> { ["tolerance_mode"] = mode, ["reading"] = reading, ["reference"] = reference, ["tolerance_value"] = tolerance };
        if (span is not null) d["span"] = span;
        return d;
    }

    private static decimal D(string s) => decimal.Parse(s, CultureInfo.InvariantCulture);

    // ============================================================================ golden vectors (spec 3.5, FDA-27-AC1)

    public static TheoryData<string, string, string, string, string, string?, string, string, string> Vectors() => new()
    {
        { "v1", "absolute", "100.300000", "100.000000", "0.500000", null, "0.300000000000", "0.500000000000", "true" },
        { "v2_boundary", "absolute", "100.500000", "100.000000", "0.500000", null, "0.500000000000", "0.500000000000", "true" },
        { "v3", "absolute", "100.500001", "100.000000", "0.500000", null, "0.500001000000", "0.500000000000", "false" },
        { "v4_negative", "absolute", "99.600000", "100.000000", "0.500000", null, "-0.400000000000", "0.500000000000", "true" },
        { "v5", "percent_of_reading", "100.400000", "100.000000", "0.500000", null, "0.400000000000", "0.502000000000", "true" },
        { "v6", "percent_of_reading", "102.300000", "100.000000", "0.500000", null, "2.300000000000", "0.511500000000", "false" },
        { "v7_zero", "percent_of_reading", "0.000000", "0.000000", "0.500000", null, "0.000000000000", "0.000000000000", "true" },
        { "v8", "percent_of_span", "50.300000", "50.000000", "0.200000", "200.000000", "0.300000000000", "0.400000000000", "true" },
        { "v9", "percent_of_span", "50.500000", "50.000000", "0.200000", "200.000000", "0.500000000000", "0.400000000000", "false" },
        { "v12_exact", "absolute", "100.050000", "100.000000", "0.050000", null, "0.050000000000", "0.050000000000", "true" },
    };

    [Theory] // FDA-27-AC1 / spec 3.5 vectors 1-9, 12: with compare_rounding exact the difference, the limit (scale 12) and within_tolerance equal the spreadsheet; the boundary is inclusive; percent of reading is judged on the reading
    [MemberData(nameof(Vectors))]
    public void FDA27_AC1_GivenGoldenVector_WhenCalculatedExact_ThenSpreadsheetResults(string id, string mode, string reading, string reference, string tolerance, string? span,
        string difference, string limit, string within)
    {
        var r = Eval(Calc(), In(mode, reading, reference, tolerance, span));
        Assert.True(difference == r["difference"], $"{id}: difference {r["difference"]}");
        Assert.True(limit == r["limit"], $"{id}: limit {r["limit"]}");
        Assert.True(within == r["within_tolerance"], $"{id}: within_tolerance {r["within_tolerance"]}");
        Assert.Equal(Math.Abs(D(difference)), D(r["abs_difference"]));
    }

    // Run 15 R6 (disclosed amendment, F1684): the Developer ruled the comparison EXACT (spec 3.5 steps 2 and 4, M276 ck_calibration_point_run_limits):
    // the rounding rule (data, unverified) applies to the displayed difference only. Spec vectors 11 and 12 (a rounded comparison) become the exact
    // outcome plus a display-rounding assertion at scale 1, and a non-exact compare_rounding is refused naming the parameter.
    [Fact] // FDA-27 / spec 3.5 vectors 11 and 12 (F1684): the same inputs at rounding scale 1 are judged on the EXACT difference (inside, boundary inclusive); the displayed difference at 1 decimal (0.1) is shown in the formula text only
    public void FDA27_V11_GivenRoundingScale1_WhenCalculated_ThenExactVerdictAndDisplayRounded()
    {
        var r = Eval(Calc(), In("absolute", "100.050000", "100.000000", "0.050000"), "exact", "1");
        Assert.Equal("0.050000000000", r["difference"]);
        Assert.Equal("0.050000000000", r["limit"]);
        Assert.Equal("true", r["within_tolerance"]);
        Assert.Contains("shown at 1 decimals: 0.1", r["formula_text"], StringComparison.Ordinal);
    }

    [Theory] // F1684: a compare_rounding other than exact (a rounded comparison) is refused naming compare_rounding, never silently applied
    [InlineData("round_half_away")]
    [InlineData("round_half_even")]
    public void FDA27_V11_GivenNonExactCompareRounding_WhenCalculated_ThenRefused(string rounding)
    {
        var ex = Record.Exception(() => Eval(Calc(), In("absolute", "100.050000", "100.000000", "0.050000"), rounding, "1"));
        Assert.True(ex is CalcInputException { Field: "compare_rounding" }, $"{rounding}: {ex?.GetType().Name} {(ex as CalcInputException)?.Field}");
    }

    // ============================================================================ refusals (V4, FDA-27-AC3)

    public static TheoryData<string, Dictionary<string, string>, string> Refusals() => new()
    {
        { "v10_span_zero", In("percent_of_span", "50.300000", "50.000000", "0.200000", "0.000000"), "span" },
        { "span_missing", In("percent_of_span", "50.300000", "50.000000", "0.200000"), "span" },
        { "span_negative", In("percent_of_span", "50.300000", "50.000000", "0.200000", "-1.000000"), "span" },
        { "tolerance_negative", In("absolute", "100.200000", "100.000000", "-0.500000"), "tolerance_value" },
        { "percent_over_100", In("percent_of_reading", "100.200000", "100.000000", "120.000000"), "tolerance_value" },
        { "percent_five_decimals", In("percent_of_reading", "100.200000", "100.000000", "0.123450"), "tolerance_value" },
        { "mode_unknown", In("percent_of_nominal", "100.200000", "100.000000", "0.500000"), "tolerance_mode" },
        { "reading_scale", In("absolute", "100.2", "100.000000", "0.500000"), "reading" },
    };

    [Theory] // FDA-27-AC3 / spec 3.5 step 5 (V4): each bad input is a CalcInputException naming its field, never a silent result or a DivideByZeroException
    [MemberData(nameof(Refusals))]
    public void FDA27_AC3_GivenBadInput_WhenCalculated_ThenCalcInputExceptionNamingField(string id, Dictionary<string, string> inputs, string field)
    {
        var calc = Calc();
        var ex = Record.Exception(() => Eval(calc, inputs));
        Assert.True(ex is CalcInputException c && c.Field == field, $"{id}: expected CalcInputException({field}), got {ex?.GetType().Name} {(ex as CalcInputException)?.Field} {ex?.Message}");
    }

    [Fact] // FDA-27-AC3 (no default mode): an input set without tolerance_mode is refused naming tolerance_mode (the descriptor declares it required, never defaulted)
    public void FDA27_AC3_GivenNoMode_WhenCalculated_ThenRefusedNamingMode()
    {
        var calc = Calc();
        var inputs = In("absolute", "100.200000", "100.000000", "0.500000");
        inputs.Remove("tolerance_mode");
        var ex = Record.Exception(() => Eval(calc, inputs));
        Assert.True(ex is CalcInputException { Field: "tolerance_mode" }, $"no mode: {ex?.GetType().Name} {(ex as CalcInputException)?.Field}");
        Assert.True(calc.Descriptor.Inputs.Single(f => f.Name == "tolerance_mode").Required, "tolerance_mode is a required input");
        Assert.False(calc.Descriptor.Inputs.Single(f => f.Name == "span").Required, "span is optional (percent_of_span only)");
    }

    [Fact] // spec 3.5 rounding parameter: an unknown compare_rounding or a rounding_scale outside 0..12 is refused naming the parameter
    public void FDA27_GivenBadRoundingParameter_WhenCalculated_ThenRefused()
    {
        var calc = Calc();
        var inputs = In("absolute", "100.200000", "100.000000", "0.500000");
        Assert.True(Record.Exception(() => Eval(calc, inputs, "banker")) is CalcInputException { Field: "compare_rounding" }, "unknown compare_rounding");
        Assert.True(Record.Exception(() => Eval(calc, inputs, "round_half_away", "13")) is CalcInputException { Field: "rounding_scale" }, "rounding_scale 13");
    }

    // ============================================================================ descriptor, determinism, formula (PD26)

    [Fact] // spec 3.5: name tolerance_compare version 1; the declared inputs, parameters and results; a citation saying the tolerance is the customer's
    public void FDA27_GivenDescriptor_ThenNameVersionAndFields()
    {
        var calc = Calc();
        Assert.Equal("tolerance_compare|1", calc.Name + "|" + calc.Version);
        Assert.Equal(new[] { "reading", "reference", "span", "tolerance_mode", "tolerance_value" }, calc.Descriptor.Inputs.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "compare_rounding", "rounding_scale" }, calc.Descriptor.Parameters.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "abs_difference", "difference", "formula_text", "limit", "within_tolerance" }, calc.Descriptor.Results.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Contains("customer", calc.Descriptor.Citation, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(6, calc.Descriptor.Inputs.Single(f => f.Name == "reading").Scale);
    }

    [Fact] // PD26 deterministic: the same inputs give identical results on a fresh instance and under another culture (de-DE); the formula text uses invariant decimals and names the mode, the difference, the limit and the verdict
    public void FDA27_AC4_GivenSameInputs_WhenCalculatedTwiceAndInAnotherCulture_ThenIdenticalAndInvariantFormula()
    {
        var inputs = In("percent_of_reading", "102.300000", "100.000000", "0.500000");
        var first = Eval(Calc(), inputs);
        var culture = CultureInfo.CurrentCulture;
        try
        {
            // Run 15 R6 (Developer F1688): the unit project runs globalization-invariant, so de-DE cannot be created; a cloned invariant
            // culture with a comma decimal separator and a dot group separator gives the same determinism proof
            var commaCulture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            commaCulture.NumberFormat.NumberDecimalSeparator = ",";
            commaCulture.NumberFormat.NumberGroupSeparator = ".";
            CultureInfo.CurrentCulture = commaCulture;
            CultureInfo.CurrentUICulture = commaCulture;
            var second = Eval(Calc(), inputs);
            Assert.Equal(first.OrderBy(k => k.Key, StringComparer.Ordinal), second.OrderBy(k => k.Key, StringComparer.Ordinal));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }

        var formula = first["formula_text"];
        foreach (var part in new[] { "percent_of_reading", "102.300000", "100.000000", "2.300000000000", "0.511500000000", "false" })
            Assert.Contains(part, formula, StringComparison.Ordinal);
        Assert.DoesNotContain("2,3", formula, StringComparison.Ordinal);
    }

    [Fact] // control: the vector comparison bites (an altered expected limit is not the computed one)
    public void Control_GivenAlteredLimit_WhenCompared_ThenDiffers()
    {
        var r = Eval(Calc(), In("percent_of_reading", "102.300000", "100.000000", "0.500000"));
        Assert.NotEqual("0.511500", r["limit"]); // scale is part of the value
        Assert.Equal("0.511500000000", r["limit"]);
    }

    // ============================================================================ the rounding rule is data (V5)

    private static JsonObject FoodContent()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, "backend", "src", "Wrenchwell.Packs.Content", "food", "food.pack.json");
            if (File.Exists(p)) return (JsonNode.Parse(File.ReadAllText(p))!["content"] as JsonObject)!;
        }

        Assert.Fail("the shipped food.pack.json is found above the test output folder");
        return null!;
    }

    private static JsonObject[] Items(JsonObject content, string key) => content[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    [Fact] // V5 / PD26: the food parameter set food.calibration.tolerance_compare names calculation tolerance_compare v1, compare_rounding "exact", rounding_scale "6", approver verb inventory.edit and an unverified citation; run with those parameters, vector 12 is inside
    public void FDA27_GivenShippedParameterSet_WhenRead_ThenRoundingIsDataAndExact()
    {
        var set = Items(FoodContent(), "calculation_parameter_sets").FirstOrDefault(s => (string?)s["code"] == "food.calibration.tolerance_compare");
        Assert.True(set is not null, "the food content carries calculation_parameter_sets food.calibration.tolerance_compare");
        Assert.Equal("tolerance_compare|1", (string?)set!["calculation"] + "|" + (int?)set["calculation_version"]);
        var p = (set["parameters"] as JsonObject)!;
        Assert.Equal("exact|6", (string?)p["compare_rounding"] + "|" + (string?)p["rounding_scale"]);
        Assert.Contains("unverified", (string?)set["citation"] ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        var r = Eval(Calc(), In("absolute", "100.050000", "100.000000", "0.050000"), (string)p["compare_rounding"]!, (string)p["rounding_scale"]!);
        Assert.Equal("true", r["within_tolerance"]);
    }

    [Fact] // V5 / spec 3.1: the content calculation_test_vectors for tolerance_compare (at least the 12 of spec 3.5, status draft) each give their expected values through the class (an expected key absent from the vector is not compared)
    public void FDA27_GivenContentVectors_WhenRunThroughTheClass_ThenExpectedValues()
    {
        var calc = Calc();
        var vectors = Items(FoodContent(), "calculation_test_vectors").Where(v => (string?)v["calculation"] == "tolerance_compare").ToList();
        Assert.True(vectors.Count >= 12, $"the 12 golden vectors ship as content, found {vectors.Count}");
        foreach (var v in vectors)
        {
            Assert.Equal("draft", (string?)v["status"]);
            var inputs = (v["inputs"] as JsonObject)!.ToDictionary(k => k.Key, k => (string)k.Value!);
            var parameters = (v["parameters"] as JsonObject)!.ToDictionary(k => k.Key, k => (string)k.Value!);
            var expected = v["expected"] as JsonObject;
            var ex = Record.Exception(() => calc.Calculate(new CalcArgs(inputs, calc.Descriptor.Inputs), new CalcArgs(parameters, calc.Descriptor.Parameters), []));
            if (expected is null || expected["error"] is not null)
            {
                Assert.True(ex is CalcInputException, $"{(string?)v["code"]}: a refusal vector refuses");
                continue;
            }

            Assert.True(ex is null, $"{(string?)v["code"]}: {ex?.Message}");
            var r = calc.Calculate(new CalcArgs(inputs, calc.Descriptor.Inputs), new CalcArgs(parameters, calc.Descriptor.Parameters), []);
            foreach (var e in expected) Assert.True((string?)e.Value == r[e.Key], $"{(string?)v["code"]}: {e.Key} expected {(string?)e.Value}, got {r[e.Key]}");
        }
    }

    // ============================================================================ manifest key (spec 3.2)

    [Fact] // spec 3.2: calibration_profile is a declared manifest key (a pack file carrying it is not refused as unknown)
    public void FDA24_GivenManifestKeys_ThenCalibrationProfileDeclared() =>
        Assert.Contains("calibration_profile", PackManifestKeys.Declared);
}
