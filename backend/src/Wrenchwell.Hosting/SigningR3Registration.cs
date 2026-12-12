using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Retention;

namespace Wrenchwell.Hosting;

/// <summary>Run 9 R3 (PEN-19 to PEN-28, AM-05): the record signing, step-up, procedure authorization, certification, identity and sign-only services.</summary>
public static class SigningR3Registration
{
    public static IServiceCollection AddWrenchwellSigningR3(this IServiceCollection services)
    {
        services.AddScoped<RecordsSideEffects>();
        services.AddScoped<StepUpSettingService>();
        services.AddScoped<RecordSigningCore>();
        services.AddScoped<SigningDeviceCheck>(); // Run 15 R2 (REC-30): the optional device check of a Part 11 signing (off by default)
        services.AddScoped<ISigningDeviceCheck>(sp => sp.GetRequiredService<SigningDeviceCheck>()); // R1+R2 review fix (item 2): the work-order paths too
        services.AddScoped<Part11SignerChecks>(); // R1+R2 review fix (item 1): the record-level sign and the procedure header approval
        // Run 15 G4 (CSE-1): the one shared signer check, reached by the work-order paths (Modules.Work) through its contract
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPart11SignerChecks>(sp => sp.GetRequiredService<Part11SignerChecks>());
        services.AddScoped<RecordSignatureService>();
        services.AddScoped<SignatureIntegrityService>(); // Run 15 R1 (REC-12, PD17): the bulk verify of both signature stores
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.ISignatureIntegrity>(sp => sp.GetRequiredService<SignatureIntegrityService>());
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPackRecordRepairers, PackRecordRepairers>(); // Run 13b R2 (HR12, RC6): the repairer set
        services.AddScoped<ProcedureAuthorizationService>();
        services.AddScoped<CertificationService>();
        services.AddScoped<StatusClearance>();
        services.AddScoped<IdentityAttestationService>();
        services.AddScoped<SecurityContactService>();
        services.AddScoped<SecurityAlerts>();
        services.AddScoped<ISecurityAlerts>(sp => sp.GetRequiredService<SecurityAlerts>());
        services.AddScoped<SignOnlyAccountService>();
        services.AddScoped<ExternalAccountExpiryJobs>();
        services.AddScoped<ITimelineSource, CertificationTimelineSource>();
        return services;
    }
}

/// <summary>
/// Run 9 R3 ExternalAccountExpiryJobs (PEN-25-AC2, K526) on the R3bJob pattern: every Worker cycle, per organization, in its tenant scope as the
/// system job: each active external account whose expiry has passed is expired, its user deactivated (reason sign_only_expired) and its sessions
/// ended, audited (identity.signonlyaccount.expired); nothing is deleted. Idempotent: a second run finds nothing. R4 extends it to external_read.
/// </summary>
public sealed class ExternalAccountExpiryJobs(IUnitOfWork uow, ILogger<ExternalAccountExpiryJobs> log)
{
    public const string Kind = "external_account_expiry";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ExternalAccountExpiryJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<SignOnlyAccountService>().ExpireDueAsync(ct), ct);
}
