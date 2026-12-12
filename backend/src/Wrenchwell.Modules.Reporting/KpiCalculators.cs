using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>A site as the KPI code sees it: id, name and IANA zone (periods are site-local dates, R 2.5).</summary>
public sealed record KpiSite(Guid Id, string Name, string TimeZone);

/// <summary>
/// The moment a KPI is evaluated at: <see cref="ReferenceDate"/> (the period's last site-local day, or today for a live value) and
/// <see cref="EndInstant"/> (the end of that day in the site zone, or null for a live value read from the current status).
/// </summary>
public sealed record KpiMoment(DateOnly ReferenceDate, DateTimeOffset? EndInstant, DateOnly? Start = null, DateTimeOffset? Now = null)
{
    /// <summary>The first site-local day of the period (R2: a flow KPI counts what happened from it); a live value counts the open month.</summary>
    public DateOnly PeriodStart => Start ?? KpiPeriods.StartOf(Run6ReportingValues.PeriodMonth, ReferenceDate);

    /// <summary>True for a live value (the open period, read up to <see cref="Now"/>).</summary>
    public bool IsLive => EndInstant is null;
}

/// <summary>
/// One computed figure: additive <see cref="Numerator"/> and <see cref="Denominator"/> (BR-RPT-30: a roll-up adds the parts), the
/// <see cref="Value"/> or a <see cref="ReasonCode"/> (never both, never a zero for "not computable"), the excluded records by kind (counted,
/// R 4.4) and an optional breakdown (stored in kpi_snapshot.breakdown, M070).
/// R2: <see cref="FailureCount"/> is the MTBF failure count (M070 kpi_snapshot.failure_count; null for every other KPI), <see cref="Items"/> a
/// live list (bad actors: ranked rows, never a cost field; never stored) and <see cref="Scale"/> a factor applied to numerator / denominator
/// (turns annualised) that a roll-up applies again when every part carries the same one; <see cref="Detail"/> a stored breakdown object with
/// non-integer figures (it wins over <see cref="Breakdown"/> in kpi_snapshot.breakdown).
/// G4 (CSE-R6-02, K307): <see cref="PmVersions"/> the PM KPI definition versions the cycles of the period counted under, with the cycles per
/// version (pm.compliance only); the breakdown stores the versions (<see cref="PmVersionsKey"/>), the displayed text names them with the counts
/// (KpiComputeRegistry.PmAppliedText). <see cref="RankCost"/> the per-asset cost the bad-actors ranking used (CSE-R6-07: a multi-site merge
/// re-ranks on it); never stored, never returned.
public sealed record KpiResult(decimal? Numerator, decimal? Denominator, decimal? Value, string? ReasonCode, IReadOnlyDictionary<string, int> Excluded, int NotAvailable,
    IReadOnlyDictionary<string, int>? Breakdown = null, int? FailureCount = null, JsonArray? Items = null, decimal? Scale = null, JsonObject? Detail = null,
    IReadOnlyDictionary<int, int>? PmVersions = null, IReadOnlyDictionary<Guid, decimal>? RankCost = null,
    IReadOnlyDictionary<Guid, decimal>? RankHours = null,
    IReadOnlyDictionary<int, int>? PmExcluded = null) // R3_02: per PM KPI definition version, the cycles its rule excluded (named in the text, kept in the breakdown) // CR_07: the unrounded downtime hours the ranking used (merge only; never stored or returned)
{
    public const string PmVersionsKey = "pm_kpi_definition_versions";

    /// <summary>Run 7 CO-R7-17 (L-A2): additive breakdown key, one {version, counted, excluded} per version, so a trend point names the counts.</summary>
    public const string PmVersionCountsKey = "pm_kpi_definition_version_counts";

    public int ExcludedCount => Excluded.Values.Sum();

    /// <summary>The kpi_snapshot.breakdown object (M070), or null.</summary>
    public JsonObject? BreakdownJson()
    {
        if (Detail is not null) return (JsonObject)Detail.DeepClone();
        var pmKeys = (PmVersions?.Keys ?? []).Concat(PmExcluded?.Keys ?? []).Distinct().Order().ToList();
        if (pmKeys.Count > 0) return PmBreakdown(pmKeys, PmVersions, PmExcluded);
        if (Breakdown is null || Breakdown.Count == 0) return null;
        var o = new JsonObject();
        foreach (var (k, v) in Breakdown.OrderBy(kv => kv.Key, StringComparer.Ordinal)) o[k] = v;
        return o;
    }

    /// <summary>The pm.compliance breakdown: the versions (unchanged key) and, per version, the counted and excluded cycles (L-A2).</summary>
    public static JsonObject PmBreakdown(IReadOnlyList<int> versions, IReadOnlyDictionary<int, int>? counted, IReadOnlyDictionary<int, int>? excluded) => new()
    {
        [PmVersionsKey] = new JsonArray([.. versions.Select(v => (JsonNode?)v)]),
        [PmVersionCountsKey] = new JsonArray([.. versions.Select(v => (JsonNode?)new JsonObject
        {
            ["version"] = v, ["counted"] = counted?.GetValueOrDefault(v) ?? 0, ["excluded"] = excluded?.GetValueOrDefault(v) ?? 0,
        })]),
    };

    public JsonObject ExcludedJson()
    {
        var o = new JsonObject();
        foreach (var (k, v) in Excluded.OrderBy(kv => kv.Key, StringComparer.Ordinal)) o[k] = v;
        return o;
    }
}

/// <summary>A KPI calculator (contract 5): deterministic, read-only against the source tables, parameters from the version in force.</summary>
public interface IKpiCalculator
{
    string Code { get; }

    Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct);
}

/// <summary>The excluded-record kinds the work order calculators count (shown on the card: "N records excluded (imported 12, excluded flag 3)").</summary>
public static class KpiExclusions
{
    public const string Imported = "imported";
    public const string KpiExcluded = "kpi_excluded";
    public const string NoDueDate = "no_due_date";

    // R2 (RPT-09 to RPT-12, contract 1): the reason keys of the other calculators
    public const string Planned = "planned";
    public const string FailureTimeUnknown = "failure_time_unknown";
    public const string NoFailureTime = "no_failure_time";
    public const string TimeOrderInvalid = "time_order_invalid";
    public const string PreCutover = "pre_cutover";
    public const string NoRate = "no_rate";
    public const string Ongoing = "ongoing";
    public const string NoReplacementValue = "no_replacement_value";
    public const string Unpriced = "unpriced";
    public const string NoEstimatedHours = "no_estimated_hours";
    public const string Pending = "pending";
    public const string NoUnitCost = "no_unit_cost";
    public const string Spam = "spam";
    public const string NoSite = "no_site";

    /// <summary>The words of a reason key on the card ("excluded flag" for kpi_excluded; otherwise the key with spaces).</summary>
    public static string Label(string key) => key switch
    {
        KpiExcluded => "excluded flag",
        _ => key.Replace('_', ' '),
    };

    /// <summary>
    /// RPT-08 AC6: the excluded line built by the SERVER, "7 records excluded (imported 5, excluded flag 2)" (keys in ordinal order; zero
    /// counts left out); null when nothing was excluded.
    /// </summary>
    public static string? Text(JsonObject? excluded)
    {
        if (excluded is null) return null;
        var parts = new List<(string Key, int Count)>();
        foreach (var (k, v) in excluded)
        {
            if (v is JsonValue jv && jv.TryGetValue<int>(out var n) && n > 0) parts.Add((k, n));
        }

        if (parts.Count == 0) return null;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var total = parts.Sum(p => p.Count);
        return $"{total.ToString(inv)} record{(total == 1 ? string.Empty : "s")} excluded (" +
               string.Join(", ", parts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{Label(p.Key)} {p.Count.ToString(inv)}")) + ")";
    }
}

/// <summary>The state of one work order at a moment (status from the status events, or the current status for a live value).</summary>
public sealed class WorkOrderAt
{
    public Guid Id { get; set; }
    public bool Imported { get; set; }
    public bool KpiExcluded { get; set; }
    public DateOnly? DueDate { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string Status { get; set; } = default!;
}

/// <summary>Reads the work orders of one site as they stood at a moment (read-only, inside the tenant scope; RLS applies).</summary>
public static class WorkOrderStates
{
    /// <summary>The statuses that count as open for the backlog and overdue KPIs (drafts and terminal statuses never do).</summary>
    public static readonly IReadOnlySet<string> Open = new HashSet<string>(StringComparer.Ordinal)
    {
        WorkOrderStatuses.PendingApproval, WorkOrderStatuses.Approved, WorkOrderStatuses.Planned, WorkOrderStatuses.Scheduled, WorkOrderStatuses.InProgress,
        WorkOrderStatuses.OnHold,
    };

    public static async Task<List<WorkOrderAt>> LoadAsync(AppDbContext db, Guid siteId, DateTimeOffset? end, CancellationToken ct)
    {
        if (end is null)
        {
            return await db.Database.SqlQuery<WorkOrderAt>($"""
                SELECT w.id AS "Id", w.imported AS "Imported", w.kpi_excluded AS "KpiExcluded", w.due_date AS "DueDate", w.created_at AS "CreatedAt", w.status AS "Status"
                FROM app.work_order w WHERE w.site_id = {siteId}
                """).ToListAsync(ct);
        }

        var at = end.Value.ToUniversalTime();
        // the status at the end of the period: the latest status event that occurred before it (an order with no event yet did not exist then)
        return await db.Database.SqlQuery<WorkOrderAt>($"""
            SELECT w.id AS "Id", w.imported AS "Imported", w.kpi_excluded AS "KpiExcluded", w.due_date AS "DueDate", w.created_at AS "CreatedAt", s.to_status AS "Status"
            FROM app.work_order w
            JOIN LATERAL (
              SELECT e.to_status FROM app.work_order_status_event e
              WHERE e.org_id = w.org_id AND e.work_order_id = w.id AND e.occurred_at < {at}
              ORDER BY e.occurred_at DESC, e.recorded_at DESC, e.id DESC LIMIT 1) s ON true
            WHERE w.site_id = {siteId}
            """).ToListAsync(ct);
    }

    /// <summary>Splits the open orders into counted and excluded (<see cref="Excluded"/>).</summary>
    public static (List<WorkOrderAt> Counted, Dictionary<string, int> Excluded) Filter(IEnumerable<WorkOrderAt> open, bool includeImported)
    {
        var excluded = new Dictionary<string, int>(StringComparer.Ordinal);
        var counted = new List<WorkOrderAt>();
        foreach (var w in open)
        {
            if (Excluded(w.Imported, w.KpiExcluded, includeImported) is { } reason) Add(excluded, reason);
            else counted.Add(w);
        }

        return (counted, excluded);
    }

    /// <summary>
    /// K301: an imported order is counted ONCE, under imported, and the version parameter include_imported decides it (M043 forces kpi_excluded on
    /// every imported order, so the import-derived flag does not override the parameter); a non-imported order flagged kpi_excluded by a person
    /// is always excluded. Null = counted.
    /// </summary>
    public static string? Excluded(bool imported, bool kpiExcluded, bool includeImported) =>
        imported ? (includeImported ? null : KpiExclusions.Imported) : kpiExcluded ? KpiExclusions.KpiExcluded : null;

    public static void Add(Dictionary<string, int> map, string key) => map[key] = map.GetValueOrDefault(key) + 1;
}

/// <summary>
/// wo.backlog_open (RPT-09, R 12.1): open work orders at the period end (status pending approval to on hold); drafts never count; imported and
/// kpi_excluded orders are left out and counted. The breakdown groups the open orders by the age bucket limits of the version's parameters.
/// </summary>
[RuleGoverned]
public sealed class BacklogOpenCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => KpiCodes.BacklogOpen;

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var rows = await WorkOrderStates.LoadAsync(db, site.Id, at.EndInstant, ct);
        var (counted, excluded) = WorkOrderStates.Filter(rows.Where(r => WorkOrderStates.Open.Contains(r.Status)), parameters.Bool("include_imported"));
        var limits = parameters.Ints("age_buckets_days");
        var breakdown = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var w in counted)
        {
            var age = at.ReferenceDate.DayNumber - SiteDateMath.ToSiteLocalDate(w.CreatedAt, site.TimeZone).DayNumber;
            var limit = limits.FirstOrDefault(l => age <= l);
            WorkOrderStates.Add(breakdown, limit == 0 ? "over_" + limits[^1].ToString(System.Globalization.CultureInfo.InvariantCulture) : "up_to_" + limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        decimal count = counted.Count;
        return new KpiResult(count, null, count, null, excluded, 0, breakdown);
    }
}

/// <summary>
/// wo.overdue_count (RPT-09, RPT-13): open work orders whose due date plus grace_days is earlier than the reference date in the SITE time zone;
/// open orders without a due date are left out and counted (no_due_date); imported and kpi_excluded orders likewise.
/// </summary>
[RuleGoverned]
public sealed class OverdueCountCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => KpiCodes.OverdueCount;

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var rows = await WorkOrderStates.LoadAsync(db, site.Id, at.EndInstant, ct);
        // K303: a site with no work order in scope reads no_data ("No data"), never 0; a site with orders and none overdue reads 0
        if (rows.Count == 0) return new KpiResult(null, null, null, Run6ReportingValues.ReasonNoData, new Dictionary<string, int>(StringComparer.Ordinal), 0);
        var (counted, excluded) = WorkOrderStates.Filter(rows.Where(r => WorkOrderStates.Open.Contains(r.Status)), parameters.Bool("include_imported"));
        var grace = parameters.Int("grace_days");
        var overdue = 0;
        foreach (var w in counted)
        {
            if (w.DueDate is not { } due)
            {
                WorkOrderStates.Add(excluded, KpiExclusions.NoDueDate);
                continue;
            }

            if (due.AddDays(grace) < at.ReferenceDate) overdue++;
        }

        decimal count = overdue;
        return new KpiResult(count, null, count, null, excluded, 0);
    }
}
