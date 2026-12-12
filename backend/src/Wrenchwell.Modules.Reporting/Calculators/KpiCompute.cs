using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 6 R2 shared reads and arithmetic of the KPI calculators (contract 1). Read-only SQL inside the tenant scope (RLS applies); every
/// parameter is bound (FormattableString), column names are compile-time constants. No rule threshold lives here: only unit facts (cents,
/// hours) and the calendar.
/// </summary>
internal static class KpiSql
{
    /// <summary>Rows of <paramref name="sql"/> with {0}, {1} ... bound as parameters.</summary>
    public static Task<List<T>> RowsAsync<T>(AppDbContext db, CancellationToken ct, string sql, params object[] args) =>
        db.Database.SqlQuery<T>(FormattableStringFactory.Create(sql, args)).ToListAsync(ct);

    /// <summary>The nearest site ancestor of an asset's location is <c>{0}</c> (the reporting.v_data_quality_facts rule, M070).</summary>
    public const string AssetAtSite = """
        (SELECT s.id FROM app.location_closure c JOIN app.site s ON s.org_id = c.org_id AND s.id = c.ancestor_id
         WHERE c.org_id = a.org_id AND c.descendant_id = a.location_id ORDER BY c.depth LIMIT 1)
        """;

    /// <summary>Work order statuses outside every population (RPT-09 rule 2): drafts, pending approval, cancelled and declined orders.</summary>
    public const string InPopulation = "w.status NOT IN ('draft','pending_approval','cancelled','declined')";
}

/// <summary>Site-local period instants (R 2.5): a flow KPI counts what happened from the period's first local day to its end (or now, live).</summary>
public static class KpiTime
{
    public static DateTimeOffset From(KpiSite site, KpiMoment at) => SiteDateMath.StartOfLocalDay(at.PeriodStart, site.TimeZone).ToUniversalTime();

    public static DateTimeOffset Until(KpiSite site, KpiMoment at) =>
        (at.EndInstant ?? at.Now ?? KpiPeriods.EndInstant(at.ReferenceDate, site.TimeZone)).ToUniversalTime();

    public static DateTimeOffset StartOfDay(DateOnly date, KpiSite site) => SiteDateMath.StartOfLocalDay(date, site.TimeZone).ToUniversalTime();

    /// <summary>Exact elapsed hours (ticks, so a DST day keeps its real 23 or 25 hours).</summary>
    public static decimal Hours(DateTimeOffset from, DateTimeOffset to) => to <= from ? decimal.Zero : (decimal)(to - from).Ticks / TimeSpan.TicksPerHour;

    public static DateOnly LocalDate(DateTimeOffset instant, KpiSite site) => SiteDateMath.ToSiteLocalDate(instant, site.TimeZone);
}

/// <summary>Result builders: a zero denominator is no_data (never 0 or 100 percent), a missing input is a reason code, never a zero.</summary>
public static class KpiFigures
{
    public static decimal Round(decimal v) => decimal.Round(v, KpiUnits.Scale, MidpointRounding.AwayFromZero);

    public static KpiResult Ratio(decimal numerator, decimal denominator, bool percent, Dictionary<string, int> excluded, int notAvailable = 0,
        IReadOnlyDictionary<string, int>? breakdown = null, decimal? scale = null, int? failureCount = null)
    {
        if (denominator == decimal.Zero)
            return new KpiResult(numerator, denominator, null, Run6ReportingValues.ReasonNoData, excluded, notAvailable, breakdown, failureCount);
        var v = numerator / denominator * (percent ? KpiUnits.PercentScale : decimal.One) * (scale ?? decimal.One);
        return new KpiResult(numerator, denominator, Round(v), null, excluded, notAvailable, breakdown, failureCount, Scale: scale);
    }

    public static KpiResult Count(decimal n, Dictionary<string, int> excluded, IReadOnlyDictionary<string, int>? breakdown = null, int notAvailable = 0) =>
        new(n, null, n, null, excluded, notAvailable, breakdown);

    public static KpiResult Amount(decimal v, Dictionary<string, int> excluded, int notAvailable = 0, IReadOnlyDictionary<string, int>? breakdown = null) =>
        new(Round(v), null, Round(v), null, excluded, notAvailable, breakdown);

    public static KpiResult None(string reason, Dictionary<string, int> excluded, int notAvailable = 0, int? failureCount = null,
        IReadOnlyDictionary<string, int>? breakdown = null) =>
        new(null, null, null, reason, excluded, notAvailable, breakdown, failureCount);

    public static Dictionary<string, int> NewCounts() => new(StringComparer.Ordinal);
}

/// <summary>USD arithmetic in cents (RPT-11): equal allocation with the remainder to the lowest sequence, and rounding to the cent.</summary>
public static class KpiMoney
{
    private const decimal CentsPerDollar = 100m;
    private const int CentDigits = 2;
    private const int HourDigits = 2;

    public static decimal Cent(decimal usd) => decimal.Round(usd, CentDigits, MidpointRounding.AwayFromZero);

    /// <summary>Hours to two decimals (the AST-29 downtime cost definition).</summary>
    public static decimal HoursForCost(decimal hours) => decimal.Round(hours, HourDigits, MidpointRounding.AwayFromZero);

    /// <summary>Splits <paramref name="total"/> equally over <paramref name="lines"/> lines in cents; the remainder cents go to the first line (lowest sequence).</summary>
    public static decimal[] Allocate(decimal total, int lines)
    {
        if (lines <= 0) return [];
        var cents = decimal.Round(total * CentsPerDollar, 0, MidpointRounding.AwayFromZero);
        var share = decimal.Floor(cents / lines);
        var result = new decimal[lines];
        for (var i = 0; i < lines; i++) result[i] = share / CentsPerDollar;
        result[0] += (cents - (share * lines)) / CentsPerDollar;
        return result;
    }
}

// ================================================================================================ work order facts (RPT-09, RPT-10, RPT-11)

/// <summary>One work order of a flow KPI: flags, classification, frozen costs and completion facts.</summary>
public sealed class WoFact
{
    public Guid Id { get; set; }
    public bool Imported { get; set; }
    public bool KpiExcluded { get; set; }
    public string Status { get; set; } = default!;
    public bool PlannedWork { get; set; }
    public bool? BrokeIntoSchedule { get; set; }
    public string Source { get; set; } = default!;
    public int ReopenCount { get; set; }
    public string CloseoutLevel { get; set; } = default!;
    public DateTimeOffset? FirstCompletedAt { get; set; }
    public DateTimeOffset? FirstClosedAt { get; set; }
    public DateTimeOffset? CostFrozenAt { get; set; }
    public decimal? LaborCost { get; set; }
    public decimal? PartsCost { get; set; }
    public decimal? OtherCost { get; set; }
    public decimal? TotalCost { get; set; }
    public decimal? EstimatedHours { get; set; }
    public bool HasPartLines { get; set; }
    public bool Returned { get; set; }

    /// <summary>RPT-09: planned = planned_work true and broke_into_schedule not true; reactive = all others (the entry wins over the digest).</summary>
    public bool Planned => PlannedWork && BrokeIntoSchedule != true;
}

public static class WoFacts
{
    public const string ByFirstCompleted = "first_completed_at";
    public const string ByFirstClosed = "first_closed_at";
    public const string ByCostFrozen = "cost_frozen_at";

    /// <summary>The orders of <paramref name="siteId"/> in the population whose <paramref name="column"/> falls in [from, until).</summary>
    public static Task<List<WoFact>> LoadAsync(AppDbContext db, Guid siteId, string column, DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        if (column is not (ByFirstCompleted or ByFirstClosed or ByCostFrozen)) throw new ArgumentOutOfRangeException(nameof(column), column, "Unknown period column.");
        return KpiSql.RowsAsync<WoFact>(db, ct, $$"""
            SELECT w.id AS "Id", w.imported AS "Imported", w.kpi_excluded AS "KpiExcluded", w.status AS "Status", w.planned_work AS "PlannedWork",
                   w.broke_into_schedule AS "BrokeIntoSchedule", w.source AS "Source", w.reopen_count AS "ReopenCount", w.closeout_level AS "CloseoutLevel",
                   w.first_completed_at AS "FirstCompletedAt", w.first_closed_at AS "FirstClosedAt", w.cost_frozen_at AS "CostFrozenAt",
                   w.labor_cost AS "LaborCost", w.parts_cost AS "PartsCost", w.other_cost AS "OtherCost", w.total_cost AS "TotalCost", w.estimated_hours AS "EstimatedHours",
                   EXISTS (SELECT 1 FROM app.work_order_part_line pl WHERE pl.org_id = w.org_id AND pl.work_order_id = w.id AND pl.state IN ('used','issued','returned')) AS "HasPartLines",
                   EXISTS (SELECT 1 FROM app.work_order_closeout co WHERE co.org_id = w.org_id AND co.work_order_id = w.id AND co.state = 'returned') AS "Returned"
            FROM app.work_order w
            WHERE w.site_id = {0} AND {{KpiSql.InPopulation}} AND w.{{column}} >= {1} AND w.{{column}} < {2}
            """, siteId, from, until);
    }

    /// <summary>Splits orders into counted and excluded by the K301 rule.</summary>
    public static (List<WoFact> Counted, Dictionary<string, int> Excluded) Filter(IEnumerable<WoFact> rows, bool includeImported)
    {
        var excluded = KpiFigures.NewCounts();
        var counted = new List<WoFact>();
        foreach (var w in rows)
        {
            if (WorkOrderStates.Excluded(w.Imported, w.KpiExcluded, includeImported) is { } reason) WorkOrderStates.Add(excluded, reason);
            else counted.Add(w);
        }

        return (counted, excluded);
    }
}

// ================================================================================================ assets and downtime (RPT-10, RPT-11)

public sealed class KpiAssetRow
{
    public Guid Id { get; set; }
    public string Tag { get; set; } = default!;
    public string Name { get; set; } = default!;
    public Guid AssetClassId { get; set; }
    public string Status { get; set; } = default!;
    public decimal? ReplacementValue { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class KpiStatusEventRow
{
    public Guid AssetId { get; set; }
    public string FromStatus { get; set; } = default!;
    public string ToStatus { get; set; } = default!;
    public DateTimeOffset EffectiveAt { get; set; }
    public string? Source { get; set; }
    public Guid? WorkOrderId { get; set; }
    public bool PlannedOrder { get; set; }
}

/// <summary>K684: a hold marked counts_as_downtime on an asset (EndedAt = restored, else cleared; null = still active).</summary>
public sealed class KpiHoldRow
{
    public Guid AssetId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
}

/// <summary>One out-of-service interval (paired first-in first-out: each start is closed by the next event leaving out of service); End null = still out.</summary>
public sealed record DowntimeSpan(Guid AssetId, DateTimeOffset Start, DateTimeOffset? End, bool Imported, bool Planned);

/// <summary>The downtime of one asset inside a window after rules (a) to (f) of RPT-10.</summary>
public sealed record AssetDowntime(KpiAssetRow Asset, decimal ScheduledHours, decimal PlannedHours, decimal DowntimeHours, int ImportedIntervals, int PlannedIntervals,
    int OpenIntervals, IReadOnlyList<DowntimeSpan> Counted);

/// <summary>
/// Downtime DERIVED from app.asset_status_event (no downtime table, RPT-10): an interval runs from an event to out_of_service to the event that
/// leaves it (first in, first out, so two overlapping starts each keep their own end); superseded events are ignored; (a) an open interval runs to
/// the as-of instant; (b) overlapping intervals of one asset are merged; (c) intervals are clipped to the window; (d) an interval of an order with
/// planned_work true and broke_into_schedule not true is planned, removed from downtime AND scheduled time and counted; (e) import intervals are
/// excluded and counted; (f) scheduled time = the hours the asset was in service or out of service (calendar 24 x 7); (g) Run 9 K684: a hold
/// marked counts_as_downtime is downtime while the asset is scheduled (merged with the out-of-service intervals, an overlap counted once); an
/// unmarked hold and mothballed time are none.
/// </summary>
public static class DowntimeFacts
{
    private const string OutOfService = "out_of_service";
    private const string ImportSource = "import";
    private const string HoldTargetAsset = "asset";
    private static readonly HashSet<string> Scheduled = new(StringComparer.Ordinal) { "in_service", OutOfService };

    public static Task<List<KpiAssetRow>> AssetsAsync(AppDbContext db, Guid siteId, CancellationToken ct) =>
        KpiSql.RowsAsync<KpiAssetRow>(db, ct, $$"""
            SELECT a.id AS "Id", a.tag AS "Tag", a.name AS "Name", a.asset_class_id AS "AssetClassId", a.status AS "Status", a.replacement_value AS "ReplacementValue", a.created_at AS "CreatedAt"
            FROM app.asset a WHERE {{KpiSql.AssetAtSite}} = {0}
            ORDER BY a.tag
            """, siteId);

    public static async Task<List<AssetDowntime>> ComputeAsync(AppDbContext db, IReadOnlyList<KpiAssetRow> assets, DateTimeOffset from, DateTimeOffset until,
        bool includePlanned, bool includeImported, CancellationToken ct)
    {
        if (assets.Count == 0) return [];
        var ids = assets.Select(a => a.Id).ToArray();
        var events = await KpiSql.RowsAsync<KpiStatusEventRow>(db, ct, """
            SELECT e.asset_id AS "AssetId", e.from_status AS "FromStatus", e.to_status AS "ToStatus", e.effective_at AS "EffectiveAt", e.source AS "Source",
                   e.work_order_id AS "WorkOrderId", coalesce(w.planned_work AND w.broke_into_schedule IS NOT TRUE, false) AS "PlannedOrder"
            FROM app.asset_status_event e
            LEFT JOIN app.work_order w ON w.org_id = e.org_id AND w.id = e.work_order_id
            WHERE e.asset_id = ANY({0}) AND e.effective_at < {1}
              AND NOT EXISTS (SELECT 1 FROM app.asset_status_event n WHERE n.org_id = e.org_id AND n.supersedes_event_id = e.id)
            ORDER BY e.asset_id, e.effective_at, e.created_at, e.id
            """, ids, until);
        // Run 9 R5 K684 (PEN-37, D17): the holds marked counts_as_downtime of these assets touching the window, in one set-based read; a hold runs
        // from its start to its restore (the clear when no restore was recorded; open while active), the AssetService.MergeDowntime rule
        var holds = await KpiSql.RowsAsync<KpiHoldRow>(db, ct, """
            SELECT h.target_id AS "AssetId", h.started_at AS "StartedAt", coalesce(h.restored_at, h.cleared_at) AS "EndedAt"
            FROM app.hold h
            WHERE h.target_kind = {0} AND h.target_id = ANY({1}) AND h.counts_as_downtime AND h.started_at < {2}
              AND (coalesce(h.restored_at, h.cleared_at) IS NULL OR coalesce(h.restored_at, h.cleared_at) > {3})
            ORDER BY h.target_id, h.started_at
            """, HoldTargetAsset, ids, until, from);
        var holdsByAsset = holds.ToLookup(h => h.AssetId);
        var byAsset = events.ToLookup(e => e.AssetId);
        var result = new List<AssetDowntime>();
        foreach (var a in assets)
        {
            var list = byAsset[a.Id].ToList();
            var spans = Spans(a.Id, list);
            var inWindow = spans.Where(s => s.Start < until && (s.End ?? until) > from).ToList();
            var counted = new List<DowntimeSpan>();
            var planned = new List<DowntimeSpan>();
            int importedCount = 0, plannedCount = 0;
            foreach (var s in inWindow)
            {
                if (s.Imported && !includeImported) importedCount++;
                else if (s.Planned && !includePlanned)
                {
                    plannedCount++;
                    planned.Add(s);
                }
                else counted.Add(s);
            }

            // K684: a marked hold counts only while the asset is scheduled (in service or out of service), so mothballed, standby and retired
            // time is none; the union below counts an overlap with an out-of-service interval once
            counted.AddRange(HoldSpans(a, list, holdsByAsset[a.Id]).Where(s => s.Start < until && (s.End ?? until) > from));
            var downtime = UnionHours(counted, from, until);
            var plannedHours = UnionHours(planned, from, until);
            var scheduled = ScheduledHours(a, list, from, until);
            result.Add(new AssetDowntime(a, scheduled, plannedHours, downtime, importedCount, plannedCount, counted.Count(s => s.End is null || s.End > until), counted));
        }

        return result;
    }

    /// <summary>
    /// K684: the marked holds of one asset cut to the stretches in which it was scheduled (in service or out of service); a piece that is still
    /// scheduled and still held at the end of the read stays open (End null), like an open out-of-service interval.
    /// </summary>
    public static List<DowntimeSpan> HoldSpans(KpiAssetRow asset, IReadOnlyList<KpiStatusEventRow> events, IEnumerable<KpiHoldRow> holds)
    {
        var pieces = new List<DowntimeSpan>();
        var held = holds.ToList();
        if (held.Count == 0) return pieces;
        var segments = ScheduledSegments(asset, events);
        foreach (var h in held)
        {
            foreach (var (segStart, segEnd) in segments)
            {
                var start = h.StartedAt > segStart ? h.StartedAt : segStart;
                DateTimeOffset? end = h.EndedAt is { } he ? segEnd is { } se && se < he ? se : he : segEnd;
                if (end is { } e && e <= start) continue;
                pieces.Add(new DowntimeSpan(asset.Id, start, end, false, false));
            }
        }

        return pieces;
    }

    /// <summary>The stretches (unclipped; End null = still running) in which the asset was in service or out of service, the (f) rule of ScheduledHours.</summary>
    public static List<(DateTimeOffset Start, DateTimeOffset? End)> ScheduledSegments(KpiAssetRow asset, IReadOnlyList<KpiStatusEventRow> events)
    {
        var segments = new List<(DateTimeOffset Start, DateTimeOffset? End)>();
        var initial = events.Count > 0 ? events[0].FromStatus : asset.Status;
        if (Scheduled.Contains(initial)) segments.Add((asset.CreatedAt, events.Count > 0 ? events[0].EffectiveAt : null));
        for (var i = 0; i < events.Count; i++)
        {
            if (!Scheduled.Contains(events[i].ToStatus)) continue;
            segments.Add((events[i].EffectiveAt, i + 1 < events.Count ? events[i + 1].EffectiveAt : null));
        }

        return segments;
    }

    /// <summary>The intervals of one asset (events in effective order): first in, first out.</summary>
    public static List<DowntimeSpan> Spans(Guid assetId, IReadOnlyList<KpiStatusEventRow> events)
    {
        var open = new Queue<KpiStatusEventRow>();
        var spans = new List<DowntimeSpan>();
        foreach (var e in events)
        {
            if (e.ToStatus == OutOfService) open.Enqueue(e);
            else if (open.Count > 0)
            {
                var s = open.Dequeue();
                spans.Add(new DowntimeSpan(assetId, s.EffectiveAt, e.EffectiveAt, s.Source == ImportSource, s.PlannedOrder));
            }
        }

        spans.AddRange(open.Select(s => new DowntimeSpan(assetId, s.EffectiveAt, null, s.Source == ImportSource, s.PlannedOrder)));
        return spans;
    }

    /// <summary>The hours of the union of <paramref name="spans"/> clipped to [from, until) (an open span runs to until).</summary>
    public static decimal UnionHours(IEnumerable<DowntimeSpan> spans, DateTimeOffset from, DateTimeOffset until) =>
        Merge(spans, from, until).Sum(m => KpiTime.Hours(m.Start, m.End));

    /// <summary>The merged, clipped pieces of <paramref name="spans"/> (each keeps the earliest start of the spans it absorbed).</summary>
    public static List<(DateTimeOffset Start, DateTimeOffset End, DateTimeOffset FirstStart)> Merge(IEnumerable<DowntimeSpan> spans, DateTimeOffset from, DateTimeOffset until)
    {
        var merged = new List<(DateTimeOffset Start, DateTimeOffset End, DateTimeOffset FirstStart)>();
        foreach (var s in spans.OrderBy(s => s.Start))
        {
            var start = s.Start < from ? from : s.Start;
            var end = s.End is { } e && e < until ? e : until;
            if (end <= start) continue;
            if (merged.Count > 0 && start <= merged[^1].End)
            {
                var last = merged[^1];
                merged[^1] = (last.Start, end > last.End ? end : last.End, last.FirstStart);
            }
            else merged.Add((start, end, s.Start));
        }

        return merged;
    }

    /// <summary>
    /// (f) the hours in [from, until) during which the asset was in service or out of service: from its creation, the status before its first
    /// event is that event's from_status (the asset's current status when it has no event); after an event, the event's to_status.
    /// </summary>
    public static decimal ScheduledHours(KpiAssetRow asset, IReadOnlyList<KpiStatusEventRow> events, DateTimeOffset from, DateTimeOffset until)
    {
        var total = decimal.Zero;
        var initial = events.Count > 0 ? events[0].FromStatus : asset.Status;
        if (Scheduled.Contains(initial))
        {
            var start = asset.CreatedAt > from ? asset.CreatedAt : from;
            var end = events.Count > 0 && events[0].EffectiveAt < until ? events[0].EffectiveAt : until;
            total += KpiTime.Hours(start, end);
        }

        for (var i = 0; i < events.Count; i++)
        {
            if (!Scheduled.Contains(events[i].ToStatus)) continue;
            var start = events[i].EffectiveAt;
            var end = i + 1 < events.Count ? events[i + 1].EffectiveAt : until;
            if (start < from) start = from;
            if (end > until) end = until;
            total += KpiTime.Hours(start, end);
        }

        return total;
    }
}

/// <summary>A failure line (RPT-10): a non-removed asset line of an order with closeout level breakdown.</summary>
public sealed class FailureLine
{
    public Guid OrderId { get; set; }
    public Guid AssetId { get; set; }
    public bool Imported { get; set; }
    public bool KpiExcluded { get; set; }
    public DateTimeOffset? FailureOccurredAt { get; set; }
    public bool FailureTimeUnknown { get; set; }
    public Guid? CauseId { get; set; }
    public string? CauseLabel { get; set; }
    public DateTimeOffset? FirstCompletedAt { get; set; }
    public DateTimeOffset? RequestSubmittedAt { get; set; }
}

public static class FailureLines
{
    /// <summary>Lines whose failure occurred in [from, until) (MTBF, failures by code, bad actors).</summary>
    public static Task<List<FailureLine>> ByFailureAsync(AppDbContext db, Guid siteId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct) =>
        KpiSql.RowsAsync<FailureLine>(db, ct, Select + "AND l.failure_occurred_at >= {1} AND l.failure_occurred_at < {2}", siteId, from, until);

    /// <summary>Lines of breakdown orders first completed in [from, until) (MTTR; the failure time may be unknown).</summary>
    public static Task<List<FailureLine>> ByCompletionAsync(AppDbContext db, Guid siteId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct) =>
        KpiSql.RowsAsync<FailureLine>(db, ct, Select + "AND w.first_completed_at >= {1} AND w.first_completed_at < {2}", siteId, from, until);

    private const string Select = $"""
        SELECT w.id AS "OrderId", l.asset_id AS "AssetId", w.imported AS "Imported", w.kpi_excluded AS "KpiExcluded", l.failure_occurred_at AS "FailureOccurredAt",
               l.failure_time_unknown AS "FailureTimeUnknown", l.cause_id AS "CauseId", fc.label AS "CauseLabel", w.first_completed_at AS "FirstCompletedAt",
               r.submitted_at AS "RequestSubmittedAt"
        FROM app.work_order w
        JOIN app.work_order_asset l ON l.org_id = w.org_id AND l.work_order_id = w.id AND l.removed_at IS NULL
        LEFT JOIN app.failure_code fc ON fc.org_id = l.org_id AND fc.id = l.cause_id
        LEFT JOIN app.work_request r ON r.org_id = w.org_id AND r.id = w.request_id
        WHERE w.site_id = {"{0}"} AND w.closeout_level = 'breakdown' AND {KpiSql.InPopulation}
        """;
}
