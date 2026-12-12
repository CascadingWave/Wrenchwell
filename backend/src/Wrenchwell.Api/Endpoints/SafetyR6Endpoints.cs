using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 12 R6 part A (SAF-64 safety data sheet access, SAF-68 retention floor acknowledgment; Functional Spec Safety R6 section 5; rulings
/// F913, F919). The SDS writes need inventory.edit on all sites (Run 12 review fix J1, F1033; the service still checks the site of each named area), the reads inventory.view (area list) or
/// work_orders.view (the work order safety panel, at the order's site); a work order, part, attachment or area outside the caller's scope or
/// organization answers 404 with the unknown-id body. Every sheet read writes inventory.sds.opened before the bytes are served (no row, no
/// bytes). The area print is a POST (inventory.sds.list_printed), never a GET with a side effect. The retention floor acknowledgment is by a
/// holder of retention.acknowledge_floor (decided by the service: 403 retention_acknowledge_forbidden otherwise). No DELETE route.
/// </summary>
public static class SafetyR6Endpoints
{
    public static void MapSafetyR6(this RouteGroupBuilder api)
    {
        // SDS details and use areas (K-SDS2, K-SDS3)
        api.MapPatch("/parts/{id:guid}/attachments/{attId:guid}/sds-details", async (Guid id, Guid attId, SdsDetailsBody body, SdsService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateDetailsAsync(id, attId, body, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites() // Run 12 review fix J1 (F1033): an org-wide part
            .WithDescription("Records the revision label (1 to 40 characters after trimming) and the date received (yyyy-MM-dd) of a safety data sheet; receivedOn absent "
                             + "keeps the date, null clears it; 422 fields_invalid otherwise. Needs inventory.edit on all sites.");
        api.MapPut("/parts/{id:guid}/sds-use-areas", async (Guid id, SdsUseAreasBody body, SdsService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetUseAreasAsync(id, body, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites() // Run 12 review fix J1 (F1033): an org-wide part
            .WithDescription("Sets the areas (location nodes) where the chemical is used; an unknown, other-organization or closed node answers 422 fields_invalid; the same "
                             + "set writes nothing. Needs inventory.edit on all sites.");

        // the work order safety panel's SDS section (K-SDS4, K-SDS5)
        api.MapGet("/work-orders/{id:guid}/safety/sds", async (Guid id, SdsService svc, CancellationToken ct) => Results.Ok(await svc.PanelAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        api.MapGet("/work-orders/{id:guid}/safety/sds/{attId:guid}/content", async (Guid id, Guid attId, HttpContext http, SdsService svc, IFileService files, CancellationToken ct) =>
        {
            var fileId = await svc.PanelSheetAsync(id, attId, ct);
            var read = await files.ReadAsync(fileId, ct) ?? throw new NotFoundException("Work order"); // a held (unscanned or infected) file is not served
            await svc.OpenedAsync(attId, SdsService.SurfacePanel, id, ct); // the access row first: no row, no bytes
            // a user-uploaded sheet, answered as the part attachment route does: never rendered inline, no sniffing, a sandbox if opened anyway
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(read.Content, read.File.ContentType, read.File.OriginalName);
        }).Requires(Areas.WorkOrders, Actions.View);

        // the area list and its print (K-SDS6)
        api.MapGet("/inventory/sds/areas/{id:guid}", async (Guid id, SdsService svc, CancellationToken ct) => Results.Ok(await svc.AreaAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.View);
        api.MapPost("/inventory/sds/areas/{id:guid}/print", async (Guid id, SdsService svc, CancellationToken ct) => Results.Ok(await svc.PrintAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.View);

        // the retention floor acknowledgment by a holder of retention.acknowledge_floor (K-RET2, F913)
        api.MapPost("/records/retention/acknowledgments", async (AcknowledgeFloorRequest req, RetentionService svc, CancellationToken ct) =>
        {
            var r = await svc.AcknowledgeFloorAsync(req, ct);
            return Results.Created($"/api/v1/records/retention/acknowledgments/{r.Id}", r);
        }).SignedIn().ReplayCreatedAsOk()
            .WithDescription("A holder of retention.acknowledge_floor acknowledges a period shorter than the source floor of a record type (reason 10 to 1000); a later "
                             + "proposal of the same type and period joins it. Without the right: 403 retention_acknowledge_forbidden.");
    }
}
