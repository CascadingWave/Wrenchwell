using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

// Run 6 R2, RPT-11 (cost KPIs; every one needs_cost: the snapshot job always computes them, a reader without work_orders.view_costs at the
// site reads "restricted", contract 0). Frozen order costs only: a cost belongs to the site-local period of work_order.cost_frozen_at; a null
// parts cost is NOT AVAILABLE (never 0) and counted pre_cutover when the order has a used, issued or returned part line.

internal static class CostFacts
{
    public static async Task<(List<WoFact> Counted, Dictionary<string, int> Excluded, int PartsNotAvailable)> FrozenAsync(AppDbContext db, KpiSite site,
        DateTimeOffset from, DateTimeOffset until, bool includeImported, CancellationToken ct)
    {
        var (counted, excluded) = WoFacts.Filter(await WoFacts.LoadAsync(db, site.Id, WoFacts.ByCostFrozen, from, until, ct), includeImported);
        var notAvailable = counted.Count(w => w.PartsCost is null && w.HasPartLines);
        if (notAvailable > 0) excluded[KpiExclusions.PreCutover] = notAvailable;
        return (counted, excluded, notAvailable);
    }

    public static bool IncludeImported(KpiParameters p) => p.Has("include_imported") && p.Bool("include_imported");
}

/// <summary>Equal allocation of an order's frozen total over its non-removed asset lines (cents, remainder to the lowest sequence; RPT-11 AC3).</summary>
public static class CostAllocation
{
    public sealed class LineRow
    {
        public Guid OrderId { get; set; }
        public decimal Total { get; set; }
        public Guid AssetId { get; set; }
        public int Sequence { get; set; }
        public bool Imported { get; set; }
        public bool KpiExcluded { get; set; }
    }

    public static async Task<Dictionary<Guid, decimal>> PerAssetAsync(AppDbContext db, Guid siteId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct,
        Dictionary<string, int>? excluded = null)
    {
        var rows = await KpiSql.RowsAsync<LineRow>(db, ct, $$"""
            SELECT w.id AS "OrderId", w.total_cost AS "Total", l.asset_id AS "AssetId", l.sequence AS "Sequence", w.imported AS "Imported", w.kpi_excluded AS "KpiExcluded"
            FROM app.work_order w
            JOIN app.work_order_asset l ON l.org_id = w.org_id AND l.work_order_id = w.id AND l.removed_at IS NULL
            WHERE w.site_id = {0} AND {{KpiSql.InPopulation}} AND w.total_cost IS NOT NULL AND w.cost_frozen_at >= {1} AND w.cost_frozen_at < {2}
            ORDER BY w.id, l.sequence
            """, siteId, from, until);
        var result = new Dictionary<Guid, decimal>();
        foreach (var order in rows.GroupBy(r => r.OrderId))
        {
            var lines = order.OrderBy(l => l.Sequence).ToList();
            if (WorkOrderStates.Excluded(lines[0].Imported, lines[0].KpiExcluded, false) is { } reason)
            {
                if (excluded is not null) WorkOrderStates.Add(excluded, reason);
                continue;
            }

            var shares = KpiMoney.Allocate(lines[0].Total, lines.Count);
            for (var i = 0; i < lines.Count; i++) result[lines[i].AssetId] = result.GetValueOrDefault(lines[i].AssetId) + shares[i];
        }

        return result;
    }
}

/// <summary>cost.by_type (RPT-11 AC1, AC9): the known frozen labor + parts + other cost of orders frozen in the period; parts not available counted.</summary>
[RuleGoverned]
public sealed class CostByTypeCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "cost.by_type";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var (counted, excluded, na) = await CostFacts.FrozenAsync(db, site, KpiTime.From(site, at), KpiTime.Until(site, at), CostFacts.IncludeImported(parameters), ct);
        if (counted.Count == 0) return KpiFigures.None(Run6ReportingValues.ReasonNoData, excluded);
        var total = counted.Sum(w => (w.LaborCost ?? decimal.Zero) + (w.PartsCost ?? decimal.Zero) + (w.OtherCost ?? decimal.Zero));
        return KpiFigures.Amount(total, excluded, na);
    }
}

/// <summary>cost.per_wo (RPT-11 AC2): the frozen totals / the number of orders frozen in the period.</summary>
[RuleGoverned]
public sealed class CostPerWoCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "cost.per_wo";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var (counted, excluded, na) = await CostFacts.FrozenAsync(db, site, KpiTime.From(site, at), KpiTime.Until(site, at), CostFacts.IncludeImported(parameters), ct);
        var withTotal = counted.Where(w => w.TotalCost is not null).ToList();
        return KpiFigures.Ratio(withTotal.Sum(w => w.TotalCost!.Value), withTotal.Count, percent: false, excluded, na);
    }
}

/// <summary>cost.planned_vs_reactive (RPT-11 AC4): the frozen total of planned orders / the frozen total of all orders, as a percentage (RPT-09 classification).</summary>
[RuleGoverned]
public sealed class CostPlannedVsReactiveCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "cost.planned_vs_reactive";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var (counted, excluded, na) = await CostFacts.FrozenAsync(db, site, KpiTime.From(site, at), KpiTime.Until(site, at), CostFacts.IncludeImported(parameters), ct);
        var withTotal = counted.Where(w => w.TotalCost is not null).ToList();
        return KpiFigures.Ratio(withTotal.Where(w => w.Planned).Sum(w => w.TotalCost!.Value), withTotal.Sum(w => w.TotalCost!.Value), percent: true, excluded, na);
    }
}

/// <summary>cost.per_asset (RPT-11 AC3): the allocated frozen cost over the trailing window_months / the number of assets that carry it.</summary>
[RuleGoverned]
public sealed class CostPerAssetCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "cost.per_asset";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var from = KpiTime.StartOfDay(KpiPeriods.StartOf(Run6ReportingValues.PeriodMonth, at.ReferenceDate).AddMonths(1 - parameters.Int("window_months")), site);
        var excluded = KpiFigures.NewCounts();
        var perAsset = await CostAllocation.PerAssetAsync(db, site.Id, from, KpiTime.Until(site, at), ct, excluded);
        return KpiFigures.Ratio(perAsset.Values.Sum(), perAsset.Count, percent: false, excluded);
    }
}

/// <summary>cost.pct_of_rav (RPT-11 AC6): frozen totals over the trailing window_months / the replacement value of the site's in-service assets.</summary>
[RuleGoverned]
public sealed class CostPctOfRavCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "cost.pct_of_rav";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var from = KpiTime.StartOfDay(KpiPeriods.StartOf(Run6ReportingValues.PeriodMonth, at.ReferenceDate).AddMonths(1 - parameters.Int("window_months")), site);
        var (counted, excluded, na) = await CostFacts.FrozenAsync(db, site, from, KpiTime.Until(site, at), false, ct);
        var inService = (await DowntimeFacts.AssetsAsync(db, site.Id, ct)).Where(a => a.Status == "in_service").ToList();
        var noValue = inService.Count(a => a.ReplacementValue is null);
        if (noValue > 0) excluded[KpiExclusions.NoReplacementValue] = noValue;
        return KpiFigures.Ratio(counted.Sum(w => w.TotalCost ?? decimal.Zero), inService.Sum(a => a.ReplacementValue ?? decimal.Zero), percent: true, excluded, na);
    }
}

public sealed class DowntimeRateRow
{
    public string AppliesTo { get; set; } = default!;
    public Guid? AssetId { get; set; }
    public Guid? AssetClassId { get; set; }
    public decimal RatePerHour { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
}

public sealed class ClassParentRow
{
    public Guid Id { get; set; }
    public Guid? ParentClassId { get; set; }
}

/// <summary>
/// cost.downtime (RPT-11 AC5, RPT-13 rate source): the AST-29 definition (CostOfOwnershipCalculator.DowntimeDefinition) per period: each
/// COMPLETED unplanned interval's hours in the period (to two decimals) x the rate in force on the day it started (the asset's own rate, else its
/// class rate, walking up the class tree) or the version's flat rate, rounded to the cent and added; an open interval (ongoing) or one with no
/// rate (no_rate) is not costed and counted; planned and import intervals are left out and counted.
/// </summary>
[RuleGoverned]
public sealed class DowntimeCostCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => KpiCodes.DowntimeCost;

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var (from, until) = (KpiTime.From(site, at), KpiTime.Until(site, at));
        var assets = await DowntimeFacts.AssetsAsync(db, site.Id, ct);
        if (assets.Count == 0) return KpiFigures.None(Run6ReportingValues.ReasonNoData, KpiFigures.NewCounts());
        var flat = parameters.Text("rate_source") == "flat";
        decimal? flatRate = flat ? parameters.Decimal("flat_usd_per_hour") : null;
        if (flat && flatRate is null) return KpiFigures.None(Run6ReportingValues.ReasonNotSetUp, KpiFigures.NewCounts());
        var rows = await DowntimeFacts.ComputeAsync(db, assets, from, until, false, false, ct);
        List<DowntimeRateRow> rates = flat ? [] : await KpiSql.RowsAsync<DowntimeRateRow>(db, ct, """
            SELECT r.applies_to AS "AppliesTo", r.asset_id AS "AssetId", r.asset_class_id AS "AssetClassId", r.rate_per_hour AS "RatePerHour",
                   r.effective_from AS "EffectiveFrom", r.effective_to AS "EffectiveTo"
            FROM app.downtime_cost_rate r
            """);
        var parents = flat ? new Dictionary<Guid, Guid?>()
            : (await KpiSql.RowsAsync<ClassParentRow>(db, ct, """SELECT c.id AS "Id", c.parent_class_id AS "ParentClassId" FROM app.asset_class c""")).ToDictionary(c => c.Id, c => c.ParentClassId);
        var excluded = Reliability.Excluded(rows);
        var total = decimal.Zero;
        foreach (var r in rows)
        {
            // an interval still open at the as-of instant is not costed (counted when it ends)
            var ongoing = r.Counted.Count(s => s.End is null || s.End > until);
            if (ongoing > 0) excluded[KpiExclusions.Ongoing] = excluded.GetValueOrDefault(KpiExclusions.Ongoing) + ongoing;
            foreach (var (start, end, firstStart) in DowntimeFacts.Merge(r.Counted.Where(s => s.End is { } e && e <= until), from, until))
            {
                var rate = flatRate ?? RateOn(rates, parents, r.Asset, KpiTime.LocalDate(firstStart, site));
                if (rate is not { } perHour)
                {
                    WorkOrderStates.Add(excluded, KpiExclusions.NoRate);
                    continue;
                }

                total += KpiMoney.Cent(KpiMoney.HoursForCost(KpiTime.Hours(start, end)) * perHour);
            }
        }

        return KpiFigures.Amount(total, excluded);
    }

    private static decimal? RateOn(List<DowntimeRateRow> rates, Dictionary<Guid, Guid?> parents, KpiAssetRow asset, DateOnly day)
    {
        static bool InForce(DowntimeRateRow r, DateOnly d) => r.EffectiveFrom <= d && (r.EffectiveTo is null || r.EffectiveTo > d);
        var own = rates.Where(r => r.AppliesTo == "asset" && r.AssetId == asset.Id && InForce(r, day)).OrderByDescending(r => r.EffectiveFrom).FirstOrDefault();
        if (own is not null) return own.RatePerHour;
        var seen = new HashSet<Guid>();
        for (Guid? cls = asset.AssetClassId; cls is { } c && seen.Add(c); cls = parents.GetValueOrDefault(c))
        {
            var hit = rates.Where(r => r.AppliesTo == "asset_class" && r.AssetClassId == c && InForce(r, day)).OrderByDescending(r => r.EffectiveFrom).FirstOrDefault();
            if (hit is not null) return hit.RatePerHour;
        }

        return null;
    }
}

/// <summary>
/// cost.budget_vs_actual (RPT-27, contract 2): the actual frozen cost of the site's month / its budget, as a percentage, read through
/// BudgetService.MonthAsync and BudgetService.Lines (one owner per fact: the budget figures are never derived twice). The month is the site-local
/// month of the period's last day; a site and month with no budget line is not_set_up; per-category budget and actual are stored as the breakdown.
/// </summary>
[RuleGoverned]
public sealed class BudgetVsActualCalculator(BudgetService budgets) : IKpiCalculator
{
    public string Code => BudgetService.KpiCode;

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var month = await budgets.MonthAsync(site, KpiPeriods.StartOf(Run6ReportingValues.PeriodMonth, at.ReferenceDate), ct, KpiTime.Until(site, at)); // CSE-R6-09
        var lines = BudgetService.Lines(month);
        var excluded = KpiFigures.NewCounts();
        if (month.Excluded > 0) excluded[KpiExclusions.KpiExcluded] = month.Excluded;
        var detail = new System.Text.Json.Nodes.JsonObject();
        foreach (var l in lines) detail[l.Category] = new System.Text.Json.Nodes.JsonObject { ["budgetUsd"] = l.BudgetUsd, ["actualUsd"] = l.ActualUsd };
        var total = lines.Single(l => l.Category == BudgetService.Total);
        if (total.NotSetUp || total.BudgetUsd is not { } budget)
            return new KpiResult(null, null, null, Run6ReportingValues.ReasonNotSetUp, excluded, month.PartsNotAvailable, Detail: detail);
        return KpiFigures.Ratio(total.ActualUsd ?? decimal.Zero, budget, percent: true, excluded, month.PartsNotAvailable) with { Detail = detail };
    }
}
