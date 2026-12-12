using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Healthcare;
using Wrenchwell.Modules.Healthcare.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 13b R1 (Pack B2 Healthcare facilities; F1526): the Healthcare module. The pack it serves is named once here, as content data of the
/// pack (its code): the module's code never carries the pack literal (W6 analog).
/// </summary>
public static class HealthcareRegistration
{
    public static IServiceCollection AddWrenchwellHealthcare(this IServiceCollection services)
    {
        services.AddSingleton(new HealthcarePackIdentity("healthcare"));
        services.AddScoped<HealthcareTypeScope>(); // Gate 4 fix (CSE-1)
        services.AddScoped<HealthcareReads>();
        services.AddScoped<HealthcareRecordHook>();
        services.AddScoped<IPackRecordTypeHook>(sp => sp.GetRequiredService<HealthcareRecordHook>()); // HCF-12, HCF-18: the record rules of the R1 types
        services.AddScoped<IPackRowSource, CodeEditionRows>(); // HCF-09: pack_code_editions
        services.AddScoped<IPackRowSource, WaiverRows>(); // HCF-10: pack_waivers
        services.AddScoped<IPackRowSource, EmergencySupplyRows>(); // HCF-12: pack_emergency_supply
        services.AddScoped<IPackRowSource, LifeSafetyUnflaggedRows>(); // HCF-11: pack_life_safety_unflagged
        services.AddScoped<IPackRowSource, DoorExceptionRows>(); // Run 13b R3 (HCF-32): pack_door_exceptions
        // Run 13b R2 (HCF-19 to 29): the impairment chain; the type is created through its own route only (the generic create answers 422 naming it)
        services.AddScoped<HealthcareAccess>();
        services.AddScoped<Wrenchwell.Modules.Work.Contracts.ISafetyAlertRecipients, HealthcareSafetyAlertRecipients>(); // Run 13b R3 (HCF-46): the named roles
        services.AddScoped<RemoteSignContext>(); // D3: the remote route marks the request for the final-sign rules
        services.AddScoped<ImpairmentService>();
        services.AddSingleton(new Wrenchwell.Modules.Retention.PackRecordIntakeRoute(HcfR2Codes.Impairment, "POST /api/v1/healthcare/impairments"));
        services.AddScoped<ImpairmentRows>();
        services.AddScoped<ImpairmentBoardRows>();
        services.AddScoped<ImpairmentHistoryRows>();
        services.AddScoped<IPackRowSource>(sp => sp.GetRequiredService<ImpairmentBoardRows>()); // HCF-28: pack_hcf_impairment_board
        services.AddScoped<IPackRowSource>(sp => sp.GetRequiredService<ImpairmentHistoryRows>()); // HCF-28: pack_hcf_impairment_history
        services.AddScoped<PromptDismissalRows>();
        services.AddScoped<IPackRowSource>(sp => sp.GetRequiredService<PromptDismissalRows>()); // HCF-26: pack_hcf_prompt_dismissals
        services.AddScoped<ImpairmentPrompts>();
        services.AddScoped<InternalLimitNotices>(); // HCF-21-AC4: notify only
        services.AddScoped<HealthcareImpairmentInternalLimitJobs>();
        return services;
    }
}

/// <summary>Run 13b R2 (HR7, HCF-21-AC4): the internal limit notices of one organization, as the system job (notify only, every cycle, idempotent).</summary>
public sealed class HealthcareImpairmentInternalLimitJobs(IUnitOfWork uow, Microsoft.Extensions.Logging.ILogger<HealthcareImpairmentInternalLimitJobs> log)
{
    public const string Kind = "healthcare_internal_limit_notice";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HealthcareImpairmentInternalLimitJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<InternalLimitNotices>().SweepAsync(ct), ct);
}
