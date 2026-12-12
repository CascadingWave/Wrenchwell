using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R4, REF-40 (red first, NET-NEW; RR12, Q6; spec 2.2, 3.3, 4.3, 5): the industrial process shutdown variant. A person with
/// refrigerant.approve records a decision entry; the repair clock's variant changes, its due is recomputed from the content variant length
/// with pauses kept, the old due is kept in a variant correction row; changing back recomputes again; default no; a version with no
/// variant_length refuses; person-only; replay and race; isolation. Lengths are read from the shipped content (U10).
/// </summary>
public sealed class RefrigerantR4Ref40Tests(TestDatabase fx)
{
    private const string Reason = "Rack feeds the blast freezer; shutting it for repair is required per plant manager";

    private static DateOnly VariantDue(DateOnly start, int pausedDays = 0) => start.AddDays(ContentInt(Repair, "variant_length") + pausedDays);

    [Fact] // REF-40-AC1: Elena decides shutdown_required: the repair clock shows variant industrial_process_shutdown and due = 1 Mar + the content variant length (29 Jun), the old due 31 Mar kept in a variant correction row, other chain clocks unchanged, variant_changed and decision_recorded with her id and reason
    public async Task REF40_AC1_GivenShutdownRequired_WhenDecided_ThenVariantDue()
    {
        var c = await ChainWorldAsync(fx, "40a1");
        var elena = await ElenaAsync(fx, c.L);
        var others = (await ChainAsync(fx, c.L.Org, c.Record)).Where(k => k.Code != Repair).ToList();
        await R12Rec.CreatedAsync(await DecideExAsync(elena.Client, c.Record, "shutdown_required", "approved", Reason), "Elena decides");
        var k = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal([ShutdownVariant, Ds(VariantDue(Date(3, 1)))], [k.Variant, k.Due]);
        Assert.Equal(Ds(Date(6, 29)), k.Due);
        var row = (await CorrectionsAsync(fx, c.L.Org, k.Id)).Single().Split('|');
        Assert.Equal(["variant", Ds(Date(3, 31)), Ds(Date(6, 29))], [row[0], row[2], row[4]]);
        Assert.Equal([string.Empty, ShutdownVariant, elena.Id.ToString()], [row[8], row[9], row[7]]); // M240: both variants kept, the person who decided (QA H18)
        Assert.Equal(others.Select(o => o.Due), (await ChainAsync(fx, c.L.Org, c.Record)).Where(x => x.Code != Repair).Select(o => o.Due));
        Assert.Equal("true", await FieldAsync(fx, c.L.Org, c.Record, "shutdown_required"));
        foreach (var e in new[] { VariantChanged, DecisionRecorded })
        {
            var text = await AuditTextAsync(fx, c.L.Org, e);
            Assert.Contains(elena.Id.ToString(), text, StringComparison.Ordinal);
            Assert.Contains("blast freezer", text, StringComparison.Ordinal);
        }
    }

    [Fact] // REF-40-AC2: on 10 Apr shutdown_not_required with an empty reason is 422 and nothing changes; with a reason the due returns to 31 Mar, the clock is breached at the next job (not closed), two variant rows are visible and both decision entries kept
    public async Task REF40_AC2_GivenChangeBack_WhenDecided_ThenRecomputedBothKept()
    {
        var c = await ChainWorldAsync(fx, "40a2");
        await R12Rec.CreatedAsync(await DecideExAsync(c.L.Dana, c.Record, "shutdown_required", "approved", Reason), "shutdown required");
        Now = T(Date(4, 10), 9);
        Is(await DecideExAsync(c.L.Dana, c.Record, "shutdown_not_required", "approved", ""), HttpStatusCode.UnprocessableEntity, "an empty reason");
        Assert.Equal(Ds(Date(6, 29)), (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Due);
        await R12Rec.CreatedAsync(await DecideExAsync(c.L.Dana, c.Record, "shutdown_not_required", "approved", "Plant manager confirmed the freezer can run on the standby rack"), "back");
        var k = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal([string.Empty, Ds(Date(3, 31))], [k.Variant, k.Due]);
        await BreachAsync(c.L.Org, T(Date(4, 11), 1));
        Assert.Equal("breached", (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Status);
        var rows = (await CorrectionsAsync(fx, c.L.Org, k.Id)).Select(r => r.Split('|')).ToList();
        Assert.Equal([Ds(Date(6, 29)), Ds(Date(3, 31))], rows.Select(r => r[4]).ToArray());
        Assert.Equal(2, (await EntryRowsAsync(fx, c.L.Org, c.Record, "decision")).Count);
    }

    [Fact] // REF-40-AC3: a new chain on RK-4: shutdown_required false, every clock's variant null, no decision entry
    public async Task REF40_AC3_GivenNewChain_WhenCreated_ThenDefaultNo()
    {
        var c = await ChainWorldAsync(fx, "40a3");
        Assert.Equal("false", await FieldAsync(fx, c.L.Org, c.Record, "shutdown_required"));
        Assert.All(await ChainAsync(fx, c.L.Org, c.Record), k => Assert.Equal(string.Empty, k.Variant));
        Assert.Empty(await EntryRowsAsync(fx, c.L.Org, c.Record, "decision"));
    }

    [Fact] // REF-40-AC4: a repair clock paused by a mothball with 12 days left and resumed with paused_total_days 92: the variant due is the content variant due plus the 92 kept days, pause rows unchanged, the correction row shows both dates
    public async Task REF40_AC4_GivenKeptPause_WhenVariantChanged_ThenPauseDaysKept()
    {
        var c = await ChainWorldAsync(fx, "40a4");
        Now = T(Date(3, 19), 9);
        await MothballOkAsync(c.L.Dana, c.L.A);
        await Starter4Async(c.L.Org, T(Date(3, 19), 10));
        await SmallAddAsync(c.L, T(Date(6, 19)));
        await Starter4Async(c.L.Org, T(Date(6, 19), 11));
        var paused = await PausedTotalAsync(fx, c.L.Org, c.Repair.Id);
        Assert.Equal(92L, paused);
        var pausesBefore = await PausesAsync(fx, c.L.Org, c.Repair.Id);
        await R12Rec.CreatedAsync(await DecideExAsync(c.L.Dana, c.Record, "shutdown_required", "approved", Reason), "variant after the pause");
        var k = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal(Ds(VariantDue(Date(3, 1), 92)), k.Due);
        Assert.Equal(pausesBefore, await PausesAsync(fx, c.L.Org, c.Repair.Id));
        var row = (await CorrectionsAsync(fx, c.L.Org, k.Id)).Single().Split('|');
        Assert.Equal([Ds(Date(3, 31).AddDays(92)), k.Due], [row[2], row[4]]);
    }

    [Fact] // REF-40-AC5: Tom (no refrigerant.approve) gets 403; a rule and an API key are refused with action_refused; the flag, clocks and dues are unchanged
    public async Task REF40_AC5_GivenNoVerbRuleKey_WhenDeciding_ThenRefused()
    {
        var c = await ChainWorldAsync(fx, "40a5");
        var tom = await TomAsync(fx, c.L);
        Is(await DecideExAsync(tom.Client, c.Record, "shutdown_required", "approved", Reason), HttpStatusCode.Forbidden, "Tom");
        await NonPersonsRefusedAsync(c.L.Org, "ClockVariantService", "ChangeVariantAsync", new { variant = ShutdownVariant, reason = Reason }, [c.Repair.Id], "change the variant");
        await KeyRefusedAsync(fx, c.L, DecisionsPath(c.Record), new { decisionKind = "shutdown_required", decision = "approved", reason = Reason }, "the decision route");
        Assert.True(await AuditAsync(fx, c.L.Org, ActionRefused) >= 6, "refusals are audited");
        var k = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal([string.Empty, c.Repair.Due], [k.Variant, k.Due]);
        Assert.Equal("false", await FieldAsync(fx, c.L.Org, c.Record, "shutdown_required"));
    }

    [Fact] // REF-40-AC6: the decision sent twice with one operation id writes one decision entry and one variant row (stored result); two approvers posting opposite decisions at once: one wins, the other is 409 already_decided naming the winner, the dues match the winner
    public async Task REF40_AC6_GivenReplayAndRace_WhenDeciding_ThenOnceAndWinner()
    {
        var c = await ChainWorldAsync(fx, "40a6");
        var op = Guid.NewGuid().ToString();
        await R12Rec.CreatedAsync(await DecideExAsync(c.L.Dana, c.Record, "shutdown_required", "approved", Reason, op: op), "first");
        Is(await DecideExAsync(c.L.Dana, c.Record, "shutdown_required", "approved", Reason, op: op), HttpStatusCode.OK, "replay");
        Assert.Single(await EntryRowsAsync(fx, c.L.Org, c.Record, "decision"));
        Assert.Single(await CorrectionsAsync(fx, c.L.Org, c.Repair.Id));

        var r = await ChainWorldAsync(fx, "40a6b");
        var elena = await ElenaAsync(fx, r.L);
        var both = await Task.WhenAll(DecideExAsync(elena.Client, r.Record, "shutdown_required", "approved", Reason),
            DecideExAsync(r.L.Ines, r.Record, "shutdown_not_required", "approved", "Standby rack can carry the freezer during the repair"));
        Assert.Single(both, x => x.IsSuccessStatusCode);
        var loser = both.Single(x => !x.IsSuccessStatusCode);
        await IsCodeAsync(loser, 409, AlreadyDecidedCode, "the losing decision");
        var won = both[0].IsSuccessStatusCode ? ShutdownVariant : string.Empty;
        Assert.Equal(won, (await ChainClockAsync(fx, r.L.Org, r.Record, Repair)).Variant);
    }

    [Fact] // REF-40-AC7: the generic variant route for a clock whose template version has no variant_length (ref84.followup) is 422 no_variant_on_version; nothing changes
    public async Task REF40_AC7_GivenNoVariantLength_WhenVariantRoute_ThenRefused()
    {
        var c = await ChainWorldAsync(fx, "40a7");
        var clock = await HandClockAsync(fx, c.L.W, Followup, T(Date(3, 2)));
        await IsCodeAsync(await VariantAsync(c.L.Dana, clock, ShutdownVariant, Reason), 422, NoVariantOnVersion, "a version without variant_length");
        Assert.Empty(await CorrectionsAsync(fx, c.L.Org, clock));
    }

    [Fact] // REF-40-AC8: Nadia (Bravo) and Ravi (approve only at Depot South) posting the variant decision on Alpha's Harbor chain: the same 404 body, no change; NC1 Elena decides 200; NC2 Bravo's approver changes Bravo's own clock 200
    public async Task REF40_AC8_GivenOtherOrgAndSite_WhenDeciding_ThenSame404()
    {
        var c = await ChainWorldAsync(fx, "40a8", alsoPlant2: true);
        var ravi = await RaviAsync(fx, c.L);
        var b = await ChainWorldAsync(fx, "40a8b");
        foreach (var (who, client) in new[] { ("Ravi", ravi.Client), ("Nadia", b.L.Dana) })
        {
            await SameNotFoundAsync(() => DecideExAsync(client, Guid.CreateVersion7(), "shutdown_required", "approved", Reason), () => DecideExAsync(client, c.Record, "shutdown_required", "approved", Reason),
                $"{who} decides");
            await SameNotFoundAsync(() => VariantAsync(client, Guid.CreateVersion7(), ShutdownVariant, Reason), () => VariantAsync(client, c.Repair.Id, ShutdownVariant, Reason), $"{who} changes the variant");
        }

        Assert.Equal(string.Empty, (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Variant);
        var elena = await ElenaAsync(fx, c.L);
        await R12Rec.CreatedAsync(await DecideExAsync(elena.Client, c.Record, "shutdown_required", "approved", Reason), "NC1");
        await R12Rec.CreatedAsync(await DecideExAsync(b.L.Dana, b.Record, "shutdown_required", "approved", Reason), "NC2");
    }
}
