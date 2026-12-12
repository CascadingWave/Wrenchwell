using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Calculations;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 9 R1 CalculationRecomputeJob (PEN-09): every Worker cycle, per organization, in its tenant scope as the system job: the pending
/// recompute requests of late series entries (each in its own savepoint; idempotent by the request state and the supersession key).
/// </summary>
public sealed class CalculationRecomputeJob(IUnitOfWork uow, ILogger<CalculationRecomputeJob> log)
{
    public const string Kind = "calculation_recompute";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CalculationRecomputeJob>().RunForOrganizationAsync(org, ct);
    }

    public Task<Result?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync(uow, log, org, Kind, async sp =>
        {
            var (done, failed) = await sp.GetRequiredService<CalcRecomputeWorker>().RunAsync(ct);
            return new Result(done, failed);
        }, ct);

    public sealed record Result(int Done, int Failed);
}
