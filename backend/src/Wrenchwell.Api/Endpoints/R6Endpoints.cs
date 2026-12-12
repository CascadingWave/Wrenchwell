using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Scheduling;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 9 R6 (PEN-41 to PEN-47; D18, D19, D28 to D30; forks K704 to K716; contract R6Support T2 to T8): asset couplings (assets), the derived
/// valid-through dates of an asset (assets.view; read only, no write route exists), checklist limit sets (checklists.administer; changes on all
/// sites: organization-wide data), readings by instrument (assets.view), part flag checks (inventory.administer; changes on all sites) and timed
/// entries inside a work order or a pack record (the route names work_orders.view; the service checks the parent's view or edit right per kind,
/// K716). Every route names a permission; the services decide site scope (another site's or organization's id answers the unknown-id 404). No
/// DELETE route: couplings end, limit sets and checks retire, plans end. Run 9 R7 first item (R6 STOP IDLE ruling): the six create POST routes
/// RequireOperationId and answer a replay with the first body (ReplayCreatedAsOk, the R2 to R5 pattern).
/// </summary>
public static class R6Endpoints
{
    public static void MapR6(this RouteGroupBuilder api)
    {
        // ---------------------------------------------------------------- couplings (T2)
        api.MapPost("/assets/{id:guid}/couplings", async (Guid id, StartCoupling req, AssetCouplingService svc, CancellationToken ct) =>
        {
            var c = await svc.StartAsync(id, req, ct);
            return Results.Created($"/api/v1/assets/{id}/couplings", c);
        }).Requires(Areas.Assets, Actions.Edit).RequiresOperationId().ReplayCreatedAsOk();
        // Run 13 R1 (FLT-14 AC2, F1202): ?on=yyyy-MM-dd adds asOf and the units coupled on that date (items stay as before)
        api.MapGet("/assets/{id:guid}/couplings", async (Guid id, DateOnly? on, AssetCouplingService svc, CancellationToken ct) =>
        {
            var items = await svc.ListAsync(id, ct);
            if (on is not { } day) return Results.Ok(new { items });
            var at = await svc.OnAsync(id, day, ct);
            return Results.Ok(new { items, asOf = at.AsOf, units = at.Units });
        }).Requires(Areas.Assets, Actions.View);
        api.MapPut("/assets/{id:guid}/couplings/{couplingId:guid}/end", async (Guid id, Guid couplingId, EndCoupling req, AssetCouplingService svc, CancellationToken ct) =>
            Results.Ok(await svc.EndAsync(id, couplingId, req, ct))).Requires(Areas.Assets, Actions.Edit);
        api.MapPut("/assets/{id:guid}/couplings/{couplingId:guid}", async (Guid id, Guid couplingId, CorrectCoupling req, AssetCouplingService svc, CancellationToken ct) =>
            Results.Ok(await svc.CorrectAsync(id, couplingId, req, ct))).Requires(Areas.Assets, Actions.Edit);

        // ---------------------------------------------------------------- derived valid-through (T3; D30: derived only)
        // Run 13 R3 (FLT-39, seam P8): the record types whose latest component set has a failed component, beside the derived rows
        api.MapGet("/assets/{id:guid}/validity", async (Guid id, ValidityDeriver svc, CancellationToken ct) =>
                Results.Ok(new { items = await svc.ForAssetAsync(id, ct), notPassed = await svc.NotPassedAsync(id, ct) }))
            .Requires(Areas.Assets, Actions.View);

        // ---------------------------------------------------------------- limit sets (T5)
        var limits = api.MapGroup("/checklists/limit-sets");
        limits.MapGet("", async (Guid? assetClassId, string? limitKey, LimitSetService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(assetClassId, limitKey, ct)))
            .Requires(Areas.Checklists, Actions.Administer);
        limits.MapGet("/{id:guid}", async (Guid id, LimitSetService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Checklists, Actions.Administer);
        limits.MapPost("", async (SaveLimitSet req, LimitSetService svc, CancellationToken ct) =>
        {
            var l = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/checklists/limit-sets/{l.Id}", l);
        }).Requires(Areas.Checklists, Actions.Administer).OnAllSites().RequiresOperationId().ReplayCreatedAsOk();
        limits.MapPut("/{id:guid}", async (Guid id, UpdateLimitSet req, LimitSetService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct)))
            .Requires(Areas.Checklists, Actions.Administer).OnAllSites();
        limits.MapPost("/{id:guid}/retire", async (Guid id, RetireLimitSet req, LimitSetService svc, CancellationToken ct) => Results.Ok(await svc.RetireAsync(id, req, ct)))
            .Requires(Areas.Checklists, Actions.Administer).OnAllSites();

        // ---------------------------------------------------------------- readings by instrument (T6)
        api.MapGet("/instruments/{assetId:guid}/readings", async (Guid assetId, DateOnly? from, DateOnly? to, int? page, InstrumentReadingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReadingsAsync(assetId, from, to, page, ct))).Requires(Areas.Assets, Actions.View);

        // ---------------------------------------------------------------- part checks (T7)
        var checks = api.MapGroup("/inventory/part-checks");
        checks.MapGet("", async (PartCheckService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(ct) }))
            .Requires(Areas.Inventory, Actions.Administer);
        checks.MapGet("/{id:guid}", async (Guid id, PartCheckService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.Administer);
        checks.MapPost("", async (SavePartCheck req, PartCheckService svc, CancellationToken ct) =>
        {
            var c = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/inventory/part-checks/{c.Id}", c);
        }).Requires(Areas.Inventory, Actions.Administer).OnAllSites().RequiresOperationId().ReplayCreatedAsOk();
        checks.MapPut("/{id:guid}", async (Guid id, SavePartCheck req, PartCheckService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct)))
            .Requires(Areas.Inventory, Actions.Administer).OnAllSites();
        checks.MapPost("/{id:guid}/retire", async (Guid id, RetirePartCheck req, PartCheckService svc, CancellationToken ct) => Results.Ok(await svc.RetireAsync(id, req, ct)))
            .Requires(Areas.Inventory, Actions.Administer).OnAllSites();

        // ---------------------------------------------------------------- timed entries (T8; K716: the service checks the parent per kind)
        var records = api.MapGroup("/records/{kind}/{id:guid}");
        records.MapGet("/timed-entries", async (string kind, Guid id, TimedEntryService svc, CancellationToken ct) => Results.Ok(await svc.EntriesAsync(kind, id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        records.MapPost("/timed-plans", async (string kind, Guid id, StartTimedPlan req, TimedEntryService svc, CancellationToken ct) =>
        {
            var p = await svc.StartAsync(kind, id, req, ct);
            return Results.Created($"/api/v1/records/{kind}/{id}/timed-entries", p);
        }).Requires(Areas.WorkOrders, Actions.View).RequiresOperationId().ReplayCreatedAsOk();
        records.MapPost("/timed-plans/{planId:guid}/entries", async (string kind, Guid id, Guid planId, RecordTimedEntryRequest req, TimedEntryService svc, CancellationToken ct) =>
        {
            var e = await svc.RecordAsync(kind, id, planId, req, ct);
            return Results.Created($"/api/v1/records/{kind}/{id}/timed-entries", e);
        }).Requires(Areas.WorkOrders, Actions.View).RequiresOperationId().ReplayCreatedAsOk();
        records.MapPost("/timed-plans/{planId:guid}/entries/addendum", async (string kind, Guid id, Guid planId, AddTimedAddendum req, TimedEntryService svc, CancellationToken ct) =>
        {
            var e = await svc.AddendumAsync(kind, id, planId, req, ct);
            return Results.Created($"/api/v1/records/{kind}/{id}/timed-entries", e);
        }).Requires(Areas.WorkOrders, Actions.View).RequiresOperationId().ReplayCreatedAsOk();
        records.MapPost("/timed-plans/{planId:guid}/end", async (string kind, Guid id, Guid planId, EndTimedPlan req, TimedEntryService svc, CancellationToken ct) =>
            Results.Ok(await svc.EndAsync(kind, id, planId, req, ct))).Requires(Areas.WorkOrders, Actions.View);
    }
}
