using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Inventory;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 5 R4 inventory routes (INV-28 counts, INV-30 calibration, K235 consistency; r4_design.md section 5, K241). Every route declares its
/// permission; site scope is the services' (404 outside the caller's sites). Every mutating route REQUIRES X-Client-Operation-Id (a retry
/// answers the first result). Blind counts: the sheet GET never carries a system quantity; the review GET carries them only to a person
/// who counted no line on a Submitted or later sheet. No DELETE route: sheets are cancelled, calibration records are sealed and corrected
/// by a new record.
/// </summary>
public static class InventoryR4Endpoints
{
    public static void MapInventoryR4(this RouteGroupBuilder api)
    {
        // counts (CN1-CN8)
        api.MapGet("/inventory/counts", async (Guid? storeroomId, string? state, CountService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(storeroomId, state, ct)))
            .Requires(Areas.Inventory, Actions.View);
        api.MapGet("/inventory/counts/export.csv", async (Guid? storeroomId, string? state, CountService svc, CancellationToken ct) =>
            new CsvStreamResult(await svc.ExportCsvAsync(storeroomId, state, ct))).Requires(Areas.Inventory, Actions.Export);
        api.MapGet("/inventory/counts/{id:guid}", async (Guid id, CountService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.View);
        api.MapGet("/inventory/counts/{id:guid}/review", async (Guid id, CountService svc, CancellationToken ct) => Results.Ok(await svc.ReviewAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.View);
        api.MapPost("/inventory/counts", async (CountPlanBody body, CountService svc, CancellationToken ct) =>
        {
            var v = await svc.PlanAsync(body, ct);
            return Results.Created($"/api/v1/inventory/counts/{v.Id}", v);
        }).Requires(Areas.Inventory, Actions.Count).RequiresOperationId();
        api.MapPost("/inventory/counts/{id:guid}/start", async (Guid id, CountService svc, CancellationToken ct) => Results.Ok(await svc.StartAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.Count).RequiresOperationId();
        api.MapPut("/inventory/counts/{id:guid}/lines/{lineId:guid}", async (Guid id, Guid lineId, CountLineBody body, CountService svc, CancellationToken ct) =>
            Results.Ok(await svc.CountLineAsync(id, lineId, body, ct))).Requires(Areas.Inventory, Actions.Count).RequiresOperationId();
        api.MapPost("/inventory/counts/{id:guid}/submit", async (Guid id, CountService svc, CancellationToken ct) => Results.Ok(await svc.SubmitAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.Count).RequiresOperationId();
        api.MapPost("/inventory/counts/{id:guid}/approve", async (Guid id, CountApproveBody? body, CountService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveAsync(id, body ?? new CountApproveBody(null), ct))).Requires(Areas.Inventory, Actions.Count).RequiresOperationId();
        api.MapPost("/inventory/counts/{id:guid}/reject", async (Guid id, CountRejectBody? body, CountService svc, CancellationToken ct) =>
            Results.Ok(await svc.RejectAsync(id, body ?? new CountRejectBody(null, null), ct))).Requires(Areas.Inventory, Actions.Count).RequiresOperationId();
        api.MapPost("/inventory/counts/{id:guid}/recount", async (Guid id, CountService svc, CancellationToken ct) => Results.Ok(await svc.RecountAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.Count).RequiresOperationId();
        api.MapPost("/inventory/counts/{id:guid}/post", async (Guid id, CountService svc, CancellationToken ct) => Results.Ok(await svc.PostAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.Count).RequiresOperationId();
        api.MapPost("/inventory/counts/{id:guid}/cancel", async (Guid id, CountCancelBody? body, CountService svc, CancellationToken ct) =>
            Results.Ok(await svc.CancelAsync(id, body ?? new CountCancelBody(null), ct))).Requires(Areas.Inventory, Actions.Count).RequiresOperationId();

        // calibration (CL1-CL3)
        // CO-R6-5: the body stays a bare array (D16, additive only); the cut is told by X-Total-Rows (rows in scope) and X-Truncated
        api.MapGet("/inventory/calibration", async (Guid? siteId, string? status, Guid? assetId, Guid? classId, CalibrationService svc, HttpContext http, CancellationToken ct) =>
        {
            var page = await svc.PageAsync(siteId, status, assetId, classId, ct);
            http.Response.Headers["X-Total-Rows"] = page.Total.ToString(System.Globalization.CultureInfo.InvariantCulture);
            http.Response.Headers["X-Truncated"] = page.Truncated ? "true" : "false";
            http.Response.Headers["X-Row-Cap"] = CalibrationService.ScreenCap.ToString(System.Globalization.CultureInfo.InvariantCulture); // CO-R7-17: the notice names the server's cap
            return Results.Ok(page.Rows);
        }).Requires(Areas.Inventory, Actions.View);
        api.MapGet("/inventory/calibration/export.csv", async (Guid? siteId, string? status, Guid? assetId, Guid? classId, CalibrationService svc, CancellationToken ct) =>
            new CsvStreamResult(await svc.ExportCsvAsync(siteId, status, assetId, classId, ct))).Requires(Areas.Inventory, Actions.Export);
        // Run 15 R6 (FDA-24 to FDA-28; spec Pack D R6 4.9): the calibration profile in force at the instrument's site (applies false where no pack carries one)
        api.MapGet("/inventory/calibration/profile", async (Guid assetId, CalibrationService svc, CancellationToken ct) => Results.Ok(await svc.ProfileAsync(assetId, ct)))
            .Requires(Areas.Inventory, Actions.View);
        api.MapGet("/inventory/calibration/{id:guid}", async (Guid id, CalibrationService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.View);
        api.MapPost("/inventory/calibration", async (CalibrationBody body, CalibrationService svc, CancellationToken ct) =>
        {
            var v = await svc.RecordAsync(body, ct);
            return Results.Created($"/api/v1/inventory/calibration/{v.Id}", v);
        }).Requires(Areas.Inventory, Actions.Create).RequiresOperationId();
        api.MapPut("/inventory/calibration/{id:guid}", async (Guid id, CalibrationBody body, CalibrationService svc, CancellationToken ct) =>
            Results.Ok(await svc.EditAsync(id, body, ct))).Requires(Areas.Inventory, Actions.Create).RequiresOperationId();
        api.MapPost("/inventory/calibration/{id:guid}/approve", async (Guid id, CalibrationService svc, CancellationToken ct) => Results.Ok(await svc.ApproveAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.Edit).RequiresOperationId();
        // Run 15 R7 (FDA-32; spec Pack D R7 4.2; RC4: the as-built calibration prefix): send an instrument to a vendor (out of service, reason at_vendor)
        api.MapPost("/inventory/calibration/instruments/{assetId:guid}/send-out", async (Guid assetId, Wrenchwell.Modules.Inventory.Contracts.SendOutBody body, CalibrationService svc,
            CancellationToken ct) => Results.Ok(await svc.SendOutAsync(assetId, body, ct))).Requires(Areas.Inventory, Actions.Edit).RequiresOperationId();

        // the measuring instrument flag of an asset (assets.edit at the asset's site, checked in the service)
        api.MapPut("/assets/{id:guid}/measuring-instrument", async (Guid id, MeasuringInstrumentBody body, CalibrationService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetInstrumentAsync(id, body, ct))).Requires(Areas.Assets, Actions.Edit).RequiresOperationId();

        // the stock balance consistency check on demand (K235; never rewrites a balance)
        api.MapGet("/inventory/consistency", async (InventoryConsistency svc, CancellationToken ct) => Results.Ok(await svc.CheckAsync(ct)))
            .Requires(Areas.Inventory, Actions.Administer).OnAllSites(); // Gate 4 CSE-R5-37: an organization-wide check needs administer on all sites
    }
}
