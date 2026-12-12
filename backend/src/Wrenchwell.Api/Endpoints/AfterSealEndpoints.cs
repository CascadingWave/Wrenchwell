using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 3 R6b, after the seal (WOM-30, WOM-31, WOM-32, WOM-49, WOM-23 AC3, PEN-13 AC2, WOM-18 AC2; Functional Spec Closeout v1 sections
/// 6.3, 9.2, 10.2; contract F105-F112, F115-F117): addenda and their files, correction requests, reopen, follow-ups, the retention banner
/// and labour rates. The markers name the base permission; site scope (404), the Closed status, the assignee rule of a correction request
/// and the refusal codes are in the services. Writes are idempotent through X-Client-Operation-Id. No DELETE route anywhere (WOM-49 AC1)
/// and no PUT or PATCH on a labour rate (append-only versions).
/// </summary>
public static class AfterSealEndpoints
{
    public static void MapAfterSeal(this RouteGroupBuilder api)
    {
        var wo = api.MapGroup("/work-orders");

        // ---------------------------------------------------------------- addenda (SL2, F105, F106)
        wo.MapGet("/{id:guid}/addenda", async (Guid id, AddendumService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(id, ct) }))
            .Requires(Areas.WorkOrders, Actions.View);
        wo.MapPost("/{id:guid}/addenda", async (Guid id, AddAddendumRequest req, AddendumService svc, CancellationToken ct) =>
        {
            var a = await svc.AddAsync(id, req, ct);
            return Results.Created($"/api/v1/work-orders/{id}/addenda/{a.Id}", a);
        }).Requires(Areas.WorkOrders, Actions.Correct);
        wo.MapPost("/{id:guid}/addenda/{addendumId:guid}/attachments", async (Guid id, Guid addendumId, HttpContext http, WorkOrderFileService svc, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType) throw new ValidationException("file", "Send the file as a form upload.");
            var form = await http.Request.ReadFormAsync(ct);
            var f = form.Files.GetFile("file") ?? throw new ValidationException("file", "Choose a file.");
            await using var stream = f.OpenReadStream();
            var a = await svc.AttachToAddendumAsync(id, addendumId, new FileUpload(f.FileName, f.ContentType, stream), form["label"].ToString(), ct);
            return Results.Created($"/api/v1/work-orders/{id}/attachments/{a.Id}", a);
        }).Requires(Areas.WorkOrders, Actions.Correct);

        // ---------------------------------------------------------------- correction requests (SL3, SL4, F107, F115)
        wo.MapGet("/{id:guid}/correction-requests", async (Guid id, CorrectionRequestService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(id, ct) })).Requires(Areas.WorkOrders, Actions.View);
        wo.MapPost("/{id:guid}/correction-requests", async (Guid id, RequestCorrectionRequest req, CorrectionRequestService svc, CancellationToken ct) =>
        {
            var r = await svc.RequestAsync(id, req, ct);
            return Results.Created($"/api/v1/work-orders/{id}/correction-requests/{r.Id}", r);
        }).Requires(Areas.WorkOrders, Actions.View); // SL3: any assignee or work_orders.execute holder (checked in the service, 403)
        wo.MapPost("/{id:guid}/correction-requests/{requestId:guid}/file", async (Guid id, Guid requestId, AddAddendumRequest req, CorrectionRequestService svc,
            CancellationToken ct) => Results.Ok(await svc.FileAsync(id, requestId, req, ct))).Requires(Areas.WorkOrders, Actions.Correct);
        wo.MapPost("/{id:guid}/correction-requests/{requestId:guid}/decline", async (Guid id, Guid requestId, DeclineCorrectionRequest req, CorrectionRequestService svc,
            CancellationToken ct) => Results.Ok(await svc.DeclineAsync(id, requestId, req, ct))).Requires(Areas.WorkOrders, Actions.Correct);

        // ---------------------------------------------------------------- reopen (WO15, SL5, F108)
        wo.MapPost("/{id:guid}/reopen", async (Guid id, ReopenRequest req, CloseoutService svc, CancellationToken ct) => Results.Ok(await svc.ReopenAsync(id, req, ct)))
            .Requires(Areas.WorkOrders, Actions.Reopen);

        // ---------------------------------------------------------------- follow-ups (spec 10.2, F109)
        wo.MapPost("/{id:guid}/follow-ups", async (Guid id, CreateFollowUpRequest req, FollowUpService svc, HttpContext http, CancellationToken ct) =>
        {
            var (view, replayed) = await svc.CreateAsync(id, req, ct);
            if (!replayed) return Results.Created($"/api/v1/work-orders/{view.Id}", view);
            http.Response.Headers[ClientOperationMiddleware.ReplayedHeader] = "true"; // the same client id answers the first follow-up
            return Results.Ok(view);
        }).Requires(Areas.WorkOrders, Actions.Create);
        wo.MapGet("/{id:guid}/follow-ups", async (Guid id, FollowUpService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(id, ct) }))
            .Requires(Areas.WorkOrders, Actions.View);

        // ---------------------------------------------------------------- retention banner (WOM-49, F110)
        wo.MapGet("/{id:guid}/retention", async (Guid id, RetentionBannerService svc, CancellationToken ct) => Results.Ok(await svc.BannerAsync(id, ct)))
            .Requires(Areas.Records, Actions.View);

        // ---------------------------------------------------------------- labour rates (WOM-18 AC2, F111)
        api.MapGet("/admin/labor-rates", async (LaborRateService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(ct) }))
            .Requires(Areas.WorkOrders, Actions.ViewCosts);
        api.MapPost("/admin/labor-rates", async (AddLaborRateRequest req, LaborRateService svc, CancellationToken ct) =>
        {
            var r = await svc.AddAsync(req, ct);
            return Results.Created($"/api/v1/admin/labor-rates/{r.Id}", r);
        }).Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
    }
}
