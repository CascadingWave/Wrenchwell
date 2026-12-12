using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-20 (red first): the bus emergency exit and window test, a regulated PM targeted by the protected flag fleet_bus (contract 1,
/// F1214: the entries' "bus" is fleet_bus) through the new pm_target type pack_flag, hard maximum 90 days with hard_max_action block, and the
/// pack record bus_exit_test whose three item groups are required at signing (422 required_fields_missing, contract 3). The PM completes on
/// the tester's signed test (completion_sources, performed date = occurred_at site-local) with scheduling.pmcycle.completed_by_record
/// (contract 2), keyed by (instance, record) so a replay completes once. FLT-20-AC4's CSV import half: the asset import has no flag column
/// (F1240 precedent), so the non-person attempt is an API key (the same person-only guard, one refusal row); recorded for a Gate 4 ruling.
/// </summary>
public sealed class FleetR3Flt20Tests(TestDatabase fx)
{
    private sealed record Bw(Pi P, Guid Bus, Guid Pm, Guid Instance);

    /// <summary>BUS-12 flagged on 16 January, the sweep on 17 January creates its instance of the bus PM.</summary>
    private async Task<Bw> BusWorldAsync(string key)
    {
        var p = await InspectionWorldAsync(fx, key);
        var bus = await BusAsync(fx, p.W, "BUS-12");
        var pm = await BusPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var inst = await InstanceOkAsync(fx, p.Org, pm, bus);
        return new Bw(p, bus, pm, inst.Id);
    }

    [Fact] // FLT-20-AC1: last signed test on 5 January, hard maximum 5 April (90 days); the PMS-22 job on 31 March (85 days later) reads due soon, not yet on 21 March (before the 14-day lead)
    public async Task FLT20_AC1_GivenTest85DaysAgo_WhenReminderJobRuns_ThenDueSoonWithNinetyDayMaximum()
    {
        var b = await BusWorldAsync("20a1");
        await SignedBusTestAsync(fx, b.P, b.Bus, At(1, 5, 10));
        var after = await InstanceOkAsync(fx, b.P.Org, b.Pm, b.Bus);
        Assert.Equal(R5.Iso(Date(1, 5)), after.LastCompletion);
        Assert.Equal(R5.Iso(Date(4, 5)), after.HardMax);

        await SweepAsync(b.P.Org, At(3, 21, 5));
        await RemindAsync(b.P.Org, At(3, 21, 9));
        Assert.NotEqual("due_soon", (await InstanceOkAsync(fx, b.P.Org, b.Pm, b.Bus)).State);
        await SweepAsync(b.P.Org, At(3, 31, 5));
        await RemindAsync(b.P.Org, At(3, 31, 9));
        var due = await InstanceOkAsync(fx, b.P.Org, b.Pm, b.Bus);
        Assert.Contains(due.State, new[] { "due_soon", "generated" });
        Assert.Equal(R5.Iso(Date(4, 5)), due.HardMax);
    }

    [Fact] // FLT-20-AC2: a test with result_door_marking_lights empty is refused at signing (422 required_fields_missing naming it), the record stays open and the PM instance is unchanged
    public async Task FLT20_AC2_GivenMissingItemGroup_WhenSigned_Then422AndNothingChanges()
    {
        var b = await BusWorldAsync("20a2");
        var before = await InstanceOkAsync(fx, b.P.Org, b.Pm, b.Bus);
        await MoveAsync(fx, b.P.W, At(1, 20, 11));
        var rec = await ReportAsync(b.P.Luis.Client, b.P.North, b.Bus, BusFields(b.P.Luis.Id, At(1, 20, 10), lights: null), "BET-0002", BusTest);
        await RefusedAsync(await SignAsync(fx, b.P.Luis, rec), 422, RequiredMissing, "sign with an item group empty", "result_door_marking_lights");
        Assert.Equal("false", (await RecordStateAsync(fx, b.P.Org, rec)).Split('|')[1]);
        Assert.Equal(0L, await SignaturesAsync(fx, b.P.Org, rec));
        Assert.Equal(before, await InstanceOkAsync(fx, b.P.Org, b.Pm, b.Bus));
    }

    [Fact] // FLT-20-AC3: a test signed with occurred_at 2 April: the hard maximum is 1 July (90 days, not three months), a shutdown week 28 June to 2 July does not move it, and a board drag to 2 July is refused (block)
    public async Task FLT20_AC3_GivenSignedTestAndShutdownWeek_WhenDraggedPastMaximum_ThenDaysCountedAndRefused()
    {
        var b = await BusWorldAsync("20a3");
        for (var d = Date(6, 28); d <= Date(7, 2); d = d.AddDays(1)) await R5Ins.ClosedDayAsync(b.P.Dana, b.P.North, d);
        await SignedBusTestAsync(fx, b.P, b.Bus, At(4, 2, 10));
        var inst = await InstanceOkAsync(fx, b.P.Org, b.Pm, b.Bus);
        Assert.Equal(R5.Iso(Date(7, 1)), inst.HardMax);
        Assert.NotEqual(R5.Iso(Date(7, 2)), inst.HardMax);

        var wo = await GeneratedOrderAsync(fx, b.P, inst.Id, At(6, 20, 5));
        Assert.Equal(R5.Iso(Date(7, 1)), (await InstanceOkAsync(fx, b.P.Org, b.Pm, b.Bus)).HardMax); // the sweep with the shutdown week did not move it
        var planner = await PlannerAsync(fx, b.P.W);
        // Developer fix after green run 3: the board's hard-maximum refusal is the existing 422 schedule_hard_max_blocked (Run 4 R6a, unchanged)
        await RefusedAsync(await DragAsync(planner.Client, wo, Date(7, 2), b.P.Dana), 422, HardMaxBlocked, "drag the bus test to 2 July");
    }

    [Fact] // FLT-20-AC4: a non-person setting the protected flag is refused (actor kind named, one refusal row); after a person sets fleet_bus on 10 May the generation pass creates the instance with hard maximum 8 August and one flag_target_applied row; a vehicle without the flag gets none
    public async Task FLT20_AC4_GivenFlagSetLater_WhenGenerationRuns_ThenInstanceFromActivationAndAudited()
    {
        var p = await InspectionWorldAsync(fx, "20a4");
        var sch7 = await VehicleAsync(fx, p.W, "SCH-7");
        var pm = await BusPmAsync(fx, p.Org);
        var key = await KeyClientAsync(fx, p.W, "assets.view", "assets.edit", "fleet.edit");
        var seq = await R12Rec.SeqAsync(fx, p.Org);
        await R9Calc.RefusedAsync(await KeySendAsync(key, HttpMethod.Post, $"{F13.Assets}/{sch7}/flags", new { code = BusFlag, note = "from the integration", reason = "Set by the fleet integration" }),
            403, null, null, "a non-person sets fleet_bus");
        Assert.True(await fx.CountAsync(p.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action IN ('assets.protectedfield.refused', 'records.regulatedaction.refused', 'assets.packflag.refused') AND actor_kind = ANY(@k)",
            ("s", seq), ("k", KeyKinds)) == 1, "one refusal row with the key's actor kind");
        await SweepAsync(p.Org, At(5, 9, 5));
        Assert.Null(await InstanceAsync(fx, p.Org, pm, sch7));

        await MoveAsync(fx, p.W, At(5, 10, 9));
        await R9Calc.OkAsync(await FlagAsync(p.Dana, sch7, BusFlag, "School shuttle from the May timetable"), "Dana sets fleet_bus on SCH-7");
        await SweepAsync(p.Org, At(5, 10, 20));
        var inst = await InstanceOkAsync(fx, p.Org, pm, sch7);
        Assert.Equal(R5.Iso(Date(8, 8)), inst.HardMax);
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, FlagTargetApplied, sch7));
        Assert.Null(await InstanceAsync(fx, p.Org, pm, p.Trk101));
        await SweepAsync(p.Org, At(5, 11, 5));
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, FlagTargetApplied, sch7)); // a later pass applies nothing twice
    }

    [Fact] // FLT-20-AC5: Bravo and an Alpha user outside Depot North opening BUS-12's test record and its PM state get the unknown-id 404 bodies
    public async Task FLT20_AC5_GivenOtherOrgOrOutOfSite_WhenRecordAndPmRead_Then404()
    {
        var b = await BusWorldAsync("20a5");
        var rec = await SignedBusTestAsync(fx, b.P, b.Bus, At(1, 20, 10));
        var bravo = await F2.BravoFleetAsync(fx, b.P.W, "20a5");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (b.P.X.OutOfSite, "out of site") })
        {
            await SameNotFoundAsync(() => c.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{R2Pack.PackRecords}/{rec}"), who + " record");
            await SameNotFoundAsync(() => c.GetAsync(AssetPmPath(Guid.CreateVersion7())), () => c.GetAsync(AssetPmPath(b.Bus)), who + " PM state");
        }
    }

    [Fact] // FLT-20-AC5 negative controls: NC1 the in-scope tester reads the record; NC2 the Alpha tester signs a test (200)
    public async Task FLT20_AC5_NC_GivenAlphaTester_WhenReadAndSign_ThenServed()
    {
        var b = await BusWorldAsync("20a5n");
        var rec = await SignedBusTestAsync(fx, b.P, b.Bus, At(1, 20, 10)); // NC2 inside
        await R2Pack.GetAsync(b.P.Luis.Client, rec); // NC1
        await R9Calc.OkAsync(await b.P.Dana.GetAsync(AssetPmPath(b.Bus)), "NC1: PM state");
    }

    [Fact] // FLT-20-AC6: a replayed completion (the event job run twice) completes the cycle once with one completed_by_record row from the signing; a forced audit failure rolls back the signature and the completion together
    public async Task FLT20_AC6_GivenReplayAndAuditFailure_WhenCompleted_ThenOnceAndAtomic()
    {
        var b = await BusWorldAsync("20a6");
        await MoveAsync(fx, b.P.W, At(1, 20, 11));
        var failing = await ReportAsync(b.P.Luis.Client, b.P.North, b.Bus, BusFields(b.P.Luis.Id, At(1, 20, 10)), "BET-0003", BusTest);
        var res = await WithAuditRefusedAsync(fx, b.P.Org, CompletedByRecord, () => SignAsync(fx, b.P.Luis, failing));
        Assert.False(Ok(res), "the signature fails with the audit writer");
        Assert.Equal(0L, await SignaturesAsync(fx, b.P.Org, failing));
        Assert.Equal(0L, await CompletedCyclesAsync(fx, b.P.Org, b.Pm, b.Bus));

        await SignOkAsync(fx, b.P.Luis, failing);
        await StarterAsync(b.P.Org, At(1, 20, 12), times: 2);
        await StarterAsync(b.P.Org, At(1, 20, 13));
        Assert.Equal(1L, await CompletedCyclesAsync(fx, b.P.Org, b.Pm, b.Bus));
        Assert.Equal(1L, await AuditAboutAsync(fx, b.P.Org, CompletedByRecord, failing));
    }
}
