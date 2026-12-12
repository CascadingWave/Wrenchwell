using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R3, the ONE reminder and digest service (IReminderService through <c>Wrenchwell.Hosting.ReminderJobs</c>): PMS-22 AC1-AC5, PLN-10
/// AC1-AC3/AC5/AC6, CO-4 AC1 (for the new worker), AC3-AC5; Inspections spec 5.2 (reminder_log RL1-RL4) and 7.5; PM spec 7.14; Addendum D13, A7.
/// Assumptions G1-G6 in R3Support; also:
/// N1. Due notices go to the PM's assignee team members who are active and may view scheduling at the PM's site; they arrive as ONE
///     pm_due_digest notification per recipient per site-local day; regulated overdue goes immediately (pm_overdue_regulated, channel
///     immediate) to Supervisors with view at the site and cannot be muted.
/// N2. The dedupe claim is reminder_log (item, threshold, due date, recipient); a sent row carries its notification id; a digest's rows share it.
/// N3. scheduling.reminder.sent is written once per digest or immediate notice, its payload carries the item count, never an address.
/// N4. The service is given a time of day after the digest hour (09:00 site-local, G6); the item ids in reminder_log are the PM instance or cycle
///     (PM items), or the deadline clock row (clock items).
/// Not built here (stated): CO-4 AC2 "stopped after send, before record" (needs a fault between two statements of the worker; deterministic
/// tests only, role rule) - covered in part by the failed-then-retried test; PLN-10 AC6 is the existing inbox isolation (asserted on the new
/// rows below); repeat of an escalation at escalation_repeat_hours (no rule key in the R3 contract).
/// Red until the round exists.
/// </summary>
public sealed class PmReminderTests(TestDatabase fx)
{
    private static DateOnly T => TodayIn(Chicago);

    private static DateTimeOffset NextMorning => Morning(T.AddDays(1));

    /// <summary>A team of the given users and an active non-regulated PM due in <paramref name="days"/> days assigned to it, generated now.</summary>
    private async Task<Guid> TeamPmAsync(R2Pm.Ctx c, Guid team, int days = 10)
    {
        var view = await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(days)), lead: 14, team: team));
        return R1b.Id(view);
    }

    private static JsonObject[] SentTo(IEnumerable<JsonObject> rows, Guid user) =>
        [.. rows.Where(r => S(r, "recipient_user_id") == user.ToString() && S(r, "state") == "sent")];

    /// <summary>No address-shaped text and none of the given addresses in <paramref name="text"/> (<paramref name="what"/> names it in the failure).</summary>
    private static void NoAddress(string text, string what, params string[] emails)
    {
        var hit = EmailPattern.Match(text);
        Assert.False(hit.Success, $"{what}: an address-shaped value reached it: {hit.Value}");
        foreach (var e in emails) Assert.DoesNotContain(e, text, StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ PMS-22 AC1 / PLN-10 AC1 once per key

    [Fact] // PMS-22-AC1 / PLN-10-AC1 / RL1-RL2: the reminder job runs twice the same morning: each team member has ONE sent reminder row (digest, today's site-local day) and ONE pm_due_digest notification; scheduling.reminder.sent once per digest, no address in the payload
    public async Task PMS22_AC1_GivenJobRunTwice_WhenThresholdCrossed_ThenOneReminderPerRecipient()
    {
        var c = await CtxAsync(fx, "r4r3-rem-once");
        var t1 = await R2Pm.UserAsync(fx, c, "TEC", "remonce1", c.Site);
        var t2 = await R2Pm.UserAsync(fx, c, "TEC", "remonce2", c.Site);
        var pm = await TeamPmAsync(c, await Rb.TeamAsync(c.Admin, "PM crew", c.Site, t1.Id, t2.Id));
        await SweepAsync(c.Org);

        await RemindAsync(c.Org, NextMorning);
        await RemindAsync(c.Org, NextMorning.AddMinutes(20));

        var rows = await PmReminderRowsAsync(fx, c.Org, pm);
        foreach (var u in new[] { t1, t2 })
        {
            var mine = Assert.Single(SentTo(rows, u.Id));
            Assert.Equal("digest", S(mine, "channel"));
            Assert.Equal(T.AddDays(1), D(mine, "local_day"));
            Assert.NotNull(mine["notification_id"]);
            Assert.Single(await NotificationsAsync(fx, c.Org, u.Id, "pm_due_digest"));
        }

        Assert.Equal(rows.Length, rows.Select(r => $"{S(r, "item_id")}|{S(r, "threshold")}|{S(r, "due_local_date")}|{S(r, "recipient_user_id")}").Distinct().Count());
        var (count, text) = await ReminderAuditAsync(fx, c.Org);
        Assert.Equal(rows.Where(r => S(r, "state") == "sent").Select(r => S(r, "notification_id")).Distinct().LongCount(), count);
        NoAddress(text, "reminder audit", t1.Email, t2.Email);
    }

    // ============================================================================ PLN-10 AC2 digest

    [Fact] // PLN-10-AC2 / D13: two PMs coming due for the same technician: ONE pm_due_digest notification that day carrying both items (both reminder rows point at it); the audit row of that digest states 2 items
    public async Task PLN10_AC2_GivenTwoItemsSameRecipient_WhenDigestBuilt_ThenOneNotificationListingBoth()
    {
        var c = await CtxAsync(fx, "r4r3-rem-digest");
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "remdigest", c.Site);
        var team = await Rb.TeamAsync(c.Admin, "PM crew", c.Site, tech.Id);
        var pm1 = await TeamPmAsync(c, team, 10);
        var pm2 = await TeamPmAsync(c, team, 12);
        await SweepAsync(c.Org);

        await RemindAsync(c.Org, NextMorning);

        var notice = Assert.Single(await NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest"));
        var mine = SentTo([.. await PmReminderRowsAsync(fx, c.Org, pm1), .. await PmReminderRowsAsync(fx, c.Org, pm2)], tech.Id);
        Assert.Equal(2, mine.Length);
        Assert.All(mine, r => Assert.Equal(S(notice, "id"), S(r, "notification_id")));
        var (count, text) = await ReminderAuditAsync(fx, c.Org);
        Assert.Equal(1L, count);
        Assert.Matches(new Regex(@"(?<![\w.-])2(?![\w.-])"), text);
    }

    // ============================================================================ PMS-22 AC3 completed item stops

    [Fact] // PMS-22-AC3 / Inspections 7.5 suppression: a PM whose order was completed sends nothing; another PM of the same team still reminds (control)
    public async Task PMS22_AC3_GivenCompletedItem_WhenJobRuns_ThenNoReminderForIt()
    {
        var c = await CtxAsync(fx, "r4r3-rem-completed");
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "remdone", c.Site);
        var team = await Rb.TeamAsync(c.Admin, "PM crew", c.Site, tech.Id);
        var done = await TeamPmAsync(c, team, 10);
        var live = await TeamPmAsync(c, team, 11);
        await SweepAsync(c.Org);
        await CompleteOkAsync(c.Admin, Gid(Assert.Single(await OrdersAsync(fx, c.Org, done)), "id"));

        await RemindAsync(c.Org, NextMorning);

        Assert.Empty(SentTo(await PmReminderRowsAsync(fx, c.Org, done), tech.Id));
        Assert.Single(SentTo(await PmReminderRowsAsync(fx, c.Org, live), tech.Id));
    }

    // ============================================================================ PLN-10 AC3 / PMS-22 AC5 regulated overdue

    [Fact] // PLN-10-AC3 / PMS-22-AC5 / WRQ-09: a regulated PM overdue; a Supervisor who muted both PM types still gets the immediate pm_overdue_regulated notice in-app (unread, the bell), channel immediate; a second run that day adds nothing
    public async Task PLN10_AC3_GivenRegulatedOverdueAndMutedSupervisor_WhenJobRuns_ThenImmediateUnmutableNotice()
    {
        var c = await CtxAsync(fx, "r4r3-rem-regoverdue");
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "remregsup", c.Site);
        await R1b.OkAsync(await MuteAsync(sup.Client, "pm_due_digest", "pm_overdue_regulated"), "mute PM notices");
        var due = T.AddDays(-3);
        var pm = R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14, regulated: true)));
        await BackdateAsync(fx, pm, due, due.AddDays(-40));
        await SweepAsync(c.Org);

        await RemindAsync(c.Org, NextMorning);
        await RemindAsync(c.Org, NextMorning.AddHours(1));

        var notice = Assert.Single(await NotificationsAsync(fx, c.Org, sup.Id, "pm_overdue_regulated"));
        Assert.Null(notice["read_at"]); // delivered in-app despite the preference
        var mine = Assert.Single(SentTo(await PmReminderRowsAsync(fx, c.Org, pm), sup.Id));
        Assert.Equal("immediate", S(mine, "channel"));
    }

    // ============================================================================ PMS-22 AC4 / PLN-10 AC5 / CO-4 AC4 recipients and logs

    [Fact] // PMS-22-AC4 / PLN-10-AC5 / CO-4-AC4 / CSE-17: team of an active member, a deactivated member and a member without view at the PM's site: only the active member is reminded; no log line of the run and no audit payload carries an address
    public async Task PMS22_AC4_GivenInactiveAndOutOfSiteMembers_WhenJobRuns_ThenDroppedAndNoAddressLogged()
    {
        var c = await CtxAsync(fx, "r4r3-rem-recipients");
        var active = await R2Pm.UserAsync(fx, c, "TEC", "remactive", c.Site);
        var gone = await R2Pm.UserAsync(fx, c, "TEC", "remgone", c.Site);
        var away = await R2Pm.UserAsync(fx, c, "TEC", "remaway", c.Site2);
        var pm = await TeamPmAsync(c, await Rb.TeamAsync(c.Admin, "PM crew", c.Site, active.Id, gone.Id, away.Id));
        await SweepAsync(c.Org);
        await DeactivateAsync(c.Admin, gone.Id);
        Logs.Lines.Clear();

        await RemindAsync(c.Org, NextMorning);

        var rows = await PmReminderRowsAsync(fx, c.Org, pm);
        Assert.Single(SentTo(rows, active.Id));
        Assert.Empty(SentTo(rows, gone.Id));
        Assert.Empty(SentTo(rows, away.Id));
        Assert.Empty(await NotificationsAsync(fx, c.Org, gone.Id, "pm_due_digest"));
        Assert.Empty(await NotificationsAsync(fx, c.Org, away.Id, "pm_due_digest"));
        NoAddress(Logs.Text, "reminder run logs", active.Email, gone.Email, away.Email);
        NoAddress((await ReminderAuditAsync(fx, c.Org)).Text, "reminder audit", active.Email);
    }

    // ============================================================================ CO-4 AC3 two workers

    [Fact] // CO-4-AC3 / PLN-10-AC1: two reminder runs of the same organization at the same moment: each reminder is claimed once (one row per key, one notification per recipient)
    public async Task CO4_AC3_GivenTwoConcurrentRuns_WhenBothClaim_ThenEachReminderOnce()
    {
        var c = await CtxAsync(fx, "r4r3-rem-concurrent");
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "remtwo", c.Site);
        var pm = await TeamPmAsync(c, await Rb.TeamAsync(c.Admin, "PM crew", c.Site, tech.Id));
        await SweepAsync(c.Org);

        await RemindConcurrentlyAsync(c.Org, NextMorning);

        var rows = await PmReminderRowsAsync(fx, c.Org, pm);
        Assert.Single(SentTo(rows, tech.Id));
        var allMine = rows.Where(r => S(r, "recipient_user_id") == tech.Id.ToString()).ToArray();
        Assert.Single(allMine);
        Assert.Single(await NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest"));
    }

    // ============================================================================ CO-4 AC1 (new worker) failed send, then retry

    [Fact] // CO-4-AC1 / RL3 / CSE-17: the notifier fails with a reply that contains an address: the row ends failed with a code only (no address, no reply text) and no log line carries the address; the next normal run retries it once and it ends sent with one notification
    public async Task CO4_AC1_GivenNotifierFailsWithAddress_WhenJobRunsThenRetries_ThenFailedCodeOnlyThenSentOnce()
    {
        var c = await CtxAsync(fx, "r4r3-rem-failed");
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "remfail", c.Site);
        var pm = await TeamPmAsync(c, await Rb.TeamAsync(c.Admin, "PM crew", c.Site, tech.Id));
        await SweepAsync(c.Org);
        Logs.Lines.Clear();

        await RemindAsync(c.Org, NextMorning, failing: true);

        var mine = (await PmReminderRowsAsync(fx, c.Org, pm)).Where(r => S(r, "recipient_user_id") == tech.Id.ToString()).ToArray();
        var failed = Assert.Single(mine);
        Assert.Equal("failed", S(failed, "state"));
        var code = S(failed, "failure_code");
        Assert.False(string.IsNullOrWhiteSpace(code));
        Assert.DoesNotContain("@", code!, StringComparison.Ordinal);
        Assert.DoesNotContain("550", code!, StringComparison.Ordinal);
        Assert.DoesNotContain(VictimAddress, Logs.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Recipient address rejected", Logs.Text, StringComparison.OrdinalIgnoreCase);
        NoAddress(Logs.Text, "failed run logs", tech.Email);
        Assert.Empty(await NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest"));

        await RemindAsync(c.Org, NextMorning.AddHours(1));

        Assert.Single(SentTo(await PmReminderRowsAsync(fx, c.Org, pm), tech.Id));
        Assert.Single(await NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest"));
    }

    // ============================================================================ CO-4 AC5 tenant isolation

    [Fact] // CO-4-AC5 / PLN-10-AC6: a run for organization A claims and sends only A's reminders (B has none until its own run); a B user asking for A's notification id answers 404
    public async Task CO4_AC5_GivenTwoOrganizations_WhenRunForA_ThenOnlyAClaimedAndBCannotReadA()
    {
        var a = await CtxAsync(fx, "r4r3-rem-iso-a");
        var b = await CtxAsync(fx, "r4r3-rem-iso-b");
        var aTech = await R2Pm.UserAsync(fx, a, "TEC", "remisoa", a.Site);
        var bTech = await R2Pm.UserAsync(fx, b, "TEC", "remisob", b.Site);
        await TeamPmAsync(a, await Rb.TeamAsync(a.Admin, "PM crew", a.Site, aTech.Id));
        await TeamPmAsync(b, await Rb.TeamAsync(b.Admin, "PM crew", b.Site, bTech.Id));
        await SweepAsync(a.Org);
        await SweepAsync(b.Org);

        await RemindAsync(a.Org, NextMorning);

        Assert.True(await fx.CountAsync(a.Org, "SELECT count(*) FROM app.reminder_log") > 0);
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.reminder_log"));
        var aNotice = Assert.Single(await NotificationsAsync(fx, a.Org, aTech.Id, "pm_due_digest"));
        await R2Pm.NotFoundAsync(await bTech.Client.GetAsync($"/api/v1/notifications/{S(aNotice, "id")}"), "B reads A's notification");

        await RemindAsync(b.Org, NextMorning);

        Assert.True(await fx.CountAsync(b.Org, "SELECT count(*) FROM app.reminder_log") > 0);
        Assert.Single(await NotificationsAsync(fx, b.Org, bTech.Id, "pm_due_digest"));
    }

    // ============================================================================ PMS-22 AC2 catch-up

    [Fact] // PMS-22-AC2 / Inspections 7.5 catch-up: a regulated PM whose hard maximum is 4 days after the run day (the 30- and 14-day warnings were missed during downtime): each recipient gets ONE warning for the most urgent crossed threshold (7), none for the older ones; a second run adds nothing
    public async Task PMS22_AC2_GivenMissedThresholds_WhenJobRestarts_ThenOneCatchUpForMostUrgent()
    {
        var c = await CtxAsync(fx, "r4r3-rem-catchup");
        var pm = R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(40)), lead: 14, regulated: true)));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pm_instance SET hard_max_due_local_date = @d WHERE pm_schedule_id = @p", ("d", T.AddDays(5)), ("p", pm));

        await RemindAsync(c.Org, NextMorning);
        var first = (await PmReminderRowsAsync(fx, c.Org, pm)).Where(r => S(r, "state") == "sent").ToArray();
        await RemindAsync(c.Org, NextMorning.AddHours(2));
        var second = (await PmReminderRowsAsync(fx, c.Org, pm)).Where(r => S(r, "state") == "sent").ToArray();

        Assert.NotEmpty(first);
        foreach (var byUser in first.GroupBy(r => S(r, "recipient_user_id")))
        {
            var one = Assert.Single(byUser);
            Assert.Matches(new Regex(@"(^|\D)7$"), S(one, "threshold")!);
        }

        Assert.Equal(first.Length, second.Length);
    }

    // ============================================================================ deadline clock warnings through the same service

    [Fact] // PMS-22 / D13 (one service): a deadline clock due in 5 days (warn lead days 14, 7, 3, 1) is reminded through reminder_log with item_type clock: one sent row per recipient for the most urgent crossed threshold; a second run adds nothing
    public async Task PMS22_Clock_GivenClockInsideWarnLead_WhenJobRunsTwice_ThenOneClockWarningPerRecipient()
    {
        var c = await CtxAsync(fx, "r4r3-rem-clock");
        var (wo, _) = await WoQa.OrderInAsync(fx, c.X, "approved");
        var template = R1b.Id(await R1b.TemplateAsync(c.Admin, R1b.ClockVersion(length: 5, effectiveFrom: T)));
        var clock = R1b.Id(await R1b.StartClockOkAsync(c.Admin, wo, template, DateTimeOffset.UtcNow));

        await RemindAsync(c.Org, NextMorning);
        await RemindAsync(c.Org, NextMorning.AddHours(1));

        var rows = await ReminderRowsAsync(fx, c.Org, clock);
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal("clock", S(r, "item_type")));
        foreach (var byUser in rows.Where(r => S(r, "state") == "sent").GroupBy(r => S(r, "recipient_user_id"))) Assert.Single(byUser);
        Assert.Contains(rows, r => S(r, "state") == "sent");
    }
}
