using Wrenchwell.Data;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

// Run 6 R2, RPT-09 (work-management KPIs) and the RPT-13 settings that drive them. One calculator per seeded code (contract 1); every
// figure from the version in force at the period end; populations exclude drafts, pending approval, cancelled and declined orders (rule 2).

/// <summary>wo.aging: the mean age in site-local days of the open orders at the period end (the backlog population).</summary>
[RuleGoverned]
public sealed class AgingCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "wo.aging";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var rows = await WorkOrderStates.LoadAsync(db, site.Id, at.EndInstant, ct);
        var (counted, excluded) = WorkOrderStates.Filter(rows.Where(r => WorkOrderStates.Open.Contains(r.Status)), parameters.Bool("include_imported"));
        decimal days = counted.Sum(w => at.ReferenceDate.DayNumber - SiteDateMath.ToSiteLocalDate(w.CreatedAt, site.TimeZone).DayNumber);
        return KpiFigures.Ratio(days, counted.Count, percent: false, excluded);
    }
}

/// <summary>Shared shape of the completion-share KPIs (RPT-09 AC4, AC5): the orders of the period after the K301 rule, a numerator predicate.</summary>
internal static class CompletionShare
{
    public static async Task<KpiResult> ComputeAsync(AppDbContext db, KpiSite site, KpiMoment at, KpiParameters parameters, string column, Func<WoFact, bool> counts,
        CancellationToken ct, Func<List<WoFact>, IReadOnlyDictionary<string, int>?>? breakdown = null)
    {
        var rows = await WoFacts.LoadAsync(db, site.Id, column, KpiTime.From(site, at), KpiTime.Until(site, at), ct);
        var (counted, excluded) = WoFacts.Filter(rows, parameters.Bool("include_imported"));
        return KpiFigures.Ratio(counted.Count(counts), counted.Count, percent: true, excluded, breakdown: breakdown?.Invoke(counted));
    }
}

/// <summary>wo.planned_pct (RPT-09 AC4): orders first completed in the period that are planned (planned_work and not broke-in) / all of them.</summary>
[RuleGoverned]
public sealed class PlannedPctCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "wo.planned_pct";

    public Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct) =>
        CompletionShare.ComputeAsync(db, site, at, parameters, WoFacts.ByFirstCompleted, w => w.Planned, ct,
            list => new Dictionary<string, int>(StringComparer.Ordinal) { ["planned_from_pm"] = list.Count(w => w.Planned && w.Source == "pm") });
}

/// <summary>wo.reactive_pct (RPT-09 AC4): all orders first completed in the period that are not planned / all of them (the entry's "all others").</summary>
[RuleGoverned]
public sealed class ReactivePctCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "wo.reactive_pct";

    public Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct) =>
        CompletionShare.ComputeAsync(db, site, at, parameters, WoFacts.ByFirstCompleted, w => !w.Planned, ct);
}

/// <summary>wo.proactive_pct: orders first completed whose source is one of the version's sources or that are planned / all of them.</summary>
[RuleGoverned]
public sealed class ProactivePctCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "wo.proactive_pct";

    public Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var sources = parameters.Texts("sources").ToHashSet(StringComparer.Ordinal);
        return CompletionShare.ComputeAsync(db, site, at, parameters, WoFacts.ByFirstCompleted, w => sources.Contains(w.Source) || w.PlannedWork, ct);
    }
}

/// <summary>wo.reopen_rate (RPT-09 AC5): orders first closed in the period with a reopen count of at least one / orders first closed in the period.</summary>
[RuleGoverned]
public sealed class ReopenRateCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "wo.reopen_rate";

    public Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct) =>
        CompletionShare.ComputeAsync(db, site, at, parameters, WoFacts.ByFirstClosed, w => w.ReopenCount > 0, ct);
}

/// <summary>wo.first_time_completion (RPT-09 AC5): orders first closed in the period never reopened and with no returned closeout round / those orders.</summary>
[RuleGoverned]
public sealed class FirstTimeCompletionCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "wo.first_time_completion";

    public Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct) =>
        CompletionShare.ComputeAsync(db, site, at, parameters, WoFacts.ByFirstClosed, w => w.ReopenCount == 0 && !w.Returned, ct);
}

// ------------------------------------------------------------------------------------------------ schedule and PM compliance (pm_cycle)

public sealed class PmCycleFact
{
    public string Outcome { get; set; } = default!;
    public int? LateDays { get; set; }
    public int? GraceDaysApplied { get; set; }
    public int? KpiDefinitionVersion { get; set; }
    public decimal? EstimatedHours { get; set; }
    public string? SurvivorOutcome { get; set; }
    public int? SurvivorLateDays { get; set; }
    public int? SurvivorGraceDays { get; set; }
}

public sealed class PmCountRules
{
    public int Version { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public string CountCancelled { get; set; } = default!;
    public string CountSkipped { get; set; } = default!;
    public string CountSuspended { get; set; } = default!;
    public string CountConsolidated { get; set; } = default!;
}
/// <summary>
/// Compliance from app.pm_cycle, the compliance fact table (RPT-09 AC3, RPT-13 AC6, RPT-15): cycles due in the period at the site (site-local
/// due dates); on time = late_days not above the grace frozen on the cycle; missed counts as not on time; open cycles are pending and counted;
/// cancelled, consolidated, skipped and suspended cycles count by <c>how</c> (excluded and counted, not_completed, or
/// completed_if_survivor_on_time); the hours basis weights by the order's estimated hours and leaves out (and counts) cycles without them.
/// </summary>
[RuleGoverned]
internal static class PmCycleCompliance
{
    public static async Task<KpiResult> ComputeAsync(AppDbContext db, KpiSite site, KpiMoment at, bool hoursBasis, Func<PmCycleFact, string, string> how,
        CancellationToken ct, Action<PmCycleFact>? each = null, Action<PmCycleFact>? left = null)
    {
        var cycles = await KpiSql.RowsAsync<PmCycleFact>(db, ct, """
            SELECT c.outcome AS "Outcome", c.late_days AS "LateDays", c.grace_days_applied AS "GraceDaysApplied", c.kpi_definition_version AS "KpiDefinitionVersion",
                   w.estimated_hours AS "EstimatedHours", s.outcome AS "SurvivorOutcome", s.late_days AS "SurvivorLateDays", s.grace_days_applied AS "SurvivorGraceDays"
            FROM app.pm_cycle c
            JOIN app.pm_instance i ON i.org_id = c.org_id AND i.id = c.instance_id
            LEFT JOIN app.work_order w ON w.org_id = c.org_id AND w.id = c.work_order_id
            LEFT JOIN app.pm_cycle s ON s.org_id = c.org_id AND s.id = c.consolidated_into_cycle_id
            WHERE i.site_id = {0} AND c.due_local_date >= {1} AND c.due_local_date <= {2}
            """, site.Id, at.PeriodStart, at.ReferenceDate);
        var excluded = KpiFigures.NewCounts();
        decimal numerator = decimal.Zero, denominator = decimal.Zero;
        foreach (var c in cycles)
        {
            bool onTime;
            switch (c.Outcome)
            {
                case "completed":
                    onTime = OnTime(c.LateDays, c.GraceDaysApplied);
                    break;
                case "missed":
                    onTime = false;
                    break;
                case "cancelled" or "skipped" or "suspended_excluded" or "consolidated":
                    var rule = how(c, c.Outcome);
                    if (rule == PmKpiCountRules.Excluded)
                    {
                        left?.Invoke(c); // R3_02: excluded BY its version's rule (named with it); open and suppressed cycles are counted nowhere
                        WorkOrderStates.Add(excluded, c.Outcome == "suspended_excluded" ? "suspended" : c.Outcome);
                        continue;
                    }

                    onTime = rule == PmKpiCountRules.CompletedIfSurvivorOnTime && c.SurvivorOutcome == "completed" && OnTime(c.SurvivorLateDays, c.SurvivorGraceDays);
                    break;
                case "open":
                    WorkOrderStates.Add(excluded, KpiExclusions.Pending);
                    continue;
                default: // suppressed: not due for compliance
                    WorkOrderStates.Add(excluded, c.Outcome);
                    continue;
            }

            decimal weight = decimal.One;
            if (hoursBasis)
            {
                if (c.EstimatedHours is not { } h)
                {
                    WorkOrderStates.Add(excluded, KpiExclusions.NoEstimatedHours);
                    continue;
                }

                weight = h;
            }

            each?.Invoke(c); // CR_03: only a cycle that reaches the denominator names its PM KPI definition version
            denominator += weight;
            if (onTime) numerator += weight;
        }

        return KpiFigures.Ratio(numerator, denominator, percent: true, excluded);
    }

    private static bool OnTime(int? lateDays, int? grace) => (lateDays ?? 0) <= (grace ?? 0);
}

/// <summary>
/// wo.schedule_compliance (RPT-09 AC3, RPT-13 AC6; K307): the basis and the outcome counting of ITS OWN version in force at the period end
/// (count_cancelled, count_consolidated, count_skipped, count_suspended; absent = the D7 default, excluded and counted); never pm_kpi_definition.
/// </summary>
[RuleGoverned]
public sealed class ScheduleComplianceCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => KpiCodes.ScheduleCompliance;

    public Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct) =>
        PmCycleCompliance.ComputeAsync(db, site, at, parameters.Text("basis") == "hours", (_, outcome) => parameters.TextOrNull(outcome switch
        {
            "cancelled" => KpiCodes.CountCancelled,
            "consolidated" => KpiCodes.CountConsolidated,
            "skipped" => KpiCodes.CountSkipped,
            _ => KpiCodes.CountSuspended,
        }) ?? PmKpiCountRules.Excluded, ct);
}

/// <summary>
/// pm.compliance (C-12, K307): counts EXACTLY as the PM KPI definition: the version the cycle snapshotted, else the version in force at the
/// period end, else the version-1 defaults that PmKpi.EnsureAsync creates and IPmKpiText displays (PmKpiCountRules, one shared source).
/// </summary>
[RuleGoverned]
public sealed class PmComplianceCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => KpiCodes.PmCompliance;

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var rules = await KpiSql.RowsAsync<PmCountRules>(db, ct, """
            SELECT k.version AS "Version", k.effective_from AS "EffectiveFrom", k.count_cancelled AS "CountCancelled", k.count_skipped AS "CountSkipped",
                   k.count_suspended AS "CountSuspended", k.count_consolidated AS "CountConsolidated"
            FROM app.pm_kpi_definition k ORDER BY k.version
            """);
        var inForce = rules.Where(r => r.EffectiveFrom <= at.ReferenceDate).OrderByDescending(r => r.Version).FirstOrDefault() ?? rules.FirstOrDefault();
        PmCountRules? Rule(PmCycleFact c) => rules.FirstOrDefault(x => x.Version == c.KpiDefinitionVersion) ?? inForce;
        // CSE-R6-02 (K307 stands): every cycle of the period counts under the version it resolves to HERE; the same resolution names the
        // versions applied (with their cycle counts) in the displayed text and the stored breakdown, so the label can never differ from the rule
        var applied = new SortedDictionary<int, int>();
        var excludedBy = new SortedDictionary<int, int>(); // R3_02: cycles a version's rule excluded
        var result = await PmCycleCompliance.ComputeAsync(db, site, at, false, (c, outcome) =>
        {
            var r = Rule(c);
            return outcome switch
            {
                "cancelled" => r?.CountCancelled ?? PmKpiCountRules.DefaultCancelled,
                "skipped" => r?.CountSkipped ?? PmKpiCountRules.DefaultSkipped,
                "suspended_excluded" => r?.CountSuspended ?? PmKpiCountRules.DefaultSuspended,
                _ => r?.CountConsolidated ?? PmKpiCountRules.DefaultConsolidated,
            };
        }, ct, c =>
        {
            if ((Rule(c)?.Version ?? c.KpiDefinitionVersion) is { } v) applied[v] = applied.GetValueOrDefault(v) + 1;
        }, c =>
        {
            if ((Rule(c)?.Version ?? c.KpiDefinitionVersion) is { } v) excludedBy[v] = excludedBy.GetValueOrDefault(v) + 1;
        });
        return applied.Count == 0 && excludedBy.Count == 0 ? result : result with { PmVersions = applied, PmExcluded = excludedBy };
    }
}

// ------------------------------------------------------------------------------------------------ requests

public sealed class RequestFact
{
    public DateTimeOffset SubmittedAt { get; set; }
    public DateTimeOffset? At { get; set; }
    public Guid? ReasonId { get; set; }
    public string? ReasonLabel { get; set; }
}

/// <summary>wo.request_approval_time: hours from submission to the first conversion to a work order, for requests converted in the period.</summary>
[RuleGoverned]
public sealed class RequestApprovalTimeCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "wo.request_approval_time";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var rows = await KpiSql.RowsAsync<RequestFact>(db, ct, """
            SELECT r.submitted_at AS "SubmittedAt", h.at AS "At", NULL::uuid AS "ReasonId", NULL::text AS "ReasonLabel"
            FROM app.work_request r
            JOIN LATERAL (SELECT min(x.occurred_at) AS at FROM app.request_status_history x WHERE x.org_id = r.org_id AND x.request_id = r.id AND x.to_status = 'converted') h ON true
            WHERE r.site_id = {0} AND h.at >= {1} AND h.at < {2}
            """, site.Id, KpiTime.From(site, at), KpiTime.Until(site, at));
        var hours = rows.Sum(r => KpiTime.Hours(r.SubmittedAt, r.At!.Value));
        return KpiFigures.Ratio(hours, rows.Count, percent: false, KpiFigures.NewCounts());
    }
}

/// <summary>wo.decline_reasons: requests declined in the period, grouped by reason ("not_specified" without one); spam is left out and counted.</summary>
[RuleGoverned]
public sealed class DeclineReasonsCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "wo.decline_reasons";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var (from, until) = (KpiTime.From(site, at), KpiTime.Until(site, at));
        var declined = await KpiSql.RowsAsync<RequestFact>(db, ct, """
            SELECT r.submitted_at AS "SubmittedAt", h.at AS "At", r.declined_reason_id AS "ReasonId", NULL::text AS "ReasonLabel"
            FROM app.work_request r
            JOIN LATERAL (SELECT min(x.occurred_at) AS at FROM app.request_status_history x WHERE x.org_id = r.org_id AND x.request_id = r.id AND x.to_status = 'declined') h ON true
            WHERE r.site_id = {0} AND h.at >= {1} AND h.at < {2}
            """, site.Id, from, until);
        var spam = await KpiSql.RowsAsync<RequestFact>(db, ct, """
            SELECT r.submitted_at AS "SubmittedAt", h.at AS "At", NULL::uuid AS "ReasonId", NULL::text AS "ReasonLabel"
            FROM app.work_request r
            JOIN LATERAL (SELECT min(x.occurred_at) AS at FROM app.request_status_history x WHERE x.org_id = r.org_id AND x.request_id = r.id AND x.to_status = 'spam') h ON true
            WHERE r.site_id = {0} AND h.at >= {1} AND h.at < {2}
            """, site.Id, from, until);
        var excluded = KpiFigures.NewCounts();
        if (spam.Count > 0) excluded[KpiExclusions.Spam] = spam.Count;
        var breakdown = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in declined) WorkOrderStates.Add(breakdown, r.ReasonId?.ToString() ?? "not_specified");
        return KpiFigures.Count(declined.Count, excluded, breakdown);
    }
}
