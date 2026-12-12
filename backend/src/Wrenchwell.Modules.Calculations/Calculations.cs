using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Modules.Calculations;

// Run 9 R1 (PEN-06, PEN-07, PEN-09; D2): the pack-neutral calculations the core ships. Each is reviewed core code; a released
// version is never changed or removed (golden vector files per version). No regulatory number here: limits, windows and rounding
// are parameter-set data with a citation.

internal static class Common
{
    public static readonly CalcField RoundingMode = new("rounding_mode", CalcValueTypes.Text);
    public static readonly CalcField RoundingScale = new("rounding_scale", CalcValueTypes.Integer);

    public static string Rounded(decimal value, CalcArgs parameters)
    {
        var scale = parameters.Integer(RoundingScale.Name);
        if (scale < 0 || scale > 12) throw new CalcInputException(RoundingScale.Name, "The rounding scale is 0 to 12 decimals.");
        return CalcMath.Format(CalcMath.Round(value, scale, parameters.Text(RoundingMode.Name)), scale);
    }
}

/// <summary>ratio_annualized v1: rate_percent = quantity_added / charge x 365 / days(period_start, period_end) x 100, rounded by the set.</summary>
public sealed class RatioAnnualizedV1 : ICalculation
{
    private const decimal DaysPerYear = 365m; // arithmetic constant of the formula (a year of days), not a regulatory figure
    private const decimal Percent = 100m;

    public string Name => "ratio_annualized";

    public int Version => 1;

    public CalcDescriptor Descriptor { get; } = new(
        "Annualized ratio of a quantity added to a reference quantity",
        "Core arithmetic; the pack parameter set carries the citation of its limit",
        [new("quantity_added", CalcValueTypes.Decimal, Scale: 3), new("charge", CalcValueTypes.Decimal, Scale: 3), new("period_start", CalcValueTypes.Date), new("period_end", CalcValueTypes.Date)],
        [new("rate_percent", CalcValueTypes.Decimal, "percent")],
        [new("limit", CalcValueTypes.Decimal, "percent"), Common.RoundingMode, Common.RoundingScale],
        [new CalcEventSpec("limit_exceeded", "rate_percent", CalcComparisons.Gt, "limit")]);

    public IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(parameters);
        var added = inputs.Decimal("quantity_added");
        var charge = inputs.Decimal("charge");
        var start = inputs.Date("period_start");
        var end = inputs.Date("period_end");
        if (charge <= 0) throw new CalcInputException("charge", "The charge must be greater than 0.");
        var days = end.DayNumber - start.DayNumber;
        if (days <= 0) throw new CalcInputException("period_end", "The period end must be after the period start.");
        var rate = added / charge * DaysPerYear / days * Percent;
        return new Dictionary<string, string>(StringComparer.Ordinal) { ["rate_percent"] = Common.Rounded(rate, parameters) };
    }
}

/// <summary>difference_from_reference v1: difference = reading - reference; within_tolerance = |difference| &lt;= tolerance.</summary>
public sealed class DifferenceFromReferenceV1 : ICalculation
{
    public string Name => "difference_from_reference";

    public int Version => 1;

    public CalcDescriptor Descriptor { get; } = new(
        "Difference of a reading from a reference value",
        "Core arithmetic; the pack parameter set carries the citation of its tolerance",
        [new("reading", CalcValueTypes.Decimal), new("reference", CalcValueTypes.Decimal)],
        [new("difference", CalcValueTypes.Decimal), new("within_tolerance", CalcValueTypes.Bool)],
        [new("tolerance", CalcValueTypes.Decimal), Common.RoundingMode, Common.RoundingScale],
        []);

    public IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(parameters);
        var difference = inputs.Decimal("reading") - inputs.Decimal("reference");
        var tolerance = parameters.Decimal("tolerance");
        var rounded = Common.Rounded(difference, parameters);
        var within = Math.Abs(difference) <= tolerance; // R1-FIX F7: the EXACT difference is compared; the stored difference stays rounded
        return new Dictionary<string, string>(StringComparer.Ordinal) { ["difference"] = rounded, ["within_tolerance"] = within ? "true" : "false" };
    }
}

/// <summary>
/// running_total v1 (series, PEN-09): total = quantity plus the quantities of the prior runs. The RUNNER chooses the priors (the
/// current runs of the series inside window_days before this run's occurred time) and stores their ids, so a replay needs no query.
/// </summary>
public sealed class RunningTotalV1 : ICalculation
{
    public string Name => "running_total";

    public int Version => 1;

    public CalcDescriptor Descriptor { get; } = new(
        "Running total of a quantity over a window",
        "Core arithmetic; the pack parameter set carries the citation of its window and limit",
        [new("quantity", CalcValueTypes.Decimal, Scale: 3)],
        [new("total", CalcValueTypes.Decimal)],
        [new("window_days", CalcValueTypes.Integer), new("limit", CalcValueTypes.Decimal), Common.RoundingMode, Common.RoundingScale],
        [new CalcEventSpec("limit_exceeded", "total", CalcComparisons.Gt, "limit")],
        CalcSeriesScopes.Series);

    public IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(parameters);
        var total = inputs.Decimal("quantity");
        foreach (var p in priors ?? [])
        {
            if (p.Inputs.TryGetValue("quantity", out var q)) total += CalcMath.ParseDecimal("quantity", q, null);
        }

        return new Dictionary<string, string>(StringComparer.Ordinal) { ["total"] = Common.Rounded(total, parameters) };
    }
}

/// <summary>The registry (D2): resolves (name, version) from DI; a duplicate (name, version) stops startup naming it (PEN-06-AC9).</summary>
public sealed class CalculationRegistry : ICalculationRegistry
{
    public CalculationRegistry(IEnumerable<ICalculation> calculations)
    {
        ArgumentNullException.ThrowIfNull(calculations);
        All = calculations.OrderBy(c => c.Name, StringComparer.Ordinal).ThenBy(c => c.Version).ToList();
        var duplicate = All.GroupBy(c => (c.Name, c.Version)).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Calculation {duplicate.Key.Name} version {duplicate.Key.Version} is registered more than once.");
        }
    }

    public IReadOnlyList<ICalculation> All { get; }

    /// <summary>The named calculation at <paramref name="version"/>, or its highest registered version when none is given.</summary>
    public ICalculation? Find(string name, int? version = null) =>
        All.Where(c => string.Equals(c.Name, name, StringComparison.Ordinal) && (version is null || c.Version == version))
            .OrderByDescending(c => c.Version).FirstOrDefault();
}
