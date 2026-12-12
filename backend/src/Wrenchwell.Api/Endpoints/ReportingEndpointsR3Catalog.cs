using System.Text.Json.Nodes;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 6 R3a routes of builder B3 (r3_contract.md sections 2 and 3): the report catalog and viewer (RPT-01), report exports (RPT-23), the
/// allow-listed builder (RPT-02) and saved reports with shares. Every route declares Requires(reports, verb); reports.* is necessary, never
/// sufficient: the services apply the dataset's source verbs and the site scope through the one gate (ReportAccess), with 404 outside the
/// caller's sites or organization. Exports need reports.export here plus the source area's export verb (the service) and STREAM
/// (CsvStreamResult: chunked, no Content-Length) through CsvStreamWriter after the cap check and the committed export event. Saved-report
/// writes REQUIRE X-Client-Operation-Id. No DELETE route: saved reports are retired (DeleteGuard refuses record-specifically). No output cache.
/// </summary>
public static class ReportingEndpointsR3Catalog
{
    private static IEnumerable<KeyValuePair<string, string>> Query(HttpRequest req) => req.Query.Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value.ToString()));

    public static void MapReportingR3Catalog(this RouteGroupBuilder r)
    {
        // catalog and viewer (RPT-01): reports.view plus the dataset's source verb (the service)
        r.MapGet("/catalog", async (ReportCatalog svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).Requires(Areas.Reports, Actions.View);
        r.MapGet("/catalog/{code}/run", async (string code, Guid? siteId, int? page, int? pageSize, bool? print, HttpRequest req, ReportCatalog svc, CancellationToken ct) =>
            Results.Ok(await svc.RunAsync(code, siteId, Query(req), page ?? 1, pageSize ?? 0, ct, print == true))).Requires(Areas.Reports, Actions.View);
        // Run 7 ONB-R7-8: streamed at or under reporting.export queue_rows as before; fix round 3 FR-R7-7 (CSE-R7-G4-06): above it the GET never
        // queues (422 export_queue_required naming POST /reports/exports, which needs an operation id); the screens queue through that POST
        r.MapGet("/catalog/{code}/export", async (string code, Guid? siteId, HttpRequest req, ReportExportRequestService svc, CancellationToken ct) =>
            ReportingEndpointsR7Exports.Accepted(await svc.CatalogExportAsync(code, siteId, Query(req), ct, mayQueue: false))).Requires(Areas.Reports, Actions.Export);

        // builder (RPT-02): the dataset picker and a live run of a spec (no SQL text; reports.create)
        r.MapGet("/datasets", async (ReportBuilder svc, CancellationToken ct) => Results.Ok(await svc.DatasetsAsync(ct))).Requires(Areas.Reports, Actions.Create);
        r.MapPost("/builder/run", async (JsonObject? body, int? page, int? pageSize, ReportBuilder svc, CancellationToken ct) =>
        {
            var compiled = await svc.CompileAsync(ReportBuilder.Parse(body), SpecMode.Builder, null, null, null, ct);
            return Results.Ok(await svc.RunAsync(compiled, "builder", "Report builder", page ?? 1, pageSize ?? 0, true, ct));
        }).Requires(Areas.Reports, Actions.Create);

        // saved reports (RPT-02 SR1 to SR4): the owner or reports.administer edits, shares and retires (the service's rule)
        r.MapGet("/saved", async (SavedReportService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).Requires(Areas.Reports, Actions.View);
        r.MapGet("/saved/{id:guid}", async (Guid id, SavedReportService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Reports, Actions.View);
        r.MapPost("/saved", async (SavedReportBody body, SavedReportService svc, CancellationToken ct) => Results.Ok(await svc.CreateAsync(body, ct)))
            .Requires(Areas.Reports, Actions.Create).RequiresOperationId();
        r.MapPut("/saved/{id:guid}", async (Guid id, SavedReportBody body, SavedReportService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, body, ct)))
            .Requires(Areas.Reports, Actions.Create).RequiresOperationId();
        r.MapPost("/saved/{id:guid}/share", async (Guid id, SavedReportShareBody body, SavedReportService svc, CancellationToken ct) =>
            Results.Ok(await svc.ShareAsync(id, body, ct))).Requires(Areas.Reports, Actions.Create).RequiresOperationId();
        r.MapPost("/saved/{id:guid}/retire", async (Guid id, SavedReportRetireBody body, SavedReportService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireAsync(id, body, ct))).Requires(Areas.Reports, Actions.Create).RequiresOperationId();
        r.MapGet("/saved/{id:guid}/run", async (Guid id, Guid? siteId, int? page, int? pageSize, bool? print, HttpRequest req, SavedReportService svc, CancellationToken ct) =>
            Results.Ok(await svc.RunAsync(id, siteId, Query(req), page ?? 1, pageSize ?? 0, ct, print == true))).Requires(Areas.Reports, Actions.View);
        r.MapGet("/saved/{id:guid}/export", async (Guid id, Guid? siteId, HttpRequest req, ReportExportRequestService svc, CancellationToken ct) =>
            ReportingEndpointsR7Exports.Accepted(await svc.SavedExportAsync(id, siteId, Query(req), ct, mayQueue: false))).Requires(Areas.Reports, Actions.Export);
    }
}
