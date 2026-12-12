using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 9 R1b HourClockJobs (PEN-02-AC3, AC8; K506) on the R3bJob pattern: per organization, in its tenant scope as the system job, with
/// the injected clock: hour clock warnings, breaches and escalations (<see cref="HourClockSweep"/>; idempotent by the reminder claims
/// and the clock row). OrganizationJobs calls it every clocks.engine hour_check_minutes (rule data, read at each run).
/// </summary>
public sealed class HourClockJobs(IUnitOfWork uow, ILogger<HourClockJobs> log)
{
    public const string Kind = "hour_clock";

    private static readonly ConcurrentDictionary<Guid, (DateTimeOffset At, int Minutes)> LastRun = new();

    /// <summary>True when the organization's last run is at least hour_check_minutes old (or it never ran in this process).</summary>
    public static bool IsDue(Guid org, DateTimeOffset now) =>
        !LastRun.TryGetValue(org, out var last) || now - last.At >= TimeSpan.FromMinutes(last.Minutes) || now < last.At;

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HourClockJobs>().RunForOrganizationAsync(org, ct);
    }

    public Task<HourClockSweep.Result?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync(uow, log, org, Kind, async sp =>
        {
            var minutes = await sp.GetRequiredService<RuleLookup>().IntAsync(ClockRun9RuleKeys.ClockRuleSet, ClockRun9RuleKeys.HourCheckMinutes, ct);
            LastRun[org] = (sp.GetRequiredService<IClock>().UtcNow, minutes);
            return await sp.GetRequiredService<HourClockSweep>().RunAsync(ct);
        }, ct);
}

/// <summary>
/// Run 9 R1b ClockEventStarterJob (PEN-07, PEN-04-AC6, PEN-09; K505) on the R3bJob pattern: every Worker cycle, per organization, in its
/// tenant scope as the system job: the clock events after the organization's cursor (<see cref="ClockEventStarter"/>; idempotent by the
/// clock start key, the pause event references and the cursor).
/// </summary>
public sealed class ClockEventStarterJob(IUnitOfWork uow, ILogger<ClockEventStarterJob> log)
{
    public const string Kind = "clock_event_starter";

    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ClockEventStarterJob>().RunForOrganizationAsync(org, ct);
    }

    public Task<ClockEventStarter.Result?> RunForOrganizationAsync(Guid org, CancellationToken ct) =>
        R3bJob.RunAsync(uow, log, org, Kind, sp => sp.GetRequiredService<ClockEventStarter>().RunAsync(ct), ct);
}
