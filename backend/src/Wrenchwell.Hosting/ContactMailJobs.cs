using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Work;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// The requester email outbox sender (Run 3 R3a, contract F40) on the RequestJobs pattern: every Worker cycle, per
/// organization, in its tenant scope as the system job, the due rows of app.contact_mail_outbox are sent with retry and
/// backoff (<see cref="ContactMailSender"/>). A failure is logged with the organization id and does not stop the cycle.
/// </summary>
public sealed class ContactMailJobs(IUnitOfWork uow, ILogger<ContactMailJobs> log)
{
    public const string Kind = "contact_mail";

    public sealed record Result(int Sent, int Failed);

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ContactMailJobs>().RunForOrganizationAsync(org, ct);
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
                var (sent, failed) = await sp.GetRequiredService<ContactMailSender>().RunAsync(ct);
                return new Result(sent, failed);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Requester email job failed for organization {OrgId}: {ErrorType}", org, ex.GetType().Name); // Run 17 R4 (S17-19): mail text can hold addresses
            return null;
        }
    }
}
