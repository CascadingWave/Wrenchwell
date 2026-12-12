using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 6 R1 (RPT-07, contract section 7; Addendum D5, D26): the nightly KPI snapshot job on the Run 5 R4 daily-job pattern. Per organization,
/// in its own unit of work and its own catch (a failure is logged with the organization id and the error type only and never stops the
/// cycle), as the system actor, once per organization business day after reporting.snapshot.hour in the organization zone; <c>force</c> runs
/// now. The per-organization try-lock lives in <see cref="KpiSnapshotService.RunAsync"/>; the day's marker (a background_job_record of kind
/// <see cref="Kind"/>, the job heartbeat) is written only after the work ran under the lock, in the same unit of work.
/// </summary>
public sealed class KpiSnapshotJob(IUnitOfWork uow, ILogger<KpiSnapshotJob> log)
{
    public const string Kind = "kpi_snapshot";

    public static async Task<KpiSnapshotRunResult?> RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct, bool force = false)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<KpiSnapshotJob>().RunForOrganizationAsync(org, force, ct);
    }

    public async Task<KpiSnapshotRunResult?> RunForOrganizationAsync(Guid org, bool force, CancellationToken ct)
    {
        try
        {
            return await uow.RunAsync(org, async sp =>
            {
                InventoryJobDay.AsSystem(sp, Kind);
                if (!await InventoryJobDay.DueAsync(sp, Kind, force, ct)) return new KpiSnapshotRunResult(false, 0, 0);
                if (!force && !await AfterHourAsync(sp, ct)) return new KpiSnapshotRunResult(false, 0, 0);
                var result = await sp.GetRequiredService<KpiSnapshotService>().RunAsync(ct);
                if (result.LockTaken)
                {
                    // Run 6 R3a (RPT-04, A5): the threshold alerts read the snapshots just written, under the same lock and unit of work (a savepoint:
                    // an alert failure is logged and never undoes the snapshots)
                    await sp.GetRequiredService<KpiAlertService>().EvaluateInJobAsync(ct);
                    await InventoryJobDay.MarkAsync(sp, org, Kind, ct);
                }
                return result;
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("KPI snapshot job failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>True once the organization-zone hour of the day has reached rule reporting.snapshot.hour (the closed day's late entries settle first).</summary>
    private static async Task<bool> AfterHourAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var hour = await sp.GetRequiredService<RuleLookup>().IntAsync(ReportingRules.SnapshotSet, ReportingRules.SnapshotHour, ct);
        var now = sp.GetRequiredService<IClock>().UtcNow;
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var localHour = await db.Database.SqlQuery<int>(
            $"SELECT extract(hour FROM ({now.ToUniversalTime()} AT TIME ZONE o.default_time_zone))::int AS \"Value\" FROM platform.organization o WHERE o.id = {org}").SingleAsync(ct);
        return localHour >= hour;
    }
}
