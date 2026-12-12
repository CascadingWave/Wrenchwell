using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Scheduling;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 4 R5: the regulatory inspection tracker, pre-use checks and route stop skip (WOM-50, PMS-22, PMS-23, PMS-24; Functional Spec Inspections
/// v1 sections 4-9; forks K79, K81, K82, K88). The markers name the base verb; the services apply site scope (404 outside every caller site), the
/// verb at the record's site, the correction's scheduling.approve and separation of duties, and the state table (409 ins_invalid_transition).
/// No cancel and no DELETE route: nobody cancels an inspection instance (spec 5.1, 7.3).
/// </summary>
public static class InspectionEndpoints
{
    public static void MapInspections(this RouteGroupBuilder api)
    {
        api.MapGet("/scheduling/inspections", async (string? tab, string? state, string? authority, string? tier, Guid? assetId, int? dueWithin, int? expiringWithin,
            IInspectionService svc, CancellationToken ct) =>
        {
            var list = await svc.ListAsync(tab, state, authority, tier, assetId, dueWithin, expiringWithin, ct);
            return Results.Ok(new { items = list.Items, tiles = list.Tiles });
        }).Requires(Areas.Scheduling, Actions.View);
        api.MapGet("/scheduling/inspections/export", async (string? tab, string? state, string? authority, string? tier, Guid? assetId, int? dueWithin, int? expiringWithin,
            HttpContext http, InspectionService svc, CancellationToken ct) =>
        {
            var f = await svc.ExportAsync(tab, state, authority, tier, assetId, dueWithin, expiringWithin, ct);
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "private, no-store";
            return new CsvStreamResult(f.File, "text/csv");
        }).Requires(Areas.Scheduling, Actions.Export);
        api.MapPost("/scheduling/inspections/existing", async (ExistingCertificateInput req, IInspectionService svc, CancellationToken ct) =>
        {
            var view = await svc.AddExistingAsync(req, ct);
            return Results.Created($"/api/v1/scheduling/inspections/{view.Id}", view);
        }).Requires(Areas.Scheduling, Actions.Create);
        api.MapGet("/scheduling/inspections/preuse", async (IInspectionService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.PreuseAsync(ct) })).Requires(Areas.Scheduling, Actions.View);
        // Run 8 R4a (K8-58, PLT-53-R8-AC1): the operator's pre-use list on the DEVICE. Operator/Driver holds checklists.execute but
        // not scheduling.view, so the web list above (unchanged) refuses them. This bearer-only route declares exactly what it
        // needs - checklists.execute, the same permission as the sibling open/submit routes - and the service answers within the
        // caller's own sites (scheduling.view OR checklists.execute scope). No role gains a grant; no marker overstates access.
        api.MapGet("/mobile/preuse", async (IInspectionService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.DevicePreuseAsync(ct) })).Requires(Areas.Checklists, Actions.Execute).MobileBearerOnly(); // K8-61 (4): the union is the device list's only
        api.MapGet("/scheduling/inspections/preuse/{cycleId:guid}", async (Guid cycleId, IInspectionService svc, CancellationToken ct) =>
            Results.Ok(await svc.PreuseCheckAsync(cycleId, ct))).Requires(Areas.Checklists, Actions.Execute);
        api.MapPost("/scheduling/inspections/preuse/{cycleId:guid}/submit", async (Guid cycleId, SubmitPreuseCheck req, IInspectionService svc, CancellationToken ct) =>
            Results.Ok(await svc.SubmitPreuseAsync(cycleId, req, ct))).Requires(Areas.Checklists, Actions.Execute);
        api.MapGet("/scheduling/inspections/{id:guid}", async (Guid id, IInspectionService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Scheduling, Actions.View);
        api.MapPost("/scheduling/inspections/{id:guid}/result", async (Guid id, RecordInspectionResult req, IInspectionService svc, CancellationToken ct) =>
            Results.Ok(await svc.RecordResultAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Edit);
        api.MapPost("/scheduling/inspections/{id:guid}/addenda", async (Guid id, InspectionAddendumInput req, IInspectionService svc, CancellationToken ct) =>
            Results.Ok(await svc.AddAddendumAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Edit);
        api.MapPost("/scheduling/inspections/{id:guid}/schedule", async (Guid id, ScheduleInspection req, IInspectionService svc, CancellationToken ct) =>
            Results.Ok(await svc.ScheduleAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Move);
        // K97: the second person's seal of a Passed instance (the recorder 403 ins_separation_of_duties; not Passed 409 ins_invalid_transition)
        api.MapPost("/scheduling/inspections/{id:guid}/seal", async (Guid id, SealInspection req, IInspectionService svc, CancellationToken ct) =>
            Results.Ok(await svc.SealAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Approve);

        // K82 / K88: skip a route stop with a reason (work_orders.execute; the order closes with skipped stops)
        api.MapPost("/work-orders/{id:guid}/assets/{lineId:guid}/skip", async (Guid id, Guid lineId, SkipAssetLineRequest req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.SkipAssetLineAsync(id, lineId, req, ct))).Requires(Areas.WorkOrders, Actions.Execute);
    }
}
