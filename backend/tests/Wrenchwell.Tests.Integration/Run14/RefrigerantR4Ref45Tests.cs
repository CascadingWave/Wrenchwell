using System.Net;
using Wrenchwell.SharedKernel;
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
/// Run 14 R4, REF-45 (red first, NET-NEW; RR17, RC8; spec 3.6, 4.6): the derived outcome on the detail (U7 outcome {state, anchor, asOf}):
/// verified, presumed_repaired (anchor + content presumed months, no addition after), confirmed (first run after the anchor does not exceed),
/// failed (first run after the anchor exceeds, or a person's outcome entry) with the failed hand-off written once in the posting person's
/// request. The entries' 2026/2027/2028 dates are taken one scenario year later (Y, Y + 1, Y + 2) so the world (from Y-01-02) exists before
/// the first exceedance; the calendar arithmetic is the same. The leap-day clamp is a unit test (RefrigerantR4Tests). R5 owns layout v2 with
/// the plan_trigger entry and the ref84.plan clock: R4 writes the event and the notice (spec 4.6 fallback), asserted here.
/// </summary>
public sealed class RefrigerantR4Ref45Tests(TestDatabase fx)
{
    /// <summary>E1 on 20 Dec (Y) with its leak repaired, a held initial test and a held follow-up on 10 Jan (Y + 1): state verified.</summary>
    private async Task<Chain> VerifiedAsync(string key)
    {
        var c = await ChainWorldAsync(fx, key, Date(12, 20));
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(12, 21));
        Now = T(Date(1, 5, 1), 10);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(1, 5, 1));
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "held", Date(1, 5, 1), leak);
        await Starter4Async(c.L.Org, T(Date(1, 5, 1), 11));
        Now = T(Date(1, 10, 1), 10);
        await TestOkAsync(c.L.Dana, c.Record, "followup_test", "held", Date(1, 10, 1), leak);
        return c;
    }

    private static async Task<string?> StateAsync(ApiClient c, Guid record, DateOnly asOf)
    {
        Now = T(asOf, 12);
        return R9Calc.S((await DetailAsync(c, record))["outcome"], "state");
    }

    [Fact] // REF-45-AC1: a held follow-up on 10 Jan and no addition after: verified on the day before anchor + 12 calendar months (content) and presumed_repaired on that day; the detail lists the deciding dates
    public async Task REF45_AC1_GivenVerified_WhenTwelveMonthsPass_ThenPresumedRepaired()
    {
        var c = await VerifiedAsync("45a1");
        Assert.Equal("verified", await StateAsync(c.L.Dana, c.Record, Date(1, 9, 2)));
        Assert.Equal("presumed_repaired", await StateAsync(c.L.Dana, c.Record, Date(1, 10, 2)));
        var outcome = (await DetailAsync(c.L.Dana, c.Record))["outcome"]!.ToJsonString();
        Assert.Contains(Ds(Date(1, 10, 1)), outcome, StringComparison.Ordinal);
    }

    [Fact] // REF-45-AC2: presumed_repaired, then Marcus posts an exceeding addition on 20 Feb: E1 failed, E2 exists once with its own chain, outcome_failed written once under Marcus, ref_outcome_failed notified; the plan_trigger entry and ref84.plan clock are R5's layout v2 (spec 4.6 fallback: event and notice)
    public async Task REF45_AC2_GivenPresumed_WhenLaterExceedance_ThenFailedAndHandOff()
    {
        var c = await VerifiedAsync("45a2");
        var marcus = await MarcusAsync(fx, c.L);
        await PostExceedingAsync(c.L, Date(2, 20, 2), marcus.Client, lb: "20.0000");
        Assert.Equal(2L, await ExCountAsync(fx, c.L.Org, c.L.A));
        Assert.Equal("failed", await StateAsync(c.L.Dana, c.Record, Date(2, 21, 2)));
        var e2 = Guid.Parse((await ExRowsAsync(fx, c.L.Org, c.L.A))[1].Split('|')[0]);
        Assert.Single(await ChainAsync(fx, c.L.Org, e2), k => k.Code == Repair);
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, OutcomeFailed));
        var text = await AuditTextAsync(fx, c.L.Org, OutcomeFailed);
        Assert.Contains(marcus.Id.ToString(), text, StringComparison.Ordinal);
        Assert.Contains(Ds(Date(2, 20, 2)), text, StringComparison.Ordinal);
        await OneNoticePerRecipientAsync(fx, c.L.Org, OutcomeFailedNotice);
        // Run 14 R5 (H25, disclosed amendment; spec R5 3.4, F1334): with the exceedance layout version 2 the failed outcome also writes the
        // plan_trigger entry and starts ref84.plan once on the earlier record (start key plan:<exceedance id>, the person's trigger key)
        Assert.Single(await ChainAsync(fx, c.L.Org, c.Record), k => k.Code == "ref84.plan");
    }

    [Fact] // REF-45-AC3: a held follow-up on 24 Mar and an addition on 15 May that does not exceed: confirmed; a later exceeding addition is not the first after the anchor, so it stays confirmed
    public async Task REF45_AC3_GivenNonExceedingNext_WhenRead_ThenConfirmedStays()
    {
        var c = await ChainWorldAsync(fx, "45a3");
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2));
        Now = T(Date(3, 10), 10);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(3, 10));
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "held", Date(3, 10), leak);
        await Starter4Async(c.L.Org, T(Date(3, 10), 11));
        Now = T(Date(3, 18), 10);
        await TestOkAsync(c.L.Dana, c.Record, "followup_test", "held", Date(3, 18), leak);
        await SmallAddAsync(c.L, T(Date(5, 15)));
        Assert.Equal("confirmed", await StateAsync(c.L.Dana, c.Record, Date(5, 16)));
        await PostExceedingAsync(c.L, Date(6, 1), lb: "20.0000");
        Assert.Equal("confirmed", await StateAsync(c.L.Dana, c.Record, Date(6, 2)));
    }

    [Fact] // REF-45-AC4: an appliance on the 82 set (content anchor repair_date), latest leak repaired 5 Jan, follow-up passed 10 Jan: presumed_repaired from 5 Jan a year later (verified the day before)
    public async Task REF45_AC4_Given82Set_WhenRead_ThenAnchorRepairDate()
    {
        var l = await WorldR4Async(fx, "45a4", ruleSet: "rule_82_157", approve: [SetCode("82_157", Comfort, "annualizing"), SeasonalSet]);
        await PostExceedingAsync(l, Date(12, 1));
        var record = await OneExAsync(fx, l.Org, l.A);
        var leak = await LeakOkAsync(l.Dana, record, Date(12, 2));
        Now = T(Date(1, 5, 1), 10);
        await RepairedOkAsync(l.Dana, fx, l.Org, record, leak, Date(1, 5, 1));
        await TestOkAsync(l.Dana, record, "initial_test", "held", Date(1, 5, 1), leak);
        Now = T(Date(1, 10, 1), 10);
        await TestOkAsync(l.Dana, record, "followup_test", "held", Date(1, 10, 1), leak);
        Assert.Equal("verified", await StateAsync(l.Dana, record, Date(1, 4, 2)));
        Assert.Equal("presumed_repaired", await StateAsync(l.Dana, record, Date(1, 5, 2)));
    }

    [Fact] // REF-45-AC5: Marcus adds an outcome entry failed with a reason: saved, state failed, outcome_failed once; an API key and a rule trying the same are refused regulated_action_person_only; no entry or clock changes
    public async Task REF45_AC5_GivenPersonOutcome_WhenFailed_ThenOnlyPersons()
    {
        var c = await VerifiedAsync("45a5");
        var marcus = await MarcusAsync(fx, c.L);
        Now = T(Date(4, 3, 1), 10);
        var body = R12Rec.EntryBody("outcome", new() { ["outcome_kind"] = "failed", ["reason"] = "Leak at the same coil continued after repair; seen on the 2027-04-02 walk" }, T(Date(4, 3, 1), 9));
        body["status"] = "confirmed_by_person";
        // QA H18 (disclosed set-up fix; product finding raised): the key create validates expiresOn against the WALL-clock business date
        // (BusinessDate.TodayAsync uses DateTimeOffset.UtcNow, at most 365 days) while issued_at and the runtime expiry check read the fake IClock,
        // so no expiry is valid at a fake date more than a year past the wall date. The API-key refusal runs at a fake instant inside the key
        // window (1 Apr of the scenario year) and the clock is restored after; the refusal itself (403 person-only) does not depend on the date
        var at = Now;
        Now = T(Date(4, 1), 10);
        try
        {
            await KeyRefusedAsync(fx, c.L, R12Rec.EntriesPath(c.Record), body, "an API key records an outcome");
        }
        finally
        {
            Now = at;
        }

        var ex = await R12Rec.InvokeAsync(c.L.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "PackRecordEntryService", "AddAsync", body, [c.Record]);
        Assert.True(R12Rec.IsPersonOnly(ex) || Is403(ex, PersonOnly), "a rule is refused: " + R12Rec.Show(ex));
        Assert.Empty(await EntryRowsAsync(fx, c.L.Org, c.Record, "outcome"));
        await R12Rec.CreatedAsync(await R12Rec.EntryAsync(marcus.Client, c.Record, body), "Marcus records the failed outcome");
        Assert.Equal("failed", await StateAsync(c.L.Dana, c.Record, Date(4, 4, 1)));
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, OutcomeFailed));
    }

    [Fact] // REF-45-AC6: the exceeding posting of AC2 sent five times: E2 once and outcome_failed once
    public async Task REF45_AC6_GivenReplay_WhenFailedHandOff_ThenOnce()
    {
        var c = await VerifiedAsync("45a6");
        var op = Guid.NewGuid().ToString();
        var body = AddBody(c.L.A, c.L.Type, "20.0000", T(Date(2, 20, 2)));
        await R12Rec.CreatedAsync(await PostAtAsync(c.L.Dana, body, op), "first");
        for (var i = 0; i < 4; i++) Is(await PostAsync(c.L.Dana, body, op), HttpStatusCode.OK, "replay");
        Assert.Equal(2L, await ExCountAsync(fx, c.L.Org, c.L.A));
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, OutcomeFailed));
    }

    [Fact] // REF-45-AC7: Ravi (Depot South only) and Nadia (Bravo) reading the outcome or posting an outcome entry on Alpha's Harbor record: the same 404 body; NC1 Elena reads 200; NC2 Marcus posts an outcome entry 200
    public async Task REF45_AC7_GivenOtherSiteAndOrg_WhenOutcome_ThenSame404()
    {
        var c = await ChainWorldAsync(fx, "45a7", alsoPlant2: true);
        var ravi = await RaviAsync(fx, c.L);
        var bravo = await BravoWorldAsync(fx, "45a7");
        var body = R12Rec.EntryBody("outcome", new() { ["outcome_kind"] = "presumed_by_inspection", ["reason"] = "Walk-down found no leak at the coil" }, T(Date(3, 20), 9));
        body["status"] = "confirmed_by_person";
        foreach (var (who, client) in new[] { ("Ravi", ravi.Client), ("Nadia", bravo.Dana) })
        {
            await SameNotFoundAsync(() => client.GetAsync(ExPath(Guid.CreateVersion7())), () => client.GetAsync(ExPath(c.Record)), $"{who} reads the outcome");
            await SameNotFoundAsync(() => R12Rec.EntryAsync(client, Guid.CreateVersion7(), body), () => R12Rec.EntryAsync(client, c.Record, body), $"{who} posts an outcome");
        }

        var elena = await ElenaAsync(fx, c.L);
        Assert.NotNull((await DetailAsync(elena.Client, c.Record))["outcome"]); // NC1
        Now = T(Date(3, 20), 10);
        var marcus = await MarcusAsync(fx, c.L);
        await R12Rec.CreatedAsync(await R12Rec.EntryAsync(marcus.Client, c.Record, body), "NC2: Marcus posts an outcome entry");
    }
}
