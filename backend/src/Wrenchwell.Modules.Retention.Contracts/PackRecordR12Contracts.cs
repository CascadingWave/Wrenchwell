using System.Text.Json;

namespace Wrenchwell.Modules.Retention.Contracts;

// Run 12 R1c (S5a to S5f, S27, S42; forks F500 to F504, F522, F588 to F590; R1 spec sections 2.2, 2.4, 3.2, 3.3, 5, 7): pack record links,
// repeating entries, lock on signing and the incident warning. Event names are three segments; each is backticked in docs/audit/event-catalog.md.

/// <summary>The audit events of the R1c pack record foundation (F500, F501, F504, F589).</summary>
public static class PackRecordR12Events
{
    public const string LinkAdded = "records.packlink.added";
    public const string LinkEnded = "records.packlink.ended";
    public const string EntryAdded = "records.packentry.added";
    public const string EntryStatusChanged = "records.packentry.status_changed";
    public const string Locked = "records.packrecord.locked";
}

/// <summary>The problem codes of R1c (spec 5; F501, F503, F504, F590).</summary>
public static class PackRecordR12Codes
{
    public const string RecordLocked = "record_locked";
    public const string RecordLockedText = "This record is signed and locked. Add an addendum with a reason instead of editing it.";

    /// <summary>
    /// Run 12 Gate 4 (CSE-7, Developer ruling F1067): once a slot of the record is signed, its fields and entries no longer change (except the
    /// fields and entry kinds its layout keeps after the lock), so a later signature never seals content an earlier signer did not see.
    /// </summary>
    public const string RecordPartiallySigned = "record_partially_signed";
    public const string RecordPartiallySignedText = "A signature is already on this record. Its answers and entries no longer change; add them before the first signature.";

    /// <summary>Run 12 Gate 4 (CSE-9): a procedure header is approved, signed and closed only through its procedure revision.</summary>
    public const string ProcedureRouteRequired = "procedure_route_required";
    public const string ProcedureRouteRequiredText = "This is a procedure header. Approve it through its procedure revision, not on the record screen.";
    public const string RequiredFieldsMissing = PackCertifyRules.Code;
    public const string LinkExists = "link_exists";
    public const string EntryDuplicate = "entry_duplicate";
    public const string EntryImmutable = "entry_immutable";

    /// <summary>Run 12 R5 (S39): a closing status refused while the layout's close requirements are open (the body lists each open item).</summary>
    public const string CloseRequirementsOpen = "close_requirements_open";

    /// <summary>Run 12 R5 (F504): an entry kind kept by its own routes (dedicated_route) is not written through the generic entry routes.</summary>
    public const string EntryDedicatedRoute = "entry_dedicated_route";

    /// <summary>Run 13 R2 (FLT-31 AC6): an entry of an append_only kind never changes (409).</summary>
    public const string EntryAppendOnly = "entry_append_only";
    public const string TemplateRequired = "template_required";
    public const string TemplateRequiredText = "This record type is kept by people holding one of its role templates at this site.";
    public const string NotSlotSigner = "not_slot_signer";
    public const string NotSlotSignerText = "Only the person named for this slot on the record signs it.";

    /// <summary>Run 12 R1d (F606): the refusal named in a fields_invalid problem when a reference names no record of the organization.</summary>
    public const string FieldRefInvalid = "field_ref_invalid";
}

/// <summary>The audit entity types of the R1c child rows (the child id is the entity id; the record id is in the payload).</summary>
public static class PackRecordR12EntityTypes
{
    public const string Link = "pack_record_link";
    public const string Entry = "pack_record_entry";
}

// ---------- views and requests ----------

/// <summary>A warning built in code from a layout warning rule (S42): code, the date of the matching record and a fixed message; never free text.</summary>
public sealed record PackRecordWarningView(string Code, string OccurredOn, string Message);

public sealed record PackRecordLinkView(Guid Id, string LinkKind, Guid TargetId, int? TargetRevisionNo, string? Role, DateTimeOffset CreatedAt, Guid CreatedBy,
    DateTimeOffset? EndedAt, Guid? EndedBy, string? EndedReason);

public sealed record AddPackRecordLink(string? LinkKind, Guid? TargetId, int? TargetRevisionNo, string? Role);

public sealed record EndPackRecordLink(string? Reason);

public sealed record PackRecordEntryView(Guid Id, string EntryKind, int Seq, IReadOnlyDictionary<string, string?> Fields, string Status, Guid ActorUserId, DateTimeOffset OccurredAt,
    DateTimeOffset? RecordedAt, bool PostLock, Guid? RefEntryId, DateTimeOffset? StatusChangedAt, Guid? StatusChangedBy, string? StatusReason, DateTimeOffset? StatusOccurredAt)
{
    /// <summary>Run 14 R4 (REF-44-AC3): what an entry hook said about the saved entry (a warning code and the ids it names), or null.</summary>
    public PackEntryHookResult? Hook { get; init; }
}

/// <summary>The fields are JSON strings as record fields (D3); a client recordedAt is not read (the database clock is, A2).</summary>
public sealed record AddPackRecordEntry(string? EntryKind, IReadOnlyDictionary<string, JsonElement>? Fields, DateTimeOffset? OccurredAt, Guid? RefEntryId,
    string? Status = null); // Run 14 R4 (H6): the initial status of a kind with initial_statuses (a test held or failed)

/// <summary>Only the status moves (S5c): a body that carries <see cref="Fields"/> is refused entry_immutable.</summary>
public sealed record ChangePackRecordEntryStatus(string? Status, string? Reason, DateTimeOffset? OccurredAt, JsonElement? Fields = null);
