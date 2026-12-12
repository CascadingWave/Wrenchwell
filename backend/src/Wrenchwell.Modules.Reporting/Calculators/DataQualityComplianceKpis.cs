using System.Globalization;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

// Run 6 R2, R 12.5 data-quality and compliance KPIs (RPT-18 KPI part, RPT-15 KPIs). Counts only; an unbuilt source reads not_set_up, a site with
// nothing in scope reads no_data (K303 pattern), never a zero that suggests "all clear".

public sealed class KindCountRow
{
    public string Kind { get; set; } = default!;
    public long Count { get; set; }
}

public sealed class CountRow
{
    public long Total { get; set; }
    public long Hits { get; set; }
}

/// <summary>dq.open_by_kind (RPT-18): open and acknowledged data-quality items whose subject asset is at the site (reporting.v_data_quality_facts), by kind.</summary>
[RuleGoverned]
public sealed class DataQualityOpenCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "dq.open_by_kind";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var rows = await KpiSql.RowsAsync<KindCountRow>(db, ct, """
            SELECT f.kind AS "Kind", count(*) AS "Count" FROM reporting.v_data_quality_facts f
            WHERE f.site_id = {0} AND f.detected_at < {1} GROUP BY f.kind
            """, site.Id, KpiTime.Until(site, at));
        var breakdown = rows.ToDictionary(r => r.Kind, r => (int)r.Count, StringComparer.Ordinal);
        return KpiFigures.Count(rows.Sum(r => r.Count), KpiFigures.NewCounts(), breakdown);
    }
}

/// <summary>dq.required_fields_pct: needs the required-field guardrail (WOM-46), which is not built: "Not set up", never a figure.</summary>
[RuleGoverned]
public sealed class RequiredFieldsCalculator : IKpiCalculator
{
    public string Code => "dq.required_fields_pct";

    public Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct) =>
        Task.FromResult(KpiFigures.None(Run6ReportingValues.ReasonNotSetUp, KpiFigures.NewCounts()));
}

/// <summary>cmp.inspections_overdue (CSE-R6-03): REGULATED inspections (of a schedule marked regulated, the ds_inspections rule) with a due date at the site, due before the reference day and not performed by it (site-local dates).</summary>
[RuleGoverned]
public sealed class InspectionsOverdueCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "cmp.inspections_overdue";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var row = (await KpiSql.RowsAsync<CountRow>(db, ct, """
            SELECT count(*) AS "Total",
                   count(*) FILTER (WHERE i.due_local_date < {1} AND (i.performed_local_date IS NULL OR i.performed_local_date > {1})) AS "Hits"
            FROM app.inspection_instance i
            WHERE i.site_id = {0} AND i.due_local_date IS NOT NULL AND i.created_at < {2}
              AND coalesce((SELECT ps.regulated FROM app.pm_schedule ps WHERE ps.org_id = i.org_id AND ps.id = i.pm_schedule_id), false)
            """, site.Id, at.ReferenceDate, KpiTime.Until(site, at))).Single();
        return row.Total == 0 ? KpiFigures.None(Run6ReportingValues.ReasonNoData, KpiFigures.NewCounts()) : KpiFigures.Count(row.Hits, KpiFigures.NewCounts());
    }
}

/// <summary>
/// cmp.calibration_overdue (INV-30, CO-R6-5): measuring instruments at the site whose calibration status is overdue or never (the inventory
/// module's one status derivation, IInstrumentCalibration: today's status); instruments out of service, retired or disposed are left out.
/// </summary>
[RuleGoverned]
public sealed class CalibrationOverdueCalculator(AppDbContext db, IInstrumentCalibration calibration) : IKpiCalculator
{
    public string Code => "cmp.calibration_overdue";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var instruments = await KpiSql.RowsAsync<KpiAssetRow>(db, ct, $$"""
            SELECT a.id AS "Id", a.tag AS "Tag", a.name AS "Name", a.asset_class_id AS "AssetClassId", a.status AS "Status", a.replacement_value AS "ReplacementValue", a.created_at AS "CreatedAt"
            FROM app.asset a WHERE a.measuring_instrument AND {{KpiSql.AssetAtSite}} = {0}
            """, site.Id);
        var excluded = KpiFigures.NewCounts();
        var inService = instruments.Where(a => a.Status == "in_service").ToList();
        if (instruments.Count > inService.Count) excluded["not_in_service"] = instruments.Count - inService.Count;
        if (inService.Count == 0) return KpiFigures.None(Run6ReportingValues.ReasonNoData, excluded);
        var status = await calibration.StatusAsync([.. inService.Select(a => a.Id)], ct);
        var breakdown = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in status.Values.Where(s => s is CalibrationStatuses.Overdue or CalibrationStatuses.Never)) WorkOrderStates.Add(breakdown, s);
        return KpiFigures.Count(breakdown.Values.Sum(), excluded, breakdown);
    }
}

/// <summary>
/// cmp.certificates_expiring: valid qualifications of active people whose primary site is the site, expiring from the reference day to the
/// longest window of the version (a count per window in the breakdown); no qualification at the site = no_data. Counts only (personal data).
/// </summary>
[RuleGoverned]
public sealed class CertificatesExpiringCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "cmp.certificates_expiring";

    public sealed class ExpiryRow
    {
        public DateOnly? ExpiresOn { get; set; }
    }

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var rows = await KpiSql.RowsAsync<ExpiryRow>(db, ct, """
            SELECT q.expires_on AS "ExpiresOn" FROM app.qualification q
            JOIN app.app_user u ON u.org_id = q.org_id AND u.id = q.user_id
            WHERE u.primary_site_id = {0} AND u.status = 'active' AND q.status = 'valid'
            """, site.Id);
        if (rows.Count == 0) return KpiFigures.None(Run6ReportingValues.ReasonNoData, KpiFigures.NewCounts());
        var windows = parameters.Ints("windows_days").Order().ToList();
        var breakdown = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var w in windows)
            breakdown["within_" + w.ToString(CultureInfo.InvariantCulture)] = rows.Count(r => r.ExpiresOn is { } e && e >= at.ReferenceDate && e <= at.ReferenceDate.AddDays(w));
        var longest = windows.Count == 0 ? 0 : windows[^1];
        return KpiFigures.Count(rows.Count(r => r.ExpiresOn is { } e && e >= at.ReferenceDate && e <= at.ReferenceDate.AddDays(longest)), KpiFigures.NewCounts(), breakdown);
    }
}

/// <summary>cmp.clock_breaches: deadline clocks of the site's orders, and (Run 12 R3, F535) of the review tasks on its pack records when the version in force counts them (clock_subjects, F743), that breached in the period; a site with no clock = no_data.</summary>
[RuleGoverned]
public sealed class ClockBreachesCalculator(AppDbContext db) : IKpiCalculator
{
    public string Code => "cmp.clock_breaches";

    public async Task<KpiResult> ComputeAsync(KpiSite site, KpiMoment at, KpiParameters parameters, CancellationToken ct)
    {
        var row = (await KpiSql.RowsAsync<CountRow>(db, ct, """
            SELECT count(*) AS "Total", count(*) FILTER (WHERE k.breached_at >= {1} AND k.breached_at < {2}) AS "Hits"
            FROM app.work_order_clock k
            LEFT JOIN app.work_order w ON w.org_id = k.org_id AND w.id = k.work_order_id
            LEFT JOIN app.review_task rt ON rt.org_id = k.org_id AND k.subject_kind = 'review_task' AND rt.id = k.subject_id
            LEFT JOIN app.pack_record pr ON pr.org_id = k.org_id AND rt.subject_kind = 'pack_record' AND pr.id = rt.subject_id AND {3}
            WHERE coalesce(w.site_id, pr.site_id) = {0} AND k.created_at < {2}
            """, site.Id, KpiTime.From(site, at), KpiTime.Until(site, at), ReviewTasks(parameters))).Single();
        return row.Total == 0 ? KpiFigures.None(Run6ReportingValues.ReasonNoData, KpiFigures.NewCounts()) : KpiFigures.Count(row.Hits, KpiFigures.NewCounts());
    }

    /// <summary>Run 12 R3b (F743): the version's own clock_subjects decide whether review task clocks count (absent = work order clocks only, the pre-R3 definition).</summary>
    private static bool ReviewTasks(KpiParameters parameters) =>
        parameters.TextsOrNull(KpiComputeRegistry.ClockSubjectsParam)?.Contains(KpiComputeRegistry.ClockSubjectReviewTask, StringComparer.Ordinal) == true;
}
