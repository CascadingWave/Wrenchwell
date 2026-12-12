using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Rec;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 security fix loop, area signing (QA30 writer A, red first; head 3b26a0b9): CSE report gate4\cse_report.md CSE-7, CSE-8, CSE-9
/// (Medium) and CSE-31 (Low; "fixed where local and cheap"). No F-ruling names these four; QA reads the report's fix lines. QA contract (each
/// lives here once; the Developer honours it or raises it):
/// G7a. (red) On the fixture claim (two required slots, lock_on_signing) Marcus signs slot 1 at version 1, then the claim is edited (PATCH); the
///      record must never lock with a slot-1 signature over content it no longer holds: EITHER the edit is 409 record_partially_signed (nothing
///      changes) OR the final slot is refused (4xx, no slot-2 signature, not locked). Today the edit is 200 and slot 2 locks version 2.
/// G7b. (red, sibling) The same for an entry (an isolation point) added between the slots: EITHER the entry is 409 OR the final slot is refused
///      and the record is not locked (the report's "bump record_version on entry writes" plus the final-slot version check).
/// G7c. (guard, cross-org) Bravo's administrator editing Alpha's partially signed claim gets the unknown-id 404 body; record_version unchanged.
/// G8a. (red, CSE-8 observable contract; the race itself is not driven - deterministic only) The record-level sign (POST /pack-records/{id}/sign,
///      permit_program_review) carries the recordVersion the signer read: a stale one is 409 record_version_changed (the slot path's code), no
///      signature, not locked. Today recordVersion is not in SignPackRecord and the stale signer locks the newer version.
/// G8b. (WITHDRAWN by Developer ruling F1068, disclosed amendment: recordVersion stays optional; the test now pins a sign without it at the current
///      version) Originally: a record-level sign without recordVersion is 422 (field recordVersion), as the slot path (Run 9 R3-FIX D). CONFLICT NOTE: every
///      existing record-level sign helper (R2Pack.SignAsync, R12Prc.SignReviewAsync) sends no recordVersion; see the QA30 report.
/// G8c. (guard, sibling) The current recordVersion signs (200), locks the record, and the signature's record_version is that version.
/// G8d. (guard, cross-org) Bravo signing Alpha's review gets the unknown-id 404 body; no signature row.
///      The FOR UPDATE row lock and the "record_version =" condition on the lock UPDATE are pinned structurally (Run12RoundCSEATests G8s).
/// G9a. (red, CSE-9 scenario 1) A pack_records.approve holder moving a DRAFT procedure header to approved through PATCH /pack-records/{id}/status
///      gets 409 (use the procedure routes; QA does not pin the code); the header stays draft, not closed, no signature.
/// G9b. (red, scenario 2) A pack_records.sign holder signing the draft header through POST /pack-records/{id}/sign gets 409; not locked, no
///      record_signature of the header.
/// G9c. (guard, sibling) The procedure route (POST /documents/{id}/revisions/1/approve by Dana) still approves and locks the header.
/// G9d. (guard, cross-org) Bravo's administrator moving Alpha's header gets the unknown-id 404 body.
///      Not tested: the report's "refuse generic edit and links for the header" - P2 (R12ProcSupport) makes PATCH /pack-records/{header} and the
///      generic entries THE way the header is drafted (R12Proc.CompleteAsync); a red there would contradict existing passing tests (reported).
/// G31a. (red, CSE-31) After the claim is locked a slot assignment (POST /pack-records/{id}/slot-assignments) is 409 record_locked; no row.
/// G31b. (red, sibling) Withdrawing an assignment of a locked record is 409 record_locked; the assignment stays active.
/// G31c. (red, sibling) A non-person assigning a slot of a regulated record is 403 regulated_action_person_only with exactly one
///      records.regulatedaction.refused row (the RegulatedActorGate, S27) - today pack_record_actor_not_allowed and no refusal row.
/// G31d. (guard, cross-org) Bravo's administrator assigning a slot of Alpha's locked claim gets the unknown-id 404 body; no row.
/// Synthetic data only; fixture record_ext.pack.json (R12Rec E1), the shipped library (R12Proc.LibAsync) and the program review world
/// (R12Prc.ReviewWorldAsync, database clock).
/// </summary>
public sealed class CSESigningTests(TestDatabase fx)
{
    private Task<long> VersionAsync(Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT record_version FROM app.pack_record WHERE id = @r", ("r", record));

    private Task<long> AssignmentsAsync(Guid org, Guid record, bool activeOnly = false) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.record_slot_assignment WHERE pack_record_id = @r AND (NOT @a OR withdrawn_at IS NULL)", ("r", record), ("a", activeOnly));

    private static async Task<(int Status, string Body)> AnswerAsync(HttpResponseMessage r) => ((int)r.StatusCode, await r.Content.ReadAsStringAsync());

    // ================================================================================= CSE-7

    [Fact] // G7a (red, CSE-7): slot 1 signed, then the claim edited: either the edit is 409 record_partially_signed or the final slot is refused and nothing locks - today edit 200 and slot 2 locks version 2
    public async Task CSE7_GivenSlot1Signed_WhenEditedThenFinalSlotSigned_ThenEditRefusedOrNoLock()
    {
        var e = await FixtureOrgAsync(fx, "cse7a");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        await R3Sig.SignOkAsync(fx, e.Marcus, rec, 1, what: "Marcus signs slot 1 (decided) at version 1");
        var view = await R2Pack.GetAsync(e.Marcus.Client, rec);
        var edit = await AnswerAsync(await R2Pack.PatchAsync(e.Marcus.Client, rec, new() { ["summary"] = "Hand grinder: summary rewritten after the decision (QA)" }, R2Pack.RowVersion(view)));
        Now = Mar2;
        var final = await AnswerAsync(await R3Sig.SignAsync(fx, e.Dana, rec, 2));
        var row = await LockRowAsync(fx, e.X.Org, rec);
        var editRefused = edit.Status == 409 && edit.Body.Contains("record_partially_signed", StringComparison.Ordinal);
        var finalRefused = edit.Status == 200 && final.Status is >= 400 and < 500 && row.LockedAt is null && await R3Sig.SigCountAsync(fx, e.X.Org, rec, 2) == 0;
        Assert.True(editRefused || finalRefused,
            $"G7a: a slot-1 signature never ends up on a locked record whose content changed after it: edit {edit.Status} {edit.Body} / final slot {final.Status} {final.Body} / lock {row}");
        if (editRefused) Assert.Equal(1L, await VersionAsync(e.X.Org, rec));
    }

    [Fact] // G7b (red, CSE-7 sibling): an isolation point added between the slots: either the entry is 409 or the final slot is refused and nothing locks - today the entry is 201 and slot 2 locks without attesting it
    public async Task CSE7_Sibling_GivenSlot1Signed_WhenEntryAddedThenFinalSlotSigned_ThenEntryRefusedOrNoLock()
    {
        var e = await FixtureOrgAsync(fx, "cse7b");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        await R3Sig.SignOkAsync(fx, e.Marcus, rec, 1, what: "Marcus signs slot 1");
        var entry = await AnswerAsync(await PointAsync(e.Marcus.Client, rec, "IP-9"));
        Now = Mar2;
        var final = await AnswerAsync(await R3Sig.SignAsync(fx, e.Dana, rec, 2));
        var row = await LockRowAsync(fx, e.X.Org, rec);
        var entryRefused = entry.Status == 409;
        var finalRefused = entry.Status == 201 && final.Status is >= 400 and < 500 && row.LockedAt is null;
        Assert.True(entryRefused || finalRefused,
            $"G7b: an entry written after slot 1 is never sealed under a slot-1 signature that did not see it: entry {entry.Status} {entry.Body} / final {final.Status} {final.Body} / lock {row}");
    }

    [Fact] // G7c (guard, cross-org): Bravo editing Alpha's partially signed claim gets the unknown-id 404 body; record_version unchanged
    public async Task CSE7_CrossOrg_GivenBravo_WhenEditsAlphaPartiallySignedClaim_Then404()
    {
        var b = await R12Pack.OrgAsync(fx, "rc-cse7x-b", Mar1);
        var e = await FixtureOrgAsync(fx, "cse7x");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        await R3Sig.SignOkAsync(fx, e.Marcus, rec, 1, what: "Marcus signs slot 1");
        var v = await VersionAsync(e.X.Org, rec);
        Assert.Equal(await NotFoundAsync(await R2Pack.PatchAsync(b.AdminA, Guid.CreateVersion7(), new() { ["summary"] = "x" }, 1), "edit a random id"),
            await NotFoundAsync(await R2Pack.PatchAsync(b.AdminA, rec, new() { ["summary"] = "Edited from another organization" }, 1), "Bravo edits Alpha's claim"));
        Assert.Equal(v, await VersionAsync(e.X.Org, rec));
    }

    // ================================================================================= CSE-8

    private static Task<HttpResponseMessage> SignWithVersionAsync(TestDatabase fx, ApiClient c, Guid record, int? version)
    {
        var body = R2Pack.SignBody(R12Prc.ReviewMeaning, fx.Password, null);
        if (version is { } v) body["recordVersion"] = v;
        return R9Calc.OpPostAsync(c, $"{PackRecords}/{record}/sign", body);
    }

    private async Task<(R12Prc.Rw R, Guid Rec)> ReviewWithPermitAsync(string key)
    {
        var r = await R12Prc.ReviewWorldAsync(fx, key);
        var p21 = await R12Prc.CancelledAsync(fx, r, "P-0021", null);
        var rec = await R12Prc.ReviewAsync(fx, r, "PR-2027-08");
        await CreatedAsync(await R12Prc.LinkPermitAsync(r.Ines.Client, rec, p21), "link P-0021");
        return (r, rec);
    }

    [Fact] // G8a (red, CSE-8): a record-level sign with a stale recordVersion is 409 record_version_changed; no signature, not locked - today 200 and the newer version is sealed
    public async Task CSE8_GivenStaleRecordVersion_WhenRecordSigned_Then409NoSignature()
    {
        var (r, rec) = await ReviewWithPermitAsync("cse8a");
        var seen = (int)(await R2Pack.GetAsync(r.Ines.Client, rec))["recordVersion"]!;
        var view = await R2Pack.GetAsync(r.Ines.Client, rec);
        await R9Calc.OkAsync(await R2Pack.PatchAsync(r.Ines.Client, rec, await R12Prc.ReviewFieldsAsync(fx, r.Ines.Id, "Changed after the signer read it (QA)"), R2Pack.RowVersion(view)),
            "a later edit raises the record version");
        await R9Calc.RefusedAsync(await SignWithVersionAsync(fx, r.Ines.Client, rec, seen), 409, "record_version_changed", null, "G8a: sign the version read before the edit");
        Assert.Equal(0L, await R12Prc.RecordSignaturesAsync(fx, r.X.Org, rec));
        Assert.Null((await LockRowAsync(fx, r.X.Org, rec)).LockedAt);
    }

    // Run 12 Gate 4 (disclosed amendment, F1068): Developer ruling F1068 keeps recordVersion OPTIONAL on the record-level sign (the row lock and
    // the lock UPDATE's record_version condition close the race; a version sent is compared, G8a). QA30's "recordVersion required" red (G8b, 422)
    // is withdrawn: the test now pins the ruled contract - a sign without recordVersion signs the version read under the row lock and seals it.
    [Fact] // G8b (amended, F1068): a record-level sign without recordVersion signs (200), locks, and the signature carries the record's version
    public async Task CSE8_GivenNoRecordVersion_WhenRecordSigned_ThenSignedAtCurrentVersion()
    {
        var (r, rec) = await ReviewWithPermitAsync("cse8b");
        var current = (int)(await R2Pack.GetAsync(r.Ines.Client, rec))["recordVersion"]!;
        await R9Calc.OkAsync(await SignWithVersionAsync(fx, r.Ines.Client, rec, null), "G8b: sign without recordVersion (optional, F1068)");
        Assert.NotNull((await LockRowAsync(fx, r.X.Org, rec)).LockedAt);
        Assert.Equal((long)current, await fx.CountAsync(r.X.Org, "SELECT record_version FROM app.record_signature WHERE pack_record_id = @r", ("r", rec)));
    }

    [Fact] // G8c (guard, sibling): the current recordVersion signs (200), locks, and the signature carries that version
    public async Task CSE8_Sibling_GivenCurrentRecordVersion_WhenRecordSigned_ThenLockedAtThatVersion()
    {
        var (r, rec) = await ReviewWithPermitAsync("cse8c");
        var current = (int)(await R2Pack.GetAsync(r.Ines.Client, rec))["recordVersion"]!;
        await R9Calc.OkAsync(await SignWithVersionAsync(fx, r.Ines.Client, rec, current), "G8c: sign the current version");
        Assert.NotNull((await LockRowAsync(fx, r.X.Org, rec)).LockedAt);
        Assert.Equal((long)current, await fx.CountAsync(r.X.Org, "SELECT record_version FROM app.record_signature WHERE pack_record_id = @r", ("r", rec)));
    }

    [Fact] // G8d (guard, cross-org): Bravo signing Alpha's review gets the unknown-id 404 body; no signature
    public async Task CSE8_CrossOrg_GivenBravo_WhenSignsAlphaReview_Then404NoSignature()
    {
        var (r, rec) = await ReviewWithPermitAsync("cse8x");
        var b = await R12Pack.OrgAsync(fx, "rv-cse8x-b", Now);
        Assert.Equal(await NotFoundAsync(await SignWithVersionAsync(fx, b.AdminA, Guid.CreateVersion7(), 1), "sign a random id"),
            await NotFoundAsync(await SignWithVersionAsync(fx, b.AdminA, rec, 1), "Bravo signs Alpha's review"));
        Assert.Equal(0L, await R12Prc.RecordSignaturesAsync(fx, r.X.Org, rec));
    }

    // ================================================================================= CSE-9

    private async Task<(R12Proc.Lib L, R12Proc.Proc P)> DraftHeaderAsync(string key)
    {
        var l = await R12Proc.LibAsync(fx, key);
        var p = await R12Proc.CreateOkAsync(l.Marcus.Client, l.X.South, "LOTO-PRESS-9");
        await R12Proc.CompleteAsync(l, p, "LOTO-PRESS-9");
        Assert.Equal("draft", (await LockRowAsync(fx, l.X.Org, p.Header)).Status); // set-up premise
        return (l, p);
    }

    private async Task HeaderUntouchedAsync(Guid org, Guid header, string what)
    {
        var row = await LockRowAsync(fx, org, header);
        Assert.True(row.Status == "draft" && !row.Closed && row.LockedAt is null, $"{what}: the header stays a draft, not closed, not locked: {row}");
        Assert.Equal(0L, await fx.CountAsync(org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", header)));
    }

    [Fact] // G9a (red, CSE-9 scenario 1): PATCH status approved on a draft procedure header by a pack_records.approve holder is 409; the header stays draft - today 200 closed and sealed without a signature
    public async Task CSE9_GivenDraftHeader_WhenGenericStatusMovedToApproved_Then409()
    {
        var (l, p) = await DraftHeaderAsync("cse9a");
        var paz = await R4P.PersonAsync(fx, l.X, "Paz", [l.X.South], "pack_records.view", "pack_records.edit", "pack_records.approve");
        var res = await R2Pack.StatusAsync(paz.Client, p.Header, "approved", "Approved through the record screen (QA)");
        Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"G9a: the generic status route refuses the header's closing status: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        await HeaderUntouchedAsync(l.X.Org, p.Header, "G9a");
    }

    [Fact] // G9b (red, CSE-9 scenario 2): POST /pack-records/{header}/sign by a pack_records.sign holder is 409; not locked, no signature - today 200 and the header is locked by a non-approval signature
    public async Task CSE9_Sibling_GivenDraftHeader_WhenGenericRecordSign_Then409()
    {
        var (l, p) = await DraftHeaderAsync("cse9b");
        var sid = await R4P.PersonAsync(fx, l.X, "Sid", [l.X.South], "pack_records.view", "pack_records.sign");
        var res = await R2Pack.SignAsync(sid.Client, p.Header, "approved", fx.Password);
        Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"G9b: the generic sign route refuses the procedure header: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        await HeaderUntouchedAsync(l.X.Org, p.Header, "G9b");
    }

    [Fact] // G9c (guard, sibling): the procedure route still approves revision 1 and locks its header
    public async Task CSE9_Sibling_GivenDraftHeader_WhenApprovedThroughProcedureRoute_ThenLocked()
    {
        var (l, p) = await DraftHeaderAsync("cse9c");
        await R9Calc.OkAsync(await R12Proc.ApproveAsync(fx, l.Dana.Client, p.Doc, 1), "G9c: Dana approves revision 1");
        Assert.NotNull((await LockRowAsync(fx, l.X.Org, p.Header)).LockedAt);
    }

    [Fact] // G9d (guard, cross-org): Bravo's administrator moving Alpha's header gets the unknown-id 404 body; the header stays draft
    public async Task CSE9_CrossOrg_GivenBravo_WhenMovesAlphaHeader_Then404()
    {
        var (l, p) = await DraftHeaderAsync("cse9x");
        var b = await R12Pack.OrgAsync(fx, "rd-cse9x-b", Now);
        Assert.Equal(await NotFoundAsync(await R2Pack.StatusAsync(b.AdminA, Guid.CreateVersion7(), "approved", "From another organization"), "move a random id"),
            await NotFoundAsync(await R2Pack.StatusAsync(b.AdminA, p.Header, "approved", "From another organization"), "Bravo moves Alpha's header"));
        await HeaderUntouchedAsync(l.X.Org, p.Header, "G9d");
    }

    // ================================================================================= CSE-31

    private static string AssignPath(Guid rec) => $"{PackRecords}/{rec}/slot-assignments";

    private static Task<HttpResponseMessage> AssignAsync(ApiClient c, Guid rec, int slot, Guid user) =>
        R9Calc.OpPostAsync(c, AssignPath(rec), new { slotNo = slot, userId = user });

    [Fact] // G31a (red, CSE-31): a slot assignment on a locked record is 409 record_locked; no row - today 200
    public async Task CSE31_GivenLockedRecord_WhenSlotAssigned_Then409NoRow()
    {
        var e = await FixtureOrgAsync(fx, "cse31a");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        Now = Mar2;
        await SignBothAsync(fx, e, rec);
        await R9Calc.RefusedAsync(await AssignAsync(e.Marcus.Client, rec, 1, e.Luis.Id), 409, RecordLocked, null, "G31a: assign Luis to slot 1 after the lock");
        Assert.Equal(0L, await AssignmentsAsync(e.X.Org, rec));
    }

    [Fact] // G31b (red, CSE-31 sibling): withdrawing an assignment of a locked record is 409 record_locked; it stays active - today 200 withdrawn
    public async Task CSE31_Sibling_GivenLockedRecord_WhenAssignmentWithdrawn_Then409StaysActive()
    {
        var e = await FixtureOrgAsync(fx, "cse31b");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        await R3Sig.SignOkAsync(fx, e.Marcus, rec, 1, what: "Marcus signs slot 1");
        var assignment = R9Calc.Id(await R9Calc.OkAsync(await AssignAsync(e.Marcus.Client, rec, 1, e.Luis.Id), "assign Luis to slot 1 before the lock"));
        Now = Mar2;
        await R3Sig.SignOkAsync(fx, e.Dana, rec, 2, what: "Dana signs slot 2 (locks)");
        Assert.NotNull((await LockRowAsync(fx, e.X.Org, rec)).LockedAt); // set-up premise
        await R9Calc.RefusedAsync(await R3Sig.WithdrawAsync(e.Marcus.Client, rec, assignment), 409, RecordLocked, null, "G31b: withdraw after the lock");
        Assert.Equal(1L, await AssignmentsAsync(e.X.Org, rec, activeOnly: true));
    }

    [Fact] // G31c (red, CSE-31 sibling): a non-person assigning a slot of a regulated record is 403 regulated_action_person_only with one refusal row - today pack_record_actor_not_allowed, no row
    public async Task CSE31_Sibling_GivenNonPerson_WhenSlotAssigned_Then403PersonOnlyOneRow()
    {
        var e = await FixtureOrgAsync(fx, "cse31c");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var seq = await SeqAsync(fx, e.X.Org);
        var ex = await InvokeAsync(e.X.Org, ActorKind.ServiceAccount, e.Marcus.Id, "api", "RecordSignatureService", "AssignAsync", new { slotNo = 1, userId = e.Luis.Id }, [rec]);
        Assert.True(IsPersonOnly(ex), $"G31c: 403 {PersonOnly}: {Show(ex)}");
        await OneRefusalAsync(fx, e.X.Org, seq, "service_account", "G31c");
        Assert.Equal(0L, await AssignmentsAsync(e.X.Org, rec));
    }

    [Fact] // G31d (guard, cross-org): Bravo assigning a slot of Alpha's locked claim gets the unknown-id 404 body; no row
    public async Task CSE31_CrossOrg_GivenBravo_WhenAssignsAlphaSlot_Then404NoRow()
    {
        var b = await R12Pack.OrgAsync(fx, "rc-cse31x-b", Mar1);
        var e = await FixtureOrgAsync(fx, "cse31x");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        Now = Mar2;
        await SignBothAsync(fx, e, rec);
        Assert.Equal(await NotFoundAsync(await AssignAsync(b.AdminA, Guid.CreateVersion7(), 1, b.AdminAId), "assign on a random id"),
            await NotFoundAsync(await AssignAsync(b.AdminA, rec, 1, b.AdminAId), "Bravo assigns on Alpha's claim"));
        Assert.Equal(0L, await AssignmentsAsync(e.X.Org, rec));
    }
}
