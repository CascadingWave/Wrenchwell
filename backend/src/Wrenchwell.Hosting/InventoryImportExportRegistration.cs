using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.Modules.Purchasing;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 5 R4 registrations of builder B2 (INV-33; K233, K234): the parts and stock levels import templates (Inventory), the vendors template
/// (Purchasing), found by the import framework as IImportTemplate, and the inventory and purchasing exports. Nothing here calls out.
/// </summary>
public static class InventoryImportExportRegistration
{
    public static IServiceCollection AddWrenchwellInventoryImportExport(this IServiceCollection services)
    {
        services.AddScoped<IImportTemplate, PartImportTemplate>();
        services.AddScoped<IImportTemplate, StockLevelImportTemplate>();
        services.AddScoped<IImportTemplate, VendorImportTemplate>();
        services.AddScoped<InventoryExports>();
        services.AddScoped<PurchasingExports>();
        return services;
    }
}
