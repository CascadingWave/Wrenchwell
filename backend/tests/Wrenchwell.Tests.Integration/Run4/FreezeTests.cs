using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R6a;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R6a, the frozen week and break-ins (PLN-04 AC1-AC6), the PLN-14 AC3 and PLN-10 AC4 closes (Functional Spec Planning v1 sections 4.2,
/// 6.1 FZ1-FZ5, 6.3 SC4, 7.7, 7.10, 7.11, 7.12, 10, 11, 13 E3/E17/E21; forks K100, K105, K106). Assumptions P1-P10 in R6aSupport. Also:
/// F1. Every test owns its organization (G1: the freeze job and the PM sweep act on the whole organization).
/// F2. The frozen week W is a Monday at least 21 days ahead, frozen by the job running at its freeze moment + 1 h on the shifted clock; API calls
///     run at the real now, so a break-in is decided by the week's state (Frozen) and the snapshot, never by comparing the real clock.
/// F3. "Supervisors are notified once per break-in": a Supervisor of the site receives exactly one schedule_break_in per break-in order.
/// F4. Reactive is the order's own fact (work_order.planned_work false; spec 7.7 "a separate work order type fact"); the breakin audit payload
///     carries a reactive flag (spec 10) whose value is checked through the payload text ("reactive": true/false).
/// F5. KPI facts (K106) are read from GET /scheduling/pm/cycles: frozenScheduleFlag, rescheduleCount (moves of an already scheduled order,
///     the first scheduling not counted), lastRescheduleReason (the code or text of the newest reschedule).
/// Red until the round exists.
/// </summary>
public sealed class FreezeTests(TestDatabase fx)
{
    private static string Key(string t) => $"r4r6a-frz-{t}";

    private static bool ReactiveIn(string auditText, bool expected) =>
        auditText.Replace(" ", string.Empty, StringComparison.Ordinal).Contains($"\"reactive\":{(expected ? "true" : "false")}", StringComparison.Ordinal);

    // ============================================================================ PLN-04 AC5 no rule

    [Fact] // PLN-04-AC5 second half / spec 7.7 / K105: a site with no freeze rule: the job writes no freeze rows, GET freeze says so (no rule, no next freeze moment, no weeks), an order scheduled into next week sets no break-in flag and no breakin audit, and IScheduleFreezePoint answers null
    public async Task PLN04_AC5_GivenNoRule_WhenJobRunsAndOrderScheduled_ThenNoRowsNoFlagsAndNullFreezePoint()
    {
        var c = await CtxAsync(fx, Key("norule"));
        var w = FutureMonday();
        await FreezeJobAsync(c.Org, FreezeAt(w).AddHours(1));
        var wo = await OrderAsync(c, 2m);

        await ScheduleOkAsync(c.Admin, wo, At(w.AddDays(1), 9));

        Assert.Equal(0L, await FreezeRowCountAsync(fx, c.Org, c.Site));
        var view = await FreezeViewOkAsync(c.Admin, c.Site);
        Assert.True(view["rule"] is null, $"no rule configured: {view.ToJsonString()}");
        Assert.True(view["nextFreezeAt"] is null && view["nextFreeze"] is null, $"no next freeze moment: {view.ToJsonString()}");
        Assert.Empty(R1b.Items(view, "weeks"));
        Assert.True((bool?)(await OrderRowAsync(fx, c.Org, wo))["broke_into_schedule"] is null or false, "no break-in flag without a rule");
        Assert.Equal(0L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeBreakIn, wo));
        Assert.Null(await FreezePointAsync(fx, c.Org, c.Site, w));
    }

    // ============================================================================ FZ1 / FZ2 the job (Chicago and Auckland, DST-correct)

    [Fact] // FZ1 / FZ2 / K105: with a site rule the job creates the week's row and freezes it at freeze_at (Thursday before 15:00 Chicago): state frozen, frozen_by_kind system, freeze_at exact, zone and rule snapshot; the snapshot holds the order already scheduled in the week (and not an order of another week); scheduling.schedulefreeze.frozen once by the system job; IScheduleFreezePoint answers freeze_at; GET freeze shows the rule, the week Frozen and the snapshot count
    public async Task FZ2_GivenChicagoRule_WhenJobPassesFreezeMoment_ThenFrozenWithSnapshotAuditAndFreezePoint()
    {
        var c = await CtxAsync(fx, Key("chicago"));
        var w = FutureMonday();
        var inWeek = await OrderAsync(c, 2m);
        var later = await OrderAsync(c, 2m);
        await ScheduleOkAsync(c.Admin, inWeek, At(w.AddDays(1), 9));
        await ScheduleOkAsync(c.Admin, later, At(w.AddDays(8), 9));

        var row = await FrozenWeekAsync(fx, c.Org, c.Site, w);

        var id = Guid.Parse((string)row["id"]!);
        Assert.Equal(FreezeAt(w), Instant(row["freeze_at"]));
        Assert.Equal("system", S(row, "frozen_by_kind"));
        Assert.Equal(Chicago, S(row, "site_tz_id"));
        Assert.NotNull(row["rule_snapshot"]);
        var snapshot = await SnapshotAsync(fx, c.Org, id);
        Assert.Contains(inWeek, snapshot);
        Assert.DoesNotContain(later, snapshot);
        Assert.Equal(1L, await FreezeAuditAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeFrozen, id));
        Assert.Equal(1L, await FreezeAuditByKindAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeFrozen, id, R3Pm.SystemJobKind));
        Assert.Equal(FreezeAt(w), await FreezePointAsync(fx, c.Org, c.Site, w));

        var view = await FreezeViewOkAsync(c.Admin, c.Site);
        Assert.NotNull(view["rule"]);
        var week = R1b.Items(view, "weeks").FirstOrDefault(x => ((string?)x["weekStart"])?.StartsWith(Day(w), StringComparison.Ordinal) == true);
        Assert.True(week is not null, $"the week is listed: {view.ToJsonString()}");
        Assert.Equal("frozen", ((string?)week!["state"])?.ToLowerInvariant());
        Assert.Equal(snapshot.Length, (int?)week["snapshotCount"]);
    }

    [Fact] // FZ2 / spec 2.4 / K105: the freeze moment follows the site zone across DST: Chicago in winter (CST) and after spring-forward (CDT), Auckland in standard time (April) and in daylight time (December) - each equal to 15:00 site-local on the Thursday before, never a fixed UTC hour
    public async Task FZ2_GivenDstWeeks_WhenFrozen_ThenFreezeAtIsSiteLocalFifteenHundred()
    {
        var c = await CtxAsync(fx, Key("dst"));
        await R1b.SetSiteZoneSqlAsync(fx, c.Site2, Auckland);
        await EnableFreezeAsync(fx, c.Org, c.Site);
        await EnableFreezeAsync(fx, c.Org, c.Site2);
        var spring = R3Pm.SpringForwardAfter(Today());
        var chicagoSummer = NextWeekday(spring.AddDays(1), DayOfWeek.Monday).AddDays(7); // its Thursday-before is after spring-forward
        var chicagoWinter = NextWeekday(new DateOnly(Today().Year, 12, 1), DayOfWeek.Monday);
        if (chicagoWinter <= Today().AddDays(7)) chicagoWinter = NextWeekday(new DateOnly(Today().Year + 1, 12, 1), DayOfWeek.Monday);
        var nzStandard = NextWeekday(new DateOnly(spring.Year, 4, 20), DayOfWeek.Monday);
        var nzDaylight = NextWeekday(new DateOnly(spring.Year, 12, 1), DayOfWeek.Monday);

        foreach (var (site, zone, week) in new[] { (c.Site, Chicago, chicagoWinter), (c.Site, Chicago, chicagoSummer), (c.Site2, Auckland, nzStandard), (c.Site2, Auckland, nzDaylight) })
        {
            var row = await FrozenWeekAsync(fx, c.Org, site, MondayOf(week), zone, enable: false);
            Assert.Equal(At(MondayOf(week).AddDays(-4), 15, 0, zone), Instant(row["freeze_at"]));
            Assert.Equal(zone, S(row, "site_tz_id"));
        }

        Assert.NotEqual(At(MondayOf(chicagoWinter).AddDays(-4), 15).UtcDateTime.Hour, At(MondayOf(chicagoSummer).AddDays(-4), 15).UtcDateTime.Hour); // control: the offsets differ
    }

    // ============================================================================ FZ2 manual, FZ4 thaw, PLN-04 AC5 first half

    [Fact] // FZ2 manual / FZ4 / PLN-04-AC5: on an Open week a Planner's Freeze now and Thaw are refused (403); a Supervisor's Freeze now freezes it (frozen_by_kind human, frozen audited by the user); Thaw without a reason 422, with a reason the week returns to Open (thawed audited, snapshot kept)
    public async Task FZ4_GivenOpenWeek_WhenPlannerThenSupervisorFreezesAndThaws_Then403ThenFrozenThenOpen()
    {
        var c = await CtxAsync(fx, Key("manual"));
        var planner = await UserAsync(fx, c, "PLN", "pln");
        var sup = await UserAsync(fx, c, "SUP", "sup");
        var w = FutureMonday();
        await EnableFreezeAsync(fx, c.Org, c.Site);
        var wo = await OrderAsync(c, 1m);
        await ScheduleOkAsync(c.Admin, wo, At(w.AddDays(2), 9));
        await FreezeJobAsync(c.Org, FreezeAt(w).AddDays(-1)); // FZ1: the Open row exists a day before the freeze moment
        var open = await FreezeRowAsync(fx, c.Org, c.Site, w);
        Assert.True(open.Count > 0, "the job created the Open row (FZ1)");
        Assert.Equal("open", S(open, "state"));

        await R2Pm.ForbiddenAsync(await FreezeNowAsync(planner.Client, c.Site, w), "planner freeze now");
        await OkAsync(await FreezeNowAsync(sup.Client, c.Site, w), "supervisor freeze now");

        var frozen = await FreezeRowAsync(fx, c.Org, c.Site, w);
        var id = Guid.Parse((string)frozen["id"]!);
        Assert.Equal("frozen", S(frozen, "state"));
        Assert.Equal("human", S(frozen, "frozen_by_kind"));
        Assert.Equal(sup.Id.ToString(), S(frozen, "frozen_by_user_id"));
        Assert.Equal(1L, await FreezeAuditByKindAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeFrozen, id, "user"));
        Assert.Contains(wo, await SnapshotAsync(fx, c.Org, id));

        await R2Pm.ForbiddenAsync(await ThawAsync(fx, c.Org, planner.Client, c.Site, w, "Planner wants it open (synthetic)"), "planner thaw");
        await R1b.FieldErrorAsync(await ThawAsync(fx, c.Org, sup.Client, c.Site, w, null), "thaw without a reason", "reason");
        await OkAsync(await ThawAsync(fx, c.Org, sup.Client, c.Site, w, "Shutdown moved by a week (synthetic)"), "thaw");

        var thawed = await FreezeRowAsync(fx, c.Org, c.Site, w);
        Assert.Equal("open", S(thawed, "state"));
        Assert.Equal("Shutdown moved by a week (synthetic)", S(thawed, "thaw_reason"));
        Assert.Equal(1L, await FreezeAuditAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeThawed, id));
        Assert.Contains(wo, await SnapshotAsync(fx, c.Org, id));
    }

    [Fact] // FZ4 guard: a week that has already started cannot be thawed (409); the row stays Frozen and no thawed audit is written
    public async Task FZ4_GivenStartedWeek_WhenThawed_Then409AndStillFrozen()
    {
        var c = await CtxAsync(fx, Key("started"));
        var current = MondayOf(Today());
        var row = await FrozenWeekAsync(fx, c.Org, c.Site, current);
        var id = Guid.Parse((string)row["id"]!);

        await R1b.StatusAsync(await ThawAsync(fx, c.Org, c.Admin, c.Site, current, "Too late to reopen (synthetic)"), HttpStatusCode.Conflict, "thaw a started week");

        Assert.Equal("frozen", S(await FreezeRowAsync(fx, c.Org, c.Site, current), "state"));
        Assert.Equal(0L, await FreezeAuditAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeThawed, id));
    }

    // ============================================================================ PLN-04 AC1 / AC3 / AC4 break-ins (SC4, FZ3)

    [Fact] // PLN-04-AC1 / SC4 / FZ3 / E3: an emergency order scheduled into the frozen week: without the confirm 409 naming frozen_week_confirmed; confirmed without a reason 422; with confirm + reason: moved (guards frozen_week_confirmed, break_in true), broke_into_schedule true, reactive (planned_work false), one breakin audit with reactive true, the Supervisor notified once; a second move inside the week adds no breakin audit and no notice (once per order per week)
    public async Task PLN04_AC1_GivenFrozenWeek_WhenEmergencyScheduledIn_ThenBreakInReactiveAuditedAndNotifiedOnce()
    {
        var c = await CtxAsync(fx, Key("emergency"));
        var sup = await UserAsync(fx, c, "SUP", "sup");
        var w = FutureMonday();
        await FrozenWeekAsync(fx, c.Org, c.Site, w);
        var wo = await EmergencyAsync(c);
        var target = At(w.AddDays(3), 16);
        var code = await ReasonCodeAsync(fx, c.Org);

        await ConfirmRequiredAsync(await ScheduleAtAsync(c.Admin, wo, target), "frozen week without confirm", GFrozen);
        await ReasonErrorAsync(await ScheduleAtAsync(c.Admin, wo, target, confirm: [GFrozen]), "frozen week without a reason");
        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo, "moved"));

        await ScheduleOkAsync(c.Admin, wo, target, reasonCode: code, reasonText: "Burst pipe must be fixed this week (synthetic)", confirm: [GFrozen]);

        var change = Assert.Single(await ChangesAsync(fx, c.Org, wo), x => S(x, "outcome") == "moved");
        Assert.Contains(GFrozen, Guards(change));
        Assert.True(B(change, "break_in"));
        var row = await OrderRowAsync(fx, c.Org, wo);
        Assert.True((bool?)row["broke_into_schedule"] == true, "the order broke into the schedule");
        Assert.False(B(row, "planned_work"));
        Assert.Equal(1L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeBreakIn, wo));
        Assert.True(ReactiveIn(await OrderAuditTextAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeBreakIn, wo), true), "the breakin payload carries reactive true (F4)");
        Assert.Single(await NoticesAsync(fx, c.Org, sup.Id, NBreakIn));

        await ScheduleOkAsync(c.Admin, wo, target.AddDays(1), reasonCode: code, reasonText: "Plumber one day later (synthetic)", confirm: [GFrozen]);

        Assert.Equal(1L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeBreakIn, wo));
        Assert.Single(await NoticesAsync(fx, c.Org, sup.Id, NBreakIn));
    }

    [Fact] // PLN-04-AC3 / spec 7.7: a planned order created before the freeze, not in the snapshot, scheduled into the frozen week after it: a break-in (flag, breakin audit with reactive false) and not reactive (planned_work true)
    public async Task PLN04_AC3_GivenPlannedOrderCreatedBeforeFreeze_WhenScheduledIn_ThenBreakInNotReactive()
    {
        var c = await CtxAsync(fx, Key("planned"));
        var w = FutureMonday();
        var wo = await OrderAsync(c, 2m, type: c.X.TypeRoutinePm, planned: true);
        await FrozenWeekAsync(fx, c.Org, c.Site, w);

        await ScheduleOkAsync(c.Admin, wo, At(w.AddDays(1), 9), reasonCode: await ReasonCodeAsync(fx, c.Org), reasonText: "Added after the review (synthetic)", confirm: [GFrozen]);

        var row = await OrderRowAsync(fx, c.Org, wo);
        Assert.True((bool?)row["broke_into_schedule"] == true, "a planned order added after the freeze is a break-in");
        Assert.True(B(row, "planned_work"));
        Assert.Equal(1L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeBreakIn, wo));
        Assert.True(ReactiveIn(await OrderAuditTextAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeBreakIn, wo), false), "the breakin payload carries reactive false (F4)");
    }

    [Fact] // PLN-04-AC4 / spec 7.7: a snapshot order moved Tuesday -> Wednesday of the frozen week is not a break-in: no frozen_week confirm asked (only the SC7 reason), no flag, no breakin audit, no notice
    public async Task PLN04_AC4_GivenSnapshotOrder_WhenMovedInsideFrozenWeek_ThenNoBreakIn()
    {
        var c = await CtxAsync(fx, Key("snapshot"));
        var sup = await UserAsync(fx, c, "SUP", "sup");
        var w = FutureMonday();
        var wo = await OrderAsync(c, 2m);
        await ScheduleOkAsync(c.Admin, wo, At(w.AddDays(1), 9));
        var row = await FrozenWeekAsync(fx, c.Org, c.Site, w);
        Assert.Contains(wo, await SnapshotAsync(fx, c.Org, Guid.Parse((string)row["id"]!)));

        await ScheduleOkAsync(c.Admin, wo, At(w.AddDays(2), 9), reasonCode: await ReasonCodeAsync(fx, c.Org), reasonText: "Crew swap (synthetic)");

        var last = (await ChangesAsync(fx, c.Org, wo))[^1];
        Assert.DoesNotContain(GFrozen, Guards(last));
        Assert.False(B(last, "break_in"));
        Assert.True((bool?)(await OrderRowAsync(fx, c.Org, wo))["broke_into_schedule"] is null or false, "a snapshot order moved inside the week is not a break-in");
        Assert.Equal(0L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeBreakIn, wo));
        Assert.Empty(await NoticesAsync(fx, c.Org, sup.Id, NBreakIn));
    }

    // ============================================================================ PLN-04 AC2 / PLN-14 AC3 / PLN-10 AC4 generated PMs

    [Fact] // PLN-04-AC2 / PLN-14-AC3 / PLN-10-AC4 / K106: after the freeze, the sweep generates a PM order due in the frozen week: cycle planned_flag true, break_in_flag false, frozen flag true, the order not a break-in, no breakin audit, no notice; a person's Generate now of another PM into the same week IS a break-in (flag, cycle break_in_flag true, breakin audit, the Supervisor notified)
    public async Task PLN10_AC4_GivenFrozenWeek_WhenSweepGeneratesAndPersonGeneratesNow_ThenOnlyTheManualOneIsABreakIn()
    {
        var c = await CtxAsync(fx, Key("generated"));
        var sup = await UserAsync(fx, c, "SUP", "sup");
        var w = FutureMonday();
        await FrozenWeekAsync(fx, c.Org, c.Site, w);
        var swept = R1b.Id(await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(w.AddDays(1)), lead: 14)));
        var manualView = await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(w.AddDays(2)), lead: 0));
        var manual = R1b.Id(manualView);

        await FreezeJobAsync(c.Org, FreezeAt(w).AddHours(2)); // the sweep after the freeze moment generates the lead-14 PM into the frozen week

        var sweptCycle = Assert.Single(await R3Pm.CyclesAsync(fx, c.Org, swept), x => x["work_order_id"] is not null);
        Assert.True(B(sweptCycle, "planned_flag"));
        Assert.False(B(sweptCycle, "break_in_flag"));
        Assert.True(B(sweptCycle, "frozen_flag")); // K109: pm_cycle.frozen_flag (M047) is the frozen-schedule fact
        var sweptWo = Guid.Parse((string)sweptCycle["work_order_id"]!);
        Assert.True((bool?)(await OrderRowAsync(fx, c.Org, sweptWo))["broke_into_schedule"] is null or false, "a sweep-generated PM is never a break-in");
        Assert.Equal(0L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeBreakIn, sweptWo));
        Assert.Empty(await NoticesAsync(fx, c.Org, sup.Id, NBreakIn));

        var generated = await R3Pm.OkOrCreatedAsync(await R3Pm.GenerateNowAsync(c.Admin, R3Pm.InstanceId(manualView)), "generate now into the frozen week");

        var manualWo = Guid.Parse((string)generated["workOrderId"]!);
        var manualCycle = Assert.Single(await R3Pm.CyclesAsync(fx, c.Org, manual), x => x["work_order_id"] is not null);
        Assert.True(B(manualCycle, "break_in_flag"));
        Assert.True((bool?)(await OrderRowAsync(fx, c.Org, manualWo))["broke_into_schedule"] == true, "a person's Generate now into a frozen week is a break-in");
        Assert.Equal(1L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleFreezeBreakIn, manualWo));
        Assert.Single(await NoticesAsync(fx, c.Org, sup.Id, NBreakIn));
    }

    [Fact] // K106 / spec 7.11 / F5: the cycle facts gain FrozenScheduleFlag, RescheduleCount and LastRescheduleReason: a generated PM order scheduled once and rescheduled twice (the last with a reason) shows rescheduleCount 2 and the last reason
    public async Task PLN14_GivenRescheduledPmOrder_WhenFactsRead_ThenRescheduleCountAndLastReason()
    {
        var c = await CtxAsync(fx, Key("facts"));
        var (pm, wo, _) = await PmOrderAsync(fx, c, regulated: false);
        await ScheduleOkAsync(c.Admin, wo, At(Today().AddDays(4), 9));
        await ScheduleOkAsync(c.Admin, wo, At(Today().AddDays(3), 9));
        await ScheduleOkAsync(c.Admin, wo, At(Today().AddDays(4), 13), reasonCode: await ReasonCodeAsync(fx, c.Org), reasonText: "Waiting for the access permit (synthetic)");

        var fact = Assert.Single(await R3Pm.FactsOkAsync(c.Admin, pm), f => (string?)f["workOrderId"] == wo.ToString());

        Assert.True(fact.ContainsKey("frozenScheduleFlag"), $"the fact carries frozenScheduleFlag: {fact.ToJsonString()}");
        Assert.False(B(fact, "frozenScheduleFlag"));
        Assert.Equal(2, (int?)fact["rescheduleCount"]);
        Assert.True(fact["lastRescheduleReason"] is not null, $"the fact carries the last reason: {fact.ToJsonString()}");
    }

    // ============================================================================ break-ins CSV, isolation

    [Fact] // spec 7.7 / 7.10 / E17 / K105: GET freeze/breakins.csv as a Supervisor (scheduling.export) answers text/csv with the break-in order (number, reason, actor), formula-leading text neutralised with a quote, and is audited scheduling.export.created; a Planner (no export) gets 403 and no audit
    public async Task K105_GivenBreakIn_WhenCsvExported_ThenListedNeutralisedAndAudited()
    {
        var c = await CtxAsync(fx, Key("csv"));
        var sup = await UserAsync(fx, c, "SUP", "sup");
        var planner = await UserAsync(fx, c, "PLN", "pln");
        var w = FutureMonday();
        await FrozenWeekAsync(fx, c.Org, c.Site, w);
        var wo = await OrderAsync(c, 1m, title: "=HYPERLINK(\"http://example.test\") pump (synthetic)");
        await ScheduleOkAsync(c.Admin, wo, At(w.AddDays(1), 9), reasonCode: await ReasonCodeAsync(fx, c.Org), reasonText: "+Urgent leak (synthetic)", confirm: [GFrozen]);
        var number = S(await OrderRowAsync(fx, c.Org, wo), "number")!;
        var before = await OrgAuditAsync(fx, c.Org, ExportCreated);

        await R2Pm.ForbiddenAsync(await BreakinsCsvAsync(planner.Client, c.Site), "planner break-ins CSV");
        Assert.Equal(before, await OrgAuditAsync(fx, c.Org, ExportCreated));
        var csv = await CsvOkAsync(await BreakinsCsvAsync(sup.Client, c.Site), "break-ins CSV");

        Assert.Contains(number, csv, StringComparison.Ordinal);
        Assert.DoesNotContain(",=HYPERLINK", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("\"=HYPERLINK", csv, StringComparison.Ordinal);
        Assert.DoesNotContain(",+Urgent", csv, StringComparison.Ordinal);
        Assert.DoesNotContain(csv.Split('\n'), l => l.StartsWith('=') || l.StartsWith('+'));
        Assert.True(csv.Contains("'+Urgent", StringComparison.Ordinal) || csv.Contains("'=HYPERLINK", StringComparison.Ordinal), $"formula-leading cells are prefixed with a quote: {csv}");
        Assert.Equal(before + 1, await OrgAuditAsync(fx, c.Org, ExportCreated));
    }

    [Fact] // PLN-04-AC6 / E13 / E14: another organization's administrator reading this site's freezes, freezing or thawing its week gets 404; a Supervisor limited to Second Depot reading the main site's freezes gets 404 while his own site answers 200; the row is unchanged
    public async Task PLN04_AC6_GivenOtherOrgOrOutOfSite_WhenFreezeRoutesCalled_Then404()
    {
        var c = await CtxAsync(fx, Key("iso"));
        var other = await CtxAsync(fx, Key("iso-other"));
        var depotSup = await UserAsync(fx, c, "SUP", "depotsup", c.Site2);
        var w = FutureMonday();
        var row = await FrozenWeekAsync(fx, c.Org, c.Site, w);

        await R2Pm.NotFoundAsync(await FreezeViewAsync(other.Admin, c.Site), "other org freeze view");
        await R2Pm.NotFoundAsync(await FreezeNowAsync(other.Admin, c.Site, w), "other org freeze now");
        await R2Pm.NotFoundAsync(await other.Admin.PostAsync($"{Freeze}/{c.Site}/{Day(w)}/thaw", new Dictionary<string, object?> { ["reason"] = "probe", ["rowVersion"] = (int?)row["row_version"] }), "other org thaw");
        await R2Pm.NotFoundAsync(await BreakinsCsvAsync(other.Admin, c.Site), "other org break-ins CSV");
        await R2Pm.NotFoundAsync(await FreezeViewAsync(depotSup.Client, c.Site), "out-of-site freeze view");
        await FreezeViewOkAsync(depotSup.Client, c.Site2);

        Assert.Equal("frozen", S(await FreezeRowAsync(fx, c.Org, c.Site, w), "state"));
        Assert.Equal((int?)row["row_version"], (int?)(await FreezeRowAsync(fx, c.Org, c.Site, w))["row_version"]);
    }
}
