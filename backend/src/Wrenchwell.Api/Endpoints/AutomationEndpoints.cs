using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Automation.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 4 R7 automation (PLT-55..PLT-61; Functional Spec Automation v1 sections 7, 8, 9; forks K139, K141, K144): rules (list and view with
/// automation.view, create with automation.create, edit and dry run with automation.edit, enable and disable with automation.enable, retire
/// with automation.administer), versions, templates and the catalog (view), the run log, a run and its CSV (view; the CSV is audited), the
/// kill switch (read with view, pause and resume with administer) and the recent events of the test page (view). The service applies the
/// site scope (404 outside the caller's sites). A person who holds no automation verb and no office work order verb (the Technician and the
/// other field roles) gets 404 on every route: the area does not exist for them (spec 8: no menu item, route answers 404). No DELETE route:
/// rules are retired and runs are never deleted by a person.
/// </summary>
public static class AutomationEndpoints
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static void MapAutomation(this RouteGroupBuilder api)
    {
        api.MapGet("/automation/rules", async (IAutomationService svc, CancellationToken ct) =>
        {
            var items = await svc.ListRulesAsync(ct);
            return Results.Ok(new { items, total = items.Count });
        }).Automation(Actions.View);
        api.MapPost("/automation/rules", async (JsonObject body, IAutomationService svc, CancellationToken ct) =>
        {
            var view = await svc.CreateRuleAsync(body, ct);
            return Results.Created($"/api/v1/automation/rules/{view.Id}", view);
        }).Automation(Actions.Create);
        api.MapGet("/automation/rules/{id:guid}", async (Guid id, IAutomationService svc, CancellationToken ct) => Results.Ok(await svc.GetRuleAsync(id, ct)))
            .Automation(Actions.View);
        api.MapPut("/automation/rules/{id:guid}", async (Guid id, JsonObject body, IAutomationService svc, CancellationToken ct) => Results.Ok(await svc.EditRuleAsync(id, body, ct)))
            .Automation(Actions.Edit);
        api.MapPost("/automation/rules/{id:guid}/enable", async (Guid id, RuleTransitionRequest? req, IAutomationService svc, CancellationToken ct) =>
            Results.Ok(await svc.EnableAsync(id, req ?? new RuleTransitionRequest(null, null), ct))).Automation(Actions.Enable);
        api.MapPost("/automation/rules/{id:guid}/disable", async (Guid id, RuleTransitionRequest? req, IAutomationService svc, CancellationToken ct) =>
            Results.Ok(await svc.DisableAsync(id, req ?? new RuleTransitionRequest(null, null), ct))).Automation(Actions.Enable);
        api.MapPost("/automation/rules/{id:guid}/retire", async (Guid id, RuleTransitionRequest? req, IAutomationService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireAsync(id, req ?? new RuleTransitionRequest(null, null), ct))).Automation(Actions.Administer);
        api.MapPost("/automation/rules/{id:guid}/test", async (Guid id, DryRunRequest? req, IAutomationService svc, CancellationToken ct) =>
            Results.Ok(await svc.DryRunAsync(id, req ?? new DryRunRequest(null, null), ct))).Automation(Actions.Edit);
        api.MapGet("/automation/rules/{id:guid}/versions", async (Guid id, IAutomationService svc, CancellationToken ct) => Results.Ok(await svc.VersionsAsync(id, ct)))
            .Automation(Actions.View);
        api.MapGet("/automation/templates", async (IAutomationService svc, CancellationToken ct) => Results.Ok(await svc.TemplatesAsync(ct))).Automation(Actions.View);
        api.MapGet("/automation/catalog", async (IAutomationService svc, CancellationToken ct) => Results.Ok(await svc.CatalogAsync(ct))).Automation(Actions.View);
        api.MapGet("/automation/events", async (Guid? ruleId, int? limit, IAutomationService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.RecentEventsAsync(ruleId, limit, ct) })).Automation(Actions.View);

        api.MapGet("/automation/runs", async (Guid? ruleId, string? outcome, DateOnly? from, DateOnly? to, Guid? siteId, Guid? subjectId, string? triggerEvent, int? page,
            int? pageSize, IAutomationService svc, CancellationToken ct) =>
            Results.Ok(await svc.RunsAsync(new RunQuery(ruleId, outcome, from, to, siteId, subjectId, triggerEvent, page, pageSize), ct))).Automation(Actions.View);
        api.MapGet("/automation/runs/export.csv", async (Guid? ruleId, string? outcome, DateOnly? from, DateOnly? to, Guid? siteId, Guid? subjectId, string? triggerEvent,
            HttpContext http, IAutomationService svc, CancellationToken ct) =>
        {
            var f = await svc.RunsCsvAsync(new RunQuery(ruleId, outcome, from, to, siteId, subjectId, triggerEvent, null, null), ct);
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers["X-Export-Rows"] = f.Rows.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return new CsvStreamResult(f.File, "text/csv");
        }).Automation(Actions.View); // K141 ruling: automation.view (the Auditor may export), audited automation.runlog.exported
        api.MapGet("/automation/runs/{id:guid}", async (Guid id, IAutomationService svc, CancellationToken ct) =>
        {
            // K144: the run detail is the list row, flat, with its action log, result and chain added
            var d = await svc.RunAsync(id, ct);
            var node = JsonSerializer.SerializeToNode(d.Run, Web)!.AsObject();
            node["actions"] = JsonSerializer.SerializeToNode(d.Actions, Web);
            node["result"] = d.Result?.DeepClone();
            node["chainRuleIds"] = JsonSerializer.SerializeToNode(d.ChainRuleIds, Web);
            return Results.Ok(node);
        }).Automation(Actions.View);

        api.MapGet("/automation/engine", async (IAutomationService svc, CancellationToken ct) => Results.Ok(await svc.EngineAsync(ct))).Automation(Actions.View);
        api.MapPost("/automation/engine", async (EngineCommand cmd, IAutomationService svc, CancellationToken ct) => Results.Ok(await svc.SetEngineAsync(cmd, ct)))
            .Automation(Actions.Administer).OnAllSites(); // G4-B9 / C7 (CSE-B9): the organization's kill switch needs automation.administer on ALL sites
    }

    /// <summary>The automation permission (the visibility filter first, then the ordinary permission filter of <see cref="EndpointExtensions.Requires"/>).</summary>
    private static RouteHandlerBuilder Automation(this RouteHandlerBuilder b, string action) =>
        b.AddEndpointFilter<AutomationVisibilityFilter>().Requires(Areas.Automation, action);
}

/// <summary>
/// Spec 8 / K141: the automation area is invisible to the field roles. A signed-in person who holds no automation verb and no office work order
/// verb (work_orders.edit) is answered 404 on every automation route, exactly as for a route that does not exist; anyone else falls through to
/// the permission filter (401 anonymous, 403 without the route's verb). Runs before <see cref="PermissionFilter"/>.
/// </summary>
public sealed class AutomationVisibilityFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var actor = http.RequestServices.GetRequiredService<ActorContext>();
        if (actor.OrgId is not null && actor.ActorKind == ActorKind.User)
        {
            var access = await http.RequestServices.GetRequiredService<IAccessEvaluator>().ForUserAsync(actor.ActorId, null, http.RequestAborted);
            var anyAutomation = AreaActions.Of(Areas.Automation).Any(a => access.Has(Areas.Automation, a));
            if (!anyAutomation && !access.Has(Areas.WorkOrders, Actions.Edit)) throw new NotFoundException("Route");
        }

        return await next(context);
    }
}
