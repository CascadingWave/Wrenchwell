using Wrenchwell.Modules.Refrigerant;

namespace Wrenchwell.Tests.Unit.Run14;

/// <summary>
/// Run 14 R1 (QA, red first; spec 9.1): the PURE helpers of Wrenchwell.Modules.Refrigerant at the cheapest layer. Exact quantity conversion
/// (REF-09-AC2), the advisory matrix (REF-03, spec 4.6), completeness and the late rule (REF-07, spec 4.7) and the provisional state machine
/// (REF-03, spec 3.3). The thresholds 15, 53 and 50 and the dates are TEST INPUTS (the content values the F5 file cites), passed as data;
/// the helpers carry no number of their own.
/// </summary>
public sealed class RefrigerantRulesTests
{
    // ================================================================================================ quantity (REF-09-AC2, spec 4.5)

    [Theory] // REF-09-AC2: pounds and ounces convert exactly: 12 lb 8 oz = 12.5, 1 oz = 0.0625, 0 lb 15 oz = 0.9375, 0.0001 lb stays 0.0001
    [InlineData(null, "12", "8", "12.5")]
    [InlineData(null, null, "1", "0.0625")]
    [InlineData(null, "0", "15", "0.9375")]
    [InlineData("0.0001", null, null, "0.0001")]
    [InlineData("4.5", null, null, "4.5")]
    public void REF09_AC2_GivenEntry_WhenConverted_ThenExactPounds(string? quantity, string? pounds, string? ounces, string expected)
    {
        var r = RefrigerantQuantity.Convert(Dec(quantity), Dec(pounds), Dec(ounces));
        Assert.True(r.Ok, $"accepted: {r.Problem}");
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), r.Pounds);
        Assert.Null(r.Problem);
    }

    [Theory] // REF-09-AC2 / REF-10-AC4 (negative): 0.5 oz and 0.00001 lb are not exact to four places; zero, negative or nothing is invalid; 16 oz or more is out of range; pounds AND an entry is ambiguous
    [InlineData(null, null, "0.5", "quantity_not_exact")]
    [InlineData("0.00001", null, null, "quantity_not_exact")]
    [InlineData("0", null, null, "quantity_invalid")]
    [InlineData("-5", null, null, "quantity_invalid")]
    [InlineData(null, "0", "0", "quantity_invalid")]
    [InlineData(null, null, null, "quantity_invalid")]
    [InlineData(null, "-1", "8", "quantity_invalid")]
    [InlineData(null, null, "16", "ounces_out_of_range")]
    [InlineData(null, "1", "20", "ounces_out_of_range")]
    [InlineData("2", "2", null, "quantity_ambiguous")]
    [InlineData("2", null, "4", "quantity_ambiguous")]
    public void REF09_AC2_GivenBadEntry_WhenConverted_ThenNamedProblem(string? quantity, string? pounds, string? ounces, string problem)
    {
        var r = RefrigerantQuantity.Convert(Dec(quantity), Dec(pounds), Dec(ounces));
        Assert.False(r.Ok);
        Assert.Equal(problem, r.Problem);
    }

    [Fact] // REF-09-AC2 boundary: 15.9999 oz is accepted only when exact (15.9999 * 0.0625 has more than four places: not exact), 15 oz is fine
    public void REF09_AC2_GivenOuncesBoundary_WhenConverted_ThenExactnessDecides()
    {
        Assert.Equal("quantity_not_exact", RefrigerantQuantity.Convert(null, null, 15.9999m).Problem);
        Assert.True(RefrigerantQuantity.Convert(null, null, 15m).Ok);
        Assert.Equal(0.0001m, RefrigerantQuantity.Convert(0.0001m, null, null).Pounds);
    }

    private static decimal? Dec(string? s) => s is null ? null : decimal.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    // ================================================================================================ advisory (REF-03, spec 4.6)

    private static readonly DateOnly Applies = new(2026, 1, 1);

    private static IReadOnlyList<AdvisoryRuleSetValues> Sets(decimal? w84 = 15m, string? b84 = "at_or_above", decimal? gwp = 53m, string? gb = "above", DateOnly? date = null) =>
    [
        new AdvisoryRuleSetValues("84_106", w84, b84, gwp, gb, date ?? Applies),
        new AdvisoryRuleSetValues("82_157", 50m, "at_or_above", null, null, null),
    ];

    private static AdvisoryOutcome Eval(decimal? charge, decimal? gwp, string? cls, bool? excluded = false, DateOnly? on = null, IReadOnlyList<AdvisoryRuleSetValues>? sets = null) =>
        ApplianceAdvisoryRules.Evaluate(new AdvisoryFacts(on ?? new DateOnly(2027, 3, 1), charge, gwp, cls, excluded), sets ?? Sets());

    private static AdvisorySetVerdict S(AdvisoryOutcome o, string set) => Assert.Single(o.Sets, s => s.Set == set);

    private static string C(AdvisorySetVerdict s, string code) => Assert.Single(s.Checks, c => c.Code == code).State;

    [Fact] // REF-03-AC1: 20 lb, GWP 2088, substitute, not excluded, on 2027-03-01: 84_106 every check pass, likely_covered; 82_157 weight and substance fail, likely_not_covered; one likely set; text likely_covered_rule_set_not_chosen
    public void REF03_AC1_GivenLikelyFacts_WhenEvaluated_ThenOneLikelySet()
    {
        var o = Eval(20m, 2088m, "substitute");
        var s84 = S(o, "84_106");
        foreach (var code in new[] { "weight", "gwp", "substance", "subsector", "date" }) Assert.Equal("pass", C(s84, code));
        Assert.Equal("likely_covered", s84.Verdict);
        var s82 = S(o, "82_157");
        Assert.Equal("fail", C(s82, "weight"));
        Assert.Equal("fail", C(s82, "substance"));
        Assert.Equal("likely_not_covered", s82.Verdict);
        Assert.Equal("84_106", o.LikelyRuleSet);
        Assert.Equal("likely_covered_rule_set_not_chosen", o.TextCode);
    }

    [Theory] // spec 4.6 boundaries: at_or_above means >=, above means >; 15 passes at_or_above and fails above; GWP 53 fails above, 53.01 passes
    [InlineData("15", "at_or_above", "2088", "pass", "pass")]
    [InlineData("14.9999", "at_or_above", "2088", "fail", "pass")]
    [InlineData("15", "above", "2088", "fail", "pass")]
    [InlineData("15.0001", "above", "2088", "pass", "pass")]
    [InlineData("20", "at_or_above", "53", "pass", "fail")]
    [InlineData("20", "at_or_above", "53.01", "pass", "pass")]
    public void REF03_GivenBoundaries_WhenEvaluated_ThenBasisDecides(string charge, string basis, string gwp, string weightState, string gwpState)
    {
        var o = Eval(decimal.Parse(charge, System.Globalization.CultureInfo.InvariantCulture), decimal.Parse(gwp, System.Globalization.CultureInfo.InvariantCulture), "substitute",
            sets: Sets(b84: basis));
        Assert.Equal(weightState, C(S(o, "84_106"), "weight"));
        Assert.Equal(gwpState, C(S(o, "84_106"), "gwp"));
    }

    [Fact] // REF-03-AC2: no GWP and a blend: GWP unknown (never zero), substance unknown in both sets, 84_106 insufficient_data, no likely set, text not_enough_data
    public void REF03_AC2_GivenBlendAndNoGwp_WhenEvaluated_ThenUnknownNotZero()
    {
        var o = Eval(40m, null, "blend_or_mixed");
        var s84 = S(o, "84_106");
        Assert.Equal("unknown", C(s84, "gwp"));
        Assert.Equal("unknown", C(s84, "substance"));
        Assert.Equal("unknown", C(S(o, "82_157"), "substance"));
        Assert.Equal("insufficient_data", s84.Verdict);
        Assert.Null(o.LikelyRuleSet);
        Assert.Equal("not_enough_data", o.TextCode);
    }

    [Theory] // spec 4.6: an unknown value is unknown, never zero (charge, class "unknown" or null, excluded flag, a missing threshold)
    [InlineData(null, "2088", "substitute", false, "weight")]
    [InlineData("20", "2088", "unknown", false, "substance")]
    [InlineData("20", "2088", null, false, "substance")]
    [InlineData("20", "2088", "substitute", null, "subsector")]
    public void REF03_GivenUnknownInput_WhenEvaluated_ThenCheckUnknownAndInsufficient(string? charge, string gwp, string? cls, bool? excluded, string check)
    {
        var o = Eval(charge is null ? null : decimal.Parse(charge, System.Globalization.CultureInfo.InvariantCulture), decimal.Parse(gwp, System.Globalization.CultureInfo.InvariantCulture), cls, excluded);
        Assert.Equal("unknown", C(S(o, "84_106"), check));
        Assert.Equal("insufficient_data", S(o, "84_106").Verdict);
    }

    [Fact] // spec 4.6: a missing parameter (GWP threshold null in the content) is unknown, never zero
    public void REF03_GivenMissingThreshold_WhenEvaluated_ThenUnknown()
    {
        var o = Eval(20m, 2088m, "substitute", sets: Sets(gwp: null));
        Assert.Equal("unknown", C(S(o, "84_106"), "gwp"));
        Assert.Equal("insufficient_data", S(o, "84_106").Verdict);
    }

    [Fact] // spec 4.6: an excluded subsector fails 84_106; a date before the applicability date fails 84_106
    public void REF03_GivenExcludedOrBeforeDate_WhenEvaluated_ThenNotCovered()
    {
        var excluded = Eval(20m, 2088m, "substitute", excluded: true);
        Assert.Equal("fail", C(S(excluded, "84_106"), "subsector"));
        Assert.Equal("likely_not_covered", S(excluded, "84_106").Verdict);
        var before = Eval(20m, 2088m, "substitute", on: new DateOnly(2025, 12, 31));
        Assert.Equal("fail", C(S(before, "84_106"), "date"));
        Assert.Equal("pass", C(S(Eval(20m, 2088m, "substitute", on: Applies), "84_106"), "date"));
    }

    [Fact] // spec 4.6: an ozone-depleting 60 lb appliance: 84_106 substance fail; 82_157 weight and substance pass, likely_covered, the one likely set
    public void REF03_GivenOzoneDepleting_WhenEvaluated_ThenSet82Likely()
    {
        var o = Eval(60m, null, "ozone_depleting");
        Assert.Equal("fail", C(S(o, "84_106"), "substance"));
        Assert.Equal("likely_not_covered", S(o, "84_106").Verdict);
        Assert.Equal("pass", C(S(o, "82_157"), "weight"));
        Assert.Equal("pass", C(S(o, "82_157"), "substance"));
        Assert.Equal("likely_covered", S(o, "82_157").Verdict);
        Assert.Equal("82_157", o.LikelyRuleSet);
        Assert.Equal("likely_covered_rule_set_not_chosen", o.TextCode);
    }

    [Fact] // spec 4.6: every set likely_not_covered (10 lb substitute) gives text likely_not_covered and no likely set
    public void REF03_GivenEverySetNotCovered_WhenEvaluated_ThenLikelyNotCovered()
    {
        var o = Eval(10m, 2088m, "substitute");
        Assert.All(o.Sets, s => Assert.Equal("likely_not_covered", s.Verdict));
        Assert.Null(o.LikelyRuleSet);
        Assert.Equal("likely_not_covered", o.TextCode);
    }

    // spec 4.6 both_sets_likely: not reachable through Evaluate with the two R1 sets (84_106 passes only a substitute, 82_157 only an
    // ozone-depleting substance, and a blend is unknown for both), so it has no unit case here (QA finding, reported at Gate 4).

    // ================================================================================================ completeness (REF-07, spec 4.7)

    private static CompletenessOutcome Complete(string ruleSet, bool charge = false, bool method = false, bool category = false, DateOnly? install = null, DateOnly? today = null,
        DateOnly? determination = null) =>
        ApplianceCompletenessRules.Evaluate(new CompletenessFacts(ruleSet, charge, method, category, install, today ?? new DateOnly(2026, 3, 2), determination));

    [Fact] // REF-07-AC4: rule set none is out of scope
    public void REF07_GivenRuleSetNone_WhenEvaluated_ThenOutOfScope() => Assert.False(Complete("none").InScope);

    [Fact] // REF-07-AC4 / REF-10-AC2: undetermined with nothing set lists the five items in order; no content date gives late null
    public void REF07_GivenUndeterminedEmpty_WhenEvaluated_ThenFiveMissingInOrder()
    {
        var o = Complete("undetermined");
        Assert.True(o.InScope);
        Assert.Equal(["full_charge", "charge_method", "category", "install_date", "rule_set"], o.Missing);
        Assert.Null(o.Late);
    }

    [Theory] // REF-07-AC1 / AC2: due = max(install, determination); late when no charge and due < today; install null uses the determination date
    [InlineData("2026-03-01", "2026-03-02", true)]
    [InlineData("2026-03-01", "2026-03-01", false)]
    [InlineData("2026-03-01", "2026-02-28", false)]
    [InlineData("2025-06-01", "2025-12-31", false)]
    [InlineData("2025-06-01", "2026-01-02", true)]
    [InlineData(null, "2026-01-02", true)]
    [InlineData(null, "2026-01-01", false)]
    public void REF07_GivenInstallAndToday_WhenEvaluated_ThenLateFromDue(string? install, string today, bool late)
    {
        var o = Complete("rule_84_106", install: install is null ? null : DateOnly.Parse(install, System.Globalization.CultureInfo.InvariantCulture),
            today: DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture), determination: new DateOnly(2026, 1, 1));
        Assert.Equal(late, o.Late);
        Assert.Equal(["full_charge", "charge_method", "category"], o.Missing.Where(m => m is "full_charge" or "charge_method" or "category"));
        Assert.DoesNotContain("rule_set", o.Missing);
    }

    [Fact] // REF-07-AC2: a content date of 2026-06-30 shows false on 2026-01-02; a full charge is never late; 82_157 without a content date is null
    public void REF07_GivenOtherContentDateChargeOr82_WhenEvaluated_ThenLateFollows()
    {
        Assert.False(Complete("rule_84_106", install: new DateOnly(2025, 6, 1), today: new DateOnly(2026, 1, 2), determination: new DateOnly(2026, 6, 30)).Late);
        var charged = Complete("rule_84_106", charge: true, install: new DateOnly(2025, 6, 1), today: new DateOnly(2027, 1, 2), determination: new DateOnly(2026, 1, 1));
        Assert.False(charged.Late);
        Assert.DoesNotContain("full_charge", charged.Missing);
        Assert.Null(Complete("rule_82_157", install: new DateOnly(2025, 6, 1)).Late);
    }

    [Fact] // REF-07-AC4: everything set: nothing missing
    public void REF07_GivenComplete_WhenEvaluated_ThenNothingMissing() =>
        Assert.Empty(Complete("rule_84_106", charge: true, method: true, category: true, install: new DateOnly(2024, 5, 1), determination: new DateOnly(2026, 1, 1)).Missing);

    // ================================================================================================ provisional states (REF-03, spec 3.3)

    [Theory] // REF-03-AC4 / AC5: provisional + convert -> converted, + void -> voided; a decided clock refuses any decision; an unknown decision is decision_invalid
    [InlineData("provisional", "convert", true, "converted", null)]
    [InlineData("provisional", "void", true, "voided", null)]
    [InlineData("converted", "void", false, null, "provisional_already_decided")]
    [InlineData("converted", "convert", false, null, "provisional_already_decided")]
    [InlineData("voided", "void", false, null, "provisional_already_decided")]
    [InlineData("voided", "convert", false, null, "provisional_already_decided")]
    [InlineData("provisional", "delete", false, null, "decision_invalid")]
    [InlineData("provisional", "", false, null, "decision_invalid")]
    public void REF03_GivenStateAndDecision_WhenDecided_ThenTransition(string state, string decision, bool ok, string? next, string? problem)
    {
        var d = ProvisionalClockStates.Decide(state, decision);
        Assert.Equal(ok, d.Ok);
        Assert.Equal(next, d.Next);
        Assert.Equal(problem, d.Problem);
    }
}
