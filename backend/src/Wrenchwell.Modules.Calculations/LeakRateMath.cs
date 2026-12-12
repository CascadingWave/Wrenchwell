using System.Globalization;
using System.Numerics;
using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Modules.Calculations;

// Run 14 R2 (REF-18, REF-19, REF-20, REF-13; Functional Spec Refrigerant R2 section 2.6; Addendum RR7, RC3): the shared arithmetic of the
// leak-rate calculations (reused by the R3 shadow classes). Decimal only, never binary floating point. The strictly-greater decision is a
// cross-multiplication on the EXACT decimals (big-integer products of the unscaled values), never a comparison of a rounded or stored string;
// the quotient is computed afterwards for display only. No regulatory number lives here: limits, the year length, the window, the first-use
// date and the exempt reasons are parameter-set data with a citation.

internal static class LeakRateMath
{
    /// <summary>The scale of every stored exact quotient and arithmetic step (rate_percent_exact, stepN).</summary>
    public const int ExactScale = 12;

    /// <summary>The scale of a pound quantity in the results (added_total_pounds, removed_pounds, margin_pounds).</summary>
    public const int PoundsScale = 4;

    public const decimal Percent = 100m;

    public const string StateExceeds = "exceeds";
    public const string StateDoesNotExceed = "does_not_exceed";
    public const string StateUnknown = "unknown";
    public const string StateNeedsReview = "needs_review";
    public const string StateNotRequired = "not_required";
    public const string ReasonComputed = "computed";

    public const string Unknown = "unknown";
    public const string RuleSetNone = "none";
    public const string RuleSetUndetermined = "undetermined";

    // ------------------------------------------------------------------------------------------------ the declared fields shared by both methods

    public static CalcField[] LeakInputs(CalcField methodSpecific) =>
    [
        new("added_pounds", CalcValueTypes.Decimal, "lb", PoundsScale),
        new("addition_date", CalcValueTypes.Date),
        new("full_charge_pounds", CalcValueTypes.Text, "lb", Required: false),
        new("rule_set", CalcValueTypes.Text, Required: false),
        new("category", CalcValueTypes.Text, Required: false),
        new("reason_code", CalcValueTypes.Text, Required: false),
        new("reason_code_requested", CalcValueTypes.Text, Required: false),
        methodSpecific,
        new("voided", CalcValueTypes.Bool, Required: false),
        new("transaction_id", CalcValueTypes.Text, Required: false),
        // Run 14 R7 (REF-69, additive): true on the run of an accepted imported history row (transaction_id is then the staged row id); it
        // takes no part in the arithmetic, it only marks the addition as imported for the reads and the audit
        new("imported", CalcValueTypes.Bool, Required: false),
    ];

    public static readonly CalcEventSpec LimitExceeded = new("limit_exceeded", "exceeds_flag", CalcComparisons.Gt, "exceeds_floor");

    public static readonly CalcField RuleSetParameter = new("rule_set", CalcValueTypes.Text, Required: false);
    public static readonly CalcField LimitParameter = new("limit", CalcValueTypes.Decimal, "percent", Required: false);
    public static readonly CalcField FirstUseDate = new("first_use_date", CalcValueTypes.Date, Required: false);
    public static readonly CalcField ExemptReasons = new("exempt_reasons", CalcValueTypes.Text, Required: false);
    public static readonly CalcField ExceedsFloor = new("exceeds_floor", CalcValueTypes.Decimal);

    public static readonly CalcField[] CommonResults =
    [
        new("state", CalcValueTypes.Text), new("state_reason", CalcValueTypes.Text), new("rate_percent", CalcValueTypes.Decimal, "percent", Required: false),
        new("rate_percent_exact", CalcValueTypes.Decimal, "percent", ExactScale, Required: false), new("exceeds_flag", CalcValueTypes.Decimal, Required: false),
        new("added_total_pounds", CalcValueTypes.Decimal, "lb", PoundsScale, Required: false), new("limit_used", CalcValueTypes.Text, Required: false),
        new("full_charge_used", CalcValueTypes.Text, Required: false),
    ];

    /// <summary>Run 14 R3 (RR9): a shadow descriptor is the official one with its own title and NO events (a shadow can never start a clock).</summary>
    public static CalcDescriptor ShadowOf(CalcDescriptor official, string title) =>
        new(title, official.Citation + "; shadow, not the record", official.Inputs, official.Results, official.Parameters, [], official.SeriesScope);

    // ------------------------------------------------------------------------------------------------ state precedence (spec 2.6 rule 5)

    /// <summary>The gate result: a no-rate state, or the parsed charge and limit text when the method's own rules apply.</summary>
    public sealed record Gate(string? State, string? Reason, decimal Charge, string ChargeText, decimal Limit, string LimitText);

    /// <summary>First match wins: voided, exempt reason, before first_use_date, rule set none, charge missing, charge not positive, rule set missing, category missing, limit not loaded.</summary>
    public static Gate Check(CalcArgs inputs, CalcArgs parameters, DateOnly additionDate)
    {
        if (Flag(inputs, "voided")) return Stop(StateNotRequired, "voided_by_reversal");
        if (OptText(inputs, "reason_code") is { } reason && Exempt(parameters).Contains(reason)) return Stop(StateNotRequired, "exempt_reason");
        if (OptDate(parameters, FirstUseDate.Name) is { } firstUse && additionDate < firstUse) return Stop(StateNotRequired, "before_effective_date");
        var ruleSet = OptText(inputs, "rule_set");
        if (ruleSet == RuleSetNone) return Stop(StateNotRequired, "rule_set_none");
        var chargeText = OptText(inputs, "full_charge_pounds");
        if (chargeText is null || chargeText == Unknown || !TryDecimal(chargeText, out var charge)) return Stop(StateUnknown, "full_charge_missing");
        if (charge <= 0) return Stop(StateUnknown, "full_charge_not_positive");
        if (ruleSet is null || ruleSet == RuleSetUndetermined) return Stop(StateUnknown, "rule_set_missing");
        var category = OptText(inputs, "category");
        if (category is null || category == Unknown) return Stop(StateUnknown, "category_missing");
        var limitText = OptText(parameters, LimitParameter.Name);
        if (limitText is null || !TryDecimal(limitText, out var limit)) return Stop(StateUnknown, "limit_not_loaded");
        return new Gate(null, null, charge, chargeText, limit, limitText);
    }

    private static Gate Stop(string state, string reason) => new(state, reason, 0m, string.Empty, 0m, string.Empty);

    /// <summary>A no-rate result: the state and its reason only (rate_percent, rate_percent_exact and exceeds_flag ABSENT, never a zero).</summary>
    public static Dictionary<string, string> NoRate(string state, string reason) =>
        new(StringComparer.Ordinal) { ["state"] = state, ["state_reason"] = reason };

    // ------------------------------------------------------------------------------------------------ priors

    /// <summary>One prior addition read from its stored inputs (site-local date, pounds, reason, grouping keys).</summary>
    public sealed record Prior(DateOnly Date, decimal Pounds, string? Reason, string? ServiceEventRef, string? TransactionId, IReadOnlyDictionary<string, string> Results);

    /// <summary>The non-voided priors that carry a parseable addition date and pounds, in the order handed over (occurred-at order).</summary>
    public static List<Prior> Additions(IReadOnlyList<CalcPriorRun>? priors, string dateKey, string poundsKey)
    {
        var list = new List<Prior>();
        foreach (var p in priors ?? [])
        {
            if (p.Inputs.TryGetValue("voided", out var v) && v == "true") continue;
            if (!p.Inputs.TryGetValue(dateKey, out var d) || !DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
            if (!p.Inputs.TryGetValue(poundsKey, out var lb) || !TryDecimal(lb, out var pounds)) continue;
            list.Add(new Prior(date, pounds, Get(p.Inputs, "reason_code"), Get(p.Inputs, "service_event_ref"), Get(p.Inputs, "transaction_id"), p.Results));
        }

        return list;
    }

    private static string? Get(IReadOnlyDictionary<string, string> d, string key) => d.TryGetValue(key, out var s) && !string.IsNullOrEmpty(s) ? s : null;

    // ------------------------------------------------------------------------------------------------ exact arithmetic

    /// <summary>True when the product of <paramref name="left"/> is strictly greater than the product of <paramref name="right"/>, compared exactly (big integers).</summary>
    public static bool ProductGreater(IReadOnlyList<decimal> left, IReadOnlyList<decimal> right)
    {
        var (ln, ls) = Product(left);
        var (rn, rs) = Product(right);
        if (ls < rs) ln *= BigInteger.Pow(10, rs - ls);
        else if (rs < ls) rn *= BigInteger.Pow(10, ls - rs);
        return ln > rn;
    }

    private static (BigInteger Value, int Scale) Product(IReadOnlyList<decimal> factors)
    {
        var value = BigInteger.One;
        var scale = 0;
        foreach (var f in factors)
        {
            var (n, s) = Unscaled(f);
            value *= n;
            scale += s;
        }

        return (value, scale);
    }

    /// <summary>The exact integer and scale of a decimal (value = n / 10^scale).</summary>
    public static (BigInteger Value, int Scale) Unscaled(decimal d)
    {
        var bits = decimal.GetBits(d);
        var mantissa = (new BigInteger((uint)bits[2]) << 64) | (new BigInteger((uint)bits[1]) << 32) | new BigInteger((uint)bits[0]);
        var scale = (bits[3] >> 16) & 0xFF;
        return ((bits[3] & int.MinValue) != 0 ? -mantissa : mantissa, scale);
    }

    /// <summary>The quotient to <see cref="ExactScale"/> decimals: half-away rounding of the 28-digit decimal quotient, written with exactly 12 decimals.</summary>
    public static string Exact(decimal numerator, decimal denominator) => CalcMath.Format(Math.Round(numerator / denominator, ExactScale, MidpointRounding.AwayFromZero), ExactScale);

    /// <summary>The display value: the decimal quotient rounded by the set's rounding_mode and rounding_scale.</summary>
    public static string Display(decimal numerator, decimal denominator, CalcArgs parameters) => Common.Rounded(numerator / denominator, parameters);

    public static string Pounds(decimal value) => CalcMath.Format(value, PoundsScale);

    public static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Int(int n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The decided result keys shared by both methods (state, exceeds_flag, the rate keys, limit and charge used).</summary>
    public static Dictionary<string, string> Decided(bool exceeds, decimal numerator, decimal denominator, Gate gate, decimal total, CalcArgs parameters) =>
        new(StringComparer.Ordinal)
        {
            ["state"] = exceeds ? StateExceeds : StateDoesNotExceed,
            ["state_reason"] = ReasonComputed,
            ["exceeds_flag"] = exceeds ? "1" : "0",
            ["rate_percent_exact"] = Exact(numerator, denominator),
            ["rate_percent"] = Display(numerator, denominator, parameters),
            ["added_total_pounds"] = Pounds(total),
            ["limit_used"] = gate.LimitText,
            ["full_charge_used"] = gate.ChargeText,
        };

    // ------------------------------------------------------------------------------------------------ typed optional reads

    public static bool TryDecimal(string raw, out decimal value) =>
        decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);

    public static string? OptText(CalcArgs args, string name) => args.Has(name) && args.Text(name) is { Length: > 0 } s ? s.Trim() : null;

    public static DateOnly? OptDate(CalcArgs args, string name) => OptText(args, name) is null ? null : args.Date(name);

    public static bool Flag(CalcArgs args, string name, bool absent = false) => OptText(args, name) is null ? absent : args.Bool(name);

    public static HashSet<string> Exempt(CalcArgs parameters) =>
        OptText(parameters, ExemptReasons.Name) is { } list
            ? list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
}
