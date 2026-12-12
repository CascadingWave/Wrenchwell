using System.Text.Json.Nodes;

namespace Wrenchwell.Modules.Reporting.Contracts;

/// <summary>
/// Run 14 R6 (REF-66; Functional Spec Refrigerant R6 sections 4.5, 8.1): a contributor of sections to the appliance packet (kind appliance) that
/// the core cannot gather generically (a pack module's own tables). The core gathers the asset, its revisions, the pack records named by the
/// class's appliance_file record_types, the pack records' stamps, retention, holds and flags and the audit trail; a contributor answers its own
/// sections for the requester (a section the requester may not see is left out: absent, not blank). <see cref="RequiredPermission"/> (area.verb,
/// e.g. the pack's export verb, F1340) is required at the appliance's site of every contributor's packet (403 otherwise), so the core names no
/// pack verb. Generic: Reporting never names a pack.
/// </summary>
public interface IAppliancePacketSections
{
    /// <summary>The asset class pack item codes whose appliance packets this contributor serves (its pack's classes).</summary>
    IReadOnlyCollection<string> ClassCodes { get; }

    /// <summary>The permission (area.verb) the requester needs at the appliance's site, or null.</summary>
    string? RequiredPermission { get; }

    Task<IReadOnlyList<PacketSectionRows>> GatherAsync(AppliancePacketRequest request, CancellationToken ct = default);
}

/// <summary>The packet being assembled: the appliance, the requester (whose rights decide every section), its site and the as-of instant.</summary>
public sealed record AppliancePacketRequest(Guid AssetId, Guid RequesterId, Guid SiteId, DateTimeOffset AsOf);

/// <summary>
/// One section's rows (the section code is one of PacketSectionRules.ApplianceSections; rows with the same code from the core and a
/// contributor are concatenated), display columns, and the ids whose audit events belong in the packet's audit trail.
/// </summary>
public sealed record PacketSectionRows(string Section, string Title, IReadOnlyList<JsonObject> Rows, IReadOnlyList<string> Columns, IReadOnlyList<Guid> TrailIds);

/// <summary>
/// Run 13b R4 (HCF-40; Functional Spec Healthcare R4 section 2.6): a contributor of sections to the site file packet (kind site_file) that the
/// core cannot gather generically (a pack module's own tables, not pack records). The core gathers the pack records of the record types the pack
/// content's site_file block names per section, at the site, created or occurring in the range, read for the requester; a contributor answers
/// its own sections for the requester (a section the requester may not see is left out: absent, not blank). <see cref="RequiredPermission"/>
/// (area.verb) is required at the site of every contributor's packet. Generic: Reporting never names a pack.
/// </summary>
public interface ISiteFilePacketSections
{
    /// <summary>The record type codes whose site file sections this contributor serves (it is asked when one of them is named by the site_file block).</summary>
    IReadOnlyCollection<string> RecordTypeCodes { get; }

    /// <summary>The permission (area.verb) the requester needs at the site, or null.</summary>
    string? RequiredPermission { get; }

    Task<IReadOnlyList<PacketSectionRows>> GatherAsync(SiteFilePacketRequest request, CancellationToken ct = default);
}

/// <summary>
/// Run 15 R8 (FDA-52, PD29; spec Pack D R8 3.5): a contributor of sections to the instrument packet (kind instrument) of an asset whose class
/// declares an instrument_file: the calibrations, their points and certificates, the readings taken with the instrument, the impact lists, the
/// linked corrective actions and the review tasks (a pack module's reads, for the requester; a section it leaves out is listed empty). The core
/// writes the instrument, the retention and the audit trail. <see cref="ClassCodes"/> are the class pack item codes it serves.
/// </summary>
public interface IInstrumentPacketSections
{
    IReadOnlyCollection<string> ClassCodes { get; }

    Task<IReadOnlyList<PacketSectionRows>> GatherAsync(InstrumentPacketRequest request, CancellationToken ct = default);
}

/// <summary>The instrument packet being assembled: the instrument, the requester, its site and the as-of instant.</summary>
public sealed record InstrumentPacketRequest(Guid AssetId, Guid RequesterId, Guid SiteId, DateTimeOffset AsOf);

/// <summary>The site file packet being assembled: the site, the date range (site-local dates, inclusive; null = open), the requester and the as-of instant.</summary>
public sealed record SiteFilePacketRequest(Guid SiteId, DateOnly? From, DateOnly? To, Guid RequesterId, DateTimeOffset AsOf);

/// <summary>Run 13b R4 (HCF-40, spec 2.6, 6): the site file packet's size refusal (before the build) and its own-unit audit row.</summary>
public static class SiteFilePacketCodes
{
    /// <summary>422: the counted attachment bytes of the requested range exceed the per-ZIP cap; nothing is queued (ask for a narrower range).</summary>
    public const string TooLarge = "packet_too_large";

    /// <summary>The refusal row (own unit; payload reason and counts only).</summary>
    public const string Refused = "reporting.packet.refused";

    /// <summary>The hard cap of attachment bytes per site file ZIP (product limit, spec 2.6; not a regulatory value).</summary>
    public const long MaxAttachmentBytes = 250L * 1024 * 1024;
}
