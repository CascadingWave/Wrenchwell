using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1b (QA, red first): the ClockEventStarterJob (K505: an internal system-job start path) and subject clocks: PEN-07 (AC1 to AC3, AC5,
/// AC7 to AC9; AC4 is ChecklistCalculatedStepTests, AC6 is ClockTemplateR9Tests), the clock half of PEN-09 (AC2, AC3, AC4, AC5) and PEN-01-AC17.
/// Calculation runs are stored through POST /calculations/runs on the mutable-clock host at 2027-04-10 (the R9Calc C1 instant) with the R9Calc
/// helpers; the recompute job is R9Calc.RecomputeAsync. Work-order events (work_order_completed) are written as properly chained audit rows
/// through IAuditWriter in the organization's scope (action workorders.workorder.completed, entity work_order, payload occurred_at), the
/// AuditTrailR2Tests pattern, so the order need not be driven through its whole lifecycle. Synthetic data.
/// QA readings (stated): a subject clock is listed by GET /clocks/instances?sourceRunId= and read by GET /clocks/instances/{id}; its view
/// carries subjectKind, subjectId, sourceRunId, startEventRef, startLocalDate, dueLocalDate, siteId; a refused event writes clocks.event.refused
/// with the depth (chain_depth) and the run id in its payload; the PM sweep and the starter read the business time from the payload occurred_at.
/// </summary>
public sealed class ClockEventStarterTests(TestDatabase fx)
{
    private const string WoCompleted = "workorders.workorder.completed";
    private const string Emitted = "calculations.event.emitted";
    private const string Refused = "clocks.event.refused";

    private static DateTimeOffset At => Utc(2027, 4, 10);

    /// <summary>A properly chained audit row written as administrator A (P1 of ClockPauseTests: the event a consumer reads).</summary>
    public static async Task<AuditRef> EventAsync(Guid org, Guid actor, string action, string entityType, Guid entity, object payload, Guid? site = null) =>
        await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, sp =>
        {
            var a = sp.GetRequiredService<ActorContext>();
            a.ActorId = actor;
            a.ActorKind = ActorKind.User;
            a.ActorName = "Ada Admin";
            a.Source = "api";
            return sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(action, entityType, entity, null, payload, null, site));
        });

    private static Task<AuditRef> CompletedAsync(R9Calc.Ctx x, Guid wo, DateTimeOffset occurred) =>
        EventAsync(x.Org, x.AdminAId, WoCompleted, "work_order", wo, new { occurred_at = occurred, status = "completed" }, x.South);

    private static async Task<Guid> LimitTemplateAsync(R9Calc.Ctx x, int days = 30, string policy = "earliest_wins") =>
        R1b.Id(await TemplateAsync(x.AdminA, Version(days, effectiveFrom: null), startEventCode: "calc.limit_exceeded", repeatEventPolicy: policy));

    private static Task<JsonObject[]> ClocksOfRunAsync(ApiClient c, Guid run) => InstancesAsync(c, $"?sourceRunId={run}");

    private Task<long> ClocksOfTemplateAsync(Guid org, Guid template) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_clock WHERE clock_template_id = @t", ("t", template));

    /// <summary>The leak context at 2027-01-01 (so a template made now is effective for 2027 events), the clock then moved to 2027-04-10.</summary>
    private static async Task<(R9Calc.Ctx X, Guid Template)> LeakAsync(TestDatabase fx, string key, int days = 30)
    {
        var x = await CtxAsync(fx, key, Utc(2027, 1, 1));
        var t = await LimitTemplateAsync(x, days);
        Now = At;
        await R9Calc.LeakSetAsync(x);
        return (x, t);
    }

    private static Task<JsonObject> LeakRunAsync(R9Calc.Ctx x, string added = "6.000", DateTimeOffset? occurred = null) =>
        R9Calc.RunOkAsync(x.AdminA, R9Calc.RunBody(R9Calc.Ratio, R9Calc.LeakInputs(added: added), occurred ?? Utc(2027, 3, 15), x.South, R9Calc.LeakCode), $"leak run {added}");

    // ============================================================================ PEN-07-AC1 / AC2: a result above the limit starts the linked clock

    [Fact] // PEN-07-AC1 (source acceptance): ratio_annualized "25.00" above the limit "20.00": calculations.event.emitted in the run transaction; the starter starts one calc_run subject clock: source_run_id the run, start_event_ref calc:<run>:limit_exceeded, start 2027-03-15, due 2027-04-14, at South; the clock links to the run
    public async Task PEN07_AC1_GivenRunAboveLimit_WhenStarterRuns_ThenSubjectClockFromTheRun()
    {
        var (x, t) = await LeakAsync(fx, "ev-ac1");
        var run = await LeakRunAsync(x);
        var runId = R9Calc.Id(run);
        Assert.Equal("25.00", R9Calc.Result(run, "rate_percent"));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, Emitted, runId));

        await StarterAsync(x.Org, At.AddMinutes(5));

        var clock = Assert.Single(await ClocksOfRunAsync(x.AdminA, runId));
        Assert.Equal("calc_run", R9Calc.S(clock, "subjectKind"));
        Assert.Equal(runId, R9Calc.G(clock, "subjectId"));
        Assert.Equal(runId, R9Calc.G(clock, "sourceRunId"));
        Assert.Equal($"calc:{runId}:limit_exceeded", R9Calc.S(clock, "startEventRef"));
        Assert.Equal(D(2027, 3, 15), LocalDate(clock["startLocalDate"]));
        Assert.Equal(D(2027, 4, 14), LocalDate(clock["dueLocalDate"]));
        Assert.Equal(x.South, R9Calc.G(clock, "siteId"));
        Assert.Equal(t, R9Calc.G(clock, "templateId"));
        var detail = await InstanceAsync(x.AdminA, R9Calc.Id(clock));
        Assert.Equal(runId, R9Calc.G(detail, "sourceRunId")); // the clock detail links to the run
        var row = await ClockRowAsync(fx, x.Org, R9Calc.Id(clock));
        Assert.Null((string?)row["work_order_id"]);
        Assert.Equal(x.South.ToString(), (string?)row["site_id"]);
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Started, R9Calc.Id(clock)));
    }

    [Fact] // PEN-07-AC2: a run at "16.67" (quantity 4.000) is at or below the limit: no event row and, after the starter, no clock for the run
    public async Task PEN07_AC2_GivenRunBelowLimit_WhenStarterRuns_ThenNoEventAndNoClock()
    {
        var (x, t) = await LeakAsync(fx, "ev-ac2");
        var run = await LeakRunAsync(x, added: "4.000");
        Assert.Equal("16.67", R9Calc.Result(run, "rate_percent"));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, x.Org, Emitted, R9Calc.Id(run)));
        await StarterAsync(x.Org, At.AddMinutes(5));
        Assert.Empty(await ClocksOfRunAsync(x.AdminA, R9Calc.Id(run)));
        Assert.Equal(0L, await ClocksOfTemplateAsync(x.Org, t));
    }

    // ============================================================================ PEN-07-AC3: same event twice, two workers

    [Fact] // PEN-07-AC3: two Worker instances read the same event at once, then the cursor is reset and it is read again: exactly one clock and one workorders.clock.started
    public async Task PEN07_AC3_GivenSameEventTwiceAndTwoWorkers_WhenStarted_ThenOneClock()
    {
        var (x, t) = await LeakAsync(fx, "ev-ac3");
        var runId = R9Calc.Id(await LeakRunAsync(x));
        await StarterAsync(x.Org, At.AddMinutes(5), times: 2);
        await ResetCursorAsync(fx, x.Org);
        await StarterAsync(x.Org, At.AddMinutes(10), times: 2);
        var clock = Assert.Single(await ClocksOfRunAsync(x.AdminA, runId));
        Assert.Equal(1L, await ClocksOfTemplateAsync(x.Org, t));
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Started, R9Calc.Id(clock)));
    }

    // ============================================================================ PEN-07-AC5 / AM-03-AC3: the event loop is stopped

    [Fact] // PEN-07-AC5 (SAF-K1-36): an event of depth 4 (event_chain_max_depth 3) is refused: clocks.event.refused with the depth and the run, no clock from it, the earlier clock unchanged; control: the depth-0 event of the first run started its clock
    public async Task PEN07_AC5_GivenEventBeyondChainDepth_WhenStarterReads_ThenRefusedAndNoClock()
    {
        var (x, t) = await LeakAsync(fx, "ev-ac5");
        var first = R9Calc.Id(await LeakRunAsync(x));
        await StarterAsync(x.Org, At.AddMinutes(5));
        var earlier = Assert.Single(await ClocksOfRunAsync(x.AdminA, first));
        var earlierRow = (await ClockRowAsync(fx, x.Org, R9Calc.Id(earlier))).ToJsonString();

        var deep = R9Calc.Id(await LeakRunAsync(x, added: "4.000")); // a real run (no own event) that the planted depth-4 event names as its root
        await EventAsync(x.Org, x.AdminAId, Emitted, "calc_run", deep, new
        {
            event_name = "limit_exceeded", event_code = "calc.limit_exceeded", run_id = deep, root_run_id = deep, calculation = R9Calc.Ratio, version = 1,
            result = "25.00", limit = "20.00", occurred_at = Utc(2027, 3, 15), chain_depth = 4, subject_kind = (string?)null, subject_id = (Guid?)null,
        }, x.South);
        await StarterAsync(x.Org, At.AddMinutes(10));

        Assert.Empty(await ClocksOfRunAsync(x.AdminA, deep));
        Assert.Equal(1L, await ClocksOfTemplateAsync(x.Org, t));
        var refused = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a", ("a", Refused)));
        var row = Assert.Single(refused);
        Assert.Matches(@"""chain_depth""\s*:\s*4", row);
        Assert.Contains(deep.ToString(), row, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(earlierRow, (await ClockRowAsync(fx, x.Org, R9Calc.Id(earlier))).ToJsonString());

        await StarterAsync(x.Org, At.AddMinutes(15)); // the refusal is written once
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", Refused)));
    }

    // ============================================================================ PEN-07-AC7: tenant and site isolation

    [Fact] // PEN-07-AC7: events of A and of B: each organization's starter starts its own clock (negative control) and none from the other's event; an out-of-site user of A and a user of B get 404 for A's clock and A's run
    public async Task PEN07_AC7_GivenEventsInTwoOrganizations_WhenEachStarterRuns_ThenOwnClocksOnlyAndStrangers404()
    {
        var (a, ta) = await LeakAsync(fx, "ev-ac7a");
        var (b, tb) = await LeakAsync(fx, "ev-ac7b");
        var runA = R9Calc.Id(await LeakRunAsync(a));
        var runB = R9Calc.Id(await LeakRunAsync(b));
        await StarterAsync(a.Org, At.AddMinutes(5));
        Assert.Equal(1L, await ClocksOfTemplateAsync(a.Org, ta));
        Assert.Equal(0L, await ClocksOfTemplateAsync(b.Org, tb)); // B's event waits for B's own starter
        await StarterAsync(b.Org, At.AddMinutes(6));
        Assert.Equal(1L, await ClocksOfTemplateAsync(b.Org, tb));
        Assert.Empty(await ClocksOfRunAsync(a.AdminA, runB));
        Assert.Empty(await ClocksOfRunAsync(b.AdminA, runA));
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.work_order_clock WHERE clock_template_id = @t", ("t", ta)));

        var clockA = R9Calc.Id(Assert.Single(await ClocksOfRunAsync(a.AdminA, runA)));
        foreach (var (who, c) in new[] { ("org B", b.AdminA), ("out of site", a.OutOfSite) })
        {
            var unknown = await UnknownClockBodyAsync(c);
            Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await c.GetAsync($"{Instances}/{clockA}"), $"{who}: A's clock"));
            Assert.True((await c.GetAsync($"{R9Calc.Runs}/{runA}")).StatusCode == System.Net.HttpStatusCode.NotFound, $"{who}: A's run is 404");
            Assert.Empty(await ClocksOfRunAsync(c, runA));
        }
    }

    // ============================================================================ PEN-07-AC8: audit rows with the state change

    [Fact] // PEN-07-AC8: workorders.clock.started is written by the starter with the event ref and the run id; with a failing started-audit insert the starter stores no clock (and starts it on the next cycle once the audit can be written)
    public async Task PEN07_AC8_GivenStarterAuditFails_WhenStarterRuns_ThenNoClockStored()
    {
        var (x, t) = await LeakAsync(fx, "ev-ac8");
        var runId = R9Calc.Id(await LeakRunAsync(x));
        await R9Calc.WithAuditRefusedAsync(fx, x.Org, Started, async () => { await StarterAsync(x.Org, At.AddMinutes(5)); return true; });
        Assert.Equal(0L, await ClocksOfTemplateAsync(x.Org, t));

        await StarterAsync(x.Org, At.AddMinutes(10));
        var clock = R9Calc.Id(Assert.Single(await ClocksOfRunAsync(x.AdminA, runId)));
        var text = await ClockAuditTextAsync(fx, x.Org, Started, clock);
        Assert.Contains($"calc:{runId}:limit_exceeded", text, StringComparison.Ordinal);
        Assert.Contains(runId.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("system_job", text, StringComparison.Ordinal);
    }

    [Fact] // PEN-07-AC8 (run half): with a failing calculations.event.emitted insert the run is not stored
    public async Task PEN07_AC8_GivenEmittedAuditFails_WhenRunPosted_ThenRunNotStored()
    {
        var (x, _) = await LeakAsync(fx, "ev-ac8r");
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, Emitted, () => R9Calc.PostRunAsync(x.AdminA, R9Calc.RunBody(R9Calc.Ratio, R9Calc.LeakInputs(), Utc(2027, 3, 15), x.South, R9Calc.LeakCode)));
        Assert.False(res.IsSuccessStatusCode, $"the run fails with its event row: {(int)res.StatusCode}");
        Assert.Equal(0L, await R9Calc.RunRowsAsync(fx, x.Org));
    }

    // ============================================================================ PEN-07-AC9 / PEN-01-AC17: work-order clocks from events

    [Fact] // PEN-07-AC9: start_event_code work_order_completed and WO-5 completed: the clock belongs to WO-5 (work_order_id set, subject_kind work_order), StartAt the completion occurred_at; a second completion of WO-5 under earliest_wins starts no second clock
    public async Task PEN07_AC9_GivenCompletedOrder_WhenStarterRuns_ThenWorkOrderClockAndNoSecond()
    {
        var x = await CtxAsync(fx, "ev-ac9", Utc(2027, 3, 1, 15));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(30), startEventCode: "work_order_completed", repeatEventPolicy: "earliest_wins"));
        var wo = await OrderAsync(fx, x);
        await StarterAsync(x.Org, Utc(2027, 3, 1, 15, 30)); // the cursor exists before the event
        Now = Utc(2027, 3, 1, 16, 5);
        await CompletedAsync(x, wo, Utc(2027, 3, 1, 16));
        await StarterAsync(x.Org, Utc(2027, 3, 1, 16, 10));

        var clock = Assert.Single(R1b.Deadlines(await R1b.ClocksAsync(x.AdminA, wo)));
        Assert.Equal(t, R9Calc.G(clock, "templateId"));
        Assert.Equal("work_order", R9Calc.S(clock, "subjectKind"));
        Assert.Equal(Utc(2027, 3, 1, 16), Instant(clock["startedAt"]));
        Assert.Equal(wo.ToString(), (string?)(await ClockRowAsync(fx, x.Org, R9Calc.Id(clock)))["work_order_id"]);

        Now = Utc(2027, 3, 3, 16, 5);
        await CompletedAsync(x, wo, Utc(2027, 3, 3, 16)); // reopened and completed again later
        await StarterAsync(x.Org, Utc(2027, 3, 3, 16, 10));
        Assert.Single(R1b.Deadlines(await R1b.ClocksAsync(x.AdminA, wo)));
    }

    [Fact] // PEN-01-AC17: a clock started by the starter from WO-5's completion (2027-03-01 10:00 CST) and a manual clock from the same template with StartAt 2027-03-01 10:00 CST on another order: both start 2027-03-01, due 2027-03-31, the same template version; replaying the event creates no second clock
    public async Task PEN01_AC17_GivenEventAndManualStart_WhenComputed_ThenSameArithmetic()
    {
        var x = await CtxAsync(fx, "ev-ac17", Utc(2027, 3, 1, 15));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(30), startEventCode: "work_order_completed"));
        var wo5 = await OrderAsync(fx, x);
        var other = await OrderAsync(fx, x);
        await StarterAsync(x.Org, Utc(2027, 3, 1, 15, 30));
        Now = Utc(2027, 3, 1, 16, 5);
        await CompletedAsync(x, wo5, Utc(2027, 3, 1, 16));
        await StarterAsync(x.Org, Utc(2027, 3, 1, 16, 10));
        var manual = await StartOkAsync(x.AdminA, other, t, Utc(2027, 3, 1, 16));

        var evented = Assert.Single(R1b.Deadlines(await R1b.ClocksAsync(x.AdminA, wo5)));
        foreach (var c in new[] { evented, manual })
        {
            Assert.Equal(D(2027, 3, 1), LocalDate(c["startLocalDate"]));
            Assert.Equal(D(2027, 3, 31), LocalDate(c["dueLocalDate"]));
        }

        var versions = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT DISTINCT clock_template_version_id::text FROM app.work_order_clock WHERE clock_template_id = @t", ("t", t)));
        Assert.Single(versions);

        await ResetCursorAsync(fx, x.Org);
        await StarterAsync(x.Org, Utc(2027, 3, 1, 17));
        Assert.Single(R1b.Deadlines(await R1b.ClocksAsync(x.AdminA, wo5)));
    }

    // ============================================================================ PEN-09 clock half (AC2 to AC5)

    /// <summary>The PEN-09-AC1 series (running_total v1, window 365, limit "10.000") with the given quantities: R1 (02-01), R3 (04-01) and the late R2 (03-01).</summary>
    private static async Task<(Guid R1, Guid R3, Guid R2)> SeriesAsync(R9Calc.Ctx x, string r1, string r3, string r2)
    {
        await R9Calc.SeriesSetAsync(x);
        var a = R9Calc.Id(await R9Calc.SeriesRunAsync(x, r1, R9Calc.On(2027, 2, 1)));
        var c = R9Calc.Id(await R9Calc.SeriesRunAsync(x, r3, R9Calc.On(2027, 4, 1)));
        var b = R9Calc.Id(await R9Calc.SeriesRunAsync(x, r2, R9Calc.On(2027, 3, 1)));
        return (a, c, b);
    }

    private Task<Guid> SupersedingAsync(Guid org, Guid run) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.calc_run WHERE supersedes_run_id = @r", ("r", run)));

    [Fact] // PEN-09-AC2: R3b (12.000 above "10.000") stored by the recompute job makes the starter start ONE clock with StartAt 2027-04-01 (R3's occurred time, not the recompute time), due 2027-05-01, start_event_ref calc:<root R3>:limit_exceeded, source_run_id R3b
    public async Task PEN09_AC2_GivenNewlyCrossingRecompute_WhenStarterRuns_ThenClockAtOccurredTime()
    {
        var (x, t) = await LeakAsync(fx, "ev-p9ac2");
        var (_, r3, _) = await SeriesAsync(x, "5.000", "4.000", "3.000");
        await R9Calc.RecomputeAsync(x.Org);
        var r3b = await SupersedingAsync(x.Org, r3);
        Assert.NotEqual(Guid.Empty, r3b);
        await StarterAsync(x.Org, At.AddMinutes(5));

        var clock = Assert.Single(await ClocksOfRunAsync(x.AdminA, r3b));
        Assert.Equal(D(2027, 4, 1), LocalDate(clock["startLocalDate"]));
        Assert.Equal(D(2027, 5, 1), LocalDate(clock["dueLocalDate"]));
        Assert.Equal($"calc:{r3}:limit_exceeded", R9Calc.S(clock, "startEventRef"));
        Assert.Equal(1L, await ClocksOfTemplateAsync(x.Org, t));
    }

    [Fact] // PEN-09-AC3 (clock half): a re-run of the recompute job and the starter after a crash (cursor reset) gives exactly one clock and one R3b; a second recompute request for the same trigger run is refused by the unique key
    public async Task PEN09_AC3_GivenRerunAfterCrash_WhenRecomputeAndStarterRunAgain_ThenOneClockOneSupersession()
    {
        var (x, t) = await LeakAsync(fx, "ev-p9ac3");
        var (_, r3, r2) = await SeriesAsync(x, "5.000", "4.000", "3.000");
        await R9Calc.RecomputeAsync(x.Org);
        await StarterAsync(x.Org, At.AddMinutes(5));
        await R9Calc.RecomputeAsync(x.Org, times: 2);
        await ResetCursorAsync(fx, x.Org);
        await StarterAsync(x.Org, At.AddMinutes(10), times: 2);

        Assert.Equal(1L, await ClocksOfTemplateAsync(x.Org, t));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.calc_run WHERE supersedes_run_id = @r", ("r", r3)));
        var sql = await R9Calc.InsertCopySqlAsync(fx, "calc_recompute_request");
        var copy = await R9Calc.RowCopyAsync(fx, x.Org, "calc_recompute_request", o => { o["state"] = "pending"; o["done_at"] = null; }, "trigger_run_id = @t", ("t", r2)); // K553: a pending copy carries no done_at (ck_calc_recompute_request_done)
        var dup = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, sql, ("j", copy)));
        Assert.True(dup?.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation, $"a second request for the same trigger run: {dup?.SqlState} {dup?.MessageText}");
    }

    [Fact] // PEN-09-AC4: an open clock from R3 (11.000 above "10.000"); a late R2 of -2.000 makes R3b 9.000: the clock stays open and unchanged except the line "Source run superseded by <R3b>; the result no longer exceeds the limit; review and close with a reason if not needed"; no event row for R3b; nothing closes the clock
    public async Task PEN09_AC4_GivenRecomputeNoLongerCrossing_WhenStored_ThenClockLeftForAPerson()
    {
        var (x, t) = await LeakAsync(fx, "ev-p9ac4");
        await R9Calc.SeriesSetAsync(x);
        var r1 = R9Calc.Id(await R9Calc.SeriesRunAsync(x, "5.000", R9Calc.On(2027, 2, 1)));
        var r3 = R9Calc.Id(await R9Calc.SeriesRunAsync(x, "6.000", R9Calc.On(2027, 4, 1)));
        await StarterAsync(x.Org, At.AddMinutes(5));
        var clock = R9Calc.Id(Assert.Single(await ClocksOfRunAsync(x.AdminA, r3)));
        var due = (await InstanceAsync(x.AdminA, clock))["dueLocalDate"]!.ToJsonString();

        await R9Calc.SeriesRunAsync(x, "-2.000", R9Calc.On(2027, 3, 1));
        await R9Calc.RecomputeAsync(x.Org);
        await StarterAsync(x.Org, At.AddMinutes(10));
        var r3b = await SupersedingAsync(x.Org, r3);
        Assert.Equal("9.000", R9Calc.Result(await R9Calc.GetRunAsync(x.AdminA, r3b), "total"));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, x.Org, Emitted, r3b));

        var view = await InstanceAsync(x.AdminA, clock);
        Assert.Equal("running", R9Calc.S(view, "status"));
        Assert.Equal(due, view["dueLocalDate"]!.ToJsonString());
        Assert.Contains(view["explanation"]!.AsArray(), l => ((string?)l ?? string.Empty).Contains($"Source run superseded by {r3b}", StringComparison.OrdinalIgnoreCase)
            && ((string?)l ?? string.Empty).Contains("the result no longer exceeds the limit; review and close with a reason if not needed", StringComparison.Ordinal));
        Assert.Equal(1L, await ClocksOfTemplateAsync(x.Org, t));
        Assert.Equal(0L, await ClockAuditAsync(fx, x.Org, Stopped, clock));
        Assert.NotEqual(r1, r3b);
    }

    [Fact] // PEN-09-AC5: an open clock on WO-9 from a completion occurred 2027-03-10 (earliest_wins); a late-synced completion event occurred 2027-03-05: no second clock, the start is corrected to 2027-03-05 through the correction path (old due 2027-04-09 kept in the correction row), workorders.clock.retargeted audited
    public async Task PEN09_AC5_GivenEarlierLateEvent_WhenStarterReads_ThenOpenClockStartCorrected()
    {
        var x = await CtxAsync(fx, "ev-p9ac5", Utc(2027, 3, 1, 15));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(30), startEventCode: "work_order_completed", repeatEventPolicy: "earliest_wins"));
        var wo = await OrderAsync(fx, x);
        await StarterAsync(x.Org, Utc(2027, 3, 1, 15, 30));
        Now = Utc(2027, 3, 10, 16, 5);
        await CompletedAsync(x, wo, Utc(2027, 3, 10, 16));
        await StarterAsync(x.Org, Utc(2027, 3, 10, 16, 10));
        var clock = R1b.Id(Assert.Single(R1b.Deadlines(await R1b.ClocksAsync(x.AdminA, wo))));
        Assert.Equal(D(2027, 4, 9), LocalDate((await DeadlineAsync(x.AdminA, wo, clock))["dueLocalDate"]));

        Now = Utc(2027, 3, 12, 16, 5);
        await CompletedAsync(x, wo, Utc(2027, 3, 5, 16)); // synced late
        await StarterAsync(x.Org, Utc(2027, 3, 12, 16, 10));

        var view = Assert.Single(R1b.Deadlines(await R1b.ClocksAsync(x.AdminA, wo)));
        Assert.Equal(clock, R1b.Id(view));
        Assert.Equal(D(2027, 3, 5), LocalDate(view["startLocalDate"]));
        Assert.Equal(D(2027, 4, 4), LocalDate(view["dueLocalDate"]));
        var correction = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT to_jsonb(k)::text FROM app.work_order_clock_correction k WHERE clock_id = @c", ("c", clock)));
        Assert.Contains("2027-04-09", Assert.Single(correction), StringComparison.Ordinal);
        Assert.True(await ClockAuditAsync(fx, x.Org, Retargeted, clock) >= 1, "workorders.clock.retargeted is audited");
        Assert.Equal(1L, await ClocksOfTemplateAsync(x.Org, t));
    }
}
