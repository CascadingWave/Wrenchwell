using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R5aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5a, time entries and corrections (WOM-17 AC1-AC5, MOB-09 AC1/AC3/AC4; WorkOrders spec 6.4 TE1-TE5, 11; contract F68, F74).
/// Routes and JSON names: <see cref="R5aQa"/> E1-E7, E15. One running timer per person; an entry never changes after stop (a
/// correction is its own record keeping the original); rate snapshot null when no rate (never 0); Closed order -> use_addendum.
/// </summary>
public sealed class TimeEntryTests(TestDatabase fx)
{
    // ============================================================================ TE1/TE2 timer (WOM-17-AC1)

    [Fact] // WOM-17-AC1 / TE1, TE2: the timer runs on the server (a new session still sees it with its server start); stop makes one entry with user, order, duration and occurred-at; started and stopped are audited
    public async Task WOM17_AC1_GivenRunningTimer_WhenReturningLaterAndStopping_ThenOneEntryWithServerStart()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-timer");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "tim", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);

        var entry = await StartTimerOkAsync(tec.Client, wo);
        await BackdateStartAsync(fx, x.Org, entry, 1); // "returns an hour later"

        var again = await fx.SessionAsync(x.O.Org.Code, tec.Email); // closed the browser: a new session
        var running = Entry(await TimeAsync(again, wo), entry);
        Assert.Equal("running", (string?)running["state"]);
        var startedAt = (DateTimeOffset)running["startedAt"]!;
        Assert.InRange(DateTimeOffset.UtcNow - startedAt, TimeSpan.FromMinutes(55), TimeSpan.FromMinutes(65));

        var stopped = await WoQa.OkAsync(await StopTimerAsync(again, wo, entry), "stop");
        Assert.Equal("stopped", (string?)stopped["state"]);
        Assert.Equal(tec.Id.ToString(), (string?)stopped["userId"]);
        Assert.Equal(startedAt, (DateTimeOffset)stopped["startedAt"]!); // the original start is kept
        Assert.InRange((decimal)stopped["hours"]!, 0.9m, 1.1m);
        Assert.NotNull(stopped["occurredAt"]);
        Assert.Equal(1L, await TimeRowsAsync(fx, x.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, TimeStarted, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, TimeStopped, wo));
        Assert.Equal("stopped", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.time_entry WHERE id = @e", ("e", entry))));
    }

    [Fact] // TE1 guards (F68): one running timer per person across orders (409 timer_running); an order that is not In progress refuses the timer
    public async Task WOM17_GivenRunningTimer_WhenStartingAnother_ThenRefusedAndNotInProgressRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-one");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "one", x.O.Org.SiteId);
        var first = await InProgressAsync(fx, x, tec);
        var second = await InProgressAsync(fx, x, tec, title: "Grease conveyor bearings");
        await StartTimerOkAsync(tec.Client, first);

        await WoQa.RefusedAsync(await StartTimerAsync(tec.Client, second), HttpStatusCode.Conflict, TimerRunning, "second timer");
        await WoQa.RefusedAsync(await StartTimerAsync(tec.Client, first), HttpStatusCode.Conflict, TimerRunning, "same order again");
        Assert.Equal(0L, await TimeRowsAsync(fx, x.Org, second));

        var (approved, _) = await WoQa.OrderInAsync(fx, x, "approved");
        await R3bQa.AssignOkAsync(x.Admin, approved, [tec.Id], ack: true, reason: "QA");
        var notStarted = await StartTimerAsync(tec.Client, approved);
        Assert.Equal(HttpStatusCode.Conflict, notStarted.StatusCode);
        Assert.Equal(0L, await TimeRowsAsync(fx, x.Org, approved));
    }

    [Fact] // TE2 guard: a stop time not after the start is refused (422 endedAt) and the timer keeps running
    public async Task WOM17_GivenRunningTimer_WhenStoppingBeforeStart_ThenRefusedStillRunning()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-stopbad");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "stb", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        var entry = await StartTimerOkAsync(tec.Client, wo);
        var started = (DateTimeOffset)Entry(await TimeAsync(tec.Client, wo), entry)["startedAt"]!;

        await WoQa.FieldErrorAsync(await StopTimerAsync(tec.Client, wo, entry, started.AddMinutes(-5), lateReason: "Forgot"), "endedAt", "stop before start");
        Assert.Equal("running", (string?)Entry(await TimeAsync(tec.Client, wo), entry)["state"]);
    }

    // ============================================================================ TE3 manual, estimate vs actual (WOM-17-AC2)

    [Fact] // WOM-17-AC2 / TE3: 6 h two days back needs a late reason; with it the entry saves with recorded-at from the server and late flag; the view shows estimate 4, actual 6, variance +2; added is audited; the rate snapshot is null (no rate), never 0
    public async Task WOM17_AC2_GivenEstimateFourHours_WhenAddingSixHoursLate_ThenEstimateActualVarianceAndLateFlag()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-manual");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "man", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec, estimatedHours: 4m);
        var twoDaysAgo = DateTimeOffset.UtcNow.AddDays(-2);

        await WoQa.FieldErrorAsync(await AddTimeAsync(tec.Client, wo, ManualBody(6m, twoDaysAgo)), "lateReason", "late without a reason");
        Assert.Equal(0L, await TimeRowsAsync(fx, x.Org, wo));

        var made = await CreatedOrOkAsync(await AddTimeAsync(tec.Client, wo, ManualBody(6m, twoDaysAgo, lateReason: "Entered after the night shift")), "add 6 h");
        var entry = WoQa.Id(made);
        Assert.True((bool)made["lateEntry"]!);
        Assert.InRange((DateTimeOffset)made["recordedAt"]!, DateTimeOffset.UtcNow - WoQa.Slack, DateTimeOffset.UtcNow + WoQa.Slack);

        var time = await TimeAsync(x.Admin, wo);
        Assert.Equal(4m, Total(time, "estimateHours"));
        Assert.Equal(6m, Total(time, "actualHours"));
        Assert.Equal(2m, Total(time, "varianceHours"));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, TimeAdded, wo));

        var row = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT late_entry::text || '|' || coalesce(late_reason, '') || '|' || (rate_snapshot_usd IS NULL)::text || '|' || (role_id IS NOT NULL)::text FROM app.time_entry WHERE id = @e", ("e", entry)));
        Assert.Equal("true|Entered after the night shift|true|true", row);
        var adminEntry = Entry(time, entry);
        Assert.True(adminEntry["rateSnapshotUsd"] is null, "no rate: the snapshot is null, never 0");
    }

    [Theory] // TE3 boundary (checklist floor): zero, negative and missing hours are refused (422 hours); nothing stored
    [InlineData(0d)]
    [InlineData(-1.5d)]
    [InlineData(null)]
    public async Task WOM17_GivenNonPositiveHours_WhenAddingTime_ThenRefused(double? hours)
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-bounds");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "bnd", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        await WoQa.FieldErrorAsync(await AddTimeAsync(tec.Client, wo, ManualBody(hours is null ? null : (decimal)hours.Value)), "hours", $"hours {hours}");
        Assert.Equal(0L, await TimeRowsAsync(fx, x.Org, wo));
    }

    [Fact] // TE3 malformed payload (checklist floor): a body that is not JSON for the route is refused with 400 and nothing stored
    public async Task WOM17_GivenMalformedBody_WhenAddingTime_ThenBadRequest()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-malformed");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "mal", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        var res = await AddTimeAsync(tec.Client, wo, new { hours = "lots", occurredAt = "yesterday-ish" });
        Assert.True(res.StatusCode is HttpStatusCode.BadRequest or (HttpStatusCode)422, $"malformed: {(int)res.StatusCode}");
        Assert.Equal(0L, await TimeRowsAsync(fx, x.Org, wo));
    }

    // ============================================================================ permissions and isolation (WOM-17-AC3)

    [Fact] // WOM-17-AC3: technician A cannot add B's time (needs edit) nor correct B's entry nor ask for a fix on it; the auditor cannot add (403); organization B gets 404; unauthenticated 401; nothing changes
    public async Task WOM17_AC3_GivenOtherPeople_WhenTouchingTime_ThenRefusedAndNothingChanges()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-perm");
        var a = await R3bQa.UserAsync(fx, x, "TEC", "tca", x.O.Org.SiteId);
        var b = await R3bQa.UserAsync(fx, x, "TEC", "tcb", x.O.Org.SiteId);
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "aud");
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "sup");
        var wo = await InProgressAsync(fx, x, a);
        await R3bQa.AssignOkAsync(x.Admin, wo, [b.Id], ack: true, reason: "QA second technician");
        var bEntry = await AddTimeOkAsync(b.Client, wo, 2m);
        var before = await EntryValuesAsync(fx, x.Org, bEntry);

        await WoQa.RefusedAsync(await AddTimeAsync(a.Client, wo, ManualBody(1m, userId: b.Id)), HttpStatusCode.Forbidden, null, "A adds B's time");
        await WoQa.RefusedAsync(await CorrectAsync(a.Client, wo, bEntry, 1m, "Wrong"), HttpStatusCode.Forbidden, null, "A corrects B's entry");
        await WoQa.RefusedAsync(await AskFixAsync(a.Client, wo, bEntry, "Wrong"), HttpStatusCode.Forbidden, null, "A asks a fix on B's entry");
        await WoQa.RefusedAsync(await AddTimeAsync(aud.Client, wo, ManualBody(1m)), HttpStatusCode.Forbidden, null, "auditor adds");

        var other = await WoQa.SetupAsync(fx, "r5a-time-perm-b");
        await WoQa.RefusedAsync(await TimeViewAsync(other.Admin, wo), HttpStatusCode.NotFound, null, "org B reads time");
        await WoQa.RefusedAsync(await AddTimeAsync(other.Admin, wo, ManualBody(1m)), HttpStatusCode.NotFound, null, "org B adds time");
        await WoQa.RefusedAsync(await CorrectAsync(other.Admin, wo, bEntry, 1m, "x"), HttpStatusCode.NotFound, null, "org B corrects");

        var anon = new ApiClient(fx.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync($"{Base}/{wo}/time")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync($"{Base}/{wo}/time/start", new { })).StatusCode);

        Assert.Equal(before, await EntryValuesAsync(fx, x.Org, bEntry));
        Assert.Equal(1L, await TimeRowsAsync(fx, x.Org, wo));

        // a supervisor (work_orders.edit) may enter time for another person (TE3)
        var forB = await CreatedOrOkAsync(await AddTimeAsync(sup.Client, wo, ManualBody(0.5m, userId: b.Id)), "supervisor adds B's time");
        Assert.Equal(b.Id.ToString(), (string?)forB["userId"]);
    }

    [Fact] // WOM-16-AC3 / spec 8: a technician (no work_orders.view_costs) gets no rate or cost field in the time view
    public async Task WOM17_GivenTechnician_WhenReadingTime_ThenNoRateOrCostField()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-costs");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "cst", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        await AddTimeOkAsync(tec.Client, wo, 1m);
        var text = (await TimeAsync(tec.Client, wo)).ToJsonString();
        Assert.DoesNotMatch("(?i)\"[a-z]*(rate|cost)[a-z]*\"\\s*:", text);
    }

    // ============================================================================ forgotten timer (WOM-17-AC4)

    [Fact] // WOM-17-AC4 / F68 timer limit: a timer past the limit (12 h default) is flagged when the order is next opened and the owner notified once; stopping at a chosen earlier time needs a late reason, keeps the start and flags late
    public async Task WOM17_AC4_GivenForgottenTimer_WhenOpenedAndStoppedAtChosenTime_ThenFlaggedNotifiedOnceAndLate()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-forgot");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "fgt", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        var entry = await StartTimerOkAsync(tec.Client, wo);
        await BackdateStartAsync(fx, x.Org, entry, 13);

        var first = Entry(await TimeAsync(tec.Client, wo), entry);
        Assert.True((bool)first["overLimit"]!, "a timer past the limit is flagged on open");
        await TimeAsync(tec.Client, wo); // opened again
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, tec.Id, "timer", wo));

        var start = (DateTimeOffset)first["startedAt"]!;
        var chosen = start.AddHours(2);
        await WoQa.FieldErrorAsync(await StopTimerAsync(tec.Client, wo, entry, chosen), "lateReason", "chosen stop without a reason");
        var stopped = await WoQa.OkAsync(await StopTimerAsync(tec.Client, wo, entry, chosen, "Forgot to stop the timer"), "stop at a chosen time");
        Assert.Equal(start, (DateTimeOffset)stopped["startedAt"]!);
        Assert.Equal(chosen, (DateTimeOffset)stopped["endedAt"]!);
        Assert.True((bool)stopped["lateEntry"]!);
        Assert.InRange((decimal)stopped["hours"]!, 1.99m, 2.01m);
    }

    // ============================================================================ retry (WOM-17-AC5)

    [Fact] // WOM-17-AC5 / MOB-25: a retried stop and a retried manual add with the same client operation id leave exactly one entry
    public async Task WOM17_AC5_GivenRetriesWithSameOperationId_WhenSaving_ThenExactlyOneEntry()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-retry");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "rty", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);

        var op = Op();
        var body = ManualBody(1.5m);
        var one = await CreatedOrOkAsync(await AddTimeAsync(tec.Client, wo, body, op), "add");
        var two = await CreatedOrOkAsync(await AddTimeAsync(tec.Client, wo, body, op), "retry");
        Assert.Equal(WoQa.Id(one), WoQa.Id(two));
        Assert.Equal(1L, await TimeRowsAsync(fx, x.Org, wo));

        var entry = await StartTimerOkAsync(tec.Client, wo);
        var stopOp = Op();
        await WoQa.OkAsync(await StopTimerAsync(tec.Client, wo, entry, op: stopOp), "stop");
        var again = await StopTimerAsync(tec.Client, wo, entry, op: stopOp);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(2L, await TimeRowsAsync(fx, x.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, TimeStopped, wo));
    }

    // ============================================================================ corrections (MOB-09, TE4, TE5)

    [Fact] // MOB-09-AC1 / TE5 / F74: an office edit of the order leaves the 2.0 h entry untouched; a correction to 1.5 h with a reason is its own record shown beside the original; the technician is notified; corrected audited
    public async Task MOB09_AC1_GivenTechnicianEntry_WhenOfficeEditsAndCorrects_ThenOriginalKeptCorrectionBesideAndNotified()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-correct");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "cor", x.O.Org.SiteId);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pln");
        var wo = await InProgressAsync(fx, x, tec);
        var entry = await AddTimeOkAsync(tec.Client, wo, 2.0m);
        var before = await EntryValuesAsync(fx, x.Org, entry);

        var view = await WoQa.ViewAsync(pln.Client, wo);
        await WoQa.OkAsync(await WoQa.PatchAsync(pln.Client, wo, new { rowVersion = WoQa.Rv(view), estimatedHours = 5m }), "office edit");
        Assert.Equal(before, await EntryValuesAsync(fx, x.Org, entry));

        var corrected = await WoQa.OkAsync(await CorrectAsync(pln.Client, wo, entry, 1.5m, "Travel time was included by mistake"), "correct");
        Assert.Equal(before, await EntryValuesAsync(fx, x.Org, entry)); // the entry itself never changes after stop
        Assert.Equal(1L, await CorrectionRowsAsync(fx, x.Org, entry));

        var seen = Entry(await TimeAsync(tec.Client, wo), entry);
        Assert.Equal(2.0m, (decimal)seen["hours"]!);
        var c = Items(new JsonObject { ["items"] = seen["corrections"]?.DeepClone() }).Single();
        Assert.Contains("1.5", c["newValues"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("2", c["originalValues"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("Travel time was included by mistake", (string?)c["reason"]);
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, tec.Id, "correct", wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, TimeCorrected, wo));
        Assert.Equal(1.5m, Total(await TimeAsync(x.Admin, wo), "actualHours")); // the corrected value counts
    }

    [Fact] // MOB-09-AC3: without work_orders.correct 403; a permitted user without a reason (or blank) 422 reason; the value never changes
    public async Task MOB09_AC3_GivenNoPermissionOrNoReason_WhenCorrecting_ThenRefusedAndUnchanged()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-correct-neg");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "crn", x.O.Org.SiteId);
        var noCorrect = await R3bQa.RoleUserAsync(fx, x, "nocor", "work_orders.view", "work_orders.edit");
        var wo = await InProgressAsync(fx, x, tec);
        var entry = await AddTimeOkAsync(tec.Client, wo, 2m);
        var before = await EntryValuesAsync(fx, x.Org, entry);

        await WoQa.RefusedAsync(await CorrectAsync(noCorrect.Client, wo, entry, 1.5m, "Wrong"), HttpStatusCode.Forbidden, null, "no correct permission");
        await WoQa.FieldErrorAsync(await CorrectAsync(x.Admin, wo, entry, 1.5m, null), "reason", "no reason");
        await WoQa.FieldErrorAsync(await CorrectAsync(x.Admin, wo, entry, 1.5m, "   "), "reason", "blank reason");
        await WoQa.FieldErrorAsync(await CorrectAsync(x.Admin, wo, entry, 0m, "Zero"), "hours", "corrected to zero hours");
        Assert.Equal(before, await EntryValuesAsync(fx, x.Org, entry));
        Assert.Equal(0L, await CorrectionRowsAsync(fx, x.Org, entry));
    }

    [Fact] // MOB-09-AC4 / TE3, TE5 on Closed: a correction or new time on a Closed order answers 409 use_addendum; organization B gets 404 on the list
    public async Task MOB09_AC4_GivenClosedOrder_WhenCorrectingOrAdding_ThenUseAddendumAndOrgB404()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-closed");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "cls", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        var entry = await AddTimeOkAsync(tec.Client, wo, 2m);
        await CloseInDbAsync(fx, x.Org, wo);

        await WoQa.RefusedAsync(await CorrectAsync(x.Admin, wo, entry, 1.5m, "Late correction"), HttpStatusCode.Conflict, UseAddendum, "correct on Closed");
        await WoQa.RefusedAsync(await AddTimeAsync(tec.Client, wo, ManualBody(1m)), HttpStatusCode.Conflict, UseAddendum, "add on Closed");
        Assert.Equal(0L, await CorrectionRowsAsync(fx, x.Org, entry));
        Assert.Equal(1L, await TimeRowsAsync(fx, x.Org, wo));

        var other = await WoQa.SetupAsync(fx, "r5a-time-closed-b");
        await WoQa.RefusedAsync(await TimeViewAsync(other.Admin, wo), HttpStatusCode.NotFound, null, "org B correction list");
    }

    [Fact] // MOB-09-AC5 / TE4: the owner asks for a fix with a reason (blank refused); the request is audited and reaches the office; both values stay visible after the office corrects
    public async Task MOB09_AC5_GivenOwnEntry_WhenAskingForFix_ThenRecordedAndOriginalStaysVisible()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-time-askfix");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "ask", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        var entry = await AddTimeOkAsync(tec.Client, wo, 3m);
        var before = await EntryValuesAsync(fx, x.Org, entry);

        await WoQa.FieldErrorAsync(await AskFixAsync(tec.Client, wo, entry, " "), "reason", "blank fix reason");
        await WoQa.OkAsync(await AskFixAsync(tec.Client, wo, entry, "I entered 3 h, it was 2 h"), "ask for a fix");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, TimeFixAsked, wo));
        Assert.Contains("I entered 3 h, it was 2 h", await AuditTextAsync(fx, x.Org, TimeFixAsked, wo), StringComparison.Ordinal);
        Assert.Equal(before, await EntryValuesAsync(fx, x.Org, entry));

        await WoQa.OkAsync(await CorrectAsync(x.Admin, wo, entry, 2m, "As the technician asked"), "office corrects");
        var seen = Entry(await TimeAsync(tec.Client, wo), entry);
        Assert.Equal(3m, (decimal)seen["hours"]!);
        Assert.Contains("2", Items(new JsonObject { ["items"] = seen["corrections"]?.DeepClone() }).Single()["newValues"]!.ToJsonString(), StringComparison.Ordinal);
    }
}
