using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Refrigerant;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>Run 14 R7 (REF-67, REF-68, REF-69, REF-71): the imported history template and service, the four report sources and the quick-add read.</summary>
public static class RefrigerantR7Registration
{
    public static IServiceCollection AddWrenchwellRefrigerantR7(this IServiceCollection services)
    {
        services.AddScoped<RefrigerantPostOutcome>(); // REF-71: the exceedance a post created, for its answer
        services.AddScoped<RefrigerantImportTemplate>();
        services.AddScoped<IImportTemplate>(sp => sp.GetRequiredService<RefrigerantImportTemplate>()); // REF-69: refrigerant_history
        services.AddScoped<ImportedHistoryService>();
        services.AddScoped<Wrenchwell.Modules.Calculations.Contracts.ICalcRecomputeSource, ImportedHistoryRecompute>(); // F1472: the recompute job stores the accepted row's run
        services.AddScoped<QuickAddReads>();
        services.AddScoped<IPackRowSource, ApplianceRatesRows>(); // REF-67: pack_appliance_rates
        services.AddScoped<IPackRowSource, InspectionsDueRows>(); // REF-67: pack_inspections_due
        services.AddScoped<IPackRowSource, RefrigerantAdditionsRows>(); // REF-67: pack_refrigerant_additions
        services.AddScoped<IPackRowSource, RefrigerantDataQualityRows>(); // REF-68: pack_data_quality
        return services;
    }
}
