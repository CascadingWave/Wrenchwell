using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-35 (red first): the periodic inspection as a regulated PM per vehicle (class target, hard maximum 12 calendar months, PD23),
/// completed ONLY by the inspector's signed periodic_inspection_report whose every component passes (contract 6, FL15, FL36): performed date =
/// inspection_date site-local, scheduling.pmcycle.completed_by_record (contract 2) keyed by (instance, record); the core tracker seal on that
/// PM is refused 409 pm_completion_by_record. Board drags use the existing schedule command and its hard-maximum guard (block or warn).
/// FLT-35-AC2's per-vehicle warn setting: the pack ships one class PM (block), so the warn case is set up by changing hard_max_action of the
/// PM after the block case (set-up SQL, never asserted). The leap day of AC3 is the first leap year from Y on (date independent).
/// </summary>
public sealed class FleetR3Flt35Tests(TestDatabase fx)
{
    private sealed record Pw(Pi P, Guid Pm, Guid Instance);

    private async Task<Pw> PeriodicWorldAsync(string key)
    {
        var p = await InspectionWorldAsync(fx, key);
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        return new Pw(p, pm, (await InstanceOkAsync(fx, p.Org, pm, p.Trk101)).Id);
    }

    [Fact] // FLT-35-AC1: last passing inspection dated 10 January (hard maximum 10 January Y+1): the PMS-22 job on 30 December reads due soon (not yet on 10 December, before the 30-day lead) and the tracker instance shows hard maximum 10 January Y+1
    public async Task FLT35_AC1_GivenSignedReport_WhenReminderJobRuns_ThenDueSoonWithTwelveMonthMaximum()
    {
        var w = await PeriodicWorldAsync("35a1");
        await SignedReportAsync(fx, w.P, Date(1, 10), FourPass);
        var inst = await InstanceOkAsync(fx, w.P.Org, w.Pm, w.P.Trk101);
        Assert.Equal(R5.Iso(Date(1, 10)), inst.LastCompletion);
        Assert.Equal(R5.Iso(Date(1, 10, 1)), inst.HardMax);

        await SweepAsync(w.P.Org, At(12, 10, 5));
        await RemindAsync(w.P.Org, At(12, 10, 9));
        Assert.NotEqual("due_soon", (await InstanceOkAsync(fx, w.P.Org, w.Pm, w.P.Trk101)).State);
        await SweepAsync(w.P.Org, At(12, 30, 5));
        await RemindAsync(w.P.Org, At(12, 30, 9));
        Assert.Contains((await InstanceOkAsync(fx, w.P.Org, w.Pm, w.P.Trk101)).State, new[] { "due_soon", "generated" });
        var tracker = await TrackerAsync(fx, w.P.Org, w.Instance);
        Assert.True(tracker is not null, "the tracker instance mirrors the PM");
        Assert.Equal(R5.Iso(Date(1, 10, 1)), await fx.AsAppAsync(w.P.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(hard_max_local_date::text, '') FROM app.inspection_instance WHERE id = @i", ("i", tracker!.Value))));
    }

    [Fact] // FLT-35-AC2: TRK-101's drag to 12 January Y+1 (past its maximum) is refused (block); with the PM set to warn TRK-102's drag is allowed with the warning; a shutdown week moves neither maximum
    public async Task FLT35_AC2_GivenBlockAndWarn_WhenDraggedPastMaximum_ThenRefusedOrWarned()
    {
        var w = await PeriodicWorldAsync("35a2");
        var trk102 = await VehicleAsync(fx, w.P.W, "TRK-102");
        await SweepAsync(w.P.Org, At(1, 18, 5));
        for (var d = Date(12, 27); d <= Date(12, 31); d = d.AddDays(1)) await R5Ins.ClosedDayAsync(w.P.Dana, w.P.North, d);
        await SignedReportAsync(fx, w.P, Date(1, 10), FourPass);
        await SignedReportAsync(fx, w.P, Date(1, 10), FourPass, asset: trk102, title: "PIR-0102");
        var i101 = await InstanceOkAsync(fx, w.P.Org, w.Pm, w.P.Trk101);
        var i102 = await InstanceOkAsync(fx, w.P.Org, w.Pm, trk102);
        var wo101 = await GeneratedOrderAsync(fx, w.P, i101.Id, At(12, 30, 5));
        var wo102 = await CycleOrderAsync(fx, w.P.Org, i102.Id) ?? throw new Xunit.Sdk.XunitException("the sweep generated TRK-102's order");
        await R6a.ApprovedAsync(w.P.Dana, wo102);
        Assert.Equal(R5.Iso(Date(1, 10, 1)), (await InstanceOkAsync(fx, w.P.Org, w.Pm, w.P.Trk101)).HardMax);
        Assert.Equal(R5.Iso(Date(1, 10, 1)), (await InstanceOkAsync(fx, w.P.Org, w.Pm, trk102)).HardMax);

        var planner = await PlannerAsync(fx, w.P.W);
        // Developer fix after green run 3: the board's hard-maximum refusal is the existing 422 schedule_hard_max_blocked (Run 4 R6a, unchanged)
        await RefusedAsync(await DragAsync(planner.Client, wo101, Date(1, 12, 1), w.P.Dana), 422, HardMaxBlocked, "drag TRK-101 past the maximum (block)");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pm_schedule SET hard_max_action = 'warn', row_version = row_version + 1 WHERE id = @p", ("p", w.Pm));
        var warned = await DragAsync(planner.Client, wo102, Date(1, 12, 1), w.P.Dana);
        var text = await warned.Content.ReadAsStringAsync();
        Assert.DoesNotContain(HardMaxBlocked, text, StringComparison.Ordinal);
        Assert.True(Ok(warned) || text.Contains("schedule_confirm_required", StringComparison.Ordinal), $"the warn PM's drag is allowed with the existing warning: {(int)warned.StatusCode} {text}");
    }

    private static int LeapOffset()
    {
        for (var k = 0; k < 4; k++)
            if (DateTime.IsLeapYear(R5.Y + k)) return k;
        throw new InvalidOperationException("a leap year within four years");
    }

    [Fact] // FLT-35-AC3: a report dated 29 February (first leap year from Y) gives maximum 28 February of the next year; a report dated 1 March signed at 23:30 Chicago (05:30 UTC on 2 March) gives 1 March of the next year (site-local)
    public async Task FLT35_AC3_GivenLeapDayAndLateEvening_WhenCompleted_ThenPd23AndSiteLocal()
    {
        var w = await PeriodicWorldAsync("35a3");
        var trk102 = await VehicleAsync(fx, w.P.W, "TRK-102");
        await SweepAsync(w.P.Org, At(1, 18, 5));
        await MoveAsync(fx, w.P.W, At(3, 1, 23, 30));
        var evening = await ReportAsync(w.P.Luis.Client, w.P.North, trk102, ReportFields(w.P.Luis.Id, Date(3, 1), trk102), "PIR-0301");
        await ComponentsAsync(w.P.Luis.Client, evening, FourPass);
        await SignOkAsync(fx, w.P.Luis, evening);
        Assert.Equal(R5.Iso(Date(3, 1, 1)), (await InstanceOkAsync(fx, w.P.Org, w.Pm, trk102)).HardMax);

        var k = LeapOffset();
        await SignedReportAsync(fx, w.P, Date(2, 29, k), FourPass, title: "PIR-LEAP");
        Assert.Equal(R5.Iso(Date(2, 28, k + 1)), (await InstanceOkAsync(fx, w.P.Org, w.Pm, w.P.Trk101)).HardMax);
    }

    [Fact] // FLT-35-AC4: the inspector's signature completes the PM (one completed_by_record row); another user's seal of the tracker instance is refused 409 pm_completion_by_record; a report with a failed component signs and locks but does not complete the PM
    public async Task FLT35_AC4_GivenSignatureAndSeal_WhenBothTried_ThenSignatureCompletesSealRefused()
    {
        var w = await PeriodicWorldAsync("35a4");
        var trk102 = await VehicleAsync(fx, w.P.W, "TRK-102");
        await SweepAsync(w.P.Org, At(1, 18, 5));
        var rec = await SignedReportAsync(fx, w.P, Date(1, 20), FourPass);
        Assert.Equal(1L, await CompletedCyclesAsync(fx, w.P.Org, w.Pm, w.P.Trk101));
        Assert.Equal(1L, await AuditAboutAsync(fx, w.P.Org, CompletedByRecord, rec));

        var quinn = await ApproverAsync(fx, w.P.W);
        var tracker = await TrackerAsync(fx, w.P.Org, w.Instance) ?? throw new Xunit.Sdk.XunitException("the tracker instance of the PM exists");
        await RefusedAsync(await R5Ins.SealAsync(quinn.Client, tracker, reader: w.P.Dana), 409, PmCompletionByRecord, "another user seals the tracker instance");
        Assert.Equal(1L, await CompletedCyclesAsync(fx, w.P.Org, w.Pm, w.P.Trk101));

        var failed = await SignedReportAsync(fx, w.P, Date(1, 21), TiresFail, asset: trk102, title: "PIR-0102");
        Assert.Equal("true", (await RecordStateAsync(fx, w.P.Org, failed)).Split('|')[1]);
        Assert.Equal(0L, await CompletedCyclesAsync(fx, w.P.Org, w.Pm, trk102));
        Assert.Equal(0L, await AuditAboutAsync(fx, w.P.Org, CompletedByRecord, failed));
    }

    [Fact] // FLT-35-AC5: a retried pack_record.signed job processes the event twice and the cycle completes once with no second audit row; a stale row version on a PM edit answers the existing concurrency refusal
    public async Task FLT35_AC5_GivenReplayAndStaleEdit_WhenProcessed_ThenOnceAndConcurrencyRefusal()
    {
        var w = await PeriodicWorldAsync("35a5");
        var rec = await SignedReportAsync(fx, w.P, Date(1, 20), FourPass);
        await StarterAsync(w.P.Org, At(1, 20, 15), times: 2);
        await StarterAsync(w.P.Org, At(1, 20, 16));
        Assert.Equal(1L, await CompletedCyclesAsync(fx, w.P.Org, w.Pm, w.P.Trk101));
        Assert.Equal(1L, await AuditAboutAsync(fx, w.P.Org, CompletedByRecord, rec));

        var view = await R2Pm.ViewAsync(w.P.Dana, w.Pm);
        var stale = await R2Pm.PutAsync(w.P.Dana, w.Pm, R2Pm.InputOf(view), R2Pm.Rv(view) - 1, "Two planners edited the PM at once");
        Assert.True((int)stale.StatusCode is 409 or 412, $"a stale row version answers the existing concurrency refusal: {(int)stale.StatusCode} {await stale.Content.ReadAsStringAsync()}");
    }

    [Fact] // FLT-35-AC6: Bravo and an Alpha user outside Depot North reading TRK-101's PM state and moving its order get the unknown-id 404 bodies
    public async Task FLT35_AC6_GivenOtherOrgOrOutOfSite_WhenReadAndMoved_Then404()
    {
        var w = await PeriodicWorldAsync("35a6");
        await SignedReportAsync(fx, w.P, Date(1, 10), FourPass);
        var wo = await GeneratedOrderAsync(fx, w.P, w.Instance, At(12, 30, 5));
        var bravo = await F2.BravoFleetAsync(fx, w.P.W, "35a6");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (w.P.X.OutOfSite, "out of site") })
        {
            await SameNotFoundAsync(() => c.GetAsync(AssetPmPath(Guid.CreateVersion7())), () => c.GetAsync(AssetPmPath(w.P.Trk101)), who + " PM state");
            await SameNotFoundAsync(() => R6a.ScheduleAsync(c, Guid.CreateVersion7(), R6a.Body(At(1, 5, 9, yearOffset: 1), 1)),
                () => R6a.ScheduleAsync(c, wo, R6a.Body(At(1, 5, 9, yearOffset: 1), 1)), who + " board move");
        }
    }

    [Fact] // FLT-35-AC6 negative controls: NC1 an Alpha planner reads the PM state; NC2 the planner moves the order within the maximum (200)
    public async Task FLT35_AC6_NC_GivenAlphaPlanner_WhenReadAndMovedWithinMaximum_ThenServed()
    {
        var w = await PeriodicWorldAsync("35a6n");
        await SignedReportAsync(fx, w.P, Date(1, 10), FourPass);
        var wo = await GeneratedOrderAsync(fx, w.P, w.Instance, At(12, 30, 5));
        var planner = await PlannerAsync(fx, w.P.W);
        await R9Calc.OkAsync(await planner.Client.GetAsync(AssetPmPath(w.P.Trk101)), "NC1");
        var moved = await DragAsync(planner.Client, wo, Date(1, 6, 1), w.P.Dana);
        Assert.True(moved.StatusCode == HttpStatusCode.OK, $"NC2: {(int)moved.StatusCode} {await moved.Content.ReadAsStringAsync()}");
    }
}
