namespace Wrenchwell.Modules.Config.Contracts;

/// <summary>Run 14 R1 (REF-02, RR4): POST /packs/{id}/content/adopt.</summary>
public sealed record AdoptPackContent(string? Scope, Guid? SiteId, Guid? ToVersionId, string? PreviewHash, string? Reason, IReadOnlyList<NoticeConfirmation>? NoticeConfirmations = null);

/// <summary>One manifest key's changes between the pinned and the newer content (item codes).</summary>
public sealed record PackAdoptKeyDiff(string Key, IReadOnlyList<string> Added, IReadOnlyList<string> Changed, IReadOnlyList<string> Removed)
{
    /// <summary>
    /// Run 15 R5 (FDA-03, PD25, D1; spec Pack D R5 3.4): per item present in both versions whose content differs (matched by its code, so a
    /// versioned item such as a notice of a new version is listed too): the old and new item as JSON text, the old and new citation and the old
    /// and new effective date (the item's own, else the file's). Part of the preview hash. Pack-neutral.
    /// </summary>
    public IReadOnlyList<PackAdoptChange> ChangedDetail { get; init; } = [];
}

/// <summary>Run 15 R5 (FDA-03-AC1): one changed item of an adopt preview, old beside new.</summary>
public sealed record PackAdoptChange(string Code, string? OldValue, string? NewValue, string? OldCitation, string? NewCitation, string? OldEffectiveFrom, string? NewEffectiveFrom);

public sealed record PackNoticeRef(string Code, int Version);

/// <summary>An open regulated clock under the pack: it keeps its start-date template version and due date (dueUnderNew null: not recomputed by this build).</summary>
public sealed record PackAdoptClock(Guid ClockId, string TemplateCode, DateOnly? StartedOn, DateOnly? DueNow, DateOnly? DueUnderNew);

/// <summary>GET /packs/{id}/content/adopt-preview: what an adopt would change, with the hash the adopt must name.</summary>
public sealed record PackAdoptPreview(Guid PackId, string? From, string To, DateOnly EffectiveFrom, IReadOnlyList<PackAdoptKeyDiff> ItemsByKey,
    IReadOnlyList<PackNoticeRef> NoticesToConfirm, IReadOnlyList<string> AppliedByThisBuild, IReadOnlyList<string> NotYetApplied,
    IReadOnlyList<PackAdoptClock> OpenRegulatedClocks, int OpenRegulatedClocksElsewhere, string PreviewHash)
{
    /// <summary>Run 15 R5 (PD25, RC4, D3): the keys whose additions are applied but whose CHANGED existing items are kept as they are (shown with their diff).</summary>
    public IReadOnlyList<string> Kept { get; init; } = [];
}

public sealed record PackAdoptResult(Guid PackId, string Scope, Guid? SiteId, string? From, string To, IReadOnlyList<string> Applied, IReadOnlyList<string> NotYetApplied)
{
    /// <summary>Run 15 R5 (PD25, RC4, D3): the keys whose changed existing items were kept as they are.</summary>
    public IReadOnlyList<string> Kept { get; init; } = [];
}
