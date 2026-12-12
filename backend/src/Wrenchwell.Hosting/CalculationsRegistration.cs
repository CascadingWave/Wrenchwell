using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 9 R1 (PEN-06 to PEN-09; Addendum D2): the calculation registry. The shipped calculations are core code registered here and
/// nowhere else (a pack never registers one, D2/PK1); a duplicate (name, version) stops startup (PEN-06-AC9).
/// </summary>
public static class CalculationsRegistration
{
    public static IServiceCollection AddWrenchwellCalculations(this IServiceCollection services)
    {
        services.AddWrenchwellCalculationRegistry();
        services.AddScoped<CalcAccess>();
        services.AddScoped<CalcParameterSetService>();
        services.AddScoped<CalcRunService>();
        services.AddScoped<ICalculationRunner>(sp => sp.GetRequiredService<CalcRunService>()); // the only sanctioned cross-module entry (Contracts)
        services.AddScoped<CalcRecomputeWorker>();
        services.AddScoped<CalculationRecomputeJob>();
        services.AddScoped<CalcRecomputeRequeueService>(); // Run 15 K (FX15-25): a person requeues a failed recompute request
        services.AddScoped<SelfTestService>(); // Run 14 R3 (REF-26, RR10): the customer's self-test over the shipped vectors
        // Run 14 R2 (RR7, RR8, RR10, RC15; spec R2 2.7, 2.8): the DRAFT set materializer and the setting lock seam (the content handlers of the
        // two keys are pack-loader handlers: PackContentRegistration, F1381)
        services.AddScoped<Wrenchwell.Modules.Config.Contracts.IPackSwitchObserver, CalculationParameterSetsMaterializer>();
        services.AddScoped<Wrenchwell.Modules.Config.Contracts.IPackSettingLock, CalculationSettingLock>();
        return services;
    }

    /// <summary>
    /// The shipped calculations and their registry (pure code, no database): registered by the full host and by the standalone pack loader, whose
    /// handlers of calculation_parameter_sets and calculation_test_vectors check names and descriptors against it (Run 14 R2, F1381). Idempotent.
    /// </summary>
    public static IServiceCollection AddWrenchwellCalculationRegistry(this IServiceCollection services)
    {
        if (services.Any(d => d.ServiceType == typeof(ICalculationRegistry))) return services;
        services.AddSingleton<ICalculation, RatioAnnualizedV1>();
        services.AddSingleton<ICalculation, DifferenceFromReferenceV1>();
        services.AddSingleton<ICalculation, RunningTotalV1>();
        services.AddSingleton<ICalculation, ImpairmentElapsedV1>(); // Run 13b R2 (HR8, HCF-25): impairment_elapsed v1
        // Run 14 R2 (REF-13, REF-18 to REF-20; spec R2 2.6; RR7): the leak-rate methods and the seasonal check (series calculations)
        services.AddSingleton<ICalculation, LeakRateAnnualizedV1>();
        services.AddSingleton<ICalculation, LeakRateRollingV1>();
        services.AddSingleton<ICalculation, SeasonalVarianceCheckV1>();
        // Run 14 R3 (REF-25, RR9): the shadow methods (comparison only, no events: a shadow never starts a clock)
        services.AddSingleton<ICalculation, LeakRateAnnualizedShadowV1>();
        services.AddSingleton<ICalculation, LeakRateRollingShadowV1>();
        // Run 14 R5 (REF-55; spec R5 4): the chronic-leaker calendar-year decision and its labelled preview (no event)
        services.AddSingleton<ICalculation, ChronicLeakerAnnual>();
        services.AddSingleton<ICalculation, ChronicLeakerAnnualShadow>();
        // Run 15 R6 (FDA-27, PD26; F1684): tolerance_compare v1 (the calibration point comparison; exact compare, the rounding set is display only)
        services.AddSingleton<ICalculation, ToleranceCompareV1>();
        services.AddSingleton<ICalculationRegistry, CalculationRegistry>();
        return services;
    }
}
