using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// The data-quality dashboard (RPT-18; Addendum D15; contract section 3): READ-ONLY and LIVE over reporting.v_data_quality_facts (M070, site
/// from the subject asset, security_invoker so RLS applies). Access: reports.view (A11 catalog rule) AND data_quality.view AND assets.view, with
/// the SAME scope as the data-quality service: items whose subject asset is at a site where the caller holds those verbs; an item with a
/// non-asset subject (or an asset with no site) only for a caller who holds them at every site. Age = the site-local date today minus the
/// site-local date of detection (the site zone; the organization zone without a site), buckets from rule reporting.data_quality. Only the
/// trend is a snapshot (dq.open_by_kind, labelled as of). Detail JSON is never read. Acknowledge and resolve stay on the existing screen.
/// </summary>
public sealed class DataQualityDashboard(AppDbContext db, ReportAccess gate, KpiStore store, KpiSnapshotService snapshots, RuleLookup rules, IClock clock)
{
    public const string TrendKpi = "dq.open_by_kind";
    public const string RuleSet = "reporting.data_quality";
    public const string ListLink = "/assets/data-quality";
    private const string Open = "open";
    private const string Acknowledged = "acknowledged";
    private const string NotSetUpLabel = "Not set up (WOM-46)";
    private const string NotSetUpDetail = "Not set up: needs placeholder guardrails (WOM-46)";

    private static readonly ReportSource[] Sources = [new(Areas.DataQuality, Actions.View), new(Areas.Assets, Actions.View)];

    /// <summary>Plain-word labels of the known kinds (an unknown future kind is shown by its code and still counted).</summary>
    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        ["duplicate_serial"] = "Duplicate serial number",
        ["similar_name"] = "Similar asset name",
        ["catch_all_asset"] = "Catch-all asset",
        ["tag_reuse"] = "Asset tag reused",
        ["missing_field"] = "Missing field",
        ["import_warning"] = "Import warning",
        ["meter_decrease"] = "Meter reading went down",
        ["naming_convention"] = "Name does not follow the naming convention",
        ["date_order"] = "Dates out of order",
        ["meter_outlier"] = "Meter reading out of the expected range",
    };

    /// <summary>The kinds of the data_quality_item CHECK, in the order the dashboard lists them (DataQualityKinds.All, Modules.Assets).</summary>
    private static readonly string[] KnownKinds =
        ["duplicate_serial", "similar_name", "catch_all_asset", "tag_reuse", "missing_field", "import_warning", "meter_decrease", "naming_convention", "date_order", "meter_outlier"];

    public async Task<DataQualityDashboardView> ReadAsync(CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct);
        var scope = await gate.ScopeAsync(Sources, null, ct);
        var sites = await store.SitesAsync(ct);
        var facts = await db.Database.SqlQuery<Fact>($"""
            SELECT f.kind AS "Kind", f.status AS "Status", f.site_id AS "SiteId", f.time_zone AS "TimeZone", f.detected_local_date AS "Detected"
            FROM reporting.v_data_quality_facts f
            """).ToListAsync(ct);
        // the service's scope: a site item inside the caller's sites; an item without a site only with every site
        var visible = facts.Where(f => f.SiteId is { } s ? scope.Covers(s) && sites.ContainsKey(s) : scope.AllSitesVisible).ToList();
        var open = visible.Where(f => f.Status == Open).ToList();
        var todayByZone = new Dictionary<string, DateOnly>(StringComparer.Ordinal);
        int Age(Fact f)
        {
            if (!todayByZone.TryGetValue(f.TimeZone, out var today)) todayByZone[f.TimeZone] = today = SiteDateMath.Today(clock, f.TimeZone);
            return Math.Max(0, today.DayNumber - f.Detected.DayNumber);
        }

        var byKind = KnownKinds.Concat(open.Select(f => f.Kind).Where(k => !KnownKinds.Contains(k)).Distinct().Order(StringComparer.Ordinal))
            .Select(k =>
            {
                var mine = open.Where(f => f.Kind == k).ToList();
                return new DataQualityKindCount(k, Labels.GetValueOrDefault(k, k), mine.Count, mine.Count == 0 ? null : mine.Max(Age), $"{ListLink}?kind={Uri.EscapeDataString(k)}");
            }).ToList();

        var bySite = open.GroupBy(f => f.SiteId)
            .Select(g => new DataQualitySiteCount(g.Key, g.Key is { } s ? sites[s].Name : "No site (organization)", g.Count()))
            .OrderBy(s => s.SiteName, StringComparer.Ordinal).ToList();

        var edges = new[]
        {
            await rules.IntAsync(RuleSet, "age_bucket_1_days", ct), await rules.IntAsync(RuleSet, "age_bucket_2_days", ct), await rules.IntAsync(RuleSet, "age_bucket_3_days", ct),
        };
        var ages = open.Select(Age).ToList();
        var buckets = new List<DataQualityAgeBucket>();
        var lower = 0;
        foreach (var upper in edges)
        {
            buckets.Add(new DataQualityAgeBucket($"{lower.ToString(CultureInfo.InvariantCulture)}-{upper.ToString(CultureInfo.InvariantCulture)}",
                $"{lower.ToString(CultureInfo.InvariantCulture)} to {upper.ToString(CultureInfo.InvariantCulture)} days", ages.Count(a => a >= lower && a <= upper), lower, upper));
            lower = upper + 1;
        }

        buckets.Add(new DataQualityAgeBucket($"{lower.ToString(CultureInfo.InvariantCulture)}+", $"{lower.ToString(CultureInfo.InvariantCulture)} days or more",
            ages.Count(a => a >= lower), lower, null));

        var measures = await MeasuresAsync(ct);
        KpiTrendView? trend = null;
        string? trendLabel = null;
        try
        {
            trend = await snapshots.TrendAsync(TrendKpi, null, Run6ReportingValues.PeriodDay, null, ct);
            var withData = trend.Points.Where(p => p.ComputedAt is not null).ToList();
            trendLabel = withData.Count switch
            {
                0 => null,
                1 => $"Trend starts {withData[0].PeriodStart:yyyy-MM-dd}",
                _ => $"as of {trend.AsOf:yyyy-MM-dd HH:mm} UTC",
            };
        }
        catch (DomainException)
        {
            // no trend for this caller (the KPI's source verb is missing): the trend is absent, never a line of zeros
        }

        return new DataQualityDashboardView(null, true, open.Count, visible.Count(f => f.Status == Acknowledged), byKind, bySite, buckets, measures,
        [
            new("placeholder_notes", "Closed work orders with placeholder notes", NotSetUpLabel, "WOM-46", NotSetUpDetail),
            new("parts_not_issued", "Parts not issued", NotSetUpLabel, "WOM-46", NotSetUpDetail),
            new("required_fields_pct", "Closed work orders meeting their required fields", NotSetUpLabel, "WOM-46", NotSetUpDetail),
        ], trend, trendLabel, open.Count == 0 ? "No open data-quality items" : null, ListLink);
    }

    /// <summary>
    /// The two live work-order measures (RPT-18-AC4; the RPT-10 predicates, no stored item, no new kind): closed or completed BREAKDOWN orders
    /// (closeout level breakdown, not planned) with no non-removed asset line carrying a failure code (observed failure, mechanism or cause), and
    /// those with a line whose failure time is unknown or missing. kpi_excluded orders are left out and counted. Needs work_orders.view (absent otherwise).
    /// </summary>
    private async Task<IReadOnlyList<DataQualityMeasure>> MeasuresAsync(CancellationToken ct)
    {
        DatasetScope scope;
        try
        {
            scope = await gate.ScopeAsync(new ReportSource(Areas.WorkOrders, Actions.View), null, ct);
        }
        catch (DomainException)
        {
            return [];
        }

        var all = scope.Sites is null;
        var siteIds = scope.Sites?.ToArray() ?? [];
        var rows = await db.Database.SqlQuery<OrderFact>($"""
            SELECT w.kpi_excluded AS "Excluded",
                   NOT EXISTS (SELECT 1 FROM app.work_order_asset l WHERE l.org_id = w.org_id AND l.work_order_id = w.id AND l.removed_at IS NULL
                               AND (l.observed_failure_id IS NOT NULL OR l.mechanism_id IS NOT NULL OR l.cause_id IS NOT NULL)) AS "NoCode",
                   EXISTS (SELECT 1 FROM app.work_order_asset l WHERE l.org_id = w.org_id AND l.work_order_id = w.id AND l.removed_at IS NULL
                           AND (l.failure_time_unknown OR l.failure_occurred_at IS NULL)) AS "NoTime"
            FROM app.work_order w
            WHERE w.status IN ('closed', 'completed') AND w.closeout_level = 'breakdown' AND NOT w.planned_work
              AND ({all} OR w.site_id = ANY({siteIds}))
            """).ToListAsync(ct);
        var excluded = rows.Count(r => r.Excluded);
        var counted = rows.Where(r => !r.Excluded).ToList();
        IReadOnlyDictionary<string, int> ex = excluded == 0 ? new Dictionary<string, int>() : new Dictionary<string, int> { [KpiExclusions.KpiExcluded] = excluded };
        var text = excluded == 0 ? null : $"excluded: {excluded.ToString(CultureInfo.InvariantCulture)} flagged kpi_excluded";
        return
        [
            new("dq_breakdown_no_code", "Breakdown work orders with no failure code", counted.Count(r => r.NoCode), ex, text, "/work-orders?closeoutLevel=breakdown"),
            new("dq_breakdown_no_time", "Breakdown work orders with no failure time", counted.Count(r => r.NoTime), ex, text, "/work-orders?closeoutLevel=breakdown"),
        ];
    }

    private sealed class Fact
    {
        public string Kind { get; set; } = default!;
        public string Status { get; set; } = default!;
        public Guid? SiteId { get; set; }
        public string TimeZone { get; set; } = default!;
        public DateOnly Detected { get; set; }
    }

    private sealed class OrderFact
    {
        public bool Excluded { get; set; }
        public bool NoCode { get; set; }
        public bool NoTime { get; set; }
    }
}
