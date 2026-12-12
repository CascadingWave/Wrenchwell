using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Retention;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 12 R5 (per-job lockout record, SAF-37 to SAF-44): the lockout and procedure exchange services (Retention module) and the two Worker
/// sweeps, each one line of OrganizationJobs.RunCycleAsync. The close requirements run inside PackRecordService.ChangeStatusAsync (data).
/// </summary>
public static class SafetyR5Registration
{
    public static IServiceCollection AddWrenchwellSafetyR5(this IServiceCollection services)
    {
        services.AddScoped<LockoutRecordService>();
        services.AddScoped<ProcedureExchangeService>();
        services.AddScoped<LockoutSweeps>();
        services.AddScoped<OpenLockoutJobs>();
        services.AddScoped<LockoutShiftJobs>();
        return services;
    }
}

/// <summary>
/// Run 12 R5 OpenLockoutJobs (SAF-44; spec 4; D4) on the R3bJob pattern: every Worker cycle, per organization, as the system actor; an open
/// lockout record on a Completed or Closed work order alerts the site supervisors and Safety Coordinators once per site-local day.
/// </summary>
public sealed class OpenLockoutJobs(IUnitOfWork uow, ILogger<OpenLockoutJobs> log)
{
    public const string Kind = "lockout_open_at_completion";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OpenLockoutJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<LockoutSweeps.Result?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync(uow, log, org, Kind, sp => sp.GetRequiredService<LockoutSweeps>().OpenAtCompletionAsync(ct), ct);
}

/// <summary>
/// Run 12 R5 LockoutShiftJobs (SAF-42; spec 4; S16) on the R3bJob pattern: every Worker cycle, per organization, as the system actor; an open
/// lockout record with no current responsible at the site calendar's shift end alerts once per shift end.
/// </summary>
public sealed class LockoutShiftJobs(IUnitOfWork uow, ILogger<LockoutShiftJobs> log)
{
    public const string Kind = "lockout_shift_end";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<LockoutShiftJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<LockoutSweeps.Result?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync(uow, log, org, Kind, sp => sp.GetRequiredService<LockoutSweeps>().ShiftEndAsync(ct), ct);
}
