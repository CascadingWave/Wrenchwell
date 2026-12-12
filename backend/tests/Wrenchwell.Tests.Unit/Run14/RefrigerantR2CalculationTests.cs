using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Tests.Unit.Run14;

/// <summary>
/// Run 14 R2 (QA H8, red first): the three leak-rate ICalculation classes of spec 2.6 (REF-12, 13, 18, 19, 20) through the unchanged Run 9
/// contract ICalculation.Calculate(CalcArgs inputs, CalcArgs parameters, priors), CalcArgs built over each class's declared fields. The classes
/// are found BY TYPE NAME in the Calculations assembly (Wrenchwell.Modules.Calculations.LeakRateAnnualizedV1, LeakRateRollingV1,
/// SeasonalVarianceCheckV1), so this file compiles before they exist. Synthetic values only; decimal only (no float or double).
/// QA decisions (each lives here once; the Developer builds to them or raises them at Gate 4):
/// U1. Inputs and parameters are the spec 2.6 names, every value a string. Parameter limit is a decimal of FREE scale (content "10" and the
///     REF-18-AC4 figure "1738.095238095238" both parse), declared Required:false; added_pounds and pounds are decimals of scale 4.
/// U2. "Absent" keys are absent from the result dictionary (never "" and never "0"): rate_percent, rate_percent_exact and exceeds_flag when no
///     rate is computed (spec 2.6 rule 2).
/// U3. Priors are handed in occurred-at order as the engine does; a prior whose input voided is "true" is ignored by every rule.
/// U4. Golden vectors are pack content (F1328): content.calculation_test_vectors of hvac_refrigerant.pack.json, items {code, calculation, version,
///     status "draft", citation, inputs, parameters, priors[{occurredAt, inputs, results}], expected}; an expected value of JSON null means the
///     key is ABSENT; keys not named in expected are not compared (the vector pins what its reviewer checked).
/// U5. window_start of the rolling method is the first COUNTED date (spec 2.6 wins over REF-20-AC4's wording "stored as 2026-01-01"; reported
///     as a spec-accuracy finding). Superseded by F1397 (orchestrator review item R2-6): window_start is the lower bound of the window and the
///     first counted date is earliest_counted_date (REF20_AC4 updated, disclosed).
/// </summary>
public sealed class RefrigerantR2CalculationTests
{
    private const string Annualized = "LeakRateAnnualizedV1";
    private const string Rolling = "LeakRateRollingV1";
    private const string Seasonal = "SeasonalVarianceCheckV1";
    private const string Exempt = "new_installation,post_retrofit,seasonal_variance";

    private static ICalculation Calc(string typeName)
    {
        var t = typeof(RatioAnnualizedV1).Assembly.GetType("Wrenchwell.Modules.Calculations." + typeName);
        Assert.True(t is not null, $"spec 2.6: the class Wrenchwell.Modules.Calculations.{typeName} exists");
        Assert.True(typeof(ICalculation).IsAssignableFrom(t), $"{typeName} implements ICalculation");
        return (ICalculation)Activator.CreateInstance(t!)!;
    }

    private static IReadOnlyDictionary<string, string> Eval(ICalculation calc, Dictionary<string, string> inputs, Dictionary<string, string> parameters, params CalcPriorRun[] priors) =>
        calc.Calculate(new CalcArgs(inputs, calc.Descriptor.Inputs), new CalcArgs(parameters, calc.Descriptor.Parameters), priors);

    private static Dictionary<string, string> AnnParams(params (string K, string? V)[] o) => With(new()
    {
        ["rule_set"] = "84_106", ["limit"] = "10", ["days_per_year"] = "365", ["first_use_date"] = "2026-01-01", ["exempt_reasons"] = Exempt,
        ["exempt_resets_day_count"] = "true", ["exceeds_floor"] = "0", ["rounding_mode"] = CalcRoundingModes.HalfAwayFromZero, ["rounding_scale"] = "2",
    }, o);

    private static Dictionary<string, string> RolParams(params (string K, string? V)[] o) => With(new()
    {
        ["rule_set"] = "84_106", ["limit"] = "20", ["period_days"] = "365", ["first_use_date"] = "2026-01-01", ["window_includes_boundary_day"] = "false",
        ["follow_up_day_included"] = "false", ["exempt_reasons"] = Exempt, ["exempt_counts_in_sum"] = "true", ["exceeds_floor"] = "0",
        ["rounding_mode"] = CalcRoundingModes.HalfAwayFromZero, ["rounding_scale"] = "2",
    }, o);

    private static Dictionary<string, string> SeaParams() => new() { ["window_months"] = "12" };

    /// <summary>An addition's inputs (charge 100.000, rule set 84.106 as the attribute code, comfort cooling, leak_service) with overrides; a null value removes the key.</summary>
    private static Dictionary<string, string> Add(string tx, string lb, string date, params (string K, string? V)[] o) => With(new()
    {
        ["added_pounds"] = lb, ["addition_date"] = date, ["full_charge_pounds"] = "100.000", ["rule_set"] = "rule_84_106", ["category"] = "comfort_cooling",
        ["reason_code"] = "leak_service", ["voided"] = "false", ["transaction_id"] = tx,
    }, o);

    private static Dictionary<string, string> Sea(string tx, string movement, string lb, string date, params (string K, string? V)[] o) => With(new()
    {
        ["movement"] = movement, ["pounds"] = lb, ["movement_date"] = date, ["voided"] = "false", ["transaction_id"] = tx,
    }, o);

    private static Dictionary<string, string> With(Dictionary<string, string> d, (string K, string? V)[] o)
    {
        foreach (var (k, v) in o)
        {
            if (v is null) d.Remove(k);
            else d[k] = v;
        }

        return d;
    }

    private static CalcPriorRun Prior(Dictionary<string, string> inputs, string state = "does_not_exceed", string dateKey = "addition_date", int hour = 15) =>
        new(Guid.CreateVersion7(), DateTimeOffset.Parse(inputs[dateKey] + $"T{hour:00}:00:00Z", CultureInfo.InvariantCulture), inputs,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["state"] = state });

    private static CalcPriorRun SPrior(Dictionary<string, string> inputs, string state) => Prior(inputs, state, "movement_date");

    private static void NoRate(IReadOnlyDictionary<string, string> r, string what)
    {
        foreach (var k in new[] { "rate_percent", "rate_percent_exact", "exceeds_flag" })
            Assert.False(r.ContainsKey(k), $"{what}: no {k} key when no rate is computed (spec 2.6 rule 2; never a zero for missing data): {Show(r)}");
    }

    private static void State(IReadOnlyDictionary<string, string> r, string state, string? reason, string what)
    {
        Assert.True(r.TryGetValue("state", out var s) && s == state, $"{what}: state {state}: {Show(r)}");
        if (reason is not null) Assert.True(r.TryGetValue("state_reason", out var sr) && sr == reason, $"{what}: state_reason {reason}: {Show(r)}");
    }

    private static string Show(IReadOnlyDictionary<string, string> r) => string.Join(", ", r.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}={k.Value}"));

    private static string R(IReadOnlyDictionary<string, string> r, string key)
    {
        Assert.True(r.TryGetValue(key, out var v), $"result key {key}: {Show(r)}");
        return v!;
    }

    // ================================================================================================ descriptors (spec 2.6, RR7)

    public static TheoryData<string, string> Names() => new() { { Annualized, "leak_rate_annualized" }, { Rolling, "leak_rate_rolling" }, { Seasonal, "seasonal_variance_check" } };

    [Theory] // REF-18 / spec 2.6: name and version 1, series scope; leak-rate classes declare exactly the event limit_exceeded on exceeds_flag Gt exceeds_floor; the seasonal check declares none; no window_days parameter (RR7)
    [MemberData(nameof(Names))]
    public void REF18_AC1_GivenClass_WhenDescriptorRead_ThenNameVersionSeriesAndEvent(string type, string name)
    {
        var c = Calc(type);
        Assert.Equal(name, c.Name);
        Assert.Equal(1, c.Version);
        Assert.Equal(CalcSeriesScopes.Series, c.Descriptor.SeriesScope);
        Assert.DoesNotContain(c.Descriptor.Parameters, p => p.Name == "window_days");
        if (type == Seasonal)
        {
            Assert.Empty(c.Descriptor.Events);
            Assert.Contains(c.Descriptor.Parameters, p => p.Name == "window_months" && p.Type == CalcValueTypes.Integer);
            Assert.Contains(c.Descriptor.Inputs, f => f.Name == "pounds" && f.Type == CalcValueTypes.Decimal && f.Scale == 4);
            Assert.Contains(c.Descriptor.Inputs, f => f.Name == "confirmed_season_change" && !f.Required);
            return;
        }

        var ev = Assert.Single(c.Descriptor.Events);
        Assert.Equal(new CalcEventSpec("limit_exceeded", "exceeds_flag", CalcComparisons.Gt, "exceeds_floor"), ev);
        Assert.Contains(c.Descriptor.Inputs, f => f.Name == "added_pounds" && f.Type == CalcValueTypes.Decimal && f.Scale == 4);
        Assert.Contains(c.Descriptor.Inputs, f => f.Name == "full_charge_pounds" && f.Type == CalcValueTypes.Text);
        foreach (var opt in new[] { "voided", "reason_code_requested" }) Assert.Contains(c.Descriptor.Inputs, f => f.Name == opt && !f.Required);
        Assert.Contains(c.Descriptor.Parameters, p => p.Name == "limit" && p.Type == CalcValueTypes.Decimal && !p.Required && p.Scale is null);
        Assert.Contains(c.Descriptor.Parameters, p => p.Name == "exceeds_floor");
        Assert.Contains(c.Descriptor.Inputs, f => f.Name == (type == Annualized ? "service_event_ref" : "window_start_override") && !f.Required);
    }

    // ================================================================================================ leak_rate_annualized (REF-19)

    [Fact] // REF-19-AC1: 3 lb on 1 January then 15 lb 60 days later on 100.000 lb: steps 0.150000000000, 0.164383561644, 91.250000000000, rate 91.25, days_used 60, exceeds
    public void REF19_AC1_GivenSixtyDays_WhenAnnualized_ThenNinetyOnePointTwoFive()
    {
        var r = Eval(Calc(Annualized), Add("t2", "15.0000", "2027-03-02"), AnnParams(), Prior(Add("t1", "3.0000", "2027-01-01")));
        State(r, "exceeds", null, "60 days");
        Assert.Equal("0.150000000000", R(r, "step1_ratio"));
        Assert.Equal("0.164383561644", R(r, "step2_year_fraction"));
        Assert.Equal("91.250000000000", R(r, "step4_percent"));
        Assert.Equal("91.25", R(r, "rate_percent"));
        Assert.Equal("91.250000000000", R(r, "rate_percent_exact"));
        Assert.Equal("60", R(r, "days_used"));
        Assert.Equal("1", R(r, "exceeds_flag"));
    }

    [Fact] // REF-19-AC2: 400 days since the last addition is capped at 365: 10.00, exact 10.000000000000, does_not_exceed (equal to the limit 10 is not over)
    public void REF19_AC2_GivenFourHundredDays_WhenAnnualized_ThenCappedAndEqualDoesNotExceed()
    {
        var r = Eval(Calc(Annualized), Add("t2", "10.0000", "2027-03-08"), AnnParams(), Prior(Add("t1", "3.0000", "2026-02-01")));
        State(r, "does_not_exceed", null, "400 days");
        Assert.Equal("400", R(r, "days_since_last_addition"));
        Assert.Equal("365", R(r, "days_used"));
        Assert.Equal("10.00", R(r, "rate_percent"));
        Assert.Equal("10.000000000000", R(r, "rate_percent_exact"));
        Assert.Equal("0", R(r, "exceeds_flag"));
    }

    [Fact] // REF-19-AC3: first use (no prior on or after first_use_date): days_since blank, days_used 365, 6.00; an addition dated 2025-12-20 is not_required / before_effective_date with no rate
    public void REF19_AC3_GivenFirstUseAndBeforeEffectiveDate_WhenAnnualized_ThenYearOrNotRequired()
    {
        var calc = Calc(Annualized);
        var r = Eval(calc, Add("t1", "6.0000", "2027-05-10"), AnnParams(), Prior(Add("t0", "2.0000", "2025-12-15")));
        State(r, "does_not_exceed", null, "first use");
        Assert.True(!r.ContainsKey("days_since_last_addition") || r["days_since_last_addition"] == string.Empty, "days_since_last_addition is blank on first use: " + Show(r));
        Assert.Equal("365", R(r, "days_used"));
        Assert.Equal("6.00", R(r, "rate_percent"));
        var before = Eval(calc, Add("t2", "6.0000", "2025-12-20"), AnnParams());
        State(before, "not_required", "before_effective_date", "before first_use_date");
        NoRate(before, "before first_use_date");
    }

    [Fact] // REF-19-AC4: same day gives needs_review / same_day_addition with no rate; the first row alone is 30.42; grouped by service_event_ref the second carries 9.0000 lb over 60 days, 54.75, exceeds
    public void REF19_AC4_GivenSameDayAdditions_WhenAnnualized_ThenNeedsReviewThenGrouped()
    {
        var calc = Calc(Annualized);
        var p0 = Prior(Add("t0", "3.0000", "2027-04-02"));
        var first = Eval(calc, Add("t1", "5.0000", "2027-06-01"), AnnParams(), p0);
        Assert.Equal("30.42", R(first, "rate_percent"));
        var p1 = Prior(Add("t1", "5.0000", "2027-06-01"), "exceeds", hour: 13);
        var second = Eval(calc, Add("t2", "4.0000", "2027-06-01"), AnnParams(), p0, p1);
        State(second, "needs_review", "same_day_addition", "same day");
        NoRate(second, "same day");
        var grouped = Eval(calc, Add("t3", "4.0000", "2027-06-01", ("service_event_ref", "t1")), AnnParams(), p0, p1, Prior(Add("t2", "4.0000", "2027-06-01", ("voided", "true")), "not_required", hour: 20));
        State(grouped, "exceeds", null, "grouped");
        Assert.Equal("9.0000", R(grouped, "added_total_pounds"));
        Assert.Equal("60", R(grouped, "days_used"));
        Assert.Equal("54.75", R(grouped, "rate_percent"));
    }

    [Fact] // REF-19 / spec 2.6: a prior dated after the addition (negative day count) is needs_review / out_of_order with no rate
    public void REF19_AC4_GivenPriorDatedLater_WhenAnnualized_ThenOutOfOrder()
    {
        var r = Eval(Calc(Annualized), Add("t2", "2.0000", "2027-03-01"), AnnParams(), Prior(Add("t1", "2.0000", "2027-03-05")));
        State(r, "needs_review", "out_of_order", "prior later by date");
        NoRate(r, "out of order");
    }

    [Theory] // REF-19-AC5: an exempt prior (new_installation 20 lb on 1 May) resets the count by default (30 days, 36.50) and not when exempt_resets_day_count is false (150 days, 7.30)
    [InlineData("true", "30", "36.50")]
    [InlineData("false", "150", "7.30")]
    public void REF19_AC5_GivenExemptPrior_WhenAnnualized_ThenDayCountFollowsFlag(string resets, string days, string rate)
    {
        var r = Eval(Calc(Annualized), Add("t3", "3.0000", "2027-05-31"), AnnParams(("exempt_resets_day_count", resets)),
            Prior(Add("t1", "4.0000", "2027-01-01")), Prior(Add("t2", "20.0000", "2027-05-01", ("reason_code", "new_installation")), "not_required"));
        Assert.Equal(days, R(r, "days_used"));
        Assert.Equal(rate, R(r, "rate_percent"));
    }

    [Fact] // REF-19-AC6: a late 6 lb dated 14 days after the first gives 156.43; the restated 1 March run (priors 1 and 15 February) has 14 days and 104.29
    public void REF19_AC6_GivenBackDatedEntry_WhenAnnualized_ThenRestatedInOccurredOrder()
    {
        var calc = Calc(Annualized);
        var p1 = Prior(Add("t1", "5.0000", "2027-02-01"));
        Assert.Equal("156.43", R(Eval(calc, Add("t3", "6.0000", "2027-02-15"), AnnParams(), p1), "rate_percent"));
        var restated = Eval(calc, Add("t2", "4.0000", "2027-03-01"), AnnParams(), p1, Prior(Add("t3", "6.0000", "2027-02-15"), "exceeds"));
        Assert.Equal("14", R(restated, "days_used"));
        Assert.Equal("104.29", R(restated, "rate_percent"));
    }

    public static TheoryData<string, string, string, string> UnknownCases() => new()
    {
        { "full_charge_pounds", "unknown", "unknown", "full_charge_missing" },
        { "full_charge_pounds", "0.000", "unknown", "full_charge_not_positive" },
        { "category", "unknown", "unknown", "category_missing" },
        { "rule_set", "undetermined", "unknown", "rule_set_missing" },
        { "rule_set", "", "unknown", "rule_set_missing" },
        { "rule_set", "none", "not_required", "rule_set_none" },
        { "voided", "true", "not_required", "voided_by_reversal" },
        { "reason_code", "new_installation", "not_required", "exempt_reason" },
    };

    [Theory] // REF-19-AC7 / REF-12-AC1 / REF-12-AC4 / REF-20-AC7: unknown and not-required inputs are RESULT states (never a CalcInputException), no rate keys, for both leak-rate methods
    [MemberData(nameof(UnknownCases))]
    public void REF19_AC7_GivenMissingOrExemptInput_WhenCalculated_ThenResultStateNoRate(string key, string value, string state, string reason)
    {
        foreach (var type in new[] { Annualized, Rolling })
        {
            var r = Eval(Calc(type), Add("t1", "8.0000", "2027-03-01", (key, value)), type == Annualized ? AnnParams() : RolParams());
            State(r, state, reason, $"{type} {key}={value}");
            NoRate(r, $"{type} {key}={value}");
        }
    }

    [Fact] // REF-19-AC7: a set without a limit (refrigerant.undetermined.*, or a figure not yet loaded) is unknown / limit_not_loaded, both methods
    public void REF19_AC7_GivenNoLimit_WhenCalculated_ThenLimitNotLoaded()
    {
        State(Eval(Calc(Annualized), Add("t1", "8.0000", "2027-03-01"), AnnParams(("limit", null))), "unknown", "limit_not_loaded", "annualized without limit");
        var r = Eval(Calc(Rolling), Add("t1", "8.0000", "2027-03-01"), RolParams(("limit", null)));
        State(r, "unknown", "limit_not_loaded", "rolling without limit");
        NoRate(r, "rolling without limit");
    }

    public static TheoryData<string, string, string> Precedence() => new()
    {
        { "voided+exempt", "not_required", "voided_by_reversal" },
        { "exempt+before", "not_required", "exempt_reason" },
        { "before+none", "not_required", "before_effective_date" },
        { "none+unknown_charge", "not_required", "rule_set_none" },
        { "unknown_charge+undetermined", "unknown", "full_charge_missing" },
        { "zero_charge+undetermined", "unknown", "full_charge_not_positive" },
        { "undetermined+category", "unknown", "rule_set_missing" },
        { "category+no_limit", "unknown", "category_missing" },
        { "no_limit+same_day", "unknown", "limit_not_loaded" },
    };

    [Theory] // REF-18 / spec 2.6 rule 5: state precedence, first match wins (voided, exempt, before effective date, rule set none, charge, charge sign, rule set, category, limit, then the method)
    [MemberData(nameof(Precedence))]
    public void REF18_AC1_GivenTwoConditions_WhenAnnualized_ThenFirstInPrecedenceWins(string combo, string state, string reason)
    {
        var o = new List<(string, string?)>();
        var p = new List<(string, string?)>();
        var priors = new List<CalcPriorRun>();
        var date = "2027-03-01";
        foreach (var part in combo.Split('+'))
        {
            switch (part)
            {
                case "voided": o.Add(("voided", "true")); break;
                case "exempt": o.Add(("reason_code", "post_retrofit")); break;
                case "before": date = "2025-12-20"; break;
                case "none": o.Add(("rule_set", "none")); break;
                case "unknown_charge": o.Add(("full_charge_pounds", "unknown")); break;
                case "zero_charge": o.Add(("full_charge_pounds", "0.000")); break;
                case "undetermined": o.Add(("rule_set", "undetermined")); break;
                case "category": o.Add(("category", "unknown")); break;
                case "no_limit": p.Add(("limit", null)); break;
                case "same_day": priors.Add(Prior(Add("t0", "1.0000", "2027-03-01"))); break;
            }
        }

        var r = Eval(Calc(Annualized), Add("t1", "8.0000", date, [.. o]), AnnParams([.. p]), [.. priors]);
        State(r, state, reason, combo);
        NoRate(r, combo);
    }

    // ================================================================================================ exactness (REF-18)

    [Fact] // REF-18-AC4: 1.0000 lb on 3.000 lb, 7 days, limit 1738.095238095238: rate_percent_exact 1738.095238095238 (12 decimals) and exceeds_flag 1 by cross-multiplication (36500 > 36499.999999999998)
    public void REF18_AC4_GivenNonTerminatingQuotient_WhenAnnualized_ThenExactDecisionExceeds()
    {
        var r = Eval(Calc(Annualized), Add("t2", "1.0000", "2027-03-08", ("full_charge_pounds", "3.000")), AnnParams(("limit", "1738.095238095238")),
            Prior(Add("t1", "1.0000", "2027-03-01", ("full_charge_pounds", "3.000"))));
        Assert.Equal("1738.095238095238", R(r, "rate_percent_exact"));
        Assert.Equal("1", R(r, "exceeds_flag"));
        State(r, "exceeds", null, "non-terminating quotient");
    }

    [Theory] // REF-18-AC3 / REF-20-AC6: rolling at limit 20 on 100.000 lb: 20.0000 does not exceed (equal), 20.0040 and 20.0001 exceed although rate_percent shows 20.00
    [InlineData("20.0000", "does_not_exceed", "0", "20.000000000000")]
    [InlineData("20.0040", "exceeds", "1", "20.004000000000")]
    [InlineData("20.0001", "exceeds", "1", "20.000100000000")]
    public void REF18_AC3_GivenNearTheLimit_WhenRolling_ThenUnroundedDecision(string lb, string state, string flag, string exact)
    {
        var r = Eval(Calc(Rolling), Add("t1", lb, "2027-06-01", ("category", "commercial_refrigeration")), RolParams());
        State(r, state, null, lb);
        Assert.Equal(flag, R(r, "exceeds_flag"));
        Assert.Equal(exact, R(r, "rate_percent_exact"));
        Assert.Equal("20.00", R(r, "rate_percent"));
    }

    [Fact] // REF-18 / spec 10 property: over a deterministic grid exceeds_flag equals the exact big-integer comparison S*dpy*100 > L*C*D; no rounding mode or scale changes it; rate_percent_exact has 12 decimals
    public void REF18_AC3_GivenDecimalGrid_WhenAnnualized_ThenFlagEqualsExactIntegerComparison()
    {
        var calc = Calc(Annualized);
        string[] pounds = ["0.0625", "1.0000", "2.5000", "9.9999", "10.0001"];
        string[] charges = ["3.000", "7.500", "100.000", "100.0625"];
        string[] limits = ["10", "35", "1738.095238095238", "121.6666666666"];
        int[] days = [1, 7, 29, 60, 364];
        var seen = new HashSet<string>();
        foreach (var s in pounds)
        foreach (var c in charges)
        foreach (var l in limits)
        foreach (var d in days)
        {
            var date = new DateOnly(2027, 6, 1);
            var inputs = Add("t2", s, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ("full_charge_pounds", c));
            var prior = Prior(Add("t1", "1.0000", date.AddDays(-d).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ("full_charge_pounds", c)));
            var expected = Big(s) * 365 * 100 * Pow10(Scale(l) + Scale(c)) > Big(l) * Big(c) * d * Pow10(Scale(s)) ? "1" : "0";
            var a = Eval(calc, inputs, AnnParams(("limit", l)), prior);
            var b = Eval(calc, inputs, AnnParams(("limit", l), ("rounding_mode", CalcRoundingModes.HalfEven), ("rounding_scale", "0")), prior);
            Assert.True(R(a, "exceeds_flag") == expected, $"S={s} C={c} L={l} D={d}: expected flag {expected}: {Show(a)}");
            Assert.Equal(R(a, "exceeds_flag"), R(b, "exceeds_flag"));
            Assert.Equal(R(a, "rate_percent_exact"), R(b, "rate_percent_exact"));
            Assert.Equal(12, CalcMath.Decimals(R(a, "rate_percent_exact")));
            seen.Add(expected);
        }

        Assert.Equal(2, seen.Count); // detector control: the grid holds both outcomes
    }

    private static int Scale(string s) => CalcMath.Decimals(s);

    private static BigInteger Big(string s) => BigInteger.Parse(s.Replace(".", string.Empty, StringComparison.Ordinal), CultureInfo.InvariantCulture);

    private static BigInteger Pow10(int n) => BigInteger.Pow(10, n);

    [Fact] // REF-18-AC1 (unit half): the same inputs, parameters and priors give identical results twice and on a fresh instance (pure)
    public void REF18_AC1_GivenSameInputs_WhenCalculatedTwice_ThenIdentical()
    {
        foreach (var type in new[] { Annualized, Rolling })
        {
            var p = type == Annualized ? AnnParams() : RolParams();
            var prior = Prior(Add("t1", "3.0000", "2027-01-01"));
            var first = Eval(Calc(type), Add("t2", "15.0000", "2027-03-02"), p, prior);
            var second = Eval(Calc(type), Add("t2", "15.0000", "2027-03-02"), p, prior);
            Assert.Equal(first.OrderBy(k => k.Key, StringComparer.Ordinal), second.OrderBy(k => k.Key, StringComparer.Ordinal));
        }
    }

    // ================================================================================================ leak_rate_rolling (REF-20)

    [Fact] // REF-20-AC1: 6 lb 300 days before, 8 lb 100 days before, 7 lb now on 100.000 lb at limit 20: 21.0000 lb, 3 included, 21.00, exact 21.000000000000, exceeds
    public void REF20_AC1_GivenSixEightSeven_WhenRolling_ThenTwentyOne()
    {
        var cat = ("category", (string?)"commercial_refrigeration");
        var r = Eval(Calc(Rolling), Add("t3", "7.0000", "2027-06-01", cat), RolParams(), Prior(Add("t1", "6.0000", "2026-08-05", cat)), Prior(Add("t2", "8.0000", "2027-02-21", cat)));
        State(r, "exceeds", null, "6 + 8 + 7");
        Assert.Equal("21.0000", R(r, "added_total_pounds"));
        Assert.Equal("3", R(r, "included_count"));
        Assert.Equal("21.00", R(r, "rate_percent"));
        Assert.Equal("21.000000000000", R(r, "rate_percent_exact"));
        Assert.Equal("1", R(r, "exceeds_flag"));
    }

    [Theory] // REF-20-AC2: additions 364, 365 and 366 days before: 2.0000 lb with window_includes_boundary_day false, 3.0000 with true; dates only (no hours, so DST moves nothing)
    [InlineData("false", "2.0000", "2.00")]
    [InlineData("true", "3.0000", "3.00")]
    public void REF20_AC2_GivenBoundaryDays_WhenRolling_ThenFlagDecidesDay365(string includes, string sum, string rate)
    {
        var r = Eval(Calc(Rolling), Add("t4", "1.0000", "2027-03-16"), RolParams(("window_includes_boundary_day", includes)),
            Prior(Add("t1", "1.0000", "2026-03-15")), Prior(Add("t2", "1.0000", "2026-03-16")), Prior(Add("t3", "1.0000", "2026-03-17")));
        Assert.Equal(sum, R(r, "added_total_pounds"));
        Assert.Equal(rate, R(r, "rate_percent"));
    }

    [Theory] // REF-20-AC3: window_start_override 10 February: follow-up day excluded gives 5.0000 (3 + 2), included gives 9.0000; no override gives the whole window (14.0000); window_start stored
    [InlineData("2027-02-10", "false", "5.0000", "5.00")]
    [InlineData("2027-02-10", "true", "9.0000", "9.00")]
    [InlineData(null, "false", "14.0000", "14.00")]
    public void REF20_AC3_GivenFollowUpOverride_WhenRolling_ThenWindowStartsAfterTheTest(string? overrideDate, string included, string sum, string rate)
    {
        var r = Eval(Calc(Rolling), Add("t4", "2.0000", "2027-03-20", ("window_start_override", overrideDate)), RolParams(("follow_up_day_included", included)),
            Prior(Add("t1", "5.0000", "2027-01-15")), Prior(Add("t2", "4.0000", "2027-02-10")), Prior(Add("t3", "3.0000", "2027-02-20")));
        Assert.Equal(sum, R(r, "added_total_pounds"));
        Assert.Equal(rate, R(r, "rate_percent"));
        Assert.False(string.IsNullOrEmpty(R(r, "window_start")), "window_start is stored");
        Assert.Equal("2027-03-20", R(r, "window_end"));
    }

    [Fact] // REF-20-AC4: an addition of 2025-12-20 is not summed (first_use_date 2026-01-01): 4.0000 lb, 4.00; window_start is the first-use date (the lower bound)
    public void REF20_AC4_GivenPriorBeforeFirstUse_WhenRolling_ThenNotSummed()
    {
        var r = Eval(Calc(Rolling), Add("t2", "4.0000", "2026-01-05"), RolParams(), Prior(Add("t1", "5.0000", "2025-12-20"), "not_required"));
        Assert.Equal("4.0000", R(r, "added_total_pounds"));
        Assert.Equal("4.00", R(r, "rate_percent"));
        // F1397, orchestrator review item R2-6 (disclosed edit by H15): window_start is the window's lower bound (REF-20-AC4 "stored as 2026-01-01",
        // spec 2.6 "the lower bound is the latest of the three"), no longer the first counted date (U5 superseded); the first counted date is
        // earliest_counted_date. The arithmetic assertions are unchanged.
        Assert.Equal("2026-01-01", R(r, "window_start"));
        Assert.Equal("2026-01-05", R(r, "earliest_counted_date"));
        Assert.Equal("1", R(r, "included_count"));
    }

    [Theory] // REF-20-AC5 / REF-12-AC3: same-day additions simply sum (never needs_review); an exempt prior counts only when exempt_counts_in_sum is true (39.0000 against 9.0000)
    [InlineData("true", "39.0000", "39.00")]
    [InlineData("false", "9.0000", "9.00")]
    public void REF20_AC5_GivenSameDayAndExemptPrior_WhenRolling_ThenSumFollowsFlag(string counts, string sum, string rate)
    {
        var r = Eval(Calc(Rolling), Add("t3", "4.0000", "2027-06-01"), RolParams(("exempt_counts_in_sum", counts)),
            Prior(Add("t1", "30.0000", "2027-02-01", ("reason_code", "new_installation")), "not_required"), Prior(Add("t2", "5.0000", "2027-06-01"), hour: 13));
        Assert.NotEqual("needs_review", R(r, "state"));
        Assert.Equal(sum, R(r, "added_total_pounds"));
        Assert.Equal(rate, R(r, "rate_percent"));
    }

    [Fact] // REF-20-AC7 / REF-14-AC4: a voided prior (reversed row) drops out of the sum: 4 + 3 = 7.00 after the 5 lb of 1 January is reversed
    public void REF20_AC7_GivenVoidedPrior_WhenRolling_ThenDropped()
    {
        var r = Eval(Calc(Rolling), Add("t3", "3.0000", "2027-03-01"), RolParams(),
            Prior(Add("t1", "5.0000", "2027-01-01", ("voided", "true")), "not_required"), Prior(Add("t2", "4.0000", "2027-02-01")));
        Assert.Equal("7.0000", R(r, "added_total_pounds"));
        Assert.Equal("7.00", R(r, "rate_percent"));
    }

    [Fact] // REF-14-AC4: a back-dated correction of the first row to 10 lb restates the later rows to 14.00 and 17.00 (priors 10, then 10 + 4)
    public void REF14_AC4_GivenCorrectedFirstRow_WhenRollingRestated_ThenFourteenAndSeventeen()
    {
        var calc = Calc(Rolling);
        var p1 = Prior(Add("t1b", "10.0000", "2027-01-01"));
        var p0 = Prior(Add("t1", "5.0000", "2027-01-01", ("voided", "true")), "not_required");
        Assert.Equal("14.00", R(Eval(calc, Add("t2", "4.0000", "2027-02-01"), RolParams(), p0, p1), "rate_percent"));
        Assert.Equal("17.00", R(Eval(calc, Add("t3", "3.0000", "2027-03-01"), RolParams(), p0, p1, Prior(Add("t2", "4.0000", "2027-02-01"))), "rate_percent"));
    }

    // ================================================================================================ seasonal_variance_check (REF-13)

    [Theory] // REF-13-AC1: 10 lb removed 1 November, 12 lb added 1 March fails exceeds_removed with margin -2.0000; 9 lb passes with margin 1.0000
    [InlineData("12.0000", "check_failed", "exceeds_removed", "-2.0000")]
    [InlineData("9.0000", "pass", null, "1.0000")]
    public void REF13_AC1_GivenRemovalAndAddition_WhenChecked_ThenFailOrPass(string lb, string state, string? reason, string margin)
    {
        var r = Eval(Calc(Seasonal), Sea("a1", "addition", lb, "2028-03-01", ("confirmed_season_change", "true")), SeaParams(),
            SPrior(Sea("r1", "removal", "10.0000", "2027-11-01"), "recorded"));
        State(r, state, reason, lb);
        Assert.Equal(margin, R(r, "margin_pounds"));
        Assert.Equal("10.0000", R(r, "removed_pounds"));
        Assert.Equal("2027-11-01", R(r, "removal_date"));
    }

    [Fact] // REF-13 / spec 2.6: a removal coded seasonal_removal stores state recorded
    public void REF13_AC1_GivenSeasonalRemoval_WhenChecked_ThenRecorded() =>
        State(Eval(Calc(Seasonal), Sea("r1", "removal", "10.0000", "2027-11-01"), SeaParams()), "recorded", null, "removal");

    [Theory] // REF-13-AC2: removal on 1 March: an addition on 28 February of the next year passes, one on 1 March is outside_period (period_end_exclusive the anniversary)
    [InlineData(2027, 2, 28, "pass", null)]
    [InlineData(2027, 3, 1, "check_failed", "outside_period")]
    public void REF13_AC2_GivenTwelveMonthEdge_WhenChecked_ThenAnniversaryIsOutside(int y, int m, int d, string state, string? reason)
    {
        var date = new DateOnly(y, m, d).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var r = Eval(Calc(Seasonal), Sea("a1", "addition", "5.0000", date, ("confirmed_season_change", "true")), SeaParams(),
            SPrior(Sea("r1", "removal", "10.0000", "2026-03-01"), "recorded"));
        State(r, state, reason, date);
        Assert.Equal("2027-03-01", R(r, "period_end_exclusive"));
    }

    [Fact] // REF-13-AC3: a passed 6 lb addition consumes the removal: 5 lb then fails exceeds_removed (available 4.0000); 3 lb without the confirmation is season_change_not_confirmed
    public void REF13_AC3_GivenConsumedRemoval_WhenChecked_ThenAvailableReducedAndConfirmationRequired()
    {
        var calc = Calc(Seasonal);
        var removal = SPrior(Sea("r1", "removal", "10.0000", "2027-11-01"), "recorded");
        var passed = SPrior(Sea("a1", "addition", "6.0000", "2028-01-10", ("confirmed_season_change", "true")), "pass");
        var r = Eval(calc, Sea("a2", "addition", "5.0000", "2028-02-01", ("confirmed_season_change", "true")), SeaParams(), removal, passed);
        State(r, "check_failed", "exceeds_removed", "consumed");
        Assert.Equal("4.0000", R(r, "available_pounds"));
        State(Eval(calc, Sea("a3", "addition", "3.0000", "2028-02-01", ("confirmed_season_change", "false")), SeaParams(), removal, passed),
            "check_failed", "season_change_not_confirmed", "not confirmed");
        State(Eval(calc, Sea("a4", "addition", "3.0000", "2028-02-01", ("confirmed_season_change", null)), SeaParams(), removal, passed),
            "check_failed", "season_change_not_confirmed", "confirmation absent");
    }

    [Fact] // REF-13-AC4: a reversed (voided) removal is no candidate: the new addition is no_prior_removal, and the earlier passed addition restated without it fails too
    public void REF13_AC4_GivenVoidedRemoval_WhenChecked_ThenNoPriorRemoval()
    {
        var calc = Calc(Seasonal);
        var voided = SPrior(Sea("r1", "removal", "10.0000", "2027-11-01", ("voided", "true")), "recorded");
        State(Eval(calc, Sea("a2", "addition", "1.0000", "2028-02-01", ("confirmed_season_change", "true")), SeaParams(), voided), "check_failed", "no_prior_removal", "new addition");
        State(Eval(calc, Sea("a1", "addition", "9.0000", "2028-01-10", ("confirmed_season_change", "true")), SeaParams(), voided), "check_failed", "no_prior_removal", "restated addition");
    }

    // ================================================================================================ golden vectors in the pack content (F1328, RR10)

    private static string PackFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, "backend", "src", "Wrenchwell.Packs.Content", "hvac_refrigerant", "hvac_refrigerant.pack.json");
            if (File.Exists(p)) return p;
        }

        Assert.Fail("the shipped hvac_refrigerant.pack.json is found above the test output folder");
        return string.Empty;
    }

    private static JsonObject[] Vectors() =>
        JsonNode.Parse(File.ReadAllText(PackFile()))?["content"]?["calculation_test_vectors"] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static Dictionary<string, string> Strings(JsonNode? n) =>
        n is JsonObject o ? o.ToDictionary(p => p.Key, p => (string)p.Value!, StringComparer.Ordinal) : [];

    private static readonly Dictionary<string, string> TypeOf = new(StringComparer.Ordinal)
    {
        ["leak_rate_annualized"] = Annualized, ["leak_rate_rolling"] = Rolling, ["seasonal_variance_check"] = Seasonal,
    };

    public static TheoryData<string> VectorCodes()
    {
        var data = new TheoryData<string>();
        // Run 14 R3 (H13, disclosed): the shadow and clock_due vectors are run by the R3 Theory (RefrigerantR3Tests); this one keeps the three R2 classes
        foreach (var v in Vectors().Where(v => TypeOf.ContainsKey((string?)v["calculation"] ?? string.Empty))) data.Add((string?)v["code"] ?? "(no code)");
        if (data.Count == 0) data.Add("(none shipped)");
        return data;
    }

    [Fact] // F1328 / RR10 / REF-18: the content carries calculation_test_vectors for each of the three classes, every vector status draft, version 1, with a citation (strict citations)
    public void REF18_GivenPackContent_WhenVectorsRead_ThenEachClassHasDraftVectors()
    {
        var vectors = Vectors();
        foreach (var name in TypeOf.Keys) Assert.True(vectors.Count(v => (string?)v["calculation"] == name) >= 2, $"at least two vectors of {name} in content.calculation_test_vectors");
        Assert.All(vectors, v =>
        {
            Assert.Equal("draft", (string?)v["status"]);
            Assert.Equal(1, (int?)v["version"]);
            Assert.False(string.IsNullOrWhiteSpace((string?)v["citation"]), $"{v["code"]} carries a citation");
            Assert.True(v["expected"] is JsonObject { Count: > 0 }, $"{v["code"]} pins at least one expected key");
        });
        Assert.Equal(vectors.Length, vectors.Select(v => (string?)v["code"]).Distinct().Count());
    }

    [Theory] // F1328 / RR10 / REF-18-AC1: each shipped vector gives its expected strings (null = absent, U4) and is pure on a fresh instance
    [MemberData(nameof(VectorCodes))]
    public void REF18_AC1_GivenShippedVector_WhenCalculated_ThenExpected(string code)
    {
        var v = Vectors().FirstOrDefault(x => (string?)x["code"] == code);
        Assert.True(v is not null, $"vector {code} is shipped in content.calculation_test_vectors");
        var name = (string)v!["calculation"]!;
        Assert.True(TypeOf.TryGetValue(name, out var type), $"{code}: a known calculation ({name})");
        var priors = (v["priors"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(p => new CalcPriorRun(Guid.CreateVersion7(), DateTimeOffset.Parse((string)p["occurredAt"]!, CultureInfo.InvariantCulture), Strings(p["inputs"]), Strings(p["results"])))
            .ToArray();
        var calc = Calc(type!);
        var r = Eval(calc, Strings(v["inputs"]), Strings(v["parameters"]), priors);
        foreach (var (key, value) in (JsonObject)v["expected"]!)
        {
            if (value is null) Assert.False(r.ContainsKey(key), $"{code}: {key} is absent: {Show(r)}");
            else Assert.True(r.TryGetValue(key, out var got) && got == (string)value!, $"{code}: {key} = {(string)value!}: {Show(r)}");
        }

        var again = Eval(Calc(type!), Strings(v["inputs"]), Strings(v["parameters"]), priors);
        Assert.Equal(r.OrderBy(k => k.Key, StringComparer.Ordinal), again.OrderBy(k => k.Key, StringComparer.Ordinal));
    }
}
