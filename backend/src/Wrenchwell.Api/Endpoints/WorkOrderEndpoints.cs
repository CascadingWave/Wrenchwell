using System.Text.Json.Nodes;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 3 R1a, work order core (WOM-02, 03, 04, 05, 08, 41, 42; Functional Spec Work Orders v1 sections 4 to 8). No DELETE
/// route (drafts are cancelled, never deleted). The markers name the base permission; site scope (404 outside the caller's
/// sites), the per-transition rights, the creator rules and the refusal codes are enforced in WorkOrderService. Settings
/// changes are organization-wide configuration, so work_orders.administer must be held on all sites.
/// </summary>
public static class WorkOrderEndpoints
{
    public static void MapWorkOrders(this RouteGroupBuilder api)
    {
        var wo = api.MapGroup("/work-orders");
        // R7a F122 (WOM-37, WOM-02 AC4, WOM-40): search, filters, server sort, one custom field filter, custom field columns
        wo.MapGet("/", async ([AsParameters] WorkOrderListArgs a, WorkOrderService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(a.ToQuery(), ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        // R7a F124 (WOM-38 AC2-AC4): the list as CSV through the shared writer; the same query and site scope, rows at the caller's export sites
        wo.MapGet("/export.csv", async ([AsParameters] WorkOrderListArgs a, WorkExports svc, CancellationToken ct) =>
        {
            var file = await svc.WorkOrdersAsync(a.ToQuery(), ct);
            return new CsvStreamResult(file, "text/csv");
        }).Requires(Areas.WorkOrders, Actions.Export);
        // R7a F123 (WOM-37 AC2-AC4; spec 7.9, 10.2): bulk assign, reprioritize, submit, plan, hold, release, cancel; each order on its own
        wo.MapPost("/bulk", async (BulkRequest req, WorkOrderBulk svc, CancellationToken ct) => Results.Ok(await svc.RunAsync(req, ct)))
            .Requires(Areas.WorkOrders, Actions.Edit);
        // R7a F127 (WOM-39): the QR deep link. Signed in only: a caller without work_orders.view anywhere gets 403 with no content and an
        // access_refused audit event (kept: no exception, so the request's transaction commits); every other miss is 404 qr_not_found
        wo.MapGet("/by-code/{code}", async (string code, WorkOrderService svc, CancellationToken ct) =>
        {
            var r = await svc.ByCodeAsync(code, ct);
            return r.Refused
                ? Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Forbidden", type: "urn:wrenchwell:problem:forbidden",
                    detail: "You do not have permission to open work orders.")
                : Results.Ok(r.Order);
        }).SignedIn();
        wo.MapPost("/", async (CreateWorkOrder req, WorkOrderService svc, ProjectService projects, HttpContext http, CancellationToken ct) =>
        {
            var (view, replayed) = await svc.CreateAsync(req, ct);
            if (!replayed && req.ProjectId is { } projectId)
            {
                // Gate 4 cheap gap: the project's MB1 rules (projects.edit, Draft or Active, a site of the project, one project per order)
                // through the link path in the request's one transaction: a refusal (404 / 403 / 409 / 422) rolls the new order back
                await projects.LinkAsync(projectId, new ProjectOrdersRequest([view.Id]), ct);
                view = await svc.GetAsync(view.Id, ct);
            }

            if (!replayed) return Results.Created($"/api/v1/work-orders/{view.Id}", view);
            http.Response.Headers[ClientOperationMiddleware.ReplayedHeader] = "true"; // spec 2.5: same client id and payload answers the original
            return Results.Ok(view);
        }).Requires(Areas.WorkOrders, Actions.Create);

        // R1b contract 9: add-form data without configuration.view or assets.view (scoped to the caller's sites)
        // R4a: assetIds (repeated) add the checklists offered for the chosen type and assets (spec 6) to the lookups
        wo.MapGet("/lookups", async (Guid? typeId, Guid[]? assetIds, WorkOrderLookupService svc, CancellationToken ct) =>
            Results.Ok(await svc.LookupsAsync(typeId, assetIds ?? [], ct))).Requires(Areas.WorkOrders, Actions.View);
        wo.MapGet("/asset-search", async (string? q, Guid? locationId, WorkOrderLookupService svc, CancellationToken ct) =>
            Results.Ok(await svc.SearchAssetsAsync(q, locationId, ct))).Requires(Areas.WorkOrders, Actions.Create);

        // settings (spec 5 and 9.4); literal segments, so they never clash with the {id:guid} routes
        var settings = wo.MapGroup("/settings");
        settings.MapGet("/types", async (WorkOrderSettingsService svc, CancellationToken ct) => Results.Ok(await svc.TypesAsync(ct))).Requires(Areas.WorkOrders, Actions.View);
        settings.MapPost("/types", async (SaveWorkOrderType req, WorkOrderSettingsService svc, CancellationToken ct) =>
        {
            var t = await svc.AddTypeAsync(req, ct);
            return Results.Created($"/api/v1/work-orders/settings/types/{t.ValueId}", t);
        }).Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
        settings.MapPut("/types/{valueId:guid}", async (Guid valueId, SaveWorkOrderType req, WorkOrderSettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateTypeAsync(valueId, req, ct))).Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
        // R6a (Closeout spec 7): the closeout settings, written as the organization's own version of rule set workorders.closeout
        settings.MapGet("/closeout", async (CloseoutSettingsService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct)))
            .Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
        settings.MapPut("/closeout", async (SaveCloseoutSettings req, CloseoutSettingsService svc, CancellationToken ct) => Results.Ok(await svc.SaveAsync(req, ct)))
            .Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
        // Run 7 CO-R7-3 (F114): a change is a draft; another administrator approves it, the drafter withdraws or another administrator rejects it
        settings.MapPost("/closeout/{draftId:guid}/approve", async (Guid draftId, CloseoutSettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveAsync(draftId, ct))).Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
        settings.MapPost("/closeout/{draftId:guid}/reject", async (Guid draftId, RejectCloseoutDraft req, CloseoutSettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.RejectAsync(draftId, req, ct))).Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
        settings.MapGet("/priorities", async (WorkOrderSettingsService svc, CancellationToken ct) => Results.Ok(await svc.PrioritiesAsync(ct)))
            .Requires(Areas.WorkOrders, Actions.View); // R1b WOM-06 (scr-wom-priority-list)
        settings.MapPut("/priorities/{valueId:guid}", async (Guid valueId, SaveWorkOrderPriority req, WorkOrderSettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdatePriorityAsync(valueId, req, ct))).Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
        settings.MapGet("/statuses", async (WorkOrderSettingsService svc, CancellationToken ct) => Results.Ok(await svc.StatusesAsync(ct))).Requires(Areas.WorkOrders, Actions.View);
        settings.MapPut("/statuses/{status}", async (string status, SaveWorkOrderStatus req, WorkOrderSettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateStatusAsync(status, req, ct))).Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
        // R2b WOM-40 (F38): the custom fields each type requires at create, start or closeout
        settings.MapGet("/custom-field-requirements", async (WorkOrderCustomFields svc, CancellationToken ct) => Results.Ok(new { items = await svc.RequirementsAsync(ct) }))
            .Requires(Areas.WorkOrders, Actions.View);
        settings.MapPut("/custom-field-requirements", async (SaveCustomFieldRequirements req, WorkOrderCustomFields svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.SetRequirementsAsync(req, ct) })).Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
        settings.MapGet("/reasons", async (string? kind, WorkOrderSettingsService svc, CancellationToken ct) => Results.Ok(await svc.ReasonsAsync(kind, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        settings.MapPost("/reasons", async (AddWorkOrderReason req, WorkOrderSettingsService svc, CancellationToken ct) =>
        {
            var r = await svc.AddReasonAsync(req, ct);
            return Results.Created($"/api/v1/work-orders/settings/reasons/{r.ValueId}", r);
        }).Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();
        settings.MapPost("/reasons/{valueId:guid}/retire", async (Guid valueId, WorkOrderSettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireReasonAsync(valueId, ct))).Requires(Areas.WorkOrders, Actions.Administer).OnAllSites();

        // one order
        wo.MapGet("/{id:guid}", async (Guid id, WorkOrderService svc, Wrenchwell.Modules.Reporting.RecordPacketService packets, CancellationToken ct) =>
            Results.Ok(await svc.GetAsync(id, ct) with { CanRequestPacket = await packets.CanRequestAsync(ct) })).Requires(Areas.WorkOrders, Actions.View);
        wo.MapPatch("/{id:guid}", async (Guid id, JsonObject body, WorkOrderService svc, CancellationToken ct) => Results.Ok(await svc.PatchAsync(id, body, ct)))
            .Requires(Areas.WorkOrders, Actions.Edit);
        wo.MapPost("/{id:guid}/transitions", async (Guid id, TransitionRequest req, WorkOrderService svc, CancellationToken ct) =>
                Results.Ok(await svc.TransitionAsync(id, req, ct)))
            .AddEndpointFilter(async (ctx, next) =>
            {
                // R6a F103: "complete" answers 409 use_closeout before the permission filter (added first, so it runs first)
                var id = ctx.Arguments.OfType<Guid>().FirstOrDefault();
                var req = ctx.Arguments.OfType<TransitionRequest>().FirstOrDefault();
                await ctx.HttpContext.RequestServices.GetRequiredService<WorkOrderService>().RefuseCompleteOutsideCloseoutAsync(id, req?.Transition, ctx.HttpContext.RequestAborted);
                return await next(ctx);
            })
            .Requires(Areas.WorkOrders, Actions.View);
        wo.MapGet("/{id:guid}/history", async (Guid id, WorkOrderService svc, CancellationToken ct) => Results.Ok(await svc.HistoryAsync(id, ct)))
            .Requires(Areas.WorkOrders, Actions.View);
        // R7a F125 (WOM-38): the print view was opened (audit only)
        wo.MapPost("/{id:guid}/printed", async (Guid id, WorkOrderService svc, CancellationToken ct) =>
        {
            await svc.PrintedAsync(id, ct);
            return Results.NoContent();
        }).Requires(Areas.WorkOrders, Actions.View);
        // R7a F128 (WOM-07 AC4): the broke-into-schedule override with a reason (work_orders.override at the order's site)
        wo.MapPost("/{id:guid}/broke-in", async (Guid id, BrokeInOverrideRequest req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.OverrideBrokeInAsync(id, req, ct))).Requires(Areas.WorkOrders, Actions.Override);
        wo.MapPost("/{id:guid}/safety-flag", async (Guid id, SafetyFlagRequest req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.OverrideSafetyFlagAsync(id, req, ct))).Requires(Areas.WorkOrders, Actions.Override);

        // R3b WOM-09 / WOM-11 (spec 6.2, 7.3; F47, F48): assignment, pick, release, reassign and the qualification check. Site scope,
        // the assignee's own release and the refusal codes are enforced in WorkOrderService (WorkOrderAssignments.cs).
        wo.MapPost("/{id:guid}/assignments", async (Guid id, AssignRequest req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.AssignAsync(id, req, ct))).Requires(Areas.WorkOrders, Actions.Assign);
        wo.MapPost("/{id:guid}/pick", async (Guid id, PickRequest req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.PickAsync(id, req, ct))).Requires(Areas.WorkOrders, Actions.Pick);
        wo.MapPost("/{id:guid}/assignments/{assignmentId:guid}/release", async (Guid id, Guid assignmentId, ReleaseAssignmentRequest? req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReleaseAsync(id, assignmentId, req ?? new ReleaseAssignmentRequest(null), ct))).Requires(Areas.WorkOrders, Actions.View);
        wo.MapPost("/{id:guid}/assignments/{assignmentId:guid}/reassign", async (Guid id, Guid assignmentId, ReassignRequest req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReassignAsync(id, assignmentId, req, ct))).Requires(Areas.WorkOrders, Actions.Assign);
        wo.MapGet("/{id:guid}/assignment-check", async (Guid id, Guid? userId, WorkOrderService svc, CancellationToken ct) =>
        {
            if (userId is not { } user) throw new Wrenchwell.SharedKernel.ValidationException("userId", "Choose a person.");
            return Results.Ok(await svc.CheckAssignmentAsync(id, user, ct));
        }).Requires(Areas.WorkOrders, Actions.Assign);

        // R3b WOM-34 (spec 6.3; F49): the approval record. Submit, approve and decline keep the transition route as well.
        wo.MapGet("/approvals", async (string? tab, WorkOrderService svc, CancellationToken ct) => Results.Ok(await svc.ApprovalQueueAsync(tab, ct)))
            .Requires(Areas.WorkOrders, Actions.Approve);
        wo.MapPost("/{id:guid}/approval/approve", async (Guid id, ApprovalDecisionRequest req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveRoundAsync(id, req, ct))).Requires(Areas.WorkOrders, Actions.Approve);
        wo.MapPost("/{id:guid}/approval/decline", async (Guid id, ApprovalDeclineRequest req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.DeclineRoundAsync(id, req, ct))).Requires(Areas.WorkOrders, Actions.Approve);
        wo.MapPost("/{id:guid}/approval/exempt", async (Guid id, ApprovalDecisionRequest req, WorkOrderService svc, CancellationToken ct) =>
            Results.Ok(await svc.ExemptAsync(id, req, ct))).Requires(Areas.WorkOrders, Actions.Edit);
    }

    /// <summary>R7a F122: the list query string (assumption H1); a malformed id or flag is a 400 from binding.</summary>
    public sealed class WorkOrderListArgs
    {
        public string? Status { get; set; }
        public Guid? SiteId { get; set; }
        public string? Q { get; set; }
        public int? Page { get; set; }
        public int? PageSize { get; set; }
        public bool? Unassigned { get; set; }
        public string? View { get; set; }
        public Guid? TypeId { get; set; }
        public Guid? PriorityId { get; set; }
        public Guid? LocationId { get; set; }
        public Guid? AssetId { get; set; }
        public Guid? AssigneeId { get; set; }
        public Guid? TeamId { get; set; }
        public bool? Safety { get; set; }
        public bool? Planned { get; set; }
        public bool? Generated { get; set; }
        public bool? Imported { get; set; }
        public Guid? ProjectId { get; set; }
        public string? DueFrom { get; set; }
        public string? DueTo { get; set; }
        public string? CreatedFrom { get; set; }
        public string? CreatedTo { get; set; }
        public Guid? CustomFieldId { get; set; }
        public string? CustomValue { get; set; }
        public string? CustomMin { get; set; }
        public string? CustomMax { get; set; }
        public string? CustomFrom { get; set; }
        public string? CustomTo { get; set; }
        public string? Columns { get; set; }
        public string? Sort { get; set; }
        public string? Dir { get; set; }

        public WorkOrderQuery ToQuery() => new(Status, SiteId, Q, Page, PageSize, Unassigned, View)
        {
            TypeId = TypeId, PriorityId = PriorityId, LocationId = LocationId, AssetId = AssetId, AssigneeId = AssigneeId, TeamId = TeamId, Safety = Safety,
            Planned = Planned, Generated = Generated, Imported = Imported, ProjectId = ProjectId, DueFrom = DueFrom, DueTo = DueTo, CreatedFrom = CreatedFrom, CreatedTo = CreatedTo,
            CustomFieldId = CustomFieldId, CustomValue = CustomValue, CustomMin = CustomMin, CustomMax = CustomMax, CustomFrom = CustomFrom, CustomTo = CustomTo,
            Columns = Columns, Sort = Sort, Dir = Dir,
        };
    }
}
