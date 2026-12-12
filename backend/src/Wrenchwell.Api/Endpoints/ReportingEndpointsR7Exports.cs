using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 7 ONB-R7-8 (spec section 8, E-12 to E-14; RB-16): queued report exports. POST /reports/exports {savedReportId | reportCode,
/// siteId, filter} answers 202 {id, state} (X-Client-Operation-Id required: a retry gets the first answer with Idempotent-Replayed);
/// GET /reports/exports lists the caller's own; GET /reports/exports/{id}, /file and POST /cancel are the requester's only (404 for
/// anyone else and any other organization). Every route declares Requires(reports, export); the service applies the source verbs, the
/// site scope and the cost gate exactly as the streamed export does. The catalog and saved export routes queue above queue_rows
/// (<see cref="Accepted"/>) and stream at or under it as before.
/// </summary>
public static class ReportingEndpointsR7Exports
{
    /// <summary>The answer of an interactive export: the CSV stream, or 202 with the queued request.</summary>
    public static IResult Accepted(ReportExportOutcome o) =>
        o.Stream is { } s ? new CsvStreamResult(s) : Results.Accepted($"/api/v1/reports/exports/{o.Queued!.Id}", o.Queued);

    public static void MapReportingR7Exports(this RouteGroupBuilder r)
    {
        var x = r.MapGroup("/exports");
        x.MapPost("/", async (ReportExportRequestBody? body, ReportExportRequestService svc, CancellationToken ct) =>
        {
            var v = await svc.RequestAsync(body, ct);
            return Results.Accepted($"/api/v1/reports/exports/{v.Id}", v);
        }).Requires(Areas.Reports, Actions.Export).RequiresOperationId();
        x.MapGet("/", async (ReportExportRequestService svc, CancellationToken ct) => Results.Ok(await svc.MineAsync(ct))).Requires(Areas.Reports, Actions.Export);
        x.MapGet("/{id:guid}", async (Guid id, ReportExportRequestService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Reports, Actions.Export);
        x.MapGet("/{id:guid}/file", async (Guid id, HttpContext http, ReportExportRequestService svc, CancellationToken ct) =>
        {
            var (name, content) = await svc.DownloadAsync(id, ct);
            return Results.File(content, "text/csv; charset=utf-8", await SandboxWatermark.FileNameAsync(http, name));
        }).Requires(Areas.Reports, Actions.Export);
        x.MapPost("/{id:guid}/cancel", async (Guid id, ReportExportRequestService svc, CancellationToken ct) => Results.Ok(await svc.CancelAsync(id, ct)))
            .Requires(Areas.Reports, Actions.Export);
    }
}
