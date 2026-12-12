using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// leak_rate_annualized_shadow v1 (Run 14 R3, REF-25; spec R3 4; RR9): the annualizing arithmetic run beside the official method for comparison
/// only ("not the record"). The same inputs, parameters, state precedence and exact cross-multiplication as leak_rate_annualized (the shared
/// LeakRateMath through the official class), but it declares NO events, so a shadow result can never start a clock or reach a regulated record.
/// </summary>
public sealed class LeakRateAnnualizedShadowV1 : ICalculation
{
    private static readonly LeakRateAnnualizedV1 Official = new();

    public string Name => "leak_rate_annualized_shadow";

    public int Version => 1;

    public CalcDescriptor Descriptor { get; } = LeakRateMath.ShadowOf(Official.Descriptor, "Annualized leak rate, shadow (comparison only, not the record)");

    public IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors) =>
        Official.Calculate(inputs, parameters, priors);
}

