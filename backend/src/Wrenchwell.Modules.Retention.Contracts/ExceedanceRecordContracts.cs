namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>
/// Run 14 R3 (Functional Spec Refrigerant R3 sections 4, 9 H3; Addendum RR11; conflict C4): the hand-off port to the exceedance record that
/// round R4 creates. <see cref="FindAsync"/> answers the id of the pack record whose write-once source reference is
/// <c>exceedance:&lt;applianceAssetId&gt;:&lt;rootRunId&gt;</c> in the organization, or null when there is none. Read only: it never creates a
/// record. R3 ships <see cref="NullExceedanceRecordLocator"/> (always null); R4 registers the real reader of pack_record.source_ref.
/// Generic: no pack, record type or template is named here (F1351).
/// </summary>
public interface IExceedanceRecordLocator
{
    Task<Guid?> FindAsync(Guid orgId, Guid applianceAssetId, Guid rootRunId, CancellationToken ct = default);
}

/// <summary>Run 14 R3: the null locator (no exceedance record exists before R4): every lookup answers null, so a start is refused no_record and a recompute-found exceedance is only a candidate.</summary>
public sealed class NullExceedanceRecordLocator : IExceedanceRecordLocator
{
    public Task<Guid?> FindAsync(Guid orgId, Guid applianceAssetId, Guid rootRunId, CancellationToken ct = default) => Task.FromResult<Guid?>(null);
}

/// <summary>Run 14 R3 (spec 9 H3): the source reference string of an exceedance record (the same suffix as the clock start key).</summary>
public static class ExceedanceSourceRefs
{
    public const string Prefix = "exceedance:";

    public static string Of(Guid applianceAssetId, Guid rootRunId) => $"{Prefix}{applianceAssetId:D}:{rootRunId:D}";
}
