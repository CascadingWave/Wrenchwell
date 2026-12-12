using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Locations;
using Wrenchwell.Modules.Locations.Contracts;
using Wrenchwell.Modules.Work;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 9 R4 (PEN-29 to PEN-33, PEN-39, PEN-40; Functional Spec Pack enablement R4 section 5, forks K526 to K531): the qualification end and
/// by-scope query (qualifications), qualification requirements (qualifications.view / administer) and the merged set of a work order
/// (work_orders.view), visibility rules (roles), external read accounts (users), and custom fields and pack flags of locations (locations) and
/// storerooms (inventory). Every route names a permission (no anonymous link, D10); the services decide site scope (the unknown-id 404 outside
/// it). No DELETE route: requirements and rules are retired, flags cleared, accounts expired.
/// </summary>
public static class PeopleAccessR4Endpoints
{
    public static void MapPeopleAccessR4(this RouteGroupBuilder api)
    {
        // ---------------------------------------------------------------- qualifications (PEN-29)
        var quals = api.MapGroup("/qualifications");
        quals.MapPost("/{id:guid}/end", async (Guid id, EndQualification req, QualificationService svc, CancellationToken ct) => Results.Ok(await svc.EndAsync(id, req, ct)))
            .Requires(Areas.Qualifications, Actions.Edit).RequiresOperationId();
        quals.MapGet("/by-scope", async (string? scopeKind, Guid? scopeRefId, int? revision, DateOnly? asOf, string? state, QualificationService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ByScopeAsync(scopeKind, scopeRefId, revision, asOf, state, ct) })).Requires(Areas.Qualifications, Actions.View);

        // ---------------------------------------------------------------- qualification requirements (PEN-30, K527)
        var req = api.MapGroup("/qualification-requirements");
        req.MapGet("/", async (string? subjectKind, Guid? subjectId, string? subjectCode, QualificationRequirementService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(subjectKind, subjectId, subjectCode, ct) })).Requires(Areas.Qualifications, Actions.View);
        req.MapGet("/{id:guid}", async (Guid id, QualificationRequirementService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Qualifications, Actions.View);
        req.MapPost("/", async (SaveRequirement body, QualificationRequirementService svc, CancellationToken ct) =>
        {
            var r = await svc.CreateAsync(body, ct);
            return Results.Created($"/api/v1/qualification-requirements/{r.Id}", r);
        }).Requires(Areas.Qualifications, Actions.Administer).RequiresOperationId().ReplayCreatedAsOk();
        req.MapPut("/{id:guid}", async (Guid id, SaveRequirement body, QualificationRequirementService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, body, ct)))
            .Requires(Areas.Qualifications, Actions.Administer);
        req.MapPost("/{id:guid}/retire", async (Guid id, RetireRequest body, QualificationRequirementService svc, CancellationToken ct) => Results.Ok(await svc.RetireAsync(id, body, ct)))
            .Requires(Areas.Qualifications, Actions.Administer).RequiresOperationId();
        api.MapGet("/work-orders/{id:guid}/qualification-requirements", async (Guid id, WorkOrderService orders, IQualificationGate gate, CancellationToken ct) =>
        {
            var wo = await orders.EnsureVisibleAsync(id, ct);
            var set = await gate.ForWorkOrderAsync(wo, null, ct);
            // Run 13 R4 (FLT-45-AC2): each requirement with the people of the order who hold it now (assignees and the responsible fields)
            var holders = await orders.RequirementHoldersAsync(wo, [.. set.Select(r => r.QualificationTypeId)], ct);
            // Run 14 R6 (review R6-3): an any-of group collapses into one OR requirement (its holders: anyone holding a member type)
            var plain = set.Where(r => r.AnyOfGroup is null).Select(r => new WorkOrderRequirementView(r.QualificationTypeId, r.TypeName, r.Enforcement, r.Source, r.RequirementId,
                holders.GetValueOrDefault(r.QualificationTypeId) ?? []));
            var groups = set.Where(r => r.AnyOfGroup is not null).GroupBy(r => r.AnyOfGroup!, StringComparer.Ordinal).Select(g =>
            {
                // R6 fix-delta nit: deterministic order (by name, then id); the row is keyed by AnyOfGroup, its QualificationTypeId is the first member in that order
                var ordered = g.OrderBy(r => r.TypeName, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.QualificationTypeId).ToList();
                var first = ordered.OrderByDescending(r => r.Enforcement == QualificationScopes.Block).First();
                var members = ordered.Select(r => r.QualificationTypeId).Distinct().ToList();
                var names = ordered.Select(r => r.TypeName).Distinct().ToList();
                return new WorkOrderRequirementView(members[0], string.Join(", ", names), first.Enforcement, first.Source, first.RequirementId,
                    [.. members.SelectMany(m => holders.GetValueOrDefault(m) ?? []).Distinct()], g.Key, members, names);
            });
            return Results.Ok(new { items = plain.Concat(groups.OrderBy(v => v.AnyOfGroup, StringComparer.Ordinal)).ToList() });
        }).Requires(Areas.WorkOrders, Actions.View);

        // ---------------------------------------------------------------- visibility rules (PEN-32, D14)
        var vis = api.MapGroup("/visibility-rules");
        vis.MapGet("/", async (VisibilityRuleService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(ct) })).Requires(Areas.Roles, Actions.View);
        vis.MapGet("/{id:guid}", async (Guid id, VisibilityRuleService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Roles, Actions.View); // the edit screen reads one rule
        vis.MapPost("/", async (SaveVisibilityRule body, VisibilityRuleService svc, CancellationToken ct) =>
        {
            var r = await svc.CreateAsync(body, ct);
            return Results.Created($"/api/v1/visibility-rules/{r.Id}", r);
        }).Requires(Areas.Roles, Actions.Administer).RequiresOperationId().ReplayCreatedAsOk();
        vis.MapPut("/{id:guid}", async (Guid id, SaveVisibilityRule body, VisibilityRuleService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, body, ct)))
            .Requires(Areas.Roles, Actions.Administer);
        vis.MapPost("/{id:guid}/retire", async (Guid id, RetireVisibilityRule body, VisibilityRuleService svc, CancellationToken ct) => Results.Ok(await svc.RetireAsync(id, body, ct)))
            .Requires(Areas.Roles, Actions.Administer).RequiresOperationId();

        // ---------------------------------------------------------------- external read accounts (PEN-33, K526)
        var ext = api.MapGroup("/external-accounts");
        ext.MapGet("/", async (string? kind, ExternalAccountService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(kind, ct) })).Requires(Areas.Users, Actions.View);
        ext.MapGet("/{id:guid}", async (Guid id, ExternalAccountService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Users, Actions.View);
        ext.MapPost("/", async (CreateExternalAccount body, ExternalAccountService svc, CancellationToken ct) =>
        {
            var a = await svc.CreateAsync(body, ct);
            return Results.Created($"/api/v1/external-accounts/{a.Id}", a);
        }).Requires(Areas.Users, Actions.Administer).RequiresOperationId().ReplayCreatedAsOk().ReturnsSecret(); // Run 9 Gate 4 V11: the invitation link is shown once
        // Run 13b R4 (HCF-41-AC4, HR26): the printable access log of an external account (users.administer; the read is audited)
        ext.MapGet("/{id:guid}/access-log", async (Guid id, ExternalAccountService svc, CancellationToken ct) => Results.Ok(new { items = await svc.AccessLogAsync(id, ct) }))
            .Requires(Areas.Users, Actions.Administer);
        ext.MapPost("/{id:guid}/extend", async (Guid id, ExtendExternalAccount body, ExternalAccountService svc, CancellationToken ct) => Results.Ok(await svc.ExtendAsync(id, body, ct)))
            .Requires(Areas.Users, Actions.Administer).RequiresOperationId();

        // ---------------------------------------------------------------- location and storeroom fields and flags (PEN-40, PEN-39, K530)
        var loc = api.MapGroup("/locations");
        loc.MapGet("/{id:guid}/fields", async (Guid id, LocationFields svc, CancellationToken ct) => Results.Ok(await svc.FieldsAsync(id, ct))).Requires(Areas.Locations, Actions.View);
        loc.MapPut("/{id:guid}/fields", async (Guid id, SaveLocationFields body, LocationFields svc, CancellationToken ct) => Results.Ok(await svc.SaveFieldsAsync(id, body, ct)))
            .Requires(Areas.Locations, Actions.Edit);
        loc.MapPost("/{id:guid}/flags", async (Guid id, SetLocationPackFlag body, LocationFields svc, CancellationToken ct) => Results.Ok(await svc.SetPackFlagAsync(id, body, ct)))
            .Requires(Areas.Locations, Actions.Edit);
        loc.MapPost("/{id:guid}/flags/{code}/clear", async (Guid id, string code, LocationFields svc, CancellationToken ct) => Results.Ok(await svc.ClearPackFlagAsync(id, code, ct)))
            .Requires(Areas.Locations, Actions.Edit);
        var stock = api.MapGroup("/stock-locations");
        stock.MapGet("/{id:guid}/fields", async (Guid id, LocationFields svc, CancellationToken ct) => Results.Ok(await svc.StockFieldsAsync(id, ct))).Requires(Areas.Inventory, Actions.View);
        stock.MapPut("/{id:guid}/fields", async (Guid id, SaveLocationFields body, LocationFields svc, CancellationToken ct) => Results.Ok(await svc.SaveStockFieldsAsync(id, body, ct)))
            .Requires(Areas.Inventory, Actions.Edit);
        stock.MapPost("/{id:guid}/flags", async (Guid id, SetLocationPackFlag body, LocationFields svc, CancellationToken ct) => Results.Ok(await svc.SetStockPackFlagAsync(id, body, ct)))
            .Requires(Areas.Inventory, Actions.Edit);
        stock.MapPost("/{id:guid}/flags/{code}/clear", async (Guid id, string code, LocationFields svc, CancellationToken ct) =>
            Results.Ok(await svc.ClearStockPackFlagAsync(id, code, ct))).Requires(Areas.Inventory, Actions.Edit);
    }
}
