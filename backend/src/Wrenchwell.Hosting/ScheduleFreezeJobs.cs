using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 4 R6a frozen week job (Functional Spec Planning v1 6.1 FZ1, FZ2, FZ5; fork K105) on the PmGenerationJobs pattern: per organization, in its
/// tenant scope (one transaction) as the system job, every Worker cycle: Open weeks freeze_lead_weeks ahead for every site with an enabled freeze
/// rule, the freeze at each week's moment (site zone, DST-correct) with its snapshot and scheduling.schedulefreeze.frozen, Elapsed for ended weeks.
/// A failure is logged with the organization id and the error type only and does not stop the cycle. No outside calls.
/// </summary>
public sealed class ScheduleFreezeJobs(IUnitOfWork uow, ILogger<ScheduleFreezeJobs> log)
{
    public const string Kind = "schedule_freeze";

    public static async Task<int?> RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ScheduleFreezeJobs>().RunForOrganizationAsync(org, ct);
    }

    public async Task<int?> RunForOrganizationAsync(Guid org, CancellationToken ct)
    {
        try
        {
            return await uow.RunAsync(org, sp =>
            {
                var actor = sp.GetRequiredService<ActorContext>();
                actor.ActorId = SystemActor.Id;
                actor.ActorKind = ActorKind.SystemJob;
                actor.ActorName = $"{SystemActor.Name} ({Kind})";
                actor.Source = "job";
                return sp.GetRequiredService<IPlanningService>().RunFreezeCycleAsync(ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Schedule freeze job failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            return null;
        }
    }
}
