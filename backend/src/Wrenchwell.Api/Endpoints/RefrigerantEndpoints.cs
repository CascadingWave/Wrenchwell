using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Refrigerant;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 14 R1 (REF-01 to REF-10; spec R1 4.2): the refrigerant routes. Every read and write resolves its ids under RLS and the refrigerant site
/// grant: another organization's id, an id outside the caller's sites and a site where the pack is off answer the same 404 as an unknown id.
/// Posting is person-only (403 regulated_action_person_only, audited); with the pack off a post is 409 pack_not_active. Stored transactions
/// stay readable after a switch-off (packActive false).
/// </summary>
public static class RefrigerantEndpoints
{
    public static void MapRefrigerant(this RouteGroupBuilder api)
    {
        var r = api.MapGroup("/refrigerant");
        r.MapGet("/content-summary", async (ApplianceReads svc, CancellationToken ct) => Results.Ok(await svc.ContentSummaryAsync(ct)))
            .Requires(Areas.Refrigerant, Actions.View);
        r.MapGet("/appliances", async (Guid? siteId, string? ruleSet, bool? incomplete, bool? late, bool? includeNone, int? take, ApplianceReads svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(siteId, ruleSet, incomplete, late, take, ct, includeNone == true) })).Requires(Areas.Refrigerant, Actions.View);
        r.MapGet("/appliances/{id:guid}/summary", async (Guid id, DateOnly? on, ApplianceReads svc, CancellationToken ct) => Results.Ok(await svc.SummaryAsync(id, on, ct)))
            .Requires(Areas.Refrigerant, Actions.View);
        r.MapGet("/appliances/{id:guid}/advisory", async (Guid id, DateOnly? on, ApplianceReads svc, CancellationToken ct) => Results.Ok(await svc.AdvisoryAsync(id, on, ct)))
            .Requires(Areas.Refrigerant, Actions.View);
        r.MapPost("/transactions", async (PostRefrigerantTransaction body, RefrigerantTransactionService svc, CancellationToken ct) =>
            {
                var res = await svc.PostAsync(body, ct);
                return res.Replayed ? Results.Ok(res) : Results.Created($"/api/v1/refrigerant/transactions/{res.Transaction.Id}", res);
            }).Requires(Areas.Refrigerant, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        r.MapGet("/transactions", async (Guid? applianceId, Guid? siteId, DateOnly? from, DateOnly? to, bool? lateOnly, int? take, RefrigerantTransactionService svc,
                CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(applianceId, siteId, from, to, lateOnly, take, ct) }))
            .Requires(Areas.Refrigerant, Actions.View);
        r.MapGet("/transactions/{id:guid}", async (Guid id, RefrigerantTransactionService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Refrigerant, Actions.View);
        r.MapGet("/form-options", async (ApplianceReads svc, CancellationToken ct) => Results.Ok(await svc.FormOptionsAsync(ct))).Requires(Areas.Refrigerant, Actions.View);
        r.MapGet("/provisional-clocks", async (RefrigerantProvisionalService svc, CancellationToken ct) => Results.Ok(new { items = await svc.RowsAsync(ct) }))
            .Requires(Areas.Refrigerant, Actions.View);
        // ------------------------------------------------------------------ Run 14 R2 (REF-11 to 16, 18 to 21; spec R2 5)
        r.MapPost("/transactions/{id:guid}/reverse", async (Guid id, ReverseTransaction body, RefrigerantReversalService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/refrigerant/transactions/{id}", await svc.ReverseAsync(id, body, ct))).Requires(Areas.Refrigerant, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        r.MapPost("/transactions/{id:guid}/correct", async (Guid id, CorrectTransaction body, RefrigerantReversalService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/refrigerant/transactions/{id}", await svc.CorrectAsync(id, body, ct))).Requires(Areas.Refrigerant, Actions.Create)
            .OrRequires(Areas.Refrigerant, Actions.Correct) // Run 14 R7 (REF-73-AC3, F1465): a refrigerant.correct holder corrects; the service decides the verb at the row's site
            .RequiresOperationId().ReplayCreatedAsOk();
        r.MapPost("/transactions/{id:guid}/documentation", async (Guid id, RecordDocumentation body, ContractorDocumentationService svc, CancellationToken ct) =>
            {
                var d = await svc.RecordAsync(id, body, ct);
                return Results.Created($"/api/v1/refrigerant/transactions/{id}", d);
            }).Requires(Areas.Refrigerant, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        // Run 14 R3 (REF-23, REF-25; F1346): the one result read, interpreted (derived states answer 200 with runId null; shadow and provisional sections are never the record)
        r.MapGet("/transactions/{id:guid}/calculation", async (Guid id, LeakRateResultService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Refrigerant, Actions.View);
        // Run 14 R3 (REF-24, REF-31 to 35; spec 5): the appliance series ("as calculated" and "restated") and the appliance clocks panel
        r.MapGet("/appliances/{id:guid}/results", async (Guid id, DateOnly? asCalculatedOn, bool? includeSuperseded, ApplianceResultReads svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(id, asCalculatedOn, includeSuperseded == true, ct) })).Requires(Areas.Refrigerant, Actions.View);
        r.MapGet("/appliances/{id:guid}/clocks", async (Guid id, ApplianceClockReads svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Refrigerant, Actions.View);
        r.MapGet("/restatements", async (Guid? siteId, bool? changedOnly, RestatementReads svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(siteId, changedOnly != false, ct) })).Requires(Areas.Refrigerant, Actions.View); // spec 8 screen 7
        // Run 14 R3 (REF-23-AC3; spec 5; F1325): the catch-up of the pending additions after content approval (R2's refresh; person only)
        r.MapPost("/appliances/{id:guid}/calculations/catch-up", async (Guid id, LeakRateCatchUpService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.CatchUpAsync(id, ct) })).Requires(Areas.Refrigerant, Actions.Edit).RequiresOperationId();
        r.MapPost("/appliances/{id:guid}/calculations/refresh", async (Guid id, RefrigerantCalculationRefresher svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.RefreshAsync(id, ct) })).Requires(Areas.Refrigerant, Actions.Create).RequiresOperationId();
        r.MapGet("/settings", async (Guid? siteId, Wrenchwell.Modules.Config.PackSiteSettingService svc, RefrigerantPackIdentity pack, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(pack.PackCode, Areas.Refrigerant, siteId, ct))).Requires(Areas.Refrigerant, Actions.View);
        r.MapPut("/settings/{key}", async (string key, Wrenchwell.Modules.Config.Contracts.DraftPackSetting body, Wrenchwell.Modules.Config.PackSiteSettingService svc,
                RefrigerantPackIdentity pack, CancellationToken ct) => Results.Ok(await svc.DraftAsync(pack.PackCode, key, body, ct)))
            .Requires(Areas.Refrigerant, Actions.Administer);
        r.MapPost("/settings/{id:guid}/approve", async (Guid id, Wrenchwell.Modules.Config.PackSiteSettingService svc, CancellationToken ct) => Results.Ok(await svc.ApproveAsync(id, ct)))
            .Requires(Areas.Refrigerant, Actions.Administer).RequiresOperationId();
        r.MapPost("/settings/{id:guid}/withdraw", async (Guid id, Wrenchwell.Modules.Config.Contracts.WithdrawPackSetting? body, Wrenchwell.Modules.Config.PackSiteSettingService svc,
                CancellationToken ct) => Results.Ok(await svc.WithdrawAsync(id, body, ct))).Requires(Areas.Refrigerant, Actions.Administer).RequiresOperationId();
        r.MapPost("/cylinders", async (RegisterCylinder body, CylinderService svc, CancellationToken ct) =>
            {
                var c = await svc.RegisterAsync(body, ct);
                return Results.Created($"/api/v1/refrigerant/cylinders/{c.Id}", c);
            }).Requires(Areas.Refrigerant, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        r.MapGet("/cylinders", async (Guid? siteId, string? status, string? q, CylinderService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(siteId, status, q, ct) })).Requires(Areas.Refrigerant, Actions.View);
        r.MapGet("/cylinders/variances", async (Guid? siteId, CylinderService svc, CancellationToken ct) => Results.Ok(new { items = await svc.VariancesAsync(siteId, ct) }))
            .Requires(Areas.Refrigerant, Actions.View);
        r.MapGet("/cylinders/{id:guid}", async (Guid id, CylinderService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Refrigerant, Actions.View);
        r.MapPatch("/cylinders/{id:guid}", async (Guid id, UpdateCylinder body, CylinderService svc, CancellationToken ct) => Results.Ok(await svc.UpdateAsync(id, body, ct)))
            .Requires(Areas.Refrigerant, Actions.Edit);
        r.MapPost("/cylinders/{id:guid}/retire", async (Guid id, RetireCylinder body, CylinderService svc, CancellationToken ct) => Results.Ok(await svc.RetireAsync(id, body, ct)))
            .Requires(Areas.Refrigerant, Actions.Edit).RequiresOperationId();
        r.MapPost("/cylinders/{id:guid}/events", async (Guid id, RecordCylinderEvent body, CylinderService svc, CancellationToken ct) =>
            {
                var e = await svc.RecordEventAsync(id, body, ct);
                return Results.Created($"/api/v1/refrigerant/cylinders/{id}", e);
            }).Requires(Areas.Refrigerant, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        r.MapGet("/cylinders/{id:guid}/events", async (Guid id, CylinderService svc, CancellationToken ct) => Results.Ok(new { items = (await svc.GetAsync(id, ct)).Events }))
            .Requires(Areas.Refrigerant, Actions.View);
        r.MapPost("/cylinders/{id:guid}/events/{eventId:guid}/reverse", async (Guid id, Guid eventId, ReverseTransaction body, CylinderService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/refrigerant/cylinders/{id}", await svc.ReverseEventAsync(id, eventId, body, ct))).Requires(Areas.Refrigerant, Actions.Edit).RequiresOperationId().ReplayCreatedAsOk();

        // ------------------------------------------------------------------ Run 14 R4 (REF-36 to REF-47; spec R4 5): the exceedance chain. Person-only writes (403
        // regulated_action_person_only, refrigerant.exceedance.action_refused in its own unit); the verb is decided by the service at the record's site, so a
        // route that names refrigerant.view lets a key reach the audited refusal; another organization or site answers the unknown-id 404.
        r.MapPost("/exceedances", async (CreateExceedance body, ExceedanceService svc, CancellationToken ct) =>
            {
                var res = await svc.GetOrCreateAsync(body, ct);
                return res.Replayed ? Results.Ok(res) : Results.Created($"/api/v1/refrigerant/exceedances/{res.ExceedanceId}", res);
            }).Requires(Areas.Refrigerant, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        r.MapGet("/exceedances", async (Guid? siteId, string? outcome, bool? overdue, bool? lateDiscovered, Guid? assetId, int? page, int? pageSize, ExceedanceReads svc,
                CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(siteId, outcome, overdue, lateDiscovered, assetId, page ?? 1, Math.Clamp(pageSize ?? 100, 1, 500), ct) }))
            .Requires(Areas.Refrigerant, Actions.View);
        r.MapGet("/exceedances/{id:guid}", async (Guid id, ExceedanceReads svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Refrigerant, Actions.View)
            .OrRequires(Areas.Assets, Actions.View); // REF-39-AC5: a reader without the verb gets the service's unknown-id 404, never a route oracle
        r.MapPost("/exceedances/{id:guid}/decisions", async (Guid id, DecideExceedance body, ExceedanceService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/refrigerant/exceedances/{id}", await svc.DecideAsync(id, body, ct))).Requires(Areas.Refrigerant, Actions.View).RequiresOperationId().ReplayCreatedAsOk();
        r.MapPost("/exceedances/{id:guid}/work-orders", async (Guid id, CreateExceedanceWorkOrder body, ExceedanceService svc, CancellationToken ct) =>
            {
                var res = await svc.CreateWorkOrderAsync(id, body, ct);
                return res.Replayed ? Results.Ok(res) : Results.Created($"/api/v1/work-orders/{res.WorkOrderId}", res);
            }).Requires(Areas.Refrigerant, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        r.MapPost("/exceedances/{id:guid}/extension-requests", async (Guid id, CreateExtensionRequest body, ExtensionRequestService svc, CancellationToken ct) =>
            {
                var res = await svc.CreateAsync(id, body, ct);
                return Results.Created($"/api/v1/refrigerant/extension-requests/{res["id"]}", res);
            }).Requires(Areas.Refrigerant, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        r.MapGet("/confirm-tasks", async (ExceedanceService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ConfirmTasksAsync(ct) })).Requires(Areas.Refrigerant, Actions.View);
        r.MapPost("/confirm-tasks/{taskId:guid}/dismiss", async (Guid taskId, DismissConfirmTask body, ExceedanceService svc, CancellationToken ct) =>
            Results.Ok(await svc.DismissConfirmTaskAsync(taskId, body, ct))).Requires(Areas.Refrigerant, Actions.View).RequiresOperationId();
        r.MapGet("/extension-requests/{id:guid}", async (Guid id, ExtensionRequestService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Refrigerant, Actions.View);
        r.MapPost("/extension-requests/{id:guid}/delivery", async (Guid id, RecordDelivery body, ExtensionRequestService svc, CancellationToken ct) =>
            Results.Ok(await svc.AddDeliveryAsync(id, body, ct))).Requires(Areas.Refrigerant, Actions.Create).RequiresOperationId();
        r.MapPost("/extension-requests/{id:guid}/estimate-changes", async (Guid id, RecordEstimateChange body, ExtensionRequestService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/refrigerant/extension-requests/{id}", await svc.AddEstimateChangeAsync(id, body, ct)))
            .Requires(Areas.Refrigerant, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        r.MapPost("/extension-requests/{id:guid}/submissions", async (Guid id, RecordSubmission body, ExtensionRequestService svc, CancellationToken ct) =>
            Results.Ok(await svc.RecordSubmissionAsync(id, body, ct))).Requires(Areas.Refrigerant, Actions.View).RequiresOperationId();

        r.MapPost("/provisional-clocks/{clockId:guid}/decision", async (Guid clockId, ProvisionalDecisionRequest body, RefrigerantProvisionalService svc, CancellationToken ct) =>
            Results.Ok(await svc.DecideAsync(clockId, body, ct))).Requires(Areas.Refrigerant, Actions.Approve).RequiresOperationId();

        // ------------------------------------------------------------------ Run 14 R5 (REF-48, REF-52, REF-55; spec R5 5). The verbs of the writes are decided by the
        // services at the record's or site's site (approve for a resolve, approve for a record-mode batch, F1420), so a key reaches the audited person-only or
        // calculation-actor refusal; another organization or site answers the unknown-id 404.
        api.MapGet("/assets/{id:guid}/inspection-schedule", async (Guid id, InspectionScheduleReads svc, CancellationToken ct) => Results.Ok(await svc.ReadAsync(id, ct)))
            .Requires(Areas.Assets, Actions.View).OrRequires(Areas.Refrigerant, Actions.View).OrRequires(Areas.PackRecords, Actions.View); // site scope first (the unknown 404), then 403 without the verb
        api.MapPost("/ald-alerts/{recordId:guid}/resolve", async (Guid recordId, ResolveAldAlert body, AldAlertService svc, CancellationToken ct) =>
            Results.Ok(await svc.ResolveAsync(recordId, body, ct))).Requires(Areas.Refrigerant, Actions.View).RequiresOperationId();
        r.MapGet("/r5-options", async (Guid? siteId, InspectionScheduleReads svc, CancellationToken ct) => Results.Ok(await svc.OptionsAsync(siteId, ct)))
            .Requires(Areas.Refrigerant, Actions.View);
        r.MapGet("/chronic-leakers", async (Guid? siteId, int? year, ChronicLeakerReads svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(siteId, year, ct) }))
            .Requires(Areas.Refrigerant, Actions.View);
        r.MapPost("/chronic-leakers/runs", async (ChronicRunRequest body, ChronicLeakerBatchService svc, CancellationToken ct) =>
            Results.Ok(await svc.RunAsync(body.SiteId ?? Guid.Empty, body, ct))).Requires(Areas.Refrigerant, Actions.Create).RequiresOperationId();
        r.MapRefrigerantR7(); // Run 14 R7 (REF-69, REF-71): imported history and the quick-add context
    }
}
