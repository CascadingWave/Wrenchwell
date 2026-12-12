namespace Wrenchwell.Modules.Work.Contracts;

// Run 4 R7 (PLT-56, PLT-60; Functional Spec Automation v1 sections 6.2 and 6.6; forks K135, K137, K138): the work order side of the automation
// actions, reachable from the Automation module through this interface only (the module reference rule). Every call runs in the caller's
// unit of work as the caller's actor: the engine sets the system actor with ActorKind.Rule and the run id as provenance before calling, so
// the audit rows these writes produce are actor kind rule. No method changes a status, a clock or a due date; the engine refuses those
// before it calls (K138), and these methods accept nothing else.

/// <summary>
/// create_work_order (K135): a Draft order from a work order template, linked to the origin order as its parent (or, for an asset event, on
/// that asset), source rule with <see cref="RunId"/> as created_by_rule_run_id. Title, type, priority, estimate, checklist and planned work
/// come from the template; type and priority fall back to the origin's when the template leaves them open. The location and assets are the
/// origin's (one hop). A required field the template and origin cannot satisfy fails the action with a ValidationException (no partial order).
/// </summary>
public sealed record RuleWorkOrderRequest(Guid Id, Guid TemplateId, Guid RunId, Guid? OriginWorkOrderId, Guid? OriginAssetId);

/// <summary>The outcome of an assign or set-field action: done, or refused with a code (the run records the code, never a message with a person in it).</summary>
public sealed record RulePortResult(bool Done, string? RefusalCode, object? Result);

public interface IWorkOrderRulePort
{
    /// <summary>set_field priority (K135): the order's priority set to <paramref name="priorityId"/> through the office-field path (field_changed audited).</summary>
    Task<RulePortResult> SetPriorityAsync(Guid workOrderId, Guid priorityId, CancellationToken ct = default);

    /// <summary>assign (K135, D5): the order assigned to a TEAM through the ordinary assignment path (AS1); never a named person.</summary>
    Task<RulePortResult> AssignTeamAsync(Guid workOrderId, Guid teamId, CancellationToken ct = default);

    Task<GeneratedWorkOrder> CreateFromTemplateAsync(RuleWorkOrderRequest request, CancellationToken ct = default);
}
