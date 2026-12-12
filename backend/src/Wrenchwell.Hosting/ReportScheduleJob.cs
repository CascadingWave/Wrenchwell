using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Reporting;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 6 R4a (RPT-03, RPT-21; digest R4.1 R 10.5, D26): the scheduled report delivery job, run every cycle after KpiSnapshotJob. Per
/// organization the due schedules (at most rule reporting.schedule max_per_cycle) are taken one by one, EACH in its own units of work and its
/// own catch (a failure is logged with the organization id and the error type only, never request or row content, and never stops the other
/// schedules or the cycle): (1) the claim row of the latest due period is inserted and COMMITTED first (a retried run, or a second worker at
/// the same time, finds the claim and delivers nothing twice); (2) each recipient in its own unit of work, evaluated as that user; (3) the run
/// completed and the next slot stored. The system actor runs it; recipients are never inherited from the owner.
/// </summary>
public sealed class ReportScheduleJob(IUnitOfWork uow, ILogger<ReportScheduleJob> log)
{
    public const string Kind = "report_schedule";

    public static async Task<int> RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ReportScheduleJob>().RunForOrganizationAsync(org, ct);
    }

    /// <summary>Runs the due schedules of <paramref name="org"/>; returns the number of recipients delivered.</summary>
    public async Task<int> RunForOrganizationAsync(Guid org, CancellationToken ct)
    {
        IReadOnlyList<Guid> due;
        try
        {
            due = await uow.RunAsync(org, sp =>
            {
                InventoryJobDay.AsSystem(sp, Kind);
                return sp.GetRequiredService<ReportScheduleService>().DueAsync(ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Report schedule job failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            return 0;
        }

        var delivered = 0;
        foreach (var id in due) delivered += await RunScheduleAsync(org, id, ct);
        return delivered;
    }

    private async Task<int> RunScheduleAsync(Guid org, Guid scheduleId, CancellationToken ct)
    {
        ScheduleClaim? claim = null;
        try
        {
            claim = await uow.RunAsync(org, sp =>
            {
                InventoryJobDay.AsSystem(sp, Kind);
                return sp.GetRequiredService<ReportScheduleService>().ClaimAsync(scheduleId, ct);
            }, ct);
            if (claim is null) return 0;
            var run = claim;
            // R4_05: a report that cannot be built for anyone fails the run as a whole (owner notified), before any recipient
            if (await uow.RunAsync(org, sp =>
                {
                    InventoryJobDay.AsSystem(sp, Kind);
                    return sp.GetRequiredService<ReportScheduleService>().FailIfUnbuildableAsync(run, ct);
                }, ct))
            {
                return 0;
            }

            int ok = 0, skipped = 0, failed = 0;
            foreach (var user in claim.Recipients)
            {
                try
                {
                    var outcome = await uow.RunAsync(org, sp =>
                    {
                        InventoryJobDay.AsSystem(sp, Kind);
                        return sp.GetRequiredService<ReportScheduleService>().DeliverAsync(claim, user, ct);
                    }, ct);
                    if (outcome is RecipientOutcome.Delivered or RecipientOutcome.AlreadyDone) ok++;
                    else if (outcome == RecipientOutcome.Skipped) skipped++;
                    else failed++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    log.LogError("Report schedule {ScheduleId} of organization {OrgId}: a recipient delivery failed ({ErrorType})", scheduleId, org, ex.GetType().Name);
                }
            }

            await uow.RunAsync(org, async sp =>
            {
                InventoryJobDay.AsSystem(sp, Kind);
                await sp.GetRequiredService<ReportScheduleService>().CompleteAsync(claim, ok, skipped, failed, ct);
                return 0;
            }, ct);
            return ok;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Report schedule {ScheduleId} failed for organization {OrgId} ({ErrorType})", scheduleId, org, ex.GetType().Name);
            if (claim is not null)
            {
                try
                {
                    await uow.RunAsync(org, async sp =>
                    {
                        InventoryJobDay.AsSystem(sp, Kind);
                        await sp.GetRequiredService<ReportScheduleService>().FailAsync(claim.RunId, ex.GetType().Name, ct);
                        return 0;
                    }, ct);
                }
                catch (Exception inner) when (inner is not OperationCanceledException)
                {
                    log.LogError("Report schedule {ScheduleId}: the failed run could not be recorded ({ErrorType})", scheduleId, inner.GetType().Name);
                }
            }

            return 0;
        }
    }
}
