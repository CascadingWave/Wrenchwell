namespace Wrenchwell.Modules.Retention.Contracts;

// Run 14 R5 (spec 4 PackRecordEffects, G1, G10): the ports the generic record effects call in the record's own transaction. Each is pack-neutral:
// flag, attribute and template codes come from the layout's effect items (data); the caller has decided the person (the signer) and the record.

/// <summary>Run 14 R5 (G1 set_flag, clear_flag): asset flags written by a signed record's effect (person-only; the flag events as built).</summary>
public interface IPackFlagEffects
{
    /// <summary>Sets the flag on the asset (asset.pack_flag_set, note naming the record); false when it is already set (nothing written).</summary>
    Task<bool> SetAsync(Guid assetId, string flagCode, Guid recordId, CancellationToken ct = default);

    /// <summary>Clears the live flag (asset.pack_flag_cleared, history kept); false when it is not set.</summary>
    Task<bool> ClearAsync(Guid assetId, string flagCode, Guid recordId, CancellationToken ct = default);
}

/// <summary>One PM instance a flag effect activated, re-activated or ended.</summary>
public sealed record PackFlagInstanceChange(Guid InstanceId, Guid PmScheduleId, string Change, DateOnly? ActivatedOn, DateOnly? HardMaxDue);

/// <summary>
/// Run 14 R5 (G1, RR18): the PM instances of the active PMs whose pack_flag target is the flag, for one asset, inline in the record's transaction
/// (the generation pass would only see them at its next sweep, dated today). Activation is AT the given date (the follow-up test date), never
/// today; an instance already live is restarted from the new date (history in audit, reason restarted).
/// </summary>
public interface IPackFlagSchedules
{
    Task<IReadOnlyList<PackFlagInstanceChange>> ActivateAsync(Guid assetId, string flagCode, DateOnly activatedOn, Guid recordId, CancellationToken ct = default);

    Task<IReadOnlyList<PackFlagInstanceChange>> EndAsync(Guid assetId, string flagCode, string reason, Guid recordId, CancellationToken ct = default);

    /// <summary>The live (not retired) instances of the flag's PMs for the asset (activation, next due, hard max, last completion), oldest first.</summary>
    Task<IReadOnlyList<PackFlagInstanceView>> LiveAsync(Guid assetId, string flagCode, CancellationToken ct = default);
}

public sealed record PackFlagInstanceView(Guid InstanceId, Guid PmScheduleId, string PmName, string State, DateOnly ActivatedOn, DateOnly? NextDue, DateOnly? HardMaxDue,
    DateOnly? LastCompletion, string SiteTzId);

/// <summary>Run 14 R5 (G1 set_attribute): an asset attribute written by a record effect through the attribute service (edit kind changed or correction).</summary>
public interface IPackAttributeEffects
{
    /// <summary>
    /// Writes <paramref name="value"/> from <paramref name="effectiveFrom"/> (a correction supersedes the value starting on that date) with the
    /// reason naming the record; records.attribute.changed or .corrected as built.
    /// </summary>
    Task SetAsync(Guid assetId, string attributeCode, string value, DateOnly effectiveFrom, string editKind, string reason, CancellationToken ct = default);
}
