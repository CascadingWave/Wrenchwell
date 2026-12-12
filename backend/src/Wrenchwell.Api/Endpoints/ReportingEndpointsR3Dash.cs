using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 6 R3a reporting routes of builder C3 (r3_contract.md sections 4 to 6): dashboards (RPT-19, RPT-22), Home (D28), the operations leader
/// page (RPT-20), KPI threshold alerts (RPT-04) and the import and export catalog (PLT-31). Every route declares Requires(reports, verb);
/// reports.* is necessary, never sufficient: the services apply the source verbs, the site scope and the cost rule of the VIEWER through the
/// one gate (ReportAccess), with 404 outside the caller's sites or organization. Writes REQUIRE X-Client-Operation-Id. No DELETE route: a
/// dashboard or an alert rule is retired (DeleteGuard refuses DELETE record-specifically). No output cache (D5).
/// </summary>
public static class ReportingEndpointsR3Dash
{
    public static void MapReportingR3Dash(this RouteGroupBuilder r)
    {
        // dashboards (RPT-19, RPT-22): reports.view reads; reports.create makes, copies, edits own, shares and retires; a role default needs reports.administer (the service's rule)
        r.MapGet("/dashboards", async (bool? retired, DashboardService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(retired == true, ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapGet("/dashboards/home", async (DashboardService svc, CancellationToken ct) => Results.Ok(await svc.HomeAsync(ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapGet("/dashboards/{id:guid}", async (Guid id, DashboardService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapPost("/dashboards", async (DashboardBody body, DashboardService svc, CancellationToken ct) =>
        {
            var d = await svc.CreateAsync(body, ct);
            return Results.Created($"/api/v1/reports/dashboards/{d.Id}", d);
        }).Requires(Areas.Reports, Actions.Create).RequiresOperationId();
        r.MapPut("/dashboards/{id:guid}", async (Guid id, DashboardBody body, DashboardService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, body, ct)))
            .Requires(Areas.Reports, Actions.Create).RequiresOperationId();
        r.MapPost("/dashboards/{id:guid}/copy", async (Guid id, DashboardCopyBody body, DashboardService svc, CancellationToken ct) =>
        {
            var d = await svc.CopyAsync(id, body, ct);
            return Results.Created($"/api/v1/reports/dashboards/{d.Id}", d);
        }).Requires(Areas.Reports, Actions.Create).RequiresOperationId();
        r.MapPost("/dashboards/{id:guid}/share", async (Guid id, DashboardShareBody body, DashboardService svc, CancellationToken ct) => Results.Ok(await svc.ShareAsync(id, body, ct)))
            .Requires(Areas.Reports, Actions.Create).RequiresOperationId();
        r.MapPost("/dashboards/{id:guid}/retire", async (Guid id, DashboardRetireBody body, DashboardService svc, CancellationToken ct) => Results.Ok(await svc.RetireAsync(id, body, ct)))
            .Requires(Areas.Reports, Actions.Create).RequiresOperationId();

        // pickers (K320): people for alert recipients and shares (reports.create or reports.edit, the service's rule), roles for share audiences
        r.MapGet("/people", async (string? q, DashboardService svc, CancellationToken ct) => Results.Ok(await svc.PeopleAsync(q, ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapGet("/audiences", async (DashboardService svc, CancellationToken ct) => Results.Ok(await svc.AudiencesAsync(ct)))
            .Requires(Areas.Reports, Actions.Create);

        // the operations leader page (RPT-20): reports.view, not offered to Technician or Storeroom (the service's rule, 403)
        r.MapGet("/operations", async (Guid? siteId, OpsLeaderPage svc, CancellationToken ct) => Results.Ok(await svc.ReadAsync(siteId, ct)))
            .Requires(Areas.Reports, Actions.View);

        // KPI threshold alerts (RPT-04, C-07): reports.edit plus the KPI's source verb (and view_costs for a cost KPI) to write; the library rule to read
        r.MapGet("/alerts", async (bool? retired, KpiAlertService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(retired == true, ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapGet("/alerts/{id:guid}", async (Guid id, KpiAlertService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapPost("/alerts", async (KpiAlertBody body, KpiAlertService svc, CancellationToken ct) =>
        {
            var a = await svc.CreateAsync(body, ct);
            return Results.Created($"/api/v1/reports/alerts/{a.Id}", a);
        }).Requires(Areas.Reports, Actions.Edit).RequiresOperationId();
        r.MapPut("/alerts/{id:guid}", async (Guid id, KpiAlertBody body, KpiAlertService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, body, ct)))
            .Requires(Areas.Reports, Actions.Edit).RequiresOperationId();
        r.MapPost("/alerts/{id:guid}/pause", async (Guid id, KpiAlertReasonBody body, KpiAlertService svc, CancellationToken ct) => Results.Ok(await svc.PauseAsync(id, body, ct)))
            .Requires(Areas.Reports, Actions.Edit).RequiresOperationId();
        r.MapPost("/alerts/{id:guid}/resume", async (Guid id, KpiAlertReasonBody body, KpiAlertService svc, CancellationToken ct) => Results.Ok(await svc.ResumeAsync(id, body, ct)))
            .Requires(Areas.Reports, Actions.Edit).RequiresOperationId();
        r.MapPost("/alerts/{id:guid}/retire", async (Guid id, KpiAlertReasonBody body, KpiAlertService svc, CancellationToken ct) => Results.Ok(await svc.RetireAsync(id, body, ct)))
            .Requires(Areas.Reports, Actions.Edit).RequiresOperationId();

        // the import and export catalog (PLT-31): every template and export with the caller's allowed flag and the limit rule
        r.MapGet("/imports-exports", async (ImportExportCatalog svc, CancellationToken ct) => Results.Ok(await svc.ReadAsync(ct)))
            .Requires(Areas.Reports, Actions.View);
    }
}
