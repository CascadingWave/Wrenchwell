using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Work;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// fn-wom-jobs of Run 3 R3b (WorkOrders spec 10.3) on the OrganizationJobs pattern of <see cref="WorkOrderClockJobs"/>: every
/// Worker cycle, per organization, in its tenant scope as the system job, with the injected clock. Idempotency lives in the
/// records (the notification dedupe key with the site date, the lapsed state, the inactive flag), so each runs every cycle; a
/// failure is logged with the organization id and does not stop the cycle.
/// </summary>
internal static class R3bJob
{
    public static async Task<T?> RunAsync<T>(IUnitOfWork uow, ILogger log, Guid org, string kind, Func<IServiceProvider, Task<T>> work, CancellationToken ct)
        where T : class
    {
        try
        {
            return await uow.RunAsync(org, sp =>
            {
                var actor = sp.GetRequiredService<ActorContext>();
                actor.ActorId = SystemActor.Id;
                actor.ActorKind = ActorKind.SystemJob;
                actor.ActorName = $"{SystemActor.Name} ({kind})";
                actor.Source = "job";
                return work(sp);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Job {Kind} failed for organization {OrgId}", kind, org);
            return null;
        }
    }
}

/// <summary>WorkOrderOverdueJobs (WOM-33-AC3): due date passed, once per order per site business date, to the assignees and supervisors.</summary>
public sealed class WorkOrderOverdueJobs(IUnitOfWork uow, ILogger<WorkOrderOverdueJobs> log)
{
    public const string Kind = "work_order_overdue";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WorkOrderOverdueJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<WorkOrderOverdue.Result?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync(uow, log, org, Kind, sp => sp.GetRequiredService<WorkOrderOverdue>().RunAsync(ct), ct);
}

/// <summary>ApprovalLapseJobs (AP6, WOM-34-AC4): an after-the-fact approval window passed.</summary>
public sealed class ApprovalLapseJobs(IUnitOfWork uow, ILogger<ApprovalLapseJobs> log)
{
    public const string Kind = "work_order_approval_lapse";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ApprovalLapseJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<ApprovalLapse.Result?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync(uow, log, org, Kind, sp => sp.GetRequiredService<ApprovalLapse>().RunAsync(ct), ct);
}

/// <summary>AssigneeDeactivatedJobs (AS5, WOM-09-AC4): assignments of deactivated people the listener did not flag.</summary>
public sealed class AssigneeDeactivatedJobs(IUnitOfWork uow, ILogger<AssigneeDeactivatedJobs> log)
{
    public const string Kind = "work_order_assignee_deactivated";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AssigneeDeactivatedJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<AssigneeDeactivation.Result?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync(uow, log, org, Kind, sp => sp.GetRequiredService<AssigneeDeactivation>().RunAsync(ct), ct);
}
