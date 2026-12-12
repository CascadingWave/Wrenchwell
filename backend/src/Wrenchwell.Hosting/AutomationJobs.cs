using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Automation.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 4 R7 automation engine job (Functional Spec Automation v1 6.1; forks K131, K136) on the PmGenerationJobs pattern: per organization, in its
/// tenant scope (one transaction; a savepoint per evaluation and per action inside the engine) as the system job, every Worker cycle, after the
/// PM sweep and the reminders (OrganizationJobs). The engine switches to the rule actor (ActorKind.Rule, the run id as provenance) for each
/// run and back. A failure is logged with the organization id and the error type only (no message text) and does not stop the cycle.
/// No outside calls.
/// </summary>
public sealed class AutomationJobs(IUnitOfWork uow, ILogger<AutomationJobs> log)
{
    public const string Kind = "automation";

    public static async Task<AutomationCycleResult?> RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AutomationJobs>().RunForOrganizationAsync(org, ct);
    }

    public async Task<AutomationCycleResult?> RunForOrganizationAsync(Guid org, CancellationToken ct)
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
                return sp.GetRequiredService<IAutomationEngine>().RunCycleAsync(ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Automation job failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            return null;
        }
    }
}
