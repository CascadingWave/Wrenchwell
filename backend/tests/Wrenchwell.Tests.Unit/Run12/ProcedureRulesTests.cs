using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R1d (QA, red first): the procedure revision rules (S6, S8, S9; F503, F519; SAF-16-AC1, SAF-19-AC4, SAF-20-AC1/AC3, SAF-21-AC2,
/// SAF-22-AC2). The revision in force is the newest approved one; a draft is never in force and never "newer"; a superseded revision is never
/// pinned anew (422 revision_superseded with the entry's text); the reason for change is 3 to 500 characters and the waiver reason 10 to 500
/// after trimming; the banner and the section message carry the entries' exact text. Pure rules (ProcedurePinRules, ProcedureRevisionRules in
/// Wrenchwell.Modules.Assets.Contracts).
/// </summary>
public sealed class ProcedureRulesTests
{
    private static ProcedureRevisionFact R(int n, string state, int month = 4, int day = 12) => new(n, state, new DateOnly(2027, month, day));

    private static readonly ProcedureRevisionFact[] ThreeApprovedFourDraft =
    [
        R(1, "superseded", 3, 1), R(2, "superseded", 3, 1), R(3, "approved", 4, 12), new(4, "draft", null),
    ];

    // ------------------------------------------------------------------------------------------- in force (S8)

    [Fact] // SAF-20-AC1 / F519: the revision in force is the newest approved one (revision 3, effective 2027-04-12); draft 4 is not in force
    public void SAF20_AC1_GivenApprovedThreeAndDraftFour_WhenInForce_ThenThree()
    {
        var f = ProcedurePinRules.InForce(ThreeApprovedFourDraft);
        Assert.NotNull(f);
        Assert.Equal((3, new DateOnly(2027, 4, 12)), (f!.RevisionNo, f.EffectiveDate!.Value));
    }

    [Fact] // boundary: a procedure whose only revision is a draft has nothing in force (nothing is pinned, never the draft)
    public void S8_GivenOnlyDraft_WhenInForce_ThenNull() => Assert.Null(ProcedurePinRules.InForce([new ProcedureRevisionFact(1, "draft", null)]));

    [Fact] // boundary: no revisions at all
    public void S8_GivenNoRevisions_WhenInForce_ThenNull() => Assert.Null(ProcedurePinRules.InForce([]));

    // ------------------------------------------------------------------------------------------- newer (SAF-20-AC3, SAF-22-AC2)

    [Fact] // SAF-20-AC3 / F519: pinned to 3 with draft 4 only: no newer revision (a draft is never newer)
    public void SAF20_AC3_GivenPinnedThreeAndDraftFour_WhenNewer_ThenNone() => Assert.Null(ProcedurePinRules.NewerApproved(3, ThreeApprovedFourDraft));

    [Fact] // SAF-22-AC2: pinned to 3, revision 4 approved 2027-04-20 and draft 5: the newer revision is 4 (never 5)
    public void SAF22_AC2_GivenPinnedThreeApprovedFourDraftFive_WhenNewer_ThenFour()
    {
        ProcedureRevisionFact[] revs = [R(3, "superseded"), R(4, "approved", 4, 20), new(5, "draft", null)];
        var n = ProcedurePinRules.NewerApproved(3, revs);
        Assert.NotNull(n);
        Assert.Equal(4, n!.RevisionNo);
    }

    [Fact] // pinned to the revision in force: nothing newer
    public void S8_GivenPinnedInForce_WhenNewer_ThenNone() => Assert.Null(ProcedurePinRules.NewerApproved(3, [R(2, "superseded"), R(3, "approved")]));

    // ------------------------------------------------------------------------------------------- pinnable (SAF-20-AC3)

    [Fact] // SAF-20-AC3: pinning superseded revision 2 is 422 revision_superseded "Revision 2 is no longer in force. Use revision 3."
    public void SAF20_AC3_GivenSupersededTwo_WhenPinned_Then422WithText()
    {
        var ex = Assert.Throws<CodedException>(() => ProcedurePinRules.EnsurePinnable(2, ThreeApprovedFourDraft));
        Assert.Equal((422, "revision_superseded", "Revision 2 is no longer in force. Use revision 3."), (ex.Status, ex.Code, ex.Message));
    }

    [Fact] // the revision in force is pinnable; a draft is not (it is not in force)
    public void S8_GivenInForceOrDraft_WhenPinned_ThenOnlyInForcePasses()
    {
        ProcedurePinRules.EnsurePinnable(3, ThreeApprovedFourDraft);
        var ex = Assert.Throws<CodedException>(() => ProcedurePinRules.EnsurePinnable(4, ThreeApprovedFourDraft));
        Assert.Equal((422, "revision_superseded"), (ex.Status, ex.Code));
    }

    [Fact] // an unknown revision number is not found (never a superseded message naming a revision that does not exist)
    public void S8_GivenUnknownRevision_WhenPinned_ThenNotFound() => Assert.Throws<NotFoundException>(() => ProcedurePinRules.EnsurePinnable(9, ThreeApprovedFourDraft));

    [Fact] // the message helper (the entry's exact text)
    public void SAF20_AC3_GivenNumbers_WhenSupersededMessage_ThenEntryText() =>
        Assert.Equal("Revision 2 is no longer in force. Use revision 3.", ProcedurePinRules.SupersededMessage(2, 3));

    // ------------------------------------------------------------------------------------------- banners (SAF-20-AC1, SAF-22-AC2)

    [Fact] // SAF-20-AC1: "Revision 3 was approved on 2027-04-12; you acknowledged revision 3."
    public void SAF20_AC1_GivenPinnedThree_WhenBanner_ThenEntryText() =>
        Assert.Equal("Revision 3 was approved on 2027-04-12; you acknowledged revision 3.", ProcedurePinRules.AcknowledgedBanner(R(3, "approved", 4, 12)));

    [Fact] // SAF-22-AC2: "A newer revision (4, effective 2027-04-20) has been approved"
    public void SAF22_AC2_GivenNewerFour_WhenBanner_ThenEntryText() =>
        Assert.Equal("A newer revision (4, effective 2027-04-20) has been approved", ProcedurePinRules.NewerBanner(R(4, "approved", 4, 20)));

    // ------------------------------------------------------------------------------------------- reason for change (SAF-19-AC4)

    [Theory] // SAF-19-AC4 / checklist: null, empty, whitespace-only, 2 characters and 501 characters are 422 revision_note_required
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ab")]
    [InlineData("  ab  ")]
    public void SAF19_AC4_GivenMissingOrShortNote_WhenChecked_Then422(string? note)
    {
        var ex = Assert.Throws<CodedException>(() => ProcedureRevisionRules.RevisionNote(note));
        Assert.Equal((422, "revision_note_required"), (ex.Status, ex.Code));
    }

    [Fact] // boundary: 501 characters is refused, 500 is accepted (after trimming)
    public void SAF19_AC4_GivenMaxPlusOne_WhenChecked_ThenRefusedAtMaxAccepted()
    {
        Assert.Equal((422, "revision_note_required"), Code(() => ProcedureRevisionRules.RevisionNote(new string('n', 501))));
        Assert.Equal(500, ProcedureRevisionRules.RevisionNote(" " + new string('n', 500) + " ").Length);
    }

    [Fact] // SAF-19-AC4: "Typo in IP-2 location" is kept as written (trimmed); 3 characters is the minimum
    public void SAF19_AC4_GivenValidNote_WhenChecked_ThenTrimmed()
    {
        Assert.Equal("Typo in IP-2 location", ProcedureRevisionRules.RevisionNote("  Typo in IP-2 location "));
        Assert.Equal("abc", ProcedureRevisionRules.RevisionNote("abc"));
    }

    // ------------------------------------------------------------------------------------------- waiver reason (SAF-21-AC2)

    [Theory] // SAF-21-AC2: a 4-character reason (and 9, blank, null) is 422 retraining_reason_required
    [InlineData(null)]
    [InlineData("")]
    [InlineData("    ")]
    [InlineData("Typo")]
    [InlineData("123456789")]
    public void SAF21_AC2_GivenShortWaiverReason_WhenChecked_Then422(string? reason) =>
        Assert.Equal((422, "retraining_reason_required"), Code(() => ProcedureRevisionRules.WaiverReason(reason)));

    [Fact] // boundary: 10 characters accepted, 501 refused, the entry's reason kept
    public void SAF21_AC2_GivenBoundaries_WhenChecked_ThenTenAcceptedFiveHundredOneRefused()
    {
        Assert.Equal("1234567890", ProcedureRevisionRules.WaiverReason("1234567890"));
        Assert.Equal("Typo fix in IP-2 location only", ProcedureRevisionRules.WaiverReason(" Typo fix in IP-2 location only "));
        Assert.Equal((422, "retraining_reason_required"), Code(() => ProcedureRevisionRules.WaiverReason(new string('w', 501))));
    }

    // ------------------------------------------------------------------------------------------- section message (SAF-16-AC1, F503)

    [Fact] // SAF-16-AC1: "Complete these sections before approval: stored_energy_steps."; two codes in the given (layout) order
    public void SAF16_AC1_GivenMissingSections_WhenMessage_ThenEntryText()
    {
        Assert.Equal("Complete these sections before approval: stored_energy_steps.", ProcedureRevisionRules.SectionsMessage(["stored_energy_steps"]));
        Assert.Equal("Complete these sections before approval: energy_source, isolation_point.", ProcedureRevisionRules.SectionsMessage(["energy_source", "isolation_point"]));
    }

    private static (int, string?) Code(Action a)
    {
        var ex = Assert.Throws<CodedException>(a);
        return (ex.Status, ex.Code);
    }
}
