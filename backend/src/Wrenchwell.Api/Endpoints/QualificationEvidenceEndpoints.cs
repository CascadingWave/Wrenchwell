using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// C-03 (PLT-18, Identity addendum 4.1): the evidence file of a qualification, always sent as multipart form field
/// "file" (never in a URL). Create and update of a qualification accept either the JSON body (unchanged) or multipart
/// with the JSON in form field "data" and an optional "file", so a new qualification can carry its evidence in one
/// request. Removing the evidence is a POST: DELETE on a record is refused by design (DeleteGuardMiddleware).
/// Files are not scanned for malware in Run 2 (documented limit); downloads are attachments with nosniff and sandbox.
/// </summary>
public static class QualificationEvidenceEndpoints
{
    public static void MapQualificationEvidence(this RouteGroupBuilder api)
    {
        api.MapPost("/users/{id:guid}/qualifications", async (Guid id, HttpContext http, QualificationService svc, CancellationToken ct) =>
        {
            var (req, file) = await ReadAsync(http, ct);
            return Results.Created((string?)null, new { id = await svc.AddAsync(id, req, file, ct) });
        }).Requires(Areas.Qualifications, Actions.Create).Accepts<SaveQualification>("application/json", "multipart/form-data");

        api.MapPut("/qualifications/{id:guid}", async (Guid id, HttpContext http, QualificationService svc, CancellationToken ct) =>
        {
            var (req, file) = await ReadAsync(http, ct);
            var current = await svc.UpdateAsync(id, req, file, ct); // Run 12 R1d (SAF-34-AC2): a role change answers the new training record
            return Results.Ok(await svc.GetAsync(current, ct));
        }).Requires(Areas.Qualifications, Actions.Edit).Accepts<SaveQualification>("application/json", "multipart/form-data");

        var evidence = api.MapGroup("/users/{userId:guid}/qualifications/{id:guid}/evidence");
        evidence.MapPost("/", async (Guid userId, Guid id, HttpContext http, QualificationService svc, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType) throw new ValidationException("file", "Send the evidence as a form upload with a file.");
            var form = await http.Request.ReadFormAsync(ct);
            var f = form.Files.GetFile("file");
            var upload = f is null ? new FileUpload(null, null, Stream.Null) : new FileUpload(f.FileName, f.ContentType, f.OpenReadStream());
            int? rowVersion = int.TryParse(form["rowVersion"].ToString(), out var rv) ? rv : null;
            return Results.Ok(await svc.AttachEvidenceAsync(userId, id, upload, rowVersion, ct));
        }).Requires(Areas.Qualifications, Actions.Edit);

        evidence.MapPost("/remove", async (Guid userId, Guid id, EvidenceRemoveRequest req, QualificationService svc, CancellationToken ct) =>
            Results.Ok(await svc.RemoveEvidenceAsync(userId, id, req.RowVersion, ct))).Requires(Areas.Qualifications, Actions.Edit);

        evidence.MapGet("/", async (Guid userId, Guid id, HttpContext http, QualificationService svc, CancellationToken ct) =>
        {
            var (name, type, content) = await svc.DownloadEvidenceAsync(userId, id, ct);
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(content, type, name);
        }).Requires(Areas.Qualifications, Actions.View);
    }

    /// <summary>The qualification fields from JSON, or from multipart (field "data" plus an optional "file").</summary>
    private static async Task<(SaveQualification Req, FileUpload? File)> ReadAsync(HttpContext http, CancellationToken ct)
    {
        var json = http.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        if (!http.Request.HasFormContentType)
        {
            var body = await http.Request.ReadFromJsonAsync<SaveQualification>(json, ct);
            return (body ?? throw new ValidationException("body", "Send the qualification."), null);
        }

        var form = await http.Request.ReadFormAsync(ct);
        SaveQualification? req;
        try
        {
            req = JsonSerializer.Deserialize<SaveQualification>(form["data"].ToString(), json);
        }
        catch (JsonException)
        {
            req = null;
        }

        if (req is null) throw new ValidationException("data", "Send the qualification fields as JSON in the form field \"data\".");
        var f = form.Files.GetFile("file");
        return (req, f is null ? null : new FileUpload(f.FileName, f.ContentType, f.OpenReadStream()));
    }
}
