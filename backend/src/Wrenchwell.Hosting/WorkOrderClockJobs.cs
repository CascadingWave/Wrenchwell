using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Work;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// fn-wom-jobs CL5 (WorkOrders spec 6.5 and 10.3; WOM-06-AC3) on the OrganizationJobs pattern: every Worker cycle, per
/// organization, in its tenant scope as the system job, with the injected clock. Idempotency lives in the clock row
/// (breached_at), so it runs every cycle; a failure is logged with the organization id and does not stop the cycle.
/// </summary>
public sealed class WorkOrderClockJobs(IUnitOfWork uow, ILogger<WorkOrderClockJobs> log)
{
    public const string Kind = "work_order_clock";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WorkOrderClockJobs>().RunForOrganizationAsync(org, ct);
    }

    public async Task<WorkOrderClockBreach.Result?> RunForOrganizationAsync(Guid org, CancellationToken ct)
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
                return sp.GetRequiredService<WorkOrderClockBreach>().RunAsync(ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Work order clock job failed for organization {OrgId}", org);
            return null;
        }
    }
}
