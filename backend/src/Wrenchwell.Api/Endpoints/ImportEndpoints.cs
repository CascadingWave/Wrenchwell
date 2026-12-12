using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Imports;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Round R5a, CSV import (AST-08, PLT-31; scr-ast-import-wizard, scr-ast-import-list, scr-ast-import-detail). Starting
/// and running an import needs imports.create plus the template's own permission (checked in the service); undo needs
/// imports.administer (the mockup: only administrators undo). Batches are organization-scoped: another organization's
/// id answers 404 like a missing one.
/// </summary>
public static class ImportEndpoints
{
    public static void MapImports(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/imports");
        g.MapGet("/templates", async (ImportService svc, CancellationToken ct) => Results.Ok(await svc.TemplatesAsync(ct))).Requires(Areas.Imports, Actions.View);
        g.MapGet("/templates/{kind}/csv", async (string kind, HttpContext http, ImportService svc) =>
        {
            var (content, name) = svc.TemplateCsv(kind);
            return Results.File(content, "text/csv", await SandboxWatermark.FileNameAsync(http, name)); // CO-R7-10 (CSE-R6-18)
        }).Requires(Areas.Imports, Actions.View);
        g.MapGet("/", async (string? status, string? kind, int? page, int? pageSize, string? sort, string? dir, ImportService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(new ImportQuery(status, kind, page ?? 1, pageSize ?? 25, new SortRequest(sort, dir)), ct))).Requires(Areas.Imports, Actions.View);
        // UX1 contract A: other people's unfinished imports, for administrators (no rows, no file, no resume)
        g.MapGet("/drafts/others", async (ImportService svc, CancellationToken ct) => Results.Ok(await svc.OtherDraftsAsync(ct))).Requires(Areas.Imports, Actions.Administer).OnAllSites(); // CSE-UX1-02
        g.MapPost("/", async (UploadImport req, ImportService svc, CancellationToken ct) =>
        {
            var (batch, _) = await svc.UploadAsync(req, ct);
            return Results.Created($"/api/v1/imports/{batch.Id}", batch);
        }).Requires(Areas.Imports, Actions.Create);
        g.MapGet("/{id:guid}", async (Guid id, ImportService svc, CancellationToken ct) => Results.Ok(await svc.DetailAsync(id, ct))).Requires(Areas.Imports, Actions.View);
        g.MapGet("/{id:guid}/rows", async (Guid id, string? outcome, int? page, int? pageSize, ImportService svc, CancellationToken ct) =>
            Results.Ok(await svc.RowsAsync(id, outcome, page ?? 1, pageSize ?? 25, ct))).Requires(Areas.Imports, Actions.View);
        g.MapPost("/{id:guid}/dry-run", async (Guid id, RunImport req, ImportService svc, CancellationToken ct) => Results.Ok(await svc.DryRunAsync(id, req, ct)))
            .Requires(Areas.Imports, Actions.Create);
        g.MapPost("/{id:guid}/commit", async (Guid id, RunImport req, ImportService svc, CancellationToken ct) => Results.Ok(await svc.CommitAsync(id, req, ct)))
            .Requires(Areas.Imports, Actions.Create);
        // UX1 contract A: discard an unfinished import (its owner or an imports.administer holder; checked in the service)
        g.MapPost("/{id:guid}/discard", async (Guid id, DiscardImport req, ImportService svc, CancellationToken ct) =>
        {
            await svc.DiscardAsync(id, req, ct);
            return Results.NoContent();
        }).Requires(Areas.Imports, Actions.View);
        g.MapGet("/{id:guid}/undo-check", async (Guid id, ImportService svc, CancellationToken ct) => Results.Ok(await svc.UndoCheckAsync(id, ct)))
            .Requires(Areas.Imports, Actions.View);
        g.MapPost("/{id:guid}/undo", async (Guid id, UndoImport req, ImportService svc, CancellationToken ct) => Results.Ok(await svc.UndoAsync(id, req, ct)))
            .Requires(Areas.Imports, Actions.Administer);
        g.MapGet("/{id:guid}/error-file", async (Guid id, HttpContext http, ImportService svc, CancellationToken ct) =>
        {
            var f = await svc.ErrorFileAsync(id, ct);
            return Results.File(f.Content, "text/csv", await SandboxWatermark.FileNameAsync(http, f.FileName)); // CO-R7-10 (CSE-R6-18): the cells are never altered
        }).Requires(Areas.Imports, Actions.View);
        g.MapGet("/{id:guid}/source-file", async (Guid id, HttpContext http, ImportService svc, CancellationToken ct) =>
        {
            var f = await svc.SourceFileAsync(id, ct);
            return Results.File(f.Content, "text/csv", await SandboxWatermark.FileNameAsync(http, f.FileName)); // CO-R7-10 (CSE-R6-18): the cells are never altered
        }).Requires(Areas.Imports, Actions.View);
    }
}
