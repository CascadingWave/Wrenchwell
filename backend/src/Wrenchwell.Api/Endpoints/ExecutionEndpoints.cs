using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 3 R5a: execution data of a work order (WOM-12, 17, 19, 21, 22, 23, MOB-09, WOM-16 AC4, WOM-08 AC3; Functional Spec Work
/// Orders v1 sections 4.2, 6.4, 7.5, 11; contract F68-F75). No DELETE route anywhere: a time entry is corrected by a record, a part
/// line changes state, an asset line is marked removed by POST .../remove, a file stays. The markers name the base permission;
/// site scope (404), "who may do it" (the owner, execute or edit, correct, view_costs), the status rules (409 use_addendum on a
/// Closed order) and the refusal codes are in the services. Writes are idempotent by X-Client-Operation-Id (the pipeline).
/// </summary>
public static class ExecutionEndpoints
{
    public static void MapExecution(this RouteGroupBuilder api)
    {
        // ---------------------------------------------------------------- time entries (TE1-TE5; F68, F74)
        api.MapGet("/work-orders/{id:guid}/time", async (Guid id, TimeEntryService svc, CancellationToken ct) => Results.Ok(await svc.SheetAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        api.MapPost("/work-orders/{id:guid}/time/start", async (Guid id, StartTimerRequest? req, HttpContext http, TimeEntryService svc, CancellationToken ct) =>
        {
            var (e, replayed) = await svc.StartAsync(id, req, ct);
            if (!replayed) return Results.Created($"/api/v1/work-orders/{id}/time/{e.Id}", e);
            http.Response.Headers[ClientOperationMiddleware.ReplayedHeader] = "true"; // spec 2.5: same client id and payload answers the original
            return Results.Ok(e);
        }).Requires(Areas.WorkOrders, Actions.Execute);
        api.MapPost("/work-orders/{id:guid}/time/{entryId:guid}/stop", async (Guid id, Guid entryId, StopTimerRequest? req, TimeEntryService svc, CancellationToken ct) =>
            Results.Ok(await svc.StopAsync(id, entryId, req ?? new StopTimerRequest(null, null), ct))).Requires(Areas.WorkOrders, Actions.View);
        api.MapPost("/work-orders/{id:guid}/time", async (Guid id, AddTimeRequest req, HttpContext http, TimeEntryService svc, CancellationToken ct) =>
        {
            var (e, replayed) = await svc.AddAsync(id, req, ct);
            if (!replayed) return Results.Created($"/api/v1/work-orders/{id}/time/{e.Id}", e);
            http.Response.Headers[ClientOperationMiddleware.ReplayedHeader] = "true";
            return Results.Ok(e);
        }).Requires(Areas.WorkOrders, Actions.View);
        // R6b F107: one "Ask for a fix" entry point routed by status - a Closed order makes a work order correction request (SL3), an open one the R5a time correction
        api.MapPost("/work-orders/{id:guid}/time/{entryId:guid}/ask-fix", async (Guid id, Guid entryId, AskFixRequest req, TimeEntryService svc,
            CorrectionRequestService corrections, CancellationToken ct) =>
        {
            if (await corrections.AskFixOnClosedAsync(id, entryId, req, ct) is { } request)
            {
                return Results.Created($"/api/v1/work-orders/{id}/correction-requests/{request.Id}", request);
            }

            return Results.Ok(await svc.AskFixAsync(id, entryId, req, ct));
        }).Requires(Areas.WorkOrders, Actions.View);
        api.MapPost("/work-orders/{id:guid}/time/{entryId:guid}/correct", async (Guid id, Guid entryId, CorrectTimeRequest req, TimeEntryService svc, CancellationToken ct) =>
            Results.Ok(await svc.CorrectAsync(id, entryId, req, ct))).Requires(Areas.WorkOrders, Actions.View);

        // ---------------------------------------------------------------- downtime (F69, D14)
        api.MapGet("/work-orders/{id:guid}/downtime", async (Guid id, WorkOrderDowntimeService svc, CancellationToken ct) => Results.Ok(await svc.ViewAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        api.MapPost("/work-orders/{id:guid}/downtime", async (Guid id, RecordDowntimeRequest req, HttpContext http, WorkOrderDowntimeService svc, CancellationToken ct) =>
        {
            var (d, replayed) = await svc.RecordAsync(id, req, ct);
            if (!replayed) return Results.Created($"/api/v1/work-orders/{id}/downtime", d);
            http.Response.Headers[ClientOperationMiddleware.ReplayedHeader] = "true";
            return Results.Ok(d);
        }).Requires(Areas.WorkOrders, Actions.View);

        // ---------------------------------------------------------------- parts placeholder and other costs (F70, D15)
        api.MapGet("/work-orders/{id:guid}/part-lines", async (Guid id, PartLineService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        api.MapGet("/work-orders/{id:guid}/part-lines/suggest", async (Guid id, string? q, PartLineService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.SuggestAsync(id, q, ct) })).Requires(Areas.WorkOrders, Actions.View);
        api.MapPost("/work-orders/{id:guid}/part-lines", async (Guid id, AddPartLineRequest req, HttpContext http, PartLineService svc, CancellationToken ct) =>
        {
            var (l, replayed) = await svc.AddAsync(id, req, ct);
            if (!replayed) return Results.Created($"/api/v1/work-orders/{id}/part-lines/{l.Id}", l);
            http.Response.Headers[ClientOperationMiddleware.ReplayedHeader] = "true";
            return Results.Ok(l);
        }).Requires(Areas.WorkOrders, Actions.View);
        api.MapPut("/work-orders/{id:guid}/part-lines/{lineId:guid}", async (Guid id, Guid lineId, UpdatePartLineRequest req, PartLineService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateAsync(id, lineId, req, ct))).Requires(Areas.WorkOrders, Actions.View);

        // Run 5 R2 (WOM-21, INV-15): structured consumption of catalogue lines; the service checks work_orders.execute or .edit at the order site
        // (the existing rule of this panel) and the stock-changing routes require the client operation id (D29). Run 6 CO-R6-7 item 3 (A7): the
        // six action routes also declare that rule at the route (RequiresAny execute OR edit: 403 before the order is loaded); inventory.issue
        // stays reserved and is not honoured here
        api.MapGet("/work-orders/{id:guid}/part-lines/bom-suggestions", async (Guid id, PartLineService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.BomSuggestionsAsync(id, ct) })).Requires(Areas.WorkOrders, Actions.View);
        api.MapPost("/work-orders/{id:guid}/part-lines/{lineId:guid}/reserve", async (Guid id, Guid lineId, PartLineService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReserveAsync(id, lineId, ct))).Requires(Areas.WorkOrders, Actions.View).RequiresAny(Areas.WorkOrders, Actions.Execute, Actions.Edit).RequiresOperationId();
        api.MapPost("/work-orders/{id:guid}/part-lines/{lineId:guid}/unreserve", async (Guid id, Guid lineId, PartLineReasonRequest req, PartLineService svc, CancellationToken ct) =>
            Results.Ok(await svc.UnreserveAsync(id, lineId, req, ct))).Requires(Areas.WorkOrders, Actions.View).RequiresAny(Areas.WorkOrders, Actions.Execute, Actions.Edit).RequiresOperationId();
        api.MapPost("/work-orders/{id:guid}/part-lines/{lineId:guid}/issue", async (Guid id, Guid lineId, IssuePartLineRequest req, PartLineService svc, CancellationToken ct) =>
            Results.Ok(await svc.IssueAsync(id, lineId, req, ct))).Requires(Areas.WorkOrders, Actions.View).RequiresAny(Areas.WorkOrders, Actions.Execute, Actions.Edit).RequiresOperationId();
        api.MapPost("/work-orders/{id:guid}/part-lines/{lineId:guid}/return", async (Guid id, Guid lineId, ReturnPartLineRequest req, PartLineService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReturnAsync(id, lineId, req, ct))).Requires(Areas.WorkOrders, Actions.View).RequiresAny(Areas.WorkOrders, Actions.Execute, Actions.Edit).RequiresOperationId();
        api.MapPost("/work-orders/{id:guid}/part-lines/{lineId:guid}/substitute", async (Guid id, Guid lineId, SubstitutePartLineRequest req, PartLineService svc, CancellationToken ct) =>
            Results.Ok(await svc.SubstituteAsync(id, lineId, req, ct))).Requires(Areas.WorkOrders, Actions.View).RequiresAny(Areas.WorkOrders, Actions.Execute, Actions.Edit).RequiresOperationId();
        api.MapPost("/work-orders/{id:guid}/part-lines/{lineId:guid}/not-used", async (Guid id, Guid lineId, PartLineReasonRequest req, PartLineService svc, CancellationToken ct) =>
            Results.Ok(await svc.NotUsedAsync(id, lineId, req, ct))).Requires(Areas.WorkOrders, Actions.View).RequiresAny(Areas.WorkOrders, Actions.Execute, Actions.Edit).RequiresOperationId();
        api.MapGet("/work-orders/{id:guid}/other-costs", async (Guid id, OtherCostService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(id, ct) }))
            .Requires(Areas.WorkOrders, Actions.View);
        api.MapPost("/work-orders/{id:guid}/other-costs", async (Guid id, AddOtherCostRequest req, HttpContext http, OtherCostService svc, CancellationToken ct) =>
        {
            var (c, replayed) = await svc.AddAsync(id, req, ct);
            if (!replayed) return Results.Created($"/api/v1/work-orders/{id}/other-costs/{c.Id}", c);
            http.Response.Headers[ClientOperationMiddleware.ReplayedHeader] = "true";
            return Results.Ok(c);
        }).Requires(Areas.WorkOrders, Actions.View);

        // ---------------------------------------------------------------- files and photos (F71, D6)
        api.MapGet("/work-orders/{id:guid}/attachments", async (Guid id, WorkOrderFileService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(id, ct) }))
            .Requires(Areas.WorkOrders, Actions.View);
        api.MapPost("/work-orders/{id:guid}/attachments", async (Guid id, HttpContext http, WorkOrderFileService svc, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType) throw new ValidationException("file", "Send the file as a form upload.");
            var form = await http.Request.ReadFormAsync(ct);
            var f = form.Files.GetFile("file") ?? throw new ValidationException("file", "Choose a file.");
            // Run 8 MR8-10 (G10): optional client file id makes a retried upload idempotent (uq_file_object_client_id)
            Guid? clientFileId = null;
            if (form["clientFileId"].ToString() is { Length: > 0 } rawCid)
            {
                if (!Guid.TryParse(rawCid, out var cid)) throw new ValidationException("clientFileId", "The client file id must be a UUID.");
                clientFileId = cid;
            }

            await using var stream = f.OpenReadStream();
            var (a, replayed) = await svc.AttachAsync(id, new FileUpload(f.FileName, f.ContentType, stream), form["label"].ToString(), clientFileId, ct);
            if (!replayed) return Results.Created($"/api/v1/work-orders/{id}/attachments/{a.Id}", a);
            http.Response.Headers[ClientOperationMiddleware.ReplayedHeader] = "true";
            return Results.Ok(a);
        }).Requires(Areas.WorkOrders, Actions.View);
        api.MapGet("/work-orders/{id:guid}/attachments/{attachmentId:guid}/content", async (Guid id, Guid attachmentId, HttpContext http, WorkOrderFileService svc, CancellationToken ct) =>
        {
            var f = await svc.DownloadAsync(id, attachmentId, ct);
            // never rendered inline: attachment, no sniffing, and a sandbox if a browser opens it anyway
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(f.Content, f.ContentType, f.FileName);
        }).Requires(Areas.WorkOrders, Actions.View);

        // ---------------------------------------------------------------- per-asset outcomes and asset lines (F72; WOM-08 AC3)
        api.MapPut("/work-orders/{id:guid}/assets/{lineId:guid}/outcome", async (Guid id, Guid lineId, AssetOutcomeRequest req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.RecordOutcomeAsync(id, lineId, req, ct))).Requires(Areas.WorkOrders, Actions.View);
        api.MapPost("/work-orders/{id:guid}/assets", async (Guid id, AddAssetLineRequest req, WorkOrderService svc, CancellationToken ct) =>
        {
            var (view, created) = await svc.AddAssetLineAsync(id, req, ct);
            return created ? Results.Created($"/api/v1/work-orders/{id}", view) : Results.Ok(view);
        }).Requires(Areas.WorkOrders, Actions.Edit);
        api.MapPost("/work-orders/{id:guid}/assets/{lineId:guid}/remove", async (Guid id, Guid lineId, RemoveAssetLineRequest req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.RemoveAssetLineAsync(id, lineId, req, ct))).Requires(Areas.WorkOrders, Actions.Edit);

        // ---------------------------------------------------------------- asset history (F73)
        api.MapGet("/work-orders/{id:guid}/asset-history", async (Guid id, Guid? assetId, int? limit, string? before, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.AssetHistoryAsync(id, assetId, limit, before, ct))).Requires(Areas.WorkOrders, Actions.View);
    }
}
