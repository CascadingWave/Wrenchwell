using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R2, RPT-09 (work-management KPIs) and the R1 carry RPT-13 AC4 to AC7 (the settings drive the KPIs: overdue grace, compliance basis).
/// The entry's fixtures, months moved to 2025 (R2Q2): schedule compliance 6 / 8 = 75.0 percent with four counted exclusions and the hours
/// basis (2 cycles without estimated hours left out and counted); planned 6 / 10 = 60.0 and reactive 4 / 10 = 40.0 percent (the ENTRY's
/// "all others are reactive"; the digest's "breakdown or broke-in" differs, the entry wins); reopen 2 / 20 = 10.0 and first-time completion
/// 17 / 20 = 85.0 percent; an empty month is no_data (never 0 or 100 percent); overdue compares each site's OWN local date with the grace of
/// the version in force at the period end. Versions back-dated for setup only (RQ7). Red until R2 exists.
/// </summary>
public sealed class R2WorkKpiTests(TestDatabase fx)
{
    // ================================================================================================ schedule compliance (pm_cycle)

    private async Task<(Guid Schedule, Guid Instance)> PmAsync(Fx f)
    {
        var (asset, _) = await AssetAsync(fx, f, "PM pump");
        var schedule = Guid.CreateVersion7();
        var instance = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_schedule (org_id, id, number, name, state, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
            VALUES (@o, @id, @num, 'Monthly pump service (QA)', 'active', @type, @prio, 7, 'from_previous_due', @a, @a)
            """, ("o", f.Org), ("id", schedule), ("num", "PM-" + Hex(8)), ("type", f.C.X.TypeRoutinePm), ("prio", f.C.X.PrioRoutine), ("a", f.C.AdminId));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_instance (org_id, id, pm_schedule_id, asset_id, site_id, site_tz_id, activated_local_date, created_by, updated_by)
            VALUES (@o, @id, @p, @asset, @site, 'America/Chicago', DATE '2025-01-01', @a, @a)
            """, ("o", f.Org), ("id", instance), ("p", schedule), ("asset", asset), ("site", f.Site), ("a", f.C.AdminId));
        return (schedule, instance);
    }

    /// <summary>One cycle due on <paramref name="due"/> with <paramref name="outcome"/>; completed ones carry the completion date, late_days and grace.</summary>
    private async Task CycleAsync(Fx f, (Guid Schedule, Guid Instance) pm, DateOnly due, string outcome, int? lateDays = null, int grace = 1, bool regulated = false, Guid? order = null)
    {
        var done = outcome == "completed";
        var completed = due.AddDays(lateDays ?? 0);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, due_local_date, completed_at, completed_local_date, outcome,
                                      regulated, grace_days_applied, late_days, kpi_definition_version, site_tz_id, work_order_id, created_by, updated_by)
            VALUES (@o, @id, @i, @p, @key, 'calendar', @due, @cat, @cd, @out, @reg, @grace, @late, 1, 'America/Chicago', @wo, @a, @a)
            """, ("o", f.Org), ("id", Guid.CreateVersion7()), ("i", pm.Instance), ("p", pm.Schedule), ("key", "qa-" + Hex(10)), ("due", due),
            ("cat", done ? (object)Chi(completed.Year, completed.Month, completed.Day, 12) : null), ("cd", done ? (object)completed : null), ("out", outcome), ("reg", regulated),
            ("grace", grace), ("late", done ? (object)(lateDays ?? 0) : null), ("wo", order), ("a", f.C.AdminId));
    }

    private Task<long> ExcludedTotalAsync(Fx f, JsonObject snap) =>
        fx.AsAppAsync(f.Org, c => Sql.ScalarAsync<long>(c, "SELECT excluded_count FROM app.kpi_snapshot WHERE id = @id", ("id", Inv.Id(snap))));

    [Fact] // RPT-09-AC3 / RPT-15-AC1: October with 12 cycles due: 6 on time, 1 late over the grace, 1 missed, and cancelled, consolidated, skipped, suspended_excluded (excluded by version 1): numerator 6, denominator 8, 75.0 percent, 4 excluded and counted
    public async Task RPT09_AC3_GivenTwelveCyclesDue_WhenScheduleComplianceComputed_ThenSixOfEightAndFourExcluded()
    {
        var f = await TwelveCyclesAsync("wo-sc");

        var snap = await ComputeAsync(f.Admin, Compliance, f.Site, Oct);

        Value(snap, 6m, 8m, 75.0m, 1, "schedule compliance");
        Assert.Equal(4L, await ExcludedTotalAsync(f, snap));
        Assert.Equal(1, I(snap, "versionNo"));
    }

    /// <summary>The RPT-09-AC3 fixture: October, 12 cycles due (6 on time, 1 late over the grace, 1 missed, cancelled, consolidated, skipped, suspended_excluded).</summary>
    private async Task<Fx> TwelveCyclesAsync(string key)
    {
        var f = await FixtureAsync(fx, key);
        var pm = await PmAsync(f);
        for (var i = 0; i < 6; i++) await CycleAsync(f, pm, Oct.AddDays(2 + i), "completed", lateDays: 0);
        await CycleAsync(f, pm, Oct.AddDays(10), "completed", lateDays: 3, grace: 1);
        await CycleAsync(f, pm, Oct.AddDays(11), "missed");
        foreach (var outcome in new[] { "cancelled", "consolidated", "skipped", "suspended_excluded" }) await CycleAsync(f, pm, Oct.AddDays(14), outcome);
        return f;
    }

    [Fact] // K307 sibling of RPT-09-AC3: pm.compliance counts exactly as the PM KPI definition it displays (version-1 defaults, no org PM definition row): on the same 12 cycles, cancelled counts as not completed and consolidated without a surviving cycle as not on time: numerator 6, denominator 10, 60.0 percent, excluded {skipped 1, suspended 1} (total 2), Version 1; the library card's formula text names the cancelled and consolidated counting
    public async Task K307_GivenTwelveCyclesDue_WhenPmComplianceComputed_ThenPmComplianceFollowsPmDefinition()
    {
        var f = await TwelveCyclesAsync("wo-pmc");

        var snap = await ComputeAsync(f.Admin, PmCompliance, f.Site, Oct);

        Value(snap, 6m, 10m, 60.0m, 1, "pm.compliance under the PM definition");
        Assert.Equal(1, I(snap, "versionNo"));
        var ex = await ExcludedAsync(fx, f.Org, snap);
        Assert.True(Count(ex, "skipped") == 1 && Count(ex, "suspended") == 1, $"excluded skipped 1, suspended 1: {ex.ToJsonString()}");
        Assert.Equal(2L, await ExcludedTotalAsync(f, snap));

        var card = (await KpiListAsync(f.Admin)).Single(k => S(k, "code") == PmCompliance);
        var text = S(card["current"], "formulaText") ?? string.Empty;
        Assert.True(text.Contains("cancelled", StringComparison.OrdinalIgnoreCase) && text.Contains("consolidated", StringComparison.OrdinalIgnoreCase),
            $"the formula text names the PM definition's counting of cancelled and consolidated cycles: {text}");
    }

    [Fact] // RPT-13-AC6 (carried): basis hours (an approved version in force at the period end) with 10 cycles due of which 2 have no estimated hours: the 8 with hours form the ratio (10 of 22 h = 45.5 percent) and the 2 are left out and counted, never on time or late
    public async Task RPT13_AC6_GivenHoursBasisAndTwoCyclesWithoutHours_WhenComputed_ThenEightFormTheRatioAndTwoCounted()
    {
        var f = await FixtureAsync(fx, "wo-sc-hours");
        var pm = await PmAsync(f);
        var v2 = await DraftAndApproveAsync(f.C, Compliance, "basis", "hours", await TodayAsync(fx, f.Org));
        await BackdateVersionAsync(f, Compliance, v2, Oct);
        var (asset, _) = await AssetAsync(fx, f, "Hours pump");
        for (var i = 0; i < 5; i++)
            await CycleAsync(f, pm, Oct.AddDays(2 + i), "completed", lateDays: 0, order: await OrderAsync(fx, f, new JsonObject { ["estimated_hours"] = 2.0m }, Line(asset)));
        for (var i = 0; i < 3; i++)
            await CycleAsync(f, pm, Oct.AddDays(9 + i), "completed", lateDays: 5, grace: 1, order: await OrderAsync(fx, f, new JsonObject { ["estimated_hours"] = 4.0m }, Line(asset)));
        for (var i = 0; i < 2; i++)
            await CycleAsync(f, pm, Oct.AddDays(15 + i), "completed", lateDays: 0, order: await OrderAsync(fx, f, null, Line(asset)));

        var snap = await ComputeAsync(f.Admin, Compliance, f.Site, Oct);

        Value(snap, 10m, 22m, 45.5m, 1, "hours-basis compliance");
        Assert.Equal(v2, I(snap, "versionNo"));
        Assert.Equal(2L, await ExcludedTotalAsync(f, snap));
    }

    [Fact] // RPT-13-AC7 (carried) / RPT-09 rule 3: a month with no cycles due reads no_data (never 0 or 100 percent)
    public async Task RPT13_AC7_GivenNoCyclesDue_WhenScheduleComplianceComputed_ThenNoData()
    {
        var f = await FixtureAsync(fx, "wo-sc-empty");
        NoFigure(await ComputeAsync(f.Admin, Compliance, f.Site, Oct), "no_data", "schedule compliance of an empty month");
    }

    /// <summary>RQ7: moves version <paramref name="no"/> of <paramref name="code"/> to start on <paramref name="from"/> and ends version 1 the day before (setup only).</summary>
    private async Task BackdateVersionAsync(Fx f, string code, int no, DateOnly from)
    {
        var v1 = await VersionIdAsync(fx, f.Org, code, 1);
        var vn = await VersionIdAsync(fx, f.Org, code, no);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = @f, effective_to = NULL WHERE org_id = @o AND id = @v",
            ("f", from), ("o", f.Org), ("v", vn));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = @f0, effective_to = @t WHERE org_id = @o AND id = @v",
            ("f0", from.AddYears(-1)), ("t", from.AddDays(-1)), ("o", f.Org), ("v", v1));
    }

    // ================================================================================================ planned vs reactive

    [Fact] // RPT-09-AC4: 11 orders completed in November: 6 planned (4 from PM), 1 planned but broke into the schedule, 3 unplanned, 1 kpi_excluded: planned 6 / 10 = 60.0, reactive 4 / 10 = 40.0 percent, kpi_excluded 1 counted
    public async Task RPT09_AC4_GivenElevenCompletedOrders_WhenPlannedAndReactiveComputed_ThenSixtyAndForty()
    {
        var f = await FixtureAsync(fx, "wo-planned");
        var (a, _) = await AssetAsync(fx, f, "Planned pump");
        var at = Chi(2025, 11, 12, 10);
        for (var i = 0; i < 6; i++)
            await OrderAsync(fx, f, new JsonObject { ["planned_work"] = true, ["broke_into_schedule"] = false, ["source"] = i < 4 ? "pm" : "manual", ["first_completed_at"] = at.AddHours(i) }, Line(a));
        await OrderAsync(fx, f, new JsonObject { ["planned_work"] = true, ["broke_into_schedule"] = true, ["first_completed_at"] = at }, Line(a));
        for (var i = 0; i < 3; i++) await OrderAsync(fx, f, new JsonObject { ["first_completed_at"] = at.AddDays(1 + i) }, Line(a));
        await OrderAsync(fx, f, new JsonObject { ["planned_work"] = true, ["broke_into_schedule"] = false, ["kpi_excluded"] = true, ["first_completed_at"] = at }, Line(a));

        var planned = await ComputeAsync(f.Admin, PlannedPct, f.Site, Nov);
        Value(planned, 6m, 10m, 60.0m, 1, "planned share");
        Assert.Equal(1, Count(await ExcludedAsync(fx, f.Org, planned), "kpi_excluded"));
        Value(await ComputeAsync(f.Admin, ReactivePct, f.Site, Nov), 4m, 10m, 40.0m, 1, "reactive share");
    }

    // ================================================================================================ reopen rate and first-time completion

    [Fact] // RPT-09-AC5: 20 orders first closed in November (2 reopened, 1 with a returned closeout round and no reopen, 17 clean): reopen 2 / 20 = 10.0, first-time completion 17 / 20 = 85.0 percent; September (nothing closed) reads no_data for both
    public async Task RPT09_AC5_GivenTwentyClosedOrders_WhenReopenAndFirstTimeComputed_ThenTenAndEightyFive()
    {
        var f = await FixtureAsync(fx, "wo-reopen");
        var (a, _) = await AssetAsync(fx, f, "Reopen pump");
        var at = Chi(2025, 11, 5, 10);
        for (var i = 0; i < 20; i++)
        {
            var reopened = i < 2;
            var id = await OrderAsync(fx, f, new JsonObject
            {
                ["first_completed_at"] = at.AddHours(i), ["first_closed_at"] = at.AddHours(i + 1), ["reopen_count"] = reopened ? 1 : 0,
                ["last_closed_at"] = reopened ? at.AddDays(3).AddHours(i) : at.AddHours(i + 1),
            }, Line(a));
            if (i == 2)
                await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_closeout SET state = 'returned', verification_mode = 'separate_verifier', self_cert_reason = NULL, returned_at = completed_at + interval '1 hour', returned_by = created_by, return_reason = 'Photos missing (QA)' WHERE org_id = @o AND work_order_id = @w",
                    ("o", f.Org), ("w", id));
        }

        Value(await ComputeAsync(f.Admin, ReopenRate, f.Site, Nov), 2m, 20m, 10.0m, 1, "reopen rate");
        Value(await ComputeAsync(f.Admin, FirstTime, f.Site, Nov), 17m, 20m, 85.0m, 1, "first-time completion");
        NoFigure(await ComputeAsync(f.Admin, ReopenRate, f.Site, new DateOnly(2025, 9, 1)), "no_data", "reopen rate of an empty month");
        NoFigure(await ComputeAsync(f.Admin, FirstTime, f.Site, new DateOnly(2025, 9, 1)), "no_data", "first-time completion of an empty month");
    }

    // ================================================================================================ overdue: grace and site zones (RPT-13 AC4)

    [Fact] // RPT-13-AC4 (carried) / RPT-09-AC6: the same due date at a Chicago site and an Auckland site: each compares with its OWN local today (Auckland is a day ahead most of the day), never UTC; the live figure of each site follows its zone
    public async Task RPT13_AC4_GivenSameDueDateInTwoZones_WhenOverdueLive_ThenEachSiteUsesItsOwnLocalDate()
    {
        var c = await CtxAsync(fx, "r2-wo-zone");
        var auckland = Zone("Pacific/Auckland", "New Zealand Standard Time");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.site SET time_zone = 'Pacific/Auckland' WHERE org_id = @o AND id = @s", ("o", c.Org), ("s", c.SiteB));
        var now = DateTimeOffset.UtcNow;
        var todayA = LocalDate(now, Chicago);
        var todayB = LocalDate(now, auckland);
        var a = await OrderAtAsync(fx, c, siteB: false);
        var b = await OrderAtAsync(fx, c, siteB: true);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET due_date = @d WHERE org_id = @o AND id = ANY(@w)", ("d", todayA), ("o", c.Org), ("w", new[] { a, b }));

        var liveA = await Inv.StatusAsync(await LiveAsync(c.Admin, Overdue, c.SiteA), HttpStatusCode.OK, "overdue live A");
        var liveB = await Inv.StatusAsync(await LiveAsync(c.Admin, Overdue, c.SiteB), HttpStatusCode.OK, "overdue live B");

        Assert.Equal(0m, N(liveA, "value")); // due today is not before today
        Assert.Equal(todayB > todayA ? 1m : 0m, N(liveB, "value"));
    }

    [Fact] // RPT-13-AC4 (carried) / RPT-09-AC2: grace 2 from an approved version in force at the period end: a day's figure counts an order due 3 days before the day and not one due 2 days before; the stored row names the version; the day before the version (grace 0) counts both
    public async Task RPT13_AC4_GivenGraceTwoVersion_WhenClosedDayComputed_ThenGraceFromVersionAtPeriodEnd()
    {
        var c = await CtxAsync(fx, "r2-wo-grace");
        var today = await TodayAsync(fx, c.Org);
        var day = today.AddDays(-2);
        var early = await OrderAtAsync(fx, c, siteB: false);
        var edge = await OrderAtAsync(fx, c, siteB: false);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_status_event SET occurred_at = occurred_at - interval '10 days' WHERE org_id = @o AND work_order_id = ANY(@w)",
            ("o", c.Org), ("w", new[] { early, edge }));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET created_at = created_at - interval '10 days' WHERE org_id = @o AND id = ANY(@w)", ("o", c.Org), ("w", new[] { early, edge }));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET due_date = @d WHERE org_id = @o AND id = @w", ("d", day.AddDays(-3)), ("o", c.Org), ("w", early));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET due_date = @d WHERE org_id = @o AND id = @w", ("d", day.AddDays(-2)), ("o", c.Org), ("w", edge));
        var v2 = await DraftAndApproveAsync(c, Overdue, "grace_days", 2, today);
        var v1Id = await VersionIdAsync(fx, c.Org, Overdue, 1);
        var v2Id = await VersionIdAsync(fx, c.Org, Overdue, v2);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = @f WHERE org_id = @o AND id = @v", ("f", day), ("o", c.Org), ("v", v2Id));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = @f0, effective_to = @t WHERE org_id = @o AND id = @v",
            ("f0", day.AddYears(-1)), ("t", day.AddDays(-1)), ("o", c.Org), ("v", v1Id));

        var graced = await ComputeAsync(c.Admin, Overdue, c.SiteA, day, "day");
        Assert.Equal(1m, N(graced, "value"));
        Assert.Equal(v2, I(graced, "versionNo"));

        var before = await ComputeAsync(c.Admin, Overdue, c.SiteA, day.AddDays(-1), "day");
        Assert.Equal(1, I(before, "versionNo"));
        Assert.Equal(2m, N(before, "value")); // grace 0 on day-1: both due dates (day-4 and day-3) are before it
    }
}
