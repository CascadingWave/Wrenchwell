using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// seasonal_variance_check v1 (Run 14 R2, REF-13; spec 2.6): a removal is recorded; an addition coded seasonal variance passes only when the
/// season change is confirmed, a non-voided prior removal dated on or before it exists, the addition is dated before the removal date plus
/// window_months, and its pounds do not exceed what the removal left after the passed seasonal additions dated on or after it. Decided on
/// exact decimals; no events and no limit (the window is parameter-set data with a citation).
/// </summary>
public sealed class SeasonalVarianceCheckV1 : ICalculation
{
    private const string WindowMonths = "window_months";
    private const string Removal = "removal";
    private const string Addition = "addition";
    private const string Failed = "check_failed";
    private const string Pass = "pass";

    public string Name => "seasonal_variance_check";

    public int Version => 1;

    public CalcDescriptor Descriptor { get; } = new(
        "Seasonal variance check of a refill against an earlier removal",
        "Core arithmetic; the pack parameter set carries the citation of its seasonal period",
        [
            new("movement", CalcValueTypes.Text), new("pounds", CalcValueTypes.Decimal, "lb", LeakRateMath.PoundsScale), new("movement_date", CalcValueTypes.Date),
            new("confirmed_season_change", CalcValueTypes.Bool, Required: false), new("voided", CalcValueTypes.Bool, Required: false),
            new("transaction_id", CalcValueTypes.Text, Required: false),
        ],
        [
            new("state", CalcValueTypes.Text), new("state_reason", CalcValueTypes.Text), new("removed_pounds", CalcValueTypes.Decimal, "lb", LeakRateMath.PoundsScale, Required: false),
            new("removal_date", CalcValueTypes.Date, Required: false), new("available_pounds", CalcValueTypes.Decimal, "lb", LeakRateMath.PoundsScale, Required: false),
            new("margin_pounds", CalcValueTypes.Decimal, "lb", LeakRateMath.PoundsScale, Required: false), new("period_end_exclusive", CalcValueTypes.Date, Required: false),
        ],
        [new(WindowMonths, CalcValueTypes.Integer)],
        [],
        CalcSeriesScopes.Series);

    public IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(parameters);
        var movement = inputs.Text("movement");
        var pounds = inputs.Decimal("pounds");
        var date = inputs.Date("movement_date");
        if (movement is not (Removal or Addition)) throw new CalcInputException("movement", "The movement is removal or addition.");
        if (LeakRateMath.Flag(inputs, "voided")) return LeakRateMath.NoRate(LeakRateMath.StateNotRequired, "voided_by_reversal");
        if (movement == Removal) return LeakRateMath.NoRate("recorded", "seasonal_removal");

        var months = parameters.Integer(WindowMonths);
        if (months <= 0) throw new CalcInputException(WindowMonths, "The seasonal period is at least 1 month.");
        if (!LeakRateMath.Flag(inputs, "confirmed_season_change")) return LeakRateMath.NoRate(Failed, "season_change_not_confirmed");

        // the non-voided prior movements with a parseable date and pounds, each with its movement kind and stored result state
        var moves = (priors ?? []).Select(p => (Kind: p.Inputs.TryGetValue("movement", out var m) ? m : null, Parsed: LeakRateMath.Additions([p], "movement_date", "pounds")))
            .Where(x => x.Parsed.Count == 1).Select(x => (x.Kind, Move: x.Parsed[0])).ToList();
        LeakRateMath.Prior? removal = null;
        foreach (var (kind, move) in moves)
        {
            if (kind != Removal || move.Date > date) continue;
            if (removal is null || move.Date >= removal.Date) removal = move;
        }

        if (removal is null) return LeakRateMath.NoRate(Failed, "no_prior_removal");
        var consumed = moves.Where(x => x.Kind == Addition && x.Move.Date >= removal.Date && x.Move.Results.TryGetValue("state", out var s) && s == Pass).Sum(x => x.Move.Pounds);

        var end = removal.Date.AddMonths(months);
        var available = removal.Pounds - consumed;
        var result = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["removed_pounds"] = LeakRateMath.Pounds(removal.Pounds), ["removal_date"] = LeakRateMath.Day(removal.Date), ["available_pounds"] = LeakRateMath.Pounds(available),
            ["margin_pounds"] = LeakRateMath.Pounds(available - pounds), ["period_end_exclusive"] = LeakRateMath.Day(end),
        };
        (result["state"], result["state_reason"]) = date >= end ? (Failed, "outside_period") : pounds > available ? (Failed, "exceeds_removed") : (Pass, LeakRateMath.ReasonComputed);
        return result;
    }
}
