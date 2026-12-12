using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 12 R1c (S5b, S5c, S22; R1 spec section 5; forks F500, F504): the links and repeating entries of a pack record (pack_records view to
/// read, edit to change; the service decides the site, the pack switch, the person-only gate and the template restriction, 404 with the
/// unknown-id body outside them) and the role templates of the packs on (roles.view to list, roles.administer to instantiate). No DELETE route:
/// a link ends, an entry is withdrawn, a role assignment is revoked.
/// </summary>
public static class SafetyR1cEndpoints
{
    public static void MapSafetyR1c(this RouteGroupBuilder api)
    {
        var pr = api.MapGroup("/pack-records");
        pr.MapGet("/{id:guid}/links", async (Guid id, PackRecordLinkService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(id, ct) }))
            .Requires(Areas.PackRecords, Actions.View).OrRequires(Areas.Refrigerant, Actions.View); // Run 14 R4: a refrigerant record's technician (layout access, service-checked)
        pr.MapPost("/{id:guid}/links", async (Guid id, AddPackRecordLink req, PackRecordLinkService svc, CancellationToken ct) =>
        {
            var r = await svc.AddAsync(id, req, ct);
            return Results.Created($"/api/v1/pack-records/{id}/links/{r.Id}", r);
        }).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId().ReplayCreatedAsOk();
        pr.MapPost("/{id:guid}/links/{linkId:guid}/end", async (Guid id, Guid linkId, EndPackRecordLink req, PackRecordLinkService svc, CancellationToken ct) =>
            Results.Ok(await svc.EndAsync(id, linkId, req, ct))).Requires(Areas.PackRecords, Actions.Edit).RequiresOperationId();
        pr.MapGet("/{id:guid}/entries", async (Guid id, PackRecordEntryService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(id, ct) }))
            .Requires(Areas.PackRecords, Actions.View).OrRequires(Areas.Refrigerant, Actions.View); // Run 14 R4: a refrigerant record's technician (layout access, service-checked)
        pr.MapPost("/{id:guid}/entries", async (Guid id, AddPackRecordEntry req, PackRecordEntryService svc, CancellationToken ct) =>
        {
            var r = await svc.AddAsync(id, req, ct);
            return Results.Created($"/api/v1/pack-records/{id}/entries/{r.Id}", r);
        }).Requires(Areas.PackRecords, Actions.Edit).OrRequires(Areas.Refrigerant, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        pr.MapPatch("/{id:guid}/entries/{entryId:guid}/status", async (Guid id, Guid entryId, ChangePackRecordEntryStatus req, PackRecordEntryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ChangeStatusAsync(id, entryId, req, ct))).Requires(Areas.PackRecords, Actions.Edit).OrRequires(Areas.Refrigerant, Actions.Create);

        var rt = api.MapGroup("/role-templates");
        rt.MapGet("/", async (Guid? siteId, RoleTemplateService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(ct, siteId) }))
            .Requires(Areas.Roles, Actions.View);
        rt.MapPost("/{code}/instances", async (string code, InstantiateRoleTemplate req, RoleTemplateService svc, CancellationToken ct) =>
        {
            var r = await svc.InstantiateAsync(code, req, ct);
            return Results.Created($"/api/v1/roles/{r.RoleId}", r);
        }).Requires(Areas.Roles, Actions.Administer).RequiresOperationId();
    }
}
