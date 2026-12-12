using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R6b;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R6b, My day (PLN-07 AC1-AC4; spec 7.9, 13 E27; fork K122) and the schedule print CSV (PLN-11 AC1-AC4; spec 7.10, 8, 13 E16-E18; fork
/// K123). Assumptions Q4, Q5, Q8 in R6bSupport; every test owns its organization. Not here: PLN-07 AC5 (320 px layout, connection banner,
/// the reassigned notice text) and PLN-11 AC5 (print view): frontend and E2E.
/// Times "today" are scheduled on orders back-dated two days (A4) so a start earlier today is accepted.
/// Red until the round exists.
/// </summary>
public sealed class MyDayPrintTests(TestDatabase fx)
{
    private static string Key(string test) => $"r4r6b-day-{test}";

    private static DateOnly Today => R6a.Today();

    private static DateOnly Tue => R6a.NextWeekday(Today.AddDays(7), DayOfWeek.Tuesday);

    /// <summary>Building / floor / room under the main site, an asset in the room; returns (room, asset).</summary>
    private async Task<(Guid Room, Guid Asset)> RoomAsync(R2Pm.Ctx c, string building, string floor = "Floor 1")
    {
        var b = await fx.LocationAsync(c.Org, c.Site, building);
        var f = await fx.LocationAsync(c.Org, b, $"{building} {floor}");
        var room = await fx.LocationAsync(c.Org, f, $"{building} {floor} plant room");
        return (room, await R3Pm.NewAssetAsync(c, room, $"{building} pump"));
    }

    /// <summary>An order in the room scheduled today at <paramref name="hour"/> site-local for <paramref name="tec"/>.</summary>
    private async Task<Guid> TodayOrderAsync(R2Pm.Ctx c, Guid tec, (Guid Room, Guid Asset) at, int hour, string title)
    {
        var wo = await OrderAsync(c, asset: at.Asset, location: at.Room, title: title, hours: 1m);
        await BackdateAsync(fx, wo, 2);
        await R6a.ScheduleOkAsync(c.Admin, wo, R6a.At(Today, hour), assignee: tec);
        return wo;
    }

    // ============================================================================ PLN-07 My day

    [Fact] // PLN-07-AC1 / K122: three orders in three buildings at 13:00, 08:00 and 10:00 today: time order lists them by site-local start (08, 10, 13) and each item names the zone
    public async Task PLN07_AC1_GivenThreeOrders_WhenMyDayInTimeOrder_ThenSiteLocalStartOrderWithZone()
    {
        var c = await R6a.CtxAsync(fx, Key("time"));
        var tec = await R6a.UserAsync(fx, c, "TEC", "tec", c.Site);
        var b = await TodayOrderAsync(c, tec.Id, await RoomAsync(c, "Building B"), 13, "Belt guard (QA R6b)");
        var cc = await TodayOrderAsync(c, tec.Id, await RoomAsync(c, "Building C"), 8, "Leaking valve (QA R6b)");
        var a = await TodayOrderAsync(c, tec.Id, await RoomAsync(c, "Building A"), 10, "Fan noise (QA R6b)");

        var day = await MyDayOkAsync(tec.Client, "time");

        Assert.Equal(new[] { cc, a, b }, MyDayIds(day).Where(x => x == a || x == b || x == cc).ToArray());
        foreach (var item in MyDayItems(day).Where(i => new[] { a, b, cc }.Contains(IdOf(i))))
            Assert.Contains(R6a.Chicago, item.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // PLN-07-AC2 / K122 / Q4: location order groups by building then floor (A, B, C); the choice is remembered: a later call without order answers location order again, and a person_preference row holds it
    public async Task PLN07_AC2_GivenLocationOrder_WhenReloaded_ThenGroupedByBuildingAndRemembered()
    {
        var c = await R6a.CtxAsync(fx, Key("location"));
        var tec = await R6a.UserAsync(fx, c, "TEC", "tec", c.Site);
        var b = await TodayOrderAsync(c, tec.Id, await RoomAsync(c, "Building B"), 8, "Belt guard (QA R6b)");
        var cc = await TodayOrderAsync(c, tec.Id, await RoomAsync(c, "Building C"), 9, "Leaking valve (QA R6b)");
        var a = await TodayOrderAsync(c, tec.Id, await RoomAsync(c, "Building A"), 13, "Fan noise (QA R6b)");
        Guid[] ours = [a, b, cc];

        var located = await MyDayOkAsync(tec.Client, "location");
        Assert.Equal(new[] { a, b, cc }, MyDayIds(located).Where(x => ours.Contains(x)).ToArray());

        var again = await MyDayOkAsync(tec.Client);
        Assert.Equal(new[] { a, b, cc }, MyDayIds(again).Where(x => ours.Contains(x)).ToArray());
        // R6b builder edit (data error): app.person_preference is visible only to its person (M025 policy matches app.user_id too), so the count runs with app.user_id set
        Assert.True(await fx.AsAppAsync(c.Org, async conn =>
            {
                await Sql.ExecAsync(conn, "SELECT set_config('app.user_id', @u, true)", ("u", tec.Id.ToString()));
                return await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM app.person_preference WHERE user_id = @u AND pref_key LIKE '%myday%'", ("u", tec.Id));
            }) >= 1, "the order choice is remembered in the preference store");

        var timed = await MyDayOkAsync(tec.Client, "time");
        Assert.Equal(new[] { b, cc, a }, MyDayIds(timed).Where(x => ours.Contains(x)).ToArray());
    }

    [Fact] // PLN-07-AC3 / E27: an order reassigned to another technician during the day is gone from the first technician's My day on refresh and appears in the other's
    public async Task PLN07_AC3_GivenReassignedAway_WhenRefreshed_ThenGone()
    {
        var c = await R6a.CtxAsync(fx, Key("reassign"));
        var ana = await R6a.UserAsync(fx, c, "TEC", "ana", c.Site);
        var ben = await R6a.UserAsync(fx, c, "TEC", "ben", c.Site);
        var wo = await TodayOrderAsync(c, ana.Id, await RoomAsync(c, "Building A"), 14, "Fan noise (QA R6b)");
        Assert.Contains(wo, MyDayIds(await MyDayOkAsync(ana.Client, "time")));

        var row = await R3bQa.RowIdAsync(fx, c.Org, wo, user: ana.Id);
        await WoQa.OkAsync(await R3bQa.ReassignAsync(c.Admin, wo, row, user: ben.Id, ack: true, reason: "Ana called in sick (synthetic)"), "reassign");

        Assert.DoesNotContain(wo, MyDayIds(await MyDayOkAsync(ana.Client, "time")));
        Assert.Contains(wo, MyDayIds(await MyDayOkAsync(ben.Client, "time")));
    }

    [Fact] // PLN-07-AC4 / spec 7.9 / E13: only own orders: another technician's order is not listed and its id answers 404 through the My day API; another organization's technician also 404
    public async Task PLN07_AC4_GivenOtherTechniciansOrder_WhenRequested_Then404()
    {
        var c = await R6a.CtxAsync(fx, Key("own"));
        var other = await R6a.CtxAsync(fx, Key("own-other"));
        var ana = await R6a.UserAsync(fx, c, "TEC", "ana", c.Site);
        var ben = await R6a.UserAsync(fx, c, "TEC", "ben", c.Site);
        var stranger = await R6a.UserAsync(fx, other, "TEC", "stranger", other.Site);
        var bens = await TodayOrderAsync(c, ben.Id, await RoomAsync(c, "Building A"), 15, "Pump alignment (QA R6b)");
        var anas = await TodayOrderAsync(c, ana.Id, await RoomAsync(c, "Building B"), 16, "Fan noise (QA R6b)");

        Assert.DoesNotContain(bens, MyDayIds(await MyDayOkAsync(ana.Client, "time")));
        await R2Pm.NotFoundAsync(await MyDayOneAsync(ana.Client, bens), "another technician's order in My day");
        await R2Pm.NotFoundAsync(await MyDayOneAsync(stranger.Client, anas), "another organization's order in My day");
        Assert.DoesNotContain(anas, MyDayIds(await MyDayOkAsync(stranger.Client, "time")));
        await R1b.OkAsync(await MyDayOneAsync(ana.Client, anas), "own order in My day"); // control
    }

    [Fact] // spec 7.9 / K122 / spec 5 scheduling.myday: overdue assigned orders within overdue_lookback_days (30) are listed (3 days late), older ones (40 days) are not; assigned PM orders appear only inside lookahead_days_pm (due in 5 days yes, due in 25 days no)
    public async Task PLN07_GivenOverdueAndPmOrders_WhenMyDayRead_ThenLookbackAndPmWindowApplied()
    {
        var c = await R6a.CtxAsync(fx, Key("windows"));
        var tec = await R6a.UserAsync(fx, c, "TEC", "tec", c.Site);
        var late = await OrderAsync(c, hours: 1m, title: "Three days late (QA R6b)");
        var ancient = await OrderAsync(c, hours: 1m, title: "Forty days late (QA R6b)");
        await BackdateAsync(fx, late, 10);
        await BackdateAsync(fx, ancient, 45);
        await R6a.ScheduleOkAsync(c.Admin, late, R6a.At(Today.AddDays(-3), 9), assignee: tec.Id);
        await R6a.ScheduleOkAsync(c.Admin, ancient, R6a.At(Today.AddDays(-40), 9), assignee: tec.Id);

        var (_, nearPm, _) = await R6a.PmOrderAsync(fx, c, regulated: false, dueIn: 5);
        var farView = await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(Today.AddDays(25)), lead: 30));
        await R4Pm.SweepAsync(c.Org);
        var far = Guid.Parse((string)(await R3Pm.OrdersAsync(fx, c.Org, R1b.Id(farView)))[0]["id"]!);
        await R6a.ApprovedAsync(c.Admin, far);
        await R3bQa.AssignOkAsync(c.Admin, nearPm, [tec.Id], ack: true, reason: "QA");
        await R3bQa.AssignOkAsync(c.Admin, far, [tec.Id], ack: true, reason: "QA");

        var ids = MyDayIds(await MyDayOkAsync(tec.Client, "time"));

        Assert.Contains(late, ids);
        Assert.DoesNotContain(ancient, ids);
        Assert.Contains(nearPm, ids);
        Assert.DoesNotContain(far, ids);
    }

    [Fact] // spec 7.9: an on-hold order of today is listed and flagged on hold (dimmed on the screen)
    public async Task PLN07_GivenOnHoldOrder_WhenMyDayRead_ThenFlagged()
    {
        var c = await R6a.CtxAsync(fx, Key("hold"));
        var tec = await R6a.UserAsync(fx, c, "TEC", "tec", c.Site);
        var wo = await TodayOrderAsync(c, tec.Id, await RoomAsync(c, "Building A"), 11, "Held for parts (QA R6b)");
        await WoQa.StepAsync(c.Admin, wo, "start");
        await WoQa.StepAsync(c.Admin, wo, "hold", reasonId: await R4Assets.ListValueAsync(fx, c.Org, WoQa.ListHold, "parts"));

        var item = MyDayItems(await MyDayOkAsync(tec.Client, "time")).FirstOrDefault(i => IdOf(i) == wo);

        Assert.True(item is not null, "the on-hold order of today is listed");
        Assert.True(R6a.B(item!, "onHold") || R6a.S(item!, "status") == "on_hold", $"the item is flagged on hold: {item!.ToJsonString()}");
    }

    // ============================================================================ PLN-11 print CSV

    /// <summary>Ana's two orders on Tuesday (08:00, 13:00) and Ben's one; returns (ana, ben, anaOrders, bensOrder).</summary>
    private async Task<(R3bQa.U Ana, R3bQa.U Ben, Guid[] AnaOrders, Guid BenOrder)> WeekAsync(R2Pm.Ctx c, string? firstTitle = null)
    {
        var ana = await R6a.UserAsync(fx, c, "TEC", "ana", c.Site);
        var ben = await R6a.UserAsync(fx, c, "TEC", "ben", c.Site);
        var a1 = await OrderAsync(c, title: firstTitle ?? "Replace seal (QA R6b)", hours: 2m);
        var a2 = await OrderAsync(c, title: "Belt guard (QA R6b)", hours: 1m);
        var b1 = await OrderAsync(c, title: "Fan noise (QA R6b)", hours: 1m);
        await R6a.ScheduleOkAsync(c.Admin, a1, R6a.At(Tue, 8), assignee: ana.Id);
        await R6a.ScheduleOkAsync(c.Admin, a2, R6a.At(Tue, 13), assignee: ana.Id);
        await R6a.ScheduleOkAsync(c.Admin, b1, R6a.At(Tue, 9), assignee: ben.Id);
        return (ana, ben, new[] { a1, a2 }, b1);
    }

    [Fact] // PLN-11-AC1 / K123: a Supervisor exports Ana's week: only her two rows (Ben's absent), a zone column and a UTC column, local 08:00 with America/Chicago and the UTC instant; audited scheduling.export.created once with the filter and the row count 2
    public async Task PLN11_AC1_GivenFilteredWeek_WhenCsvExported_ThenVisibleRowsZoneUtcAndAudited()
    {
        var c = await R6a.CtxAsync(fx, Key("csv"));
        var sup = await R6a.UserAsync(fx, c, "SUP", "sup");
        var (ana, _, anas, bens) = await WeekAsync(c);
        var before = await R6a.OrgAuditAsync(fx, c.Org, R6a.ExportCreated);

        var csv = await R6a.CsvOkAsync(await PrintCsvAsync(sup.Client, c.Site, Tue, $"assignee={ana.Id}"), "schedule CSV");

        foreach (var wo in anas) Assert.Contains(await NumberAsync(fx, c.Org, wo), csv, StringComparison.Ordinal);
        Assert.DoesNotContain(await NumberAsync(fx, c.Org, bens), csv, StringComparison.Ordinal);
        var header = Header(csv);
        Assert.Contains("zone", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("utc", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(R6a.Chicago, csv, StringComparison.Ordinal);
        Assert.Contains("08:00", csv, StringComparison.Ordinal);
        var utc = R6a.At(Tue, 8).UtcDateTime;
        Assert.True(csv.Contains(utc.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            || csv.Contains(utc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), StringComparison.Ordinal), $"the UTC instant {utc:O} is in the file: {csv}");
        Assert.Equal(before + 1, await R6a.OrgAuditAsync(fx, c.Org, R6a.ExportCreated));
        var audit = await OrgAuditTextAsync(fx, c.Org, R6a.ExportCreated);
        Assert.Matches(new Regex(@"(?<![\w.-])2(?![\w.-])"), audit);
        Assert.Contains(ana.Id.ToString(), audit, StringComparison.Ordinal);
    }

    [Fact] // PLN-11-AC2 / E17: a title "=HYPERLINK(...)" is exported with a leading quote; no cell or line starts with =
    public async Task PLN11_AC2_GivenFormulaTitle_WhenExported_ThenNeutralised()
    {
        var c = await R6a.CtxAsync(fx, Key("formula"));
        await WeekAsync(c, "=HYPERLINK(\"http://example.test\",\"x\") pump (synthetic)");

        var csv = await R6a.CsvOkAsync(await PrintCsvAsync(c.Admin, c.Site, Tue), "schedule CSV");

        Assert.Contains("'=HYPERLINK", csv, StringComparison.Ordinal);
        Assert.DoesNotContain(",=HYPERLINK", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("\"=HYPERLINK", csv, StringComparison.Ordinal);
        Assert.DoesNotContain(Lines(csv), l => l.StartsWith('='));
    }

    [Fact] // PLN-11-AC3 / spec 8 / E18: scheduling.export is needed: a Planner gets 403 and nothing is audited; Supervisor and Auditor 200
    public async Task PLN11_AC3_GivenRoles_WhenCsvRequested_ThenPlanner403SupervisorAndAuditor200()
    {
        var c = await R6a.CtxAsync(fx, Key("perm"));
        var planner = await R6a.UserAsync(fx, c, "PLN", "pln");
        var sup = await R6a.UserAsync(fx, c, "SUP", "sup");
        var auditor = await R6a.UserAsync(fx, c, "AUD", "aud");
        await WeekAsync(c);
        var before = await R6a.OrgAuditAsync(fx, c.Org, R6a.ExportCreated);

        await R2Pm.ForbiddenAsync(await PrintCsvAsync(planner.Client, c.Site, Tue), "planner schedule CSV");
        Assert.Equal(before, await R6a.OrgAuditAsync(fx, c.Org, R6a.ExportCreated));
        await R6a.CsvOkAsync(await PrintCsvAsync(sup.Client, c.Site, Tue), "supervisor schedule CSV");
        await R6a.CsvOkAsync(await PrintCsvAsync(auditor.Client, c.Site, Tue), "auditor schedule CSV");
        Assert.Equal(before + 2, await R6a.OrgAuditAsync(fx, c.Org, R6a.ExportCreated));
    }

    [Fact] // K123 / spec 7.10: no cost columns without work_orders.view_costs even when costs are asked for; with view_costs (administrator) the cost column is there
    public async Task PLN11_GivenNoCostRight_WhenCostsAsked_ThenNoCostColumns()
    {
        var c = await R6a.CtxAsync(fx, Key("cost"));
        var noCost = await R6a.RoleUserAsync(fx, c, "nocost", "scheduling.view", "scheduling.export", "work_orders.view");
        await WeekAsync(c);

        var csv = await R6a.CsvOkAsync(await PrintCsvAsync(noCost.Client, c.Site, Tue, "includeCosts=true"), "schedule CSV without view_costs");
        Assert.DoesNotContain("cost", Header(csv), StringComparison.OrdinalIgnoreCase);

        var admin = await R6a.CsvOkAsync(await PrintCsvAsync(c.Admin, c.Site, Tue, "includeCosts=true"), "schedule CSV with view_costs");
        Assert.Contains("cost", Header(admin), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // PLN-11-AC4 / E16 / E13: a Supervisor limited to the main site: the file has no Second Depot rows and Second Depot answers 404; another organization's administrator asking for this site 404; nothing audited for the refusals
    public async Task PLN11_AC4_GivenSiteLimitedAndOtherOrg_WhenExported_ThenScopedOr404()
    {
        var c = await R6a.CtxAsync(fx, Key("scope"));
        var other = await R6a.CtxAsync(fx, Key("scope-other"));
        var siteA = await R6a.UserAsync(fx, c, "SUP", "sitea", c.Site);
        await WeekAsync(c);
        var depot = await OrderAsync(c, site2: true, title: "Depot compressor (QA R6b)");
        await R6a.ScheduleOkAsync(c.Admin, depot, R6a.At(Tue, 10));
        var before = await R6a.OrgAuditAsync(fx, c.Org, R6a.ExportCreated);

        var csv = await R6a.CsvOkAsync(await PrintCsvAsync(siteA.Client, c.Site, Tue), "site A schedule CSV");
        Assert.DoesNotContain(await NumberAsync(fx, c.Org, depot), csv, StringComparison.Ordinal);
        await R2Pm.NotFoundAsync(await PrintCsvAsync(siteA.Client, c.Site2, Tue), "out-of-site schedule CSV");
        await R2Pm.NotFoundAsync(await PrintCsvAsync(other.Admin, c.Site, Tue), "other org schedule CSV");
        Assert.Equal(before + 1, await R6a.OrgAuditAsync(fx, c.Org, R6a.ExportCreated));
    }

    [Fact] // K123 / spec 5 scheduling.export: with the organization's csv_max_rows 2, three visible rows export as two with a cap notice (in the file or a response header)
    public async Task PLN11_GivenMoreRowsThanCap_WhenExported_ThenCappedWithNotice()
    {
        var c = await R6a.CtxAsync(fx, Key("cap"));
        await OrgRulesAsync(fx, c, RsExport, ("csv_max_rows", 2));
        var (_, _, anas, bens) = await WeekAsync(c);

        var res = await PrintCsvAsync(c.Admin, c.Site, Tue);
        var csv = await R6a.CsvOkAsync(res, "capped schedule CSV");

        var present = 0;
        foreach (var wo in anas.Append(bens)) if (csv.Contains(await NumberAsync(fx, c.Org, wo), StringComparison.Ordinal)) present++;
        Assert.Equal(2, present);
        var headers = string.Join(" ", res.Headers.Concat(res.Content.Headers).Select(h => h.Key + ":" + string.Join(",", h.Value)));
        Assert.Matches(new Regex("cap|limit|truncat|more", RegexOptions.IgnoreCase), csv + " " + headers);
    }
}
