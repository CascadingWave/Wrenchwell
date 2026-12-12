using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Work;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// fn-wrq-expiry (Functional Spec Requests v1, T20 and L6) on the OrganizationJobs pattern: every Worker cycle, per
/// organization, in its tenant scope as the system job: requests left awaiting confirmation past
/// intake.unconfirmed_expiry_days become Withdrawn (requests.request.expired), and enabled intake links past their expiry
/// become expired (requests.intakelink.expired); R3a T23: unacknowledged safety requests escalate (requests.request.safety_escalated). All are idempotent (only due rows change); a failure is logged with the
/// organization id and does not stop the cycle.
/// </summary>
public sealed class RequestJobs(IUnitOfWork uow, ILogger<RequestJobs> log)
{
    public const string Kind = "request_expiry";

    public sealed record Result(int RequestsExpired, int LinksExpired, int SafetyEscalations = 0);

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RequestJobs>().RunForOrganizationAsync(org, ct);
    }

    public async Task<Result?> RunForOrganizationAsync(Guid org, CancellationToken ct)
    {
        try
        {
            return await uow.RunAsync(org, async sp =>
            {
                var actor = sp.GetRequiredService<ActorContext>();
                actor.ActorId = SystemActor.Id;
                actor.ActorKind = ActorKind.SystemJob;
                actor.ActorName = $"{SystemActor.Name} ({Kind})";
                actor.Source = "job";
                var requests = await sp.GetRequiredService<PublicIntakeService>().ExpireUnconfirmedAsync(ct);
                var links = await sp.GetRequiredService<IntakeLinkService>().ExpireDueAsync(ct);
                var escalations = await sp.GetRequiredService<RequestSafetyEscalation>().RunAsync(ct); // R3a T23 (WRQ-09-AC3): every cycle
                return new Result(requests, links, escalations);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Request expiry job failed for organization {OrgId}: {ErrorType}", org, ex.GetType().Name); // Run 17 R4 (S17-19)
            return null;
        }
    }
}
