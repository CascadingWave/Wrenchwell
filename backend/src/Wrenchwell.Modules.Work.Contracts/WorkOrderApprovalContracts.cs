namespace Wrenchwell.Modules.Work.Contracts;

// ---------- approval before work (Functional Spec Work Orders v1 sections 6.1 WO2/WO4/WO5/WO18 and 6.3 AP1-AP7; R3b contract F49) ----------

/// <summary>The states of app.work_order_approval (spec 6.3).</summary>
public static class WorkOrderApprovalStates
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Declined = "declined";
    public const string ExemptPending = "exempt_pending";
    public const string ExemptApproved = "exempt_approved";
    public const string ExemptLapsed = "exempt_lapsed";
    public const string Superseded = "superseded";

    public static readonly string[] All = [Pending, Approved, Declined, ExemptPending, ExemptApproved, ExemptLapsed, Superseded];

    /// <summary>The states of an open round (one per order).</summary>
    public static readonly string[] Open = [Pending, ExemptPending, ExemptLapsed];
}

/// <summary>
/// The approval decisions as pure functions (spec 6.3). Amounts are decimal USD; the threshold and the after-the-fact window
/// are rule data (rule set workorders.approval) passed in by the caller, never literals here. "At or above" the threshold
/// applies; the due-by instant itself is still inside the window.
/// </summary>
public static class WorkOrderApprovalRules
{
    /// <summary>Spec 6.3: by type, or by an estimate at or above the threshold; no threshold or no estimate never applies by cost.</summary>
    public static bool Applies(bool typeApprovalRequired, decimal? estimatedCost, decimal? thresholdUsd) =>
        typeApprovalRequired || (thresholdUsd is { } t && estimatedCost is { } e && e >= t);

    /// <summary>
    /// AP7: an estimate edit after approval opens round n + 1 when the latest round is approved, a threshold is set, the new
    /// estimate is at or above it and higher than the approved estimate snapshot.
    /// </summary>
    public static bool NeedsReapproval(string? latestState, decimal? approvedEstimate, decimal? newEstimate, decimal? thresholdUsd) =>
        latestState == WorkOrderApprovalStates.Approved && thresholdUsd is { } t && newEstimate is { } n && n >= t && n > (approvedEstimate ?? decimal.Zero);

    /// <summary>WO9 / AP7: start is blocked while a round after the first is pending (the order stays Approved).</summary>
    public static bool StartBlocked(string? latestState, int latestRound) => latestState == WorkOrderApprovalStates.Pending && latestRound > 1;

    /// <summary>WO18 / AP4 guard: null when allowed; exemption_not_emergency; exemption_not_configured when the window is unset.</summary>
    public static string? ExemptionRefusal(bool priorityIsEmergency, decimal? afterFactHours)
    {
        if (!priorityIsEmergency) return WorkOrderCodes.ExemptionNotEmergency;
        return afterFactHours is null ? WorkOrderCodes.ExemptionNotConfigured : null;
    }

    /// <summary>AP4: due-by = the exemption time plus the window (fractional hours allowed).</summary>
    public static DateTimeOffset DueBy(DateTimeOffset exemptedAt, decimal afterFactHours) =>
        exemptedAt.AddTicks((long)decimal.Round(afterFactHours * TimeSpan.TicksPerHour));

    /// <summary>AP6: exempt_pending and now later than due-by; never twice.</summary>
    public static bool IsLapsed(string state, DateTimeOffset dueBy, DateTimeOffset now) => state == WorkOrderApprovalStates.ExemptPending && now > dueBy;

    /// <summary>
    /// F49 separation: approve_own_order when the actor, or the approver the actor stands in for (delegation), created the order
    /// or is the requester of its linked request; else null.
    /// </summary>
    public static string? SeparationRefusal(Guid actor, Guid? onBehalfOf, Guid createdBy, Guid? requesterUserId)
    {
        bool Own(Guid person) => person == createdBy || (requesterUserId is { } r && person == r);
        return Own(actor) || (onBehalfOf is { } o && Own(o)) ? WorkOrderCodes.ApproveOwnOrder : null;
    }

    /// <summary>AP7 round numbering: the first round is 1, each re-approval adds one.</summary>
    public static int NextRound(int? lastRound) => (lastRound ?? 0) + 1;
}

/// <summary>POST /work-orders/{id}/approval/approve and /approval/exempt.</summary>
public sealed record ApprovalDecisionRequest(int? RowVersion);

/// <summary>POST /work-orders/{id}/approval/decline: a value of the Decline reason list and/or a text (Other needs the text).</summary>
public sealed record ApprovalDeclineRequest(Guid? ReasonId, string? ReasonText, int? RowVersion);

/// <summary>
/// The newest approval round of an order as the detail shows it ("Approved - re-approval pending" when <see cref="Round"/> &gt; 1
/// is pending). <see cref="ThresholdUsd"/> and <see cref="EstimateUsd"/> are snapshots (cost fields: omitted without view_costs).
/// </summary>
public sealed record WorkOrderApprovalView(
    Guid Id, int Round, string State, bool TypeRequired,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? ThresholdUsd,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? EstimateUsd,
    DateTimeOffset RequestedAt, DateTimeOffset? DueBy,
    Guid? DecidedBy, string? DecidedByName, string? DecidedForName, DateTimeOffset? DecidedAt, string? Reason);

/// <summary>One row of the approvals page (scr-wom-approval; tabs pending, reapproval, after_fact, lapsed).</summary>
public sealed record ApprovalQueueItem(
    Guid WorkOrderId, Guid ApprovalId, string Number, string Title, string Status, Guid SiteId, string SiteName, string PriorityLabel, bool Emergency, int Round,
    string State,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? ThresholdUsd,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? EstimateUsd,
    DateTimeOffset RequestedAt, DateTimeOffset? DueBy, string CreatedByName, int RowVersion);

public sealed record ApprovalQueuePage(IReadOnlyList<ApprovalQueueItem> Items, int Total);

/// <summary>The tabs of the approvals page.</summary>
public static class ApprovalQueueTabs
{
    public const string Pending = "pending";
    public const string Reapproval = "reapproval";
    public const string AfterFact = "after_fact";
    public const string Lapsed = "lapsed";

    public static readonly string[] All = [Pending, Reapproval, AfterFact, Lapsed];
}
