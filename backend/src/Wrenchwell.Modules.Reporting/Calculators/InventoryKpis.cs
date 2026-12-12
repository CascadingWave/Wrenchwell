using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

// Run 6 R2, RPT-12 (inventory KPIs; A3 reservation-based fill rate and stockouts). The site of a stock fact is the bin's or storeroom's site
// (app.stock_location.site_id; ledger rows carry site_id). Value KPIs are needs_cost (restricted without view_costs at the site, contract 0).

public sealed class StockPartRow
{
    public Guid PartId { get; set; }
    public decimal OnHand { get; set; }
    public decimal? AverageUnitCost { get; set; }
    public DateTimeOffset? LastIssueAt { get; set; }
    public DateTimeOffset? FirstTransactionAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal static class StockFacts
{
    /// <summary>On hand per part at the site (every bin, closed bins included: C8), the valuation unit cost (part_valuation, OR1) and the last issue before <paramref name="until"/>.</summary>
    public static Task<List<StockPartRow>> PartsAsync(AppDbContext db, Guid siteId, DateTimeOffset until, CancellationToken ct) =>
        KpiSql.RowsAsync<StockPartRow>(db, ct, """
            SELECT b.part_id AS "PartId", sum(b.on_hand) AS "OnHand", max(pv.valuation_unit_cost_usd) AS "AverageUnitCost",
                   (SELECT max(t.recorded_at) FROM app.stock_transaction t WHERE t.org_id = p.org_id AND t.part_id = p.id AND t.site_id = {0} AND t.kind = 'issue' AND t.recorded_at < {1}) AS "LastIssueAt",
                   p.first_transaction_at AS "FirstTransactionAt", p.created_at AS "CreatedAt"
            FROM app.stock_balance b
            JOIN app.stock_location l ON l.org_id = b.org_id AND l.id = b.bin_id
            JOIN app.part p ON p.org_id = b.org_id AND p.id = b.part_id
            LEFT JOIN app.part_valuation pv ON pv.org_id = b.org_id AND pv.part_id = b.part_id -- Run 16 R1 (INV-14c): valuation cost (= average under the average method)
            WHERE l.site_id = {0}
            GROUP BY b.part_id, p.org_id, p.id, p.first_transaction_at, p.created_at
            """, siteId, until);
}

/// <summary>inv.stock_value (RPT-12 AC1; OR1): on hand x the valuation unit cost (part_valuation: average, or FIFO open value per open unit) at the site; a part with stock and no cost is unpriced, left out and counted.</summary>
[RuleGoverned]
public sealed class StockValueCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "inv.stock_value";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var parts = await StockFacts.PartsAsync(db, site.Id, KpiTime.Until(site, at), ct);
        if (parts.Count == 0) return KpiFigures.None(Run6ReportingValues.ReasonNoData, KpiFigures.NewCounts());
        var excluded = KpiFigures.NewCounts();
        var unpriced = parts.Count(p => p.OnHand > decimal.Zero && p.AverageUnitCost is null);
        if (unpriced > 0) excluded[KpiExclusions.Unpriced] = unpriced;
        var value = parts.Where(p => p.OnHand > decimal.Zero && p.AverageUnitCost is not null).Sum(p => p.OnHand * p.AverageUnitCost!.Value);
        return KpiFigures.Amount(value, excluded, unpriced);
    }
}

public sealed class LedgerRow
{
    public string Kind { get; set; } = default!;
    public decimal Quantity { get; set; }
    public decimal? UnitCost { get; set; }
    public bool OrderExcluded { get; set; }
    public bool BookedBeforeFix { get; set; }
}

public sealed class SnapshotValueRow
{
    public DateOnly Day { get; set; }
    public decimal Value { get; set; }
}

internal static class Ledger
{
    public static Task<List<LedgerRow>> RowsAsync(AppDbContext db, Guid siteId, string[] kinds, DateTimeOffset from, DateTimeOffset until, CancellationToken ct) =>
        KpiSql.RowsAsync<LedgerRow>(db, ct, """
            SELECT t.kind AS "Kind", abs(t.quantity_base) AS "Quantity", t.unit_cost_usd AS "UnitCost",
                   coalesce(w.kpi_excluded OR w.imported, false) AS "OrderExcluded",
                   (t.kind = 'scrap' AND t.source_type = 'work_order_part_line' AND EXISTS (
                      SELECT 1 FROM app.stock_transaction r WHERE r.org_id = t.org_id AND r.kind = 'return' AND r.source_type = t.source_type AND r.source_id = t.source_id
                        AND r.recorded_at = t.recorded_at AND r.unit_cost_usd IS DISTINCT FROM t.unit_cost_usd)) AS "BookedBeforeFix"
            FROM app.stock_transaction t
            LEFT JOIN app.work_order w ON w.org_id = t.org_id AND w.id = t.work_order_id
            WHERE t.site_id = {0} AND t.kind = ANY({1}) AND t.recorded_at >= {2} AND t.recorded_at < {3}
            """, siteId, kinds, from, until);
}

/// <summary>
/// inv.turns (RPT-12 AC2, AC3): net issue cost (issues minus restock returns at their booked unit cost; scrap, transfers, adjustments and
/// openings excluded) / the average of the stored opening and closing stock-value snapshots (no as-of valuation exists, D6); annualised by the
/// days of the site-local period when the version says so; no opening or closing snapshot = not_available (never 0, never an estimate).
/// </summary>
[RuleGoverned]
public sealed class TurnsCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "inv.turns";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var excluded = KpiFigures.NewCounts();
        var rows = await Ledger.RowsAsync(db, site.Id, ["issue", "return"], KpiTime.From(site, at), KpiTime.Until(site, at), ct);
        var noCost = 0;
        var net = decimal.Zero;
        foreach (var r in rows)
        {
            if (r.OrderExcluded)
            {
                WorkOrderStates.Add(excluded, KpiExclusions.KpiExcluded);
                continue;
            }

            if (r.UnitCost is not { } cost)
            {
                noCost++;
                continue;
            }

            net += (r.Kind == "issue" ? decimal.One : decimal.MinusOne) * r.Quantity * cost;
        }

        if (noCost > 0) excluded[KpiExclusions.NoUnitCost] = noCost;
        var opening = at.PeriodStart.AddDays(-1);
        var snaps = await KpiSql.RowsAsync<SnapshotValueRow>(db, ct, """
            SELECT s.period_start AS "Day", s.value AS "Value"
            FROM app.kpi_snapshot s JOIN app.kpi_definition d ON d.org_id = s.org_id AND d.id = s.kpi_definition_id
            WHERE d.code = 'inv.stock_value' AND s.scope_kind = 'site' AND s.site_id = {0} AND s.period_kind = 'day' AND s.value IS NOT NULL
              AND s.period_start = ANY({1})
              AND NOT EXISTS (SELECT 1 FROM app.kpi_snapshot n WHERE n.org_id = s.org_id AND n.supersedes_id = s.id)
            """, site.Id, new[] { opening, at.ReferenceDate });
        var open = snaps.FirstOrDefault(s => s.Day == opening);
        var close = snaps.FirstOrDefault(s => s.Day == at.ReferenceDate);
        if (open is null || close is null) return new KpiResult(net, null, null, Run6ReportingValues.ReasonNotAvailable, excluded, noCost);
        var average = new[] { open.Value, close.Value }.Average();
        decimal? scale = null;
        if (parameters.Bool("annualise"))
        {
            var periodDays = at.ReferenceDate.DayNumber - at.PeriodStart.DayNumber + 1;
            var yearDays = at.ReferenceDate.AddYears(1).DayNumber - at.ReferenceDate.DayNumber;
            scale = (decimal)yearDays / periodDays;
        }

        return KpiFigures.Ratio(net, average, percent: false, excluded, noCost, scale: scale);
    }
}

public sealed class ReservationRow
{
    public decimal Backorder { get; set; }
    public bool OrderExcluded { get; set; }
}

internal static class Reservations
{
    /// <summary>Reservations created in the period at the site's storerooms (A3: backorder_quantity is the shortfall written at creation).</summary>
    public static async Task<(List<ReservationRow> Counted, Dictionary<string, int> Excluded)> InPeriodAsync(AppDbContext db, KpiSite site, KpiMoment at, CancellationToken ct)
    {
        var rows = await KpiSql.RowsAsync<ReservationRow>(db, ct, """
            SELECT r.backorder_quantity AS "Backorder", coalesce(w.kpi_excluded OR w.imported, false) AS "OrderExcluded"
            FROM app.stock_reservation r
            JOIN app.stock_location l ON l.org_id = r.org_id AND l.id = r.storeroom_id
            LEFT JOIN app.work_order w ON w.org_id = r.org_id AND w.id = r.work_order_id
            WHERE l.site_id = {0} AND r.created_at >= {1} AND r.created_at < {2}
            """, site.Id, KpiTime.From(site, at), KpiTime.Until(site, at));
        var excluded = KpiFigures.NewCounts();
        var excludedRows = rows.Count(r => r.OrderExcluded);
        if (excludedRows > 0) excluded[KpiExclusions.KpiExcluded] = excludedRows;
        return ([.. rows.Where(r => !r.OrderExcluded)], excluded);
    }
}

/// <summary>inv.fill_rate (RPT-12 AC4): reservations created in the period with no backorder / all reservations created in the period.</summary>
[RuleGoverned]
public sealed class FillRateCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "inv.fill_rate";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var (rows, excluded) = await Reservations.InPeriodAsync(db, site, at, ct);
        return KpiFigures.Ratio(rows.Count(r => r.Backorder == decimal.Zero), rows.Count, percent: true, excluded);
    }
}

/// <summary>inv.stockout_count (RPT-12 AC4): reservations created in the period with a backorder; a period without reservations is no_data.</summary>
[RuleGoverned]
public sealed class StockoutCountCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "inv.stockout_count";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var (rows, excluded) = await Reservations.InPeriodAsync(db, site, at, ct);
        return rows.Count == 0 ? KpiFigures.None(Run6ReportingValues.ReasonNoData, excluded) : KpiFigures.Count(rows.Count(r => r.Backorder > decimal.Zero), excluded);
    }
}

/// <summary>inv.stockout_rate: reservations with a backorder / reservations created in the period, as a percentage.</summary>
[RuleGoverned]
public sealed class StockoutRateCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "inv.stockout_rate";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var (rows, excluded) = await Reservations.InPeriodAsync(db, site, at, ct);
        return KpiFigures.Ratio(rows.Count(r => r.Backorder > decimal.Zero), rows.Count, percent: true, excluded);
    }
}

/// <summary>
/// inv.slow_movers (RPT-12 AC5, RPT-13 slow-mover days): parts with stock at the site and no issue in the last no_issue_days days (a part never
/// issued is measured from its first transaction, else its creation); parts whose history is younger than that are left out (count only; the
/// value needs the cost right and is not part of this figure).
/// </summary>
[RuleGoverned]
public sealed class SlowMoversCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => KpiCodes.SlowMovers;

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var until = KpiTime.Until(site, at);
        var cutoff = until.AddDays(-parameters.Int("no_issue_days"));
        var parts = (await StockFacts.PartsAsync(db, site.Id, until, ct)).Where(p => p.OnHand > decimal.Zero).ToList();
        var excluded = KpiFigures.NewCounts();
        var slow = 0;
        foreach (var p in parts)
        {
            var since = p.LastIssueAt ?? p.FirstTransactionAt ?? p.CreatedAt;
            if (since >= cutoff && p.LastIssueAt is null) WorkOrderStates.Add(excluded, "recent");
            else if (since < cutoff) slow++;
        }

        return KpiFigures.Count(slow, excluded);
    }
}

/// <summary>
/// inv.scrap_cost (K302; RPT-11 cost_scrap, RPT-12 inv_scrap_cost): |quantity| x the booked unit cost of the scrap ledger rows in the period
/// (CO-R6-1: work-order scrap at the issued cost); a row without a unit cost is not available and counted (never 0); rows of an excluded or
/// imported order are left out and counted; the rows booked before the CO-R6-1 fix (a work-order scrap whose return row differs in cost) are
/// counted in the breakdown (booked_before_fix), not restated.
/// </summary>
[RuleGoverned]
public sealed class ScrapCostCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => KpiCodes.ScrapCost;

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var rows = await Ledger.RowsAsync(db, site.Id, ["scrap"], KpiTime.From(site, at), KpiTime.Until(site, at), ct);
        if (rows.Count == 0) return KpiFigures.None(Run6ReportingValues.ReasonNoData, KpiFigures.NewCounts());
        var excluded = KpiFigures.NewCounts();
        var counted = rows.Where(r => !r.OrderExcluded).ToList();
        if (counted.Count < rows.Count) excluded[KpiExclusions.KpiExcluded] = rows.Count - counted.Count;
        var noCost = counted.Count(r => r.UnitCost is null);
        if (noCost > 0) excluded[KpiExclusions.NoUnitCost] = noCost;
        var breakdown = new Dictionary<string, int>(StringComparer.Ordinal);
        var beforeFix = counted.Count(r => r.BookedBeforeFix);
        if (beforeFix > 0) breakdown["booked_before_fix"] = beforeFix;
        var total = counted.Where(r => r.UnitCost is not null).Sum(r => r.Quantity * r.UnitCost!.Value);
        return KpiFigures.Amount(total, excluded, noCost, breakdown);
    }
}
