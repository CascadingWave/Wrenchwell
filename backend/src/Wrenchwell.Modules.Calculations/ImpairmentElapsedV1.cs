using System.Globalization;
using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// Run 13b R2 (HR8, HCF-25): impairment_elapsed v1. Inputs start_at and end_at (ISO 8601 instants as text) and limit_hours (the caller passes
/// the value of the organization's materialized clock template version: the limit has ONE owner, the template, never a parameter set).
/// Results elapsed_seconds, elapsed_minutes (truncated) and over_limit (strictly more than).
/// </summary>
public sealed class ImpairmentElapsedV1 : ICalculation
{
    public string Name => "impairment_elapsed";

    public int Version => 1;

    public CalcDescriptor Descriptor { get; } = new(
        "Elapsed time between two instants against a limit in whole hours",
        "Core arithmetic; the limit is the clock template value the caller passes with its citation",
        [new("start_at", CalcValueTypes.Text), new("end_at", CalcValueTypes.Text), new("limit_hours", CalcValueTypes.Integer)],
        [new("elapsed_seconds", CalcValueTypes.Integer), new("elapsed_minutes", CalcValueTypes.Integer), new("over_limit", CalcValueTypes.Bool)],
        [],
        []);

    public IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var start = Instant(inputs.Text("start_at"), "start_at");
        var end = Instant(inputs.Text("end_at"), "end_at");
        if (end < start) throw new CalcInputException("end_at", "The end must not be before the start.");
        var limit = inputs.Integer("limit_hours");
        if (limit <= 0) throw new CalcInputException("limit_hours", "The limit is a whole number of hours greater than 0.");
        var r = ImpairmentElapsedMath.Compute(start, end, end, limit);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["elapsed_seconds"] = r.ElapsedSeconds.ToString(CultureInfo.InvariantCulture), ["elapsed_minutes"] = r.ElapsedMinutes.ToString(CultureInfo.InvariantCulture),
            ["over_limit"] = r.OverLimit ? "true" : "false",
        };
    }

    private static DateTimeOffset Instant(string text, string field) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToUniversalTime()
            : throw new CalcInputException(field, "Enter an ISO 8601 instant.");
}
