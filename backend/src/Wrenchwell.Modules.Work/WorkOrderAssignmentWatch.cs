using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using A = Wrenchwell.Modules.Work.Contracts.WorkOrderAssignmentStates;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// AS5 (Run 3 R3b, WOM-09-AC4; spec 6.2 and 10.3 AssigneeDeactivatedJobs): an active assignment of a deactivated person is
/// flagged (assignee_inactive_at; "Assignee deactivated"), audited workorders.assignment.assignee_deactivated on the row, and the
/// order's creator (the planner) is told. The order returns to the unassigned queue by itself when no other live assignee
/// remains (the queue is computed). REUSE the R2a deactivation listener: the flag is set in the deactivation's own transaction;
/// the job sweeps whatever was missed (a deactivation before this round, or by a path without the listener). Idempotent: a
/// flagged row is never flagged again. Orders that are closed, cancelled or declined are left alone (their rows are history).
/// </summary>
public sealed class AssigneeDeactivation(AppDbContext db, IAuditWriter audit, WorkOrderNotices notices, IClock clock, ILogger<AssigneeDeactivation> log)
{
    private static readonly string[] Sealed = [S.Closed, S.Cancelled, S.Declined];

    public sealed record Result(int Flagged);

    /// <summary>The job: every live row whose person is deactivated.</summary>
    public async Task<Result> RunAsync(CancellationToken ct = default) => new(await FlagAsync(null, ct));

    /// <summary>The listener: the rows of one person just deactivated.</summary>
    public Task<int> FlagUserAsync(Guid userId, CancellationToken ct = default) => FlagAsync(userId, ct);

    private async Task<int> FlagAsync(Guid? userId, CancellationToken ct)
    {
        var q = from a in db.Set<WorkOrderAssignment>()
                join u in db.Set<AppUser>() on a.AssigneeUserId equals u.Id
                join w in db.Set<WorkOrder>() on a.WorkOrderId equals w.Id
                where a.State == A.Active && a.AssigneeInactiveAt == null && u.Status == "deactivated" && !Sealed.Contains(w.Status)
                select new { a, u.FullName };
        if (userId is { } only) q = q.Where(x => x.a.AssigneeUserId == only);
        var rows = await q.ToListAsync(ct);
        if (rows.Count == 0) return 0;
        var now = clock.UtcNow;
        foreach (var r in rows) r.a.AssigneeInactiveAt = now;
        await db.SaveChangesAsync(ct);
        foreach (var r in rows)
        {
            var w = await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == r.a.WorkOrderId, ct);
            await audit.WriteAsync(new AuditEntry(WorkOrderEvents.AssignmentAssigneeDeactivated, WorkEntityTypes.Assignment, r.a.Id, new { inactive = false },
                new
                {
                    work_order_id = w.Id, number = w.Number, assignment_id = r.a.Id, assignee_user_id = r.a.AssigneeUserId, state = r.a.State, inactive = true,
                    assignee_inactive_at = now,
                }, "The assignee was deactivated", SiteId: w.SiteId), ct);
            await notices.CreatorAsync(w, $"Assignee deactivated: {r.FullName}", $"deactivated:{r.a.Id:N}", ct);
        }

        log.LogInformation("Flagged {Count} assignment(s) of deactivated people", rows.Count);
        return rows.Count;
    }
}

/// <summary>REUSE the R2a <see cref="IUserDeactivationListener"/>: flags the person's assignments in the deactivation's transaction (AS5).</summary>
public sealed class AssigneeDeactivationWatch(AssigneeDeactivation flags) : IUserDeactivationListener
{
    public async Task UserDeactivatedAsync(Guid userId, CancellationToken ct = default) => await flags.FlagUserAsync(userId, ct);
}
