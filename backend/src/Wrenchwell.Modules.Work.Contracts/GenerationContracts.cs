namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>G4 delta review (CR-13): the actor name suffix of WorkOrderGeneration.AsSystemAsync (PM Generate now, PM follow-ups); the PM loop guard (K59) matches it.</summary>
public static class PmWorkActor
{
    public const string Suffix = "(pm)";
}

// Run 4 R3 (PMS-10; Addendum D2, D3): the ONE creation path for generated orders, reachable from other modules through this interface
// (the module-reference rule forbids calling WorkOrderService from another module), and the transition listeners other modules use to
// follow an order (PM completion, cancel, reopen).

/// <summary>
/// A generated work order. <see cref="Id"/> is the pm_cycle id (UUIDv7, deterministic per cycle: a retry or a second worker replays the
/// same id and the creation routine answers Replayed). Source is pm (or rule from R7), generated true, planned work forced true. The order
/// starts Draft; when <see cref="AutoApprove"/> is true AND the type needs no approval it is approved by the system transition (the system
/// actor never approves an order that needs approval, D2). <see cref="ChecklistTemplateIds"/> holds the job plan and, for a nested PM, the
/// absorbed children's task groups (PMS-08).
/// </summary>
public sealed record GenerateWorkOrder(
    Guid Id, string Title, string? Description, Guid TypeId, Guid PriorityId, Guid LocationId, IReadOnlyList<Guid> AssetIds, DateOnly DueDate,
    decimal? EstimatedHours, IReadOnlyList<Guid> ChecklistTemplateIds, Guid? WorkOrderTemplateId, Guid PmScheduleId, Guid PmCycleId, bool AutoApprove,
    Guid? AssigneeTeamId, string Source = WorkOrderSources.Pm, IReadOnlyList<GeneratedPartLine>? PartLines = null, // R4 (K60): PM part lines copied at generation
    IReadOnlyList<GeneratedStopLine>? StopLines = null); // R5 (K82): a route order: each stop's checklist is copied onto that stop's asset line only

/// <summary>Run 4 R5 (PMS-24, K82): one asset stop of a route order; its checklist template (published version in force) lands on the stop's asset line.</summary>
public sealed record GeneratedStopLine(Guid AssetId, Guid? ChecklistTemplateId);

/// <summary>
/// Run 4 R5 (WOM-50 IS7, PMS-23 / K79, K81): a corrective order raised by an inspection through the one creation routine, as the system actor
/// (the person who recorded the fail or submitted the check may hold no work order verb): a failed periodic inspection (source follow_up,
/// parent = the inspection's generated order when there is one) or a pre-use check defect (source failed_step). Type Corrective, never planned,
/// Draft. <see cref="Id"/> is the client id (a replay of the same id answers the first order).
/// </summary>
public sealed record InspectionOrderRequest(Guid Id, string Title, string? Description, Guid LocationId, IReadOnlyList<Guid> AssetIds, Guid PriorityId, string Source,
    Guid? ParentWorkOrderId, string? FailureOriginKind = null, Guid? FailureOriginId = null); // Run 15 F1701: the failure event the order was made from (an inspection), for the failure observers' dedupe

public interface IInspectionOrderPort
{
    Task<GeneratedWorkOrder> CreateCorrectiveAsync(InspectionOrderRequest request, CancellationToken ct = default);
}

/// <summary>
/// Run 12 R6 (SAF-66 AC1, D8): a corrective work order a PERSON raises from a pack record (an incident investigation): type Corrective, source
/// follow_up, Draft, in the normal planner flow, due on <see cref="DueOn"/> when given. Created as the calling person (work_orders.create at the
/// location's site is checked by the creation routine), in the caller's unit of work.
/// </summary>
public sealed record CorrectiveWorkOrderRequest(string? Title, string? Description, Guid? PriorityId, Guid LocationId, IReadOnlyList<Guid> AssetIds, DateOnly? DueOn);

/// <summary>Run 12 R6 (SAF-66, D8): the corrective work order port other modules use (the Retention module's pack record service).</summary>
public interface ICorrectiveWorkOrders
{
    Task<GeneratedWorkOrder> CreateCorrectiveAsync(CorrectiveWorkOrderRequest request, CancellationToken ct = default);
}

/// <summary>Run 4 R4 (PMS-17, K60): a PM part line copied onto the generated order (work_order_part_line source pm, pm_part_line_id set, entered by the system actor).</summary>
public sealed record GeneratedPartLine(Guid PmPartLineId, string? ItemCode, string Description, decimal Quantity, string Unit);

/// <summary>Run 4 R4 (PMS-12 AC6, K50): the transition code of a corrected completion instant filed by addendum on a closed order (not a status step).</summary>
public static class WorkOrderCompletionCorrection
{
    public const string Transition = "completion_corrected";
}

public sealed record GeneratedWorkOrder(Guid Id, string Number, string Status, bool Replayed);

public interface IWorkOrderGenerator
{
    Task<GeneratedWorkOrder> GenerateAsync(GenerateWorkOrder request, CancellationToken ct = default);
}

/// <summary>
/// One committed status step of an order, raised in the same transaction after the step's audit (listeners write in that transaction too).
/// <see cref="Finding"/> is the PM finding chosen at completion (nothing, minor, major; PMS-16), null otherwise.
/// </summary>
public sealed record WorkOrderTransitionEvent(
    Guid WorkOrderId, string Number, Guid SiteId, Guid? PmScheduleId, Guid? PmCycleId, string Transition, string From, string To, DateTimeOffset OccurredAt,
    string? ReasonCode, string? ReasonText, string? Finding = null, string? FindingNote = null);

public interface IWorkOrderTransitionListener
{
    Task OnTransitionAsync(WorkOrderTransitionEvent e, CancellationToken ct = default);
}

/// <summary>PMS-16: the finding values of a PM order at completion (no default; "nothing" is an explicit value).</summary>
public static class PmFindings
{
    public const string Nothing = "nothing";
    public const string Minor = "minor";
    public const string Major = "major";
    public static readonly string[] All = [Nothing, Minor, Major];
}

/// <summary>Run 13 R2 (FLT-27): one step of a defect work order: the pack step code of the check template step it copies and the step's label (the defect).</summary>
public sealed record DefectOrderStep(string StepCode, string Label);

/// <summary>
/// Run 13 R2 (FLT-27 AC1 to AC3; FL12): the corrective order of reported defects, through the one creation routine as the system actor (the
/// driver holds no work order verb): the type and priority by their list codes (pack data; the first priority when the code is absent), never
/// from the driver; source failed_step; the order's safety flag from the asset; one step per defect copied from the check template's step of
/// the defect's group (pack step code) with the defect as its label. <see cref="Id"/> is the client id (a replay answers the first order).
/// </summary>
public sealed record DefectWorkOrderRequest(Guid Id, string Title, string? Description, Guid AssetId, string TypeCode, string? PriorityCode, string? ChecklistTemplateCode,
    IReadOnlyList<DefectOrderStep> Steps);

public interface IDefectWorkOrders
{
    Task<GeneratedWorkOrder> CreateFromDefectsAsync(DefectWorkOrderRequest request, CancellationToken ct = default);

    /// <summary>"id|number|status" of the orders (unknown ids are absent; no permission check, the caller read the source record).</summary>
    Task<IReadOnlyList<(Guid Id, string Number, string Status)>> StatesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

    /// <summary>The people who recorded the steps of the orders (the doers: completed_by of a step with a result).</summary>
    Task<IReadOnlySet<Guid>> DoersAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);
}
