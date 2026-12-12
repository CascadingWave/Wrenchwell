using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.Modules.Inventory.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 5 R2 registrations of the part catalogue context and transfers (INV-02, 03, 04, 13): CatalogueService (alternates, suitability,
/// attachments) behind IPartRules for the work order side, and the stock transfer lifecycle. Nothing here calls out (no-egress).
/// </summary>
public static class InventoryCatalogueRegistration
{
    public static IServiceCollection AddWrenchwellInventoryCatalogue(this IServiceCollection services)
    {
        services.AddScoped<CatalogueService>();
        services.AddScoped<IPartRules>(sp => sp.GetRequiredService<CatalogueService>());
        services.AddScoped<TransferService>();
        return services;
    }
}
