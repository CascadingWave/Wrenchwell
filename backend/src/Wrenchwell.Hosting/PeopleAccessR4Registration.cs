using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Access;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Locations;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 9 R4 (PEN-29 to PEN-33, PEN-39, PEN-40; K526 to K531): scoped qualifications and their retraining port, qualification requirements and
/// the requirement gate, record and field visibility, external read accounts, location and storeroom fields and flags, the qualification
/// reminder sweep (K529).
/// </summary>
public static class PeopleAccessR4Registration
{
    public static IServiceCollection AddWrenchwellPeopleAccessR4(this IServiceCollection services)
    {
        services.AddScoped<IQualificationScopeRevisionPort, QualificationScopeRevisions>();
        services.AddScoped<QualificationRequirementService>();
        services.AddScoped<IQualificationGate, QualificationGate>();
        services.AddScoped<IRecordVisibility, RecordVisibility>();
        services.AddScoped<VisibilityRuleService>();
        services.AddScoped<ExternalAccountService>();
        services.AddScoped<LocationFields>();
        services.AddScoped<QualificationReminderService>();
        services.AddScoped<QualificationExpiringJobs>();
        services.AddScoped<QualificationRequirementRepairService>(); // Run 14 R7 (FX14-5-AC3): the F505 repair of stored pack requirements
        services.AddScoped<QualificationRequirementRepairJob>();
        return services;
    }
}

/// <summary>
/// Run 9 R4 QualificationExpiringJobs (K529, WOM-11-AC3) on the R3bJob pattern: every Worker cycle, per organization, in its tenant scope as the
/// system actor; the reminder log claim makes repeated runs send each reminder once.
/// </summary>
public sealed class QualificationExpiringJobs(IUnitOfWork uow, ILogger<QualificationExpiringJobs> log)
{
    public const string Kind = "qualification_expiring";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<QualificationExpiringJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<QualificationReminderService>().SweepAsync(ct), ct);
}
