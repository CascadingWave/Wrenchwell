using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Catalog;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.Modules.Locations;
using Wrenchwell.Modules.Locations.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>Round R4 structure registrations: the location tree and node types (AST-01), asset classes, criticality and class downtime rates (AST-09, AST-10, AST-29, AST-06 naming).</summary>
public static class LocationsRegistration
{
    public static IServiceCollection AddWrenchwellStructure(this IServiceCollection services)
    {
        services.AddScoped<LocationDirectory>();
        services.AddScoped<ILocationDirectory>(sp => sp.GetRequiredService<LocationDirectory>());
        services.AddScoped<LocationService>();
        services.AddScoped<LocationTypeService>();
        services.AddScoped<LocationsBaseline>();
        services.AddScoped<ITenantBaselineStep>(sp => sp.GetRequiredService<LocationsBaseline>());

        services.AddScoped<CriticalityService>();
        services.AddScoped<ICriticalityLevels>(sp => sp.GetRequiredService<CriticalityService>());
        services.AddScoped<ITenantBaselineStep>(sp => sp.GetRequiredService<CriticalityService>());
        services.AddScoped<DowntimeRateService>();
        services.AddScoped<IDowntimeRates>(sp => sp.GetRequiredService<DowntimeRateService>());
        services.AddScoped<NamingConventionService>();
        services.AddScoped<INamingConvention>(sp => sp.GetRequiredService<NamingConventionService>());
        services.AddScoped<AssetClassService>();
        services.AddScoped<IAssetClassCatalog>(sp => sp.GetRequiredService<AssetClassService>());
        services.AddScoped<ClassLibraryService>(); // Run 7 R3 ONB-R7-2: the starter class library (embedded read-only data)
        services.AddScoped<AssetClassExport>(); // Run 7 R3 ONB-R7-6
        services.AddScoped<LocationExport>(); // Run 7 R3 ONB-R7-6
        return services;
    }
}
