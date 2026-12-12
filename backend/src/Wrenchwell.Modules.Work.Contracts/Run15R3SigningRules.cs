using System.Text.Json;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>
/// Run 15 R3 (REC-33, PD12; spec Pack D R3 4.2): whether the person's failed signing attempts disable their signing. The count is the rule value
/// signature.failure_disable_count (rule set workorders.signature); 0 (the shipped value) is "not set" and never disables (today's throttle only).
/// </summary>
public static class SigningLockRules
{
    [RuleGoverned]
    public static bool ShouldDisable(int failureCount, int disableCount) => disableCount > 0 && failureCount >= disableCount;
}

/// <summary>
/// Run 15 R3 (REC-38, PD17; spec Pack D R3 4.6): the hash of a stored signature is verified by the algorithm its row names (hash_alg). The table
/// has one entry, sha256-jcs (SHA-256 over the canonical JSON); an identifier not in the table is algorithm_unsupported: never a mismatch and
/// never re-hashed with another algorithm. The column CHECKs are not widened (PD17).
/// </summary>
public static class HashAlgorithms
{
    public const string Sha256Jcs = "sha256-jcs";
    public const string Verified = "verified";
    public const string Mismatch = "mismatch";
    public const string AlgorithmUnsupported = "algorithm_unsupported";

    /// <summary>The identifiers the dispatch table knows.</summary>
    public static readonly IReadOnlyList<string> Known = [Sha256Jcs];

    /// <summary>verified, mismatch or algorithm_unsupported for <paramref name="content"/> (the stored JSON text) against <paramref name="storedHash"/>.</summary>
    public static string Verify(string hashAlg, string content, byte[] storedHash)
    {
        ArgumentNullException.ThrowIfNull(storedHash);
        if (!string.Equals(hashAlg, Sha256Jcs, StringComparison.Ordinal)) return AlgorithmUnsupported;
        if (content is null) return Mismatch;
        using var doc = JsonDocument.Parse(content);
        return SignaturePolicy.RecordHash(doc.RootElement).AsSpan().SequenceEqual(storedHash) ? Verified : Mismatch;
    }
}
