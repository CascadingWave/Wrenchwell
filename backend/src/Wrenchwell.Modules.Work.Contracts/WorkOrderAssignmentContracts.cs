namespace Wrenchwell.Modules.Work.Contracts;

// ---------- assignment and the unassigned queue (Functional Spec Work Orders v1 sections 6.2 and 7.3; R3b contract F47, F48) ----------

/// <summary>The stored states of app.work_order_assignment (spec 6.2; "inactive assignee" is active with assignee_inactive_at set).</summary>
public static class WorkOrderAssignmentStates
{
    public const string Active = "active";
    public const string Released = "released";
    public const string Superseded = "superseded";
}

/// <summary>What the pure rules need of one assignment row (no database).</summary>
public sealed record AssignmentSnapshot(Guid Id, Guid? UserId, Guid? TeamId, string State, DateTimeOffset? AssigneeInactiveAt);

/// <summary>
/// The assignment decisions as pure functions (spec 6.2 AS1-AS5, 6.1 WO9; WOM-09, WOM-11). The database side of the pick
/// race (ux_work_order_assignment_pick, the order row lock) lives in the service; these decide what is allowed.
/// </summary>
public static class WorkOrderAssignmentRules
{
    /// <summary>Spec 6.2: the statuses whose orders can sit in the unassigned queue.</summary>
    public static IReadOnlyList<string> QueueStatuses { get; } = [WorkOrderStatuses.Approved, WorkOrderStatuses.Planned, WorkOrderStatuses.Scheduled];

    /// <summary>A row with a live assignee: active and not flagged inactive (AS5).</summary>
    public static bool IsLive(AssignmentSnapshot row) => row.State == WorkOrderAssignmentStates.Active && row.AssigneeInactiveAt is null;

    /// <summary>Spec 6.2: in the queue = a queue status and no live row (a flagged inactive assignee does not count).</summary>
    public static bool InUnassignedQueue(string status, IReadOnlyList<AssignmentSnapshot> rows) =>
        QueueStatuses.Contains(status) && !rows.Any(IsLive);

    /// <summary>AS1: exactly one of person or team.</summary>
    public static bool ValidTarget(Guid? userId, Guid? teamId) => userId.HasValue != teamId.HasValue;

    /// <summary>AS1 guard: null when the order accepts an assignment; else wo_sealed (closed, cancelled, declined).</summary>
    public static string? AssignRefusal(string status) => WorkOrderStatuses.IsSealed(status) ? WorkOrderCodes.Sealed : null;

    /// <summary>
    /// AS2 guard: null when a pick is allowed; wo_already_taken when a live person row exists; wo_not_in_queue when the status
    /// is not a queue status or a team holds the order (a member starts it instead).
    /// </summary>
    public static string? PickRefusal(string status, IReadOnlyList<AssignmentSnapshot> rows)
    {
        if (!QueueStatuses.Contains(status)) return WorkOrderCodes.NotInQueue;
        var live = rows.Where(IsLive).ToList();
        if (live.Any(r => r.UserId is not null)) return WorkOrderCodes.AlreadyTaken;
        return live.Count > 0 ? WorkOrderCodes.NotInQueue : null;
    }

    /// <summary>
    /// AS3 guard: null when allowed; "forbidden" when the caller is neither the row's person nor holds work_orders.assign;
    /// assignment_not_active when the row is not active; wo_in_progress when the order is In progress and the row's person is
    /// the executor, unless the caller is a supervisor.
    /// </summary>
    public static string? ReleaseRefusal(AssignmentSnapshot row, Guid caller, bool callerMayAssign, bool callerIsSupervisor, string status, Guid? executorUserId)
    {
        if (row.UserId != caller && !callerMayAssign) return WorkOrderCodes.Forbidden;
        if (row.State != WorkOrderAssignmentStates.Active) return WorkOrderCodes.AssignmentNotActive;
        if (status == WorkOrderStatuses.InProgress && row.UserId is { } person && person == executorUserId && !callerIsSupervisor) return WorkOrderCodes.InProgress;
        return null;
    }

    /// <summary>AS3 / AS5: the order returns to the queue when no other live row remains once this row leaves.</summary>
    public static bool ReturnsToQueue(IReadOnlyList<AssignmentSnapshot> rows, Guid leavingRowId) =>
        !rows.Any(r => r.Id != leavingRowId && IsLive(r));

    /// <summary>WOM-11-AC4: the qualification warning is shown once per order and assignee.</summary>
    public static bool ShouldWarn(Guid userId, IEnumerable<Guid> alreadyWarnedOnThisOrder) => !alreadyWarnedOnThisOrder.Contains(userId);

    /// <summary>The stored warning code of a qualification warning status (expired, expiring, missing).</summary>
    public static string WarningCode(string status) => "qualification_" + status;
}

/// <summary>
/// POST /work-orders/{id}/assignments (AS1): people and/or one team in one call, each evaluated separately. With
/// qualification warnings, <see cref="AcknowledgeWarnings"/> true and a <see cref="Reason"/> are needed, else nothing is assigned.
/// </summary>
public sealed record AssignRequest(IReadOnlyList<Guid>? UserIds, Guid? TeamId, bool? AcknowledgeWarnings, string? Reason);

/// <summary>POST /work-orders/{id}/pick (AS2): the caller takes an order from the unassigned queue.</summary>
public sealed record PickRequest(int? RowVersion, bool? AcknowledgeWarnings, string? Reason);

/// <summary>POST /work-orders/{id}/assignments/{assignmentId}/release (AS3).</summary>
public sealed record ReleaseAssignmentRequest(string? Reason);

/// <summary>POST /work-orders/{id}/assignments/{assignmentId}/reassign (AS4): exactly one of person or team.</summary>
public sealed record ReassignRequest(Guid? UserId, Guid? TeamId, bool? AcknowledgeWarnings, string? Reason);

/// <summary>An active assignee as the order's assignee panel shows it (kind person or team; inactive = deactivated, AS5).</summary>
public sealed record WorkOrderAssigneeView(Guid AssignmentId, string Kind, Guid? UserId, Guid? TeamId, string Name, bool Inactive, IReadOnlyList<string> WarningCodes,
    string Origin, DateTimeOffset AssignedAt, string? AssignedByName);

/// <summary>A person or team that was not assigned, with the reason (the rest of the call still succeeds).</summary>
public sealed record AssignmentRefusal(Guid? UserId, Guid? TeamId, string Code, string Message);

/// <summary>A qualification warning of the assignment check (the IQualificationCheck shape; expiresOn yyyy-MM-dd).</summary>
public sealed record AssignmentWarning(Guid UserId, Guid? QualificationId, string TypeName, string Status, DateOnly? ExpiresOn, string Message);

/// <summary>The answer of an assignment: the rows created, the refusals and the warnings that were acknowledged.</summary>
public sealed record AssignResult(IReadOnlyList<WorkOrderAssigneeView> Assignments, IReadOnlyList<AssignmentRefusal> Refused, IReadOnlyList<AssignmentWarning> Warnings,
    WorkOrderView Order);

/// <summary>
/// GET /work-orders/{id}/assignment-check?userId=: the warnings, and whether an acknowledgement is needed (once per order and person). Run 9
/// R4-FIX2 R4-2: <paramref name="Blocked"/> is true when a block requirement row refuses this person (assigning answers 409
/// qualification_required whatever the acknowledgement), with the refusal's text in <paramref name="BlockedMessage"/>.
/// </summary>
public sealed record AssignmentCheckResult(Guid UserId, IReadOnlyList<AssignmentWarning> Warnings, bool AcknowledgementNeeded, bool Blocked = false, string? BlockedMessage = null);
