using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 4 R2: PM schedules (PMS-01, 02, 03, 07, 09, 13, 14, 15; Functional Spec PM v1 sections 6, 7, 9, 10). Area scheduling; the markers name the
/// base verb; the service applies site scope (404 outside every caller site), the verb at every target site for changes, the separation of
/// duties of approvals and the state table (409 pm_invalid_transition). No DELETE route: a PM is retired, a trigger made inactive.
/// </summary>
public static class PmEndpoints
{
    public static void MapPm(this RouteGroupBuilder api)
    {
        // R5 (K88): the optional kind filter (the Routes tab lists kind=route)
        api.MapGet("/scheduling/pm", async (string? state, string? q, bool? regulated, string? kind, IPmScheduleService svc, CancellationToken ct) =>
            Results.Ok(new { items = (await svc.ListAsync(state, q, regulated, ct)).Where(s => string.IsNullOrWhiteSpace(kind) || s.Kind == kind.Trim()).ToList() }))
            .Requires(Areas.Scheduling, Actions.View);
        api.MapPost("/scheduling/pm", async (CreatePmSchedule req, IPmScheduleService svc, CancellationToken ct) =>
        {
            var pm = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/scheduling/pm/{pm.Id}", pm);
        }).Requires(Areas.Scheduling, Actions.Create);
        api.MapPost("/scheduling/pm/preview", async (PmPreviewRequest req, IPmScheduleService svc, CancellationToken ct) => Results.Ok(await svc.PreviewAsync(req, ct)))
            .Requires(Areas.Scheduling, Actions.View);
        api.MapGet("/scheduling/pm/proposals", async (string? state, IPmScheduleService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ProposalsAsync(state, ct) })).Requires(Areas.Scheduling, Actions.View);
        api.MapGet("/scheduling/pm/proposals/{proposalId:guid}", async (Guid proposalId, IPmScheduleService svc, CancellationToken ct) =>
            Results.Ok(await svc.ProposalAsync(proposalId, ct))).Requires(Areas.Scheduling, Actions.View);
        api.MapPost("/scheduling/pm/proposals/{proposalId:guid}/decide", async (Guid proposalId, DecidePmChange req, IPmScheduleService svc, CancellationToken ct) =>
            Results.Ok(await svc.DecideAsync(proposalId, req, ct))).Requires(Areas.Scheduling, Actions.Approve);
        api.MapPost("/scheduling/pm/proposals/{proposalId:guid}/withdraw", async (Guid proposalId, IPmScheduleService svc, CancellationToken ct) =>
            Results.Ok(await svc.WithdrawAsync(proposalId, ct))).Requires(Areas.Scheduling, Actions.Edit);
        api.MapGet("/scheduling/pm/{id:guid}", async (Guid id, IPmScheduleService svc, Wrenchwell.Modules.Reporting.RecordPacketService packets, CancellationToken ct) =>
            Results.Ok(await svc.GetAsync(id, ct) with { CanRequestPacket = await packets.CanRequestAsync(ct) })) // K330
            .Requires(Areas.Scheduling, Actions.View);
        api.MapPut("/scheduling/pm/{id:guid}", async (Guid id, UpdatePmSchedule req, IPmScheduleService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Edit);
        api.MapPost("/scheduling/pm/{id:guid}/activate", async (Guid id, ActivatePmSchedule req, IPmScheduleService svc, CancellationToken ct) =>
            Results.Ok(await svc.ActivateAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Edit);
        api.MapPost("/scheduling/pm/{id:guid}/proposals", async (Guid id, ProposePmChange req, IPmScheduleService svc, CancellationToken ct) =>
        {
            var p = await svc.ProposeAsync(id, req, ct);
            return Results.Created($"/api/v1/scheduling/pm/proposals/{p.Id}", p);
        }).Requires(Areas.Scheduling, Actions.Edit);
        api.MapPost("/scheduling/pm/{id:guid}/suspend", async (Guid id, SuspendPmSchedule req, IPmScheduleService svc, CancellationToken ct) =>
            Results.Ok(await svc.SuspendAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Suspend);
        api.MapPost("/scheduling/pm/{id:guid}/resume", async (Guid id, ResumePmSchedule req, IPmScheduleService svc, CancellationToken ct) =>
            Results.Ok(await svc.ResumeAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Suspend);
        api.MapGet("/scheduling/pm/{id:guid}/retire-check", async (Guid id, IPmScheduleService svc, CancellationToken ct) => Results.Ok(await svc.RetireCheckAsync(id, ct)))
            .Requires(Areas.Scheduling, Actions.Administer);
        api.MapPost("/scheduling/pm/{id:guid}/retire", async (Guid id, RetirePmSchedule req, IPmScheduleService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireAsync(id, req, ct))).Requires(Areas.Scheduling, Actions.Administer);
        // Run 4 R3: generation, skip, look-ahead, cycle facts, KPI definitions, worker status (route contract of the R3 brief)
        api.MapPost("/scheduling/pm/instances/{instanceId:guid}/generate", async (Guid instanceId, IPmGenerator svc, CancellationToken ct) =>
            Results.Ok(await svc.GenerateNowAsync(instanceId, ct))).Requires(Areas.Scheduling, Actions.Generate);
        api.MapPost("/scheduling/pm/instances/{instanceId:guid}/skip", async (Guid instanceId, SkipPmCycle req, IPmGenerator svc, CancellationToken ct) =>
            Results.Ok(await svc.SkipAsync(instanceId, req, ct))).Requires(Areas.Scheduling, Actions.Edit);
        api.MapPost("/scheduling/pm/instances/{instanceId:guid}/skip/decide", async (Guid instanceId, DecidePmSkip req, IPmGenerator svc, CancellationToken ct) =>
            Results.Ok(await svc.DecideSkipAsync(instanceId, req, ct))).Requires(Areas.Scheduling, Actions.Approve);
        api.MapGet("/scheduling/pm/lookahead", async (int? days, IPmGenerator svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.LookaheadAsync(days ?? 0, ct) })).Requires(Areas.Scheduling, Actions.View);
        api.MapGet("/scheduling/pm/cycles", async (Guid? pmScheduleId, DateOnly? from, DateOnly? to, string? outcome, IPmGenerator svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.FactsAsync(pmScheduleId, from, to, outcome, ct) })).Requires(Areas.Scheduling, Actions.View);
        api.MapGet("/scheduling/pm/kpi-definitions", async (IPmGenerator svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.KpiDefinitionsAsync(ct) })).Requires(Areas.Scheduling, Actions.View);
        api.MapPost("/scheduling/pm/kpi-definitions", async (SavePmKpiDefinition req, IPmGenerator svc, CancellationToken ct) =>
        {
            var saved = await svc.SaveKpiDefinitionAsync(req, ct);
            return Results.Created("/api/v1/scheduling/pm/kpi-definitions", saved);
        }).Requires(Areas.Scheduling, Actions.Administer);
        api.MapGet("/scheduling/pm/worker-status", async (IPmGenerator svc, CancellationToken ct) => Results.Ok(await svc.WorkerStatusAsync(ct)))
            .Requires(Areas.Scheduling, Actions.View);
        api.MapGet("/scheduling/assets/{assetId:guid}/pm", async (Guid assetId, IPmScheduleService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ForAssetAsync(assetId, ct) })).Requires(Areas.Scheduling, Actions.View);

        // Run 4 R4: skipped task group (K53), meter forecast (K58), parts forecast (K60), CSV export, template and import (K61, K63)
        api.MapPost("/scheduling/pm/cycles/{cycleId:guid}/skip-group", async (Guid cycleId, SkipPmCycle req, IPmPlanning svc, CancellationToken ct) =>
            Results.Ok(await svc.SkipGroupAsync(cycleId, req, ct))).Requires(Areas.Scheduling, Actions.Edit);
        api.MapGet("/scheduling/pm/{id:guid}/meter-forecast", async (Guid id, IPmPlanning svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.MeterForecastAsync(id, ct) })).Requires(Areas.Scheduling, Actions.View);
        api.MapGet("/scheduling/pm/parts-forecast", async (int? days, IPmPlanning svc, CancellationToken ct) =>
            Results.Ok(await svc.PartsForecastAsync(days ?? 0, ct))).Requires(Areas.Scheduling, Actions.View);
        api.MapGet("/scheduling/pm/export", async (string? state, string? q, bool? regulated, HttpContext http, IPmImportExport svc, CancellationToken ct) =>
        {
            var f = await svc.ExportAsync(state, q, regulated, ct);
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "private, no-store";
            return new CsvStreamResult(f.File, "text/csv");
        }).Requires(Areas.Scheduling, Actions.Export);
        api.MapGet("/scheduling/pm/import/template", (IPmImportExport svc) =>
        {
            var f = svc.Template();
            return new CsvStreamResult(f.File, "text/csv");
        }).Requires(Areas.Scheduling, Actions.View);
        api.MapPost("/scheduling/pm/import/preview", async (HttpContext http, IPmImportExport svc, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType) throw new ValidationException("file", "Send the CSV file as a form upload.");
            IFormCollection form;
            try
            {
                form = await http.Request.ReadFormAsync(ct);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                throw new ValidationException("file", "Send the CSV file as a form upload.");
            }

            var f = form.Files.GetFile("file") ?? throw new ValidationException("file", "Choose the CSV file.");
            using var buffer = new MemoryStream();
            await using (var stream = f.OpenReadStream()) await stream.CopyToAsync(buffer, ct);
            return Results.Ok(await svc.PreviewAsync(f.FileName, buffer.ToArray(), ct));
        }).Requires(Areas.Scheduling, Actions.Create);
        api.MapPost("/scheduling/pm/import/{batchId:guid}/commit", async (Guid batchId, IPmImportExport svc, CancellationToken ct) =>
            Results.Ok(await svc.CommitAsync(batchId, ct))).Requires(Areas.Scheduling, Actions.Create);
        // Run 7 ONB-R7-7 (RB-18): the failed rows of the caller's own preview (scheduling.create, as the preview); the stored bytes, never altered
        api.MapGet("/scheduling/pm/import/{batchId:guid}/error-file", async (Guid batchId, HttpContext http, IPmImportExport svc, CancellationToken ct) =>
        {
            var f = await svc.ErrorFileAsync(batchId, ct);
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(f.Content, "text/csv", await SandboxWatermark.FileNameAsync(http, f.FileName));
        }).Requires(Areas.Scheduling, Actions.Create);
    }
}
