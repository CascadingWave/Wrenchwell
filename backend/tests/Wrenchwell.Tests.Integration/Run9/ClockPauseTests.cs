using System.Net;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Microsoft.Extensions.DependencyInjection;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1b (QA, red first): pause and resume by pack rule, PEN-04 (AC1 to AC8; AC9 isolation is in Run9ClockEngineIsolationTests), through
/// POST /work-orders/{id}/clocks/{clockId}/pause|resume (work_orders.approve, X-Client-Operation-Id), the daily breach job and the
/// ClockEventStarterJob, on the mutable-clock host (R9Clk K1). Synthetic data. Red until R1b (404 on the routes, missing table and columns).
/// QA readings (stated):
/// P1. AC6 "fixture audit actions on the allow-list": the event rows are written through IAuditWriter in the organization's scope (a properly
///     chained audit row, the AuditTrailR2Tests pattern) with the actions <see cref="FixturePause"/> and <see cref="FixtureResume"/>, entity
///     work_order (the clock's subject) and a payload {occurred_at, reason}; ClockEventCodes maps the fixture codes test_pause / test_resume to
///     those actions (the Developer rules where the fixture codes live; production packs never ship them).
/// P2. The pause row's paused_by is the caller's user id; reason, paused_at and resumed_at are stored; the explanation line is the entry text.
/// </summary>
public sealed class ClockPauseTests(TestDatabase fx)
{
    public const string FixturePause = "qa.clock.test_pause";
    public const string FixtureResume = "qa.clock.test_resume";
    private const string PauseNotAllowed = "clk_pause_not_allowed";
    private const string Invalid = "clk_invalid_transition";

    private static async Task<(R9Calc.Ctx X, Guid Wo, Guid Clock)> RepairAsync(TestDatabase fx, string key, DateTimeOffset start, Dictionary<string, object?>? version = null, bool regulated = false)
    {
        var x = await CtxAsync(fx, key, start.AddMinutes(1));
        var t = R1b.Id(await TemplateAsync(x.AdminA, version ?? Version(30, pauseAllowed: true), regulated: regulated));
        var wo = await OrderAsync(fx, x);
        return (x, wo, R1b.Id(await StartOkAsync(x.AdminA, wo, t, start)));
    }

    private Task<long> PauseRowsAsync(Guid org, Guid clock, bool? open = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_clock_pause WHERE clock_id = @c" + (open switch { true => " AND resumed_at IS NULL", false => " AND resumed_at IS NOT NULL", _ => "" }), ("c", clock));

    // ============================================================================ AC1: the source acceptance

    [Fact] // PEN-04-AC1: 30-day clock started 2027-03-01 (due 03-31), 20 days left on 03-11, paused 03-11 "Appliance mothballed", resumed 03-21: due 2027-04-10 with 20 days left, paused_total_days 10, the pause row records who, why and both times, and the explanation states the shift
    public async Task PEN04_AC1_GivenThirtyDayClock_WhenPausedTenDays_ThenDueMovesTenDaysAndTwentyLeft()
    {
        var (x, wo, clock) = await RepairAsync(fx, "p-ac1", Utc(2027, 3, 1, 16));
        Now = Utc(2027, 3, 11, 16);
        Assert.Equal(20, (int)(await DeadlineAsync(x.AdminA, wo, clock))["daysRemaining"]!);

        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), "pause");
        Assert.Equal("paused", (string?)(await DeadlineAsync(x.AdminA, wo, clock))["status"]);
        Now = Utc(2027, 3, 21, 16);
        await R9Calc.OkAsync(await ResumeAsync(x.AdminA, wo, clock), "resume");

        var view = await DeadlineAsync(x.AdminA, wo, clock);
        Assert.Equal(D(2027, 4, 10), LocalDate(view["dueLocalDate"]));
        Assert.Equal(20, (int)view["daysRemaining"]!);
        Assert.Equal(10, (int)view["pausedTotalDays"]!);
        Assert.Contains(view["explanation"]!.AsArray(), l => (string?)l == "Paused 10 days (2027-03-11 to 2027-03-21); due moved from 2027-03-31 to 2027-04-10");
        var pause = R1b.Items(view, "pauses").Single();
        Assert.Equal("Appliance mothballed", (string?)pause["reason"]);
        Assert.Equal(10, (int)pause["daysShifted"]!);
        Assert.Equal(Utc(2027, 3, 11, 16), Instant(pause["pausedAt"]));
        Assert.Equal(Utc(2027, 3, 21, 16), Instant(pause["resumedAt"]));

        var row = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT paused_by::text, reason, (paused_at = @p)::text, (resumed_at = @r)::text, end_kind, days_shifted::text, due_before::text, due_after::text FROM app.work_order_clock_pause WHERE clock_id = @c",
            ("c", clock), ("p", Utc(2027, 3, 11, 16)), ("r", Utc(2027, 3, 21, 16))));
        Assert.Equal([$"{x.AdminAId}|Appliance mothballed|true|true|resume|10|2027-03-31|2027-04-10"], row);
        Assert.Equal("10", (string?)(await ClockRowAsync(fx, x.Org, clock))["paused_total_days"]?.ToString());
    }

    // ============================================================================ AC2: hour clock pause in absolute time

    [Fact] // PEN-04-AC2: a 10-hour clock due 2027-06-02T00:00Z paused at 18:00Z (6 hours left) and resumed at 02:00Z is due 2027-06-02T08:00Z, shown "2027-06-02 03:00 CDT"
    public async Task PEN04_AC2_GivenHourClock_WhenPausedEightHours_ThenDueShiftsByTheAbsoluteSpan()
    {
        var (x, wo, clock) = await RepairAsync(fx, "p-ac2", Utc(2027, 6, 1, 14), Version(10, unit: "hours", pauseAllowed: true));
        Now = Utc(2027, 6, 1, 18);
        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Crew stood down for weather"), "pause");
        Now = Utc(2027, 6, 2, 2);
        await R9Calc.OkAsync(await ResumeAsync(x.AdminA, wo, clock), "resume");
        var view = await DeadlineAsync(x.AdminA, wo, clock);
        Assert.Equal(Utc(2027, 6, 2, 8), Instant(view["dueAt"]));
        Assert.Equal("2027-06-02 03:00 CDT", (string?)view["dueLocal"]);
        Assert.Equal(21600L, (long)view["remainingSeconds"]!); // the 6 hours that were left
    }

    // ============================================================================ AC3: pause not allowed; reason required

    [Fact] // PEN-04-AC3: a regulated clock whose version has pause_allowed false: pause is refused 409 clk_pause_not_allowed "This clock's rule does not allow a pause", the clock stays running and no audit row is written
    public async Task PEN04_AC3_GivenRegulatedClockWithoutPauseRule_WhenPaused_Then409AndUnchanged()
    {
        var (x, wo, clock) = await RepairAsync(fx, "p-ac3", Utc(2027, 3, 1, 16), Version(30), regulated: true);
        await R9Calc.RefusedAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), 409, PauseNotAllowed, "This clock's rule does not allow a pause", "pause a regulated clock");
        Assert.Equal("running", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        Assert.Equal(0L, await ClockAuditAsync(fx, x.Org, Paused, clock));
        Assert.Equal(0L, await PauseRowsAsync(x.Org, clock));
    }

    [Theory] // PEN-04-AC3: on a version with pause_reason_required, a pause without a reason (null, empty, whitespace) is refused 422 "A reason is required"; nothing stored
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task PEN04_AC3_GivenReasonRequired_WhenPausedWithoutReason_Then422(string? reason)
    {
        var (x, wo, clock) = await RepairAsync(fx, "p-ac3r", Utc(2027, 3, 1, 16));
        await R9Calc.RefusedAsync(await PauseAsync(x.AdminA, wo, clock, reason), 422, null, "A reason is required", $"pause with reason '{reason}'");
        Assert.Equal(0L, await PauseRowsAsync(x.Org, clock));
    }

    [Fact] // PEN-04 negative path: pause and resume need X-Client-Operation-Id, work_orders.approve (the South technician is refused 403), and the right state (resume of a running clock: 409 clk_invalid_transition)
    public async Task PEN04_GivenWrongCallerOrState_WhenPausedOrResumed_ThenRefused()
    {
        var (x, wo, clock) = await RepairAsync(fx, "p-neg", Utc(2027, 3, 1, 16));
        var noOp = await x.AdminA.PostAsync($"{Wo}/{wo}/clocks/{clock}/pause", new { reason = "Appliance mothballed" });
        Assert.True(noOp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity or HttpStatusCode.PreconditionRequired, $"no operation id: {(int)noOp.StatusCode}");
        Assert.Equal(HttpStatusCode.Forbidden, (await PauseAsync(x.SouthTech, wo, clock, "Appliance mothballed")).StatusCode);
        await R9Calc.RefusedAsync(await ResumeAsync(x.AdminA, wo, clock), 409, Invalid, null, "resume a running clock");
        Assert.Equal(0L, await PauseRowsAsync(x.Org, clock));
    }

    [Fact] // PEN-04 Design: the same pause sent twice with one X-Client-Operation-Id is one pause (idempotent retry)
    public async Task PEN04_GivenSameOperationIdTwice_WhenPaused_ThenOnePauseRow()
    {
        var (x, wo, clock) = await RepairAsync(fx, "p-idem", Utc(2027, 3, 1, 16));
        Now = Utc(2027, 3, 11, 16);
        var op = Guid.NewGuid().ToString();
        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed", op), "pause");
        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed", op), "the retry");
        Assert.Equal(1L, await PauseRowsAsync(x.Org, clock));
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Paused, clock));
    }

    // ============================================================================ AC4: a paused clock does not breach

    [Fact] // PEN-04-AC4: a clock paused 2027-03-20 whose original due 2027-03-31 has passed on 2027-04-02: the daily breach job does not breach it and no warning is claimed; after resume the due is recomputed (04-13) and the job treats it as running
    public async Task PEN04_AC4_GivenPausedClockPastOriginalDue_WhenDailyJobRuns_ThenNotBreached()
    {
        var (x, wo, clock) = await RepairAsync(fx, "p-ac4", Utc(2027, 3, 1, 16), Version(30, pauseAllowed: true));
        Now = Utc(2027, 3, 20, 16);
        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), "pause");

        await DailyBreachAsync(x.Org, Utc(2027, 4, 2, 15));
        Assert.Equal("paused", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        Assert.Equal(0L, await ClockAuditAsync(fx, x.Org, Breached, clock));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.reminder_log WHERE item_id = @c", ("c", clock)));

        Now = Utc(2027, 4, 2, 16);
        await R9Calc.OkAsync(await ResumeAsync(x.AdminA, wo, clock), "resume");
        Assert.Equal(D(2027, 4, 13), LocalDate((await DeadlineAsync(x.AdminA, wo, clock))["dueLocalDate"]));
        await DailyBreachAsync(x.Org, Utc(2027, 4, 3, 15));
        Assert.Equal("running", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        await DailyBreachAsync(x.Org, Utc(2027, 4, 14, 15));
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Breached, clock)); // control: the job does breach it once the shifted due has passed
    }

    // ============================================================================ AC5: the cap is not extended

    [Fact] // PEN-04-AC5: capped (30 days after delivery, cap 180 days from the start; start 2027-01-04, delivery 2027-06-01, due 07-01, cap 07-03), pause_extends_cap false, paused 06-10 to 06-30: the due is the cap 2027-07-03 and the explanation says the cap won
    public async Task PEN04_AC5_GivenCappedClock_WhenPauseWouldPassTheCap_ThenCapWins()
    {
        var x = await CtxAsync(fx, "p-ac5", Utc(2027, 1, 4, 15));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(30, kind: "capped", capDays: 180, capAnchor: "second_input", pauseAllowed: true, pauseExtendsCap: false)));
        var wo = await OrderAsync(fx, x);
        Now = Utc(2027, 6, 1, 16);
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 1, 4, 16), second: D(2027, 6, 1)));
        var before = await DeadlineAsync(x.AdminA, wo, clock);
        Assert.Equal(D(2027, 7, 1), LocalDate(before["dueLocalDate"]));
        Assert.Equal(D(2027, 7, 3), LocalDate(before["capLocalDate"]));

        Now = Utc(2027, 6, 10, 16);
        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), "pause");
        Now = Utc(2027, 6, 30, 16);
        await R9Calc.OkAsync(await ResumeAsync(x.AdminA, wo, clock), "resume");

        var view = await DeadlineAsync(x.AdminA, wo, clock);
        Assert.Equal(D(2027, 7, 3), LocalDate(view["dueLocalDate"]));
        Assert.Equal(D(2027, 7, 3), LocalDate(view["capLocalDate"])); // the cap did not move
        Assert.Contains(view["explanation"]!.AsArray(), l => ((string?)l ?? string.Empty).Contains("cap", StringComparison.OrdinalIgnoreCase) && ((string?)l ?? string.Empty).Contains("2027-07-03", StringComparison.Ordinal));
    }

    // ============================================================================ AC6: event-driven pause and resume (P1)

    private async Task<AuditRef> FixtureEventAsync(Guid org, Guid actor, string action, Guid wo, DateTimeOffset occurred, string reason) =>
        await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, sp =>
        {
            var a = sp.GetRequiredService<ActorContext>();
            a.ActorId = actor;
            a.ActorKind = ActorKind.User;
            a.ActorName = "Ada Admin";
            a.Source = "api";
            return sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(action, "work_order", wo, null, new { occurred_at = occurred, reason }));
        });

    [Fact] // PEN-04-AC6: pause_event_code test_pause / resume_event_code test_resume: the starter reads the pause event (clock paused, actor kind system job, pause_event_ref names the event), later the resume event (resumed); reading the same rows again changes nothing (one pause row)
    public async Task PEN04_AC6_GivenPauseAndResumeEvents_WhenStarterReadsThem_ThenPausedThenResumedOnce()
    {
        var (x, wo, clock) = await RepairAsync(fx, "p-ac6", Utc(2027, 3, 1, 16), Version(30, pauseAllowed: true, pauseReasonRequired: false, pauseEventCode: "test_pause", resumeEventCode: "test_resume"));
        await StarterAsync(x.Org, Utc(2027, 3, 1, 17)); // the cursor exists before the events
        Now = Utc(2027, 3, 11, 16);
        var pauseEvent = await FixtureEventAsync(x.Org, x.AdminAId, FixturePause, wo, Utc(2027, 3, 11, 16), "Appliance mothballed");
        await StarterAsync(x.Org, Utc(2027, 3, 11, 16, 5));

        Assert.Equal("paused", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        var pause = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT pause_kind, paused_by_kind, coalesce(pause_event_ref, '') FROM app.work_order_clock_pause WHERE clock_id = @c", ("c", clock)));
        Assert.Single(pause);
        Assert.StartsWith("event|system_job|", pause[0], StringComparison.Ordinal);
        Assert.Contains(pauseEvent.Id.ToString(), pause[0], StringComparison.OrdinalIgnoreCase);

        Now = Utc(2027, 3, 21, 16);
        await FixtureEventAsync(x.Org, x.AdminAId, FixtureResume, wo, Utc(2027, 3, 21, 16), "Appliance back in service");
        await StarterAsync(x.Org, Utc(2027, 3, 21, 16, 5));
        Assert.Equal("running", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        Assert.Equal(D(2027, 4, 10), LocalDate((await DeadlineAsync(x.AdminA, wo, clock))["dueLocalDate"]));

        await ResetCursorAsync(fx, x.Org);
        await StarterAsync(x.Org, Utc(2027, 3, 21, 17));
        Assert.Equal(1L, await PauseRowsAsync(x.Org, clock));
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Paused, clock));
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Resumed, clock));
        Assert.Equal("running", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
    }

    // ============================================================================ AC7: concurrency

    [Fact] // PEN-04-AC7: two Pause calls at the same moment: exactly one open pause row (partial unique index), the loser gets 409 clk_invalid_transition
    public async Task PEN04_AC7_GivenTwoPausesAtOnce_WhenBothCommit_ThenOneOpenPauseAndLoser409()
    {
        var (x, wo, clock) = await RepairAsync(fx, "p-ac7a", Utc(2027, 3, 1, 16));
        Now = Utc(2027, 3, 11, 16);
        var results = await Task.WhenAll(PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), PauseAsync(x.AdminB, wo, clock, "Appliance mothballed by B"));
        Assert.Single(results, r => r.IsSuccessStatusCode);
        var loser = results.Single(r => !r.IsSuccessStatusCode);
        await R9Calc.RefusedAsync(loser, 409, Invalid, null, "the second pause");
        Assert.Equal(1L, await PauseRowsAsync(x.Org, clock, open: true));
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Paused, clock));
    }

    [Fact] // PEN-04-AC7: a Resume and a Close racing on a paused clock: the winner's state stands and the open pause row is ended (resume or closed) exactly once
    public async Task PEN04_AC7_GivenResumeRacingClose_WhenBothCommit_ThenPauseEndedOnce()
    {
        var (x, wo, clock) = await RepairAsync(fx, "p-ac7b", Utc(2027, 3, 1, 16));
        Now = Utc(2027, 3, 11, 16);
        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), "pause");
        Now = Utc(2027, 3, 15, 16);
        var results = await Task.WhenAll(ResumeAsync(x.AdminA, wo, clock), CloseAsync(x.AdminB, wo, clock, "Repair no longer required, unit scrapped"));
        Assert.Contains(results, r => r.IsSuccessStatusCode);
        var rows = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT end_kind FROM app.work_order_clock_pause WHERE clock_id = @c", ("c", clock)));
        Assert.Single(rows);
        Assert.Contains(rows[0], new[] { "resume", "closed" });
        var status = (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"];
        Assert.Equal(rows[0] == "closed" ? "closed" : status, status);
        Assert.Equal(0L, await PauseRowsAsync(x.Org, clock, open: true));
    }

    // ============================================================================ AC8: audit in the same transaction

    [Fact] // PEN-04-AC8: workorders.clock.paused and .resumed carry the old and new due; with a failing audit insert the pause row and the status are not stored
    public async Task PEN04_AC8_GivenPauseAndResume_WhenCommitted_ThenAuditedWithDuesAndFailingAuditStoresNothing()
    {
        var (x, wo, clock) = await RepairAsync(fx, "p-ac8", Utc(2027, 3, 1, 16));
        Now = Utc(2027, 3, 11, 16);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, Paused, () => PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"));
        Assert.False(res.IsSuccessStatusCode, $"the pause fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await PauseRowsAsync(x.Org, clock));
        Assert.Equal("running", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);

        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), "pause");
        Now = Utc(2027, 3, 21, 16);
        await R9Calc.OkAsync(await ResumeAsync(x.AdminA, wo, clock), "resume");
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Paused, clock));
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Resumed, clock));
        var resumed = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, ''), ' | '), '') FROM audit.audit_event
            WHERE action = @a AND (entity_id = @c OR entity_id IN (SELECT id FROM app.work_order_clock_pause WHERE clock_id = @c))
            """, ("a", Resumed), ("c", clock)));
        Assert.Contains("2027-03-31", resumed, StringComparison.Ordinal);
        Assert.Contains("2027-04-10", resumed, StringComparison.Ordinal);
    }
}
