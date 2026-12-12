using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Work;

namespace Wrenchwell.Hosting;

/// <summary>
/// PermitExpiryJobs (Run 3 R4b; Functional Spec Checklists v1 section 8; contract F65) on the R3b job shape: every Worker cycle,
/// per organization, in its tenant scope as the system job, with the injected clock. A permit past its expiry becomes expired once
/// and, when its order is In progress, the site's supervisors are told once per permit (work_order_permit_expired); the work is
/// never stopped. Idempotency lives in the record (the expired status), so it runs every cycle.
/// </summary>
public sealed class PermitExpiryJobs(IUnitOfWork uow, ILogger<PermitExpiryJobs> log)
{
    public const string Kind = "work_order_permit_expiry";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PermitExpiryJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<PermitExpiry.Result?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync(uow, log, org, Kind, sp => sp.GetRequiredService<PermitExpiry>().RunAsync(ct), ct);
}
