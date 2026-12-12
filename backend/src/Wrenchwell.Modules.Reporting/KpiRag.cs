using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>Unit conversions of the reporting figures (not thresholds): a percent band is a share of 100.</summary>
public static class KpiUnits
{
    public const decimal PercentScale = 100m;

    /// <summary>Decimal places of a stored KPI figure (numeric(18,4), R 2.7).</summary>
    public const int Scale = 4;
}

/// <summary>
/// RAG status against a target (RPT-14, R 5.1, contract 6): the amber band comes from rule data reporting.rag.amber_band_pct (no literal).
/// Higher is better: on at or above the target, near when below it by no more than the band, off beyond. Lower is better: the mirror. No
/// target or no value: no status. Shown as a word (never colour alone): On target, Near target, Off target.
/// </summary>
[RuleGoverned]
public sealed class KpiRag(RuleLookup rules)
{
    public const string On = "on";
    public const string Near = "near";
    public const string Off = "off";

    private decimal? _band;

    public async Task<decimal> BandAsync(CancellationToken ct) =>
        _band ??= (await rules.GetAsync(ReportingRules.RagSet, ReportingRules.AmberBandPct, null, ct)).Number
                  ?? throw new InvalidOperationException($"Rule {ReportingRules.RagSet}/{ReportingRules.AmberBandPct} is not a number.");

    public static string? Status(decimal? value, decimal? target, string? targetDirection, decimal bandPct)
    {
        if (value is not { } v || target is not { } t || targetDirection is null) return null;
        var share = bandPct / KpiUnits.PercentScale;
        if (targetDirection == Run6ReportingValues.TargetHigherIsBetter)
        {
            if (v >= t) return On;
            return v >= t * (decimal.One - share) ? Near : Off;
        }

        if (v <= t) return On;
        return v <= t * (decimal.One + share) ? Near : Off;
    }

    public static string? Text(string? rag) => rag switch
    {
        On => "On target",
        Near => "Near target",
        Off => "Off target",
        _ => null,
    };
}
