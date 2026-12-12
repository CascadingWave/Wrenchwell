using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 3 R6a, the closeout forward path (WOM-28, WOM-29, WOM-20, WOM-47, MOB-24, WOM-18, WOM-03; Functional Spec Closeout v1 sections 6
/// to 13; contract "API", F103). The markers name the base permission; site scope (404), the holder rule of a completion, separation
/// of duties and the refusal codes are enforced in CloseoutService. Writes are idempotent through X-Client-Operation-Id. No DELETE
/// route: closeout rounds and failure codes are never deleted (failure codes are retired).
/// </summary>
public static class CloseoutEndpoints
{
    public static void MapCloseout(this RouteGroupBuilder api)
    {
        var wo = api.MapGroup("/work-orders");
        wo.MapGet("/failure-codes", async (Guid? assetClassId, FailureCodeService svc, CancellationToken ct) => Results.Ok(new { items = await svc.OfferedAsync(assetClassId, ct) }))
            .Requires(Areas.WorkOrders, Actions.View);
        wo.MapGet("/{id:guid}/closeout", async (Guid id, CloseoutService svc, CancellationToken ct) => Results.Ok(await svc.ViewAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        wo.MapPost("/{id:guid}/closeout", async (Guid id, CompleteCloseoutRequest req, CloseoutService svc, CancellationToken ct) => Results.Ok(await svc.CompleteAsync(id, req, ct)))
            .Requires(Areas.WorkOrders, Actions.View); // F103: the holder rule and work_orders.execute are checked in the service (403 with the reason)
        wo.MapPost("/{id:guid}/verify", async (Guid id, VerifyCloseoutRequest req, CloseoutService svc, CancellationToken ct) => Results.Ok(await svc.VerifyAsync(id, req, ct)))
            .Requires(Areas.WorkOrders, Actions.Verify);
        wo.MapPost("/{id:guid}/verify-remote", async (Guid id, VerifyRemoteRequest req, CloseoutService svc, CancellationToken ct) =>
            Results.Ok(await svc.VerifyRemoteAsync(id, req, ct))).Requires(Areas.WorkOrders, Actions.VerifyRemote);
        wo.MapPost("/{id:guid}/return", async (Guid id, ReturnCloseoutRequest req, CloseoutService svc, CancellationToken ct) => Results.Ok(await svc.ReturnAsync(id, req, ct)))
            .Requires(Areas.WorkOrders, Actions.Verify);
        wo.MapPost("/{id:guid}/close", async (Guid id, CloseWorkOrderRequest req, CloseoutService svc, CancellationToken ct) => Results.Ok(await svc.CloseAsync(id, req, ct)))
            .Requires(Areas.WorkOrders, Actions.Close);
        wo.MapPost("/{id:guid}/out-of-service", async (Guid id, OutOfServiceRequest req, CloseoutService svc, CancellationToken ct) =>
            Results.Ok(await svc.OutOfServiceAsync(id, req, ct))).Requires(Areas.WorkOrders, Actions.Execute);
        wo.MapPost("/{id:guid}/return-to-service", async (Guid id, ReturnToServiceRequest req, CloseoutService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReturnToServiceAsync(id, req, ct))).Requires(Areas.WorkOrders, Actions.Verify);
        wo.MapGet("/{id:guid}/cost", async (Guid id, CloseoutService svc, CancellationToken ct) => Results.Ok(await svc.CostAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);

        api.MapGet("/admin/failure-codes", async (FailureCodeService svc, CancellationToken ct) => Results.Ok(new { items = await svc.AllAsync(ct) }))
            .Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
        api.MapPost("/admin/failure-codes", async (SaveFailureCode req, FailureCodeService svc, CancellationToken ct) =>
        {
            var c = await svc.AddAsync(req, ct);
            return Results.Created($"/api/v1/admin/failure-codes/{c.Id}", c);
        }).Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
        api.MapPost("/admin/failure-codes/{id:guid}/retire", async (Guid id, RetireFailureCode? req, FailureCodeService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireAsync(id, req ?? new RetireFailureCode(null), ct))).Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
    }
}
