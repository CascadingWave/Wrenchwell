using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R3, REF-33 (red first, PARTIAL; RR12 entry events, H6): the ref84.followup clock starts on an entry event of the exceedance record
/// (records.packentry.added, filter {kind: initial_test, status: held}, policy each_event) from the EARLIER of the test date and the
/// normal-operation date; a failed test starts nothing and never moves the repair clock; a second pass while a follow-up is open starts nothing
/// (the unique open task counts as done); a non-person entry event starts nothing; replay and two workers give one clock. R4 owns the entry
/// kinds and the "failed, back to repair" close (H6, H7): until then the entry events are T9 set-up rows on the stand-in record.
/// </summary>
public sealed class RefrigerantR3Ref33Tests(TestDatabase fx)
{
    /// <summary>An exceedance on 1 Mar with its repair clock started (due 31 Mar).</summary>
    private async Task<(LW L, Guid Record)> RepairAsync(string key)
    {
        var (l, record) = await ExWorldAsync(fx, key);
        await ExceedAsync(l, T(Date(3, 1)));
        await StartJobAsync(l.Org, T(Date(3, 2), 9));
        Assert.Equal(Ds(Date(3, 31)), (await OneClockAsync(fx, l.Org, Repair)).Due);
        return (l, record);
    }

    private Task Entry(LW l, Guid record, string kind, string status, DateOnly on, DateOnly? normal = null, string actorKind = "user") =>
        EntryEventAsync(fx, l.Org, l.W.Plant1, l.W.DanaId, record, kind, status, on, normal, actorKind);

    [Fact] // REF-33-AC1: a failed initial test on 13 Mar starts nothing; a held initial test on 21 Mar starts ref84.followup 21 Mar due 31 Mar; the repair clock still ends 31 Mar
    public async Task REF33_AC1_GivenFailedThenHeldTest_WhenStarterRuns_ThenFollowupFromHeldOnly()
    {
        var (l, record) = await RepairAsync("33a1");
        await Entry(l, record, "initial_test", "failed", Date(3, 13));
        await StartJobAsync(l.Org, T(Date(3, 13), 12));
        Assert.DoesNotContain(await ClocksAsync(fx, l.Org), k => k.Code == Followup);
        await Entry(l, record, "initial_test", "held", Date(3, 21));
        await StartJobAsync(l.Org, T(Date(3, 21), 12));
        var f = await OneClockAsync(fx, l.Org, Followup);
        Assert.Equal([Ds(Date(3, 21)), Ds(Date(3, 31)), record.ToString()], [f.Start, f.Due, f.Subject]);
        Assert.Equal(Ds(Date(3, 31)), (await OneClockAsync(fx, l.Org, Repair)).Due);
        Assert.Equal(1L, await ReviewTasksAsync(fx, l.Org, Followup));
    }

    [Theory] // REF-33-AC2: a held test dated 21 Mar with normal_operation_date 18 Mar starts 18 Mar (due 28 Mar); with 24 Mar it starts 21 Mar (due 31 Mar)
    [InlineData(18, 18, 28)]
    [InlineData(24, 21, 31)]
    public async Task REF33_AC2_GivenNormalOperationDate_WhenStarterRuns_ThenEarlierDateStarts(int normal, int start, int due)
    {
        var (l, record) = await RepairAsync("33a2" + normal);
        await Entry(l, record, "initial_test", "held", Date(3, 21), Date(3, normal));
        await StartJobAsync(l.Org, T(Date(3, 21), 12));
        var f = await OneClockAsync(fx, l.Org, Followup);
        Assert.Equal([Ds(Date(3, start)), Ds(Date(3, due))], [f.Start, f.Due]);
    }

    [Fact] // REF-33-AC3 (R3 half): a failed follow-up test on 27 Mar starts nothing and moves nothing; the repair clock stays due 31 Mar and breaches on 1 Apr, open and visible (the "failed, back to repair" close is R4, H6)
    public async Task REF33_AC3_GivenFailedFollowupTest_WhenStarterAndBreachRun_ThenRepairBreachesOpen()
    {
        var (l, record) = await RepairAsync("33a3");
        await Entry(l, record, "initial_test", "held", Date(3, 21));
        await StartJobAsync(l.Org, T(Date(3, 21), 12));
        await Entry(l, record, "followup_test", "failed", Date(3, 27));
        await StartJobAsync(l.Org, T(Date(3, 27), 12));
        Assert.Single(await ClocksAsync(fx, l.Org), k => k.Code == Followup);
        Assert.Equal(Ds(Date(3, 31)), (await OneClockAsync(fx, l.Org, Repair)).Due);
        await BreachJobAsync(l.Org, T(Date(4, 1), 6));
        Assert.Equal("breached", (await OneClockAsync(fx, l.Org, Repair)).Status);
    }

    [Fact] // REF-33-AC4: a second held test while the follow-up is open starts nothing and writes no error (the job goes on)
    public async Task REF33_AC4_GivenOpenFollowup_WhenSecondPass_ThenNothingStarts()
    {
        var (l, record) = await RepairAsync("33a4");
        await Entry(l, record, "initial_test", "held", Date(3, 21));
        await StartJobAsync(l.Org, T(Date(3, 21), 12));
        await Entry(l, record, "initial_test", "held", Date(3, 23));
        await StartJobAsync(l.Org, T(Date(3, 23), 12));
        Assert.Single(await ClocksAsync(fx, l.Org), k => k.Code == Followup);
        Assert.Equal(1L, await ReviewTasksAsync(fx, l.Org, Followup));
        await Entry(l, record, "initial_test", "failed", Date(3, 24)); // the cursor moved past the second pass (not stuck on it)
        await StartJobAsync(l.Org, T(Date(3, 24), 12));
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.clock_event_cursor WHERE last_audit_id IS NULL"));
    }

    [Fact] // REF-33-AC5 (R3 half): an entry event written by a rule, an import or an AI actor starts no clock (rules, imports and AI never start a regulated clock); a person's entry does (NC1)
    public async Task REF33_AC5_GivenNonPersonEntryEvents_WhenStarterRuns_ThenNoClock()
    {
        var (l, record) = await RepairAsync("33a5");
        foreach (var kind in new[] { "rule", "ai", "system_job" }) await Entry(l, record, "initial_test", "held", Date(3, 20), actorKind: kind);
        await StartJobAsync(l.Org, T(Date(3, 20), 12));
        Assert.DoesNotContain(await ClocksAsync(fx, l.Org), k => k.Code == Followup);
        await Entry(l, record, "initial_test", "held", Date(3, 21));
        await StartJobAsync(l.Org, T(Date(3, 21), 12));
        Assert.Single(await ClocksAsync(fx, l.Org), k => k.Code == Followup);
    }

    [Fact] // REF-33-AC6: Bravo adding an entry to Alpha's record id and reading its clocks gets the unknown-id 404 body; no Bravo clock starts
    public async Task REF33_AC6_GivenBravo_WhenAddingEntryOrReadingClocks_ThenSame404()
    {
        var (l, record) = await RepairAsync("33a6");
        var bravo = await BravoWorldAsync(fx, "33a6");
        object Body() => new Dictionary<string, object?> { ["entryKind"] = "initial_test", ["fields"] = new Dictionary<string, object?> { ["status"] = "held" }, ["occurredAt"] = T(Date(3, 21)) };
        await SameNotFoundAsync(() => R9Calc.OpPostAsync(bravo.Dana, $"{R14.V1}/pack-records/{Guid.CreateVersion7()}/entries", Body()),
            () => R9Calc.OpPostAsync(bravo.Dana, $"{R14.V1}/pack-records/{record}/entries", Body()), "Bravo adds an entry to Alpha's record");
        await SameNotFoundAsync(() => bravo.Dana.GetAsync(ClocksPath(Guid.CreateVersion7())), () => bravo.Dana.GetAsync(ClocksPath(l.A)), "Bravo reads the clocks");
        Assert.Empty(await ClocksAsync(fx, bravo.Org));
    }

    [Fact] // REF-33-AC7: the same held entry event processed five times (cursor reset) and by two workers at once: one follow-up clock, its start reference names the entry's audit row
    public async Task REF33_AC7_GivenReplayedEntryEvent_WhenStarterRuns_ThenOneFollowup()
    {
        var (l, record) = await RepairAsync("33a7");
        await Entry(l, record, "initial_test", "held", Date(3, 21));
        await StartJobAsync(l.Org, T(Date(3, 21), 12), times: 2);
        for (var i = 0; i < 4; i++)
        {
            await ResetCursorAsync(fx, l.Org);
            await StartJobAsync(l.Org, T(Date(3, 21), 13));
        }

        var f = await OneClockAsync(fx, l.Org, Followup);
        Assert.StartsWith("event:", f.StartRef, StringComparison.Ordinal);
        Assert.Equal(1L, await ClockAuditAsync(fx, l.Org, Started, f.Id));
    }
}
