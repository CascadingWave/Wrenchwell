using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 2 Round E, custody of portable assets and tools (AST-30, INV-29; FunctionalSpec_Wrenchwell_Custody_v1 section 9).
/// No DELETE and no PUT on a record. The markers name the base permission; site scope, the holder and checker rights,
/// the custody.edit/administer paths and the error codes are enforced in CustodyService.
/// </summary>
public static class CustodyEndpoints
{
    public static void MapCustody(this RouteGroupBuilder api)
    {
        var custody = api.MapGroup("/custody");
        custody.MapGet("/", async (string? status, bool? mine, Guid? holderId, Guid? assetId, Guid? siteId, Guid? classId, bool? toolsOnly, DateTimeOffset? dueBefore,
                int? page, int? pageSize, string? sort, string? dir, CustodyService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(new CustodyQuery(status, mine, holderId, assetId, siteId, classId, toolsOnly, dueBefore, page, pageSize, sort, dir), ct)))
            .Requires(Areas.Custody, Actions.View);
        custody.MapGet("/lookup", async (string? code, Guid? assetId, CustodyService svc, CancellationToken ct) => Results.Ok(await svc.LookupAsync(code, assetId, ct)))
            .Requires(Areas.Custody, Actions.View);
        custody.MapGet("/conditions", async (CustodyService svc, CancellationToken ct) => Results.Ok(await svc.ConditionsAsync(ct))).Requires(Areas.Custody, Actions.View);
        custody.MapGet("/{id:guid}", async (Guid id, CustodyService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Custody, Actions.View);
        custody.MapPost("/check-out", async (CheckOutRequest req, CustodyService svc, CancellationToken ct) =>
        {
            var r = await svc.CheckOutAsync(req, ct);
            return Results.Created($"/api/v1/custody/{r.Id}", r);
        }).Requires(Areas.Custody, Actions.Create);
        custody.MapPost("/{id:guid}/check-in", async (Guid id, CheckInRequest req, CustodyService svc, CancellationToken ct) => Results.Ok(await svc.CheckInAsync(id, req, ct)))
            .Requires(Areas.Custody, Actions.View);
        custody.MapPost("/{id:guid}/due", async (Guid id, ChangeDueRequest req, CustodyService svc, CancellationToken ct) => Results.Ok(await svc.ChangeDueAsync(id, req, ct)))
            .Requires(Areas.Custody, Actions.View);
        api.MapGet("/assets/{assetId:guid}/custody", async (Guid assetId, CustodyService svc, CancellationToken ct) => Results.Ok(await svc.ForAssetAsync(assetId, ct)))
            .Requires(Areas.Custody, Actions.View);
    }
}
