using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 6 R2a reporting routes (r2_contract.md sections 2 to 4): budgets (RPT-27), the data-quality dashboard (RPT-18) and the compliance
/// reports (RPT-15). Every route declares Requires(reports, verb); reports.* is necessary, never sufficient: the services apply the source
/// verbs and the site scope through the one gate (ReportAccess), with 404 outside the caller's sites or organization. Writes REQUIRE
/// X-Client-Operation-Id. No DELETE route (budgets are retired, retained). No output cache (D5).
/// </summary>
public static class ReportingEndpointsR2
{
    public static void MapReportingR2(this RouteGroupBuilder r)
    {
        // budgets (RPT-27): reports.administer PLUS work_orders.view_costs at the site for set, retire and read (C-07, the service's rule)
        r.MapGet("/budgets", async (Guid? siteId, DateOnly? from, DateOnly? to, bool? history, BudgetService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(siteId, from, to, history == true, ct))).Requires(Areas.Reports, Actions.Administer);
        r.MapGet("/budgets/vs-actual", async (Guid? siteId, DateOnly? month, int? year, BudgetService svc, CancellationToken ct) =>
            Results.Ok(await svc.VsActualAsync(siteId, month, year, ct))).Requires(Areas.Reports, Actions.Administer);
        r.MapGet("/budgets/{id:guid}", async (Guid id, BudgetService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Reports, Actions.Administer);
        r.MapPost("/budgets", async (ReportBudgetBody body, BudgetService svc, CancellationToken ct) => Results.Ok(await svc.SetAsync(body, ct)))
            .Requires(Areas.Reports, Actions.Administer).RequiresOperationId();
        r.MapPost("/budgets/{id:guid}/retire", async (Guid id, ReportBudgetRetireBody body, BudgetService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireAsync(id, body, ct))).Requires(Areas.Reports, Actions.Administer).RequiresOperationId();

        // data quality (RPT-18): read-only, live; data_quality.view and assets.view at the site (the service's scope)
        r.MapGet("/data-quality", async (DataQualityDashboard svc, CancellationToken ct) => Results.Ok(await svc.ReadAsync(ct)))
            .Requires(Areas.Reports, Actions.View);

        // compliance reports (RPT-15, K299): the catalog filtered by the caller's verbs, and a live run of one report
        r.MapGet("/compliance", async (ComplianceReports svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct)))
            .Requires(Areas.Reports, Actions.View);
        // Run 14 R7 (REF-67-AC5, additive): applianceId narrows a pack row source to one subject (an id the caller cannot see is the unknown 404)
        r.MapGet("/compliance/{code}", async (string code, Guid? siteId, DateOnly? from, DateOnly? to, int? page, int? pageSize, Guid? applianceId, ComplianceReports svc,
                CancellationToken ct) =>
            Results.Ok(await svc.RunAsync(code, new ReportQuery(siteId, from, to, page ?? 1, pageSize ?? 0) { SubjectId = applianceId }, ct))).Requires(Areas.Reports, Actions.View);
    }
}
