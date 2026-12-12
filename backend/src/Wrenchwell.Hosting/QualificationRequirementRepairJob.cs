using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Identity;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 14 R7 (FX14-5-AC3, K12): the F505 requirement repair per organization on the R3bJob pattern (tenant scope, system actor). Idempotent: a row
/// is repaired once (conditional update), a second run changes nothing and writes no audit row.
/// </summary>
public sealed class QualificationRequirementRepairJob(IUnitOfWork uow, ILogger<QualificationRequirementRepairJob> log)
{
    public const string Kind = "qualification_requirement_repair";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<QualificationRequirementRepairJob>().RunForOrganizationAsync(org, ct);
    }

    public Task<object?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync<object>(uow, log, org, Kind, async sp => (object)await sp.GetRequiredService<QualificationRequirementRepairService>().RepairAsync(ct), ct);
}
