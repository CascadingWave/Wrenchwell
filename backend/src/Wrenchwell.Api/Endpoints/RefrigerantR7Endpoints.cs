using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Refrigerant;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 14 R7 (REF-69, REF-71; spec R7 5.1, 5.2): the imported history routes and the quick-add context. The decisions are person-only (the
/// service refuses a non-person with 403 regulated_action_person_only, audited) and need refrigerant.accept_history at the row's site (the
/// route itself asks only refrigerant.view so the person-only refusal is the answer a machine gets); an id of another organization, outside
/// the caller's sites or where the pack is off answers the unknown-id 404. Every write keeps RequiresOperationId (a replay answers the first body).
/// </summary>
public static class RefrigerantR7Endpoints
{
    public static void MapRefrigerantR7(this RouteGroupBuilder r)
    {
        r.MapGet("/imported-history", async (Guid? batchId, Guid? applianceId, string? state, ImportedHistoryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(batchId, applianceId, state, ct))).Requires(Areas.Refrigerant, Actions.View); // {items, truncated}
        r.MapPost("/imported-history/{id:guid}/accept", async (Guid id, DecideImportedRow body, ImportedHistoryService svc, CancellationToken ct) =>
            Results.Ok(await svc.AcceptAsync(id, body, ct))).Requires(Areas.Refrigerant, Actions.View).RequiresOperationId().ReplayCreatedAsOk();
        r.MapPost("/imported-history/{id:guid}/reject", async (Guid id, DecideImportedRow body, ImportedHistoryService svc, CancellationToken ct) =>
            Results.Ok(await svc.RejectAsync(id, body, ct))).Requires(Areas.Refrigerant, Actions.View).RequiresOperationId().ReplayCreatedAsOk();
        r.MapGet("/appliances/{id:guid}/quick-add", async (Guid id, QuickAddReads svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Refrigerant, Actions.Create);
    }
}
