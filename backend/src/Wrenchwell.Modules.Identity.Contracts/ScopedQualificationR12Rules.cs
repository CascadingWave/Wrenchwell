namespace Wrenchwell.Modules.Identity.Contracts;

// Run 12 R1d (SAF-34, SAF-35; Addendum S9, S15; forks F505, F540). QA compile skeleton, written red first: the unit tests
// (Wrenchwell.Tests.Unit/Run12/QualificationMatchTests) assume this shape; the body throws until the Developer implements it. This assembly
// references only SharedKernel; nothing here touches the database.

/// <summary>A qualification requirement as the scope-aware matcher reads it (a row without a scope behaves as before: the type held).</summary>
public sealed record ScopedRequirementFact(Guid QualificationTypeId, string? ScopeKind, Guid? ScopeRefId, int? ScopeRevision, string? RoleCode);

/// <summary>One qualification the person holds (status valid, expired or revoked; ended when EndedOn is on or before the day checked).</summary>
public sealed record ScopedQualificationFact(Guid QualificationTypeId, string? ScopeKind, Guid? ScopeRefId, int? ScopeRevision, string? RoleCode,
    int? RetrainingForRevision, DateOnly? EndedOn, DateOnly? ExpiresOn, string Status);

/// <summary>The outcome: matched or not, and the warning codes to show (empty when matched with nothing due).</summary>
public sealed record ScopedMatchResult(bool Matched, IReadOnlyList<string> Codes);

/// <summary>
/// S9 / SAF-35 (warn only, never a block): a requirement naming a scope matches a qualification of the same type with the same scope kind and
/// reference, the requirement's role code when it names one, not ended, not expired and not revoked. A requirement naming a revision needs a
/// scope revision greater or equal; one naming none matches any revision, but a matched qualification whose retraining_for_revision is newer than
/// its scope revision adds <see cref="RetrainingDue"/>. No match gives <see cref="NotAuthorized"/>.
/// </summary>
public static class ScopedQualificationMatch
{
    public const string NotAuthorized = "not_authorized";
    public const string RetrainingDue = "retraining_due";
    public const string LockoutNoProcedure = "lockout_no_procedure";

    public static ScopedMatchResult Evaluate(ScopedRequirementFact requirement, IReadOnlyList<ScopedQualificationFact> held, DateOnly today)
    {
        var matching = held.Where(q => q.QualificationTypeId == requirement.QualificationTypeId
                && q.Status == "valid"
                && (q.EndedOn is null || q.EndedOn.Value > today)
                && (q.ExpiresOn is null || q.ExpiresOn.Value >= today)
                && ScopeMatches(requirement, q))
            .ToList();
        if (matching.Count == 0) return new ScopedMatchResult(false, [NotAuthorized]);
        // retraining_due only when every matching qualification is flagged for a revision newer than its own scope revision
        var allDue = requirement.ScopeKind is not null
            && matching.All(q => q.RetrainingForRevision is int r && r > (q.ScopeRevision ?? 0));
        return new ScopedMatchResult(true, allDue ? [RetrainingDue] : []);
    }

    private static bool ScopeMatches(ScopedRequirementFact r, ScopedQualificationFact q)
    {
        if (r.ScopeKind is null) return true; // unscoped requirement: the type held, any scope (Run 9 rows unchanged)
        if (!string.Equals(r.ScopeKind, q.ScopeKind, StringComparison.Ordinal) || r.ScopeRefId != q.ScopeRefId) return false;
        if (r.RoleCode is not null && !string.Equals(r.RoleCode, q.RoleCode, StringComparison.Ordinal)) return false;
        if (r.ScopeRevision is int need && (q.ScopeRevision is not int has || has < need)) return false;
        return true;
    }
}
