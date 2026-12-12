using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Food;
using Wrenchwell.Modules.Food.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 15 R5 (FDA-11, spec Pack D R5 4.7, 5): the Food broken-part routes (a facade over the generic pack record of type food_broken_part).
/// Another organization's id, an asset or record at a site the caller cannot see, and a site where the pack is off (create) answer the same
/// 404 as an unknown id. The create is person-only (403 regulated_action_person_only, audited food.brokenpart.refused) and takes
/// X-Client-Operation-Id; a replay of the client record key answers the record already made (200), a new record 201.
/// </summary>
public static class FoodEndpoints
{
    public static void MapFood(this RouteGroupBuilder api)
    {
        var f = api.MapGroup("/food");
        f.MapPost("/broken-parts", async (RecordBrokenPart body, FoodBrokenPartService svc, CancellationToken ct) =>
        {
            var (view, created) = await svc.RecordAsync(body, ct);
            return created ? Results.Created($"/api/v1/food/broken-parts/{view.Id}", view) : Results.Ok(view);
        }).Requires(Areas.PackRecords, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        f.MapGet("/broken-parts", async (Guid? siteId, FoodBrokenPartService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(siteId, ct) }))
            .Requires(Areas.PackRecords, Actions.View);
        f.MapGet("/broken-parts/{id:guid}", async (Guid id, FoodBrokenPartService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.PackRecords, Actions.View);

        // Run 15 R6 (FDA-15; spec Pack D R6 3.1, 4.2; PD23, F1605 pattern): the protected Food settings (release verification, calibration
        // environment; default off). A person drafts with a reason, ANOTHER administrator approves (PackSiteSettingService: the drafter 409
        // approver_must_differ; a non-person 403); the settings name no verb, so configuration.edit at the site decides.
        f.MapGet("/settings", async (Guid? siteId, Wrenchwell.Modules.Config.PackSiteSettingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(FoodPack.Code, Areas.Food, siteId, ct))).Requires(Areas.Food, Actions.View);
        f.MapPut("/settings/{key}", async (string key, Wrenchwell.Modules.Config.Contracts.DraftPackSetting body, Wrenchwell.Modules.Config.PackSiteSettingService svc,
                CancellationToken ct) => Results.Ok(await svc.DraftAsync(FoodPack.Code, key, body, ct)))
            .Requires(Areas.Configuration, Actions.Edit).RequiresOperationId();
        f.MapPost("/settings/{id:guid}/approve", async (Guid id, Wrenchwell.Modules.Config.PackSiteSettingService svc, CancellationToken ct) => Results.Ok(await svc.ApproveAsync(id, ct)))
            .Requires(Areas.Configuration, Actions.Edit).RequiresOperationId();
        // Run 15 R7 (FDA-36; spec Pack D R7 4.6, 5): the review record of a complete-by-record review task (the role holder at the site; 404 otherwise)
        f.MapPost("/review-tasks/{taskId:guid}/record", async (Guid taskId, FoodReviewService svc, CancellationToken ct) =>
        {
            var answer = await svc.RecordReviewAsync(taskId, ct);
            return answer.Created ? Results.Created($"/api/v1/pack-records/{answer.Id}", answer) : Results.Ok(answer);
        }).Requires(Areas.PackRecords, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();

        // Run 15 R7 (FDA-40, FDA-41; spec 4.7, 4.9, 5): draft from a source after a person confirms, the records opened from a source, and the
        // reclassify of a correction or corrective action (food.reclassify at the record's site, decided by the service after the person-only
        // refusal row, so an API key is refused with its row)
        var pr = api.MapGroup("/pack-records");
        pr.MapPost("/draft-from", async (DraftFromRequest body, PackRecordDraftFromService svc, CancellationToken ct) =>
        {
            var answer = await svc.DraftFromAsync(body, ct);
            return answer.Created ? Results.Created($"/api/v1/pack-records/{answer.Id}", answer) : Results.Ok(answer);
        }).Requires(Areas.PackRecords, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        pr.MapGet("/by-source", async (string? kind, Guid? id, PackRecordDraftFromService svc, CancellationToken ct) => Results.Ok(new { items = await svc.BySourceAsync(kind, id, ct) }))
            .Requires(Areas.PackRecords, Actions.View);
        // Run 16 R5 (FX16-46): what a source offers to draft (the draft-from rule, read only; the unknown-id 404 outside the caller's view sites)
        pr.MapGet("/offers", async (string? kind, Guid? id, PackRecordDraftFromService svc, CancellationToken ct) => Results.Ok(new { items = await svc.OffersAsync(kind, id, ct) }))
            .Requires(Areas.PackRecords, Actions.View);
        pr.MapPost("/{id:guid}/reclassify", async (Guid id, ReclassifyRequest body, PackRecordReclassifyService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReclassifyAsync(id, body, ct))).Requires(Areas.PackRecords, Actions.View).RequiresOperationId();

        // Run 15 R8 (FDA-55; spec Pack D R8 4.7, 5): the floor list (one read composition). The route needs a signed-in user who sees assets; the
        // service decides food.view AT the site (and Food on there), so a caller without it, an unknown site and a foreign site answer the SAME
        // unknown-site 404 (a route-level food.view check would answer 403 to a user who holds it nowhere, an existence oracle)
        f.MapGet("/floor", async (Guid? siteId, FoodFloorService svc, CancellationToken ct) => Results.Ok(await svc.FloorAsync(siteId, ct)))
            .Requires(Areas.Assets, Actions.View);

        f.MapPost("/settings/{id:guid}/withdraw", async (Guid id, Wrenchwell.Modules.Config.Contracts.WithdrawPackSetting? body, Wrenchwell.Modules.Config.PackSiteSettingService svc,
                CancellationToken ct) => Results.Ok(await svc.WithdrawAsync(id, body, ct))).Requires(Areas.Configuration, Actions.Edit).RequiresOperationId();
    }
}
