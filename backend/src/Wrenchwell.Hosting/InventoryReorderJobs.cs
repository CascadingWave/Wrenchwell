using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 5 R3 reorder sweep (INV-20; Addendum D15, D27, D29; Functional Spec Inventory v1 section 13) on the PmGenerationJobs pattern: per
/// organization, in its tenant scope, as the system job, at most every inventory.reorder sweep_minutes (heartbeat app.reorder_heartbeat).
/// The sweep holds a per-organization advisory lock, creates or grows one open auto draft requisition per (site, preferred vendor) and
/// sends the low-stock notice to users; it never submits, approves or orders and makes NO outside call. A failure is logged with the
/// organization id and the error type only and does not stop the Worker cycle.
/// </summary>
public sealed class InventoryReorderJobs(IUnitOfWork uow, ILogger<InventoryReorderJobs> log)
{
    public const string Kind = "inventory_reorder";

    public static async Task<ReorderSweepResult?> RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct, bool force = false)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<InventoryReorderJobs>().RunForOrganizationAsync(org, force, ct);
    }

    public async Task<ReorderSweepResult?> RunForOrganizationAsync(Guid org, bool force, CancellationToken ct)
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
                var db = sp.GetRequiredService<AppDbContext>();
                var clock = sp.GetRequiredService<IClock>();
                var rules = sp.GetRequiredService<RuleLookup>();
                var minutes = (await rules.GetAsync(ReorderService.RuleSet, "sweep_minutes", null, ct)).Number
                              ?? throw new InvalidOperationException("Rule inventory.reorder/sweep_minutes has no number.");
                var beat = await db.Set<ReorderHeartbeat>().SingleOrDefaultAsync(ct);
                var now = clock.UtcNow;
                if (!force && beat is not null && now - beat.LastRunAt < TimeSpan.FromMinutes((double)minutes)) return new ReorderSweepResult(false, 0, 0, 0);
                var result = await sp.GetRequiredService<ReorderService>().SweepAsync(ct);
                if (!result.LockTaken) return result;
                if (beat is null)
                {
                    beat = new ReorderHeartbeat { OrgId = org, Id = Ids.New(), CreatedAt = now, CreatedBy = SystemActor.Id };
                    db.Add(beat);
                }

                beat.LastRunAt = now;
                beat.LastResult = "ok";
                beat.FailureCode = null;
                beat.DraftsCreated = result.Drafts;
                beat.WorkerInstance = Environment.MachineName.Length > 100 ? Environment.MachineName[..100] : Environment.MachineName;
                beat.UpdatedAt = now;
                beat.UpdatedBy = SystemActor.Id;
                await db.SaveChangesAsync(ct);
                return result;
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Inventory reorder job failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            return null;
        }
    }
}
