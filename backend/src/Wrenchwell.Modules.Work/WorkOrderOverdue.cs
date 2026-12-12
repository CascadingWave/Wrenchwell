using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// fn-wom-jobs overdue notices (Run 3 R3b, WOM-33-AC3; spec 7.7 and 10.3 WorkOrderOverdueJobs), one organization per call,
/// inside its tenant scope as the system job, with the injected clock. An open order (approved to on hold) whose due date is
/// before its site's business date is announced (work_order_overdue) to its assignees and the site's supervisors once per
/// order per site business date: the notification dedupe key carries the date, so the bookkeeping is the notification itself
/// and a re-run on the same date is a no-op. One savepoint per order, so one failing order does not stop the others.
/// </summary>
public sealed class WorkOrderOverdue(AppDbContext db, WorkOrderNotices notices, IClock clock, ILogger<WorkOrderOverdue> log)
{
    private const string Savepoint = "work_order_overdue";

    private static readonly string[] OpenStatuses = [S.Approved, S.Planned, S.Scheduled, S.InProgress, S.OnHold];

    public sealed record Result(int Orders, int Notified, int Failed);

    public async Task<Result> RunAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var candidates = await db.Set<WorkOrder>().AsNoTracking().Where(w => OpenStatuses.Contains(w.Status) && w.DueDate != null)
            .Select(w => new { w.Id, w.SiteId, w.DueDate }).ToListAsync(ct);
        var dates = new Dictionary<Guid, DateOnly>();
        int orders = 0, notified = 0, failed = 0;
        foreach (var c in candidates)
        {
            if (!dates.TryGetValue(c.SiteId, out var siteDate)) dates[c.SiteId] = siteDate = await notices.SiteDateAsync(c.SiteId, now, ct);
            if (c.DueDate >= siteDate) continue;
            var tx = db.Database.CurrentTransaction;
            if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
            try
            {
                var w = await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == c.Id, ct);
                notified += await notices.OverdueAsync(w, siteDate, ct);
                orders++;
                if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
                db.ChangeTracker.Clear();
                log.LogError(ex, "Overdue notice failed for work order {WorkOrderId}", c.Id);
            }
        }

        if (notified > 0) log.LogInformation("Overdue job: {Orders} overdue order(s), {Notified} new notice(s)", orders, notified);
        return new Result(orders, notified, failed);
    }
}
