namespace Wrenchwell.Modules.Config.Contracts;

// Run 9 R7 (PEN-52, AM-09; Addendum D23, RS; K6 A5, A10, A15; contract R7Support T7, T9): a pack is never switched off while something under
// it is open (open permits, open regulated clocks, pending required signatures, open holds). "Under the pack" reuses the R2 to R5 columns
// (permit_template.pack_id, rules.record_type.pack_code, hold.pack_code) and clock_template.pack_id (M110); null is core and never blocks.

/// <summary>The pack switch audit events: the legacy two-segment change event (K6 A5, kept) and the R7 refusal.</summary>
public static class ConfigEvents
{
    /// <summary>Run 1 (PLT-12): a pack switched on or off for the organization or a site (two segments, kept for the existing rows).</summary>
    public const string PackSwitchChanged = "pack_switch.changed";

    /// <summary>Run 9 R7 (PEN-52-AC5): a switch-off refused because items under the pack are open (committed before the 409).</summary>
    public const string PackSwitchBlocked = "config.pack_switch.blocked";

    /// <summary>Run 14 R1 (REF-02, RR4): an organization or a site moved to a newer content version of a pack that is on.</summary>
    public const string PackContentAdopted = "config.pack_content.adopted";

    /// <summary>Run 14 R1 (REF-02): an adopt refused (a stale preview, a non-person actor); in its own unit.</summary>
    public const string PackContentAdoptRefused = "config.pack_content.adopt_refused";
}

/// <summary>The R7 pack switch problem codes.</summary>
public static class PackSwitchCodes
{
    public const string Blocked = "pack_switch_blocked";
    public const string PackNotActive = "pack_not_active";
}

/// <summary>The kinds of open items that block a switch-off (the counts keys of the refusal).</summary>
public static class PackBlockKinds
{
    public const string OpenPermit = "open_permit";
    public const string OpenRegulatedClock = "open_regulated_clock";
    public const string PendingSignature = "pending_signature";
    public const string OpenHold = "open_hold";

    /// <summary>Run 13b R3 (HR16, HCF-51, F1519): an open pack record of a type whose content marks blocks_switch_off (an open impairment).</summary>
    public const string OpenRegulatedRecord = "open_regulated_record";

    /// <summary>Run 15 R8 (FDA-57, PD29; spec Pack D R8 4.9): an open review task of a template of the pack (closed or cancelled with a reason clears it).</summary>
    public const string OpenReviewTask = "open_review_task";
    public static readonly string[] All = [OpenPermit, OpenRegulatedClock, PendingSignature, OpenHold, OpenRegulatedRecord, OpenReviewTask];
}

/// <summary>One open item under a pack at a site.</summary>
public sealed record PackSwitchBlockItem(string Kind, string RecordType, Guid RecordId, string Label, Guid SiteId, DateTimeOffset? Since);

/// <summary>
/// PEN-52 (D23): lists the open items of one kind under a pack (code), at one site or (no site) at every site of the organization. Implemented
/// by the module owning the records (permits and clocks: Work; pending signatures: Retention; holds: Assets); reads only, never writes.
/// </summary>
public interface IPackSwitchBlocker
{
    Task<IReadOnlyList<PackSwitchBlockItem>> FindAsync(string packCode, Guid? siteId, CancellationToken ct = default);
}

/// <summary>A listed blocking item (only items at sites the caller can see are listed; the others are counted).</summary>
public sealed record PackSwitchBlockItemView(string Kind, string RecordType, Guid RecordId, string Label, Guid SiteId, DateTimeOffset? Since);

/// <summary>The body of the 409 pack_switch_blocked refusal and of GET /packs/{id}/switch-blockers.</summary>
public sealed record PackSwitchBlockersView(string Message, IReadOnlyDictionary<string, int> Counts, IReadOnlyList<PackSwitchBlockItemView> Items, bool Truncated, int HiddenCount)
{
    /// <summary>Run 15 R1 (REC-04, spec Pack D R1 4.2): the in-force notice statements of group switch_off, shown before a switch-off is confirmed (additive).</summary>
    public IReadOnlyList<PackNoticeStatementView> OffStatements { get; init; } = [];
}

/// <summary>
/// PEN-52-AC7 (spec 8.9): pack-owned creation reads the pack switch rows of the site FOR SHARE (it waits for a switch-off holding them FOR
/// UPDATE) and refuses 409 pack_not_active when the pack is not in force there.
/// </summary>
public interface IPackActivityGuard
{
    Task EnsureActiveAsync(Guid packId, Guid siteId, CancellationToken ct = default);
}
