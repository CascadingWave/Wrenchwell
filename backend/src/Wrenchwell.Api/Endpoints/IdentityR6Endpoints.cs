using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 14 R6 (REF-59, REF-60; Functional Spec Refrigerant R6 section 6): suspend and reinstate a qualification (qualifications.administer, a
/// person only, operation id: a replay answers the first body), its status history and the certification as at a day (qualifications.view; the
/// service decides the person's site scope: the unknown 404 outside it). No new permission verb (F1410/F1418/F1426/F1451). No DELETE route.
/// </summary>
public static class IdentityR6Endpoints
{
    public static void MapIdentityR6(this RouteGroupBuilder api)
    {
        api.MapPost("/qualifications/{id:guid}/suspend", async (Guid id, QualificationStatusChange req, QualificationService svc, CancellationToken ct) =>
                Results.Ok(await svc.SuspendAsync(id, req, ct)))
            .Requires(Areas.Qualifications, Actions.Administer).RequiresOperationId();
        api.MapPost("/qualifications/{id:guid}/reinstate", async (Guid id, QualificationStatusChange req, QualificationService svc, CancellationToken ct) =>
                Results.Ok(await svc.ReinstateAsync(id, req, ct)))
            .Requires(Areas.Qualifications, Actions.Administer).RequiresOperationId();
        api.MapGet("/qualifications/{id:guid}/status-history", async (Guid id, QualificationService svc, CancellationToken ct) =>
                Results.Ok(new { items = await svc.StatusHistoryAsync(id, ct) }))
            .Requires(Areas.Qualifications, Actions.View);
        api.MapGet("/users/{id:guid}/certification-as-at", async (Guid id, DateOnly? on, Guid? siteId, QualificationService svc, CancellationToken ct) =>
                Results.Content(await svc.CertificationAsAtAsync(id, on, siteId, ct), "application/json"))
            .Requires(Areas.Qualifications, Actions.View);
    }
}
