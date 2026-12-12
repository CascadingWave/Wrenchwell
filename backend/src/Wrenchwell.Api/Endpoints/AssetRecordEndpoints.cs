using System.Globalization;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Round R5c, the asset record's sections: documents with revisions (AST-19), warranties (AST-21), parts list
/// (AST-20), cost of ownership (AST-23) and class fields (AST-09 S2). There is no DELETE route for any of them: a
/// document is archived, a correction is a new revision. Uploads are multipart form posts (field "file"); downloads
/// are always attachments with nosniff and a sandboxing CSP, so uploaded content is never rendered inline.
/// </summary>
public static class AssetRecordEndpoints
{
    public static void MapAssetRecords(this RouteGroupBuilder api)
    {
        var assets = api.MapGroup("/assets");
        assets.MapGet("/{id:guid}/documents", async (Guid id, DocumentService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(id, ct)))
            .Requires(Areas.Documents, Actions.View);
        assets.MapPost("/{id:guid}/documents", async (Guid id, HttpRequest http, DocumentService svc, CancellationToken ct) =>
        {
            var (form, upload) = await ReadUploadAsync(http, ct);
            var row = await svc.AddAsync(id, new NewDocument(form["title"], GuidOf(form["categoryValueId"]), form["description"], form["revisionNote"],
                DateOf(form["effectiveDate"], "effectiveDate")), upload, ct);
            return Results.Created($"/api/v1/documents/{row.Id}", row);
        }).Requires(Areas.Documents, Actions.Create);

        assets.MapGet("/{id:guid}/warranties", async (Guid id, WarrantyService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(id, ct)))
            .Requires(Areas.Assets, Actions.View);
        assets.MapPost("/{id:guid}/warranties", async (Guid id, NewWarranty req, WarrantyService svc, CancellationToken ct) =>
        {
            var row = await svc.AddAsync(id, req, ct);
            return Results.Created($"/api/v1/assets/{id}/warranties", row);
        }).Requires(Areas.Assets, Actions.Edit);

        assets.MapGet("/{id:guid}/bom", async (Guid id, BomService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(id, ct)))
            .Requires(Areas.Assets, Actions.View);
        assets.MapPost("/{id:guid}/bom", async (Guid id, NewBomLine req, BomService svc, CancellationToken ct) =>
        {
            var row = await svc.AddAsync(id, req, ct);
            return Results.Created($"/api/v1/assets/{id}/bom", row);
        }).Requires(Areas.Assets, Actions.Edit);
        // Run 5 R1 (INV-06, AST-20, D7): link a parts list line to a catalogue part (or clear it); recomputes derived part criticality
        assets.MapPost("/{id:guid}/bom/{lineId:guid}/link", async (Guid id, Guid lineId, BomLinkRequest req, BomService svc, CancellationToken ct) =>
            Results.Ok(await svc.LinkAsync(id, lineId, req.PartId, ct))).Requires(Areas.Assets, Actions.Edit);

        assets.MapGet("/{id:guid}/cost", async (Guid id, CostOfOwnershipService svc, CancellationToken ct) => Results.Ok(await svc.ComputeAsync(id, ct)))
            .Requires(Areas.Assets, Actions.View);

        assets.MapGet("/class-fields", async (Guid? classId, ClassFieldService svc, CancellationToken ct) =>
            Results.Ok(classId is { } c ? await svc.DefinitionsAsync(c, ct) : throw new ValidationException("classId", "Choose a class.")))
            .Requires(Areas.Assets, Actions.View);
        assets.MapGet("/{id:guid}/custom-fields", async (Guid id, ClassFieldService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Assets, Actions.View);
        assets.MapPut("/{id:guid}/custom-fields", async (Guid id, SaveClassFields req, ClassFieldService svc, CancellationToken ct) => Results.Ok(await svc.SaveAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Edit);

        var docs = api.MapGroup("/documents");
        // Run 9 R4 (PEN-29): the document pick list (documents.view sites; asset class documents when documents.view is held anywhere)
        docs.MapGet("", async (string? q, DocumentPicker svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(q, ct)))
            .Requires(Areas.Documents, Actions.View);
        docs.MapPost("/{id:guid}/revisions", async (Guid id, HttpRequest http, DocumentService svc, CancellationToken ct) =>
        {
            var (form, upload) = await ReadUploadAsync(http, ct);
            var rowVersion = int.TryParse(form["rowVersion"], NumberStyles.None, CultureInfo.InvariantCulture, out var rv) ? rv : (int?)null;
            return Results.Ok(await svc.AddRevisionAsync(id, new NewRevision(form["revisionNote"], DateOf(form["effectiveDate"], "effectiveDate"), rowVersion), upload, ct));
        }).Requires(Areas.Documents, Actions.Edit);
        docs.MapPost("/{id:guid}/archive", async (Guid id, ArchiveDocument req, DocumentService svc, CancellationToken ct) => Results.Ok(await svc.ArchiveAsync(id, req, ct)))
            .Requires(Areas.Documents, Actions.Edit);
        docs.MapGet("/{id:guid}/revisions/{revisionNo:int}/file", async (Guid id, int revisionNo, HttpContext http, DocumentService svc, CancellationToken ct) =>
        {
            var f = await svc.DownloadAsync(id, revisionNo, ct);
            // never rendered inline: attachment, no sniffing, and a sandbox if a browser opens it anyway
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(f.Content, f.ContentType, f.FileName);
        }).Requires(Areas.Documents, Actions.View);
    }

    internal static async Task<(IFormCollection Form, FileUpload Upload)> ReadUploadAsync(HttpRequest http, CancellationToken ct)
    {
        if (!http.HasFormContentType) throw new ValidationException("file", "Send the document as a form upload with a file.");
        var form = await http.ReadFormAsync(ct);
        var file = form.Files.GetFile("file");
        return (form, file is null ? new FileUpload(null, null, Stream.Null) : new FileUpload(file.FileName, file.ContentType, file.OpenReadStream()));
    }

    internal static Guid? GuidOf(string? value) => Guid.TryParse(value, out var g) ? g : null;

    internal static DateOnly? DateOf(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : throw new ValidationException(field, "Enter a date as YYYY-MM-DD.");
    }
}
