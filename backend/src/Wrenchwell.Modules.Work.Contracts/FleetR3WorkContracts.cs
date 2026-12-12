namespace Wrenchwell.Modules.Work.Contracts;

// ---------- Run 13 R3 (Pack B Fleet: FLT-19; Functional Spec Fleet R3 sections 3.5, 4, 7; contract 2, 7). Generic: the pack's custom_fields
// item and its per-type mapping carry the data; no pack or field code is named here. ----------

/// <summary>The audit events of the round the Work module owns (contract 2; each a backticked row of docs/audit/event-catalog.md).</summary>
public static class FleetMaintenanceEvents
{
    /// <summary>A pack-provisioned work order field got its value: stamped from the type mapping at create (source type_mapping) or set by a person.</summary>
    public const string NatureAssigned = "workorders.nature.assigned";

    /// <summary>Run 13 R4 (FLT-45, F1221): the responsible brake inspector of a work order set (default at assignment or a person's change; old, new, reason).</summary>
    public const string BrakeInspectorSet = "workorders.workorder.brake_inspector_set";

    /// <summary>A switch-on provisioned the organization's custom field of a pack custom_fields item (and its per-type requirement rows).</summary>
    public const string FieldProvisioned = "config.customfield.provisioned";
}

/// <summary>The sources of a stamped pack field value (workorders.nature.assigned source).</summary>
public static class PackFieldValueSources
{
    public const string TypeMapping = "type_mapping";
    public const string Person = "person";
}
