namespace Wrenchwell.Modules.Reporting.Contracts;

// Run 9 R7 (PEN-48, AM-23; Addendum D1, D23; contract R7Support T3, T9): the cover sheet of a record packet built from a pack-defined list of
// required items. The cover lists facts (present, missing, expired); it never states that a requirement is met.

/// <summary>The R7 reporting audit events (three segments; each is backticked in docs/audit/event-catalog.md).</summary>
public static class ReportingR7Events
{
    public const string CoverBuilt = "reporting.packet.cover_built";
    public const string ItemRegistered = "reporting.packet_item.registered";
    public const string ItemRetired = "reporting.packet_item.retired";
}

/// <summary>The R7 reporting problem codes.</summary>
public static class ReportingR7Codes
{
    public const string ItemKindUnknown = "packet_item_kind_unknown";

    /// <summary>Run 9 R6-FIX (R7-3, G4): a packet required item without a non-empty record_type or item_code.</summary>
    public const string ItemInvalid = "packet_item_invalid";
}

/// <summary>
/// What a finder is asked: one required item of the packet's record (the source reference is the item's JSON object text). Run 9 Gate 4 V3:
/// <paramref name="RequesterId"/> is the packet's requester; a finder reads with that person's visibility (a record the requester cannot see is
/// not found). Review R1-3: required (fail closed): an empty requester finds nothing.
/// </summary>
public sealed record PacketItemQuery(string RecordType, Guid RecordId, string ItemCode, string SourceRef, Guid RequesterId);

/// <summary>
/// What a finder found: the record that satisfies the item, its date and its valid-through date. Run 13b R4 (HCF-40): <paramref name="DueThrough"/>
/// is the next due date the source_ref's due_through_field names on the newest record (the cover reads overdue when it is before the as-of date).
/// </summary>
public sealed record PacketItemFinding(string SourceRecordRef, DateOnly? FoundOn, DateOnly? ValidThrough, DateOnly? DueThrough = null);

/// <summary>
/// PEN-48 (spec 4): finds the record that satisfies one required item of one kind. Implemented by the module owning the records (item kind
/// "record": pack records, Retention). A finder reads only.
/// </summary>
public interface IPacketItemFinder
{
    string ItemKind { get; }

    Task<PacketItemFinding?> FindAsync(PacketItemQuery query, CancellationToken ct = default);
}

/// <summary>GET /packet-required-items: one item of the organization's list.</summary>
public sealed record PacketRequiredItemView(string ItemCode, string Label, string ItemKind, bool NeedsValidThrough, string PackCode, string RecordType, int SortOrder);

/// <summary>One required item that applies to a record at a site (its list row, with the code of the pack that lists it).</summary>
public sealed record RequiredItemRow(string ItemCode, string Label, string ItemKind, string SourceRef, bool NeedsValidThrough, int SortOrder, string PackCode);

/// <summary>
/// PEN-48 (D1, D23): the organization's open required items of a record type that apply at a site (the listing pack in force there),
/// ordered as the cover shows them. Implemented by the pack content module (Retention), which owns the materialized lists.
/// </summary>
public interface IRequiredItemSource
{
    Task<IReadOnlyList<RequiredItemRow>> InForceAsync(string recordType, Guid siteId, CancellationToken ct = default);
}
