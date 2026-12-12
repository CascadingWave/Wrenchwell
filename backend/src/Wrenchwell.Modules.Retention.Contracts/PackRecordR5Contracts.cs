using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>
/// Run 14 R5 (spec 4; G1, G2): a generic hook of the pack record create and final signature, called by the pack record services in the record's own
/// transaction. A module registers one for the record types it knows (<see cref="Handles"/>); core code never names a record type.
/// <see cref="PrepareCreateAsync"/> runs before the insert, after the occurrence, snapshot and layout checks (it may set system fields in
/// <c>fields</c>; it throws a coded exception to refuse); <see cref="CreatedAsync"/> after the insert and its created audit row.
/// <see cref="PrepareFinalSignAsync"/> runs at the FINAL signature inside the signing transaction, after the asset row is taken FOR UPDATE and
/// before the layout's sign_preconditions, the lock and the on_lock effects: the fields it answers are written into the record's fields first
/// (so the preconditions and effects read them); a thrown CodedException is the refusal (audited records.signature.refused in its own unit).
/// </summary>
public interface IPackRecordTypeHook
{
    bool Handles(string recordTypeCode);

    /// <summary>
    /// Right after the fields are merged (before the list, occurrence, snapshot and layout checks): may set system fields; answers the write-once
    /// source_ref to store at the insert (null for none). The column is immutable after the insert (M236 tg_immutable_source_ref), so a key is
    /// set here or never; a 23505 on ux_pack_record_source_ref answers 409 source_ref_exists.
    /// </summary>
    Task<string?> PrepareCreateAsync(PackRecordHookContext c, Dictionary<string, string?> fields, CancellationToken ct = default);

    Task CreatedAsync(PackRecordHookContext c, CancellationToken ct = default) => Task.CompletedTask;

    Task<IReadOnlyDictionary<string, string?>?> PrepareFinalSignAsync(PackRecordHookContext c, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, string?>?>(null);

    /// <summary>
    /// Run 13b R2 (additive): after the final signature is stored, in its transaction (the record as signed, derived fields included). A hook
    /// writes its audit rows HERE, never in <see cref="PrepareFinalSignAsync"/>: an audit row written before the separation and credential
    /// checks holds the audit chain head, and the own-unit refusal row of a refused signing would wait behind it (REF-48-AC3).
    /// </summary>
    Task FinalSignedAsync(PackRecordHookContext c, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>
    /// Run 15 R7 (FDA-36; spec 3.4; additive): an edit of an open record, after the generic merge and checks, before the save (<paramref name="c"/>
    /// is the record before the edit). A thrown CodedException refuses the edit; nothing is written here (no audit row).
    /// </summary>
    Task PrepareEditAsync(PackRecordHookContext c, IReadOnlyDictionary<string, string?> before, Dictionary<string, string?> after, CancellationToken ct = default) =>
        Task.CompletedTask;
}

/// <summary>A pack record as the R5 hook sees it (RecordId null before the insert; Now is the database clock at the signature).</summary>
public sealed record PackRecordHookContext(Guid? RecordId, string RecordTypeCode, Guid SiteId, Guid? AssetId, IReadOnlyDictionary<string, string?> Fields, int LayoutVersion,
    Guid ActorId, ActorKind ActorKind, string SiteTimeZone, DateTimeOffset Now)
{
    /// <summary>Run 13b R1 (HCF-12, additive): the record's location node (null when it has none).</summary>
    public Guid? LocationNodeId { get; init; }
}

/// <summary>Run 14 R5 (spec 7): the generic events of the round's core glue.</summary>
public static class PackRecordR5Events
{
    /// <summary>Any pack record effect applied (kind, target, asset, record id), in the record's transaction.</summary>
    public const string EffectApplied = "records.packeffect.applied";

    public static readonly string[] All = [EffectApplied];
}

/// <summary>Run 14 R5 (spec 5): the generic refusal codes of the sign preconditions and the signing-path template check.</summary>
public static class PackRecordR5Codes
{
    public const string TemplateRequired = "template_required";
    public const string LinkedEntryNotHeld = "linked_entry_not_held";
    public const string EntryNotCurrent = "entry_not_current";
    public const string EntryNotLinkedOnDate = "ald_not_linked_on_date";
    public const string EffectFailed = "effect_failed";
    public const string SourceRefExists = "source_ref_exists";
}
