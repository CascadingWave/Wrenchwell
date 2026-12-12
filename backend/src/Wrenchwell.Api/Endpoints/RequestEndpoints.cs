using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 3 R2a staff and signed-in requests and intake link administration (Functional Spec Requests v1 sections 5, 13 and 16;
/// contract section 3 "Staff" and "Admin"); R2b request categories, routing rules and site queues, the triage queue filters. No DELETE route. Site scope (404 outside the caller's sites), own-only reading
/// for callers without requests.triage and the client id replay are enforced in RequestService; intake links are
/// organization-wide configuration, so requests.administer must be held on all sites.
/// </summary>
public static class RequestEndpoints
{
    public static void MapRequests(this RouteGroupBuilder api)
    {
        var rq = api.MapGroup("/requests");
        // R2b (F35): the triage queue and My requests (mine=1 or true: own requests of any status)
        rq.MapGet("/", async (string? status, Guid? siteId, int? page, int? pageSize, string? tab, Guid? locationId, Guid? categoryId, bool? safety, string? source,
                bool? myTeams, string? q, string? mine, RequestService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(new RequestQuery(status, siteId, page, pageSize, tab, locationId, categoryId, safety, source, myTeams, q,
                mine is { } m && (m == "1" || m.Equals("true", StringComparison.OrdinalIgnoreCase))), ct))).Requires(Areas.Requests, Actions.View);
        // R7a F124 (WRQ-12 AC4; Requests spec 13): the request list as CSV through the shared writer (requests.export: ADM, SUP, AUD)
        rq.MapGet("/export.csv", async (string? status, Guid? siteId, string? tab, Guid? locationId, Guid? categoryId, bool? safety, string? source,
            bool? myTeams, string? q, string? mine, WorkExports svc, CancellationToken ct) =>
        {
            var file = await svc.RequestsAsync(new RequestQuery(status, siteId, null, null, tab, locationId, categoryId, safety, source, myTeams, q,
                mine is { } m && (m == "1" || m.Equals("true", StringComparison.OrdinalIgnoreCase))), ct);
            return new CsvStreamResult(file, "text/csv");
        }).Requires(Areas.Requests, Actions.Export);
        rq.MapPost("/", async (CreateRequest req, RequestService svc, HttpContext http, CancellationToken ct) =>
        {
            var (view, replayed) = await svc.CreateAsync(req, ct);
            if (!replayed) return Results.Created($"/api/v1/requests/{view.Id}", view);
            http.Response.Headers[ClientOperationMiddleware.ReplayedHeader] = "true"; // F28: the same client id and payload answers the original
            return Results.Ok(view);
        }).Requires(Areas.Requests, Actions.Create);
        // PEN-31 AC1 (frontend builder finding): the add form without work_orders or assets access; literal segments never clash with {id:guid}
        rq.MapGet("/lookups", async (WorkOrderLookupService svc, CancellationToken ct) => Results.Ok(await svc.RequestLookupsAsync(ct))).Requires(Areas.Requests, Actions.Create);
        rq.MapGet("/asset-search", async (string? q, Guid? locationId, WorkOrderLookupService svc, CancellationToken ct) =>
            Results.Ok(await svc.SearchAssetsAsync(q, locationId, Areas.Requests, Actions.Create, ct))).Requires(Areas.Requests, Actions.Create);
        rq.MapGet("/{id:guid}", async (Guid id, RequestService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Requests, Actions.View);
        // R3a (spec 16, contract "API additions"): one POST per staff action, each with rowVersion; the service checks the
        // guards' permissions at the request's site (403), the requester's own withdraw, scope (404) and the state table (409)
        foreach (var action in RequestActions.Transitions.Keys.Where(a => a != "convert"))
        {
            rq.MapPost($"/{{id:guid}}/{action}", async (Guid id, RequestActionBody? body, RequestTriageService svc, CancellationToken ct) =>
                Results.Ok(await svc.ActAsync(id, action, body, ct))).Requires(Areas.Requests, Actions.View);
        }

        rq.MapPost("/{id:guid}/convert", async (Guid id, ConvertRequestBody? body, RequestConversion svc, CancellationToken ct) =>
        {
            var order = await svc.ConvertAsync(id, body, ct);
            return Results.Created($"/api/v1/work-orders/{order.Id}", order);
        }).Requires(Areas.Requests, Actions.View);
        // Run 12 R6 (SAF-67, F530, F921; D10): a safety concern request becomes a safety incident (the request kept); person only, requests.triage and
        // pack_records.create at the request's site (checked in the service), the request row locked as in the work order conversion
        rq.MapPost("/{id:guid}/convert-to-incident", async (Guid id, ConvertToIncidentBody? body, RequestConversion svc, CancellationToken ct) =>
            {
                var r = await svc.ConvertToIncidentAsync(id, body, ct);
                return Results.Created($"/api/v1/pack-records/{r.IncidentId}", r);
            }).Requires(Areas.Requests, Actions.View).RequiresOperationId().ReplayCreatedAsOk()
            .WithDescription("Converts a request marked as a safety concern to a safety incident record; the request is kept with status converted_to_incident. "
                             + "422 request_not_safety_concern for an unflagged request; 409 request_already_converted when it was converted already (to a work order "
                             + "or an incident). A person only: any other caller answers 403 regulated_action_person_only.");
        // Run 13 R2 (FL11, FLT-34; contract 9): a request on an asset becomes the pack record of the asset's intake target (requests.triage at its site,
        // checked in the service); the request kept with status converted_to_record
        rq.MapPost("/{id:guid}/convert-to-record", async (Guid id, ConvertToRecordBody? body, RequestRecordConversion svc, CancellationToken ct) =>
            {
                var r = await svc.ConvertAsync(id, body, ct);
                return Results.Created($"/api/v1/pack-records/{r.RecordId}", r);
            }).Requires(Areas.Requests, Actions.View).RequiresOperationId().ReplayCreatedAsOk()
            .WithDescription("Converts a request about an asset to the pack record of the asset's intake target (for example a reported-by DVIR with its holds). "
                             + "409 request_already_converted when it was converted already. A person only.");
        // R5b: GET/POST /requests/{id}/comments moved to CommentEndpoints (one comment service for requests and work orders, F76)
        rq.MapGet("/{id:guid}/duplicates", async (Guid id, RequestDuplicates svc, CancellationToken ct) => Results.Ok(new { items = await svc.ForAsync(id, ct) }))
            .Requires(Areas.Requests, Actions.View);
        // Run 8 W3b (K8-92; MR8-19-AC1; MR8-10): the photos of a visible request, and a staff photo on a request (multipart "file" +
        // optional "clientFileId" UUIDv7; author or requests.edit at the site, checked in RequestService; a replay answers 200 + Idempotent-Replayed)
        rq.MapGet("/{id:guid}/attachments", async (Guid id, RequestService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAttachmentsAsync(id, ct) }))
            .Requires(Areas.Requests, Actions.View);
        rq.MapPost("/{id:guid}/attachments", async (Guid id, HttpContext http, RequestService svc, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType) throw new ValidationException("file", "Send the photo as a form upload.");
            var form = await http.Request.ReadFormAsync(ct);
            var f = form.Files.GetFile("file") ?? throw new ValidationException("file", "Choose a photo.");
            Guid? clientFileId = null;
            if (form["clientFileId"].ToString() is { Length: > 0 } rawCid)
            {
                if (!Guid.TryParse(rawCid, out var cid)) throw new ValidationException("clientFileId", "The client file id must be a UUID.");
                clientFileId = cid;
            }

            await using var stream = f.OpenReadStream();
            var (a, replayed) = await svc.AttachAsync(id, new FileUpload(f.FileName, f.ContentType, stream), clientFileId, ct);
            if (!replayed) return Results.Created($"/api/v1/requests/{id}/attachments/{a.Id}", a);
            http.Response.Headers[ClientOperationMiddleware.ReplayedHeader] = "true";
            return Results.Ok(a);
        }).Requires(Areas.Requests, Actions.View);
        rq.MapGet("/{id:guid}/attachments/{attachmentId:guid}", async (Guid id, Guid attachmentId, RequestService svc, CancellationToken ct) =>
        {
            var (file, content) = await svc.AttachmentAsync(id, attachmentId, ct);
            return Results.File(content, file.ContentType, file.OriginalName);
        }).Requires(Areas.Requests, Actions.View);

        // R2b (F33): request categories with versioned forms; requests.view reads (Planner V), requests.administer changes
        var categories = api.MapGroup("/admin/requests/categories");
        categories.MapGet("/", async (RequestCategoryService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(ct) }))
            .Requires(Areas.Requests, Actions.View);
        categories.MapGet("/{id:guid}", async (Guid id, RequestCategoryService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Requests, Actions.View);
        categories.MapPost("/", async (SaveRequestCategory req, RequestCategoryService svc, CancellationToken ct) =>
        {
            var c = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/admin/requests/categories/{c.Id}", c);
        }).Requires(Areas.Requests, Actions.Administer).OnAllSites();
        categories.MapPut("/{id:guid}", async (Guid id, SaveRequestCategory req, RequestCategoryService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct)))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        categories.MapPost("/{id:guid}/retire", async (Guid id, CategoryActionBody? req, RequestCategoryService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireAsync(id, req ?? NoCategoryAction, ct))).Requires(Areas.Requests, Actions.Administer).OnAllSites();
        categories.MapPost("/{id:guid}/activate", async (Guid id, CategoryActionBody? req, RequestCategoryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ActivateAsync(id, req ?? NoCategoryAction, ct))).Requires(Areas.Requests, Actions.Administer).OnAllSites();

        // R2b (F34): routing rules and the site default queues (requests.administer)
        var rules = api.MapGroup("/admin/requests/routing-rules");
        rules.MapGet("/", async (Guid? siteId, RequestRoutingService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListRulesAsync(siteId, ct) }))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        rules.MapGet("/{id:guid}", async (Guid id, RequestRoutingService svc, CancellationToken ct) => Results.Ok(await svc.GetRuleAsync(id, ct)))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        rules.MapPost("/", async (SaveRoutingRule req, RequestRoutingService svc, CancellationToken ct) =>
        {
            var r = await svc.CreateRuleAsync(req, ct);
            return Results.Created($"/api/v1/admin/requests/routing-rules/{r.Id}", r);
        }).Requires(Areas.Requests, Actions.Administer).OnAllSites();
        rules.MapPut("/{id:guid}", async (Guid id, SaveRoutingRule req, RequestRoutingService svc, CancellationToken ct) => Results.Ok(await svc.UpdateRuleAsync(id, req, ct)))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        rules.MapPost("/{id:guid}/retire", async (Guid id, RoutingActionBody? req, RequestRoutingService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireRuleAsync(id, req ?? NoRoutingAction, ct))).Requires(Areas.Requests, Actions.Administer).OnAllSites();
        var queues = api.MapGroup("/admin/requests/site-queues");
        queues.MapGet("/", async (RequestRoutingService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListQueuesAsync(ct) }))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        queues.MapGet("/{siteId:guid}", async (Guid siteId, RequestRoutingService svc, CancellationToken ct) => Results.Ok(await svc.GetQueueAsync(siteId, ct)))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        queues.MapPut("/{siteId:guid}", async (Guid siteId, SaveSiteQueue req, RequestRoutingService svc, CancellationToken ct) => Results.Ok(await svc.SetQueueAsync(siteId, req, ct)))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();

        var links = api.MapGroup("/admin/requests/intake-links");
        links.MapGet("/", async (IntakeLinkService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(ct) }))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        links.MapPost("/", async (SaveIntakeLink req, IntakeLinkService svc, HttpContext http, IConfiguration cfg, CancellationToken ct) =>
        {
            var issued = await svc.CreateAsync(req, PublicIntakeEndpoints.PublicBase(http, cfg), ct);
            return Results.Created($"/api/v1/admin/requests/intake-links/{issued.Link.Id}", issued);
        }).Requires(Areas.Requests, Actions.Administer).OnAllSites().ReturnsSecret();
        links.MapGet("/{id:guid}", async (Guid id, IntakeLinkService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        links.MapPut("/{id:guid}", async (Guid id, SaveIntakeLink req, IntakeLinkService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct)))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        links.MapPut("/{id:guid}/reviewers", async (Guid id, ReviewersBody req, IntakeLinkService svc, CancellationToken ct) => Results.Ok(await svc.SetReviewersAsync(id, req, ct)))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        links.MapPost("/{id:guid}/enable", async (Guid id, LinkActionBody? req, IntakeLinkService svc, CancellationToken ct) => Results.Ok(await svc.EnableAsync(id, req ?? Empty, ct)))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        links.MapPost("/{id:guid}/disable", async (Guid id, LinkActionBody? req, IntakeLinkService svc, CancellationToken ct) => Results.Ok(await svc.DisableAsync(id, req ?? Empty, ct)))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        links.MapPost("/{id:guid}/rotate", async (Guid id, LinkActionBody? req, IntakeLinkService svc, HttpContext http, IConfiguration cfg, CancellationToken ct) =>
            Results.Ok(await svc.RotateAsync(id, req ?? Empty, PublicIntakeEndpoints.PublicBase(http, cfg), ct)))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites().ReturnsSecret();
        links.MapPost("/{id:guid}/extend", async (Guid id, LinkActionBody? req, IntakeLinkService svc, CancellationToken ct) => Results.Ok(await svc.ExtendAsync(id, req ?? Empty, ct)))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
        links.MapGet("/{id:guid}/qr", async (Guid id, IntakeLinkService svc, HttpContext http, IConfiguration cfg, CancellationToken ct) =>
            Results.Text(await svc.QrOnceAsync(id, PublicIntakeEndpoints.PublicBase(http, cfg), ct), "image/svg+xml"))
            .Requires(Areas.Requests, Actions.Administer).OnAllSites();
    }

    private static readonly LinkActionBody Empty = new(null, null, null, null);
    private static readonly CategoryActionBody NoCategoryAction = new(null, null);
    private static readonly RoutingActionBody NoRoutingAction = new(null, null);
}
