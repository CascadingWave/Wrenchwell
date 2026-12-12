using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Meters;

namespace Wrenchwell.Hosting;

/// <summary>
/// Round R5 registrations: the meters module (AST-22, PLT-34, AST-25 S1). Adds the "meter_reading" timeline source
/// (daily aggregates) and the CSV templates "meter_readings" and "meters" for the import framework (PLT-31).
/// </summary>
public static class MetersRegistration
{
    public static IServiceCollection AddWrenchwellMeters(this IServiceCollection services)
    {
        services.AddScoped<MeterAccess>();
        services.AddScoped<MeterReadingService>();
        services.AddScoped<MeterService>();
        services.AddScoped<MeterHistoryService>();
        services.AddScoped<MeterImportSupport>();
        services.AddScoped<ITimelineSource, MeterReadingTimelineSource>();
        services.AddScoped<IImportTemplate, MeterReadingImportTemplate>();
        services.AddScoped<IImportTemplate, MeterImportTemplate>();
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IClassMeterProvisioner, ClassMeterProvisioner>(); // Run 13 R1 (FLT-15)
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IRecordMeterReadings, RecordMeterReadings>(); // Run 13 R1 (FLT-15 AC4)
        services.AddScoped<Wrenchwell.Modules.Meters.Contracts.IStepMeterReadings, StepMeterReadings>(); // Run 3 R4a F55: meter-linked checklist number steps
        return services;
    }
}
