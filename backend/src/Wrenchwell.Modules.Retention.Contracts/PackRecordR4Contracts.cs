namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>
/// Run 14 R4 (spec 1 glue item 2, 4.4; REF-43, REF-44, REF-45): a generic hook of the pack record entries, called by the entry service in the
/// entry's own transaction. A module registers one for the record types it knows (<see cref="Handles"/>); core code never names a record type.
/// <see cref="PrepareAddAsync"/> runs after the layout checks and before the insert (it may refuse with a coded 422 or derive fields);
/// <see cref="AddedAsync"/> after the insert and its audit row (a failure rolls the entry back); the status pair likewise for a status change.
/// </summary>
public interface IPackEntryHook
{
    bool Handles(string recordTypeCode);

    /// <summary>Fields to set on the new entry (derived values replace sent ones), or null; throws to refuse.</summary>
    Task<IReadOnlyDictionary<string, string?>?> PrepareAddAsync(PackEntryHookContext context, CancellationToken ct = default);

    /// <summary>After the insert, same transaction; a result is placed on the answer.</summary>
    Task<PackEntryHookResult?> AddedAsync(PackEntryHookContext context, Guid entryId, CancellationToken ct = default);

    /// <summary>Before a status change is written (after the transition and status field checks); throws to refuse.</summary>
    Task PrepareStatusAsync(PackEntryStatusContext context, CancellationToken ct = default);

    /// <summary>After the status change and its audit row, same transaction.</summary>
    Task StatusChangedAsync(PackEntryStatusContext context, CancellationToken ct = default);
}

/// <summary>A new entry as the hook sees it (the fields as merged and checked; <see cref="Status"/> the initial status).</summary>
public sealed record PackEntryHookContext(Guid RecordId, string RecordTypeCode, Guid SiteId, Guid? AssetId, string EntryKind, string Status, IReadOnlyDictionary<string, string?> Fields,
    DateTimeOffset OccurredAt, Guid? RefEntryId, Guid ActorId, string SiteTimeZone, DateTimeOffset Now);

/// <summary>A status change as the hook sees it (the status fields carried by the change).</summary>
public sealed record PackEntryStatusContext(Guid RecordId, string RecordTypeCode, Guid SiteId, Guid EntryId, string EntryKind, string OldStatus, string NewStatus, string Reason,
    IReadOnlyDictionary<string, string?> StatusFields, Guid ActorId);

/// <summary>What a hook says about the saved entry: a warning code (for example leaks_unresolved), the ids it names and the words.</summary>
public sealed record PackEntryHookResult(string? WarningCode, IReadOnlyList<Guid> Ids, string? Message);

/// <summary>
/// Run 14 R4 (REF-38, spec 2.4 M236, 3.1, 4.1; RR11): the write side of a pack record created ONCE from a source fact (its write-once
/// source_ref) and its follow-up writes made inside a person's request by the module that owns the record type. Each call is in the caller's
/// unit of work and audited there; the caller has decided the person and the verb. Generic: no record type is named here.
/// </summary>
public interface IKeyedPackRecords
{
    /// <summary>
    /// Under an advisory lock of (organization, source_ref): the existing record of the key (Created false), else a new one created through the
    /// pack record create (layout in force, fields checked, records.packrecord.created); a racing insert's 23505 returns the winner.
    /// </summary>
    Task<KeyedPackRecord> GetOrCreateAsync(KeyedPackRecordRequest request, CancellationToken ct = default);

    /// <summary>The record of the key in the organization (any record type of <paramref name="recordTypeCode"/>), or null.</summary>
    Task<Guid?> FindAsync(string recordTypeCode, string sourceRef, CancellationToken ct = default);

    /// <summary>An open link of the record (records.packlink.added); an existing open link of the same kind and target answers it.</summary>
    Task<Guid> LinkAsync(Guid recordId, string linkKind, Guid targetId, string? role, CancellationToken ct = default);

    /// <summary>An entry written by the owning module in a person's request (the actor is the person; post_lock as the kind says), audited records.packentry.added.</summary>
    Task<Guid> AddEntryAsync(Guid recordId, string entryKind, string? status, IReadOnlyDictionary<string, string?> fields, DateTimeOffset occurredAt, Guid? refEntryId,
        CancellationToken ct = default);

    /// <summary>A status move written by the owning module (no transition check), audited records.packentry.status_changed with the reason.</summary>
    Task SetEntryStatusAsync(Guid recordId, Guid entryId, string status, string reason, CancellationToken ct = default);

    /// <summary>A header field set by the owning module (a decided flag), audited records.packrecord.updated with the old and new value and the reason.</summary>
    Task SetFieldAsync(Guid recordId, string field, string? value, string reason, CancellationToken ct = default);

    /// <summary>
    /// Run 13b R2 (HCF-24, spec 3.2): a NON-closing status move written by the owning module (a status the layout names in module_statuses,
    /// which the generic status route refuses), audited records.packrecord.status_changed with the reason; the record row is locked first.
    /// A closing status is reached only by the final signature or the generic close, never here.
    /// </summary>
    Task SetStatusAsync(Guid recordId, string status, string reason, CancellationToken ct = default);

    /// <summary>
    /// Run 15 R7 (FDA-40; spec 4.9): a CLOSING status the layout names in module_statuses, set by the owning module: the record closes and is sealed
    /// as a closing status change seals it (audited records.packrecord.status_changed and records.packrecord.closed with the reason).
    /// </summary>
    Task SealInModuleStatusAsync(Guid recordId, string status, string reason, CancellationToken ct = default);

    /// <summary>Run 15 R7 (FDA-40; Ruling R7-2): a dated note addendum with its reason on a closed record (never reopened), audited records.packaddendum.added.</summary>
    Task<Guid> AddNoteAddendumAsync(Guid recordId, string reason, CancellationToken ct = default);
}

public sealed record KeyedPackRecordRequest(string RecordTypeCode, Guid SiteId, Guid? AssetId, string Title, IReadOnlyDictionary<string, string?> Fields, string SourceRef)
{
    /// <summary>Run 13b R2 (HCF-19, additive): the record's location node (it must belong to the site).</summary>
    public Guid? LocationNodeId { get; init; }
}

public sealed record KeyedPackRecord(Guid Id, bool Created);
