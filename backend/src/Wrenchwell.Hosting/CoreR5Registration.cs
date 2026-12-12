using Microsoft.Extensions.DependencyInjection;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 14 R5 (spec 4; G1, G2, G3, G4, G7, G10): the generic core glue of the round: record effects and their ports (flags and their PM instances,
/// attributes), sign preconditions, the open regulated PM cycle guard. Pack-neutral: every behaviour is layout or class data.
/// </summary>
public static class CoreR5Registration
{
    public static IServiceCollection AddWrenchwellCoreR5(this IServiceCollection services)
    {
        services.AddScoped<Wrenchwell.Modules.Retention.PackRecordEffects>();
        services.AddScoped<Wrenchwell.Modules.Retention.SignPreconditions>();
        services.AddScoped<Wrenchwell.Modules.Retention.EligibleSignerService>();
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPackFlagEffects, Wrenchwell.Modules.Assets.PackFlagEffects>();
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPackAttributeEffects, Wrenchwell.Modules.Assets.PackAttributeEffects>();
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPackFlagSchedules, Wrenchwell.Modules.Scheduling.PackFlagSchedules>();
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IDisposalGuard, Wrenchwell.Modules.Scheduling.RegulatedPmCycleGuard>();
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IClassPmInstances, Wrenchwell.Modules.Scheduling.ClassPmInstances>();
        return services;
    }
}
