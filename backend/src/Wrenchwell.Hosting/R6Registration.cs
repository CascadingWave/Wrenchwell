using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Scheduling;
using Wrenchwell.Modules.Work;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 9 R6 (PEN-41 to PEN-47; D18, D19, D28 to D30): asset couplings, derived valid-through dates (and their pack record hook), limit sets,
/// readings by instrument, part flag checks (the IPartAttributeCheck hook used at issue and receipt), timed entries (and their pack record
/// hook), and the two reminder sweeps (DerivedValidityJobs, TimedEntryReminderJobs).
/// </summary>
public static class R6Registration
{
    public static IServiceCollection AddWrenchwellR6(this IServiceCollection services)
    {
        services.AddScoped<AssetCouplingService>();
        services.AddScoped<ValidityDeriver>();
        services.AddScoped<IPackRecordLifecycle>(sp => sp.GetRequiredService<ValidityDeriver>());
        services.AddScoped<ValidityReminders>();
        services.AddScoped<LimitSetService>();
        services.AddScoped<InstrumentReadingService>();
        services.AddScoped<PartCheckService>();
        services.AddScoped<IPartAttributeCheck>(sp => sp.GetRequiredService<PartCheckService>());
        services.AddScoped<TimedEntryService>();
        services.AddScoped<Wrenchwell.Modules.Work.Contracts.ITimedEntryPlans>(sp => sp.GetRequiredService<TimedEntryService>()); // Run 13b R2 (HCF-23): the port of a pack facade
        services.AddScoped<IPackRecordLifecycle>(sp => sp.GetRequiredService<TimedEntryService>());
        services.AddScoped<TimedEntryReminders>();
        services.AddScoped<DerivedValidityJobs>();
        services.AddScoped<TimedEntryReminderJobs>();
        return services;
    }
}

/// <summary>
/// Run 9 R6 DerivedValidityJobs (PEN-42-AC3, T3) on the R3bJob pattern: every Worker cycle, per organization, in its tenant scope as the system
/// actor; the reminder log claim makes repeated runs and two workers send each threshold once.
/// </summary>
public sealed class DerivedValidityJobs(IUnitOfWork uow, ILogger<DerivedValidityJobs> log)
{
    public const string Kind = "derived_validity_reminder";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DerivedValidityJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<ValidityReminders>().SweepAsync(ct), ct);
}

/// <summary>
/// Run 9 R6 TimedEntryReminderJobs (PEN-47-AC2, AC7, T8) on the R3bJob pattern: every Worker cycle, per organization, as the system actor; one
/// claim per plan slot (the plan is serialised, so two workers remind once).
/// </summary>
public sealed class TimedEntryReminderJobs(IUnitOfWork uow, ILogger<TimedEntryReminderJobs> log)
{
    public const string Kind = "timed_entry_missed_reminder";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TimedEntryReminderJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<TimedEntryReminders>().SweepAsync(ct), ct);
}
