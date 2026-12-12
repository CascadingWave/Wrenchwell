using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Retention;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 15 R3 (REC-33 to REC-35; spec Pack D R3 4.2 to 4.4): the signing locks read, the periodic authenticator check and the access review, and
/// their Worker jobs (both on the R3bJob pattern: per organization, as the system actor, idempotent; the job never creates the review record).
/// </summary>
public static class Run15R3Registration
{
    public static IServiceCollection AddWrenchwellRun15R3(this IServiceCollection services)
    {
        services.AddScoped<SigningLockService>();
        services.AddScoped<CredentialCheckService>();
        services.AddScoped<AccessReviewService>();
        services.AddScoped<CredentialCheckJobs>();
        services.AddScoped<AccessReviewDueJobs>();
        services.AddScoped<Wrenchwell.Modules.Config.Contracts.IPackSwitchBlocker, CredentialControlPackBlocker>(); // RC13: open locks and pending requests block the switch-off
        return services;
    }
}

/// <summary>Run 15 R3 (REC-34): the authenticator checks (insert once per interval; a pending check past its due date lapses once).</summary>
public sealed class CredentialCheckJobs(IUnitOfWork uow, ILogger<CredentialCheckJobs> log)
{
    public const string Kind = "credential_check";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CredentialCheckJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => await sp.GetRequiredService<CredentialCheckService>().RunJobAsync(ct), ct);
}

/// <summary>Run 15 R3 (REC-35, RC2): the access review due notice, once per cycle (a person starts the review record).</summary>
public sealed class AccessReviewDueJobs(IUnitOfWork uow, ILogger<AccessReviewDueJobs> log)
{
    public const string Kind = "access_review_due";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccessReviewDueJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => await sp.GetRequiredService<AccessReviewService>().NotifyDueAsync(ct), ct);
}
