using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Operations;
using Wrenchwell.Modules.Platform;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Work;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 9 R7 (PEN-48 to PEN-53; D23 to D30): the packet cover (builder, the record finder, the list materialized at switch-on, the read-only
/// list), export protection, release records and the install self-check, clock health (the null and fake time sources only: no egress), the
/// pack switch-off blockers and the pack activity guard, and the hold status contract; the two Worker jobs (ReleaseRecordJobs,
/// ClockHealthJobs) run per organization from <see cref="OrganizationJobs.RunCycleAsync"/>.
/// </summary>
public static class R7Registration
{
    public static IServiceCollection AddWrenchwellR7(this IServiceCollection services, IConfiguration cfg)
    {
        services.AddScoped<CoverSheetBuilder>();
        services.AddScoped<IPacketItemFinder, PackRecordItemFinder>();
        services.AddScoped<IRequiredItemSource, RequiredItemSource>();
        services.AddScoped<IPackSwitchObserver, PacketItemMaterializer>();
        services.AddScoped<PacketRequiredItemService>();
        services.AddScoped<ExportProtectionService>();
        services.AddScoped<IUpgradeLogReader, UpgradeLogReader>();
        services.AddScoped<InstallCheckService>();
        services.AddScoped<InstallSelfChecksR3>(); // Run 15 R3 (REC-44)
        services.AddSingleton<Wrenchwell.Modules.Access.Contracts.IBaselineRoleDefaults, Wrenchwell.Modules.Tenancy.BaselineRoleDefaults>();
        services.AddScoped<ReleaseRecordService>();
        services.AddSingleton<ITimeSourceProvider, NullTimeSourceProvider>();
        // Run 9 R6-FIX (R7-2, G3): the fake time source exists only behind the explicit flag; without it no provider named fake is registered and
        // the clock settings refuse it (422 clock_provider_unknown). Run 9 Gate 4 L1 (K759): only the integration test host sets Clock:Fake:Enabled
        // (TestDatabase, and the Worker overlay of the clock health tests); no appsettings file of any environment sets it, Production never
        if (string.Equals(cfg["Clock:Fake:Enabled"], "true", StringComparison.OrdinalIgnoreCase))
        {
            services.AddScoped<ITimeSourceProvider, FakeTimeSourceProvider>();
        }

        services.AddScoped<ClockHealthService>();
        services.AddScoped<ConfigSideEffects>();
        services.AddScoped<IPackActivityGuard, PackActivityGuard>();
        services.AddScoped<IPackSwitchBlocker, PermitPackBlocker>();
        services.AddScoped<IPackSwitchBlocker, ClockPackBlocker>();
        services.AddScoped<IPackSwitchBlocker, OpenReviewTaskPackBlocker>(); // Run 15 R8 (FDA-57, PD29): open review tasks of the pack's templates
        services.AddScoped<IPackSwitchBlocker, PendingSignatureBlocker>();
        services.AddScoped<IPackSwitchBlocker, RegulatedLevelPendingBlocker>(); // Run 15 R1 (REC-04, RC14): part11 records half-signed block the regulated_records switch-off
        services.AddScoped<IPackSwitchBlocker, OpenRegulatedRecordPackBlocker>(); // Run 13b R3 (HCF-51): blocks_switch_off record types
        services.AddScoped<IPackSwitchBlocker, HoldPackBlocker>();
        services.AddScoped<HoldStatusReader>();
        services.AddScoped<HoldStatusSettingsService>();
        services.AddScoped<ReleaseRecordJobs>();
        services.AddScoped<ClockHealthJobs>();
        return services;
    }
}

/// <summary>
/// Run 9 R7 ReleaseRecordJobs (PEN-50, T5) on the R3bJob pattern: every Worker cycle, per organization, as the system job: the running build's
/// release record when the organization has none of that version, then its self-check (idempotent by ux_release_record_version).
/// </summary>
public sealed class ReleaseRecordJobs(IUnitOfWork uow, ILogger<ReleaseRecordJobs> log)
{
    public const string Kind = "release_record";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ReleaseRecordJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)(await sp.GetRequiredService<ReleaseRecordService>().RecordCurrentAsync(ct) is { } r ? r.Id : Guid.Empty), ct);
}

/// <summary>
/// Run 9 R7 ClockHealthJobs (PEN-51, T6; the R1 recompute-job pattern) on the R3bJob pattern: every Worker cycle, per organization, as the
/// system job: one clock check when clock.check_interval_minutes has passed since the last one (force skips the interval gate).
/// </summary>
public sealed class ClockHealthJobs(IUnitOfWork uow, ILogger<ClockHealthJobs> log)
{
    public const string Kind = "clock_health";

    public static Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct) => RunInScopeAsync(scopes, org, ct, false);

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct, bool force)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ClockHealthJobs>().RunForOrganizationAsync(org, force, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, bool force, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)(await sp.GetRequiredService<ClockHealthService>().RunAsync(force, null, ct) is { } c ? c.Id : Guid.Empty), ct);
}
