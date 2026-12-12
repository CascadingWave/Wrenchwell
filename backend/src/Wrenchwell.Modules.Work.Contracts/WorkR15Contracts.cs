namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>Run 15 R5 (FDA-07, FDA-11; spec Pack D R5 4.3, 6): the events of the round's checklist glue (three segments).</summary>
public static class WorkR15Events
{
    /// <summary>A step whose snapshot says notify_on_skip was skipped and its skip notice (the pack step's own notice type) was raised, once per step.</summary>
    public const string SkipNoticed = "workorders.checklist.skip_noticed";

    /// <summary>
    /// Run 15 R6 (FDA-15; spec Pack D R6 4.2, RC4): an order carrying a clean-and-release prompt list was completed with no second person (the flag's
    /// release verification setting off) and the notice the flag's content names (release_verification.self_certify_notice) was raised once.
    /// </summary>
    public const string ReleaseSelfCertifiedNoticed = "workorders.closeout.release_self_certified_noticed";

    public static readonly string[] All = [SkipNoticed, ReleaseSelfCertifiedNoticed];
}

/// <summary>
/// Run 15 R6 (FDA-13; spec Pack D R6 4.1; RC11): whether an asset waits for a release: it is on a work order that is not closed, cancelled or
/// declined, whose checklist copy comes from a pack template item marked release_gate and that has a pending required step, or is Completed and
/// awaiting verification. Read only, under RLS and the caller's sites (R7's scan result consumes it). No pack is named: release_gate is item data.
/// </summary>
public interface IReleasePendingReader
{
    Task<IReadOnlyDictionary<Guid, bool>> ForAssetsAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken ct = default);
}

/// <summary>Run 15 R5 (FDA-05, spec Pack D R5 4.2): a live pack flag of an asset line, shown in words (read-only).</summary>
public sealed record WorkOrderAssetPackFlag(string Code, string Label);
