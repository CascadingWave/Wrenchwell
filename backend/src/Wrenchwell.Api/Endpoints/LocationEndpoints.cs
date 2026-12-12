using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Catalog;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.Modules.Locations;
using Wrenchwell.Modules.Locations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Round R4 structure: the location tree and its node types (AST-01, PLT-11 AC5), asset classes with default fields,
/// naming convention and class downtime rate (AST-09, AST-06, AST-29), and the criticality scale (AST-10). There are no
/// DELETE routes: locations are closed, classes retired, levels and types made inactive.
/// </summary>
public static class LocationEndpoints
{
    public static void MapLocations(this RouteGroupBuilder api)
    {
        // ---------- location tree (scr-ast-location-list / add / detail) ----------
        var loc = api.MapGroup("/locations");
        loc.MapGet("", async (string? q, Guid? nodeTypeId, bool? includeClosed, int? page, int? pageSize, string? sort, string? dir, LocationService svc, CancellationToken ct) =>
            Results.Ok(await svc.SearchAsync(q, nodeTypeId, includeClosed ?? false, page ?? 1, pageSize ?? 25, new SortRequest(sort, dir), ct))).Requires(Areas.Locations, Actions.View);
        loc.MapGet("/tree", async (Guid? parentId, bool? includeClosed, LocationService svc, CancellationToken ct) =>
            Results.Ok(await svc.TreeAsync(parentId, includeClosed ?? false, ct))).Requires(Areas.Locations, Actions.View);
        loc.MapGet("/{id:guid}", async (Guid id, LocationService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Locations, Actions.View);
        loc.MapGet("/{id:guid}/moves", async (Guid id, LocationService svc, CancellationToken ct) => Results.Ok(await svc.MovesAsync(id, ct))).Requires(Areas.Locations, Actions.View);
        loc.MapPost("", async (LocationInput req, LocationService svc, CancellationToken ct) => Results.Ok(await svc.CreateAsync(req, ct))).Requires(Areas.Locations, Actions.Create);
        loc.MapPut("/{id:guid}", async (Guid id, LocationUpdate req, LocationService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct))).Requires(Areas.Locations, Actions.Edit);
        loc.MapPost("/{id:guid}/move", async (Guid id, MoveLocation req, LocationService svc, CancellationToken ct) => Results.Ok(await svc.MoveAsync(id, req, ct))).Requires(Areas.Locations, Actions.Edit);
        loc.MapPost("/{id:guid}/close", async (Guid id, LocationStatusChange req, LocationService svc, CancellationToken ct) => Results.Ok(await svc.CloseAsync(id, req, ct))).Requires(Areas.Locations, Actions.Close);
        loc.MapPost("/{id:guid}/reopen", async (Guid id, LocationStatusChange req, LocationService svc, CancellationToken ct) => Results.Ok(await svc.ReopenAsync(id, req, ct))).Requires(Areas.Locations, Actions.Close);

        // Run 7 R3 ONB-R7-6 (RB-12): the locations CSV in the import template's columns, on the ExportPlan steps, streamed (never a buffered file)
        loc.MapGet("/export.csv", async (Guid? siteId, bool? includeRetired, LocationExport svc, CancellationToken ct) =>
            new CsvStreamResult(await svc.ExportAsync(siteId, includeRetired ?? false, ct))).Requires(Areas.Locations, Actions.Export);

        // ---------- location node types (ref-ast-location-types) ----------
        var types = api.MapGroup("/location-types");
        types.MapGet("", async (LocationTypeService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).Requires(Areas.Locations, Actions.View);
        types.MapPost("", async (SaveLocationType req, LocationTypeService svc, CancellationToken ct) => Results.Ok(await svc.CreateAsync(req, ct))).Requires(Areas.Locations, Actions.Administer);
        types.MapPut("/{id:guid}", async (Guid id, SaveLocationType req, LocationTypeService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct))).Requires(Areas.Locations, Actions.Administer);
        types.MapPost("/{id:guid}/deactivate", async (Guid id, LocationTypeStatusChange req, LocationTypeService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetActiveAsync(id, false, req, ct))).Requires(Areas.Locations, Actions.Administer);
        types.MapPost("/{id:guid}/activate", async (Guid id, LocationTypeStatusChange req, LocationTypeService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetActiveAsync(id, true, req, ct))).Requires(Areas.Locations, Actions.Administer);

        // ---------- asset classes (scr-ast-class-list / form) ----------
        var classes = api.MapGroup("/asset-classes");
        classes.MapGet("", async (string? q, string? status, int? page, int? pageSize, string? sort, string? dir, AssetClassService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(q, status, page ?? 1, pageSize ?? 25, new SortRequest(sort, dir), ct))).Requires(Areas.AssetClasses, Actions.View);
        classes.MapGet("/selectable", async (AssetClassService svc, CancellationToken ct) => Results.Ok(await svc.ListSelectableAsync(ct))).Requires(Areas.AssetClasses, Actions.View);
        classes.MapGet("/field-options", async (Guid? classId, AssetClassService svc, CancellationToken ct) => Results.Ok(await svc.FieldOptionsAsync(classId, ct))).Requires(Areas.AssetClasses, Actions.View);
        classes.MapGet("/naming-placeholders", async (AssetClassService svc, CancellationToken ct) => Results.Ok(await svc.PlaceholdersAsync(ct))).Requires(Areas.AssetClasses, Actions.View);

        // Run 7 R3 ONB-R7-2 (RB-9): the starter class library (shipped read-only data; reading writes nothing; adding needs asset_classes.create)
        classes.MapGet("/library", async (ClassLibraryService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct))).Requires(Areas.AssetClasses, Actions.View);
        classes.MapPost("/library/add", async (ClassLibraryAddRequest req, ClassLibraryService svc, CancellationToken ct) => Results.Ok(await svc.AddAsync(req, ct)))
            .Requires(Areas.AssetClasses, Actions.Create);

        // Run 7 R3 ONB-R7-6 (RB-12): the asset classes CSV in the import template's columns, on the ExportPlan steps, streamed (never a buffered file)
        classes.MapGet("/export.csv", async (bool? includeRetired, AssetClassExport svc, CancellationToken ct) =>
            new CsvStreamResult(await svc.ExportAsync(includeRetired ?? false, ct))).Requires(Areas.AssetClasses, Actions.Export);
        classes.MapGet("/{id:guid}", async (Guid id, AssetClassService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.AssetClasses, Actions.View);
        classes.MapGet("/{id:guid}/rates", async (Guid id, AssetClassService svc, IDowntimeRates rates, CancellationToken ct) =>
        {
            await svc.GetAsync(id, ct); // 404 for an absent or other-organization class
            return Results.Ok(await rates.ClassRateHistoryAsync(id, ct));
        }).Requires(Areas.AssetClasses, Actions.View);
        classes.MapPost("/{id:guid}/naming-check", async (Guid id, NamingCheckRequest req, AssetClassService svc, INamingConvention naming, CancellationToken ct) =>
        {
            await svc.GetAsync(id, ct);
            return Results.Ok(await naming.SuggestOrCheckAsync(id, new NamingAttributes(req.LocationId, req.Manufacturer, req.Model, req.Sequence), req.Name, ct));
        }).Requires(Areas.AssetClasses, Actions.View);
        classes.MapPost("", async (SaveAssetClass req, AssetClassService svc, CancellationToken ct) => Results.Ok(await svc.CreateAsync(req, ct))).Requires(Areas.AssetClasses, Actions.Create);
        classes.MapPut("/{id:guid}", async (Guid id, SaveAssetClass req, AssetClassService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct))).Requires(Areas.AssetClasses, Actions.Edit);
        classes.MapPost("/{id:guid}/retire", async (Guid id, RetireAssetClass req, AssetClassService svc, CancellationToken ct) => Results.Ok(await svc.RetireAsync(id, req, ct))).Requires(Areas.AssetClasses, Actions.Administer);

        // ---------- criticality scale (ref-ast-criticality): maintained by administrators only (AST-10 AC4) ----------
        var crit = api.MapGroup("/criticality");
        crit.MapGet("", async (CriticalityService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct))).Requires(Areas.AssetClasses, Actions.View);
        crit.MapPost("/levels", async (SaveCriticalityLevel req, CriticalityService svc, CancellationToken ct) => Results.Ok(await svc.AddLevelAsync(req, ct))).Requires(Areas.AssetClasses, Actions.Administer);
        crit.MapPut("/levels/{id:guid}", async (Guid id, SaveCriticalityLevel req, CriticalityService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateLevelAsync(id, req, ct))).Requires(Areas.AssetClasses, Actions.Administer);
        crit.MapPost("/levels/{id:guid}/deactivate", async (Guid id, CriticalityLevelStatusChange req, CriticalityService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetActiveAsync(id, false, req, ct))).Requires(Areas.AssetClasses, Actions.Administer);
        crit.MapPost("/levels/{id:guid}/activate", async (Guid id, CriticalityLevelStatusChange req, CriticalityService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetActiveAsync(id, true, req, ct))).Requires(Areas.AssetClasses, Actions.Administer);
        crit.MapPost("/reorder", async (ReorderCriticalityLevels req, CriticalityService svc, CancellationToken ct) => Results.Ok(await svc.ReorderAsync(req, ct))).Requires(Areas.AssetClasses, Actions.Administer);
    }

    public sealed record NamingCheckRequest(Guid? LocationId, string? Manufacturer, string? Model, long? Sequence, string? Name);
}
