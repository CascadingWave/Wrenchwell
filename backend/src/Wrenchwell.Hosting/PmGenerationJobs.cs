using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 4 R3 PM generation (Functional Spec PM v1 7.2; PMS-10) on the WorkOrderClockJobs pattern: per organization, in its tenant scope (one
/// transaction; savepoint per instance inside the generator) as the system job. Every Worker cycle runs it; the generator itself keeps the
/// rule-data interval (sweep_minutes) unless forced (Worker start). A failure is logged with the organization id and the error type only
/// (no message text: it could carry personal data) and does not stop the cycle. No outside calls.
/// </summary>
public sealed class PmGenerationJobs(IUnitOfWork uow, ILogger<PmGenerationJobs> log)
{
    public const string Kind = PmJobKinds.Generation; // G4-A9: one name, shared with the PM loop guard

    public static async Task<PmSweepResult?> RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct, bool force = false)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PmGenerationJobs>().RunForOrganizationAsync(org, force, ct);
    }

    public async Task<PmSweepResult?> RunForOrganizationAsync(Guid org, bool force, CancellationToken ct)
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
                return sp.GetRequiredService<IPmGenerator>().SweepAsync(force, ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("PM generation job failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            return null;
        }
    }
}
