namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>
/// Run 12 R2c (SAF-52, F534, S28): one permit of a work order's safety closure as the mobile feed carries it - the order's own permit, a
/// linked permit, or an asset or location permit of the order's assets or location (SubjectKind work_order, asset or location_node). Status is
/// the stored status; HardStop, OfflineAllowed and OfflineStalenessMinutes are the permit's template version data.
/// </summary>
public sealed record PermitClosureItem(Guid WorkOrderId, Guid PermitId, string? PermitNumber, string Status, DateTimeOffset? ExpiresAt, string? TemplateCode, bool HardStop,
    bool OfflineAllowed, int? OfflineStalenessMinutes, string SubjectKind);
