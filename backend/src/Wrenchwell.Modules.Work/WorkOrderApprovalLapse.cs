using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using AP = Wrenchwell.Modules.Work.Contracts.WorkOrderApprovalStates;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// AP6 lapse (Run 3 R3b, WOM-34-AC4; spec 6.3 and 10.3 ApprovalLapseJobs), one organization per call, inside its tenant scope
/// as the system job, with the injected clock. An exempt_pending round whose due-by has passed becomes exempt_lapsed once
/// (lapsed_at), audited workorders.approval.lapsed on the approval row, and the site's supervisors are told once
/// (work_order_after_fact_due). A lapsed round is never due again, so a re-run is a no-op; one savepoint per round, so one
/// failing order does not stop the others. The order may still be approved after the fact (AP5 from exempt_lapsed).
/// </summary>
public sealed class ApprovalLapse(AppDbContext db, IAuditWriter audit, WorkOrderNotices notices, IClock clock, ILogger<ApprovalLapse> log)
{
    private const string Savepoint = "work_order_approval_lapse";

    public sealed record Result(int Lapsed, int Failed);

    public async Task<Result> RunAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var ids = await db.Set<WorkOrderApproval>().AsNoTracking().Where(a => a.State == AP.ExemptPending && a.DueBy != null && a.DueBy < now)
            .OrderBy(a => a.DueBy).Select(a => a.Id).ToListAsync(ct);
        int lapsed = 0, failed = 0;
        foreach (var id in ids)
        {
            var tx = db.Database.CurrentTransaction;
            if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
            try
            {
                if (await LapseIfDueAsync(id, now, ct)) lapsed++;
                if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
                db.ChangeTracker.Clear();
                log.LogError(ex, "Approval lapse failed for approval {ApprovalId}", id);
            }
        }

        if (lapsed > 0) log.LogInformation("Approval lapse job marked {Count} round(s) lapsed", lapsed);
        return new Result(lapsed, failed);
    }

    private async Task<bool> LapseIfDueAsync(Guid approvalId, DateTimeOffset now, CancellationToken ct)
    {
        var a = await db.Set<WorkOrderApproval>().SingleAsync(x => x.Id == approvalId, ct);
        if (a.DueBy is not { } due || !WorkOrderApprovalRules.IsLapsed(a.State, due, now)) return false;
        var w = await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == a.WorkOrderId, ct);
        a.State = AP.ExemptLapsed;
        a.LapsedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ApprovalLapsed, WorkEntityTypes.Approval, a.Id, new { state = AP.ExemptPending },
            new { work_order_id = w.Id, number = w.Number, approval_id = a.Id, round = a.Round, state = a.State, due_by = due, lapsed_at = now },
            "The after-the-fact approval window passed", SiteId: w.SiteId), ct);
        await notices.AfterFactDueAsync(w, a.Id, due, ct);
        log.LogInformation("Work order {WorkOrderId} after-the-fact approval lapsed (due {DueBy})", w.Id, due);
        return true;
    }
}
