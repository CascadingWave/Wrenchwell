using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 5 R4 Worker jobs of the inventory module (K232, K235, K236) on the InventoryReorderJobs pattern: per organization, in its tenant
/// scope, as the system job, at most once per business day (a background_job_record of the job's kind is the day's marker, written after the
/// work in the same unit of work, so a failed or lock-less run is retried next cycle); <c>force</c> runs now. Each job holds its own per-organization try-lock, so
/// two workers never run it twice. A failure is logged with the organization id and the error type only and does not stop the cycle.
/// </summary>
internal static class InventoryJobDay
{
    public static void AsSystem(IServiceProvider sp, string kind)
    {
        var actor = sp.GetRequiredService<ActorContext>();
        actor.ActorId = SystemActor.Id;
        actor.ActorKind = ActorKind.SystemJob;
        actor.ActorName = $"{SystemActor.Name} ({kind})";
        actor.Source = "job";
    }

    /// <summary>True when the job has not yet run today for the organization (read only), or when forced.</summary>
    public static async Task<bool> DueAsync(IServiceProvider sp, string kind, bool force, CancellationToken ct)
    {
        if (force) return true;
        var db = sp.GetRequiredService<AppDbContext>();
        var today = await BusinessDate.TodayAsync(db, ct);
        var last = await db.Set<BackgroundJobRecord>().Where(j => j.JobKind == kind).OrderByDescending(j => j.QueuedAt).FirstOrDefaultAsync(ct);
        return last is null || await BusinessDate.DateOfAsync(db, last.QueuedAt, ct) != today;
    }

    /// <summary>
    /// Gate 4 CSE-R5-42: the day's marker is written only AFTER the work ran under its module lock, in the same unit of work, so a worker
    /// that did not take the lock (or failed under it) never marks the day done.
    /// </summary>
    public static async Task MarkAsync(IServiceProvider sp, Guid org, string kind, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        db.Add(new BackgroundJobRecord { OrgId = org, Id = Ids.New(), JobKind = kind, Status = "succeeded", QueuedAt = now, StartedAt = now, FinishedAt = now, Attempts = 1 });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>K232: plans the tier count sheets at period start (InventoryCountPlanner), once per business day.</summary>
public sealed class InventoryCountPlanJob(IUnitOfWork uow, ILogger<InventoryCountPlanJob> log)
{
    public const string Kind = "inventory_count_plan";

    public static async Task<CountPlanResult?> RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct, bool force = false)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<InventoryCountPlanJob>().RunForOrganizationAsync(org, force, ct);
    }

    public async Task<CountPlanResult?> RunForOrganizationAsync(Guid org, bool force, CancellationToken ct)
    {
        try
        {
            return await uow.RunAsync(org, async sp =>
            {
                InventoryJobDay.AsSystem(sp, Kind);
                if (!await InventoryJobDay.DueAsync(sp, Kind, force, ct)) return new CountPlanResult(false, 0);
                var result = await sp.GetRequiredService<InventoryCountPlanner>().PlanAsync(ct);
                if (result.LockTaken) await InventoryJobDay.MarkAsync(sp, org, Kind, ct);
                return result;
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Inventory count plan job failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            return null;
        }
    }
}

/// <summary>K235: the nightly stock balance check (InventoryConsistency): reports and notifies the administrators; it never changes a balance.</summary>
public sealed class InventoryBalanceCheckJob(IUnitOfWork uow, ILogger<InventoryBalanceCheckJob> log)
{
    public const string Kind = "inventory_balance_check";

    public static async Task<ConsistencyReport?> RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct, bool force = false)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<InventoryBalanceCheckJob>().RunForOrganizationAsync(org, force, ct);
    }

    public async Task<ConsistencyReport?> RunForOrganizationAsync(Guid org, bool force, CancellationToken ct)
    {
        try
        {
            var report = await uow.RunAsync(org, async sp =>
            {
                InventoryJobDay.AsSystem(sp, Kind);
                if (!await InventoryJobDay.DueAsync(sp, Kind, force, ct)) return null;
                var result = await sp.GetRequiredService<InventoryConsistency>().RunNightlyAsync(ct);
                if (result is not null) await InventoryJobDay.MarkAsync(sp, org, Kind, ct);
                return result;
            }, ct);
            if (report is { Mismatches.Count: > 0 })
                log.LogWarning("Inventory balance check for organization {OrgId}: {Mismatches} of {Checked} balances differ from the ledger", org, report.Mismatches.Count, report.Checked);
            return report;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Inventory balance check job failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            return null;
        }
    }
}

/// <summary>K236: the daily sweeps (InventoryDailySweeps): reservation aging (never releases), the transfer aged digest, the criticality recompute.</summary>
public sealed class InventoryDailySweepJobs(IUnitOfWork uow, ILogger<InventoryDailySweepJobs> log)
{
    public const string Kind = "inventory_daily_sweep";

    public static async Task<DailySweepResult?> RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct, bool force = false)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<InventoryDailySweepJobs>().RunForOrganizationAsync(org, force, ct);
    }

    public async Task<DailySweepResult?> RunForOrganizationAsync(Guid org, bool force, CancellationToken ct)
    {
        try
        {
            return await uow.RunAsync(org, async sp =>
            {
                InventoryJobDay.AsSystem(sp, Kind);
                if (!await InventoryJobDay.DueAsync(sp, Kind, force, ct)) return new DailySweepResult(false, 0, 0, 0);
                var result = await sp.GetRequiredService<InventoryDailySweeps>().RunAsync(ct);
                if (result.LockTaken) await InventoryJobDay.MarkAsync(sp, org, Kind, ct);
                return result;
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Inventory daily sweep failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            return null;
        }
    }
}
