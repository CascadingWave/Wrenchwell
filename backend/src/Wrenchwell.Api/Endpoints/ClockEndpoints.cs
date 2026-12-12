using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 4 R1a: clock templates (PEN-01, PMS-21; Functional Spec Clocks v1 sections 4, 6.1 and 7.1). Organization-wide configuration:
/// reads need clocks.view; every change (and the "Try it" calculator, which saves nothing) needs clocks.administer on all sites. A
/// published version is never edited: the PUT route exists only to answer 409 clk_invalid_transition (state table 6.1). No DELETE route.
/// </summary>
public static class ClockEndpoints
{
    public static void MapClocks(this RouteGroupBuilder api)
    {
        api.MapGet("/clocks/templates", async (bool? includeRetired, IClockTemplateService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(includeRetired ?? false, ct) })).Requires(Areas.Clocks, Actions.View);
        api.MapPost("/clocks/templates", async (CreateClockTemplate req, IClockTemplateService svc, CancellationToken ct) =>
        {
            var t = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/clocks/templates/{t.Id}", t);
        }).Requires(Areas.Clocks, Actions.Administer).OnAllSites();
        api.MapPost("/clocks/templates/try", async (TryClockRequest req, IClockTemplateService svc, CancellationToken ct) => Results.Ok(await svc.TryAsync(req, ct)))
            .Requires(Areas.Clocks, Actions.Administer).OnAllSites();
        api.MapGet("/clocks/templates/{id:guid}", async (Guid id, IClockTemplateService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Clocks, Actions.View);
        api.MapPost("/clocks/templates/{id:guid}/versions", async (Guid id, PublishClockVersion req, IClockTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.PublishVersionAsync(id, req, ct))).Requires(Areas.Clocks, Actions.Administer).OnAllSites();
        api.MapPut("/clocks/templates/{id:guid}/versions/{version:int}", async (Guid id, int version, IClockTemplateService svc, CancellationToken ct) =>
        {
            await svc.GetAsync(id, ct); // 404 for a template outside the organization
            throw new CodedException(409, ClockCodes.InvalidTransition, "A published version cannot be edited. Publish a new version instead.");
#pragma warning disable CS0162
            return Results.NoContent();
#pragma warning restore CS0162
        }).Requires(Areas.Clocks, Actions.Administer).OnAllSites();
        api.MapPost("/clocks/templates/{id:guid}/retire", async (Guid id, RetireClockTemplate req, IClockTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireAsync(id, req, ct))).Requires(Areas.Clocks, Actions.Administer).OnAllSites();
        // Run 14 R3 (REF-35, F1341, F1354; spec R3 section 5): the open clocks a version could move, due before and after (read only; nothing moves)
        api.MapGet("/clocks/templates/{code}/impact", async (string code, int? toVersion, Wrenchwell.Modules.Work.ClockTemplateImpactService svc, CancellationToken ct) =>
            Results.Ok(await svc.ImpactAsync(code, toVersion, ct))).Requires(Areas.Clocks, Actions.View);

        // Run 9 R1b (PEN-02 to PEN-05, PEN-07): clock instances of any subject (the clock's site decides visibility: 404 outside it, the body of an
        // unknown id), pause and resume of a clock without a work order (clocks.administer at its site), version changes decided by another person
        api.MapGet("/clocks/instances", async (Guid? sourceRunId, string? state, string? subjectKind, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListInstancesAsync(sourceRunId, state, subjectKind, ct) })).Requires(Areas.Clocks, Actions.View);
        api.MapGet("/clocks/instances/{clockId:guid}", async (Guid clockId, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(await svc.GetInstanceAsync(clockId, ct))).Requires(Areas.Clocks, Actions.View)
            .OrRequires(Areas.Assets, Actions.View); // Run 14 R4 (REF-39-AC5): a signed-in reader without clocks.view gets the service's unknown-id 404, never a route oracle
        api.MapPost("/clocks/instances/{clockId:guid}/pause", async (Guid clockId, PauseClockRequest req, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(await svc.PauseAsync(null, clockId, req, ct))).Requires(Areas.Clocks, Actions.Administer).RequiresOperationId();
        api.MapPost("/clocks/instances/{clockId:guid}/resume", async (Guid clockId, PauseClockRequest req, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(await svc.ResumeAsync(null, clockId, req, ct))).Requires(Areas.Clocks, Actions.Administer).RequiresOperationId();
        // Run 14 R4 (REF-36, REF-40; spec 4.3, 5): a person's start correction and variant change of a review-task clock (clocks.administer and the
        // decision verb of the clock's governance at its site; person only, 403 regulated_action_person_only; 404 outside the caller's sites)
        api.MapPost("/clocks/instances/{clockId:guid}/corrections", async (Guid clockId, Wrenchwell.Modules.Work.CorrectClockInstanceStart req,
                Wrenchwell.Modules.Work.ClockCorrectionService svc, CancellationToken ct) =>
            Results.Ok(await svc.CorrectFromRouteAsync(clockId, req, ct))).Requires(Areas.Clocks, Actions.Administer)
            .OrRequires(Areas.Refrigerant, Actions.DecideStart) // Run 14 R7 (REF-73-AC3, F1465): the governance start_verb holder; the service decides the verb at the clock's site
            .RequiresOperationId();
        api.MapPost("/clocks/instances/{clockId:guid}/variant", async (Guid clockId, ChangeClockVariant req, Wrenchwell.Modules.Work.ClockVariantService svc, CancellationToken ct) =>
            Results.Ok(await svc.ChangeFromRouteAsync(clockId, req, ct))).Requires(Areas.Clocks, Actions.Administer).RequiresOperationId();
        api.MapPost("/clocks/instances/{clockId:guid}/version-changes", async (Guid clockId, ProposeClockVersionChange req, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(await svc.ProposeVersionChangeAsync(clockId, req, ct))).Requires(Areas.Clocks, Actions.Administer);
        api.MapGet("/clocks/version-changes", async (string? state, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListVersionChangesAsync(state, ct) })).Requires(Areas.Clocks, Actions.View);
        api.MapPost("/clocks/version-changes/{id:guid}/approve", async (Guid id, DecideClockVersionChange req, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveVersionChangeAsync(id, req, ct))).Requires(Areas.Clocks, Actions.Administer)
            .OrRequires(Areas.Refrigerant, Actions.ApproveMigration); // Run 14 R7 (REF-73, F1465): the governance migration_verb holder; the service decides at the clock's site
        api.MapPost("/clocks/version-changes/{id:guid}/reject", async (Guid id, DecideClockVersionChange req, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(await svc.RejectVersionChangeAsync(id, req, ct))).Requires(Areas.Clocks, Actions.Administer)
            .OrRequires(Areas.Refrigerant, Actions.ApproveMigration); // Run 14 R7 (REF-73, F1465): the governance migration_verb holder; the service decides at the clock's site
    }
}

/// <summary>
/// Run 4 R1b: deadline clocks on a work order (PMS-21; Clocks spec 6.2, 6.3; scr-clk-wo-panel). Existing work_orders verbs (CK-C3):
/// view, edit (start, request extension, withdraw own request), approve (decide; never the requester), correct, close. The service
/// applies the order's site (404 out of scope). No DELETE route: a clock is closed or satisfied, never deleted.
/// </summary>
public static class WorkOrderClockEndpoints
{
    public static void MapWorkOrderClocks(this RouteGroupBuilder api)
    {
        api.MapGet("/work-orders/{id:guid}/clocks", async (Guid id, Wrenchwell.Modules.Work.WorkOrderClocks svc, CancellationToken ct) => Results.Ok(await svc.PanelAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        api.MapPost("/work-orders/{id:guid}/clocks", async (Guid id, StartDeadlineClock req, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
        {
            var (view, created) = await svc.StartAsync(id, req, ct);
            return created ? Results.Created($"/api/v1/work-orders/{id}/clocks", view) : Results.Ok(view);
        }).Requires(Areas.WorkOrders, Actions.Edit);
        api.MapPost("/work-orders/{id:guid}/clocks/{clockId:guid}/extensions", async (Guid id, Guid clockId, RequestClockExtension req, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(await svc.RequestExtensionAsync(id, clockId, req, ct))).Requires(Areas.WorkOrders, Actions.Edit);
        api.MapPost("/work-orders/{id:guid}/clocks/{clockId:guid}/extensions/{extId:guid}/decide",
            async (Guid id, Guid clockId, Guid extId, DecideClockExtension req, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
                Results.Ok(await svc.DecideExtensionAsync(id, clockId, extId, req, ct))).Requires(Areas.WorkOrders, Actions.Approve);
        api.MapPost("/work-orders/{id:guid}/clocks/{clockId:guid}/extensions/{extId:guid}/withdraw",
            async (Guid id, Guid clockId, Guid extId, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
                Results.Ok(await svc.WithdrawExtensionAsync(id, clockId, extId, ct))).Requires(Areas.WorkOrders, Actions.Edit);
        api.MapPost("/work-orders/{id:guid}/clocks/{clockId:guid}/corrections", async (Guid id, Guid clockId, CorrectClockStart req, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(await svc.CorrectAsync(id, clockId, req, ct))).Requires(Areas.WorkOrders, Actions.Correct);
        api.MapPost("/work-orders/{id:guid}/clocks/{clockId:guid}/close", async (Guid id, Guid clockId, CloseDeadlineClock req, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(await svc.CloseAsync(id, clockId, req, ct))).Requires(Areas.WorkOrders, Actions.Close);
        // Run 9 R1b (PEN-04): pause and resume by pack rule (work_orders.approve at the order's site; X-Client-Operation-Id makes a retry one pause)
        api.MapPost("/work-orders/{id:guid}/clocks/{clockId:guid}/pause", async (Guid id, Guid clockId, PauseClockRequest req, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(await svc.PauseAsync(id, clockId, req, ct))).Requires(Areas.WorkOrders, Actions.Approve).RequiresOperationId();
        api.MapPost("/work-orders/{id:guid}/clocks/{clockId:guid}/resume", async (Guid id, Guid clockId, PauseClockRequest req, Wrenchwell.Modules.Work.DeadlineClocks svc, CancellationToken ct) =>
            Results.Ok(await svc.ResumeAsync(id, clockId, req, ct))).Requires(Areas.WorkOrders, Actions.Approve).RequiresOperationId();
    }
}
