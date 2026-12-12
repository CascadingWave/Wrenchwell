using System.Globalization;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 9 R5 (PEN-34 to PEN-38, PEN-31-AC8/AC9; D15 to D17; forks K532 to K537; contract R5Support T2 to T9): permit template versions
/// (checklists), permits without a work order, their signer slots, cancel, links and the cached status (work_orders), the document read,
/// approval, links and the documents of a location (documents), document pins on work orders (work_orders), the controlled register
/// (documents), holds (assets; a location hold checks locations in the service) and the idle assets list. Every route names a permission; the
/// services decide site scope (another site's or organization's id answers the unknown-id 404). No DELETE route: links and pins end, register
/// rows retire, holds clear.
/// </summary>
public static class PermitsDocumentsHoldsR5Endpoints
{
    /// <summary>Run 12 R2c (SAF-53 AC4): a query id that is not a uuid is a malformed request (400 query_id_invalid), never a filter on nothing.</summary>
    private static Guid? QueryId(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? null
        : Guid.TryParse(value, out var id) ? id
        : throw new CodedException(400, "query_id_invalid", $"{name} is not an id.", new Dictionary<string, object?> { ["field"] = name });

    public static void MapPermitsDocumentsHoldsR5(this RouteGroupBuilder api)
    {
        // ---------------------------------------------------------------- permit template versions (T2; checklists.administer to change)
        api.MapPost("/checklists/permit-templates/{id:guid}/versions", async (Guid id, SavePermitTemplateVersion req, WorkOrderTemplateService svc, CancellationToken ct) =>
        {
            var v = await svc.DraftVersionAsync(id, req, ct);
            return Results.Created($"/api/v1/checklists/permit-template-versions/{v.Id}", v);
        }).Requires(Areas.Checklists, Actions.Administer).OnAllSites();
        var versions = api.MapGroup("/checklists/permit-template-versions");
        versions.MapGet("/{id:guid}", async (Guid id, WorkOrderTemplateService svc, CancellationToken ct) => Results.Ok(await svc.VersionAsync(id, ct)))
            .Requires(Areas.Checklists, Actions.View);
        versions.MapPut("/{id:guid}", async (Guid id, SavePermitTemplateVersion req, WorkOrderTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateVersionAsync(id, req, ct))).Requires(Areas.Checklists, Actions.Administer).OnAllSites();
        // Run 12 R2 (SAF-01 AC2): the optional body {effectiveFrom} (null: the publish day)
        versions.MapPost("/{id:guid}/publish", async (Guid id, PublishPermitTemplateVersion? req, WorkOrderTemplateService svc, CancellationToken ct) =>
                Results.Ok(await svc.PublishVersionAsync(id, req, ct)))
            .Requires(Areas.Checklists, Actions.Administer).OnAllSites();
        versions.MapPost("/{id:guid}/retire", async (Guid id, RetirePermitTemplateVersion req, WorkOrderTemplateService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireVersionAsync(id, req, ct))).Requires(Areas.Checklists, Actions.Administer).OnAllSites();

        // ---------------------------------------------------------------- permits (T3, T5; the service checks execute or edit at the permit's site)
        var permits = api.MapGroup("/permits");
        permits.MapPost("", async (CreateSubjectPermit req, PermitService svc, CancellationToken ct) =>
        {
            var p = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/permits/{p.Id}", p);
        }).Requires(Areas.WorkOrders, Actions.View);
        // Run 12 R2c (SAF-53): the board of open permits at the caller's sites ({items, nextCursor}); a site outside them answers the unknown-permit 404
        permits.MapGet("", async (string? siteId, string? status, string? templateId, string? subjectKind, string? cursor, PermitBoardService svc, CancellationToken ct) =>
            Results.Ok(await svc.BoardAsync(QueryId(siteId, "siteId"), status, QueryId(templateId, "templateId"), subjectKind, cursor, ct))).Requires(Areas.WorkOrders, Actions.View);
        // Run 12 R2c (SAF-49, S18, F544): the program review list (reports.view, the caller's sites; the same 404 rule as the board)
        permits.MapGet("/review-list", async (Guid? siteId, Guid? templateId, DateOnly? from, DateOnly? to, bool? needsReview, PermitBoardService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ReviewListAsync(siteId, templateId, from, to, needsReview, ct) })).Requires(Areas.Reports, Actions.View);
        permits.MapGet("/status", async (Guid? workOrderId, string? subjectKind, Guid? subjectId, PermitService svc, CancellationToken ct) =>
            Results.Ok(await svc.StatusAsync(workOrderId, subjectKind, subjectId, ct))).Requires(Areas.WorkOrders, Actions.View);
        permits.MapGet("/{id:guid}", async (Guid id, PermitService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        permits.MapPut("/{id:guid}", async (Guid id, UpdatePermitFields req, PermitService svc, CancellationToken ct) => Results.Ok(await svc.UpdateFieldsAsync(id, req, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        permits.MapPost("/{id:guid}/slots/{n:int}/sign", async (Guid id, int n, SignPermitSlot req, PermitService svc, CancellationToken ct) =>
            Results.Ok(await svc.SignSlotAsync(id, n, req, ct))).Requires(Areas.WorkOrders, Actions.Sign).RequiresOperationId()
            .WithMetadata(new Wrenchwell.Modules.Identity.Contracts.SigningRouteKindMetadata(Wrenchwell.Modules.Identity.Contracts.SigningRouteKind.RecordSlot)); // Run 16 R4 (FX16-16)
        // Run 12 R2 (S17 c f g): the cancel carries the at-cancel entries, a decision per open child and the override reason; a retry never cancels twice
        permits.MapPost("/{id:guid}/cancel", async (Guid id, CancelPermit req, PermitService svc, CancellationToken ct) => Results.Ok(await svc.CancelAsync(id, req, ct)))
            .Requires(Areas.WorkOrders, Actions.View).RequiresOperationId();
        // Run 12 R2 (S17c, SAF-47 AC3, SAF-50 AC2): a post-sign entry (append-only; the anchor written once); a replay of the operation id answers 200 with the first entry
        permits.MapPost("/{id:guid}/entries", async (Guid id, AddPermitEntry req, PermitService svc, CancellationToken ct) =>
                Results.Created($"/api/v1/permits/{id}", await svc.AddEntryAsync(id, req, ct)))
            .Requires(Areas.WorkOrders, Actions.View).RequiresOperationId().ReplayCreatedAsOk();
        // Run 12 R2 (spec 3.3, SAF-51): the open linked children, the at-cancel fields and the minimum-wait state before a cancel
        permits.MapGet("/{id:guid}/cancel-preview", async (Guid id, PermitService svc, CancellationToken ct) => Results.Ok(await svc.CancelPreviewAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        // Run 12 R2 (SAF-48 AC5): the print model (audited workorders.permit.printed per print) and the QR label of /permits/{id}
        permits.MapGet("/{id:guid}/print", async (Guid id, PermitService svc, CancellationToken ct) => Results.Ok(await svc.PrintAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        api.MapGet("/labels/permits/{id:guid}", async (Guid id, PermitService svc, CancellationToken ct) => Results.Text(await svc.LabelAsync(id, ct), "image/svg+xml"))
            .Requires(Areas.WorkOrders, Actions.View);
        permits.MapPost("/{id:guid}/links", async (Guid id, AddPermitLink req, PermitService svc, CancellationToken ct) =>
        {
            var l = await svc.LinkAsync(id, req, ct);
            return Results.Created($"/api/v1/permits/{id}", l);
        }).Requires(Areas.WorkOrders, Actions.View);
        permits.MapPost("/{id:guid}/links/{linkId:guid}/end", async (Guid id, Guid linkId, PermitService svc, CancellationToken ct) =>
            Results.Ok(await svc.EndLinkAsync(id, linkId, ct))).Requires(Areas.WorkOrders, Actions.View);

        // ---------------------------------------------------------------- documents (T6; the revisions POST stays documents.edit, K537)
        var docs = api.MapGroup("/documents");
        docs.MapGet("/{id:guid}", async (Guid id, DocumentService svc, CancellationToken ct) => Results.Ok(await svc.DetailAsync(id, ct)))
            .Requires(Areas.Documents, Actions.View);
        // Run 12 R1d (S6, F515): the optional body carries the signature meaning, the credential and the retraining waiver of a procedure revision
        docs.MapPost("/{id:guid}/revisions/{n:int}/approve", async (Guid id, int n, ApproveRevision? req, DocumentService svc, CancellationToken ct) =>
                Results.Ok(await svc.ApproveAsync(id, n, req, ct)))
            // PEN-35-AC3: the uploader's own approval is refused by name (document_approver_must_differ) before the permission is weighed
            .AddEndpointFilter(async (ctx, next) =>
            {
                var http = ctx.HttpContext;
                if (http.User.Identity?.IsAuthenticated == true && http.Request.RouteValues.TryGetValue("id", out var rid) && Guid.TryParse(rid?.ToString(), out var docId)
                    && int.TryParse(http.Request.RouteValues["n"]?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var revNo))
                {
                    await http.RequestServices.GetRequiredService<DocumentService>().EnsureNotUploaderAsync(docId, revNo, http.RequestAborted);
                }

                return await next(ctx);
            })
            .Requires(Areas.Documents, Actions.Approve);
        docs.MapPut("/{id:guid}/approval", async (Guid id, SetDocumentApproval req, DocumentService svc, CancellationToken ct) => Results.Ok(await svc.SetApprovalAsync(id, req, ct)))
            .Requires(Areas.Documents, Actions.Edit);
        docs.MapGet("/{id:guid}/links", async (Guid id, DocumentService svc, CancellationToken ct) => Results.Ok(new { items = await svc.LinksAsync(id, ct) }))
            .Requires(Areas.Documents, Actions.View);
        docs.MapPost("/{id:guid}/links", async (Guid id, AddDocumentLink req, DocumentService svc, CancellationToken ct) =>
        {
            var l = await svc.LinkAsync(id, req, ct);
            return Results.Created($"/api/v1/documents/{id}/links", l);
        }).Requires(Areas.Documents, Actions.Edit);
        docs.MapPost("/{id:guid}/links/{linkId:guid}/end", async (Guid id, Guid linkId, DocumentService svc, CancellationToken ct) => Results.Ok(await svc.EndLinkAsync(id, linkId, ct)))
            .Requires(Areas.Documents, Actions.Edit);
        api.MapGet("/locations/{id:guid}/documents", async (Guid id, DocumentService svc, CancellationToken ct) => Results.Ok(await svc.LocationDocumentsAsync(id, ct)))
            .Requires(Areas.Documents, Actions.View);

        // ---------------------------------------------------------------- document pins on work orders (D16)
        api.MapGet("/work-orders/{id:guid}/documents", async (Guid id, WorkOrderDocumentPins svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        api.MapPost("/work-orders/{id:guid}/documents", async (Guid id, PinDocument req, WorkOrderDocumentPins svc, CancellationToken ct) =>
        {
            var p = await svc.PinAsync(id, req, ct);
            return Results.Created($"/api/v1/work-orders/{id}/documents", p);
        }).Requires(Areas.WorkOrders, Actions.Edit);
        api.MapPost("/document-pins/{id:guid}/release", async (Guid id, ReleaseDocumentPin req, WorkOrderDocumentPins svc, CancellationToken ct) =>
            Results.Ok(await svc.ReleaseAsync(id, req, ct))).Requires(Areas.WorkOrders, Actions.Edit);

        // ---------------------------------------------------------------- the controlled register (T7)
        var register = api.MapGroup("/controlled-documents");
        register.MapGet("", async (bool? overdue, ControlledDocumentService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(overdue, ct) }))
            .Requires(Areas.Documents, Actions.View);
        register.MapGet("/{id:guid}", async (Guid id, ControlledDocumentService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Documents, Actions.View);
        register.MapPost("", async (HttpRequest http, ControlledDocumentService svc, CancellationToken ct) =>
        {
            var (form, upload) = await AssetRecordEndpoints.ReadUploadAsync(http, ct);
            int? interval = int.TryParse(form["reviewIntervalMonths"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : null;
            var row = await svc.RegisterAsync(new NewControlledDocument(form["title"], AssetRecordEndpoints.GuidOf(form["documentTypeValueId"]),
                AssetRecordEndpoints.GuidOf(form["siteId"]), AssetRecordEndpoints.GuidOf(form["ownerUserId"]), interval, AssetRecordEndpoints.DateOf(form["reviewDueOn"], "reviewDueOn"),
                form["description"], AssetRecordEndpoints.DateOf(form["effectiveDate"], "effectiveDate")), upload, ct);
            return Results.Created($"/api/v1/controlled-documents/{row.Id}", row);
        }).Requires(Areas.Documents, Actions.Create);
        register.MapPost("/{id:guid}/review", async (Guid id, ReviewControlledDocument req, ControlledDocumentService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReviewAsync(id, req, ct))).Requires(Areas.Documents, Actions.Edit);
        register.MapPost("/{id:guid}/retire", async (Guid id, RetireControlledDocument req, ControlledDocumentService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireAsync(id, req, ct))).Requires(Areas.Documents, Actions.Administer);
        register.MapPut("/{id:guid}/owner", async (Guid id, ChangeControlledDocumentOwner req, ControlledDocumentService svc, CancellationToken ct) =>
            Results.Ok(await svc.ChangeOwnerAsync(id, req, ct))).Requires(Areas.Documents, Actions.Edit);

        // ---------------------------------------------------------------- holds (T8; K535: clear needs assets.approve)
        var holds = api.MapGroup("/holds");
        holds.MapPost("", async (PlaceHold req, HoldService svc, CancellationToken ct) =>
        {
            var h = await svc.PlaceAsync(req, ct);
            return Results.Created($"/api/v1/holds/{h.Id}", h);
        }).Requires(Areas.Assets, Actions.View).RequiresOperationId();
        holds.MapGet("", async (string? state, Guid? siteId, HoldService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(state, siteId, ct)))
            .Requires(Areas.Assets, Actions.View);
        holds.MapGet("/{id:guid}", async (Guid id, HoldService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Assets, Actions.View);
        holds.MapPut("/{id:guid}", async (Guid id, UpdateHold req, HoldService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Edit);
        holds.MapPost("/{id:guid}/restore", async (Guid id, HoldService svc, CancellationToken ct) => Results.Ok(await svc.RestoreAsync(id, ct)))
            .Requires(Areas.Assets, Actions.Edit);
        holds.MapPost("/{id:guid}/clear", async (Guid id, ClearHold req, HoldService svc, CancellationToken ct) => Results.Ok(await svc.ClearAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Approve).RequiresOperationId();
        holds.MapPost("/{id:guid}/acknowledge", async (Guid id, HoldService svc, CancellationToken ct) => Results.Ok(await svc.AcknowledgeAsync(id, ct)))
            .Requires(Areas.Assets, Actions.View);

        // ---------------------------------------------------------------- idle assets (PEN-38-AC3)
        api.MapGet("/assets/idle", async (Guid? siteId, string? status, AssetService svc, CancellationToken ct) => Results.Ok(await svc.IdleAsync(siteId, status, ct)))
            .Requires(Areas.Assets, Actions.View);
    }
}
