namespace Wrenchwell.Modules.Assets.Contracts;

// Run 9 R2 (PEN-17; Functional Spec Pack enablement R2 sections 2.4, 3.4, 5; forks K516, K518): effective-dated attributes of assets.

/// <summary>The audit events of attribute values (K516: a class of their own; existing asset literals untouched).</summary>
public static class AttributeEvents
{
    public const string Changed = "records.attribute.changed";
    public const string Corrected = "records.attribute.corrected";
    public const string Recomputed = "records.attribute.recomputed";
}

/// <summary>Run 14 R1 (RR4): the attribute definition events of an adopted content version (kept apart from the Run 9 AttributeEvents pin).</summary>
public static class AttributeDefinitionEvents
{
    public const string ChoicesAdded = "records.attribute.choices_added";
}

/// <summary>The problem codes of attribute values (spec 5).</summary>
public static class AttributeCodes
{
    public const string ProtectedActor = "attribute_protected_actor";
    public const string EffectiveDateTaken = "attribute_effective_date_taken";
    public const string AlreadyCorrected = "attribute_already_corrected";
    public const string ReasonRequired = "reason_required";
    public const string ValueInvalid = "value_invalid";

    public const string ProtectedActorText = "This attribute can only be set by a person.";
    public const string ReasonRequiredText = "Say why the old value was wrong.";
}

/// <summary>The edit kinds of an attribute value or a site time zone row: a new value from a date, or the correction of a wrong value.</summary>
public static class AttributeEditKinds
{
    public const string Changed = "changed";
    public const string Correction = "correction";
    public static readonly string[] All = [Changed, Correction];
}

/// <summary>PEN-17: the value of an attribute in force on a date (the correction chain head of the latest changed row on or before it).</summary>
public interface IAttributeValues
{
    Task<string?> ValueAtAsync(string subjectKind, Guid subjectId, string attributeCode, DateOnly asOf, CancellationToken ct = default);
}

public sealed record AttributeValueView(Guid Id, string Code, string? Label, string? Value, DateOnly EffectiveFrom, string EditKind, string? Reason, Guid? SupersedesId,
    string? RecomputeStatus, Guid RecordedBy, DateTimeOffset RecordedAt, string? ValueType);

/// <summary>
/// One row of the Attributes tab (GET /assets/{id}/attributes; PEN-17): every attribute definition of the asset subject kind whose pack is on
/// for the asset's site, with its value in force on the date. Value, effectiveFrom and the recorded-by fields are null while nothing is recorded.
/// </summary>
public sealed record AttributeListRow(Guid? Id, string Code, string Label, string ValueType, short? Scale, bool Protected, string? Value, DateOnly? EffectiveFrom,
    string? EditKind, string? Reason, Guid? SupersedesId, string? RecomputeStatus, Guid? RecordedBy, string? RecordedByName, DateTimeOffset? RecordedAt);

/// <summary>K623: <see cref="SupersedesId"/> (optional) names the value row the person saw and corrects; a correction of a row that is no longer the head of its chain answers 409 attribute_already_corrected (optimistic concurrency).</summary>
public sealed record SetAttributeValue(string? Value, DateOnly? EffectiveFrom, string? EditKind, string? Reason, Guid? SupersedesId = null);
