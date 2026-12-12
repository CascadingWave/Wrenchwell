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
/// Run 14 R4, REF-44 (red first, PARTIAL; H6, H7; spec 2.2, 4.4): the follow-up verification test entry and the ExceedanceEntryHook: a held
/// pass with every leak resolved completes the repair task, satisfies the follow-up clock, writes followup_passed and hands the date to
/// IFollowUpTestDateSource with a recompute request for appliance:&lt;id&gt;; a pass with an unresolved leak saves but returns leaks_unresolved;
/// a failed follow-up resets repaired leaks and completes the follow-up task failed_back_to_repair; replay, race, person-only, isolation.
/// </summary>
public sealed class RefrigerantR4Ref44Tests(TestDatabase fx)
{
    /// <summary>A chain with one leak repaired on 5 Mar, a held initial test on 21 Mar and the R3 follow-up clock started (21 Mar -> 31 Mar).</summary>
    private async Task<(Chain C, Guid Leak)> VerifiedAsync(string key, bool alsoPlant2 = false)
    {
        var c = await ChainWorldAsync(fx, key, alsoPlant2: alsoPlant2);
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2));
        Now = T(Date(3, 5), 11);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(3, 5));
        Now = T(Date(3, 21), 10);
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "held", Date(3, 21), leak);
        await Starter4Async(c.L.Org, T(Date(3, 21), 11));
        return (c, leak);
    }

    private Task<long> RecomputeRequestsAsync(Guid org, Guid appliance) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.calc_recompute_request WHERE series_key = @k", ("k", "appliance:" + appliance));

    [Fact] // REF-44-AC1: normal_operating_conditions false and no reason is 422 naming not_normal_reason; with reason unsafe it saves; a reason not in the list is 422
    public async Task REF44_AC1_GivenNotNormal_WhenSaved_ThenReasonFromList()
    {
        var (c, leak) = await VerifiedAsync("44a1");
        Now = T(Date(3, 24), 11);
        await IsCodeAsync(await TestAsync(c.L.Dana, c.Record, "followup_test", "held", Date(3, 24), leak, normal: false), 422, "not_normal_reason", "no reason");
        await IsCodeAsync(await TestAsync(c.L.Dana, c.Record, "followup_test", "held", Date(3, 24), leak, normal: false, notNormalReason: "too_cold"), 422, "not_normal_reason", "not in the list");
        await R12Rec.CreatedAsync(await TestAsync(c.L.Dana, c.Record, "followup_test", "held", Date(3, 24), leak, normal: false, notNormalReason: "unsafe"), "with unsafe");
        Assert.Contains("unsafe", (await EntryRowsAsync(fx, c.L.Org, c.Record, "followup_test")).Single(), StringComparison.Ordinal);
    }

    [Fact] // REF-44-AC2: every leak resolved, a held follow-up on 24 Mar: the repair task completed and the follow-up clock satisfied on 24 Mar, followup_passed with passedOn 24 Mar in the same transaction, the date source answers 24 Mar and one recompute request exists for appliance:<id>; the detail shows the link closed
    public async Task REF44_AC2_GivenResolvedLeaks_WhenFollowupHeld_ThenSatisfiedAndHandedOff()
    {
        var (c, leak) = await VerifiedAsync("44a2");
        var requests = await RecomputeRequestsAsync(c.L.Org, c.L.A);
        Now = T(Date(3, 24), 11);
        var entry = await TestOkAsync(c.L.Dana, c.Record, "followup_test", "held", Date(3, 24), leak);
        var repair = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        var follow = await ChainClockAsync(fx, c.L.Org, c.Record, Followup);
        Assert.StartsWith("done|", await TaskStateAsync(fx, c.L.Org, repair.Id), StringComparison.Ordinal);
        Assert.Equal("satisfied", follow.Status);
        var text = await AuditTextAsync(fx, c.L.Org, FollowupPassed);
        Assert.Contains(Ds(Date(3, 24)), text, StringComparison.Ordinal);
        Assert.Contains(entry.ToString(), text, StringComparison.Ordinal);
        Assert.Equal(requests + 1, await RecomputeRequestsAsync(c.L.Org, c.L.A));
        Assert.Equal(Ds(Date(3, 24)), await FollowUpDateAsync(c.L.Org, c.L.W.DanaId, c.L.A));
        Assert.Contains("closed", ClockOf(await DetailAsync(c.L.Dana, c.Record), Followup)?.ToJsonString() ?? "satisfied", StringComparison.Ordinal);
    }

    [Fact] // REF-44-AC3: one leak still identified: the held follow-up saves and writes the event, the clocks stay open, the answer lists the unresolved leak ids with leaks_unresolved, the repair clock keeps its due
    public async Task REF44_AC3_GivenUnresolvedLeak_WhenFollowupHeld_ThenSavedWarningOpen()
    {
        var (c, leak) = await VerifiedAsync("44a3");
        var open = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 22), LeakFields("Liquid line, north wall sleeve", null, Date(3, 22)));
        Now = T(Date(3, 24), 11);
        var res = await TestAsync(c.L.Dana, c.Record, "followup_test", "held", Date(3, 24), leak);
        var text = await BodyAsync(res);
        Assert.True(res.IsSuccessStatusCode, "the entry is always saved: " + text);
        Assert.Contains(LeaksUnresolved, text, StringComparison.Ordinal);
        Assert.Contains(open.ToString(), text, StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, FollowupPassed));
        var repair = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal(["running", Ds(Date(3, 31))], [repair.Status, repair.Due]);
        Assert.Equal("running", (await ChainClockAsync(fx, c.L.Org, c.Record, Followup)).Status);
    }

    [Fact] // REF-44-AC4: leak 1 repaired and a failed follow-up on 22 Mar: leak 1 back to identified with a status reason naming the test, followup_failed written, the repair due unchanged, no new window; the follow-up task completed failed_back_to_repair; a later held initial test starts a new follow-up clock
    public async Task REF44_AC4_GivenFailedFollowup_WhenSaved_ThenLeakResetNoNewWindow()
    {
        var (c, leak) = await VerifiedAsync("44a4");
        var follow = await ChainClockAsync(fx, c.L.Org, c.Record, Followup);
        Now = T(Date(3, 22), 11);
        var test = await TestOkAsync(c.L.Dana, c.Record, "followup_test", "failed", Date(3, 22), leak);
        var row = (await EntryRowsAsync(fx, c.L.Org, c.Record, "leak")).Single().Split('|');
        Assert.Equal("identified", row[2]);
        Assert.Contains(test.ToString(), row[5], StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, FollowupFailed));
        Assert.Equal(Ds(Date(3, 31)), (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Due);
        Assert.Equal("done|failed_back_to_repair", await TaskStateAsync(fx, c.L.Org, follow.Id));
        Now = T(Date(3, 25), 11);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(3, 25));
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "held", Date(3, 25), leak);
        await Starter4Async(c.L.Org, T(Date(3, 25), 12));
        Assert.Equal(2, (await ChainAsync(fx, c.L.Org, c.Record)).Count(k => k.Code == Followup));
    }

    [Fact] // REF-44-AC5: start 1 Mar, failed initial on 13 Mar, held initial on 21 Mar, follow-up on 31 Mar: the follow-up due is 31 Mar (21 Mar + the content length), the repair window still ends 31 Mar, the pass on day 30 satisfies both
    public async Task REF44_AC5_GivenDay12_20_30_WhenFollowupOnDay30_ThenBothSatisfied()
    {
        var c = await ChainWorldAsync(fx, "44a5");
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2));
        Now = T(Date(3, 13), 10);
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "failed", Date(3, 13), leak);
        Now = T(Date(3, 20), 10);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(3, 20));
        Now = T(Date(3, 21), 10);
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "held", Date(3, 21), leak);
        await Starter4Async(c.L.Org, T(Date(3, 21), 11));
        Assert.Equal(Ds(Date(3, 21).AddDays(ContentInt(Followup, "value"))), (await ChainClockAsync(fx, c.L.Org, c.Record, Followup)).Due);
        Now = T(Date(3, 31), 10);
        await TestOkAsync(c.L.Dana, c.Record, "followup_test", "held", Date(3, 31), leak);
        Assert.Equal("satisfied", (await ChainClockAsync(fx, c.L.Org, c.Record, Followup)).Status);
        Assert.StartsWith("done|", await TaskStateAsync(fx, c.L.Org, (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Id), StringComparison.Ordinal);
    }

    [Fact] // REF-44-AC6: the held follow-up sent twice with one operation id: one entry, one followup_passed; two technicians saving a held follow-up at once: two entries (facts), the clocks satisfied once, one followup_passed per entry
    public async Task REF44_AC6_GivenReplayAndRace_WhenFollowupHeld_ThenSatisfiedOnce()
    {
        var (c, leak) = await VerifiedAsync("44a6");
        var op = Guid.NewGuid().ToString();
        Now = T(Date(3, 24), 11);
        await R12Rec.CreatedAsync(await TestAsync(c.L.Dana, c.Record, "followup_test", "held", Date(3, 24), leak, op: op), "first");
        Is(await TestAsync(c.L.Dana, c.Record, "followup_test", "held", Date(3, 24), leak, op: op), HttpStatusCode.OK, "replay");
        Assert.Single(await EntryRowsAsync(fx, c.L.Org, c.Record, "followup_test"));
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, FollowupPassed));

        var (r, leak2) = await VerifiedAsync("44a6b");
        var m = await MarcusAsync(fx, r.L);
        var t = await MarcusAsync(fx, r.L, "Tess");
        Now = T(Date(3, 24), 11);
        var both = await Task.WhenAll(TestAsync(m.Client, r.Record, "followup_test", "held", Date(3, 24), leak2), TestAsync(t.Client, r.Record, "followup_test", "held", Date(3, 24), leak2, minute: 45));
        Assert.All(both, x => Assert.True(x.IsSuccessStatusCode, "both facts are saved"));
        Assert.Equal(2, (await EntryRowsAsync(fx, r.L.Org, r.Record, "followup_test")).Count);
        Assert.Equal(2L, await AuditAsync(fx, r.L.Org, FollowupPassed));
        var f = await ChainClockAsync(fx, r.L.Org, r.Record, Followup);
        Assert.Equal("satisfied", f.Status);
        Assert.Equal(1L, await fx.CountAsync(r.L.Org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'workorders.clock.%' AND entity_id = @k AND new_value::text LIKE '%satisf%'",
            ("k", f.Id))); // the clocks are satisfied once
        Assert.StartsWith("done|", await TaskStateAsync(fx, r.L.Org, (await ChainClockAsync(fx, r.L.Org, r.Record, Repair)).Id), StringComparison.Ordinal);
    }

    [Fact] // REF-44-AC7: a user without refrigerant.create 403; an API key refused; Ravi and Nadia the same 404 body; no clock changes and no event; NC1 Marcus saves 200; NC2 Marcus reads the anchor (the detail outcome) 200
    public async Task REF44_AC7_GivenNoVerbKeyOtherSiteOrg_WhenFollowup_ThenRefused()
    {
        var (c, leak) = await VerifiedAsync("44a7", alsoPlant2: true);
        Now = T(Date(3, 24), 11);
        var viewer = await WithVerbsAsync(fx, c.L.W, "Vic", [c.L.W.Plant1], "refrigerant.view", "pack_records.view", "pack_records.edit");
        Is(await TestAsync(viewer.Client, c.Record, "followup_test", "held", Date(3, 24), leak), HttpStatusCode.Forbidden, "no refrigerant.create");
        await KeyRefusedAsync(fx, c.L, R12Rec.EntriesPath(c.Record), R12Rec.EntryBody("followup_test", new() { ["status"] = "held" }, T(Date(3, 24), 9)), "an API key");
        var ravi = await RaviAsync(fx, c.L);
        var bravo = await BravoWorldAsync(fx, "44a7");
        foreach (var (who, client) in new[] { ("Ravi", ravi.Client), ("Nadia", bravo.Dana) })
            await SameNotFoundAsync(() => TestAsync(client, Guid.CreateVersion7(), "followup_test", "held", Date(3, 24), leak), () => TestAsync(client, c.Record, "followup_test", "held", Date(3, 24), leak),
                $"{who} saves a follow-up");
        Assert.Equal(0L, await AuditAsync(fx, c.L.Org, FollowupPassed));
        Assert.Equal("running", (await ChainClockAsync(fx, c.L.Org, c.Record, Followup)).Status);
        var marcus = await MarcusAsync(fx, c.L);
        await TestOkAsync(marcus.Client, c.Record, "followup_test", "held", Date(3, 24), leak); // NC1
        Assert.NotNull((await DetailAsync(marcus.Client, c.Record))["outcome"]); // NC2
    }
}
