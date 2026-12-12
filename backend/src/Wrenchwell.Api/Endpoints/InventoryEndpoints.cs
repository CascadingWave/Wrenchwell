using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Inventory;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 5 R1 inventory routes (INV-01, 06, 07, 08, 09, 10, 11, 12; Functional Spec Inventory v1 sections 4-7 and 14; Addendum D23, D29;
/// build contract r1_design.md section 4). Every route declares its permission; organization-wide writes (parts, units, conversions,
/// settings) need it on all sites; storeroom, bin and ledger rows are site-scoped in the services (404 outside the caller's sites).
/// Stock-changing routes REQUIRE X-Client-Operation-Id. No DELETE route anywhere: parts retire, locations close, movements reverse.
/// </summary>
public static class InventoryEndpoints
{
    /// <summary>A stock post answers {transaction, balance}: the ledger row (cost only with view_costs) and the bin balance after it.</summary>
    private static object Posted(Wrenchwell.Modules.Inventory.Contracts.StockPostResult r) => new { transaction = r, balance = r.BalanceAfter };

    public static void MapInventory(this RouteGroupBuilder api)
    {
        // units of measure (spec 4)
        api.MapGet("/inventory/units", async (UnitService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).Requires(Areas.Inventory, Actions.View);
        api.MapPost("/inventory/units", async (UnitBody body, UnitService svc, CancellationToken ct) =>
        {
            var v = await svc.CreateAsync(body, ct);
            return Results.Created($"/api/v1/inventory/units/{v.Id}", v);
        }).Requires(Areas.Inventory, Actions.Administer).OnAllSites();
        api.MapPut("/inventory/units/{id:guid}", async (Guid id, UnitBody body, UnitService svc, CancellationToken ct) => Results.Ok(await svc.EditAsync(id, body, ct)))
            .Requires(Areas.Inventory, Actions.Administer).OnAllSites();

        // parts (spec 5)
        api.MapGet("/parts", async (string? q, string? status, Guid? categoryId, bool? hazardous, string? criticality, Guid? storeroomId, bool? belowMin, PartService svc,
            CancellationToken ct) => Results.Ok(await svc.ListAsync(q, status, categoryId, hazardous, criticality, storeroomId, belowMin, ct))).Requires(Areas.Inventory, Actions.View);
        api.MapPost("/parts", async (PartBody body, PartService svc, CancellationToken ct) =>
        {
            var (view, _) = await svc.CreateAsync(body, ct);
            return Results.Created($"/api/v1/parts/{view.Id}", view);
        }).Requires(Areas.Inventory, Actions.Create).OnAllSites();
        api.MapGet("/parts/{id:guid}", async (Guid id, PartService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Inventory, Actions.View);
        api.MapPut("/parts/{id:guid}", async (Guid id, PartBody body, PartService svc, CancellationToken ct) => Results.Ok(await svc.EditAsync(id, body, ct)))
            .Requires(Areas.Inventory, Actions.Edit).OnAllSites();
        // Run 15 R5 (FDA-09, F1617): the protected food_grade attribute's one change path (a person, a reason, the row version; audited). inventory.edit
        // at a site suffices (spec 5: inventory.edit; the site's food safety lead records the supplier's sheet), unlike the general part edit
        api.MapPost("/parts/{id:guid}/food-grade", async (Guid id, Wrenchwell.Modules.Inventory.Contracts.SetFoodGrade req, PartService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetFoodGradeAsync(id, req, ct))).Requires(Areas.Inventory, Actions.Edit).RequiresOperationId();
        api.MapPost("/parts/{id:guid}/transition", async (Guid id, PartTransitionRequest req, PartService svc, CancellationToken ct) =>
            Results.Ok(await svc.TransitionAsync(id, req, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites();
        api.MapPost("/parts/{id:guid}/criticality", async (Guid id, CriticalityRequest req, PartService svc, CancellationToken ct) =>
            Results.Ok(await svc.OverrideCriticalityAsync(id, req, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites();
        api.MapPost("/parts/{id:guid}/conversions", async (Guid id, ConversionBody body, PartService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/parts/{id}", await svc.AddConversionAsync(id, body, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites();
        api.MapPost("/parts/{id:guid}/conversions/{conversionId:guid}/retire", async (Guid id, Guid conversionId, PartService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireConversionAsync(id, conversionId, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites();
        api.MapPost("/parts/{id:guid}/supplier-numbers", async (Guid id, SupplierNumberBody body, PartService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/parts/{id}", await svc.AddSupplierNumberAsync(id, body, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites();
        api.MapPost("/parts/{id:guid}/supplier-numbers/{supplierNumberId:guid}/retire", async (Guid id, Guid supplierNumberId, PartService svc, CancellationToken ct) =>
            Results.Ok(await svc.RetireSupplierNumberAsync(id, supplierNumberId, ct))).Requires(Areas.Inventory, Actions.Edit).OnAllSites();
        api.MapPut("/parts/{id:guid}/storerooms/{storeroomId:guid}", async (Guid id, Guid storeroomId, StoreroomSettingBody body, PartService svc, CancellationToken ct) =>
            Results.Ok(await svc.SetStoreroomAsync(id, storeroomId, body, ct))).Requires(Areas.Inventory, Actions.Edit);
        api.MapGet("/parts/{id:guid}/stock", async (Guid id, PartService svc, CancellationToken ct) => Results.Ok(await svc.StockAsync(id, ct))).Requires(Areas.Inventory, Actions.View);
        api.MapGet("/parts/{id:guid}/used-on", async (Guid id, PartService svc, CancellationToken ct) => Results.Ok(await svc.UsedOnAsync(id, ct))).Requires(Areas.Inventory, Actions.View);

        // storerooms and bins (spec 6)
        api.MapGet("/inventory/locations", async (Guid? siteId, string? kind, string? status, Guid? parentId, LocationService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(siteId, kind, status, parentId, ct))).Requires(Areas.Inventory, Actions.View);
        api.MapGet("/inventory/locations/{id:guid}", async (Guid id, LocationService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.View);
        api.MapPost("/inventory/locations", async (LocationBody body, LocationService svc, CancellationToken ct) =>
        {
            var v = await svc.CreateAsync(body, ct);
            return Results.Created($"/api/v1/inventory/locations/{v.Id}", v);
        }).Requires(Areas.Inventory, Actions.Create);
        api.MapPut("/inventory/locations/{id:guid}", async (Guid id, LocationBody body, LocationService svc, CancellationToken ct) => Results.Ok(await svc.EditAsync(id, body, ct)))
            .Requires(Areas.Inventory, Actions.Edit);
        api.MapPost("/inventory/locations/{id:guid}/close", async (Guid id, CloseRequest req, LocationService svc, CancellationToken ct) => Results.Ok(await svc.CloseAsync(id, req, ct)))
            .Requires(Areas.Inventory, Actions.Edit);
        api.MapPost("/inventory/locations/{id:guid}/make-default", async (Guid id, LocationService svc, CancellationToken ct) => Results.Ok(await svc.MakeDefaultAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.Edit);

        // the ledger (spec 7): stock-changing routes require the client operation id (D29)
        api.MapGet("/inventory/transactions", async (Guid? partId, Guid? binId, Guid? storeroomId, string? kind, DateTimeOffset? from, DateTimeOffset? to, int? take,
            string? q, StockService svc, CancellationToken ct) => Results.Ok(await svc.LedgerAsync(partId, binId, storeroomId, kind, from, to, take, ct, q))).Requires(Areas.Inventory, Actions.View);
        api.MapGet("/inventory/locations/{id:guid}/stock", async (Guid id, LocationService svc, CancellationToken ct) => Results.Ok(await svc.ContentsAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.View);
        api.MapGet("/inventory/lists", async (LocationService svc, CancellationToken ct) => Results.Ok(await svc.ListsAsync(ct))).Requires(Areas.Inventory, Actions.View);
        api.MapPost("/inventory/stock/receive", async (StockMoveRequest req, StockService svc, CancellationToken ct) => Results.Created("/api/v1/inventory/transactions", Posted(await svc.ReceiveAsync(req, ct))))
            .Requires(Areas.Inventory, Actions.Receive).RequiresOperationId();
        api.MapPost("/inventory/stock/adjust", async (StockMoveRequest req, StockService svc, CancellationToken ct) => Results.Created("/api/v1/inventory/transactions", Posted(await svc.AdjustAsync(req, ct))))
            .Requires(Areas.Inventory, Actions.Adjust).RequiresOperationId();
        // Run 9 R2 (K573, PEN-18-AC1): the stock issue route (a plain or a pack-typed issue; quantity signed as stored) and the organization's pack types
        api.MapPost("/inventory/stock/issue", async (StockMoveRequest req, StockService svc, CancellationToken ct) => Results.Created("/api/v1/inventory/transactions", Posted(await svc.IssueAsync(req, ct))))
            .Requires(Areas.Inventory, Actions.Issue).RequiresOperationId();
        api.MapGet("/inventory/transaction-types", async (StockService svc, CancellationToken ct) => Results.Ok(new { items = await svc.TransactionTypesAsync(ct) }))
            .Requires(Areas.Inventory, Actions.View);
        api.MapPost("/inventory/stock/scrap", async (StockMoveRequest req, StockService svc, CancellationToken ct) => Results.Created("/api/v1/inventory/transactions", Posted(await svc.ScrapAsync(req, ct))))
            .Requires(Areas.Inventory, Actions.Adjust).RequiresOperationId();
        api.MapPost("/inventory/transactions/{id:guid}/reverse", async (Guid id, ReverseRequest req, StockService svc, CancellationToken ct) =>
            Results.Created("/api/v1/inventory/transactions", Posted(await svc.ReverseAsync(id, req, ct)))).Requires(Areas.Inventory, Actions.Adjust).RequiresOperationId()
            // Run 9 R3-FIX Y5: documented: a pack-typed movement whose type's reversal verb the caller lacks (or a person-only reversal) is refused 403
            .Produces(StatusCodes.Status200OK).ProducesProblem(StatusCodes.Status403Forbidden);
        api.MapGet("/inventory/reports/negative-overrides", async (StockService svc, CancellationToken ct) => Results.Ok(await svc.OverrideReportAsync(ct)))
            .Requires(Areas.Inventory, Actions.View);
        api.MapGet("/inventory/reports/negative-overrides.csv", async (StockService svc, Wrenchwell.Data.RuleLookup rules, CancellationToken ct) =>
            new CsvStreamResult(await svc.OverrideReportCsvAsync(rules, ct))).Requires(Areas.Inventory, Actions.Export);

        // the negative-stock setting: drafted by one administrator, approved by another (standing ruling 3-11, A6)
        api.MapGet("/inventory/settings", async (InventorySettingsService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct))).Requires(Areas.Inventory, Actions.View);
        api.MapPut("/inventory/settings", async (SettingsBody body, InventorySettingsService svc, CancellationToken ct) =>
            Results.Accepted("/api/v1/inventory/settings", await svc.DraftAsync(body, ct))).Requires(Areas.Inventory, Actions.Administer).OnAllSites();
        api.MapPost("/inventory/settings/drafts/{draftId:guid}/approve", async (Guid draftId, InventorySettingsService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveAsync(draftId, ct))).Requires(Areas.Inventory, Actions.Administer).OnAllSites();

        // Run 16 R1 (INV-14, INV-14c): costing method history and one part's cost layers (read only; costs gated in the service)
        api.MapGet("/inventory/costing/cutovers", async (InventorySettingsService svc, CancellationToken ct) => Results.Ok(await svc.CutoversAsync(ct)))
            .Requires(Areas.Inventory, Actions.View);
        api.MapGet("/inventory/parts/{id:guid}/cost-layers", async (Guid id, CostingReadService svc, CancellationToken ct) => Results.Ok(await svc.LayersAsync(id, ct)))
            .Requires(Areas.Inventory, Actions.View).OnAllSites(); // OR3 (security, conservative): layers and consumption are organization-wide, so inventory.view on every site

        // parts to review (INV-17): non-catalogue work order lines; inventory.edit at the order's site (404 outside)
        api.MapGet("/inventory/review", async (string? state, PartReviewService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(state, ct)))
            .Requires(Areas.Inventory, Actions.Edit);
        api.MapPost("/inventory/review/{lineId:guid}/link", async (Guid lineId, ReviewLinkRequest req, PartReviewService svc, CancellationToken ct) =>
            Results.Ok(await svc.LinkAsync(lineId, req, ct))).Requires(Areas.Inventory, Actions.Edit);
        api.MapPost("/inventory/review/{lineId:guid}/create-part", async (Guid lineId, ReviewCreateRequest req, PartReviewService svc, CancellationToken ct) =>
            Results.Ok(await svc.CreatePartAsync(lineId, req, ct))).Requires(Areas.Inventory, Actions.Edit);
        api.MapPost("/inventory/review/{lineId:guid}/dismiss", async (Guid lineId, ReviewDismissRequest req, PartReviewService svc, CancellationToken ct) =>
            Results.Ok(await svc.DismissAsync(lineId, req, ct))).Requires(Areas.Inventory, Actions.Edit);

        // reorder (INV-20, D15): computed suggestions (no cost columns) and "Create requisition draft" (purchasing.create at each row's site, checked in the service)
        api.MapGet("/inventory/reorder", async (Guid? siteId, Guid? storeroomId, Guid? vendorId, bool? triggeredOnly, ReorderService svc, CancellationToken ct) =>
            Results.Ok(await svc.SuggestAsync(siteId, storeroomId, vendorId, triggeredOnly ?? false, ct))).Requires(Areas.Inventory, Actions.View);
        api.MapPost("/inventory/reorder/drafts", async (ReorderDraftRequest req, ReorderService svc, CancellationToken ct) => Results.Ok(await svc.CreateDraftsAsync(req, ct)))
            .Requires(Areas.Purchasing, Actions.Create).RequiresOperationId();

        // scan and labels (spec 14)
        api.MapGet("/inventory/scan/resolve", async (string? code, InventoryLabelService svc, CancellationToken ct) => Results.Ok(await svc.ResolveAsync(code, ct)))
            .Requires(Areas.Inventory, Actions.View);
        api.MapPost("/inventory/labels", async (LabelRequest req, InventoryLabelService svc, CancellationToken ct) => Results.Ok(await svc.LabelsAsync(req, ct)))
            .Requires(Areas.Inventory, Actions.View);
    }
}
