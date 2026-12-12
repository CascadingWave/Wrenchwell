using Wrenchwell.Modules.Identity.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R1d (QA, red first): scope-aware qualification matching (S9, S15; SAF-35-AC1, AC3; SAF-34). A requirement that names a scope matches a
/// qualification of the same type with the same scope kind and reference and the requirement's role code; not ended, not expired, not revoked;
/// a requirement revision needs a scope revision greater or equal; no requirement revision means any revision, with retraining_due when the
/// qualification is flagged for a newer revision; no match is not_authorized (a warning code: the caller never blocks, D6). A requirement without
/// a scope behaves as before (the type held). Pure rule (ScopedQualificationMatch in Wrenchwell.Modules.Identity.Contracts).
/// </summary>
public sealed class QualificationMatchTests
{
    private static readonly Guid Type = Guid.CreateVersion7();
    private static readonly Guid OtherType = Guid.CreateVersion7();
    private static readonly Guid LotoPress3 = Guid.CreateVersion7();
    private static readonly Guid LotoPress5 = Guid.CreateVersion7();
    private static readonly DateOnly Apr14 = new(2027, 4, 14);

    private static ScopedRequirementFact Req(int? revision = null, string? role = "authorized", Guid? doc = null) => new(Type, "document", doc ?? LotoPress3, revision, role);

    private static ScopedQualificationFact Q(Guid? doc = null, int? revision = 3, string? role = "authorized", int? retraining = null, DateOnly? ended = null, DateOnly? expires = null,
        string status = "valid", Guid? type = null, string? scopeKind = "document") =>
        new(type ?? Type, scopeKind, doc ?? LotoPress3, revision, role, retraining, ended, expires, status);

    private static ScopedMatchResult Eval(ScopedRequirementFact r, params ScopedQualificationFact[] held) => ScopedQualificationMatch.Evaluate(r, held, Apr14);

    [Fact] // SAF-35-AC1: Luis authorized on revision 3 of LOTO-PRESS-3 matches the requirement "authorized on LOTO-PRESS-3": no warning code
    public void SAF35_AC1_GivenAuthorizedOnProcedure_WhenMatched_ThenNoCodes()
    {
        var m = Eval(Req(), Q());
        Assert.True(m.Matched);
        Assert.Empty(m.Codes);
    }

    [Fact] // SAF-35-AC1: Tom holds nothing: not_authorized
    public void SAF35_AC1_GivenNothingHeld_WhenMatched_ThenNotAuthorized()
    {
        var m = Eval(Req());
        Assert.False(m.Matched);
        Assert.Equal([ScopedQualificationMatch.NotAuthorized], m.Codes);
    }

    [Fact] // SAF-35-AC3: Luis authorized on revision 1 only, flagged retraining_for_revision 3: matches (any revision) with retraining_due
    public void SAF35_AC3_GivenRevisionOneFlaggedForThree_WhenMatched_ThenMatchedWithRetrainingDue()
    {
        var m = Eval(Req(), Q(revision: 1, retraining: 3));
        Assert.True(m.Matched);
        Assert.Equal([ScopedQualificationMatch.RetrainingDue], m.Codes);
    }

    [Fact] // SAF-35-AC3: Ana authorized on another procedure (LOTO-PRESS-5) of the same type does not match LOTO-PRESS-3: not_authorized
    public void SAF35_AC3_GivenSameTypeOtherProcedure_WhenMatched_ThenNotAuthorized()
    {
        var m = Eval(Req(), Q(doc: LotoPress5));
        Assert.False(m.Matched);
        Assert.Equal([ScopedQualificationMatch.NotAuthorized], m.Codes);
    }

    [Fact] // S9: the role code is honoured: affected does not satisfy an "authorized" requirement; a requirement without a role takes any role
    public void S9_GivenAffectedOnly_WhenAuthorizedRequired_ThenNotAuthorizedButAnyRoleMatches()
    {
        Assert.False(Eval(Req(), Q(role: "affected")).Matched);
        Assert.True(Eval(Req(role: null), Q(role: "affected")).Matched);
    }

    [Theory] // S9: a requirement naming revision 3 needs scope revision 3 or later
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public void S9_GivenRequirementRevision_WhenScopeRevisionChecked_ThenGreaterOrEqual(int held, bool matched) => Assert.Equal(matched, Eval(Req(revision: 3), Q(revision: held)).Matched);

    [Fact] // ended (ended_on on or before the day) and revoked qualifications are not held; an ended_on after the day still counts
    public void S9_GivenEndedOrRevoked_WhenMatched_ThenNotHeld()
    {
        Assert.False(Eval(Req(), Q(ended: Apr14)).Matched);
        Assert.False(Eval(Req(), Q(ended: Apr14.AddDays(-1))).Matched);
        Assert.True(Eval(Req(), Q(ended: Apr14.AddDays(1))).Matched);
        Assert.False(Eval(Req(), Q(status: "revoked")).Matched);
    }

    [Fact] // expired (expires_on before the day) is not held; expiring on the day still counts
    public void S9_GivenExpired_WhenMatched_ThenNotHeld()
    {
        Assert.False(Eval(Req(), Q(expires: Apr14.AddDays(-1))).Matched);
        Assert.True(Eval(Req(), Q(expires: Apr14)).Matched);
    }

    [Fact] // another type with the same scope never matches
    public void S9_GivenOtherType_WhenMatched_ThenNotAuthorized() => Assert.False(Eval(Req(), Q(type: OtherType)).Matched);

    [Fact] // a requirement without a scope behaves as before: the type held, any scope (Run 9 rows unchanged)
    public void S9_GivenUnscopedRequirement_WhenTypeHeld_ThenMatched()
    {
        var unscoped = new ScopedRequirementFact(Type, null, null, null, null);
        Assert.True(Eval(unscoped, Q(scopeKind: null, doc: Guid.Empty, revision: null, role: null)).Matched);
        Assert.True(Eval(unscoped, Q()).Matched);
        Assert.False(Eval(unscoped, Q(type: OtherType)).Matched);
    }

    [Fact] // two qualifications: a matching one wins over a non-matching one; retraining_due only when the MATCHING one is flagged
    public void S9_GivenMatchingAndNonMatching_WhenMatched_ThenMatchingDecides()
    {
        var m = Eval(Req(), Q(doc: LotoPress5, retraining: 9), Q(revision: 3));
        Assert.True(m.Matched);
        Assert.Empty(m.Codes);
    }
}
