using Wrenchwell.Modules.Scheduling.Contracts;

namespace Wrenchwell.Modules.Assets.Contracts;

// ---------- Run 13 R3 (Pack B Fleet: FLT-42; Functional Spec Fleet R3 section 3.5; contract 8; FL19, FLD4). Generic: the class pack_config
// return_with_overdue block names the flags that block and the notice; no pack or flag code is named here. ----------

/// <summary>The audit events of the round the Assets module owns (contract 2; each a backticked row of docs/audit/event-catalog.md).</summary>
public static class FleetMaintenanceEvents
{
    /// <summary>A return to service with overdue regulated items in warn mode, with the reason and the items as evaluated at submit.</summary>
    public const string ReturnToServiceWarned = "assets.returntoservice.warned";
}

/// <summary>The refusal codes of the return with overdue regulated items (FLT-42).</summary>
public static class OverdueReturnCodes
{
    public const string ReasonRequired = "overdue_regulated_reason_required";
    public const string Blocked = "return_blocked_overdue_regulated";
}

/// <summary>The outcome of the return with overdue regulated items (pure, tested).</summary>
public enum OverdueReturnOutcome
{
    /// <summary>No overdue item (or no rule for the class): the return proceeds as before.</summary>
    Pass,

    /// <summary>Items overdue, warn mode, a reason of the allowed length: the return proceeds, warned and noticed.</summary>
    Warned,

    /// <summary>Items overdue, warn mode, no reason (or one too short or too long): 409, nothing written.</summary>
    ReasonRequired,

    /// <summary>Items overdue on an asset that carries a blocking flag: 409, no override, a refusal row.</summary>
    Blocked,
}

/// <summary>Run 13 R3 (FL19): one decided return with overdue regulated items (the items as evaluated at submit, the reason, the class's notice type).</summary>
public sealed record OverdueReturnDecision(Guid AssetId, Guid? SiteId, OverdueReturnOutcome Outcome, IReadOnlyList<OverdueRegulatedItem> Items, string? Reason, string Path,
    Guid? WorkOrderId, string? NoticeType);

/// <summary>Run 13 R3 (FL19, FLD4): the decision of a return with overdue regulated items (deterministic, no clock of its own).</summary>
public static class OverdueReturnRules
{
    public static OverdueReturnOutcome Decide(IReadOnlyCollection<OverdueRegulatedItem> items, bool blockingFlag, string? reason, int reasonMin, int reasonMax)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0) return OverdueReturnOutcome.Pass;
        if (blockingFlag) return OverdueReturnOutcome.Blocked;
        var text = reason?.Trim();
        return text is { Length: > 0 } && text.Length >= reasonMin && text.Length <= reasonMax ? OverdueReturnOutcome.Warned : OverdueReturnOutcome.ReasonRequired;
    }
}
