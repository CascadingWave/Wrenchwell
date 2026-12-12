using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Work;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 14 R4 (REF-37; Functional Spec Refrigerant R4 section 4.7): every Worker cycle, per organization, in its tenant scope as the system job:
/// the repeating overdue notice of the open regulated review-task clocks past their due (<see cref="OverdueClockNotifier"/>). Notify only: it
/// never closes, extends or moves a clock; idempotent by the reminder_log claim of each slot and recipient.
/// </summary>
public sealed class OverdueClockNotifierJob(IUnitOfWork uow, ILogger<OverdueClockNotifierJob> log)
{
    public const string Kind = "clock_overdue_repeat";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OverdueClockNotifierJob>().RunForOrganizationAsync(org, ct);
    }

    public Task<OverdueClockNotifier.Result?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync(uow, log, org, Kind, sp => sp.GetRequiredService<OverdueClockNotifier>().RunAsync(ct), ct);
}
