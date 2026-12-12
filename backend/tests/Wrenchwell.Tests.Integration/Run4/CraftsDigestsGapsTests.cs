using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R6b;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R6b, crafts (PLN-15 AC1-AC4; spec 7.6, ruling R-P4; forks K119, K126), the planning digests (PLN-10 spec 7.12, 11, 13 E19/E20; fork
/// K124) and the R6a gaps (fork K125: drop time from rule data, the qualification guard in the preview, the multi-day capacity spread, crew
/// capacity in the preview). Assumptions Q6-Q9 in R6bSupport, P1-P10 in R6aSupport, G1-G6 in R3Support; every test owns its organization.
/// Not here: the availability screen's craft column and the 4-week capacity-by-craft line (frontend), the removed frontend drop-time
/// constant (frontend unit).
/// Red until the round exists.
/// </summary>
public sealed class CraftsDigestsGapsTests(TestDatabase fx)
{
    private static string Key(string test) => $"r4r6b-cdg-{test}";

    private static DateOnly Today => R6a.Today();

    private static DateOnly Tue => R6a.NextWeekday(Today.AddDays(7), DayOfWeek.Tuesday);

    private static decimal Available(JsonObject board, JsonObject entry, DateOnly day)
    {
        var cell = R6a.CapacityOn(board, entry, day);
        Assert.True(cell is not null, $"the craft entry has a capacity cell on {R6a.Day(day)}: {entry.ToJsonString()}");
        return R6a.Hours(cell!, "availableHours");
    }

    // ============================================================================ PLN-15 crafts

    [Fact] // PLN-15-AC1 / K126: Ana holds Electrician (primary) and Millwright and works 8 h on Tuesday: capacity by craft counts her 8 h once, under Electrician; Millwright gets none of her hours
    public async Task PLN15_AC1_GivenTwoCraftsOnePrimary_WhenCapacityByCraftShown_ThenCountedOnceUnderPrimary()
    {
        var c = await R6a.CtxAsync(fx, Key("once"));
        var ana = await R6a.UserAsync(fx, c, "TEC", "ana", c.Site);
        await R6a.WorkingHoursOkAsync(c.Admin, ana.Id, c.Site, Today);
        var electrician = await CraftAsync(c, ana.Id, "Electrician");
        var millwright = await CraftAsync(c, ana.Id, "Millwright");
        await PrimaryAsync(fx, electrician.Qualification);

        var board = await R6a.BoardOkAsync(c.Admin, "week", Tue, "people", c.Site);

        Assert.True(HasCraftCapacity(board), $"the board carries capacity by craft (Q6): {board.ToJsonString()}");
        var e = CraftEntry(board, electrician.Name, electrician.Type);
        Assert.True(e is not null, "the Electrician craft has a capacity entry");
        Assert.Equal(8m, Available(board, e!, Tue));
        var m = CraftEntry(board, millwright.Name, millwright.Type);
        if (m is not null) Assert.Equal(0m, Available(board, m, Tue));
    }

    [Fact] // PLN-15-AC2 / K125 / K126 / WOM-11: the order's type requires Electrician; the preview to a person without it lists qualification_warned (not blocking) naming the craft; the save succeeds without a confirm and the assignment row records the warning code
    public async Task PLN15_AC2_GivenRequiredCraftMissing_WhenPreviewedAndSaved_ThenWarnedAndSaved()
    {
        var c = await R6a.CtxAsync(fx, Key("required"));
        var name = "Electrician " + Guid.NewGuid().ToString("N")[..4];
        var type = await R3bQa.QualTypeAsync(c.Admin, name);
        await R3bQa.SetTypeAsync(c.Admin, c.X.TypeCorrective, requiredQualifications: [type]);
        var ben = await R6a.UserAsync(fx, c, "TEC", "ben", c.Site);
        var wo = await OrderAsync(c);

        var preview = await R1b.OkAsync(await R6a.PreviewAsync(c.Admin, wo, R6a.At(Tue, 9), assignee: ben.Id), "schedule preview");

        var g = GuardOf(preview, GQualification);
        Assert.True(g is not null, $"the preview lists {GQualification}: {preview.ToJsonString()}");
        Assert.False(R6a.B(g!, "blocking"));
        Assert.Contains(name, R6a.S(g!, "message") ?? g!.ToJsonString(), StringComparison.Ordinal);
        Assert.False(R6a.B(preview, "blocked"));

        await R6a.ScheduleOkAsync(c.Admin, wo, R6a.At(Tue, 9), assignee: ben.Id);

        var row = await R3bQa.RowIdAsync(fx, c.Org, wo, user: ben.Id);
        Assert.NotEqual(Guid.Empty, row);
        var parts = (await R3bQa.RowAsync(fx, c.Org, row)).Split('|');
        Assert.Equal("active", parts[0]);
        Assert.True(int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) >= 1, $"the assignment row records the warning code: {string.Join('|', parts)}");
    }

    [Fact] // PLN-15-AC3 / K126: a retired craft is not offered (active qualification types) but the person's record still shows it (crafts route and the person's qualifications)
    public async Task PLN15_AC3_GivenRetiredCraft_WhenPickerAndOldRecordRead_ThenNotOfferedButShown()
    {
        var c = await R6a.CtxAsync(fx, Key("retired"));
        var ana = await R6a.UserAsync(fx, c, "TEC", "ana", c.Site);
        var craft = await CraftAsync(c, ana.Id, "Pipefitter");

        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await c.Admin.PostAsync($"/api/v1/qualification-types/{craft.Type}/deactivate", new { }));

        var offered = await WoQa.OkArrayAsync(await c.Admin.GetAsync("/api/v1/qualification-types?status=active"), "active qualification types");
        Assert.DoesNotContain(offered, t => (string?)t?["id"] == craft.Type.ToString());
        var own = await (await c.Admin.GetAsync($"/api/v1/users/{ana.Id}/qualifications")).Content.ReadAsStringAsync();
        Assert.Contains(craft.Name, own, StringComparison.Ordinal);
        var crafts = await R1b.OkAsync(await CraftsAsync(c.Admin, ana.Id), "GET person crafts");
        var listed = R1b.Items(crafts).FirstOrDefault(x => (string?)x["qualificationId"] == craft.Qualification.ToString());
        Assert.True(listed is not null, $"the old record still shows the retired craft: {crafts.ToJsonString()}");
        Assert.True(R6a.B(listed!, "retired"), "the craft is marked retired");
    }

    [Fact] // PLN-15-AC4 / spec 8 / E13: setting the primary craft needs scheduling.availability: an Auditor gets 403 and nothing is written; another organization's administrator reading or editing this person's crafts gets 404; a Planner sets it (audited scheduling.availability.edited)
    public async Task PLN15_AC4_GivenNoRightOrOtherOrg_WhenCraftsEdited_Then403Or404AndNothingWritten()
    {
        var c = await R6a.CtxAsync(fx, Key("perm"));
        var other = await R6a.CtxAsync(fx, Key("perm-other"));
        var auditor = await R6a.UserAsync(fx, c, "AUD", "aud");
        var planner = await R6a.UserAsync(fx, c, "PLN", "pln");
        var ana = await R6a.UserAsync(fx, c, "TEC", "ana", c.Site);
        var craft = await CraftAsync(c, ana.Id, "Electrician");
        var before = await R6a.OrgAuditAsync(fx, c.Org, SchedulingEvents.AvailabilityEdited);

        await R2Pm.ForbiddenAsync(await SetPrimaryAsync(auditor.Client, ana.Id, craft.Qualification), "auditor sets a primary craft");
        await R2Pm.NotFoundAsync(await SetPrimaryAsync(other.Admin, ana.Id, craft.Qualification), "other org sets a primary craft");
        await R2Pm.NotFoundAsync(await CraftsAsync(other.Admin, ana.Id), "other org reads a person's crafts");
        Assert.False(await IsPrimaryAsync(fx, c.Org, craft.Qualification) ?? false, "nothing was written");
        Assert.Equal(before, await R6a.OrgAuditAsync(fx, c.Org, SchedulingEvents.AvailabilityEdited));

        await R6a.OkAsync(await SetPrimaryAsync(planner.Client, ana.Id, craft.Qualification), "planner sets the primary craft");
        Assert.True(await IsPrimaryAsync(fx, c.Org, craft.Qualification));
        Assert.Equal(before + 1, await R6a.OrgAuditAsync(fx, c.Org, SchedulingEvents.AvailabilityEdited));
    }

    // ============================================================================ K124 digests

    [Fact] // K124 / spec 7.12 / 7.8: the planner digest of the site-local day lists the not-ready scheduled order of the day and the day's break-in; run twice the same morning it is still ONE schedule_digest_planner per planner; no recipient gets two
    public async Task K124_GivenNotReadyOrderAndBreakIn_WhenJobRunsTwice_ThenOnePlannerDigestListingBoth()
    {
        var c = await R6a.CtxAsync(fx, Key("planner"));
        var planner = await R6a.UserAsync(fx, c, "PLN", "pln", c.Site);
        var tec = await R6a.UserAsync(fx, c, "TEC", "tec", c.Site);
        var notReady = await OrderAsync(c, title: "Not ready today (QA R6b)");
        await BackdateAsync(fx, notReady, 2);
        await R6a.ScheduleOkAsync(c.Admin, notReady, R6a.At(Today, 10), assignee: tec.Id);
        var week = R6a.FutureMonday();
        await R6a.FrozenWeekAsync(fx, c.Org, c.Site, week);
        var breakIn = await R6a.EmergencyAsync(c);
        await R6a.ScheduleOkAsync(c.Admin, breakIn, R6a.At(week.AddDays(1), 9), reasonCode: await R6a.ReasonCodeAsync(fx, c.Org), reasonText: "Burst pipe (synthetic)",
            confirm: [R6a.GFrozen]);
        R3Pm.Logs.Lines.Clear();

        var at = DigestAt(Today);
        await R3Pm.RemindAsync(c.Org, at);
        await R3Pm.RemindAsync(c.Org, at.AddMinutes(20));

        var digest = Assert.Single(await R6a.NoticesAsync(fx, c.Org, planner.Id, NDigestPlanner));
        var text = Bodies([digest]);
        Assert.Contains(await NumberAsync(fx, c.Org, notReady), text, StringComparison.Ordinal);
        Assert.Contains(await NumberAsync(fx, c.Org, breakIn), text, StringComparison.Ordinal);
        Assert.All((await R6a.NoticesPerRecipientAsync(fx, c.Org, NDigestPlanner)).Values, n => Assert.Equal(1L, n));
        Assert.DoesNotContain(planner.Email, R3Pm.Logs.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // K124 / spec 7.12 / E19 / CSE-17: the technician digest lists today's and the overdue assigned order in ONE schedule_digest_technician even when the job runs twice; no address in the run's logs
    public async Task K124_GivenTodayAndOverdueOrders_WhenJobRunsTwice_ThenOneTechnicianDigest()
    {
        var c = await R6a.CtxAsync(fx, Key("tech"));
        var tec = await R6a.UserAsync(fx, c, "TEC", "tec", c.Site);
        var today = await OrderAsync(c, title: "Today (QA R6b)");
        var overdue = await OrderAsync(c, title: "Overdue (QA R6b)");
        await BackdateAsync(fx, today, 2);
        await BackdateAsync(fx, overdue, 10);
        await R6a.ScheduleOkAsync(c.Admin, today, R6a.At(Today, 15), assignee: tec.Id);
        await R6a.ScheduleOkAsync(c.Admin, overdue, R6a.At(Today.AddDays(-3), 9), assignee: tec.Id);
        R3Pm.Logs.Lines.Clear();

        var at = DigestAt(Today);
        await R3Pm.RemindAsync(c.Org, at);
        await R3Pm.RemindAsync(c.Org, at.AddMinutes(20));

        var digest = Assert.Single(await R6a.NoticesAsync(fx, c.Org, tec.Id, NDigestTechnician));
        var text = Bodies([digest]);
        Assert.Contains(await NumberAsync(fx, c.Org, today), text, StringComparison.Ordinal);
        Assert.Contains(await NumberAsync(fx, c.Org, overdue), text, StringComparison.Ordinal);
        Assert.DoesNotContain(tec.Email, R3Pm.Logs.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(tec.Email, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // K124 / spec 5 scheduling.digest: with the organization's digest_max_items 2, three orders make one digest with two lines and "and 1 more"
    public async Task K124_GivenMoreItemsThanMax_WhenDigestBuilt_ThenAndNMore()
    {
        var c = await R6a.CtxAsync(fx, Key("more"));
        await OrgRulesAsync(fx, c, RsDigest, ("digest_max_items", 2));
        var tec = await R6a.UserAsync(fx, c, "TEC", "tec", c.Site);
        foreach (var h in new[] { 13, 14, 15 })
        {
            var wo = await OrderAsync(c, title: $"Order at {h} (QA R6b)", hours: 0.5m);
            await BackdateAsync(fx, wo, 2);
            await R6a.ScheduleOkAsync(c.Admin, wo, R6a.At(Today, h), assignee: tec.Id);
        }

        await R3Pm.RemindAsync(c.Org, DigestAt(Today));

        var digest = Assert.Single(await R6a.NoticesAsync(fx, c.Org, tec.Id, NDigestTechnician));
        Assert.Matches(new Regex(@"and\s+1\s+more", RegexOptions.IgnoreCase), Bodies([digest]));
    }

    // ============================================================================ K125 R6a gaps

    [Fact] // K125 / spec 5 scheduling.board v2: the board answers defaultDropLocalTime from rule data: 08:00 by default, 07:30 with the organization's own value
    public async Task K125_GivenBoardRule_WhenBoardRead_ThenDefaultDropLocalTimeFromRuleData()
    {
        var plain = await R6a.CtxAsync(fx, Key("drop"));
        var own = await R6a.CtxAsync(fx, Key("drop-own"));
        await OrgRulesAsync(fx, own, RsBoard, ("default_drop_local_time", "07:30"));

        Assert.StartsWith("08:00", R6a.S(await R6a.BoardOkAsync(plain.Admin, "week", Tue, "people", plain.Site), "defaultDropLocalTime") ?? string.Empty, StringComparison.Ordinal);
        Assert.StartsWith("07:30", R6a.S(await R6a.BoardOkAsync(own.Admin, "week", Tue, "people", own.Site), "defaultDropLocalTime") ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // K125 / scheduling.capacity v2 multi_day_spread even_working_days: a 12 h order from Tuesday 08:00 to Thursday 16:00 counts 4 h on each of its three working days
    public async Task K125_GivenThreeDayOrder_WhenBoardRead_ThenEstimateSpreadEvenly()
    {
        var c = await R6a.CtxAsync(fx, Key("spread"));
        var ana = await R6a.UserAsync(fx, c, "TEC", "ana", c.Site);
        await R6a.WorkingHoursOkAsync(c.Admin, ana.Id, c.Site, Today);
        var wo = await OrderAsync(c, hours: 12m);

        await R6a.ScheduleOkAsync(c.Admin, wo, R6a.At(Tue, 8), assignee: ana.Id, duration: 56m);

        var board = await R6a.BoardOkAsync(c.Admin, "week", Tue, "people", c.Site);
        var row = R6a.RowOf(board, ana.Id)!;
        foreach (var d in new[] { Tue, Tue.AddDays(1), Tue.AddDays(2) })
            Assert.Equal(4m, R6a.Hours(R6a.CapacityOn(board, row, d)!, "scheduledHours"));
    }

    [Fact] // K125 / spec 7.6 / Q9: the preview of a crew order shows the crew's capacity: two members with 8 h each on Tuesday -> 16 h available
    public async Task K125_GivenCrewOfTwo_WhenCrewPreviewed_ThenCapacityIsTheSum()
    {
        var c = await R6a.CtxAsync(fx, Key("crew"));
        var ana = await R6a.UserAsync(fx, c, "TEC", "ana", c.Site);
        var ben = await R6a.UserAsync(fx, c, "TEC", "ben", c.Site);
        await R6a.WorkingHoursOkAsync(c.Admin, ana.Id, c.Site, Today);
        await R6a.WorkingHoursOkAsync(c.Admin, ben.Id, c.Site, Today);
        var team = await Rb.TeamAsync(c.Admin, "QA crew", c.Site, ana.Id, ben.Id);
        var wo = await OrderAsync(c, hours: 2m);

        var preview = await R1b.OkAsync(await CrewPreviewAsync(c.Admin, wo, R6a.At(Tue, 9), team), "crew schedule preview");

        Assert.True(preview["capacity"] is JsonObject, $"the crew preview carries capacity: {preview.ToJsonString()}");
        Assert.Equal(16m, R6a.Hours(preview["capacity"]!.AsObject(), "availableHours"));
    }
}
