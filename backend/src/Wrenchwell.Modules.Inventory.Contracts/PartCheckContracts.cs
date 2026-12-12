namespace Wrenchwell.Modules.Inventory.Contracts;

// ---------- Run 9 R6 (PEN-46, AM-18, RS-19; D18, D29; forks K713, K715; M100) ----------

/// <summary>The R6 audit events of part checks (three segments; docs/audit/event-catalog.md).</summary>
public static class PartCheckEvents
{
    public const string Created = "inventory.partcheck.created";
    public const string Updated = "inventory.partcheck.updated";
    public const string Retired = "inventory.partcheck.retired";
    public const string Warned = "inventory.partcheck.warned";

    /// <summary>Run 15 R5 (FDA-10, spec Pack D R5 4.6): a stored warning of a check naming a notice type raised its notice (once per warning).</summary>
    public const string Noticed = "inventory.partcheck.noticed";

    /// <summary>Run 15 R5 (FDA-10, spec Pack D R5 3.7): a switched-on pack's part_checks item became the organization's check (once; never recreated).</summary>
    public const string Provisioned = "inventory.partcheck.provisioned";
}

/// <summary>Run 15 R5 (FDA-09, F1617): POST /parts/{id}/food-grade: the protected attribute's only change path (a person, a reason, the row version).</summary>
public sealed record SetFoodGrade(bool? Value, string? Reason, int? RowVersion);

/// <summary>Run 15 R5 (FDA-09, F1617; spec Pack D R5 4.5): the protected food_grade attribute of a part.</summary>
public static class FoodGradeRules
{
    /// <summary>The Run 9 part attribute (RS-19) this protection covers.</summary>
    public const string Attribute = "food_grade";

    /// <summary>422 food_grade_protected: the attribute name plus the protection (named once from the attribute).</summary>
    public const string ProtectedCode = Attribute + "_protected";
    /// <summary>409 food_grade_stale (Run 15 R5, F1680): the row version moved since the part was read; named from the attribute like ProtectedCode.</summary>
    public const string StaleCode = Attribute + "_stale";
    public const string ProtectedText = "Food grade is changed on its own screen with a reason (POST /parts/{id}/food-grade), never through the part edit.";
    public const string ChangedEvent = "inventory.part.foodgrade_changed";
    public const string RefusedEvent = "inventory.part.foodgrade_refused";
    public const int ReasonMin = 3;
    public const int ReasonMax = 500;
}

/// <summary>Entity types of the part check events.</summary>
public static class PartCheckEntityTypes
{
    public const string Check = "part_flag_check";
    public const string Warning = "part_check_warning";
}

/// <summary>The part check codes and texts (R6Support T7).</summary>
public static class PartCheckCodes
{
    public const string WarningReasonRequired = "warning_reason_required";
    public const string NotFound = "part_check_not_found";
    public const string AttributeUnknown = "check_attribute_unknown";
    public const string FoodGradeUnknownText = "Food-grade is not recorded for this part and the storeroom holds food-contact material.";

    /// <summary>Run 15 R5 (FDA-10, RC5; spec Pack D R5 4.6): the not-recorded wording for an asset target (the storeroom wording stays for a storeroom).</summary>
    public const string FoodGradeUnknownAssetText = "Food-grade is not recorded for this part and the asset is a food-contact surface";
    public const string ReasonText = "Give a reason of at least 3 characters to go ahead despite the warning.";
    public const int ReasonMin = 3;
    public const int ReasonMax = 1000;
}

/// <summary>The movement a check is evaluated on: its event (issue or receipt), the movement kind, the site and the work order of an issue.</summary>
public sealed record PartCheckContext(string Event, string MovementKind, Guid SiteId, Guid? WorkOrderId = null);

/// <summary>One part moved to (or held by) one target: an asset (issue) or a storeroom (receipt).</summary>
public sealed record PartCheckItem(Guid PartId, string TargetKind, Guid TargetId);

/// <summary>A warning of an active check on one item.</summary>
public sealed record PartCheckWarningFact(Guid CheckId, Guid PartId, string TargetKind, Guid TargetId, string Message);

/// <summary>
/// Run 9 R6 (PEN-46, D29; the sanctioned hook seam): a pack's part attribute check at receipt and issue. It warns, never stops: when an active
/// check of a pack that is on at the movement's site finds the part's attribute different from the required value (or not recorded) and the
/// target carries the check's flag, the movement needs a reason of 3 characters or more (422 warning_reason_required with the warning texts,
/// nothing moved); with the reason the movement goes ahead and each warning is stored and audited in the same transaction.
/// </summary>
public interface IPartAttributeCheck
{
    /// <summary>The warnings of the movement; throws 422 warning_reason_required when there are warnings and the reason is missing or short.</summary>
    Task<IReadOnlyList<PartCheckWarningFact>> EvaluateAsync(PartCheckContext context, IReadOnlyList<PartCheckItem> items, string? warningReason, CancellationToken ct = default);

    /// <summary>Stores and audits the acknowledged warnings (call after the movement succeeded, in its transaction); nothing when there are none.</summary>
    Task RecordAsync(PartCheckContext context, IReadOnlyList<PartCheckWarningFact> warnings, string? warningReason, CancellationToken ct = default);
}

// ---------- administration (inventory.administer) ----------

public sealed record SavePartCheck(string? PackCode, string? PartAttribute, bool? RequiredValue, string? TargetFlagCode, string? AppliesTo, IReadOnlyList<string>? OnEvents,
    string? Message, int? RowVersion = null);

public sealed record RetirePartCheck(string? Reason);

public sealed record PartCheckView(Guid Id, string PackCode, string PartAttribute, bool RequiredValue, string TargetFlagCode, string AppliesTo, IReadOnlyList<string> OnEvents,
    string Message, bool Active, DateTimeOffset? RetiredAt, string? RetireReason, int RowVersion);
