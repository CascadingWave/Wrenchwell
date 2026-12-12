using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 4 R6b (Planning spec 7.6, 7.8; K119, K121, K125, K126): the readiness port of Modules.Scheduling. The qualification check is the Run 3
/// WOM-11 hook (the order type's required qualifications, IQualificationCheck: warnings only, D6). Force ready writes the three M054 columns of
/// the order (set together; a second force overwrites them) and the order's field_changed event with the readiness before and after in its
/// payload (spec 10 gap G-2: no new audit name). Scope and scheduling.edit are the caller's (checked before the port is called).
/// </summary>
public sealed partial class WorkOrderService : IWorkOrderReadinessPort
{
    private const string ReadinessForcedField = "readiness_forced";

    private static readonly string[] ForceSealed = [S.Completed, S.Closed, S.Cancelled, S.Declined];

    async Task<IReadOnlyList<QualificationNotice>> IWorkOrderReadinessPort.QualificationNoticesAsync(Guid userId, IReadOnlyCollection<Guid> requiredTypeIds, CancellationToken ct)
    {
        if (requiredTypeIds.Count == 0) return [];
        var warnings = await qualifications.CheckAssignmentAsync(userId, requiredTypeIds, ct);
        var typeIds = await db.Set<Qualification>().AsNoTracking().Where(q => q.UserId == userId).Select(q => new { q.Id, q.QualificationTypeId }).ToDictionaryAsync(q => q.Id, q => q.QualificationTypeId, ct);
        var names = await db.Set<QualificationType>().AsNoTracking().Where(t => requiredTypeIds.Contains(t.Id)).Select(t => new { t.Id, t.Name }).ToListAsync(ct);
        return [.. warnings.Select(q => new QualificationNotice(q.QualificationId,
            q.QualificationId is { } qid && typeIds.TryGetValue(qid, out var tid) ? tid : names.FirstOrDefault(n => n.Name == q.TypeName)?.Id,
            q.TypeName, q.Status, q.ExpiresOn, q.Message))];
    }

    async Task<ReadinessOverride> IWorkOrderReadinessPort.ForceReadyAsync(Guid workOrderId, string reason, IReadOnlyDictionary<string, object?> readiness, CancellationToken ct)
    {
        var w = await db.Set<WorkOrder>().SingleOrDefaultAsync(x => x.Id == workOrderId, ct) ?? throw new NotFoundException(Entity);
        if (ForceSealed.Contains(w.Status)) throw new CodedException(409, "wo_not_schedulable", "This work order is completed, closed, cancelled or declined: its readiness cannot be forced.");
        var old = new Dictionary<string, object?>
        {
            [ReadinessForcedField] = w.ReadinessForcedAt is not null, ["readiness_forced_at"] = w.ReadinessForcedAt, ["readiness_forced_by"] = w.ReadinessForcedBy,
            ["readiness_forced_reason"] = w.ReadinessForcedReason,
        };
        w.ReadinessForcedAt = clock.UtcNow;
        w.ReadinessForcedBy = ActorUserId;
        w.ReadinessForcedReason = reason;
        await db.SaveChangesAsync(ct);
        var changed = new Dictionary<string, object?>
        {
            [ReadinessForcedField] = true, ["number"] = w.Number, ["readiness_forced_at"] = w.ReadinessForcedAt, ["readiness_forced_by"] = w.ReadinessForcedBy,
            ["readiness_forced_reason"] = reason, ["readiness"] = readiness,
        };
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.FieldChanged, WorkEntityTypes.WorkOrder, w.Id, old, changed, reason, w.SiteId, ReadinessForcedField), ct);
        log.LogInformation("Work order {WorkOrderId} forced ready", w.Id);
        return new ReadinessOverride(w.Id, w.ReadinessForcedAt, w.ReadinessForcedBy, w.ReadinessForcedReason, w.RowVersion);
    }
}
