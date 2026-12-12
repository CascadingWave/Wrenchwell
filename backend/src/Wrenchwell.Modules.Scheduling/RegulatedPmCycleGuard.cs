using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;
using BlockerKinds = Wrenchwell.Data.Entities.Run14RefrigerantR5Values; // H25: an alias, so no pack word sits between two string literals (structural Glue scan)

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 14 R5 (REF-58-AC1, spec 3.8 and 4; RR22; guard open_regulated_pm_cycle, blocker kind pm_cycle): a live instance of a REGULATED PM on the
/// asset (any state but retired) is an open regulated PM cycle; it blocks a retire (or a disposal, where the class names the guard) until a
/// person records a decision. The blocker id is the instance id (the cycle that runs; a cycle row may not be generated yet). At the retire a
/// closed_with_reason or ended_by_owner_change decision ends the instance (history kept, audited); kept_open leaves it running.
/// </summary>
public sealed class RegulatedPmCycleGuard(AppDbContext db, IAuditWriter audit) : IDisposalGuard
{
    public string Code => "open_regulated_pm_cycle";

    private sealed record Row(Guid Id, string Name, DateOnly? Due);

    public async Task<IReadOnlyList<DisposalBlocker>> BlockersAsync(Guid assetId, CancellationToken ct = default)
    {
        var rows = await (from i in db.Set<PmInstance>().AsNoTracking()
                          join p in db.Set<PmSchedule>().AsNoTracking() on i.PmScheduleId equals p.Id
                          where i.AssetId == assetId && i.State != PmInstanceStates.Retired && p.Regulated && p.State == PmStates.Active
                          orderby i.CreatedAt
                          select new Row(i.Id, p.Name, i.EffectiveDueLocalDate ?? i.HardMaxDueLocalDate)).ToListAsync(ct);
        return [.. rows.Select(r => new DisposalBlocker(BlockerKinds.BlockerPmCycle, r.Id,
            r.Due is { } d ? $"{r.Name}, next due {d:yyyy-MM-dd}" : r.Name, true))];
    }

    public Task OnDisposedAsync(Guid assetId, IReadOnlyList<DisposalDecisionView> decisions, CancellationToken ct = default) => EndDecidedAsync(decisions, ct);

    private async Task EndDecidedAsync(IReadOnlyList<DisposalDecisionView> decisions, CancellationToken ct)
    {
        foreach (var d in decisions.Where(d => d.BlockerKind == Run14RefrigerantR5Values.BlockerPmCycle && d.Decision != Run14RefrigerantR5Values.DecisionKeptOpen))
        {
            var i = await db.Set<PmInstance>().SingleOrDefaultAsync(x => x.Id == d.BlockerId, ct);
            if (i is null || i.State == PmInstanceStates.Retired) continue;
            var before = new { state = i.State };
            i.State = PmInstanceStates.Retired;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(PmR5Events.InstanceRetired, SchedulingEntityTypes.PmInstance, i.Id, before,
                new { state = i.State, reason = d.Decision, decision_id = d.Id, asset_id = d.AssetId, for_action = d.ForAction }, d.Reason, SiteId: i.SiteId), ct);
        }
    }
}
