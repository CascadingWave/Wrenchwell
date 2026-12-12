namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>
/// Run 14 R4 (REF-41; Functional Spec Refrigerant R4 sections 2.1, 4.9; Addendum RR15): a work order made from a pack work order template
/// (the template carries its pack code and item code, M241). Generic: the pack and the template item are data the caller passes, never a
/// literal of core code. A person only (403 regulated_action_person_only), work_orders.create at the asset's site (403 otherwise), Draft and
/// unassigned (D5); the caller's id makes the call idempotent (the same id answers the first order with <see cref="PackWorkOrder.Replayed"/>).
/// </summary>
public interface IPackWorkOrders
{
    /// <summary>The order of the active template <paramref name="templateItemCode"/> of <paramref name="packCode"/> on the asset, due <paramref name="dueOn"/>; 422 pack_template_unknown when the organization has no such template.</summary>
    Task<PackWorkOrder> CreateFromTemplateAsync(string packCode, string templateItemCode, Guid assetId, DateOnly? dueOn, Guid id, CancellationToken ct = default);

    /// <summary>Whether the organization holds an active template of the pack item (provisioned at switch-on).</summary>
    Task<bool> TemplateExistsAsync(string packCode, string templateItemCode, CancellationToken ct = default);
}

/// <summary>The made (or replayed) order.</summary>
public sealed record PackWorkOrder(Guid Id, string Number, string Status, Guid? TemplateId, Guid TypeId, bool Replayed);

/// <summary>Run 14 R4 (spec 4.9): the codes and events of the pack work order provisioning.</summary>
public static class PackWorkOrderCodes
{
    public const string TemplateUnknown = "pack_template_unknown";

    /// <summary>A pack work order type provisioned at switch-on or adopt (list value and type setting).</summary>
    public const string TypeProvisioned = "workorders.type.provisioned";

    /// <summary>A pack work order template provisioned at switch-on or adopt.</summary>
    public const string TemplateProvisioned = "workorders.template.provisioned";

    /// <summary>A pack work order template whose definition changed in a newer content version (the template is updated; orders keep their copy).</summary>
    public const string TemplateVersioned = "workorders.template.versioned";
}
