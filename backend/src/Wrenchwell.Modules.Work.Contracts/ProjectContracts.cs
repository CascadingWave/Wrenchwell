using System.Text.Json.Serialization;

namespace Wrenchwell.Modules.Work.Contracts;

// ---------- projects (Run 4 R8: WOM-61, WOM-62, WOM-63; Functional Spec Projects v1 sections 5-9; forks K147-K155) ----------

/// <summary>
/// The project audit event catalog (spec 9, registry EXACT; K155 (5)): exactly these nine names, three segments module.entity.transition.
/// Membership rows are written against the PROJECT (entity type project, entity id the project; payload the order id and number). The
/// literals live only here (the registry rule).
/// </summary>
public static class ProjectEvents
{
    public const string Created = "projects.project.created";
    public const string Edited = "projects.project.edited";
    public const string Activated = "projects.project.activated";
    public const string Held = "projects.project.held";
    public const string Closed = "projects.project.closed";
    public const string Cancelled = "projects.project.cancelled";
    public const string MemberAdded = "projects.membership.added";
    public const string MemberRemoved = "projects.membership.removed";
    public const string ExportCreated = "projects.export.created";
}

/// <summary>The audit entity type of every project event (the frontend audit filter lists it).</summary>
public static class ProjectEntityTypes
{
    public const string Project = "project";
}

/// <summary>The refusal codes of the project routes (top-level "code" of the problem body).</summary>
public static class ProjectCodes
{
    public const string InvalidTransition = "invalid_transition";
    public const string ReadOnly = "project_read_only";
    public const string NotOpenForMembers = "project_not_open";
    public const string MembersSealed = "project_sealed";
    public const string InOtherProject = "wo_in_other_project";
    public const string SiteNotInProject = "wo_site_not_in_project";
    public const string OrderSealed = "wo_sealed";
    public const string NotMember = "wo_not_member";
    public const string CrossProjectParent = "cross_project_parent";
    public const string SiteHasMembers = "site_has_members";
    public const string ClientIdConflict = "client_id_conflict";
    public const string NotFound = "not_found";
}

/// <summary>POST /projects and PUT /projects/{id} (spec 5.1). <see cref="Id"/> is the client UUIDv7 of an idempotent create; <see cref="RowVersion"/> on PUT.</summary>
public sealed record ProjectBody(
    Guid? Id,
    string? Name,
    string? Description,
    Guid? OwnerUserId,
    Guid[]? SiteIds,
    DateOnly? PlannedStart,
    DateOnly? PlannedEnd,
    decimal? PlannedBudgetCost,
    decimal? PlannedHours,
    string? BudgetRef,
    int? RowVersion = null);

/// <summary>POST /projects/{id}/transition: to = active | on_hold | closed | cancelled (resume = active from on_hold).</summary>
public sealed record ProjectTransitionRequest(string? To, string? Reason, int? RowVersion);

/// <summary>POST /projects/{id}/orders (link) and /orders/remove (unlink, reason when an order is In progress).</summary>
public sealed record ProjectOrdersRequest(Guid[]? WorkOrderIds, string? Reason = null);

/// <summary>A member order as the project shows it (visible orders only: the caller's work order sites).</summary>
public sealed record ProjectMemberView(
    Guid Id, string Number, string Title, string Status, string StatusLabel, Guid SiteId, string SiteName, string? AssetName, DateOnly? DueDate, bool Overdue,
    Guid? ParentWorkOrderId);

/// <summary>
/// The project as the caller may see it. Money (<see cref="PlannedBudgetCost"/>) is OMITTED without work_orders.view_costs (spec 3.7, K155 (6)).
/// <see cref="PartialView"/> says some member orders sit at sites the caller cannot see, WITHOUT any count of them (K154, R-J3); the counts and
/// <see cref="Orders"/> are over the visible orders only. <see cref="Orders"/> is null on a list row.
/// </summary>
public sealed record ProjectView(
    Guid Id,
    string Code,
    string Name,
    string? Description,
    string State,
    Guid OwnerUserId,
    string OwnerName,
    bool OwnerActive,
    IReadOnlyList<Guid> SiteIds,
    IReadOnlyList<string> SiteNames,
    DateOnly? PlannedStart,
    DateOnly? PlannedEnd,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PlannedBudgetCost,
    decimal? PlannedHours,
    string? BudgetRef,
    string? HoldReason,
    string? CancelReason,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset? ClosedAt,
    string? ClosedByName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? OpenOrdersAtClose,
    int OrderCount,
    int OpenOrderCount,
    int? ProgressPercent,
    bool PartialView,
    bool CostsVisible,
    DateTimeOffset CreatedAt,
    int RowVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ProjectMemberView>? Orders = null);

public sealed record ProjectList(IReadOnlyList<ProjectView> Items, int Total);

/// <summary>A refused order of a bulk link or unlink (each order is evaluated on its own).</summary>
public sealed record ProjectOrderRefusal(Guid WorkOrderId, string? Number, string Code, string Message);

/// <summary>The answer of a link or unlink: the orders changed, the refusals with reasons, and the project now.</summary>
public sealed record ProjectOrdersResult(IReadOnlyList<Guid> Added, IReadOnlyList<Guid> Removed, IReadOnlyList<ProjectOrderRefusal> Refused, ProjectView Project);

/// <summary>The answer of a transition: the project now; on close, the open member orders it listed (none of them is closed, WOM-63).</summary>
public sealed record ProjectTransitionResult(ProjectView Project, IReadOnlyList<ProjectMemberView> OpenOrders, string? Note);

/// <summary>One member order of the roll-up (the drill-down: "one trusted number with a path to why"). Money omitted without view_costs.</summary>
public sealed record ProjectRollupLine(
    Guid WorkOrderId, string Number, string Title, string Status, Guid SiteId, string SiteName, decimal LaborHours,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LaborCost,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? OtherCost,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? TotalCost,
    int PartLineCount, decimal DowntimeHours, bool RateMissing, bool CostFrozen,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PartsCost = null, // Run 5 R3 (WOM-62): known parts cost of the order
    bool PartsNotAvailable = false);

/// <summary>
/// GET /projects/{id}/rollup (WOM-62, spec 7.3, K148, K155): computed at read time over the member orders the caller can see; nothing is stored.
/// Labour = time entry hours x rate snapshot (the frozen close-time figure for a Closed order); parts are reported as lines (count and
/// quantity) and are NOT in the total ("Parts not included", Run 5); total = labour + other. A missing rate is "Rate missing", never 0.
/// Money keys are OMITTED (not null) without work_orders.view_costs. Capital cost classification is deferred (K155 (4)).
/// </summary>
public sealed record ProjectRollupView(
    Guid ProjectId,
    bool CostsVisible,
    string Currency,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LaborCost,
    decimal LaborHours,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? OtherCost,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? TotalCost,
    int PartLineCount,
    decimal PartQuantity,
    string PartsNote,
    decimal DowntimeHours,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PlannedBudgetCost,
    decimal? PlannedHours,
    bool RateMissing,
    bool PartialView,
    int OrderCount,
    DateTimeOffset AsOf,
    IReadOnlyList<ProjectRollupLine> Orders,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PartsCost = null, // Run 5 R3 (WOM-62, RS11): sum of the known parts cost
    int PartsNotAvailableCount = 0); // visible orders with used parts whose cost is not known (Run 3/4 closed orders, text lines without cost)

/// <summary>A count of visible member orders by work order status.</summary>
public sealed record ProjectStatusCount(string Status, string Label, int Count);

/// <summary>
/// GET /projects/{id}/progress (WOM-63, spec 7.4, K149, K154): counts over the VISIBLE member orders only. Percent = (completed + closed) /
/// (all except cancelled and declined), rounded to a whole number; null with no such order (no division by zero). Overdue = open orders
/// whose due date passed in the order's site zone. Partial view carries no count of hidden orders.
/// </summary>
public sealed record ProjectProgressView(
    Guid ProjectId, int Total, int Open, int Completed, int Closed, int Cancelled, int Declined, int Overdue, int? Percent, string Formula, bool PartialView,
    IReadOnlyList<ProjectStatusCount> ByStatus);
