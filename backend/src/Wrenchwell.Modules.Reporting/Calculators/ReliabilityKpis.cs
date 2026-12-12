using System.Text.Json.Nodes;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

// Run 6 R2, RPT-10 (asset and reliability KPIs). Downtime is derived from app.asset_status_event (DowntimeFacts, rules (a) to (f)); failures
// are breakdown order lines (FailureLines). The assets of a site are those whose location's nearest site ancestor is the site.

/// <summary>asset.downtime_hours (RPT-10 AC2, AC3): unplanned downtime hours of the site's assets in the period (merged, clipped); planned and import intervals counted.</summary>
[RuleGoverned]
public sealed class DowntimeHoursCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "asset.downtime_hours";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var assets = await DowntimeFacts.AssetsAsync(db, site.Id, ct);
        if (assets.Count == 0) return KpiFigures.None(Run6ReportingValues.ReasonNoData, KpiFigures.NewCounts());
        var rows = await DowntimeFacts.ComputeAsync(db, assets, KpiTime.From(site, at), KpiTime.Until(site, at), parameters.Bool("include_planned"),
            parameters.Bool("include_imported"), ct);
        var excluded = Reliability.Excluded(rows);
        var breakdown = new Dictionary<string, int>(StringComparer.Ordinal);
        var ongoing = rows.Sum(r => r.OpenIntervals);
        if (ongoing > 0) breakdown[KpiExclusions.Ongoing] = ongoing;
        return KpiFigures.Amount(rows.Sum(r => r.DowntimeHours), excluded, breakdown: breakdown);
    }
}

internal static class Reliability
{
    public static Dictionary<string, int> Excluded(IEnumerable<AssetDowntime> rows)
    {
        var excluded = KpiFigures.NewCounts();
        foreach (var r in rows)
        {
            if (r.ImportedIntervals > 0) excluded[KpiExclusions.Imported] = excluded.GetValueOrDefault(KpiExclusions.Imported) + r.ImportedIntervals;
            if (r.PlannedIntervals > 0) excluded[KpiExclusions.Planned] = excluded.GetValueOrDefault(KpiExclusions.Planned) + r.PlannedIntervals;
        }

        return excluded;
    }

    /// <summary>Operating hours: scheduled hours minus planned downtime minus unplanned downtime (the availability numerator and the MTBF numerator).</summary>
    public static decimal Operating(IEnumerable<AssetDowntime> rows) => rows.Sum(r => r.ScheduledHours - r.PlannedHours - r.DowntimeHours);

    /// <summary>Failure lines that count (K301 rule on the order; imported orders always left out of the reliability KPIs without include_imported).</summary>
    public static (List<FailureLine> Counted, Dictionary<string, int> Excluded) Failures(IEnumerable<FailureLine> lines, bool includeImported)
    {
        var excluded = KpiFigures.NewCounts();
        var counted = new List<FailureLine>();
        foreach (var l in lines)
        {
            if (WorkOrderStates.Excluded(l.Imported, l.KpiExcluded, includeImported) is { } reason) WorkOrderStates.Add(excluded, reason);
            else counted.Add(l);
        }

        return (counted, excluded);
    }
}

/// <summary>asset.availability_pct (RPT-10 AC2): (scheduled - planned - unplanned downtime) / (scheduled - planned), calendar 24 x 7 in the site zone.</summary>
[RuleGoverned]
public sealed class AvailabilityCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "asset.availability_pct";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var assets = await DowntimeFacts.AssetsAsync(db, site.Id, ct);
        var rows = await DowntimeFacts.ComputeAsync(db, assets, KpiTime.From(site, at), KpiTime.Until(site, at), false, false, ct);
        var scheduled = rows.Sum(r => r.ScheduledHours - r.PlannedHours);
        return KpiFigures.Ratio(Reliability.Operating(rows), scheduled, percent: true, Reliability.Excluded(rows));
    }
}

/// <summary>
/// asset.mtbf_hours (RPT-10 AC2, AC4, AC5): operating hours / failures (lines with a known failure time in the period); the failure count is
/// stored (M070 failure_count); no failure or fewer than min_failures = not_available (never 0, never infinity); an empty site = no_data.
/// </summary>
[RuleGoverned]
public sealed class MtbfCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "asset.mtbf_hours";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var (from, until) = (KpiTime.From(site, at), KpiTime.Until(site, at));
        var assets = await DowntimeFacts.AssetsAsync(db, site.Id, ct);
        var rows = await DowntimeFacts.ComputeAsync(db, assets, from, until, false, false, ct);
        var (failures, excluded) = Reliability.Failures(await FailureLines.ByFailureAsync(db, site.Id, from, until, ct), false);
        foreach (var (k, n) in Reliability.Excluded(rows)) excluded[k] = excluded.GetValueOrDefault(k) + n;
        var operating = Reliability.Operating(rows);
        var count = failures.Count;
        if (count == 0 && rows.Sum(r => r.ScheduledHours) == decimal.Zero) return KpiFigures.None(Run6ReportingValues.ReasonNoData, excluded, failureCount: count);
        if (count == 0 || count < parameters.Int("min_failures"))
            return new KpiResult(operating, count, null, Run6ReportingValues.ReasonNotAvailable, excluded, 0, FailureCount: count);
        return KpiFigures.Ratio(operating, count, percent: false, excluded, failureCount: count);
    }
}

/// <summary>
/// asset.mttr_hours (RPT-10 AC1): mean of (first completion - failure start) over the lines of breakdown orders first completed in the period;
/// the failure start falls back to the request's submission when no failure time is recorded and it is not marked unknown; failure time unknown,
/// no start at all and a completion before the start are left out and counted, as are kpi_excluded and imported orders.
/// </summary>
[RuleGoverned]
public sealed class MttrCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "asset.mttr_hours";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var lines = await FailureLines.ByCompletionAsync(db, site.Id, KpiTime.From(site, at), KpiTime.Until(site, at), ct);
        var (counted, excluded) = Reliability.Failures(lines, parameters.Bool("include_imported"));
        decimal hours = decimal.Zero;
        var n = 0;
        var basis = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var l in counted)
        {
            DateTimeOffset start;
            if (l.FailureOccurredAt is { } f)
            {
                start = f;
                WorkOrderStates.Add(basis, "failure_time");
            }
            else if (l.FailureTimeUnknown)
            {
                WorkOrderStates.Add(excluded, KpiExclusions.FailureTimeUnknown);
                continue;
            }
            else if (l.RequestSubmittedAt is { } r)
            {
                start = r;
                WorkOrderStates.Add(basis, "request_time");
            }
            else
            {
                WorkOrderStates.Add(excluded, KpiExclusions.NoFailureTime);
                continue;
            }

            if (l.FirstCompletedAt is not { } done || done < start)
            {
                WorkOrderStates.Add(excluded, KpiExclusions.TimeOrderInvalid);
                continue;
            }

            hours += KpiTime.Hours(start, done);
            n++;
        }

        return KpiFigures.Ratio(hours, n, percent: false, excluded, breakdown: basis);
    }
}

/// <summary>asset.failures_by_mode (RPT-10 AC5): failure lines in the period grouped by cause; lines without a cause form the counted "Not specified" group.</summary>
[RuleGoverned]
public sealed class FailuresByModeCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "asset.failures_by_mode";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var (counted, excluded) = Reliability.Failures(await FailureLines.ByFailureAsync(db, site.Id, KpiTime.From(site, at), KpiTime.Until(site, at), ct),
            parameters.Bool("include_imported"));
        var groups = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var l in counted) WorkOrderStates.Add(groups, l.CauseLabel ?? "Not specified");
        return KpiFigures.Count(counted.Count, excluded, groups);
    }
}

/// <summary>
/// asset.bad_actors (RPT-10 AC6): a LIVE list (never snapshotted) of the top_n assets over the trailing window_days ending today in the site
/// zone, ranked by unplanned downtime hours (ties: failures, then tag), by failures (ties: hours, then tag) or by allocated frozen cost (the
/// ranking only: no cost value is ever returned here). The value is the number of assets listed.
/// </summary>
[RuleGoverned]
public sealed class BadActorsCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "asset.bad_actors";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var until = KpiTime.Until(site, at);
        var from = KpiTime.StartOfDay(at.ReferenceDate.AddDays(1 - parameters.Int("window_days")), site);
        var assets = await DowntimeFacts.AssetsAsync(db, site.Id, ct);
        var rows = await DowntimeFacts.ComputeAsync(db, assets, from, until, false, false, ct);
        var (failures, excluded) = Reliability.Failures(await FailureLines.ByFailureAsync(db, site.Id, from, until, ct), false);
        foreach (var (k, n) in Reliability.Excluded(rows)) excluded[k] = excluded.GetValueOrDefault(k) + n;
        var failuresOf = failures.GroupBy(f => f.AssetId).ToDictionary(g => g.Key, g => g.Count());
        var costOf = parameters.Text("rank_by") == "cost" ? await CostAllocation.PerAssetAsync(db, site.Id, from, until, ct) : [];
        var ranked = rows.Select(r => (r.Asset, Hours: r.DowntimeHours, Failures: failuresOf.GetValueOrDefault(r.Asset.Id), Cost: costOf.GetValueOrDefault(r.Asset.Id)))
            .Where(x => x.Hours > decimal.Zero || x.Failures > 0 || x.Cost > decimal.Zero);
        ranked = parameters.Text("rank_by") switch
        {
            "failures" => ranked.OrderByDescending(x => x.Failures).ThenByDescending(x => x.Hours).ThenBy(x => x.Asset.Tag, StringComparer.Ordinal),
            "cost" => ranked.OrderByDescending(x => x.Cost).ThenByDescending(x => x.Hours).ThenBy(x => x.Asset.Tag, StringComparer.Ordinal),
            _ => ranked.OrderByDescending(x => x.Hours).ThenByDescending(x => x.Failures).ThenBy(x => x.Asset.Tag, StringComparer.Ordinal),
        };
        var top = ranked.Take(parameters.Int("top_n")).ToList();
        var items = new JsonArray();
        var rank = 0;
        foreach (var x in top)
        {
            rank++;
            items.Add(new JsonObject
            {
                ["rank"] = rank, ["assetId"] = x.Asset.Id, ["tag"] = x.Asset.Tag, ["name"] = x.Asset.Name, ["downtimeHours"] = KpiFigures.Round(x.Hours), ["failures"] = x.Failures,
            });
        }

        // CSE-R6-07: the ranking cost of the listed assets travels with the result (never stored or returned) so a multi-site merge re-ranks on it
        return new KpiResult(top.Count, null, top.Count, null, excluded, 0, Items: items,
            RankCost: costOf.Count == 0 ? null : top.ToDictionary(x => x.Asset.Id, x => x.Cost), RankHours: top.ToDictionary(x => x.Asset.Id, x => x.Hours));
    }
}
