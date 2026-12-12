using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// The webhook emit job (PLT-30, digest R4.6 P 6.3) on the ContactMailJobs pattern: every Worker cycle, per organization, in its tenant
/// scope as the system job, <see cref="WebhookEmitter"/> writes the signed events of every non-revoked subscription after its cursor
/// (idempotent: one event per subscription, type and source). Nothing is sent anywhere: subscribers pull (RS6). A failure is logged with
/// the organization id and does not stop the cycle.
/// </summary>
public sealed class WebhookEmitJob(IUnitOfWork uow, ILogger<WebhookEmitJob> log)
{
    public const string Kind = "webhook_emit";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WebhookEmitJob>().RunForOrganizationAsync(org, ct);
    }

    public async Task<WebhookEmitResult?> RunForOrganizationAsync(Guid org, CancellationToken ct)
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
                return await sp.GetRequiredService<WebhookEmitter>().RunAsync(ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Webhook emit job failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name); // CSE-R6-20: error type only
            return null;
        }
    }
}
