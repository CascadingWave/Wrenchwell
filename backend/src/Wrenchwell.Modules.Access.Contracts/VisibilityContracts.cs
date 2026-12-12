namespace Wrenchwell.Modules.Access.Contracts;

// Run 9 R4 (PEN-32; Addendum D14): record and field visibility. One seam (IRecordVisibility) driven by app.visibility_rule: a record type with
// a live visible_only rule is visible only to holders of a named role; a field with a live hide rule is hidden from a person all of whose
// roles it names. Oracle-free: a hidden record answers the same 404 as an unknown id and never counts, filters or searches; a hidden field is
// absent and answers the same 422 unknown_field as an unknown one. The existing hand-coded masks (costs, internal comments) are not rewritten.

/// <summary>The R4 access audit events (spec 7); each is backticked in docs/audit/event-catalog.md.</summary>
public static class AccessR4Events
{
    public const string VisibilityRuleCreated = "access.visibilityrule.created";
    public const string VisibilityRuleUpdated = "access.visibilityrule.updated";
    public const string VisibilityRuleRetired = "access.visibilityrule.retired";
}

/// <summary>The R4 visibility problem codes (spec 5).</summary>
public static class VisibilityCodes
{
    public const string NeedsRole = "visibility_rule_needs_role";
    public const string RuleInvalid = "visibility_rule_invalid";
    public const string UnknownField = "unknown_field";
    public const string ConcurrentUpdate = "concurrent_update";

    /// <summary>The one answer of an unknown or hidden field (the same text for both; the name is the only difference).</summary>
    public static string UnknownFieldText(string field) => $"There is no field {field} on this record type.";
}

/// <summary>The vocabularies of app.visibility_rule (M097 CHECKs).</summary>
public static class VisibilityValues
{
    public const string RecordType = "record_type";
    public const string Field = "field";
    public const string VisibleOnly = "visible_only";
    public const string Hide = "hide";
    public const string EntityType = "visibility_rule";
}

/// <summary>D14: what the acting person may see of pack records; read fresh for every request (no cache across requests).</summary>
public interface IRecordVisibility
{
    /// <summary>The record type codes hidden from the actor (visible_only rules naming none of the actor's roles).</summary>
    Task<IReadOnlySet<string>> HiddenTypesAsync(CancellationToken ct = default);

    /// <summary>The field codes of <paramref name="recordTypeCode"/> hidden from the actor (every role of the actor hides it).</summary>
    Task<IReadOnlySet<string>> HiddenFieldsAsync(string recordTypeCode, CancellationToken ct = default);

    /// <summary>Run 9 Gate 4 V3, V4: the record type codes hidden from a named person (a packet's requester, a reminder's recipient), by the same rules.</summary>
    Task<IReadOnlySet<string>> HiddenTypesForAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Run 9 Gate 4 V3: the field codes of <paramref name="recordTypeCode"/> hidden from a named person, by the same rules.</summary>
    Task<IReadOnlySet<string>> HiddenFieldsForAsync(Guid userId, string recordTypeCode, CancellationToken ct = default);

    /// <summary>
    /// Run 12 R6 (F907, SAF-65e): the record type codes hidden from the actor whose visible_only rules are owner visible: the creator of a
    /// record of such a type still reads, lists and searches their own records (PackRecordService only; every other caller keeps hiding the type).
    /// </summary>
    Task<IReadOnlySet<string>> OwnerVisibleTypesAsync(CancellationToken ct = default);
}

/// <summary>
/// Run 9 Gate 4 V13: whether the acting person sees a pack record by the one detail rule of GET /pack-records/{id} (site view, the type's
/// visibility, an external read account's scope, a sign-only person's assigned slots). For modules that name pack records without owning them
/// (a calculation run's subject). A system job sees every record.
/// </summary>
public interface IPackRecordSubjectGate
{
    /// <summary>The ids of <paramref name="packRecordIds"/> the actor sees (an unknown id is not in the answer).</summary>
    Task<IReadOnlySet<Guid>> VisibleAsync(IReadOnlyCollection<Guid> packRecordIds, CancellationToken ct = default);
}

public sealed record SaveVisibilityRule(string? SubjectKind, string? SubjectCode, string? FieldCode, Guid? RoleId, string? Effect, string? Note, int? RowVersion);

public sealed record RetireVisibilityRule(string? Reason);

public sealed record VisibilityRuleView(Guid Id, string SubjectKind, string SubjectCode, string? FieldCode, Guid? RoleId, string? RoleName, string Effect, string? Note,
    DateTimeOffset? RetiredAt, string? RetireReason, DateTimeOffset CreatedAt, int RowVersion);
