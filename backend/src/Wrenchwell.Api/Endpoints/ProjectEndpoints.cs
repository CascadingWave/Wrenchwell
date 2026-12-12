using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 4 R8 projects (WOM-61, WOM-62, WOM-63; Functional Spec Projects v1 sections 6-8; forks K147-K155; contract J1 of the QA R8 tests): list and
/// view (projects.view), create (projects.create), edit (projects.edit), the transition route (projects.edit; hold, resume, close and cancel
/// check projects.administer in the service, 403), link and unlink of member orders (projects.edit), and the read-time roll-up and progress
/// (projects.view). Every route is site-scoped in the service: a project outside the caller's sites or organization answers 404, never 403.
/// No DELETE route: projects are closed or cancelled; membership is removed by unlinking (spec 3.3, R-J1).
/// </summary>
public static class ProjectEndpoints
{
    public static void MapProjects(this RouteGroupBuilder api)
    {
        api.MapGet("/projects", async (string? state, Guid? ownerUserId, Guid? siteId, string? q, ProjectService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(state, ownerUserId, siteId, q, ct))).Requires(Areas.Projects, Actions.View);
        api.MapPost("/projects", async (ProjectBody body, ProjectService svc, CancellationToken ct) =>
        {
            var (view, created) = await svc.CreateAsync(body, ct);
            return created ? Results.Created($"/api/v1/projects/{view.Id}", view) : Results.Ok(view);
        }).Requires(Areas.Projects, Actions.Create);
        api.MapGet("/projects/{id:guid}", async (Guid id, ProjectService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Projects, Actions.View);
        api.MapPut("/projects/{id:guid}", async (Guid id, ProjectBody body, ProjectService svc, CancellationToken ct) => Results.Ok(await svc.EditAsync(id, body, ct)))
            .Requires(Areas.Projects, Actions.Edit);
        api.MapPost("/projects/{id:guid}/transition", async (Guid id, ProjectTransitionRequest req, ProjectService svc, CancellationToken ct) =>
            Results.Ok(await svc.TransitionAsync(id, req, ct))).Requires(Areas.Projects, Actions.Edit);
        api.MapPost("/projects/{id:guid}/orders", async (Guid id, ProjectOrdersRequest req, ProjectService svc, CancellationToken ct) =>
            Results.Ok(await svc.LinkAsync(id, req, ct))).Requires(Areas.Projects, Actions.Edit);
        api.MapPost("/projects/{id:guid}/orders/remove", async (Guid id, ProjectOrdersRequest req, ProjectService svc, CancellationToken ct) =>
            Results.Ok(await svc.UnlinkAsync(id, req, ct))).Requires(Areas.Projects, Actions.Edit);
        api.MapGet("/projects/{id:guid}/rollup", async (Guid id, ProjectService svc, CancellationToken ct) => Results.Ok(await svc.RollupAsync(id, ct)))
            .Requires(Areas.Projects, Actions.View);
        api.MapGet("/projects/{id:guid}/progress", async (Guid id, ProjectService svc, CancellationToken ct) => Results.Ok(await svc.ProgressAsync(id, ct)))
            .Requires(Areas.Projects, Actions.View);
    }
}
