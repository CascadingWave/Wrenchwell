using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using CS = Wrenchwell.Modules.Work.Contracts.ResponseClockStates;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// CL5 breach (WOM-06-AC3; spec 6.5 and 10.3), one organization per call, inside its tenant scope as the system job, with
/// the injected clock. A running clock whose counted minutes reach its snapshotted target is set breached once (breached_at),
/// audited once (workorders.clock.breached on the clock row) and its breach notice (work_order.clock_breached) goes once to
/// the active users holding the Supervisor/Approver baseline role who may see work orders at the order's site (Developer
/// ruling). Breach action "escalate" sends the same notice; onward escalation is the notification service's escalation
/// rule for that type when an administrator has set one (the existing escalation_rule pattern), so with no rule it
/// behaves as notify supervisor. A breached clock is never due again, so a re-run is a no-op; one savepoint per clock, so
/// one failing order does not stop the others.
/// </summary>
public sealed class WorkOrderClockBreach(
    AppDbContext db, IAuditWriter audit, INotifier notifier, IAccessEvaluator evaluator, WorkOrderClocks clocks, IClock clock, ILogger<WorkOrderClockBreach> log, DeadlineClocks deadlines)
{
    public const string NotificationType = NotificationTypes.WorkOrderClockBreached;
    private const string Savepoint = "work_order_clock_breach";

    public sealed record Result(int Breached, int Failed);

    private readonly Dictionary<Guid, IReadOnlyList<Guid>> _supervisors = [];

    public async Task<Result> RunAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var ids = await db.Set<WorkOrderClock>().AsNoTracking().Where(c => c.RuleType == "minutes" && c.State == CS.Running && c.BreachedAt == null) // Run 4 R1a: response clocks only (deadline clocks have their own breach)
            .OrderBy(c => c.StartedAt).Select(c => c.Id).ToListAsync(ct);
        int breached = 0, failed = 0;
        foreach (var id in ids)
        {
            var tx = db.Database.CurrentTransaction;
            if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
            try
            {
                if (await BreachIfDueAsync(id, now, ct)) breached++;
                if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
                db.ChangeTracker.Clear();
                log.LogError(ex, "Response clock breach check failed for clock {ClockId}", id);
            }
        }

        if (breached > 0) log.LogInformation("Response clock job breached {Count} clock(s)", breached);
        var (deadlineBreached, deadlineFailed) = await deadlines.BreachDueAsync(ct); // Run 4 R1b DC5: deadline clocks, by the site-local date (one savepoint per clock, F8)
        return new Result(breached + deadlineBreached, failed + deadlineFailed);
    }

    private async Task<bool> BreachIfDueAsync(Guid clockId, DateTimeOffset now, CancellationToken ct)
    {
        var row = await db.Set<WorkOrderClock>().SingleAsync(c => c.Id == clockId, ct);
        if (WorkOrderClocks.ToState(row) is not { } state) return false;
        var w = await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == row.WorkOrderId, ct);
        var count = await clocks.CounterAsync(w.SiteId, state.Basis, ct);
        if (!ResponseClock.IsDue(state, now, count)) return false;

        var elapsed = ResponseClock.ElapsedMinutes(state, now, count);
        var after = ResponseClock.Breach(state, now);
        WorkOrderClocks.Apply(row, after);
        await db.SaveChangesAsync(ct);

        var action = await db.Set<WorkOrderPrioritySetting>().AsNoTracking().Where(s => s.PriorityValueId == w.PriorityId).Select(s => s.BreachAction).SingleOrDefaultAsync(ct)
                     ?? WorkOrderClocks.Parameters(row).Action ?? BreachActions.NotifySupervisor;
        var recipients = await SupervisorsAsync(w.SiteId, ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockBreached, WorkEntityTypes.Clock, row.Id, new { state = CS.Running },
            new
            {
                work_order_id = w.Id, number = w.Number, state = row.State, breached_at = row.BreachedAt, target_minutes = after.TargetMinutes, basis = after.Basis,
                counted_minutes = Math.Round(elapsed, 2), breach_action = action, notified = recipients.Count,
            }, SiteId: w.SiteId), ct);

        if (recipients.Count > 0)
        {
            var labels = await (from v in db.Set<ConfigListValue>().AsNoTracking() where v.Id == w.PriorityId select v.Label).SingleOrDefaultAsync(ct) ?? string.Empty;
            var site = await db.Set<LocationNode>().AsNoTracking().Where(n => n.Id == w.SiteId).Select(n => n.Name).SingleOrDefaultAsync(ct) ?? string.Empty;
            var data = new Dictionary<string, string>
            {
                ["number"] = w.Number, ["title"] = w.Title, ["priority"] = labels, ["site"] = site,
                ["target"] = after.TargetMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture), ["link"] = $"/work-orders/{w.Id}",
            };
            await notifier.NotifyAsync(new NotifyRequest(NotificationType, recipients, data, WorkEntityTypes.WorkOrder, w.Id, $"{NotificationType}:{row.Id}"), ct);
        }

        log.LogInformation("Work order {WorkOrderId} response clock breached ({Action})", w.Id, action);
        return true;
    }

    /// <summary>Active users holding the Supervisor/Approver baseline role who may see work orders at the site (looked up once per site per run).</summary>
    private async Task<IReadOnlyList<Guid>> SupervisorsAsync(Guid siteId, CancellationToken ct)
    {
        if (_supervisors.TryGetValue(siteId, out var cached)) return cached;
        var now = clock.UtcNow;
        var candidates = await (from ra in db.Set<RoleAssignment>()
                                join r in db.Set<Role>() on ra.RoleId equals r.Id
                                join u in db.Set<AppUser>() on ra.UserId equals u.Id
                                where r.Baseline && r.Name == BaselineRoles.Supervisor && r.Status == "active" && u.Status == "active" && u.Id != SystemActor.Id
                                      && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                                select u.Id).Distinct().ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var userId in candidates)
        {
            if ((await evaluator.ForUserAsync(userId, null, ct)).HasForSite(Areas.WorkOrders, Actions.View, siteId)) result.Add(userId);
        }

        _supervisors[siteId] = result;
        return result;
    }
}
