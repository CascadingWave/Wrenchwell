using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 6 R1 reporting routes (RPT-05, 07, 08, 13, 14; contract sections 2, 5, 6, 7). Every route declares Requires(reports, verb); reports.*
/// is necessary, never sufficient: the services apply the A11 catalog rule and the KPI's source verb through the one gate (ReportAccess), with
/// 404 outside the caller's sites or organization. Every write REQUIRES X-Client-Operation-Id. No DELETE route and no draft edit route (A4,
/// K283): a wrong draft is withdrawn and drafted again. No output cache (D5).
/// </summary>
public static class ReportingEndpoints
{
    public static void MapReporting(this RouteGroupBuilder api)
    {
        var r = api.MapGroup("/reports");

        r.MapGet("/access", async (KpiLibraryService svc, CancellationToken ct) => Results.Ok(await svc.AccessAsync(ct)))
            .Requires(Areas.Reports, Actions.View);

        // KPI library (RPT-08) and settings (RPT-13)
        r.MapGet("/kpis", async (string? family, bool? pending, KpiLibraryService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(family, pending == true, ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapGet("/kpis/{code}", async (string code, KpiLibraryService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(code, ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapPost("/kpis/{code}/preview", async (string code, KpiPreviewBody body, KpiLibraryService svc, CancellationToken ct) => Results.Ok(await svc.PreviewAsync(code, body, ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapPost("/kpis/{code}/versions", async (string code, KpiDraftBody body, KpiLibraryService svc, CancellationToken ct) =>
        {
            var v = await svc.DraftAsync(code, body, ct);
            return Results.Created($"/api/v1/reports/kpis/{code}/versions/{v.VersionNo}", v);
        }).Requires(Areas.Reports, Actions.Administer).RequiresOperationId();
        r.MapPost("/kpis/{code}/versions/{versionNo:int}/approve", async (string code, int versionNo, KpiApproveBody body, KpiLibraryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveAsync(code, versionNo, body, ct))).Requires(Areas.Reports, Actions.Approve).RequiresOperationId();
        r.MapPost("/kpis/{code}/versions/{versionNo:int}/reject", async (string code, int versionNo, KpiReasonBody body, KpiLibraryService svc, CancellationToken ct) =>
            Results.Ok(await svc.RejectAsync(code, versionNo, body, ct))).Requires(Areas.Reports, Actions.Approve).RequiresOperationId();
        // the drafter or reports.administer (the service's rule): the route needs reports.view
        r.MapPost("/kpis/{code}/versions/{versionNo:int}/withdraw", async (string code, int versionNo, KpiReasonBody body, KpiLibraryService svc, CancellationToken ct) =>
            Results.Ok(await svc.WithdrawAsync(code, versionNo, body, ct))).Requires(Areas.Reports, Actions.View).RequiresOperationId();
        r.MapGet("/settings", async (KpiLibraryService svc, CancellationToken ct) => Results.Ok(await svc.SettingsAsync(ct)))
            .Requires(Areas.Reports, Actions.View);

        // targets (RPT-14)
        r.MapGet("/targets", async (string? kpi, Guid? siteId, bool? history, KpiTargetService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(kpi, siteId, history == true, ct))).Requires(Areas.Reports, Actions.View);
        r.MapPost("/targets", async (KpiTargetBody body, KpiTargetService svc, CancellationToken ct) =>
        {
            var t = await svc.SetAsync(body, ct);
            return Results.Created($"/api/v1/reports/targets/{t.Id}", t);
        }).Requires(Areas.Reports, Actions.Edit).RequiresOperationId();

        // snapshots, trend and live values (RPT-07, RPT-14)
        r.MapGet("/kpis/{code}/trend", async (string code, Guid? siteId, string? periodKind, int? periods, KpiSnapshotService svc, CancellationToken ct) =>
            Results.Ok(await svc.TrendAsync(code, siteId, periodKind, periods, ct))).Requires(Areas.Reports, Actions.View);
        r.MapGet("/kpis/{code}/live", async (string code, Guid? siteId, KpiSnapshotService svc, CancellationToken ct) => Results.Ok(await svc.LiveAsync(code, siteId, ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapPost("/kpis/{code}/snapshots/recompute", async (string code, KpiRecomputeBody body, KpiSnapshotService svc, CancellationToken ct) =>
            Results.Ok(await svc.RecomputeAsync(code, body, ct))).Requires(Areas.Reports, Actions.Administer).RequiresOperationId();

        r.MapReportingR2(); // Run 6 R2a: budgets, data quality, compliance reports (ReportingEndpointsR2.cs)
        r.MapReportingR3Dash(); // Run 6 R3a: dashboards, Home, operations page, alerts, import/export catalog (ReportingEndpointsR3Dash.cs)
        r.MapReportingR3Catalog(); // Run 6 R3a: report catalog, viewer runs and exports, the builder and saved reports (ReportingEndpointsR3Catalog.cs)
        r.MapReportingR4Delivery(); // Run 6 R4a (builder B4): schedules, the delivery log and file, the executive summary (ReportingEndpointsR4Delivery.cs)
        r.MapReportingR7Exports(); // Run 7 ONB-R7-8: queued report exports above queue_rows (ReportingEndpointsR7Exports.cs)
    }
}
