using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1b (QA, red first): hour-based clocks PEN-02 (AC1 to AC3, AC5 to AC8) through the API, the HourClockJobs Worker job and the database.
/// Each test builds its own organization on the mutable-clock host at the entry's instant (R9Clk K1). Synthetic data. Red until R1b: the
/// template refuses unit hours (422), the read model has no dueAt, HourClockJobs does not exist.
/// QA readings (stated): warnings and escalation are claimed in app.reminder_log (item_type clock_hours_warning / clock_escalation, item_id =
/// the clock, one row per threshold and recipient, the ReminderService claim pattern); "sent once" = no (threshold, recipient) pair twice and
/// no new row on a replay.
/// </summary>
public sealed class ClockHourTests(TestDatabase fx)
{
    private static async Task<(R9Calc.Ctx X, Guid Wo, Guid Template)> HourSetupAsync(TestDatabase fx, string key, DateTimeOffset now, int length = 10,
        int[]? warn = null, int[]? escalation = null, Guid? escalationRole = null, int? extensionCapDays = null)
    {
        var x = await CtxAsync(fx, key, now);
        var role = escalationRole;
        var t = await TemplateAsync(x.AdminA, Version(length, unit: "hours", warnLeadHours: warn, escalationHours: escalation, escalationRoleId: role,
            extensionMaxCount: extensionCapDays is null ? 0 : 2, extensionCapDays: extensionCapDays));
        return (x, await OrderAsync(fx, x), R1b.Id(t));
    }

    private Task<long> ReminderRowsAsync(Guid org, Guid clock, string itemType) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.reminder_log WHERE item_id = @c AND item_type = @t", ("c", clock), ("t", itemType));

    private Task<long> ReminderDistinctAsync(Guid org, Guid clock, string itemType, string what) =>
        fx.CountAsync(org, $"SELECT count(DISTINCT {what}) FROM app.reminder_log WHERE item_id = @c AND item_type = @t", ("c", clock), ("t", itemType));

    // ============================================================================ AC1 / AC2: the source acceptance across both clock changes

    [Fact] // PEN-02-AC1: 10 hours from 2027-11-06 23:00 CDT (04:00Z) is due 2027-11-07T14:00:00Z, shown "2027-11-07 08:00 CST" (not 09:00); due_local_date 2027-11-07; the explanation names the zone change
    public async Task PEN02_AC1_GivenTenHourClockBeforeAutumnChange_WhenStarted_ThenDueEightCstAndLocalDate()
    {
        var (x, wo, t) = await HourSetupAsync(fx, "h-ac1", Utc(2027, 11, 7, 4, 5));
        var view = await StartOkAsync(x.AdminA, wo, t, Utc(2027, 11, 7, 4));

        Assert.Equal(Utc(2027, 11, 7, 14), Instant(view["dueAt"]));
        Assert.Equal("2027-11-07 08:00 CST", (string?)view["dueLocal"]);
        Assert.Equal(D(2027, 11, 7), LocalDate(view["dueLocalDate"]));
        Assert.Equal(Chicago, (string?)view["siteTzId"]);
        Assert.Equal(35700L, (long)view["remainingSeconds"]!); // 10 h minus the 5 minutes the clock has run at the pinned "now"
        var expl = string.Join(" | ", view["explanation"]!.AsArray().Select(n => (string?)n));
        Assert.Contains("CDT", expl, StringComparison.Ordinal);
        Assert.Contains("CST", expl, StringComparison.Ordinal);
        Assert.DoesNotContain("09:00", expl, StringComparison.Ordinal);

        var row = await ClockRowAsync(fx, x.Org, R1b.Id(view));
        Assert.Equal(Utc(2027, 11, 7, 14), Instant(row["due_at"]));
        Assert.Equal("2027-11-07", (string?)row["due_local_date"]);
        var panel = await DeadlineAsync(x.AdminA, wo, R1b.Id(view)); // the work-order clock panel carries the same instant
        Assert.Equal("2027-11-07 08:00 CST", (string?)panel["dueLocal"]);
    }

    [Fact] // PEN-02-AC2: 10 hours from 2027-03-13 23:00 CST (05:00Z) is due 2027-03-14T15:00:00Z, shown "2027-03-14 10:00 CDT" (not 09:00), exactly 10 real hours
    public async Task PEN02_AC2_GivenTenHourClockBeforeSpringChange_WhenStarted_ThenDueTenCdt()
    {
        var (x, wo, t) = await HourSetupAsync(fx, "h-ac2", Utc(2027, 3, 14, 5, 1));
        var view = await StartOkAsync(x.AdminA, wo, t, Utc(2027, 3, 14, 5));

        Assert.Equal(Utc(2027, 3, 14, 15), Instant(view["dueAt"]));
        Assert.Equal("2027-03-14 10:00 CDT", (string?)view["dueLocal"]);
        Assert.Equal(TimeSpan.FromHours(10), Instant(view["dueAt"]) - Instant(view["startedAt"]));
        Assert.Equal(D(2027, 3, 14), LocalDate(view["dueLocalDate"]));
    }

    // ============================================================================ AC3: warning, breach and escalation in hours, each once

    [Fact] // PEN-02-AC3: warn {4,1}, escalation {2}: the hour job at 20:02Z sends the 4-hour warning, 20:07Z nothing new, 23:03Z the 1-hour warning, 00:01Z the breach once, escalation to the escalation role from 02:00Z; due_local_date stays 2027-06-01
    public async Task PEN02_AC3_GivenHourClock_WhenHourJobRunsThroughTheDay_ThenEachWarningBreachAndEscalationOnce()
    {
        var x = await CtxAsync(fx, "h-ac3", Utc(2027, 6, 1, 14, 1));
        var (supervisor, _) = await UserAsync(fx, x, BaselineRoles.Supervisor, "esc", x.South);
        var supRole = await fx.RoleIdAsync(x.Org, BaselineRoles.Supervisor);
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(10, unit: "hours", warnLeadHours: [4, 1], escalationHours: [2], escalationRoleId: supRole)));
        var wo = await OrderAsync(fx, x);
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 6, 1, 14)));
        Assert.Equal(Utc(2027, 6, 2, 0), Instant((await InstanceAsync(x.AdminA, clock))["dueAt"]));

        await HourJobAsync(x.Org, Utc(2027, 6, 1, 19, 59)); // before the first lead: nothing
        Assert.Equal(0L, await ReminderRowsAsync(x.Org, clock, "clock_hours_warning"));

        await HourJobAsync(x.Org, Utc(2027, 6, 1, 20, 2));
        var first = await ReminderRowsAsync(x.Org, clock, "clock_hours_warning");
        Assert.True(first > 0, "the 4-hour warning is claimed for the site's recipients");
        Assert.Equal(1L, await ReminderDistinctAsync(x.Org, clock, "clock_hours_warning", "threshold"));

        await HourJobAsync(x.Org, Utc(2027, 6, 1, 20, 7)); // the replay finds the claims
        Assert.Equal(first, await ReminderRowsAsync(x.Org, clock, "clock_hours_warning"));

        await HourJobAsync(x.Org, Utc(2027, 6, 1, 23, 3));
        Assert.Equal(2L, await ReminderDistinctAsync(x.Org, clock, "clock_hours_warning", "threshold"));
        Assert.Equal(await ReminderDistinctAsync(x.Org, clock, "clock_hours_warning", "(threshold, recipient_user_id)"), await ReminderRowsAsync(x.Org, clock, "clock_hours_warning"));
        Assert.Equal(0L, await AuditAsync(Breached));

        await HourJobAsync(x.Org, Utc(2027, 6, 2, 0, 1));
        Assert.Equal(1L, await AuditAsync(Breached));
        Assert.Equal("breached", (string?)(await InstanceAsync(x.AdminA, clock))["status"]);
        await HourJobAsync(x.Org, Utc(2027, 6, 2, 0, 6));
        Assert.Equal(1L, await AuditAsync(Breached));

        await HourJobAsync(x.Org, Utc(2027, 6, 2, 1, 59));
        Assert.Equal(0L, await ReminderRowsAsync(x.Org, clock, "clock_escalation"));
        await HourJobAsync(x.Org, Utc(2027, 6, 2, 2, 1));
        var esc = await ReminderRowsAsync(x.Org, clock, "clock_escalation");
        Assert.True(esc > 0, "the escalation notice is claimed for the escalation role");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.reminder_log WHERE item_id = @c AND item_type = 'clock_escalation' AND recipient_user_id = @u", ("c", clock), ("u", supervisor)));
        await HourJobAsync(x.Org, Utc(2027, 6, 2, 2, 8));
        Assert.Equal(esc, await ReminderRowsAsync(x.Org, clock, "clock_escalation"));

        Assert.Equal("2027-06-01", (string?)(await ClockRowAsync(fx, x.Org, clock))["due_local_date"]);

        Task<long> AuditAsync(string action) => ClockAuditAsync(fx, x.Org, action, clock);
    }

    // ============================================================================ AC5: tenant and site isolation

    [Fact] // PEN-02-AC5: a user of organization B and an administrator of A limited to Main Plant read A's South hour clock: 404 with the unknown-id body, no row in their list; the owners read their own clocks (negative control)
    public async Task PEN02_AC5_GivenStrangers_WhenReadingHourClock_Then404AndOwnersRead()
    {
        var (a, woA, tA) = await HourSetupAsync(fx, "h-ac5a", Utc(2027, 6, 1, 14, 1));
        var clockA = R1b.Id(await StartOkAsync(a.AdminA, woA, tA, Utc(2027, 6, 1, 14)));
        var (b, woB, tB) = await HourSetupAsync(fx, "h-ac5b", Utc(2027, 6, 1, 14, 1));
        var clockB = R1b.Id(await StartOkAsync(b.AdminA, woB, tB, Utc(2027, 6, 1, 14)));

        foreach (var (who, c) in new[] { ("org B", b.AdminA), ("out of site", a.OutOfSite) })
        {
            var unknown = await UnknownClockBodyAsync(c);
            Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await c.GetAsync($"{Instances}/{clockA}"), $"{who} reads A's clock"));
            Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"{Wo}/{woA}/clocks")).StatusCode);
            Assert.DoesNotContain(await InstancesAsync(c), i => R9Calc.G(i, "id") == clockA);
        }

        Assert.Equal(clockA, R1b.Id(await InstanceAsync(a.AdminA, clockA))); // NC: owners read
        Assert.Equal(clockB, R1b.Id(await InstanceAsync(b.AdminA, clockB)));
        Assert.Contains(await InstancesAsync(a.AdminA), i => R9Calc.G(i, "id") == clockA);
    }

    // ============================================================================ AC6: audit in the same transaction

    [Fact] // PEN-02-AC6: workorders.clock.started carries due_at, site_tz_id and the template version; with the audit insert forced to fail the clock row is not stored
    public async Task PEN02_AC6_GivenHourClockStart_WhenCommitted_ThenAuditCarriesInstantAndFailingAuditStoresNothing()
    {
        var (x, wo, t) = await HourSetupAsync(fx, "h-ac6", Utc(2027, 6, 1, 14, 1));
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 6, 1, 14)));
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Started, clock));
        var text = await ClockAuditTextAsync(fx, x.Org, Started, clock);
        Assert.Contains("due_at", text, StringComparison.Ordinal);
        Assert.Contains("2027-06-02T00:00:00", text, StringComparison.Ordinal);
        Assert.Contains("site_tz_id", text, StringComparison.Ordinal);
        Assert.Contains(Chicago, text, StringComparison.Ordinal);

        var wo2 = await OrderAsync(fx, x);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, Started, () => R1b.StartClockAsync(x.AdminA, wo2, t, Utc(2027, 6, 1, 14)));
        Assert.False(res.IsSuccessStatusCode, $"the start fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await R1b.DeadlineRowsAsync(fx, x.Org, wo2));
    }

    // ============================================================================ AC7: extension of an hour clock (cap in real hours)

    [Fact] // PEN-02-AC7: cap 1 day = 24 real hours after the original due: 20 hours later is approved by another person; 30 hours later is refused 422; the requester approving their own request is refused 403
    public async Task PEN02_AC7_GivenHourClockWithOneDayCap_WhenExtended_ThenWithin24HoursOnlyAndNeverSelfApproved()
    {
        var (x, wo, t) = await HourSetupAsync(fx, "h-ac7", Utc(2027, 6, 1, 14, 1), extensionCapDays: 1);
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 6, 1, 14)));
        Now = Utc(2027, 6, 1, 18);

        var first = await R9Calc.OkAsync(await ExtendAtAsync(x.AdminA, wo, clock, Utc(2027, 6, 2, 20), "Fire watch crew delayed by the permit office"), "request 20 h");
        var ext = R1b.Id(R1b.Items(first, "extensions").Single(e => (string?)e["status"] == "requested"));
        await R9Calc.RefusedAsync(await R1b.DecideAsync(x.AdminA, wo, clock, ext, approve: true), 403, null, null, "requester approves own request");
        await R9Calc.OkAsync(await R1b.DecideAsync(x.AdminB, wo, clock, ext, approve: true), "another administrator approves");
        Assert.Equal(Utc(2027, 6, 2, 20), Instant((await InstanceAsync(x.AdminA, clock))["dueAt"]));

        await R9Calc.RefusedAsync(await ExtendAtAsync(x.AdminA, wo, clock, Utc(2027, 6, 3, 6), "Second delay on the same permit"), 422, null,
            "The new due time is more than 24 hours after the original", "30 hours after the original due");
        Assert.Equal(Utc(2027, 6, 2, 20), Instant((await InstanceAsync(x.AdminA, clock))["dueAt"]));
    }

    // ============================================================================ AC8: two workers on one breach

    [Fact] // PEN-02-AC8: two HourClockJobs instances reach a clock past its due instant at once: exactly one workorders.clock.breached row; the loser skips
    public async Task PEN02_AC8_GivenTwoWorkers_WhenBothBreach_ThenOneBreachedRow()
    {
        var (x, wo, t) = await HourSetupAsync(fx, "h-ac8", Utc(2027, 6, 1, 14, 1));
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 6, 1, 14)));
        await HourJobAsync(x.Org, Utc(2027, 6, 2, 0, 1), times: 2);
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Breached, clock));
        Assert.Equal("breached", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        await HourJobAsync(x.Org, Utc(2027, 6, 2, 0, 2), times: 2);
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Breached, clock));
    }

    [Fact] // PEN-02 / spec 4 ("the existing daily breach job skips paused and hour clocks"): the daily day-clock job at 2027-06-02 01:00 CDT (local today after the due's local date 06-01) leaves the hour clock to the hour job, which breaches it once
    public async Task PEN02_GivenHourClockPastDue_WhenDailyJobRuns_ThenOnlyTheHourJobBreaches()
    {
        var (x, wo, t) = await HourSetupAsync(fx, "h-daily", Utc(2027, 6, 1, 14, 1));
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 6, 1, 14)));
        await DailyBreachAsync(x.Org, Utc(2027, 6, 2, 6));
        Assert.Equal(0L, await ClockAuditAsync(fx, x.Org, Breached, clock));
        Assert.Equal("running", (string?)(await ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        await HourJobAsync(x.Org, Utc(2027, 6, 2, 6));
        Assert.Equal(1L, await ClockAuditAsync(fx, x.Org, Breached, clock));
    }
}
