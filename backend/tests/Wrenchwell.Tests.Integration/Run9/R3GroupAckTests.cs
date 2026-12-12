using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3, PEN-27 group acknowledgment (AC1 to AC6), red first. A group is a slot rule with signer_mode group (test_pack_safety_meeting slot 1,
/// test_pack_toolbox_talk slot 1 with min_signers 2) and a roster in app.record_slot_assignment. Routes: R3Sig Q2. The 20 repetitions of AC5
/// use 20 fresh records. records.slot.completed is matched by the record (entity or payload), written once in the last signer's transaction
/// (its audit sequence follows the last records.signature.signed row of the record).
/// </summary>
public sealed class R3GroupAckTests(TestDatabase fx)
{
    private async Task<(R9Calc.Ctx X, R2Pack.Person Dana, R2Pack.Person Eli, R2Pack.Person Sam, R2Pack.Person Sup)> TeamAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Local(18, 6);
        return (x, await SignerAsync(fx, x, "Dana"), await SignerAsync(fx, x, "Eli"), await SignerAsync(fx, x, "Sam"), await SignerAsync(fx, x, "Sue"));
    }

    private async Task<Guid> MeetingAsync(R9Calc.Ctx x, ApiClient c, string type, params R2Pack.Person[] roster)
    {
        var rec = await RecordAsync(c, x, type, "SM-" + Hex(4), new() { ["topic"] = "Ladder safety" });
        foreach (var p in roster) await AssignAsync(x.AdminA, rec, 1, p.Id);
        return rec;
    }

    // ============================================================================ AC1

    [Fact] // PEN-27-AC1: roster Dana, Eli, Sam sign at 06:58, 07:01, 07:04: three slot-1 rows each with its own printed name, meaning acknowledged, session id and record version; the pending list shows nobody pending; records.slot.completed once, after Sam's signature
    public async Task PEN27_AC1_GivenRosterOfThree_WhenAllSign_ThenThreeRowsAndCompletedOnce()
    {
        var (x, dana, eli, sam, sup) = await TeamAsync("p27-ac1");
        var rec = await MeetingAsync(x, sup.Client, Meeting, dana, eli, sam);
        Now = Local(18, 6, 58);
        await SignOkAsync(fx, dana, rec, 1);
        Now = Local(18, 7, 1);
        await SignOkAsync(fx, eli, rec, 1);
        Now = Local(18, 7, 4);
        await SignOkAsync(fx, sam, rec, 1);

        var sigs = await R9Calc.ListAsync(sup.Client, SignaturesPath(rec));
        Assert.Equal(new[] { dana.Name, eli.Name, sam.Name }.Order().ToArray(), sigs.Select(s => R9Calc.S(s, "signerName")!).Order().ToArray());
        Assert.All(sigs, s => Assert.Equal("acknowledged", R9Calc.S(s, "meaning")));
        var rows = await SigRowsAsync(fx, x.Org, rec);
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.False(string.IsNullOrEmpty(r.Split('|')[5]), "a session id on each row: " + r));
        Assert.DoesNotContain(await PendingAsync(sup.Client, rec), p => R9Calc.S(p, "state") == "pending");
        Assert.Equal(1L, await AuditAboutAsync(fx, x.Org, SlotCompleted, rec));
        var samSig = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.record_signature WHERE pack_record_id = @r AND signer_user_id = @u", ("r", rec), ("u", sam.Id)));
        var completedSeq = await fx.CountAsync(x.Org, """
            SELECT max(seq) FROM audit.audit_event WHERE action = @a AND (entity_id = @r OR new_value::text LIKE '%' || @t || '%')
            """, ("a", SlotCompleted), ("r", rec), ("t", rec.ToString()));
        var samSeq = await fx.CountAsync(x.Org, "SELECT max(seq) FROM audit.audit_event WHERE action = @a AND entity_id = @s", ("a", Signed), ("s", samSig));
        Assert.True(completedSeq > samSeq && samSeq > 0, $"completed ({completedSeq}) after Sam's signed row ({samSeq})");
    }

    // ============================================================================ AC2

    [Fact] // PEN-27-AC2: before Sam signs a supervisor reads the pending list at 07:02: Sam pending, Dana and Eli signed with their times; slot 2 (Supervisor review) is refused naming slot 1
    public async Task PEN27_AC2_GivenTwoOfThreeSigned_WhenPendingRead_ThenSamPendingAndSlot2Refused()
    {
        var (x, dana, eli, sam, sup) = await TeamAsync("p27-ac2");
        var rec = await MeetingAsync(x, sup.Client, Meeting, dana, eli, sam);
        Now = Local(18, 6, 58);
        var signFrom = await R7.DbNowAsync(fx); // K741: the database clock around Dana's signing
        await SignOkAsync(fx, dana, rec, 1);
        var signTo = await R7.DbNowAsync(fx);
        Now = Local(18, 7, 1);
        await SignOkAsync(fx, eli, rec, 1);
        Now = Local(18, 7, 2);
        var pending = await PendingAsync(sup.Client, rec);
        Assert.Equal("pending", R9Calc.S(pending.Single(p => R9Calc.G(p, "userId") == sam.Id), "state"));
        Assert.Equal(sam.Name, R9Calc.S(pending.Single(p => R9Calc.G(p, "userId") == sam.Id), "name"));
        var d = pending.Single(p => R9Calc.G(p, "userId") == dana.Id);
        Assert.Equal("signed", R9Calc.S(d, "state"));
        // Run 9 R7 (disclosed amendment, register K741, authorized by the Orchestrator): the signing time is the database clock (DE4); was Local(18, 6, 58)
        Assert.InRange(DateTimeOffset.Parse(R9Calc.S(d, "signedAt")!, System.Globalization.CultureInfo.InvariantCulture), signFrom.AddMilliseconds(-5), signTo.AddMilliseconds(5));
        Assert.Equal("signed", R9Calc.S(pending.Single(p => R9Calc.G(p, "userId") == eli.Id), "state"));
        await R9Calc.RefusedAsync(await SignAsync(fx, sup, rec, 2), 409, OutOfOrder, "Slot 1 (Attendees, acknowledged) must be signed first.", "supervisor review before the group completes");
    }

    // ============================================================================ AC3

    [Fact] // PEN-27-AC3: Taylor (not on the roster) is 403 signature_not_expected; Dana again with a new operation id is 409 signature_already_signed; with the same operation id the replay returns Dana's signature; after the administrator adds Taylor (records.slotassignment.assigned) Taylor signs
    public async Task PEN27_AC3_GivenNotOnRosterAndDoubleTap_WhenSigning_ThenRefusedReplayedThenAdded()
    {
        var (x, dana, eli, sam, sup) = await TeamAsync("p27-ac3");
        var taylor = await SignerAsync(fx, x, "Taylor");
        var rec = await MeetingAsync(x, sup.Client, Meeting, dana, eli, sam);
        var op = Guid.NewGuid().ToString();
        var first = await R9Calc.OkAsync(await SignAsync(fx, dana, rec, 1, op: op), "Dana signs");
        await R9Calc.RefusedAsync(await SignAsync(fx, taylor, rec, 1), 403, NotExpected, null, "not on the roster");
        await R9Calc.RefusedAsync(await SignAsync(fx, dana, rec, 1), 409, AlreadySigned, null, "double tap, new operation id");
        Assert.Equal(R9Calc.Id(first), R9Calc.Id(await R9Calc.OkAsync(await SignAsync(fx, dana, rec, 1, op: op), "replay, same operation id")));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r AND signer_user_id = @u", ("r", rec), ("u", dana.Id)));

        var assignment = await AssignAsync(x.AdminA, rec, 1, taylor.Id);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, Assigned, assignment));
        await SignOkAsync(fx, taylor, rec, 1, what: "Taylor signs once added");
    }

    // ============================================================================ AC4

    [Fact] // PEN-27-AC4: a B user reads the pending list or signs with A's record id (a B user with the same name listed nowhere in A): 404 and no row; NC: A's supervisor reads the list
    public async Task PEN27_AC4_GivenOtherOrganization_WhenPendingOrSigning_Then404()
    {
        // B (and its Dana) first: an organization is built at the pack-on instant, so building B after A would move the shared clock back before
        // A's role grants; this order keeps the clock monotonic
        var b = await OrgAsync(fx, "p27-ac4b");
        var bDana = await SignerAsync(fx, b, "Dana");
        var (a, dana, eli, sam, sup) = await TeamAsync("p27-ac4a");
        var rec = await MeetingAsync(a, sup.Client, Meeting, dana, eli, sam);
        var unknown = await UnknownBodyAsync(bDana.Client, $"{PackRecords}/{Guid.CreateVersion7()}/signatures/pending");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await bDana.Client.GetAsync($"{PackRecords}/{rec}/signatures/pending"), "B reads A's pending list"));
        Assert.Equal(HttpStatusCode.NotFound, (await SignAsync(fx, bDana, rec, 1, version: 1)).StatusCode);
        Assert.Equal(0L, await SigCountAsync(fx, a.Org, rec));
        Assert.Equal(3, (await PendingAsync(sup.Client, rec)).Length); // NC1
    }

    // ============================================================================ AC5

    [Fact] // PEN-27-AC5: the last two roster members (Eli, Sam) submit at the same instant, 20 fresh records: both stored every time and records.slot.completed exactly once per record
    public async Task PEN27_AC5_GivenLastTwoSignersAtOnce_WhenRepeated20Times_ThenBothStoredCompletedOnce()
    {
        var (x, dana, eli, sam, sup) = await TeamAsync("p27-ac5");
        for (var i = 0; i < 20; i++)
        {
            var rec = await MeetingAsync(x, sup.Client, Meeting, dana, eli, sam);
            await SignOkAsync(fx, dana, rec, 1);
            var v = await VersionAsync(sup.Client, rec);
            var results = await Task.WhenAll(PostSigAsync(eli.Client, rec, SigBody(1, v, fx.Password, null)), PostSigAsync(sam.Client, rec, SigBody(1, v, fx.Password, null)));
            Assert.True(results.All(r => r.IsSuccessStatusCode), $"run {i}: {string.Join(", ", results.Select(r => (int)r.StatusCode))}");
            Assert.Equal(3L, await SigCountAsync(fx, x.Org, rec, 1));
            Assert.Equal(1L, await AuditAboutAsync(fx, x.Org, SlotCompleted, rec));
        }
    }

    // ============================================================================ AC6

    [Fact] // PEN-27-AC6: a toolbox talk (min_signers 2, roster of 3) completes at the second signature; in a safety meeting Sam is withdrawn with a reason before signing and the slot completes with Dana and Eli; records.slotassignment.withdrawn carries the reason
    public async Task PEN27_AC6_GivenMinimumAndWithdrawn_WhenSigning_ThenCompletesEarlyAndWithoutWithdrawn()
    {
        var (x, dana, eli, sam, sup) = await TeamAsync("p27-ac6");
        var talk = await MeetingAsync(x, sup.Client, Toolbox, dana, eli, sam);
        await SignOkAsync(fx, dana, talk, 1);
        Assert.Equal(0L, await AuditAboutAsync(fx, x.Org, SlotCompleted, talk));
        await SignOkAsync(fx, eli, talk, 1);
        Assert.Equal(1L, await AuditAboutAsync(fx, x.Org, SlotCompleted, talk));

        var meeting = await RecordAsync(sup.Client, x, Meeting, "SM-W", new() { ["topic"] = "Lockout refresher" });
        await AssignAsync(x.AdminA, meeting, 1, dana.Id);
        await AssignAsync(x.AdminA, meeting, 1, eli.Id);
        var samAssignment = await AssignAsync(x.AdminA, meeting, 1, sam.Id);
        const string reason = "On leave this week (QA)";
        await R9Calc.OkAsync(await WithdrawAsync(x.AdminA, meeting, samAssignment, reason), "withdraw Sam");
        Assert.Contains(reason, await R2Pack.AuditTextAsync(fx, x.Org, Withdrawn, samAssignment), StringComparison.Ordinal);
        await SignOkAsync(fx, dana, meeting, 1);
        await SignOkAsync(fx, eli, meeting, 1);
        Assert.Equal(1L, await AuditAboutAsync(fx, x.Org, SlotCompleted, meeting));
        await R9Calc.RefusedAsync(await SignAsync(fx, sam, meeting, 1), 403, NotExpected, null, "a withdrawn person is no longer expected");
    }

    [Fact] // PEN-27-AC6: a withdrawal without a reason is refused 422 and the assignment stays active
    public async Task PEN27_AC6_GivenWithdrawWithoutReason_WhenPosted_Then422()
    {
        var (x, dana, _, _, sup) = await TeamAsync("p27-ac6r");
        var meeting = await RecordAsync(sup.Client, x, Meeting, "SM-R", new() { ["topic"] = "Ladders" });
        var a = await AssignAsync(x.AdminA, meeting, 1, dana.Id);
        Assert.Equal(422, (int)(await WithdrawAsync(x.AdminA, meeting, a, reason: null)).StatusCode);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_slot_assignment WHERE id = @a AND withdrawn_at IS NULL", ("a", a)));
    }
}
