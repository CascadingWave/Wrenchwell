using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Round R6 identity and access registrations: service accounts and API keys (PLT-20), teams and qualifications
/// (PLT-18), delegation (PLT-17), address allow-lists (PLT-19) and password reset by email (PLT-21).
/// </summary>
public static class IdentityAccessRegistration
{
    public static IServiceCollection AddWrenchwellIdentityAccess(this IServiceCollection services)
    {
        services.AddScoped<ServiceAccountService>();
        services.AddSingleton<IApiKeyValidator, ApiKeyValidator>();
        services.AddScoped<TeamService>();
        services.AddScoped<IpAllowListService>();
        services.AddScoped<QualificationService>();
        services.AddScoped<IQualificationCheck>(sp => sp.GetRequiredService<QualificationService>());
        services.AddScoped<PerformerQualificationStamper>();
        services.AddScoped<ICertificationStamper>(sp => sp.GetRequiredService<PerformerQualificationStamper>()); // Run 14 R6 (REF-60, spec 2.6): the one stamper of every record kind
        services.AddScoped<IPersonCertificationReader>(sp => sp.GetRequiredService<PerformerQualificationStamper>()); // Run 14 R6 (REF-59-AC3): the picker badge
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IPackRowSource, PackAssignmentWarningsSource>(); // Run 14 R6 (REF-61, spec 6.1)
        services.AddScoped<DelegationService>();
        services.AddScoped<PasswordResetService>();
        services.AddScoped<SigningAttestationGuard>(); // Run 15 R2 (REC-25): attestation before a Part 11 signing permission
        services.AddScoped<CredentialRequestService>(); // Run 15 R2 (REC-20, F1602): credential reset by two people
        return services;
    }
}
