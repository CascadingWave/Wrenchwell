using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 12 R1d (SAF-16, SAF-17, SAF-19 to SAF-22, SAF-34, SAF-35; R1 spec section 5; forks F515 to F519, F540, F602 to F612): the procedure
/// library (documents.create and pack_records.create at the site to write, documents.view to read; the service decides the site and the
/// person-only guard), the revision print page and PDF export (documents.view), the no-procedure list (assets.view), the retraining tasks
/// (qualifications.view to read, pack_records.create to enter, qualifications.create to complete or cancel), the training record page and the
/// authorized-employee warning report (qualifications.view). Another site's or organization's id answers the unknown-id 404. No DELETE route.
/// </summary>
public static class SafetyR1dEndpoints
{
    public static void MapSafetyR1d(this RouteGroupBuilder api)
    {
        // ---------------------------------------------------------------- procedures (P1)
        var procedures = api.MapGroup("/procedures");
        procedures.MapPost("", async (HttpContext http, ProcedureService svc, CancellationToken ct) =>
        {
            var (req, file) = await ReadProcedureAsync(http, ct);
            var made = await svc.CreateAsync(req, file, ct);
            return Results.Created($"/api/v1/procedures/{made.Id}", made);
        }).Requires(Areas.Documents, Actions.Create).ReplayCreatedAsOk().Accepts<CreateProcedure>("application/json", "multipart/form-data");
        procedures.MapGet("", async (ProcedureService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(ct) }))
            .Requires(Areas.Documents, Actions.View);
        procedures.MapGet("/{id:guid}", async (Guid id, DateOnly? on, ProcedureService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct, on))) // Run 13b R4 (HCF-34): ?on=
            .Requires(Areas.Documents, Actions.View);
        procedures.MapPost("/{id:guid}/revisions", async (Guid id, NewProcedureRevision req, ProcedureService svc, CancellationToken ct) =>
        {
            var made = await svc.CreateRevisionAsync(id, req, ct);
            return Results.Created($"/api/v1/procedures/{id}", made);
        }).Requires(Areas.Documents, Actions.Edit).ReplayCreatedAsOk();

        // ---------------------------------------------------------------- point of work (P7)
        api.MapGet("/documents/{id:guid}/revisions/{n:int}/print", async (Guid id, int n, Guid? workOrderId, ProcedureService svc, CancellationToken ct) =>
            Results.Ok(await svc.PrintAsync(id, n, workOrderId, ct))).Requires(Areas.Documents, Actions.View);
        api.MapGet("/documents/{id:guid}/revisions/{n:int}/export", async (Guid id, int n, ProcedureService svc, CancellationToken ct) =>
        {
            var (name, content) = await svc.ExportAsync(id, n, ct);
            return new DocumentFileResult(content, "application/pdf", name); // CO-R6-6 / CO-R7-10: watermarked file name (SandboxWatermark.FileNameAsync), nosniff, no-store
        }).Requires(Areas.Documents, Actions.View);

        // ---------------------------------------------------------------- no-procedure list (P4)
        api.MapGet("/assets/no-procedure", async (Guid? siteId, NoProcedureService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(siteId, ct)))
            .Requires(Areas.Assets, Actions.View);

        // ---------------------------------------------------------------- retraining tasks (P6)
        var tasks = api.MapGroup("/retraining-tasks");
        tasks.MapGet("", async (Guid? documentId, ProcedureRetrainingService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(documentId, ct) }))
            .Requires(Areas.Qualifications, Actions.View);
        tasks.MapPost("", async (CreateRetrainingTasks req, ProcedureRetrainingService svc, CancellationToken ct) =>
            Results.Created("/api/v1/retraining-tasks", new { items = await svc.CreateAsync(req, ct) })).Requires(Areas.PackRecords, Actions.Create).ReplayCreatedAsOk();
        tasks.MapPost("/{id:guid}/complete", async (Guid id, CompleteRetrainingTask req, ProcedureRetrainingService svc, CancellationToken ct) =>
            Results.Ok(await svc.CompleteAsync(id, req, ct))).Requires(Areas.Qualifications, Actions.Create);
        tasks.MapPost("/{id:guid}/cancel", async (Guid id, CancelRetrainingTask req, ProcedureRetrainingService svc, CancellationToken ct) =>
            Results.Ok(await svc.CancelAsync(id, req, ct))).Requires(Areas.Qualifications, Actions.Create);

        // ---------------------------------------------------------------- training records and warnings (P8, P9)
        api.MapGet("/qualifications/{id:guid}/certificate", async (Guid id, QualificationService svc, CancellationToken ct) => Results.Ok(await svc.CertificateAsync(id, ct)))
            .Requires(Areas.Qualifications, Actions.View);
        api.MapGet("/qualifications/warnings", async (Guid? siteId, DateOnly? from, DateOnly? to, QualificationWarningReport svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(siteId, from, to, ct) })).Requires(Areas.Qualifications, Actions.View);
    }

    /// <summary>The procedure fields from JSON, or from multipart (the same fields as form values plus the file part "file", the attached form).</summary>
    private static async Task<(CreateProcedure Req, FileUpload? File)> ReadProcedureAsync(HttpContext http, CancellationToken ct)
    {
        if (!http.Request.HasFormContentType)
        {
            var json = http.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
            CreateProcedure? body;
            try
            {
                body = await http.Request.ReadFromJsonAsync<CreateProcedure>(json, ct);
            }
            catch (JsonException)
            {
                throw new ValidationException("body", "Send the procedure as JSON.");
            }

            return (body ?? throw new ValidationException("body", "Send the procedure."), null);
        }

        var form = await http.Request.ReadFormAsync(ct);
        var f = form.Files.GetFile("file");
        var req = new CreateProcedure(form["title"], form["identifier"], form["kind"], form["form"], AssetRecordEndpoints.GuidOf(form["siteId"]), form["intendedUse"]);
        return (req, f is null ? null : new FileUpload(f.FileName, f.ContentType, f.OpenReadStream()));
    }
}
