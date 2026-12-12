using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 3 R4a: checklist templates and versions, permit and work order templates, the steps of a work order, failed-step
/// follow-up and inspection records (WOM-13, WOM-14, WOM-48, WOM-01 template path; Functional Spec Checklists v1 sections 4
/// to 9 and 12; contract F54-F60). No DELETE route under /checklists (templates are withdrawn or retired, drafts abandoned);
/// no PUT, PATCH or DELETE on inspection records (a record changes only by supersede or addendum). The markers name the base
/// permission; site scope (404), the step "who may do it", the author rule of abandon and the refusal codes are in the services.
/// </summary>
public static class ChecklistEndpoints
{
    public static void MapChecklists(this RouteGroupBuilder api)
    {
        // ---------------------------------------------------------------- checklist templates (C1-C3)
        api.MapGet("/checklists/templates", async (string? kind, string? status, string? q, int? page, int? pageSize, ChecklistTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(kind, status, q, page, pageSize, ct))).Requires(Areas.Checklists, Actions.View);
        api.MapPost("/checklists/templates", async (CreateChecklistTemplate req, ChecklistTemplateService svc, CancellationToken ct) =>
        {
            var t = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/checklists/templates/{t.Id}", t);
        }).Requires(Areas.Checklists, Actions.Create).OnAllSites(); // CSE-6 (F148)
        api.MapGet("/checklists/templates/{id:guid}", async (Guid id, ChecklistTemplateService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Checklists, Actions.View);
        api.MapPut("/checklists/templates/{id:guid}", async (Guid id, EditChecklistTemplate req, ChecklistTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateAsync(id, req, ct))).Requires(Areas.Checklists, Actions.Edit).OnAllSites(); // CSE-6 (F148)
        api.MapPost("/checklists/templates/{id:guid}/withdraw", async (Guid id, ChecklistVersionAction req, ChecklistTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.WithdrawAsync(id, req, ct))).Requires(Areas.Checklists, Actions.Administer).OnAllSites(); // CSE-6 (F148)

        api.MapGet("/checklists/templates/{id:guid}/versions/{versionId:guid}", async (Guid id, Guid versionId, ChecklistTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetVersionAsync(id, versionId, ct))).Requires(Areas.Checklists, Actions.View);
        api.MapPut("/checklists/templates/{id:guid}/versions/{versionId:guid}", async (Guid id, Guid versionId, SaveChecklistVersion req, ChecklistTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.SaveVersionAsync(id, versionId, req, ct))).Requires(Areas.Checklists, Actions.Edit).OnAllSites(); // CSE-6 (F148)
        api.MapPost("/checklists/templates/{id:guid}/versions/{versionId:guid}/draft", async (Guid id, Guid versionId, ChecklistVersionAction? req, ChecklistTemplateService svc, CancellationToken ct) =>
        {
            var v = await svc.NewDraftAsync(id, versionId, req ?? new ChecklistVersionAction(null, null, null), ct);
            return Results.Created($"/api/v1/checklists/templates/{id}/versions/{v.Id}", v);
        }).Requires(Areas.Checklists, Actions.Create).OnAllSites(); // CSE-6 (F148)
        api.MapPost("/checklists/templates/{id:guid}/versions/{versionId:guid}/publish", async (Guid id, Guid versionId, ChecklistVersionAction req, ChecklistTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.PublishAsync(id, versionId, req, ct))).Requires(Areas.Checklists, Actions.Approve).OnAllSites(); // CSE-6 (F148)
        api.MapPost("/checklists/templates/{id:guid}/versions/{versionId:guid}/abandon", async (Guid id, Guid versionId, ChecklistVersionAction req, ChecklistTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.AbandonAsync(id, versionId, req, ct))).Requires(Areas.Checklists, Actions.Create).OnAllSites(); // CSE-6 (F148)

        // ---------------------------------------------------------------- permit templates (definitions; checklists.administer)
        api.MapGet("/checklists/permit-templates", async (bool? active, WorkOrderTemplateService svc, CancellationToken ct) => Results.Ok(new { items = await svc.PermitsAsync(active, ct) }))
            .Requires(Areas.Checklists, Actions.View);
        api.MapPost("/checklists/permit-templates", async (SavePermitTemplate req, WorkOrderTemplateService svc, CancellationToken ct) =>
        {
            var p = await svc.CreatePermitAsync(req, ct);
            return Results.Created($"/api/v1/checklists/permit-templates/{p.Id}", p);
        }).Requires(Areas.Checklists, Actions.Administer).OnAllSites(); // CSE-6 (F148)
        api.MapGet("/checklists/permit-templates/{id:guid}", async (Guid id, WorkOrderTemplateService svc, CancellationToken ct) => Results.Ok(await svc.PermitAsync(id, ct)))
            .Requires(Areas.Checklists, Actions.View);
        api.MapPut("/checklists/permit-templates/{id:guid}", async (Guid id, SavePermitTemplate req, WorkOrderTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdatePermitAsync(id, req, ct))).Requires(Areas.Checklists, Actions.Administer).OnAllSites(); // CSE-6 (F148)
        api.MapPost("/checklists/permit-templates/{id:guid}/retire", async (Guid id, RetireTemplateRequest req, WorkOrderTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetirePermitAsync(id, req, ct))).Requires(Areas.Checklists, Actions.Administer).OnAllSites(); // CSE-6 (F148)

        // ---------------------------------------------------------------- work order templates (F60; checklists.edit)
        api.MapGet("/checklists/work-order-templates", async (string? status, WorkOrderTemplateService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(status, ct) }))
            .Requires(Areas.Checklists, Actions.View);
        api.MapPost("/checklists/work-order-templates", async (SaveWorkOrderTemplate req, WorkOrderTemplateService svc, CancellationToken ct) =>
        {
            var t = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/checklists/work-order-templates/{t.Id}", t);
        }).Requires(Areas.Checklists, Actions.Edit).OnAllSites(); // CSE-6 (F148)
        api.MapGet("/checklists/work-order-templates/{id:guid}", async (Guid id, WorkOrderTemplateService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Checklists, Actions.View);
        api.MapPut("/checklists/work-order-templates/{id:guid}", async (Guid id, SaveWorkOrderTemplate req, WorkOrderTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateAsync(id, req, ct))).Requires(Areas.Checklists, Actions.Edit).OnAllSites(); // CSE-6 (F148)
        api.MapPost("/checklists/work-order-templates/{id:guid}/retire", async (Guid id, RetireTemplateRequest req, WorkOrderTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireAsync(id, req, ct))).Requires(Areas.Checklists, Actions.Edit).OnAllSites(); // CSE-6 (F148)

        // ---------------------------------------------------------------- steps of a work order (C5-C9)
        api.MapGet("/work-orders/{id:guid}/steps", async (Guid id, WorkOrderStepService svc, CancellationToken ct) => Results.Ok(await svc.StepsAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        api.MapPut("/work-orders/{id:guid}/steps/{stepId:guid}", async (Guid id, Guid stepId, RecordStepRequest req, WorkOrderStepService svc, CancellationToken ct) =>
            Results.Ok(await svc.RecordAsync(id, stepId, req, ct))).Requires(Areas.WorkOrders, Actions.Execute);
        api.MapPost("/work-orders/{id:guid}/steps/{stepId:guid}/photos", async (Guid id, Guid stepId, HttpContext http, WorkOrderStepService svc, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType) throw new ValidationException("file", "Send the photo as a form upload with a file.");
            var form = await http.Request.ReadFormAsync(ct);
            var f = form.Files.GetFile("file") ?? throw new ValidationException("file", "Choose a photo.");
            await using var stream = f.OpenReadStream();
            var photo = await svc.AddPhotoAsync(id, stepId, new FileUpload(f.FileName, f.ContentType, stream), ct);
            return Results.Created($"/api/v1/work-orders/{id}/steps/{stepId}/photos/{photo.Id}", photo);
        }).Requires(Areas.WorkOrders, Actions.Execute);
        api.MapPost("/work-orders/{id:guid}/steps/nothing-found", async (Guid id, NothingFoundRequest? req, WorkOrderStepService svc, CancellationToken ct) =>
            Results.Ok(await svc.NothingFoundAsync(id, req ?? new NothingFoundRequest(null, null, null), ct))).Requires(Areas.WorkOrders, Actions.Execute);
        api.MapPost("/work-orders/{id:guid}/steps/{stepId:guid}/follow-up", async (Guid id, Guid stepId, FollowUpRequest? req, WorkOrderStepService svc, CancellationToken ct) =>
        {
            var (view, created) = await svc.FollowUpAsync(id, stepId, req ?? new FollowUpRequest(null, null), ct);
            return created ? Results.Created($"/api/v1/work-orders/{view.Id}", view) : Results.Ok(view);
        }).Requires(Areas.WorkOrders, Actions.Create);

        // ---------------------------------------------------------------- inspection records (C11; read only)
        api.MapGet("/work-orders/{id:guid}/inspection-records", async (Guid id, WorkOrderService svc, CancellationToken ct) => Results.Ok(await svc.InspectionRecordsAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        api.MapGet("/work-orders/{id:guid}/inspection-records/{recordId:guid}", async (Guid id, Guid recordId, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.InspectionRecordAsync(id, recordId, ct))).Requires(Areas.WorkOrders, Actions.View);
    }
}
