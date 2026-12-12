using System.Globalization;
using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// Run 15 R6 (FDA-27; spec Pack D R6 3.5; PD26; F1684): tolerance_compare v1, the difference of a reading from a reference judged against a
/// tolerance the customer enters. Deterministic exact decimal arithmetic (never binary floating point, never a model):
/// difference = reading - reference; limit by mode (absolute: the tolerance; percent_of_reading: |reading| x tolerance / 100, the base is the
/// reading being judged; percent_of_span: span x tolerance / 100); within_tolerance = |difference| &lt;= limit, compared EXACT (inclusive).
/// F1684 (Developer ruling): the comparison is always exact, as the database re-check (ck_calibration_point_run_limits) requires; the rounding
/// rule (rounding_scale, data marked unverified) applies to the DISPLAYED difference only and is shown in the formula text. The shipped
/// compare_rounding is exact; any other compare_rounding value is refused. Results are formatted at scale 12 (6 + 4 + 2, the finest exact scale).
/// No tolerance, interval or regulatory number lives here: every tolerance is the customer's input.
/// </summary>
public sealed class ToleranceCompareV1 : ICalculation
{
    private const string Exact = "exact";
    private const decimal Hundred = 100m; // arithmetic constant of a percentage, not a regulatory figure
    private const int ResultScale = 12;
    private const int InputScale = 6;
    private const int PercentDecimals = 4;
    private const int MaxRoundingScale = 12;

    public const string ModeAbsolute = "absolute";
    public const string ModePercentOfReading = "percent_of_reading";
    public const string ModePercentOfSpan = "percent_of_span";

    private static readonly string[] Modes = [ModeAbsolute, ModePercentOfReading, ModePercentOfSpan];

    public string Name => "tolerance_compare";

    public int Version => 1;

    public CalcDescriptor Descriptor { get; } = new(
        "Difference of a reading from a reference against a tolerance",
        "Core arithmetic; the tolerance is entered by the customer; the rounding set carries its own citation",
        [
            new("reading", CalcValueTypes.Decimal, Scale: InputScale), new("reference", CalcValueTypes.Decimal, Scale: InputScale), new("tolerance_mode", CalcValueTypes.Text),
            new("tolerance_value", CalcValueTypes.Decimal, Scale: InputScale), new("span", CalcValueTypes.Decimal, Scale: InputScale, Required: false),
        ],
        [
            new("difference", CalcValueTypes.Decimal), new("abs_difference", CalcValueTypes.Decimal), new("limit", CalcValueTypes.Decimal),
            new("within_tolerance", CalcValueTypes.Bool), new("formula_text", CalcValueTypes.Text),
        ],
        [new("compare_rounding", CalcValueTypes.Text), new("rounding_scale", CalcValueTypes.Integer)],
        []);

    public IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(parameters);
        var scale = parameters.Integer("rounding_scale");
        if (scale < 0 || scale > MaxRoundingScale) throw new CalcInputException("rounding_scale", "The rounding scale is 0 to 12 decimals.");
        var rounding = parameters.Text("compare_rounding");
        if (rounding != Exact)
        {
            // F1684: the comparison is exact; a rounded comparison would judge a reading differently from the stored exact limit
            throw new CalcInputException("compare_rounding", "The comparison is exact; compare_rounding must be exact (the rounding set applies to the displayed difference only).");
        }

        var mode = inputs.Has("tolerance_mode") ? inputs.Text("tolerance_mode").Trim() : throw new CalcInputException("tolerance_mode", "Choose the tolerance mode.");
        if (!Modes.Contains(mode, StringComparer.Ordinal)) throw new CalcInputException("tolerance_mode", "Choose absolute, percent_of_reading or percent_of_span.");
        var reading = inputs.Decimal("reading");
        var reference = inputs.Decimal("reference");
        var tolerance = inputs.Decimal("tolerance_value");
        if (tolerance < 0) throw new CalcInputException("tolerance_value", "A tolerance cannot be negative.");
        if (mode != ModeAbsolute)
        {
            if (tolerance > Hundred) throw new CalcInputException("tolerance_value", "A percentage tolerance is at most 100.");
            if (decimal.Round(tolerance, PercentDecimals) != tolerance) throw new CalcInputException("tolerance_value", "A percentage tolerance takes at most 4 decimals.");
        }

        decimal? span = null;
        if (mode == ModePercentOfSpan)
        {
            if (!inputs.Has("span")) throw new CalcInputException("span", "Enter the span of the instrument for a percent-of-span tolerance.");
            span = inputs.Decimal("span");
            if (span <= 0) throw new CalcInputException("span", "The span must be greater than 0.");
        }

        // Run 15 G4 (OR37-7): a result past the decimal range is the field's input error (422 at the API), never an unhandled OverflowException
        decimal difference;
        try
        {
            difference = reading - reference;
        }
        catch (OverflowException)
        {
            throw new CalcInputException("reading", "The reading and the reference are too far apart to compare.");
        }

        var abs = Math.Abs(difference);
        decimal limit;
        try
        {
            limit = mode switch
            {
                ModeAbsolute => tolerance,
                ModePercentOfReading => Math.Abs(reading) * tolerance / Hundred,
                _ => span!.Value * tolerance / Hundred,
            };
        }
        catch (OverflowException)
        {
            throw mode == ModePercentOfSpan
                ? new CalcInputException("span", "The span is too large for this tolerance.")
                : new CalcInputException("reading", "The reading is too large for this tolerance.");
        }
        var within = abs <= limit; // inclusive, exact (F1684)
        var shown = CalcMath.Round(difference, scale, CalcRoundingModes.HalfAwayFromZero);
        var formula = FormulaText(mode, reading, reference, tolerance, span, abs, limit, within, shown, scale);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["difference"] = CalcMath.Format(difference, ResultScale), ["abs_difference"] = CalcMath.Format(abs, ResultScale), ["limit"] = CalcMath.Format(limit, ResultScale),
            ["within_tolerance"] = within ? "true" : "false", ["formula_text"] = formula,
        };
    }

    /// <summary>The formula in force with the run's numbers (invariant culture), the verdict, and the displayed difference at the rounding scale.</summary>
    private static string FormulaText(string mode, decimal reading, decimal reference, decimal tolerance, decimal? span, decimal abs, decimal limit, bool within, decimal shown, int scale)
    {
        string In(decimal d) => CalcMath.Format(d, InputScale);
        string Out(decimal d) => CalcMath.Format(d, ResultScale);
        var limitText = mode switch
        {
            ModeAbsolute => $"limit = {Out(limit)}",
            ModePercentOfReading => $"limit = |{In(reading)}| x {In(tolerance)} / 100 = {Out(limit)}",
            _ => $"limit = {In(span!.Value)} x {In(tolerance)} / 100 = {Out(limit)}",
        };
        var verdict = within ? "true" : "false";
        return string.Create(CultureInfo.InvariantCulture,
            $"{mode}: |{In(reading)} - {In(reference)}| = {Out(abs)}; {limitText}; {Out(abs)} <= {Out(limit)} is {verdict} (compared exact; difference shown at {scale} decimals: {CalcMath.Format(shown, scale)})");
    }
}
