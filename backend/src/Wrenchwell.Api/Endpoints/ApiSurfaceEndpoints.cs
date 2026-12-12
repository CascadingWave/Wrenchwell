using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 6 R4a (builder A4): the API surface of PLT-29 and RPT-24 Part A. GET /openapi.json is the OpenAPI document (a signed-in session or an
/// API key; route and permission metadata only, no tenant data, no secret). The report and KPI reads for Excel and BI tools are GET only and
/// go through the same services and the one gate as the screens (ReportAccess: the source verbs, the site scope, the cost rule): an API key
/// never holds view_costs, so cost columns and cost KPI values are ABSENT for keys. reports.view reads, reports.export streams the CSV.
/// </summary>
public static class ApiSurfaceEndpoints
{
    private static IEnumerable<KeyValuePair<string, string>> Query(HttpRequest req) => req.Query.Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value.ToString()));

    /// <summary>Run 13 R2 (FLT-29 AC6): an optional yyyy-MM-dd query value of a compliance report (from, to).</summary>
    private static DateOnly? Day(HttpRequest req, string key) =>
        DateOnly.TryParseExact(req.Query[key].ToString(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Run 13b R1 (F1509): the query parameters a filtered pack row source may read (names lower-case; at most 20, values at most 200 characters).</summary>
    private static readonly string[] ReservedReportKeys = ["siteid", "from", "to", "page", "pagesize", "asof"];

    private static Dictionary<string, string> ReportFilters(HttpRequest req) => ReportFilters(req, ReservedReportKeys);

    /// <summary>
    /// The one filter rule of the report and pack row routes (final-head review F3: shared with the healthcare board and history): the excluded
    /// keys are left out first, then at most 20 filters; an oversized name (422) or value (400 filter_too_long) is refused, never dropped.
    /// </summary>
    internal static Dictionary<string, string> ReportFilters(HttpRequest req, IReadOnlyCollection<string> excluded)
    {
        ArgumentNullException.ThrowIfNull(req);
        // review fix (FX1-3): the run's own parameters are excluded first, then at most 20 filters; an oversized value is refused (400), never dropped
        var filters = req.Query.Where(kv => !excluded.Contains(kv.Key.ToLowerInvariant())).ToList();
        foreach (var kv in filters)
        {
            if (kv.Key.Length > 60) throw new Wrenchwell.SharedKernel.ValidationException(kv.Key[..60], "Keep the parameter name to 60 characters.");
            if (kv.Value.ToString().Length > 200)
                throw new Wrenchwell.SharedKernel.CodedException(400, "filter_too_long", "Keep the filter value to 200 characters.",
                    new Dictionary<string, object?> { ["parameter"] = kv.Key, ["errors"] = new Dictionary<string, string[]> { [kv.Key] = ["Keep the filter value to 200 characters."] } });
        }

        if (filters.Count > 20) throw new Wrenchwell.SharedKernel.ValidationException("filters", "Send at most 20 filters.");
        return filters.GroupBy(kv => kv.Key.ToLowerInvariant(), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value.ToString(), StringComparer.Ordinal);
    }

    public static void MapApiSurface(this RouteGroupBuilder api)
    {
        api.MapGet("/openapi.json", async (HttpContext http, CancellationToken ct) => Results.Text(await ApiDocument.JsonAsync(http.RequestServices, ct), "application/json"))
            .SignedIn().AllowsApiKeys();

        // RPT-24 Part A: report rows (the page envelope) and the CSV export of a catalog report
        // Run 12 R6 (SAF-70 AC6, D12): a compliance report code (cmp_*, RPT-15 and the pack-provided RPT-16 register) is served by the compliance
        // reports with the same envelope and the same gate as GET /reports/compliance/{code}
        api.MapGet("/reports/{code}/rows", async (string code, Guid? siteId, int? page, int? pageSize, HttpRequest req, ReportCatalog svc, ComplianceReports compliance,
            CancellationToken ct) =>
        {
            var r = await compliance.KnowsAsync(code, ct) // Run 13 R3: a pack definition served by source too
                ? await compliance.RunAsync(code, new Wrenchwell.Modules.Reporting.Contracts.ReportQuery(siteId, Day(req, "from"), Day(req, "to"), page ?? 1, pageSize ?? 0)
                    { AsOf = Day(req, "asOf"), Filters = ReportFilters(req) }, ct) // Run 13b R1 (F1509): as-of and the filters of a pack row source
                : await svc.RunAsync(code, siteId, Query(req), page ?? 1, pageSize ?? 0, ct);
            return Results.Ok(new
            {
                code = r.Code, title = r.Title, available = r.Available, live = r.Live, siteId = r.SiteId, columns = r.Columns, items = r.Rows, page = r.Page,
                pageSize = r.PageSize, total = r.Total, truncated = r.Truncated, maxRows = r.MaxRows, notice = r.Notice,
            });
        }).Requires(Areas.Reports, Actions.View);
        api.MapGet("/reports/{code}/export.csv", async (string code, Guid? siteId, HttpRequest req, ReportCatalog svc, ComplianceReports compliance, CancellationToken ct) =>
            new CsvStreamResult(await compliance.KnowsAsync(code, ct) ? await compliance.ExportAsync(code, siteId, ct, Day(req, "from"), Day(req, "to")) : await svc.ExportAsync(code, siteId, Query(req), ct)))
            .Requires(Areas.Reports, Actions.Export);

        // RPT-24 Part A: KPI list, snapshot values (definition version and as-of per value) and the displayed definition
        api.MapGet("/kpis", async (KpiApiReads svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(ct) })).Requires(Areas.Reports, Actions.View);
        api.MapGet("/kpis/{code}/values", async (string code, Guid? siteId, DateOnly? from, DateOnly? to, string? grain, KpiApiReads svc, CancellationToken ct) =>
            Results.Ok(await svc.ValuesAsync(code, siteId, from, to, grain, ct))).Requires(Areas.Reports, Actions.View);
        api.MapGet("/kpis/{code}/definition", async (string code, KpiApiReads svc, CancellationToken ct) => Results.Ok(await svc.DefinitionAsync(code, ct)))
            .Requires(Areas.Reports, Actions.View);
    }
}
