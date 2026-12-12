using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 13 R1 (FLT-12, spec R1 section 6): the Fleet routes. GET /fleet/vehicles lists the assets of the pack class "vehicle" (the class item
/// code is content data of the Fleet pack, named here at the route only: core services stay pack-neutral) at the caller's fleet.view sites.
/// Run 13 R2 (FLT-23 to FLT-31, FLT-33, FLT-56 AC4; FL8; contract 3, 7): the DVIR routes (the five driver routes are checklists.execute: the
/// Operator and Driver role is never widened; the shop list pack_records.view; the certifications pack_records.sign plus the certifier template)
/// and the protected Fleet settings (fleet.view to read, fleet.administer to draft, approve and withdraw). Every refusal of another
/// organization, another site or a pack that is off answers the unknown 404.
/// </summary>
public static class FleetEndpoints
{
    private const string VehicleClassCode = "vehicle";

    /// <summary>The pack whose settings the /fleet/settings routes serve (named here at the route only).</summary>
    private const string FleetPackCode = "fleet";

    public static void MapFleet(this RouteGroupBuilder api)
    {
        var fleet = api.MapGroup("/fleet");
        // Run 13 R4 (FLT-51-AC1): status=disposed lists the disposed vehicles (their files stay reachable); without it the live ones as before
        fleet.MapGet("/vehicles", async (Guid? siteId, string? status, PackClassAssetList svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(VehicleClassCode, Areas.Fleet, Actions.View, siteId, ct, disposed: status == "disposed") })).Requires(Areas.Fleet, Actions.View);
        // Run 13 R1 (FLT-12, 13; spec R1 section 6): the class rules a form applies (required fields and conditions, protected fields, meters); null for a core class
        api.MapGet("/asset-classes/{id:guid}/pack-config", async (Guid id, Wrenchwell.Modules.Assets.IAssetStructureReader structure, PackClassAssetList lists, CancellationToken ct) =>
        {
            var c = await structure.ClassAsync(id, ct) ?? throw new Wrenchwell.SharedKernel.NotFoundException("Asset class");
            var cfg = Wrenchwell.Modules.Assets.Contracts.ClassPackConfig.Parse(c.PackConfig);
            // the active values of the class's disposal reason list (a disposer has no configuration.view)
            var reasons = cfg?.DisposalReasonList is { } list ? await lists.ListValuesAsync(list, ct) : [];
            return Results.Ok(new { classId = c.Id, packConfig = c.PackConfig is { } j ? System.Text.Json.Nodes.JsonNode.Parse(j) : null, disposalReasons = reasons });
        }).Requires(Areas.Assets, Actions.View);

        // ------------------------------------------------------------------ DVIR: the driver routes (checklists.execute, FL8)
        fleet.MapGet("/dvir/start/{assetId:guid}", async (Guid assetId, FleetDriverService svc, CancellationToken ct) => Results.Ok(await svc.StartAsync(assetId, ct)))
            .Requires(Areas.Checklists, Actions.Execute);
        fleet.MapPost("/dvir", async (PostDvir body, FleetDriverService svc, CancellationToken ct) =>
            {
                var r = await svc.PostAsync(body, ct);
                return Results.Created($"/api/v1/fleet/dvir/{r.Id}", r);
            }).Requires(Areas.Checklists, Actions.Execute).RequiresOperationId().ReplayCreatedAsOk();
        fleet.MapGet("/dvir/mine", async (Guid? siteId, DateOnly? date, HttpRequest req, FleetDriverService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.MineAsync(siteId, date, [.. req.Query.Keys], ct) })).Requires(Areas.Checklists, Actions.Execute);
        fleet.MapGet("/dvir/{id:guid}", async (Guid id, FleetDriverService svc, CancellationToken ct) => Results.Ok(await svc.ReportAsync(id, ct)))
            .Requires(Areas.Checklists, Actions.Execute);
        fleet.MapPost("/dvir/{id:guid}/reviews", async (Guid id, PostDvirReview body, FleetDriverService svc, CancellationToken ct) =>
            {
                var r = await svc.ReviewAsync(id, body, ct);
                return Results.Created($"/api/v1/fleet/dvir/{id}", r);
            }).Requires(Areas.Checklists, Actions.Execute).RequiresOperationId().ReplayCreatedAsOk();

        // ------------------------------------------------------------------ DVIR: the shop routes
        fleet.MapGet("/dvir", async (Guid? siteId, bool? lateEntry, FleetDriverService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ShopListAsync(siteId, lateEntry, ct) })).Requires(Areas.PackRecords, Actions.View);
        fleet.MapPost("/dvir/{id:guid}/certifications", async (Guid id, PostDvirCertification body, FleetDriverService svc, CancellationToken ct) =>
            {
                var r = await svc.CertifyAsync(id, body, ct);
                return Results.Created($"/api/v1/fleet/dvir/{id}", r);
            }).Requires(Areas.PackRecords, Actions.Sign).RequiresOperationId().ReplayCreatedAsOk();

        // ------------------------------------------------------------------ settings (contract 3, FLT-25, FLT-56 AC4)
        fleet.MapGet("/settings", async (Guid? siteId, PackSiteSettingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(FleetPackCode, Areas.Fleet, siteId, ct))).Requires(Areas.Fleet, Actions.View);
        fleet.MapPut("/settings/{key}", async (string key, DraftPackSetting body, PackSiteSettingService svc, CancellationToken ct) =>
            Results.Ok(await svc.DraftAsync(FleetPackCode, key, body, ct))).Requires(Areas.Fleet, Actions.Administer);
        fleet.MapPost("/settings/{id:guid}/approve", async (Guid id, PackSiteSettingService svc, CancellationToken ct) => Results.Ok(await svc.ApproveAsync(id, ct)))
            .Requires(Areas.Fleet, Actions.Administer);
        fleet.MapPost("/settings/{id:guid}/withdraw", async (Guid id, WithdrawPackSetting? body, PackSiteSettingService svc, CancellationToken ct) =>
            Results.Ok(await svc.WithdrawAsync(id, body, ct))).Requires(Areas.Fleet, Actions.Administer);
    }
}
