using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R2 REC-22 (separation of duties, Should; PD11, RC8) and REC-29 (sequence checks, Must), QA. Both are REUSE rows: the engine exists
/// (Run 9 R3), R2 changes content only, so these tests pin today's behaviour on the R2 slots fixture (R15b.SlotsFixture: __PACK___sod slot 2
/// excludes earlier_signer and record_creator with allow_override false; __PACK___seq slots 1 and 3 required, 2 optional) and on
/// test_pack_slotted_action (three required slots). They are expected green before and after R2 (tests-only rows); a red one is a regression.
/// The structural half of REC-22-AC3 (every shipped regulated_records slot rule satisfies PD11) is in Run15RoundR2Tests.
/// </summary>
public sealed class Run15R2SeparationAndSequenceTests(TestDatabase fx)
{
    private sealed record W(R9Calc.Ctx X, Slots S, R2Pack.Person Dana, R2Pack.Person Marcus, R2Pack.Person Lena);

    private async Task<W> WorldAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        var s = await SlotsPackAsync(fx, x);
        return new W(x, s, await SignerAsync(fx, x, "Dana"), await SignerAsync(fx, x, "Marcus"), await SignerAsync(fx, x, "Lena"));
    }

    // ============================================================================ REC-22

    [Fact] // REC-22-AC1 (Should): Dana creates R-400 and signs slot 1; her slot 2 signing is 403 signature_separation_of_duties with one refusal row, nothing stored; Marcus (not the author) signs slot 2, 200
    public async Task REC22_AC1_GivenAuthorAtApprovalSlot_WhenSigning_ThenSeparationRefusedAndOtherSigns()
    {
        var w = await WorldAsync("r15-22a1");
        var rec = await SlotRecordAsync(w.Dana.Client, w.X, w.S.Sod, "R-400");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, rec, 1);
        var before = await AuditAboutAsync(fx, w.X.Org, Refused, rec);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Dana, rec, 2), 403, SoD, null, "the author at the approval slot");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec, 2));
        Assert.Equal(before + 1, await AuditAboutAsync(fx, w.X.Org, Refused, rec));
        await SignOkAsync(fx, w.Marcus, rec, 2);
    }

    [Fact] // REC-22-AC2 (Should, negative): Dana posts slot 2 with an override reason of 40 characters: 403 override not allowed, nothing stored, a refusal row with the code
    public async Task REC22_AC2_GivenOverrideNotAllowed_WhenOverrideGiven_Then403()
    {
        var w = await WorldAsync("r15-22a2");
        var rec = await SlotRecordAsync(w.Dana.Client, w.X, w.S.Sod, "R-400");
        Now = Day16(9);
        await SignOkAsync(fx, w.Lena, rec, 1);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Dana, rec, 2, overrideReason: "Only qualified approver on shift tonight."), 403, "override_not_allowed", null, "override where the rule says no");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec, 2));
        Assert.True(await RowsWithAsync(fx, w.X.Org, Refused, "override_not_allowed") >= 1, "a refusal row with the code");
    }

    [Fact] // REC-22-AC3 (Should, concurrency and isolation): Lena tries slots 1 and 2 from two sessions at once: exactly one stored signature; Nadia (Bravo) posts to the Alpha record: the random-id 404, no row
    public async Task REC22_AC3_GivenParallelSlotsAndForeignCaller_WhenSigning_ThenOneStoredAnd404()
    {
        var w = await WorldAsync("r15-22a3");
        var b = await WorldAsync("r15-22a3b");
        var rec = await SlotRecordAsync(w.Dana.Client, w.X, w.S.Sod, "R-400");
        Now = Day16(9);
        var second = await SignInAgainAsync(fx, w.X, w.Lena);
        await Task.WhenAll(SignAsync(fx, w.Lena, rec, 1, version: 1), SignAsync(fx, w.Lena, rec, 2, version: 1, client: second));
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec));
        Assert.Equal(await R15.NotFoundAsync(await SignAsync(fx, b.Dana, Guid.CreateVersion7(), 1, version: 1), "random"),
            await R15.NotFoundAsync(await SignAsync(fx, b.Dana, rec, 2, version: 1), "Nadia"));
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec));
    }

    // ============================================================================ REC-29

    [Fact] // REC-29-AC1: R-700 (three required slots) with only the author signed: Marcus reads the slots (slot 3 blocked, the reason naming the reviewer slot) and posts slot 3: 409 signature_slot_out_of_order, nothing stored, one refusal row
    public async Task REC29_AC1_GivenOnlyAuthorSigned_WhenApproverPostsSlot3_Then409AndBlocked()
    {
        var w = await WorldAsync("r15-29a1");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "R-700");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, rec, 1);
        var slot3 = SlotOf(await SlotsAsync(w.Marcus.Client, rec), 3);
        Assert.Equal("blocked", R9Calc.S(slot3, "state"));
        Assert.Contains("Reviewer", R9Calc.S(slot3, "reason") ?? string.Empty, StringComparison.Ordinal);
        var before = await AuditAboutAsync(fx, w.X.Org, Refused, rec);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Marcus, rec, 3), 409, OutOfOrder, null, "slot 3 before slot 2");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec, 3));
        Assert.Equal(before + 1, await AuditAboutAsync(fx, w.X.Org, Refused, rec));
    }

    [Fact] // REC-29-AC2 (negative and control): an optional slot 2 may be skipped (slot 3 signs); with slot 2 required, slot 3 is 409 signature_slot_out_of_order and audited
    public async Task REC29_AC2_GivenOptionalAndRequiredMiddleSlot_WhenSlot3Signed_ThenOptionalSkipsRequiredRefuses()
    {
        var w = await WorldAsync("r15-29a2");
        var optional = await SlotRecordAsync(w.Dana.Client, w.X, w.S.Seq, "R-701");
        var required = await SlottedAsync(w.Dana.Client, w.X, "R-702");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, optional, 1);
        await SignOkAsync(fx, w.Dana, required, 1);
        await SignOkAsync(fx, w.Marcus, optional, 3);
        var before = await AuditAboutAsync(fx, w.X.Org, Refused, required);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Marcus, required, 3), 409, OutOfOrder, null, "required slot 2 empty");
        Assert.Equal(before + 1, await AuditAboutAsync(fx, w.X.Org, Refused, required));
    }

    [Fact] // REC-29-AC3 (concurrency and replay): Dana posts slot 1 and Marcus slot 2 at the same instant: the row lock serializes them, slot 2 is stored only if slot 1 committed first; a replay of slot 1 with its operation id adds no row
    public async Task REC29_AC3_GivenParallelSlots1And2_WhenPosted_ThenSerializedAndNoReplayDuplicate()
    {
        var w = await WorldAsync("r15-29a3");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "R-703");
        Now = Day16(9);
        var op = Guid.NewGuid().ToString();
        var results = await Task.WhenAll(SignAsync(fx, w.Dana, rec, 1, version: 1, op: op), SignAsync(fx, w.Marcus, rec, 2, version: 1));
        Assert.True(results[0].IsSuccessStatusCode, $"slot 1: {(int)results[0].StatusCode}");
        Assert.True(results[1].IsSuccessStatusCode || results[1].StatusCode == HttpStatusCode.Conflict, $"slot 2: {(int)results[1].StatusCode}");
        await SignAsync(fx, w.Dana, rec, 1, version: 1, op: op);
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec, 1));
        Assert.True(await SigCountAsync(fx, w.X.Org, rec, 2) <= 1, "at most one slot 2 row");
        if (results[1].IsSuccessStatusCode)
        {
            var order = await fx.AsAppAsync(w.X.Org, c => Sql.RowsAsync(c, "SELECT slot_no::text FROM app.record_signature WHERE pack_record_id = @r ORDER BY signed_at, slot_no", ("r", rec)));
            Assert.Equal(["1", "2"], order);
        }
    }

    [Fact] // REC-29-AC4: Nadia (Bravo) posts to an Alpha slot and reads the Alpha slot list: both the random-id 404, no row; control: Alpha's reviewer signs slot 2 in order, 200
    public async Task REC29_AC4_GivenBravoCaller_WhenPostingAndReadingAlphaSlots_Then404AndControl()
    {
        var w = await WorldAsync("r15-29a4");
        var b = await WorldAsync("r15-29a4b");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "R-704");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, rec, 1);
        Assert.Equal(await R15.NotFoundAsync(await SignAsync(fx, b.Dana, Guid.CreateVersion7(), 2, version: 1), "random"), await R15.NotFoundAsync(await SignAsync(fx, b.Dana, rec, 2, version: 1), "Nadia posts"));
        Assert.Equal(await R15.NotFoundAsync(await b.Dana.Client.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}/signature-slots"), "random slots"),
            await R15.NotFoundAsync(await b.Dana.Client.GetAsync($"{PackRecords}/{rec}/signature-slots"), "Nadia reads"));
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec));
        await SignOkAsync(fx, w.Marcus, rec, 2);
    }
}
