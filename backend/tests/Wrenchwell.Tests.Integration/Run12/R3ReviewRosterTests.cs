using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R3 (QA, red first): SAF-29 the responsibility review per employee (Functional Spec Safety R3 3.2, 3.5; Addendum S5f, S36). Slot 1 of
/// lockout_inspection is a group slot whose roster is seeded at create from the qualifications authorized on the procedure in force on the
/// inspection date; each attendee acknowledges once (records.inspection.reviewed per acknowledgment, same transaction); allow_after_lock lets
/// a pending attendee acknowledge after the certification while edits stay 409 record_locked. The tile safety.reviews_pending is a definition
/// only in R3 (R6 renders it, F541): its count is asserted through the pending list here. Codes as built (PEN-27): not on the roster 403
/// signature_not_expected; a second acknowledgment 409 signature_already_signed. Contract: R12InspSupport.cs I3, I4.
/// </summary>
public sealed class R3ReviewRosterTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb10 = Chi(2027, 2, 10, 14);

    private static string PendingPath(Guid rec) => $"{R2Pack.PackRecords}/{rec}/signatures/pending";

    [Fact] // SAF-29-AC1: roster Alice, Greg, Hana seeded; Alice and Greg acknowledge: two slot 1 signatures, Hana pending, slot 1 not complete, records.inspection.reviewed twice
    public async Task SAF29_AC1_GivenSeededRoster_WhenTwoAcknowledge_ThenHanaPendingAndSlotOpen()
    {
        var w = await WorldAsync(fx, "v-ac1");
        var rec = await RecordAsync(w, Feb10);
        Assert.Equal(new[] { w.Alice.Id, w.Greg.Id, w.Hana.Id }.Select(g => g.ToString()).Order(StringComparer.Ordinal), await RosterAsync(fx, w.Org, rec));
        Assert.Equal(3L, await AuditNamingAsync(fx, w.Org, R3Sig.Assigned, rec));
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges");
        await R3Sig.SignOkAsync(fx, w.Greg, rec, 1, what: "Greg acknowledges");
        Assert.Equal(2L, await R3Sig.SigCountAsync(fx, w.Org, rec, 1));
        Assert.Equal(2L, await AuditNamingAsync(fx, w.Org, Reviewed, rec));
        var pending = await R3Sig.PendingAsync(w.Bao.Client, rec);
        Assert.Equal("pending", R9Calc.S(pending.Single(p => R9Calc.G(p, "userId") == w.Hana.Id), "state"));
        Assert.Equal("signed", R9Calc.S(pending.Single(p => R9Calc.G(p, "userId") == w.Alice.Id), "state"));
        Assert.NotEqual("complete", R9Calc.S((await R3Sig.SlotsAsync(w.Bao.Client, rec)).Single(s => (int?)s["slotNo"] == 1), "state"));
    }

    [Fact] // SAF-29-AC2 / S36: after the certification Hana acknowledges on 2027-02-12 (allowed after the lock), the record is still locked for edits, nobody is pending
    public async Task SAF29_AC2_GivenLockedRecord_WhenPendingAttendeeAcknowledges_ThenSignedAndStillLocked()
    {
        var w = await WorldAsync(fx, "v-ac2");
        var rec = await CertifiedAsync(fx, w, Feb10);
        Assert.Equal("locked", (await R12Rec.LockRowAsync(fx, w.Org, rec)).Status);
        Now = Chi(2027, 2, 12, 9);
        await R3Sig.SignOkAsync(fx, w.Hana, rec, 1, what: "Hana acknowledges after the certification");
        Assert.Equal(2L, await R3Sig.SigCountAsync(fx, w.Org, rec, 1));
        Assert.Equal(2L, await AuditNamingAsync(fx, w.Org, Reviewed, rec));
        Assert.DoesNotContain(await R3Sig.PendingAsync(w.Bao.Client, rec), p => R9Calc.S(p, "state") == "pending" && R9Calc.G(p, "userId") == w.Hana.Id);
        await R9Calc.RefusedAsync(await PatchFreshAsync(w.Bao.Client, rec, new() { ["result"] = "not_satisfactory" }), 409, R12Rec.RecordLocked, null, "edit after the late acknowledgment");
        Assert.Equal("locked", (await R12Rec.LockRowAsync(fx, w.Org, rec)).Status);
    }

    [Fact] // SAF-29-AC2: Ivo withdrawn with a reason leaves the pending list (records.slotassignment.withdrawn); a 2-character reason is 422
    public async Task SAF29_AC2_GivenRosterUser_WhenWithdrawn_ThenLeavesPendingAndShortReasonRefused()
    {
        var w = await WorldAsync(fx, "v-ac2w");
        var ivo = await R4P.PersonAsync(fx, w.X, "Ivo", [w.X.South], SignerVerbs);
        await R12Proc.ScopedAsync(fx, w.L, ivo.Id, w.Doc, 1, "authorized", "2027-01-05");
        var rec = await RecordAsync(w, Feb10);
        var aid = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT id FROM app.record_slot_assignment WHERE pack_record_id = @r AND assigned_user_id = @u AND withdrawn_at IS NULL", ("r", rec), ("u", ivo.Id)));
        await R9Calc.RefusedAsync(await R3Sig.WithdrawAsync(w.Bao.Client, rec, aid, "no"), 422, null, null, "a 2-character reason");
        await R9Calc.OkAsync(await R3Sig.WithdrawAsync(w.Bao.Client, rec, aid, "Transferred to Plant 3 on 2027-02-01"), "withdraw Ivo");
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, R3Sig.Withdrawn, rec));
        Assert.DoesNotContain(await R3Sig.PendingAsync(w.Bao.Client, rec), p => R9Calc.G(p, "userId") == ivo.Id && R9Calc.S(p, "state") == "pending");
    }

    [Fact] // SAF-29-AC3: Dana (not on the roster) is refused (PEN-27 code signature_not_expected); Alice's second acknowledgment is 409 with no second row; a rule acknowledging is refused (person only) and audited
    public async Task SAF29_AC3_GivenNotOnRosterOrSecondOrRule_WhenAcknowledging_ThenRefused()
    {
        var w = await WorldAsync(fx, "v-ac3");
        var rec = await RecordAsync(w, Feb10);
        var dana = await R4P.PersonAsync(fx, w.X, "DanaO", [w.X.South], SignerVerbs);
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, dana, rec, 1), 403, R3Sig.NotExpected, null, "Dana is not on the roster");
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges");
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, w.Alice, rec, 1), 409, R12Rec.AlreadySigned, null, "Alice again");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, w.Org, rec, 1));
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var ex = await R12Rec.InvokeAsync(w.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "RecordSignatureService", "SignAsync",
            new { slotNo = 1, recordVersion = 1, password = fx.Password }, [rec]);
        Assert.True(R12Rec.IsPersonOnly(ex), "a rule acknowledges for Hana: " + R12Rec.Show(ex));
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, "rule", "rule acknowledgment");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, w.Org, rec, 1));
    }

    [Fact] // SAF-29-AC4: the pending list as Bravo's administrator and as an Alpha user outside Plant 1 is 404 (unknown-id body); NC1 a Plant 1 viewer reads it
    public async Task SAF29_AC4_GivenOtherOrgOrSite_WhenPendingRead_Then404SameBody()
    {
        var w = await WorldAsync(fx, "v-ac4");
        var rec = await RecordAsync(w, Feb10);
        var bravo = await R12Pack.OrgAsync(fx, "v-ac4-bravo", Now);
        foreach (var c in new[] { bravo.AdminA, w.X.OutOfSite })
            Assert.Equal(await UnknownBodyAsync(c, PendingPath), await R12Rec.NotFoundAsync(await c.GetAsync(PendingPath(rec)), "someone else's pending list"));
        var viewer = await R4P.PersonAsync(fx, w.X, "Vic", [w.X.South], "pack_records.view");
        Assert.Equal(3, (await R3Sig.PendingAsync(viewer.Client, rec)).Length);
    }

    [Fact] // SAF-29-AC5: Alice's acknowledgment sent twice with one operation id: one signature, one reviewed row, the replay answers 200
    public async Task SAF29_AC5_GivenSameOperationId_WhenAcknowledgedTwice_ThenOne()
    {
        const string op = "0192f0aa-2900-7000-8000-000000000001";
        var w = await WorldAsync(fx, "v-ac5");
        var rec = await RecordAsync(w, Feb10);
        var v = await R3Sig.VersionAsync(w.Alice.Client, rec);
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, w.Alice, rec, 1, version: v, op: op), "first");
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, w.Alice, rec, 1, version: v, op: op), "replay");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, w.Org, rec, 1));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, Reviewed, rec));
    }

    [Fact] // SAF-29-AC5: when records.inspection.reviewed cannot be written the acknowledgment fails and no signature exists
    public async Task SAF29_AC5_GivenAuditFailure_WhenAcknowledged_ThenNoSignature()
    {
        var w = await WorldAsync(fx, "v-ac5f");
        var rec = await RecordAsync(w, Feb10);
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, Reviewed, () => R3Sig.SignAsync(fx, w.Alice, rec, 1));
        Assert.False(res.IsSuccessStatusCode);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, w.Org, rec, 1));
    }
}
