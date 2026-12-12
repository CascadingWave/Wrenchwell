using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Meters;
using Wrenchwell.Modules.Meters.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Round R5, meters (AST-22, PLT-34): meters on an asset, readings by manual entry and by API, reasons and corrections,
/// the readings history and its daily aggregates. There is no DELETE route: a meter is retired, a reading is superseded.
/// The machine endpoint POST /meter-readings takes a batch and answers every reading accepted, duplicate or rejected.
/// Machine clients authenticate with a service-account API key in the X-Api-Key header (PLT-20, round R6c) whose scope
/// holds meters.create; a signed-in person with meters.create may use the same endpoint.
/// Site scope is enforced in the services; the markers here name the base permission.
/// </summary>
public static class MeterEndpoints
{
    public static void MapMeters(this RouteGroupBuilder api)
    {
        api.MapGet("/meters/lookups", async (MeterService svc, CancellationToken ct) => Results.Ok(await svc.LookupsAsync(ct))).Requires(Areas.Meters, Actions.View);
        api.MapGet("/assets/{assetId:guid}/meters", async (Guid assetId, MeterService svc, CancellationToken ct) => Results.Ok(await svc.ForAssetAsync(assetId, ct)))
            .Requires(Areas.Meters, Actions.View);
        api.MapPost("/assets/{assetId:guid}/meters", async (Guid assetId, CreateMeter req, MeterService svc, CancellationToken ct) =>
        {
            var created = await svc.CreateAsync(assetId, req, ct);
            return Results.Created($"/api/v1/meters/{created.Id}", created);
        }).Requires(Areas.Meters, Actions.Edit);

        var meters = api.MapGroup("/meters");
        meters.MapGet("/{id:guid}", async (Guid id, MeterService svc, CancellationToken ct) => Results.Ok(await svc.DetailAsync(id, ct))).Requires(Areas.Meters, Actions.View);
        meters.MapPut("/{id:guid}", async (Guid id, UpdateMeter req, MeterService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct)))
            .Requires(Areas.Meters, Actions.Edit);
        meters.MapPost("/{id:guid}/retire", async (Guid id, RetireMeter req, MeterService svc, CancellationToken ct) => Results.Ok(await svc.RetireAsync(id, req, ct)))
            .Requires(Areas.Meters, Actions.Edit);
        meters.MapPost("/{id:guid}/replace", async (Guid id, ReplaceMeter req, MeterService svc, CancellationToken ct) => Results.Ok(await svc.ReplaceAsync(id, req, ct)))
            .Requires(Areas.Meters, Actions.Edit);
        meters.MapGet("/{id:guid}/readings", async (Guid id, DateOnly? from, DateOnly? to, int? page, int? pageSize, string? sort, string? dir, MeterHistoryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReadingsAsync(id, new ReadingQuery(from, to, page ?? 1, pageSize ?? 50, new SortRequest(sort, dir)), ct))).Requires(Areas.Meters, Actions.View);
        meters.MapGet("/{id:guid}/daily", async (Guid id, DateOnly? from, DateOnly? to, int? page, int? pageSize, string? sort, string? dir, MeterHistoryService svc, CancellationToken ct) =>
            Results.Ok(await svc.DailyAsync(id, new ReadingQuery(from, to, page ?? 1, pageSize ?? 31, new SortRequest(sort, dir)), ct))).Requires(Areas.Meters, Actions.View);
        meters.MapPost("/{id:guid}/readings", async (Guid id, RecordReading req, MeterReadingService svc, CancellationToken ct) =>
        {
            var result = await svc.RecordAsync(id, req, MeterSources.Manual, ct);
            return result.Outcome == ReadingOutcomes.Duplicate ? Results.Ok(result) : Results.Created($"/api/v1/meters/{id}/readings", result);
        }).Requires(Areas.Meters, Actions.Create);

        var readings = api.MapGroup("/meter-readings");
        readings.MapPost("/", async (BatchReadings req, MeterReadingService svc, CancellationToken ct) => Results.Ok(await svc.BatchAsync(req, ct)))
            .Requires(Areas.Meters, Actions.Create);
        readings.MapPost("/{id:guid}/resolve", async (Guid id, ResolveReading req, MeterReadingService svc, CancellationToken ct) => Results.Ok(await svc.ResolveAsync(id, req, ct)))
            .Requires(Areas.Meters, Actions.Edit);
        readings.MapPost("/{id:guid}/correct", async (Guid id, CorrectReading req, MeterReadingService svc, CancellationToken ct) => Results.Ok(await svc.CorrectAsync(id, req, ct)))
            .Requires(Areas.Meters, Actions.Edit);
    }
}
