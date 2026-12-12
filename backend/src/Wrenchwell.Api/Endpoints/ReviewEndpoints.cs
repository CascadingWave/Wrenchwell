using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 9 R1b: review tasks with a due clock (PEN-10, K509). Area reviews, existing verbs only: view (queue and reads), create (a task), approve
/// (claim, complete, ask for an extension), administer (templates and their retirement, cancel, extension decisions by another person). The
/// queue is filtered by role and site in the service (404 outside it). No DELETE route: tasks are cancelled, templates retired.
/// </summary>
public static class ReviewEndpoints
{
    public static void MapReviews(this RouteGroupBuilder api)
    {
        api.MapGet("/reviews/templates", async (ReviewTaskService svc, CancellationToken ct) => Results.Ok(new { items = await svc.TemplatesAsync(ct) }))
            .Requires(Areas.Reviews, Actions.View);
        api.MapPost("/reviews/templates", async (SaveReviewTemplate req, ReviewTaskService svc, CancellationToken ct) =>
        {
            var t = await svc.CreateTemplateAsync(req, ct);
            return Results.Created($"/api/v1/reviews/templates/{t.Id}", t);
        }).Requires(Areas.Reviews, Actions.Administer).OnAllSites();
        api.MapPost("/reviews/templates/{id:guid}/retire", async (Guid id, RetireReviewTemplate req, ReviewTaskService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireTemplateAsync(id, req, ct))).Requires(Areas.Reviews, Actions.Administer).OnAllSites();

        api.MapPost("/reviews/tasks", async (CreateReviewTask req, ReviewTaskService svc, CancellationToken ct) =>
        {
            var t = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/reviews/tasks/{t.Id}", t);
        }).Requires(Areas.Reviews, Actions.Create).ReplayCreatedAsOk() // Run 12 R6 (SAF-62 AC5): a replay of the operation answers 200 with the same task
            .WithDescription("Creates a review task on a record or a batch. The template is named by templateId or templateCode; a template whose pack item lists "
                             + "trigger codes needs triggerCode and a reason (10 to 500 characters). An unknown, hidden or other-organization subject answers 422.");
        api.MapGet("/reviews/tasks", async (string? state, ReviewTaskService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(state, ct) }))
            .Requires(Areas.Reviews, Actions.View);
        api.MapGet("/reviews/tasks/{id:guid}", async (Guid id, ReviewTaskService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Reviews, Actions.View);
        api.MapPost("/reviews/tasks/{id:guid}/claim", async (Guid id, ReviewTaskService svc, CancellationToken ct) => Results.Ok(await svc.ClaimAsync(id, ct)))
            .Requires(Areas.Reviews, Actions.Approve);
        api.MapPost("/reviews/tasks/{id:guid}/complete", async (Guid id, CompleteReviewTask req, ReviewTaskService svc, CancellationToken ct) =>
            Results.Ok(await svc.CompleteAsync(id, req, ct))).Requires(Areas.Reviews, Actions.Approve);
        api.MapPost("/reviews/tasks/{id:guid}/cancel", async (Guid id, CancelReviewTask req, ReviewTaskService svc, CancellationToken ct) =>
            Results.Ok(await svc.CancelAsync(id, req, ct))).Requires(Areas.Reviews, Actions.Administer);
        api.MapPost("/reviews/tasks/{id:guid}/extensions", async (Guid id, RequestReviewExtension req, ReviewTaskService svc, CancellationToken ct) =>
            Results.Ok(await svc.RequestExtensionAsync(id, req, ct))).Requires(Areas.Reviews, Actions.Approve);
        api.MapPost("/reviews/tasks/{id:guid}/extensions/{extensionId:guid}/decide",
            async (Guid id, Guid extensionId, DecideReviewExtension req, ReviewTaskService svc, CancellationToken ct) =>
                Results.Ok(await svc.DecideExtensionAsync(id, extensionId, req, ct))).Requires(Areas.Reviews, Actions.Administer);
    }
}
