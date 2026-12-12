using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// leak_rate_annualized v1 (Run 14 R2, REF-19; spec 2.6; RR7): the annualizing method. Step 1 = S / C (S the pounds of this addition and of the
/// prior additions of the same service event), Step 2 = D / days_per_year (D the days since the last addition outside the group, capped at
/// days_per_year; first use gives days_per_year), Step 3 = Step 1 / Step 2, Step 4 = Step 3 x 100. Exceeds iff S x days_per_year x 100 &gt;
/// limit x C x D (exact cross-multiplication). Missing data, exempt reasons and same-day additions are RESULT states, never a 422.
/// </summary>
public sealed class LeakRateAnnualizedV1 : ICalculation
{
    private const string DaysPerYear = "days_per_year";
    private const string ExemptResets = "exempt_resets_day_count";

    public string Name => "leak_rate_annualized";

    public int Version => 1;

    public CalcDescriptor Descriptor { get; } = new(
        "Annualized leak rate of an appliance (annualizing method)",
        "Core arithmetic; the pack parameter set carries the citation of its limit, year length and first-use date",
        LeakRateMath.LeakInputs(new CalcField("service_event_ref", CalcValueTypes.Text, Required: false)),
        [
            .. LeakRateMath.CommonResults, new("days_since_last_addition", CalcValueTypes.Text, Required: false), new("days_used", CalcValueTypes.Integer, Required: false),
            new("step1_ratio", CalcValueTypes.Decimal, Scale: LeakRateMath.ExactScale, Required: false),
            new("step2_year_fraction", CalcValueTypes.Decimal, Scale: LeakRateMath.ExactScale, Required: false),
            new("step3_ratio", CalcValueTypes.Decimal, Scale: LeakRateMath.ExactScale, Required: false),
            new("step4_percent", CalcValueTypes.Decimal, "percent", LeakRateMath.ExactScale, Required: false),
        ],
        [
            LeakRateMath.RuleSetParameter, LeakRateMath.LimitParameter, new(DaysPerYear, CalcValueTypes.Integer), LeakRateMath.FirstUseDate, LeakRateMath.ExemptReasons,
            new(ExemptResets, CalcValueTypes.Bool, Required: false), LeakRateMath.ExceedsFloor, Common.RoundingMode, Common.RoundingScale,
        ],
        [LeakRateMath.LimitExceeded],
        CalcSeriesScopes.Series);

    public IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(parameters);
        var added = inputs.Decimal("added_pounds");
        var date = inputs.Date("addition_date");
        var gate = LeakRateMath.Check(inputs, parameters, date);
        if (gate.State is not null) return LeakRateMath.NoRate(gate.State, gate.Reason!);

        var year = parameters.Integer(DaysPerYear);
        if (year <= 0) throw new CalcInputException(DaysPerYear, "The year length is at least 1 day.");
        var firstUse = LeakRateMath.OptDate(parameters, LeakRateMath.FirstUseDate.Name);
        var exempt = LeakRateMath.Exempt(parameters);
        var resets = LeakRateMath.Flag(parameters, ExemptResets, absent: true);
        var group = LeakRateMath.OptText(inputs, "service_event_ref");

        var all = LeakRateMath.Additions(priors, "addition_date", "added_pounds");
        bool InGroup(LeakRateMath.Prior p) => group is not null && (p.ServiceEventRef == group || p.TransactionId == group);
        var total = added + all.Where(InGroup).Sum(p => p.Pounds);
        LeakRateMath.Prior? last = null;
        foreach (var p in all.Where(p => !InGroup(p)))
        {
            if (firstUse is { } f && p.Date < f) continue;
            if (!resets && p.Reason is { } r && exempt.Contains(r)) continue;
            if (last is null || p.Date >= last.Date) last = p;
        }

        int days;
        string since;
        if (last is null)
        {
            days = year;
            since = string.Empty;
        }
        else
        {
            var delta = date.DayNumber - last.Date.DayNumber;
            if (delta == 0) return LeakRateMath.NoRate(LeakRateMath.StateNeedsReview, "same_day_addition");
            if (delta < 0) return LeakRateMath.NoRate(LeakRateMath.StateNeedsReview, "out_of_order");
            days = Math.Min(delta, year);
            since = LeakRateMath.Int(delta);
        }

        decimal c = gate.Charge, d = days, y = year;
        var exceeds = LeakRateMath.ProductGreater([total, y, LeakRateMath.Percent], [gate.Limit, c, d]);
        var result = LeakRateMath.Decided(exceeds, total * y * LeakRateMath.Percent, c * d, gate, total, parameters);
        result["days_since_last_addition"] = since;
        result["days_used"] = LeakRateMath.Int(days);
        result["step1_ratio"] = LeakRateMath.Exact(total, c);
        result["step2_year_fraction"] = LeakRateMath.Exact(d, y);
        result["step3_ratio"] = LeakRateMath.Exact(total * y, c * d);
        result["step4_percent"] = LeakRateMath.Exact(total * y * LeakRateMath.Percent, c * d);
        return result;
    }
}
