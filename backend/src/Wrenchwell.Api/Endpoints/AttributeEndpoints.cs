using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 9 R2 (PEN-17; Functional Spec Pack enablement R2 section 5): the effective-dated attributes of an asset. The values in force on a date and
/// the history of one attribute (assets.view), and a changed value or a correction (assets.edit; a protected attribute by a person only). The
/// asset's site decides visibility (404 with the unknown-id body outside it).
/// </summary>
public static class AttributeEndpoints
{
    public static void MapAttributes(this RouteGroupBuilder api)
    {
        api.MapGet("/assets/{id:guid}/attributes", async (Guid id, DateOnly? asOf, AttributeValueService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.InForceAsync(id, asOf, ct) })).Requires(Areas.Assets, Actions.View);
        api.MapGet("/assets/{id:guid}/attributes/{code}/history", async (Guid id, string code, AttributeValueService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.HistoryAsync(id, code, ct) })).Requires(Areas.Assets, Actions.View);
        // Run 13 R1 (FLT-13): several values from one date, all or none (the literal route wins over {code}: no attribute is coded "batch")
        api.MapPost("/assets/{id:guid}/attributes/batch", async (Guid id, AttributeBatch req, VehicleAttributeBatch svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.SaveAsync(id, req, ct) })).Requires(Areas.Assets, Actions.Edit);
        api.MapPost("/assets/{id:guid}/attributes/{code}", async (Guid id, string code, SetAttributeValue req, AttributeValueService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetAsync(id, code, req, ct))).Requires(Areas.Assets, Actions.Edit);
    }
}
