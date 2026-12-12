namespace Wrenchwell.Modules.Retention.Contracts;

// Run 12 R1c (S5e required-at-certify, S5f lock on signing; forks F501, F503). The shapes were written red first by the QA Engineer as the contract
// the unit tests (Wrenchwell.Tests.Unit/Run12/RequiredAtCertifyTests, LockOnSigningTests) assume; the Developer implemented them. This assembly
// references only SharedKernel; nothing here touches the database.

/// <summary>One field of a record layout as the certify rule reads it: its code, its kind and when it is required (null, "create" or "certify").</summary>
public sealed record PackLayoutFieldRule(string Code, string Kind, string? RequiredAt);

/// <summary>
/// S5e / F503: the fields a layout marks required_at "certify" must carry a value before the final signature of the record. A bool answered
/// "false" is an answer (the system records answers and never evaluates them, S10); null, empty and whitespace-only are missing.
/// </summary>
public static class PackCertifyRules
{
    public const string RequiredAtCertify = "certify";
    public const string Code = "required_fields_missing";

    /// <summary>The codes of the required_at "certify" fields that have no value, in layout order (empty when complete).</summary>
    public static IReadOnlyList<string> Missing(IReadOnlyList<PackLayoutFieldRule> fields, IReadOnlyDictionary<string, string?> values)
    {
        var missing = new List<string>();
        foreach (var f in fields)
        {
            if (!string.Equals(f.RequiredAt, RequiredAtCertify, StringComparison.Ordinal)) continue;
            if (!values.TryGetValue(f.Code, out var v) || string.IsNullOrWhiteSpace(v)) missing.Add(f.Code);
        }
        return missing;
    }

    /// <summary>The 422 required_fields_missing message naming the missing codes: "Complete these answers before the final signature: c7."</summary>
    public static string Message(IReadOnlyList<string> missing) =>
        "Complete these answers before the final signature: " + string.Join(", ", missing) + ".";
}

/// <summary>
/// S5f / F501: a regulated record whose layout sets lock_on_signing is locked by the signature that completes its last required slot (every
/// required slot signed, this signature included). A record type without slot rules is locked by its one record-level signature. Never for a
/// type that is not regulated or whose layout does not lock on signing.
/// </summary>
public static class PackLockRule
{
    /// <summary>The closing status a locked record moves to (added to the status list by the loader when lock_on_signing is set).</summary>
    public const string LockedStatus = "locked";

    /// <summary>
    /// True when the signature that brings the signed slots to <paramref name="signedSlotsAfter"/> locks the record. <paramref name="requiredSlots"/>
    /// empty means the type has no slot rules (record-level signing).
    /// </summary>
    public static bool LocksAt(bool regulated, bool lockOnSigning, IReadOnlyCollection<int> requiredSlots, IReadOnlyCollection<int> signedSlotsAfter)
    {
        if (!regulated || !lockOnSigning) return false;
        if (requiredSlots.Count == 0) return true;
        var signed = signedSlotsAfter.ToHashSet();
        return requiredSlots.All(signed.Contains);
    }
}

/// <summary>
/// Run 13 R2 (FL9, F1215, FLT-26 AC2, AC3): the occurrence rule of a record (deterministic, no clock of its own). Late: the record is entered
/// MORE than <c>marginMinutes</c> after it occurred (exactly the margin is on time). Future: it occurred more than <c>toleranceMinutes</c>
/// after the moment it is recorded.
/// </summary>
public static class PackOccurrenceRule
{
    public static bool IsLate(DateTimeOffset occurredAt, DateTimeOffset recordedAt, int marginMinutes) => recordedAt - occurredAt > TimeSpan.FromMinutes(marginMinutes);

    public static bool IsFuture(DateTimeOffset occurredAt, DateTimeOffset recordedAt, int toleranceMinutes) => occurredAt - recordedAt > TimeSpan.FromMinutes(toleranceMinutes);
}
