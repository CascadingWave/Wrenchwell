using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.Modules.Purchasing;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 5 R4 routes of builder B2 (INV-33 exports, K234; K238 Reorder off; r4_design.md section 5). Exports are GET text/csv with their own
/// verbs (inventory.export, purchasing.export) and are site-scoped in the services; each writes one export audit event. The parts, stock
/// levels and vendors imports use the existing /imports routes (target kinds parts, stock_levels, vendors). No DELETE route.
/// </summary>
public static class InventoryImportExportEndpoints
{
    public static void MapInventoryImportExport(this RouteGroupBuilder api)
    {
        // inventory exports (inventory.export at the caller's export sites)
        api.MapGet("/inventory/parts/export.csv", async (string? status, Guid? categoryId, string? q, InventoryExports svc, CancellationToken ct) =>
        {
            var f = await svc.PartsAsync(status, categoryId, q, ct);
            return new CsvStreamResult(f);
        }).Requires(Areas.Inventory, Actions.Export);
        api.MapGet("/inventory/stock/export.csv", async (Guid? storeroomId, Guid? partId, InventoryExports svc, CancellationToken ct) =>
        {
            var f = await svc.StockAsync(storeroomId, partId, ct);
            return new CsvStreamResult(f);
        }).Requires(Areas.Inventory, Actions.Export);
        api.MapGet("/inventory/ledger/export.csv", async (Guid? partId, Guid? storeroomId, string? kind, DateTimeOffset? from, DateTimeOffset? to, InventoryExports svc,
            CancellationToken ct) =>
        {
            var f = await svc.LedgerAsync(partId, storeroomId, kind, from, to, ct);
            return new CsvStreamResult(f);
        }).Requires(Areas.Inventory, Actions.Export);

        // purchasing exports (purchasing.export at the caller's export sites)
        api.MapGet("/purchasing/vendors/export.csv", async (string? status, PurchasingExports svc, CancellationToken ct) =>
        {
            var f = await svc.VendorsAsync(status, ct);
            return new CsvStreamResult(f);
        }).Requires(Areas.Purchasing, Actions.Export);
        api.MapGet("/purchasing/orders/export.csv", async (string? state, Guid? vendorId, Guid? siteId, PurchasingExports svc, CancellationToken ct) =>
        {
            var f = await svc.OrdersAsync(state, vendorId, siteId, ct);
            return new CsvStreamResult(f);
        }).Requires(Areas.Purchasing, Actions.Export);
        api.MapGet("/purchasing/requisitions/export.csv", async (string? state, Guid? siteId, Guid? vendorId, PurchasingExports svc, CancellationToken ct) =>
        {
            var f = await svc.RequisitionsAsync(state, siteId, vendorId, ct);
            return new CsvStreamResult(f);
        }).Requires(Areas.Purchasing, Actions.Export);
        api.MapGet("/purchasing/receipts/export.csv", async (Guid? orderId, Guid? vendorId, DateTimeOffset? from, DateTimeOffset? to, PurchasingExports svc, CancellationToken ct) =>
        {
            var f = await svc.ReceiptsAsync(orderId, vendorId, from, to, ct);
            return new CsvStreamResult(f);
        }).Requires(Areas.Purchasing, Actions.Export);

        // K238 (INV-20): Reorder off for one part at one storeroom (inventory.edit at the storeroom's site; 404 outside the caller's sites)
        api.MapPut("/inventory/parts/{partId:guid}/storerooms/{storeroomId:guid}/reorder", async (Guid partId, Guid storeroomId, ReorderToggleBody body, PartService svc,
            CancellationToken ct) => Results.Ok(await svc.SetReorderOffAsync(partId, storeroomId, body, ct))).Requires(Areas.Inventory, Actions.Edit).RequiresOperationId();
    }
}
