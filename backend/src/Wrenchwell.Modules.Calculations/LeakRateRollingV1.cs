using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// leak_rate_rolling v1 (Run 14 R2, REF-20; spec 2.6; RR7): the rolling-average method. S = the pounds added on the counted dates (this addition
/// always counts; a prior date d counts when addition_date - period_days &lt; d &lt;= addition_date, the lower side inclusive when
/// window_includes_boundary_day, d on or after first_use_date and after window_start_override, inclusive when follow_up_day_included). The
/// window is decided on the stored site-local dates of the inputs, never on the runner's UTC window (the set declares no window_days, so the
/// runner hands over every current prior). Step 1 = S, Step 2 = S / C, Step 3 = Step 2 x 100. Exceeds iff S x 100 &gt; limit x C (exact).
/// Run 14 review fix R2-6 (F1397; REF-20-AC4, spec 2.6): window_start is the lower bound of the window, the latest of the first day inside the
/// period, the first-use date and the first day after (or on, when follow_up_day_included) the override; the earliest counted addition is stored
/// under earliest_counted_date. The arithmetic is unchanged.
/// </summary>
public sealed class LeakRateRollingV1 : ICalculation
{
    private const string PeriodDays = "period_days";
    private const string IncludesBoundary = "window_includes_boundary_day";
    private const string FollowUpIncluded = "follow_up_day_included";
    private const string ExemptCounts = "exempt_counts_in_sum";
    private const string Override = "window_start_override";
    private const string EarliestCounted = "earliest_counted_date";

    public string Name => "leak_rate_rolling";

    public int Version => 1;

    public CalcDescriptor Descriptor { get; } = new(
        "Rolling leak rate of an appliance (rolling-average method)",
        "Core arithmetic; the pack parameter set carries the citation of its limit, period and first-use date",
        LeakRateMath.LeakInputs(new CalcField(Override, CalcValueTypes.Date, Required: false)),
        [
            .. LeakRateMath.CommonResults, new("window_start", CalcValueTypes.Date, Required: false), new("window_end", CalcValueTypes.Date, Required: false),
            new(EarliestCounted, CalcValueTypes.Date, Required: false),
            new("included_count", CalcValueTypes.Integer, Required: false), new("step1_sum", CalcValueTypes.Decimal, "lb", LeakRateMath.ExactScale, Required: false),
            new("step2_ratio", CalcValueTypes.Decimal, Scale: LeakRateMath.ExactScale, Required: false),
            new("step3_percent", CalcValueTypes.Decimal, "percent", LeakRateMath.ExactScale, Required: false),
        ],
        [
            LeakRateMath.RuleSetParameter, LeakRateMath.LimitParameter, new(PeriodDays, CalcValueTypes.Integer), LeakRateMath.FirstUseDate,
            new(IncludesBoundary, CalcValueTypes.Bool, Required: false), new(FollowUpIncluded, CalcValueTypes.Bool, Required: false), LeakRateMath.ExemptReasons,
            new(ExemptCounts, CalcValueTypes.Bool, Required: false), LeakRateMath.ExceedsFloor, Common.RoundingMode, Common.RoundingScale,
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

        var period = parameters.Integer(PeriodDays);
        if (period <= 0) throw new CalcInputException(PeriodDays, "The period is at least 1 day.");
        var boundary = LeakRateMath.Flag(parameters, IncludesBoundary);
        var followUp = LeakRateMath.Flag(parameters, FollowUpIncluded);
        var exemptCounts = LeakRateMath.Flag(parameters, ExemptCounts, absent: true);
        var exempt = LeakRateMath.Exempt(parameters);
        var firstUse = LeakRateMath.OptDate(parameters, LeakRateMath.FirstUseDate.Name);
        var overrideDate = LeakRateMath.OptDate(inputs, Override);
        var periodStart = date.AddDays(-period);

        bool Counts(DateOnly d) =>
            d <= date && (boundary ? d >= periodStart : d > periodStart) && (firstUse is not { } f || d >= f)
            && (overrideDate is not { } o || (followUp ? d >= o : d > o));

        var total = added;
        var count = 1;
        var earliest = date;
        foreach (var p in LeakRateMath.Additions(priors, "addition_date", "added_pounds"))
        {
            if (!Counts(p.Date)) continue;
            if (!exemptCounts && p.Reason is { } r && exempt.Contains(r)) continue;
            total += p.Pounds;
            count++;
            if (p.Date < earliest) earliest = p.Date;
        }

        var c = gate.Charge;
        var exceeds = LeakRateMath.ProductGreater([total, LeakRateMath.Percent], [gate.Limit, c]);
        var result = LeakRateMath.Decided(exceeds, total * LeakRateMath.Percent, c, gate, total, parameters);
        // the lower bound of the window (first day inside it): the latest of the period's first day, the first-use date and the override's first day
        var start = boundary ? periodStart : periodStart.AddDays(1);
        if (firstUse is { } fu && fu > start) start = fu;
        if (overrideDate is { } od && (followUp ? od : od.AddDays(1)) is var ob && ob > start) start = ob;
        result["window_start"] = LeakRateMath.Day(start);
        result[EarliestCounted] = LeakRateMath.Day(earliest);
        result["window_end"] = LeakRateMath.Day(date);
        result["included_count"] = LeakRateMath.Int(count);
        result["step1_sum"] = LeakRateMath.Exact(total, 1m);
        result["step2_ratio"] = LeakRateMath.Exact(total, c);
        result["step3_percent"] = LeakRateMath.Exact(total * LeakRateMath.Percent, c);
        return result;
    }
}
