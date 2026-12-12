using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 6 R4a reporting routes of builder B4 (r4_contract.md section 0; R4Q1): report schedules (RPT-03, RPT-21), the delivery log and the
/// delivered file, the monthly executive summary. Every route declares Requires(reports, verb); the services apply the owner / administer
/// rule, the RECIPIENT-only file rule (404 otherwise) and the summary's reports.view + reports.export rule (403). Writes REQUIRE
/// X-Client-Operation-Id. No DELETE route: a schedule is retired (405). The audit packet routes ride on /exports (RecordsEndpoints, E-25 to E-28).
/// </summary>
public static class ReportingEndpointsR4Delivery
{
    public static void MapReportingR4Delivery(this RouteGroupBuilder r)
    {
        r.MapGet("/schedules", async (bool? retired, ReportScheduleService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(retired, ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapGet("/schedules/{id:guid}", async (Guid id, ReportScheduleService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapPost("/schedules", async (ReportScheduleBody body, ReportScheduleService svc, CancellationToken ct) =>
        {
            var s = await svc.CreateAsync(body, ct);
            return Results.Created($"/api/v1/reports/schedules/{s.Id}", s);
        }).Requires(Areas.Reports, Actions.Create).RequiresOperationId();
        // the owner, reports.edit or reports.administer (the service's rule): the routes need reports.view
        r.MapPost("/schedules/{id:guid}/pause", async (Guid id, ReportScheduleReasonBody body, ReportScheduleService svc, CancellationToken ct) =>
            Results.Ok(await svc.PauseAsync(id, body, ct))).Requires(Areas.Reports, Actions.View).RequiresOperationId();
        r.MapPost("/schedules/{id:guid}/resume", async (Guid id, ReportScheduleReasonBody body, ReportScheduleService svc, CancellationToken ct) =>
            Results.Ok(await svc.ResumeAsync(id, body, ct))).Requires(Areas.Reports, Actions.View).RequiresOperationId();
        r.MapPost("/schedules/{id:guid}/retire", async (Guid id, ReportScheduleReasonBody body, ReportScheduleService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireAsync(id, body, ct))).Requires(Areas.Reports, Actions.View).RequiresOperationId();

        // the delivery log: own schedules and "Delivered to me" (mine=true); all with reports.administer
        r.MapGet("/deliveries", async (Guid? scheduleId, bool? mine, ReportScheduleService svc, CancellationToken ct) =>
            Results.Ok(await svc.DeliveriesAsync(scheduleId, mine == true, ct))).Requires(Areas.Reports, Actions.View);
        r.MapGet("/deliveries/{id:guid}/file", async (Guid id, HttpContext http, ReportScheduleService svc, CancellationToken ct) =>
        {
            var (name, content) = await svc.FileAsync(id, ct);
            http.Response.Headers.CacheControl = "private, no-store"; // CSE-R6-17: no browser or proxy copy of report rows
            return Results.File(content, "text/csv; charset=utf-8", await SandboxWatermark.FileNameAsync(http, name)); // K329 / K326: SANDBOX- prefix in a sandbox
        }).Requires(Areas.Reports, Actions.View);

        // K329 (RPT-21 recorded send): reports.create + reports.export (the service's rule), users only, each recipient evaluated as that user
        r.MapPost("/exec-summary/send", async (ExecSummarySendBody body, ExecSummarySendService svc, CancellationToken ct) => Results.Ok(await svc.SendAsync(body, ct)))
            .Requires(Areas.Reports, Actions.Create).RequiresOperationId();

        // K329: the caller's own record audit packets (RPT-17); requesting one is POST /exports {kind:"record_packet"}
        r.MapGet("/packets", async (RecordPacketService svc, CancellationToken ct) => Results.Ok(await svc.MineAsync(ct)))
            .Requires(Areas.Reports, Actions.Export);

        // the monthly executive summary (RPT-21): reports.view + reports.export (the service's rule), the viewer's own sites and cost right
        r.MapGet("/executive-summary", async (string? month, Guid? siteId, ExecSummaryBuilder svc, IClock clock, CancellationToken ct) =>
        {
            DateOnly m;
            if (month is null)
            {
                var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
                m = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
            }
            else if (!ExecSummaryBuilder.TryMonth(month, out m))
            {
                throw new ValidationException("month", "Give the month as YYYY-MM.");
            }

            return Results.Ok(await svc.BuildAsync(m, siteId, ct));
        }).Requires(Areas.Reports, Actions.View);
    }
}
