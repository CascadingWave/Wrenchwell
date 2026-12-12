namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R1 (REF-09, spec R1 4.5): the exact conversion of an entered quantity to pounds. Decimal only (no binary floating point anywhere):
/// pounds plus ounces x 0.0625; more than four decimal places after conversion is refused, never rounded (0.5 oz is 0.03125 lb).
/// </summary>
public static class RefrigerantQuantity
{
    /// <summary>The pounds in one ounce (16 ounces to the pound: a unit definition, not a regulatory number).</summary>
    public const decimal PoundsPerOunce = 0.0625m;

    /// <summary>The stored scale of app.refrigerant_transaction.quantity_lb.</summary>
    public const int Scale = 4;

    /// <summary>The ounces field holds less than one pound (16 ounces or more is entered as pounds).</summary>
    public const decimal OuncesPerPound = 16m;

    public static QuantityResult Convert(decimal? quantityPounds, decimal? enteredPounds, decimal? enteredOunces)
    {
        var entered = enteredPounds is not null || enteredOunces is not null;
        if (quantityPounds is not null && entered) return new QuantityResult(false, 0m, "quantity_ambiguous");
        if (quantityPounds is null && !entered) return new QuantityResult(false, 0m, "quantity_invalid");
        if (enteredOunces is { } oz && (oz < 0m || oz >= OuncesPerPound)) return new QuantityResult(false, 0m, oz < 0m ? "quantity_invalid" : "ounces_out_of_range");
        if (enteredPounds is { } lbIn && lbIn < 0m) return new QuantityResult(false, 0m, "quantity_invalid");
        var lb = quantityPounds ?? (enteredPounds ?? 0m) + (enteredOunces ?? 0m) * PoundsPerOunce;
        if (lb <= 0m) return new QuantityResult(false, 0m, "quantity_invalid");
        if (DecimalPlaces(lb) > Scale) return new QuantityResult(false, 0m, "quantity_not_exact");
        return new QuantityResult(true, lb, null);
    }

    /// <summary>The number of significant decimal places of an exact decimal (trailing zeros ignored).</summary>
    public static int DecimalPlaces(decimal d)
    {
        d = Math.Abs(d);
        var places = 0;
        while (d != decimal.Truncate(d))
        {
            d *= 10m;
            places++;
            if (places > 28) break;
        }

        return places;
    }
}

public sealed record QuantityResult(bool Ok, decimal Pounds, string? Problem);

/// <summary>
/// Run 14 R1 (REF-03, spec R1 4.6): the applicability advisory. A read, never a decision: per rule set each check is pass, fail or unknown
/// (a blank value is unknown, never zero); a set is likely_not_covered when any check fails, likely_covered when all pass, else
/// insufficient_data. Every threshold, basis and date is content data passed in (no number from the sources in code).
/// </summary>
public static class ApplianceAdvisoryRules
{
    public const string Pass = "pass";
    public const string Fail = "fail";
    public const string Unknown = "unknown";
    public const string LikelyCovered = "likely_covered";
    public const string LikelyNotCovered = "likely_not_covered";
    public const string InsufficientData = "insufficient_data";
    public const string Set84 = "84_106";
    public const string Set82 = "82_157";

    public const string TextOneLikely = "likely_covered_rule_set_not_chosen";
    public const string TextBothLikely = "both_sets_likely";
    public const string TextNotCovered = "likely_not_covered";
    public const string TextNotEnough = "not_enough_data";

    public const string SubstanceSubstitute = "substitute";
    public const string SubstanceOzoneDepleting = "ozone_depleting";

    public static AdvisoryOutcome Evaluate(AdvisoryFacts facts, IReadOnlyList<AdvisoryRuleSetValues> sets)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(sets);
        var verdicts = new List<AdvisorySetVerdict>();
        foreach (var s in sets)
        {
            var checks = new List<AdvisoryCheck> { new("weight", Compare(facts.FullChargeLb, s.WeightThresholdLb, s.WeightBasis)) };
            if (s.Set == Set84)
            {
                checks.Add(new("gwp", Compare(facts.Gwp, s.GwpThreshold, s.GwpBasis)));
                checks.Add(new("substance", Substance(facts.SubstanceClass, SubstanceSubstitute, SubstanceOzoneDepleting)));
                checks.Add(new("subsector", facts.ExcludedSubsector switch { true => Fail, false => Pass, null => Unknown }));
                checks.Add(new("date", s.ApplicabilityDate is { } d ? (facts.On >= d ? Pass : Fail) : Unknown));
            }
            else if (s.Set == Set82)
            {
                checks.Add(new("substance", Substance(facts.SubstanceClass, SubstanceOzoneDepleting, SubstanceSubstitute)));
            }

            var verdict = checks.Any(c => c.State == Fail) ? LikelyNotCovered : checks.All(c => c.State == Pass) ? LikelyCovered : InsufficientData;
            verdicts.Add(new AdvisorySetVerdict(s.Set, verdict, checks));
        }

        var likely = verdicts.Where(v => v.Verdict == LikelyCovered).Select(v => v.Set).ToList();
        string text;
        if (likely.Count == 1) text = TextOneLikely;
        else if (likely.Count > 1) text = TextBothLikely;
        else if (verdicts.Count > 0 && verdicts.All(v => v.Verdict == LikelyNotCovered)) text = TextNotCovered;
        else text = TextNotEnough;
        return new AdvisoryOutcome(verdicts, likely.Count == 1 ? likely[0] : null, text);
    }

    /// <summary>at_or_above means the value is at least the threshold; above means strictly greater; a missing value, threshold or basis is unknown.</summary>
    private static string Compare(decimal? value, decimal? threshold, string? basis)
    {
        if (value is not { } v || threshold is not { } t) return Unknown;
        return basis switch
        {
            "at_or_above" => v >= t ? Pass : Fail,
            "above" => v > t ? Pass : Fail,
            _ => Unknown,
        };
    }

    private static string Substance(string? cls, string passes, string fails) =>
        cls == passes ? Pass : cls == fails ? Fail : Unknown;
}

public sealed record AdvisoryFacts(DateOnly On, decimal? FullChargeLb, decimal? Gwp, string? SubstanceClass, bool? ExcludedSubsector);

public sealed record AdvisoryRuleSetValues(string Set, decimal? WeightThresholdLb, string? WeightBasis, decimal? GwpThreshold, string? GwpBasis, DateOnly? ApplicabilityDate);

public sealed record AdvisoryOutcome(IReadOnlyList<AdvisorySetVerdict> Sets, string? LikelyRuleSet, string TextCode);

public sealed record AdvisorySetVerdict(string Set, string Verdict, IReadOnlyList<AdvisoryCheck> Checks);

public sealed record AdvisoryCheck(string Code, string State);

/// <summary>
/// Run 14 R1 (REF-07, spec R1 4.7): the completeness of an appliance and the late rule. Scope: every appliance whose rule set is not none.
/// Late (content date only): no full charge in force today AND max(install date, the content's determination date) is before today; no
/// content date gives null ("no content date").
/// </summary>
public static class ApplianceCompletenessRules
{
    public const string RuleSetNone = "none";
    public const string RuleSetUndetermined = "undetermined";

    public static CompletenessOutcome Evaluate(CompletenessFacts f)
    {
        ArgumentNullException.ThrowIfNull(f);
        if (f.RuleSet == RuleSetNone) return new CompletenessOutcome(false, [], null);
        var missing = new List<string>();
        if (!f.HasFullCharge) missing.Add("full_charge");
        if (!f.HasChargeMethod) missing.Add("charge_method");
        if (!f.HasCategory) missing.Add("category");
        if (f.InstallDate is null) missing.Add("install_date");
        if (f.RuleSet == RuleSetUndetermined) missing.Add("rule_set");
        bool? late = null;
        if (f.FullChargeDeterminationDate is { } det)
        {
            var due = f.InstallDate is { } inst && inst > det ? inst : det;
            late = !f.HasFullCharge && due < f.Today;
        }

        return new CompletenessOutcome(true, missing, late);
    }
}

public sealed record CompletenessFacts(string RuleSet, bool HasFullCharge, bool HasChargeMethod, bool HasCategory, DateOnly? InstallDate, DateOnly Today,
    DateOnly? FullChargeDeterminationDate);

public sealed record CompletenessOutcome(bool InScope, IReadOnlyList<string> Missing, bool? Late);

/// <summary>Run 14 R1 (REF-03, RR14, spec R1 3.3): the provisional clock state machine (provisional to converted or voided, once).</summary>
public static class ProvisionalClockStates
{
    public static ProvisionalDecision Decide(string currentState, string decision)
    {
        if (decision is not ("convert" or "void")) return new ProvisionalDecision(false, null, "decision_invalid");
        if (currentState != "provisional") return new ProvisionalDecision(false, null, "provisional_already_decided");
        return new ProvisionalDecision(true, decision == "convert" ? "converted" : "voided", null);
    }
}

public sealed record ProvisionalDecision(bool Ok, string? Next, string? Problem);
