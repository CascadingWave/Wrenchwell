using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Round R4, assets: the browser and asset record (AST-02, 04, 05, 06, 07, 11, 12, 15, 16, 18, 26, 29), transfers
/// (AST-17), data-quality items (AST-06, AST-07), edit restrictions (AST-26) and the timeline (AST-03, AST-25).
/// There is no DELETE route for assets anywhere (AST-16 S2). Site scope and edit restrictions are enforced in the
/// services; the markers here name the base permission.
/// </summary>
public static class AssetEndpoints
{
    public static void MapAssets(this RouteGroupBuilder api)
    {
        var assets = api.MapGroup("/assets");
        assets.MapGet("/", async (Guid? locationId, bool? includeBelow, string? search, Guid? classId, string? status, Guid? criticalityLevelId, bool? safetyCritical,
                Guid? siteId, string? packFlag, bool? showRetired, int? page, int? pageSize, string? sort, string? dir, bool? checkedOut, string? attr, AssetQueryService svc,
                CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(new AssetQuery(locationId, includeBelow ?? true, search, classId, status, criticalityLevelId, safetyCritical, siteId, packFlag,
                showRetired ?? false, page ?? 1, pageSize ?? 25, new SortRequest(sort, dir), checkedOut, attr), ct)))
            .Requires(Areas.Assets, Actions.View);
        assets.MapGet("/browse/locations", async (Guid? parentId, AssetQueryService svc, CancellationToken ct) => Results.Ok(await svc.BrowseAsync(parentId, ct)))
            .Requires(Areas.Assets, Actions.View);
        // Run 13b R3 (HR18, HCF-33): one pack flag set or cleared on many assets by a person, with a reason (each asset through the single flag path)
        assets.MapPost("/pack-flags/bulk", async (BulkPackFlagRequest req, PackFlagBulk svc, CancellationToken ct) => Results.Ok(await svc.BulkSetAsync(req, ct)))
            .Requires(Areas.Assets, Actions.Edit).RequiresOperationId();
        assets.MapGet("/lookups", async (AssetQueryService svc, CancellationToken ct) => Results.Ok(await svc.LookupsAsync(ct))).Requires(Areas.Assets, Actions.View);

        // Run 7 R3 ONB-R7-6 (RB-12): the assets CSV in the import template's columns without cost columns, at the caller's export sites, on the
        // ExportPlan steps, streamed (never a buffered file)
        assets.MapGet("/export.csv", async (Guid? siteId, bool? includeRetired, AssetExport svc, CancellationToken ct) =>
            new CsvStreamResult(await svc.ExportAsync(siteId, includeRetired ?? false, ct))).Requires(Areas.Assets, Actions.Export);
        assets.MapPost("/check", async (CreateAsset req, AssetService svc, CancellationToken ct) => Results.Ok(await svc.CheckAsync(req, ct))).Requires(Areas.Assets, Actions.Create);
        assets.MapPost("/", async (CreateAsset req, AssetService svc, CancellationToken ct) =>
        {
            var created = await svc.CreateAsync(req, ct);
            return created.Replayed ? Results.Ok(created) : Results.Created($"/api/v1/assets/{created.Id}", created);
        }).Requires(Areas.Assets, Actions.Create);
        assets.MapGet("/{id:guid}", async (Guid id, HttpContext http, AssetService svc, Wrenchwell.Modules.Reporting.RecordPacketService packets, AssetAccess access,
            HoldStatusReader holds, CancellationToken ct) =>
        {
            var detail = await svc.DetailAsync(id, ct) with { CanRequestPacket = await packets.CanRequestAsync(ct) };
            // Run 9 R5 (PEN-31-AC8, fork K673): a caller without any work order access at the asset's site (the Operator and Driver, the Requester)
            // gets the detail without its cost, rate, value and total fields (omitted from the body, not only hidden on screen)
            var node = !await access.HasForSiteAsync(Areas.WorkOrders, Actions.ViewCosts, detail.SiteId, ct) && !await access.HasForSiteAsync(Areas.WorkOrders, Actions.View, detail.SiteId, ct)
                ? CostFields.Omit(detail)
                : System.Text.Json.JsonSerializer.SerializeToNode(detail, http.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions);
            // Run 9 R7 (PEN-53, T8): the additive hold status fields (a hold hidden from the person reads none)
            if (node is System.Text.Json.Nodes.JsonObject o)
            {
                var (status, asOf) = await holds.ForAssetDetailAsync(id, ct);
                o["holdStatus"] = status;
                o["holdStatusAsOf"] = asOf;
                // Run 12 R4 (SAF-59-AC3): "Initial inspection pending" while an initial-tier inspection is open (records and reminds, S38)
                o["initialInspectionPending"] = await http.RequestServices.GetRequiredService<IReturnToServiceGate>().InitialInspectionPendingAsync(id, ct);
            }

            return Results.Ok(node);
        }).Requires(Areas.Assets, Actions.View);
        assets.MapPut("/{id:guid}", async (Guid id, UpdateAsset req, AssetService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Edit);
        assets.MapPost("/{id:guid}/tag", async (Guid id, ChangeTag req, AssetService svc, CancellationToken ct) => Results.Ok(await svc.ChangeTagAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Edit);
        assets.MapPost("/{id:guid}/status", async (Guid id, ChangeStatus req, AssetService svc, CancellationToken ct) => Results.Ok(await svc.ChangeStatusAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Edit);
        // Run 12 R4 (SAF-60, SAF-61; spec 5): the return-to-service readiness list (required, present and missing tiers; confirmations)
        assets.MapGet("/{id:guid}/return-readiness", async (Guid id, IReturnToServiceGate gate, CancellationToken ct) => Results.Ok(await gate.ReadinessAsync(id, ct)))
            .Requires(Areas.Assets, Actions.View);
        // Run 12 R4 (SAF-59-AC3): a person records an alteration (event asset_altered; the initial-inspection PM follows by data)
        assets.MapPost("/{id:guid}/altered", async (Guid id, RecordAssetAltered req, AssetService svc, CancellationToken ct) => Results.Ok(await svc.RecordAlteredAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Edit);
        assets.MapPost("/{id:guid}/retire", async (Guid id, RetireAsset req, AssetService svc, CancellationToken ct) => Results.Ok(await svc.RetireAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Edit);
        assets.MapPost("/{id:guid}/reactivate", async (Guid id, ReactivateAsset req, AssetService svc, CancellationToken ct) => Results.Ok(await svc.ReactivateAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Edit);
        assets.MapPost("/{id:guid}/dispose", async (Guid id, DisposeAsset req, AssetService svc, CancellationToken ct) => Results.Ok(await svc.DisposeAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Edit);
        // Run 13 R4 (FLT-51-AC6; FL3): a person corrects a disposed vehicle's disposal date with a reason (audited assets.protectedfield.changed)
        assets.MapMethods("/{id:guid}/disposal", ["PATCH"], async (Guid id, CorrectDisposalDate req, AssetService svc, CancellationToken ct) =>
            Results.Ok(await svc.CorrectDisposalDateAsync(id, req, ct))).Requires(Areas.Assets, Actions.Edit);
        // Run 13 R1 (FLT-15 AC1): an on-demand class meter (pack_config meters, by code), once per asset
        assets.MapPost("/{id:guid}/class-meters/{code}", async (Guid id, string code, AssetService svc, CancellationToken ct) => Results.Ok(await svc.AddClassMeterAsync(id, code, ct)))
            .Requires(Areas.Assets, Actions.Edit);
        // Run 13 R1 (FL5, FLT-17): the recorded decisions that clear a clock or an out-of-service blocker before disposal (fleet verbs per site in the service)
        assets.MapGet("/{id:guid}/disposal-decisions", async (Guid id, AssetDisposalService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(id, ct) }))
            .Requires(Areas.Fleet, Actions.View);
        // Run 14 R5 (spec 5, D2, F1419): the route admits an asset viewer; the service decides the class verbs at the asset's site (the class dispose verb,
        // fleet.approve for the fleet classes as before, and for a retire decision also the class retire verb), so a refrigerant coordinator decides
        // retire blockers without a fleet grant and no check is dropped
        assets.MapPost("/{id:guid}/disposal-decisions", async (Guid id, RecordDisposalDecision req, AssetDisposalService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/assets/{id}/disposal-decisions", await svc.RecordAsync(id, req, ct))).Requires(Areas.Assets, Actions.View);
        // Run 14 R5 (REF-58, spec 5): the open retire blockers (open regulated clocks and PM cycles) so the dialog lists them before the click
        assets.MapGet("/{id:guid}/retire-blockers", async (Guid id, AssetDisposalService svc, CancellationToken ct) =>
            Results.Ok(new { blockers = await svc.RetireBlockersAsync(id, ct) })).Requires(Areas.Assets, Actions.View);
        assets.MapPost("/{id:guid}/flags", async (Guid id, SetPackFlag req, AssetService svc, CancellationToken ct) => Results.Ok(await svc.SetPackFlagAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Edit);
        // Run 15 R5 (FDA-05, spec 4.2): an optional body {note}; the note is required (3 to 500) for a reason_required flag
        assets.MapPost("/{id:guid}/flags/{code}/clear", async (Guid id, string code, ClearPackFlag? body, AssetService svc, CancellationToken ct) =>
                Results.Ok(await svc.ClearPackFlagAsync(id, code, body, ct)))
            .Requires(Areas.Assets, Actions.Edit);
        assets.MapPost("/{id:guid}/downtime-rate", async (Guid id, SetDowntimeRate req, AssetService svc, CancellationToken ct) => Results.Ok(await svc.SetDowntimeRateAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Edit);

        // edit restrictions (ref-ast-edit-restrictions): viewing is open to asset viewers, changes need assets.administer
        var restrictions = api.MapGroup("/asset-restrictions");
        restrictions.MapGet("/", async (RestrictionService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).Requires(Areas.Assets, Actions.View);
        restrictions.MapPost("/", async (SaveRestriction req, RestrictionService svc, CancellationToken ct) => Results.Ok(await svc.CreateAsync(req, ct)))
            .Requires(Areas.Assets, Actions.Administer);
        restrictions.MapPut("/{id:guid}/roles", async (Guid id, SetRestrictionRoles req, RestrictionService svc, CancellationToken ct) => Results.Ok(await svc.SetRolesAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Administer);
        restrictions.MapPost("/{id:guid}/deactivate", async (Guid id, DeactivateRestriction req, RestrictionService svc, CancellationToken ct) => Results.Ok(await svc.DeactivateAsync(id, req, ct)))
            .Requires(Areas.Assets, Actions.Administer);

        // transfers (AST-17)
        var transfers = api.MapGroup("/transfers");
        transfers.MapGet("/", async (string? status, Guid? siteId, bool? awaitingMe, Guid? assetId, int? page, int? pageSize, string? sort, string? dir, TransferService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(new TransferQuery(status, siteId, awaitingMe ?? false, assetId, page ?? 1, pageSize ?? 25, new SortRequest(sort, dir)), ct))).Requires(Areas.Transfers, Actions.View);
        transfers.MapPost("/", async (RequestTransfer req, TransferService svc, CancellationToken ct) =>
        {
            var created = await svc.RequestAsync(req, ct);
            return Results.Created($"/api/v1/transfers/{created.Id}", created);
        }).Requires(Areas.Transfers, Actions.Create);
        transfers.MapGet("/{id:guid}", async (Guid id, TransferService svc, CancellationToken ct) => Results.Ok(await svc.DetailAsync(id, ct))).Requires(Areas.Transfers, Actions.View);
        transfers.MapPost("/{id:guid}/approve", async (Guid id, TransferDecision req, TransferService svc, CancellationToken ct) => Results.Ok(await svc.ApproveAsync(id, req, ct)))
            .Requires(Areas.Transfers, Actions.Approve);
        transfers.MapPost("/{id:guid}/reject", async (Guid id, TransferDecision req, TransferService svc, CancellationToken ct) => Results.Ok(await svc.RejectAsync(id, req, ct)))
            .Requires(Areas.Transfers, Actions.Approve);
        transfers.MapPost("/{id:guid}/complete", async (Guid id, TransferDecision req, TransferService svc, CancellationToken ct) => Results.Ok(await svc.CompleteAsync(id, req, ct)))
            .Requires(Areas.Transfers, Actions.Approve);
        transfers.MapPost("/{id:guid}/cancel", async (Guid id, TransferDecision req, TransferService svc, CancellationToken ct) => Results.Ok(await svc.CancelAsync(id, req, ct)))
            .Requires(Areas.Transfers, Actions.View);

        // data quality (scr-ast-dq-list)
        var dq = api.MapGroup("/data-quality");
        dq.MapGet("/", async (string? kind, string? status, int? page, int? pageSize, string? sort, string? dir, DataQualityService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(new DataQualityQuery(kind, status, page ?? 1, pageSize ?? 25, new SortRequest(sort, dir)), ct))).Requires(Areas.DataQuality, Actions.View);
        dq.MapPost("/{id:guid}/acknowledge", async (Guid id, DataQualityAction req, DataQualityService svc, CancellationToken ct) => Results.Ok(await svc.AcknowledgeAsync(id, req, ct)))
            .Requires(Areas.DataQuality, Actions.Edit);
        dq.MapPost("/{id:guid}/resolve", async (Guid id, DataQualityAction req, DataQualityService svc, CancellationToken ct) => Results.Ok(await svc.ResolveAsync(id, req, ct)))
            .Requires(Areas.DataQuality, Actions.Edit);

        // timeline (scr-ast-timeline): read only, no write route exists
        var timeline = api.MapGroup("/timeline");
        timeline.MapGet("/assets/{id:guid}", async (Guid id, string? level, string? basis, string? eventType, DateOnly? from, DateOnly? to, int? page, int? pageSize,
            bool? includeCoupled, TimelineService svc, CancellationToken ct) =>
            Results.Ok(await svc.ForAssetAsync(id, new TimelineRequest(level, basis, eventType, from, to, page ?? 1, pageSize ?? 50, includeCoupled ?? false), ct)))
            .Requires(Areas.Assets, Actions.View);
        timeline.MapGet("/locations/{id:guid}", async (Guid id, string? level, string? basis, string? eventType, DateOnly? from, DateOnly? to, int? page, int? pageSize,
            TimelineService svc, CancellationToken ct) => Results.Ok(await svc.ForLocationAsync(id, new TimelineRequest(level, basis, eventType, from, to, page ?? 1, pageSize ?? 50), ct)))
            .Requires(Areas.Assets, Actions.View);
    }
}
