using System.Globalization;
using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// Run 14 R5 (REF-55; Functional Spec Refrigerant R5 sections 3.6 and 4; RR7, RR12; QA W4): the decision of the chronic-leaker calculation, exact
/// decimal only. A full charge below the parameter minimum is not_required, an unknown full charge is unknown (never evaluated as zero), else
/// flagged when added x 100 is at least threshold x full charge (cross-multiplication: no division before the decision). The quotient is
/// computed afterwards for display only. No regulatory number lives here: the minimum and the threshold are parameter-set data with a citation.
/// </summary>
public static class ChronicLeakerMath
{
    public const decimal Percent = 100m;
    public const string Flagged = "flagged";
    public const string NotFlagged = "not_flagged";
    public const string NotRequired = "not_required";
    public const string Unknown = "unknown";

    public static string Decide(decimal addedLb, decimal? fullChargeLb, decimal minFullChargeLb, decimal thresholdPercent)
    {
        if (fullChargeLb is not { } charge) return Unknown;
        if (charge < minFullChargeLb) return NotRequired;
        return addedLb * Percent >= thresholdPercent * charge ? Flagged : NotFlagged;
    }

    internal static string Exact(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);

    /// <summary>The shared descriptor fields of the calculation and its shadow (the shadow declares no event).</summary>
    internal static readonly CalcField[] Inputs =
    [
        new("year", CalcValueTypes.Integer), new("added_pounds", CalcValueTypes.Decimal, "lb", 4), new("full_charge_pounds", CalcValueTypes.Text, "lb", Required: false),
        new("rule_set", CalcValueTypes.Text, Required: false), new("appliance_id", CalcValueTypes.Text, Required: false), new("period_end", CalcValueTypes.Date, Required: false),
        new("additions_count", CalcValueTypes.Integer, Required: false),
    ];

    internal static readonly CalcField[] Results =
    [
        new("state", CalcValueTypes.Text), new("state_reason", CalcValueTypes.Text), new("year", CalcValueTypes.Text), new("added_lb_exact", CalcValueTypes.Text),
        new("full_charge_lb", CalcValueTypes.Text, Required: false), new("percent_exact", CalcValueTypes.Text, Required: false), new("percent_display", CalcValueTypes.Text, Required: false),
        new("flagged", CalcValueTypes.Text), new("flagged_flag", CalcValueTypes.Decimal), new("rule_set", CalcValueTypes.Text, Required: false),
    ];

    internal static readonly CalcField[] Parameters =
    [
        new("rule_set", CalcValueTypes.Text, Required: false), new("min_full_charge_lb", CalcValueTypes.Decimal, "lb"), new("threshold_percent", CalcValueTypes.Decimal, "percent"),
        new("comparison", CalcValueTypes.Text, Required: false), new("charge_basis", CalcValueTypes.Text, Required: false), new("exempt_in_sum", CalcValueTypes.Text, Required: false),
        new("rounding_scale", CalcValueTypes.Integer, Required: false), new("flag_floor", CalcValueTypes.Decimal),
    ];

    internal static IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(parameters);
        var added = inputs.Decimal("added_pounds");
        var chargeText = inputs.Has("full_charge_pounds") ? inputs.Raw("full_charge_pounds").Trim() : string.Empty;
        decimal? charge = decimal.TryParse(chargeText, NumberStyles.Number, CultureInfo.InvariantCulture, out var c) ? c : null;
        var min = parameters.Decimal("min_full_charge_lb");
        var threshold = parameters.Decimal("threshold_percent");
        var scale = parameters.Has("rounding_scale") ? parameters.Integer("rounding_scale") : 2;
        var state = Decide(added, charge, min, threshold);
        var reason = state switch
        {
            Unknown => "full charge unknown",
            NotRequired => "full charge below the minimum of the parameter set",
            _ => "computed",
        };
        var result = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["state"] = state, ["state_reason"] = reason, ["year"] = inputs.Integer("year").ToString(CultureInfo.InvariantCulture), ["added_lb_exact"] = Exact(added),
            ["full_charge_lb"] = charge is { } fc ? Exact(fc) : string.Empty, ["percent_exact"] = string.Empty, ["percent_display"] = string.Empty,
            ["flagged"] = state == Flagged ? "true" : "false", ["flagged_flag"] = state == Flagged ? "1" : "0",
            ["rule_set"] = parameters.Has("rule_set") ? parameters.Raw("rule_set") : string.Empty,
        };
        if (charge is { } ch && ch > 0m && state != NotRequired)
        {
            var exact = added * Percent / ch; // for display only: the decision above is the cross-multiplication
            result["percent_exact"] = Exact(exact);
            result["percent_display"] = decimal.Round(exact, scale, MidpointRounding.AwayFromZero).ToString("F" + scale.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        return result;
    }
}

/// <summary>chronic_leaker_annual v1 (REF-55): the person-run calendar-year decision of one appliance; emits chronic_leaker_flagged when flagged.</summary>
public sealed class ChronicLeakerAnnual : ICalculation
{
    public string Name => "chronic_leaker_annual";

    public int Version => 1;

    public CalcDescriptor Descriptor { get; } = new(
        "Refrigerant added in a calendar year as a percent of the full charge (chronic leaker)",
        "Core arithmetic; the pack parameter set carries the citation of the minimum full charge and the threshold",
        ChronicLeakerMath.Inputs, ChronicLeakerMath.Results, ChronicLeakerMath.Parameters,
        [new CalcEventSpec("chronic_leaker_flagged", "flagged_flag", CalcComparisons.Gt, "flag_floor")],
        CalcSeriesScopes.None);

    public IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors) => ChronicLeakerMath.Calculate(inputs, parameters);
}

/// <summary>chronic_leaker_annual_shadow v1 (REF-55-AC5): the labelled preview of an open year; declares no event, so it never starts a clock.</summary>
public sealed class ChronicLeakerAnnualShadow : ICalculation
{
    public string Name => "chronic_leaker_annual_shadow";

    public int Version => 1;

    public CalcDescriptor Descriptor { get; } = new(
        "Chronic leaker preview (not the record)",
        "Core arithmetic of the preview; the pack shadow parameter set carries the citation",
        ChronicLeakerMath.Inputs, ChronicLeakerMath.Results, ChronicLeakerMath.Parameters, [], CalcSeriesScopes.None);

    public IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors) => ChronicLeakerMath.Calculate(inputs, parameters);
}
