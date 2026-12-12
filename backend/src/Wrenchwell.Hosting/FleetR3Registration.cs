using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 13 R3 (Pack B Fleet: maintenance program, retention and periodic inspection; FLT-18 to FLT-22, FLT-35 to FLT-42): the PM completion by a
/// signed record (a lifecycle hook), the component-set signing hook (failure orders, certified and recorded events), the overdue regulated reader,
/// the pack record print and the work order timeline source. Every rule is pack data; nothing here names a pack, record type or flag.
/// </summary>
public static class FleetR3Registration
{
    public static IServiceCollection AddWrenchwellFleetR3(this IServiceCollection services)
    {
        services.AddScoped<IPackRecordLifecycle, Wrenchwell.Modules.Scheduling.PmRecordCompletion>();
        services.AddScoped<IPackRecordLifecycle, Wrenchwell.Modules.Retention.PackComponentSigning>();
        services.AddScoped<Wrenchwell.Modules.Retention.PackRecordPrintService>();
        services.AddScoped<Wrenchwell.Modules.Reporting.PackSourceReports>();
        services.AddScoped<Wrenchwell.Modules.Scheduling.Contracts.IOverdueRegulatedReader, Wrenchwell.Modules.Scheduling.OverdueRegulatedReader>();
        return services;
    }
}
