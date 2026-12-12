namespace Wrenchwell.Modules.Work.Contracts;

// Run 4 R6b (Functional Spec Planning v1 sections 7.6, 7.8; forks K119, K121, K125, K126): the readiness side of the order that
// Modules.Scheduling reaches through this port (the module-reference rule: Scheduling never references Work or Identity types). The
// qualification check is the Run 3 WOM-11 hook (IQualificationCheck, warnings only, D6); the "force ready" override is the three M054
// columns of app.work_order (set together, cleared on a reschedule by the schedule port); its history rides the order's
// workorders.workorder.field_changed event (spec 10 gap G-2: no new audit name).

/// <summary>One qualification warning of a person for an order's required qualifications (missing, expired or expiring; never a block).</summary>
public sealed record QualificationNotice(Guid? QualificationId, Guid? QualificationTypeId, string TypeName, string Status, DateOnly? ExpiresOn, string Message);

/// <summary>The order's force-ready override after a write (the three M054 columns) and its new row version.</summary>
public sealed record ReadinessOverride(Guid WorkOrderId, DateTimeOffset? ForcedAt, Guid? ForcedBy, string? Reason, int RowVersion);

public interface IWorkOrderReadinessPort
{
    /// <summary>The WOM-11 warnings of a person for the required types (IQualificationCheck.CheckAssignmentAsync); empty when none are required.</summary>
    Task<IReadOnlyList<QualificationNotice>> QualificationNoticesAsync(Guid userId, IReadOnlyCollection<Guid> requiredTypeIds, CancellationToken ct = default);

    /// <summary>
    /// K121 force ready: writes readiness_forced_at / _by / _reason (a second force overwrites them) and the order's
    /// workorders.workorder.field_changed event (field readiness_forced) with <paramref name="readiness"/> (the evaluated readiness before and
    /// after) in its payload, in the caller's unit of work. A completed, closed, cancelled or declined order answers 409.
    /// </summary>
    Task<ReadinessOverride> ForceReadyAsync(Guid workOrderId, string reason, IReadOnlyDictionary<string, object?> readiness, CancellationToken ct = default);
}
