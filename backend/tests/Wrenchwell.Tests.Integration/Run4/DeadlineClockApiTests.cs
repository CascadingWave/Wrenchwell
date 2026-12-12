using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R1b;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R1b, deadline clocks on work orders (PMS-21 AC1-AC7; Clocks spec 4.2, 6.2 DC1/DC3-DC8/DC10, 6.3, 7.2, 14 E1/E2/E15/E17/E20/E21/E22;
/// PLN-09-AC7). Routes (Developer's R1b contract, all under /api/v1, existing work_orders verbs, CK-C3; the order's site decides; out-of-site 404):
///   GET  /work-orders/{id}/clocks                                   -> { response, deadlines: [...] }                  work_orders.view
///   POST /work-orders/{id}/clocks                                   -> 201 deadline view (200 on an idempotent replay)   work_orders.edit
///   POST /work-orders/{id}/clocks/{clockId}/extensions              -> extension requested                              work_orders.edit
///   POST /work-orders/{id}/clocks/{clockId}/extensions/{e}/decide   -> approve or refuse (not the requester)            work_orders.approve
///   POST /work-orders/{id}/clocks/{clockId}/extensions/{e}/withdraw -> requester only, while requested
///   POST /work-orders/{id}/clocks/{clockId}/corrections             -> append-only correction, due recomputed           work_orders.correct
///   POST /work-orders/{id}/clocks/{clockId}/close                   -> closed with reason                               work_orders.close
/// Closing the order satisfies its open deadline clocks and starts the next clock of a chained template (DC6, DC7). Breach is the clock job
/// (DC5), driven through <see cref="R1bQa.RunClockJobAsync"/> (the Run 3 ClockHardeningTests pattern, IClock shifted).
/// The response clock (rule_type minutes) is unchanged; its tests are the untouched Run 3 WorkOrderClockTests and ClockHardeningTests.
/// QA assumptions beyond the contract: see <see cref="R1b"/> A1-A4; the deadline view carries a boolean "late" once satisfied (contract
/// gap: the brief names the late flag, not its JSON name). Red until the round exists.
/// </summary>
public sealed class DeadlineClockApiTests(TestDatabase fx)
{
    private static DateOnly Local(DateTimeOffset instant, string zone = Chicago) => SiteDateMath.ToSiteLocalDate(instant, zone);

    private static async Task<Guid> DraftAsync(WoQa.Ctx x) => WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));

    private static async Task<Guid> TemplateIdAsync(WoQa.Ctx x, Dictionary<string, object?> version, Guid? next = null) => Id(await TemplateAsync(x.Admin, version, next));

    /// <summary>An order In progress worked by a technician on a low-risk asset (so completion and close need no second person).</summary>
    private async Task<(Guid Wo, R3bQa.U Tec)> InProgressAsync(WoQa.Ctx x, string who)
    {
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", who, x.O.Org.SiteId);
        var asset = await R6aQa.LowRiskAssetAsync(fx, x, "Low-risk fan " + who);
        return (await R6aQa.InProgressAsync(fx, x, tec, x.TypeRoutinePm, [asset]), tec);
    }

    private async Task CompleteAndCloseAsync(WoQa.Ctx x, Guid wo, R3bQa.U tec)
    {
        await R6aQa.CompleteOkAsync(tec.Client, wo, await R6aQa.CloseoutBodyForAsync(tec.Client, wo));
        if (await fx.DbStatusAsync(x.Org, wo) != "closed") await WoQa.OkAsync(await R6aQa.CloseAsync(x.Admin, wo), "close");
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, wo));
    }

    // ============================================================================ DC1 start (PMS-21 AC1/AC6/AC5; spec 4.2, 7.2)

    [Fact] // DC1 / spec 7.2: an administrator starts a 30-day clock now: 201 with template, version 1, start local date in the site zone, due = start + 30, status running, explanation stored; the panel lists it beside the response clock; workorders.clock.started once
    public async Task PMS21_DC1_GivenActiveTemplate_WhenClockStarted_Then201ViewWithSiteLocalDatesAndAudited()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-start");
        var today = LocalToday(Chicago);
        var template = await TemplateAsync(x.Admin, ClockVersion(30, effectiveFrom: today));
        var tid = Id(template);
        var wo = await DraftAsync(x);
        var now = DateTimeOffset.UtcNow;
        var start = Local(now);

        var view = await StartClockOkAsync(x.Admin, wo, tid, now);

        Assert.Equal(tid.ToString(), (string?)view["templateId"]);
        Assert.Equal((string?)template["code"], (string?)view["templateCode"]);
        Assert.Equal(1, (int)view["version"]!);
        Assert.Equal(start, ParseDay(view["startLocalDate"]));
        Assert.Equal(Chicago, (string?)view["siteTzId"]);
        Assert.Equal(start.AddDays(30), ParseDay(view["dueLocalDate"]));
        Assert.Equal("running", (string?)view["status"]);
        Assert.False((bool)view["regulated"]!);
        Assert.Equal(0, (int)view["linkIndex"]!);
        Assert.Null(view["chainParentClockId"]);
        Assert.StartsWith("manual:", (string?)view["startEventRef"] ?? string.Empty, StringComparison.Ordinal);
        Assert.NotEmpty(view["explanation"]!.AsArray());

        var panel = await ClocksAsync(x.Admin, wo);
        Assert.NotNull(panel["response"]); // the response clock (minutes) is still there, unchanged
        Assert.Single(Deadlines(panel));
        var row = await ClockRowAsync(fx, x.Org, Id(view));
        Assert.Equal("deadline", (string?)row["rule_type"]);
        Assert.Equal(Day(start.AddDays(30)), (string?)row["due_local_date"]);
        Assert.Equal(Chicago, (string?)row["site_tz_id"]);
        Assert.Equal(1L, await DeadlineAuditAsync(fx, x.Org, ClockStarted, wo));
    }

    [Fact] // DC1 / E15: the same template, start event ref and link 0 posted twice is ONE clock: the replay answers 200 with the same id and writes no second audit
    public async Task PMS21_E15_GivenSameStartEventTwice_WhenPosted_ThenOneClockAndOneAudit()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-idem");
        var tid = await TemplateIdAsync(x, ClockVersion(30, effectiveFrom: LocalToday(Chicago)));
        var wo = await DraftAsync(x);
        var now = DateTimeOffset.UtcNow;

        var first = await StartClockOkAsync(x.Admin, wo, tid, now, "event:leak-report-118");
        var again = await OkAsync(await StartClockAsync(x.Admin, wo, tid, now, "event:leak-report-118"), "idempotent replay");

        Assert.Equal(Id(first), Id(again));
        Assert.Equal(1L, await DeadlineRowsAsync(fx, x.Org, wo));
        Assert.Equal(1L, await DeadlineAuditAsync(fx, x.Org, ClockStarted, wo));
    }

    [Fact] // PMS-21-AC1: a start at 23:30 local: "start day not counted" gives start + 30, "start day counted" gives start + 29; only template data differs; each explanation is stored
    public async Task PMS21_AC1_GivenStartDayCountedOrNot_WhenStartedAt2330Local_ThenDueDiffersByTemplateDataOnly()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-ac1");
        var today = LocalToday(Chicago);
        var notCounted = await TemplateIdAsync(x, ClockVersion(30, effectiveFrom: today, startDayCounts: false));
        var counted = await TemplateIdAsync(x, ClockVersion(30, effectiveFrom: today, startDayCounts: true));
        await BackdateTemplateAsync(fx, notCounted, today.AddDays(-30));
        await BackdateTemplateAsync(fx, counted, today.AddDays(-30));
        var wo = await DraftAsync(x);
        await BackdateOrderAsync(fx, wo, 3);
        var startDay = today.AddDays(-1);
        var startAt = SiteDateMath.ResolveLocalTime(startDay, new TimeOnly(23, 30), Chicago);

        var a = await StartClockOkAsync(x.Admin, wo, notCounted, startAt, "event:ac1-a");
        var b = await StartClockOkAsync(x.Admin, wo, counted, startAt, "event:ac1-b");

        Assert.Equal(startDay, ParseDay(a["startLocalDate"]));
        Assert.Equal(startDay, ParseDay(b["startLocalDate"])); // the UTC date of 23:30 Chicago is the next day; the local date wins (E1)
        Assert.Equal(startDay.AddDays(30), ParseDay(a["dueLocalDate"]));
        Assert.Equal(startDay.AddDays(29), ParseDay(b["dueLocalDate"]));
        Assert.NotEmpty(a["explanation"]!.AsArray());
        Assert.NotEqual(a["explanation"]!.ToJsonString(), b["explanation"]!.ToJsonString()); // the explanation names the rule
    }

    [Fact] // PMS-21-AC6 / E2: a site in Pacific/Auckland and a start at 00:30 local (UTC still the day before): the start counts as the LOCAL date, due from it, the clock keeps the zone label
    public async Task PMS21_AC6_GivenAucklandSite_WhenStartedJustAfterLocalMidnight_ThenLocalDateWins()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-akl");
        await SetSiteZoneSqlAsync(fx, x.O.Org.SiteId, Auckland);
        var today = LocalToday(Auckland);
        var tid = await TemplateIdAsync(x, ClockVersion(30, effectiveFrom: LocalToday(Chicago)));
        await BackdateTemplateAsync(fx, tid, today.AddDays(-30));
        var wo = await DraftAsync(x);
        await BackdateOrderAsync(fx, wo, 3);
        var day = today.AddDays(-1);
        var startAt = SiteDateMath.ResolveLocalTime(day, new TimeOnly(0, 30), Auckland);
        Assert.Equal(day.AddDays(-1), DateOnly.FromDateTime(startAt.UtcDateTime)); // control: the UTC date is the day before

        var view = await StartClockOkAsync(x.Admin, wo, tid, startAt);

        Assert.Equal(day, ParseDay(view["startLocalDate"]));
        Assert.Equal(day.AddDays(30), ParseDay(view["dueLocalDate"]));
        Assert.Equal(Auckland, (string?)view["siteTzId"]);
    }

    [Fact] // PMS-21-AC5 / CT3: three clocks run on version 1; version 2 (45 days) is published; the three still read version 1 with their original due dates; a new clock uses version 2
    public async Task PMS21_AC5_GivenThreeClocksOnVersion1_WhenVersion2Published_ThenTheyKeepVersion1AndNewClockUsesVersion2()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-pin");
        var today = LocalToday(Chicago);
        var template = await TemplateAsync(x.Admin, ClockVersion(30, effectiveFrom: today));
        var tid = Id(template);
        await BackdateTemplateAsync(fx, tid, today.AddDays(-30)); // so version 2 may start today (K27: after the current version's start, not in the past)
        var wo = await DraftAsync(x);
        var now = DateTimeOffset.UtcNow;
        var start = Local(now);
        var running = new List<Guid>();
        foreach (var e in new[] { "event:pin-a", "event:pin-b", "event:pin-c" }) running.Add(Id(await StartClockOkAsync(x.Admin, wo, tid, now, e)));

        var current = await OkAsync(await x.Admin.GetAsync($"{Templates}/{tid}"), "GET template");
        await OkAsync(await x.Admin.PostAsync($"{Templates}/{tid}/versions", new Dictionary<string, object?>
        {
            ["version"] = ClockVersion(45, effectiveFrom: today), ["reason"] = "Procedure revision B", ["rowVersion"] = (int)current["rowVersion"]!,
        }), "publish version 2");

        var panel = await ClocksAsync(x.Admin, wo);
        foreach (var id in running)
        {
            var d = DeadlineOf(panel, id);
            Assert.Equal(1, (int)d["version"]!);
            Assert.Equal(start.AddDays(30), ParseDay(d["dueLocalDate"]));
            Assert.Equal("1", ((JsonValue)(await ClockRowAsync(fx, x.Org, id))["clock_template_version"]!).ToString());
        }

        var fresh = await StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow, "event:pin-d");
        Assert.Equal(2, (int)fresh["version"]!);
        Assert.Equal(Local(DateTimeOffset.UtcNow).AddDays(45), ParseDay(fresh["dueLocalDate"]));
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM audit.audit_event WHERE action = 'clocks.template.versioned'
            AND (entity_id = @t OR entity_id IN (SELECT id FROM app.clock_template_version WHERE template_id = @t))
            """, ("t", tid)));
    }

    [Fact] // DC1 guard: a template whose version starts in the future is not effective for today's start: 409 clk_not_effective, nothing stored, no audit
    public async Task PMS21_DC1_GivenTemplateNotYetEffective_WhenStarted_Then409NotEffective()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-noteff");
        var tid = await TemplateIdAsync(x, ClockVersion(30, effectiveFrom: LocalToday(Chicago).AddDays(10)));
        var wo = await DraftAsync(x);

        await CodeAsync(await StartClockAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow), HttpStatusCode.Conflict, NotEffectiveCode, "start before the version is in force");

        Assert.Equal(0L, await DeadlineRowsAsync(fx, x.Org, wo));
        Assert.Equal(0L, await DeadlineAuditAsync(fx, x.Org, ClockStarted, wo));
    }

    [Fact] // E17: a retired template starts no new clock: 409 clk_invalid_transition, nothing stored
    public async Task PMS21_E17_GivenRetiredTemplate_WhenStarted_Then409InvalidTransition()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-retired");
        var template = await TemplateAsync(x.Admin, ClockVersion(30, effectiveFrom: LocalToday(Chicago)));
        var tid = Id(template);
        await OkAsync(await x.Admin.PostAsync($"{Templates}/{tid}/retire", new Dictionary<string, object?>
        {
            ["reason"] = "Replaced", ["rowVersion"] = (int)template["rowVersion"]!,
        }), "retire");
        var wo = await DraftAsync(x);

        await CodeAsync(await StartClockAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow), HttpStatusCode.Conflict, InvalidTransitionCode, "start on a retired template");
        Assert.Equal(0L, await DeadlineRowsAsync(fx, x.Org, wo));
    }

    [Fact] // checklist floor: a start without templateId is a 422 on templateId (400 accepted); an unknown template id is refused (404 or 422); nothing stored
    public async Task PMS21_DC1_GivenMissingOrUnknownTemplate_WhenStarted_ThenRefusedNothingStored()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-bad");
        var wo = await DraftAsync(x);

        var missing = await x.Admin.PostAsync($"{Wo}/{wo}/clocks", new Dictionary<string, object?> { ["startAt"] = DateTimeOffset.UtcNow });
        if (missing.StatusCode != HttpStatusCode.BadRequest) await FieldErrorAsync(missing, "no templateId", "templateId"); // a malformed body (400) is accepted
        var unknown = await StartClockAsync(x.Admin, wo, R3.NewId(), DateTimeOffset.UtcNow);
        Assert.True(unknown.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity, $"unknown template: {(int)unknown.StatusCode}");
        Assert.Equal(0L, await DeadlineRowsAsync(fx, x.Org, wo));
    }

    // ============================================================================ DC6 + DC7 chain on close (PMS-21-AC2)

    [Fact] // PMS-21-AC2 / DC6 / DC7: closing the order satisfies the 30-day leak repair clock and starts the 10-day verification clock (link 1, parent = first, start = the close instant, its own due); the first clock's start and due are unchanged; started twice, stopped once
    public async Task PMS21_AC2_GivenChainedTemplate_WhenOrderClosed_ThenFirstSatisfiedAndNextStartedFromClose()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-chain");
        var today = LocalToday(Chicago);
        var verification = await TemplateIdAsync(x, ClockVersion(10, effectiveFrom: today));
        var leak = await TemplateIdAsync(x, ClockVersion(30, effectiveFrom: today), next: verification);
        var (wo, tec) = await InProgressAsync(x, "chain");
        var first = Id(await StartClockOkAsync(x.Admin, wo, leak, DateTimeOffset.UtcNow));
        var before = await ClockRowAsync(fx, x.Org, first);

        await CompleteAndCloseAsync(x, wo, tec);

        var closedAt = DateTimeOffset.Parse((string)(await R6aQa.OrderRowAsync(fx, x.Org, wo))["last_closed_at"]!, System.Globalization.CultureInfo.InvariantCulture);
        var panel = await ClocksAsync(x.Admin, wo);
        Assert.Equal(2, Deadlines(panel).Length);
        var a = DeadlineOf(panel, first);
        Assert.Equal("satisfied", (string?)a["status"]);
        var after = await ClockRowAsync(fx, x.Org, first);
        Assert.NotNull((string?)after["satisfied_at"]);
        foreach (var col in new[] { "started_at", "start_local_date", "due_local_date", "start_event_ref", "clock_template_version" })
        {
            Assert.Equal(before[col]?.ToJsonString(), after[col]?.ToJsonString()); // the first clock's record is unchanged
        }

        var b = Deadlines(panel).Single(d => (string?)d["id"] != first.ToString());
        Assert.Equal(verification.ToString(), (string?)b["templateId"]);
        Assert.Equal(1, (int)b["linkIndex"]!);
        Assert.Equal(first.ToString(), (string?)b["chainParentClockId"]);
        Assert.Equal("running", (string?)b["status"]);
        var bStart = DateTimeOffset.Parse((string)b["startedAt"]!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True((bStart - closedAt).Duration() < TimeSpan.FromSeconds(5), $"the next clock starts at the close instant ({bStart:o} vs {closedAt:o})");
        Assert.Equal(Local(closedAt), ParseDay(b["startLocalDate"]));
        Assert.Equal(Local(closedAt).AddDays(10), ParseDay(b["dueLocalDate"]));
        Assert.Equal(2L, await DeadlineAuditAsync(fx, x.Org, ClockStarted, wo));
        Assert.True(await DeadlineAuditAsync(fx, x.Org, ClockStopped, wo) >= 1, "the satisfied clock is stopped (audited)");
    }

    [Fact] // PLN-09-AC7 / DC6: at an Auckland site an order closed after the due LOCAL date is late even when the UTC date still equals the due date (exercised whenever the run is after 11:00 UTC); satisfied with late true
    public async Task PLN09_AC7_GivenAucklandSiteAndDueYesterdayLocal_WhenOrderClosed_ThenSatisfiedLateByLocalDate()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-akl-late");
        await SetSiteZoneSqlAsync(fx, x.O.Org.SiteId, Auckland);
        var tid = await TemplateIdAsync(x, ClockVersion(30, effectiveFrom: LocalToday(Chicago)));
        await BackdateTemplateAsync(fx, tid, LocalToday(Auckland).AddDays(-30));
        var (wo, tec) = await InProgressAsync(x, "akllate");
        var clock = Id(await StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow));
        var due = LocalToday(Auckland).AddDays(-1); // equals today's UTC date when UTC is past 11:00 (Auckland +13): the AC7 edge
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_clock SET due_local_date = @d WHERE id = @c", ("d", due), ("c", clock));

        await CompleteAndCloseAsync(x, wo, tec);

        var d = DeadlineOf(await ClocksAsync(x.Admin, wo), clock);
        Assert.Equal("satisfied", (string?)d["status"]);
        Assert.True((bool?)d["late"] ?? false, $"late by the site-local date: {d.ToJsonString()}");
        Assert.Equal(Auckland, (string?)d["siteTzId"]);
    }

    // ============================================================================ DC3 / DC4 extensions (PMS-21-AC3; 6.3; E20, E21)

    [Fact] // PMS-21-AC3 / E20 / E21: 30-day length, cap 120: an extension to day 130 is refused naming the cap (nothing stored); day 100 with a reason is stored as requested (due unchanged); the requester cannot decide (403 wo_separation_of_duties); another approver approves: extended, due = day 100; retargeted audited
    public async Task PMS21_AC3_GivenCap120_WhenExtendingBeyondThenWithin_ThenRefusedThenRequestedAndApprovedByAnother()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-ext");
        var tid = await TemplateIdAsync(x, ClockVersion(30, extensionMaxCount: 2, extensionCapDays: 120, effectiveFrom: LocalToday(Chicago)));
        var wo = await DraftAsync(x);
        var view = await StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow);
        var clock = Id(view);
        var start = ParseDay(view["startLocalDate"]);

        var beyond = await FieldErrorAsync(await ExtendAsync(x.Admin, wo, clock, start.AddDays(130), "Waiting for parts"), "beyond the cap", "newDueLocalDate");
        Assert.Contains(Day(start.AddDays(120)), beyond, StringComparison.Ordinal); // the message names the cap
        Assert.Equal(0L, await ExtensionRowsAsync(fx, x.Org, clock));
        Assert.Equal(0L, await DeadlineAuditAsync(fx, x.Org, ClockRetargeted, wo));

        var requested = await x.Admin.PostAsync($"{Wo}/{wo}/clocks/{clock}/extensions", new Dictionary<string, object?>
        {
            ["newDueLocalDate"] = Day(start.AddDays(100)), ["reason"] = "Waiting for the replacement valve",
        });
        Assert.True(requested.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"extension request: {(int)requested.StatusCode} {await requested.Content.ReadAsStringAsync()}");
        var d = DeadlineOf(await ClocksAsync(x.Admin, wo), clock);
        var ext = Assert.Single(Items(d, "extensions"));
        Assert.Equal("requested", (string?)ext["status"]);
        Assert.Equal("Waiting for the replacement valve", (string?)ext["reason"]);
        Assert.Equal(start.AddDays(100), ParseDay(ext["newDueLocalDate"]));
        Assert.Equal(LocalToday(Chicago), ParseDay(ext["requestDate"]));
        Assert.Contains(x.O.Org.AdminId.ToString(), ext["requestedBy"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(start.AddDays(30), ParseDay(d["dueLocalDate"])); // takes effect only when approved
        Assert.Equal("running", (string?)d["status"]);
        var extId = Id(ext);

        await CodeAsync(await DecideAsync(x.Admin, wo, clock, extId, approve: true), HttpStatusCode.Forbidden, SeparationCode, "the requester decides");
        Assert.Equal("requested", (string?)Items(DeadlineOf(await ClocksAsync(x.Admin, wo), clock), "extensions").Single()["status"]);

        var admin2 = await fx.Admin2Async(x.O);
        var decided = await admin2.PostAsync($"{Wo}/{wo}/clocks/{clock}/extensions/{extId}/decide", new Dictionary<string, object?>
        {
            ["approve"] = true, ["reason"] = "Vendor lead time confirmed",
        });
        Assert.True(decided.StatusCode == HttpStatusCode.OK, $"decide: {(int)decided.StatusCode} {await decided.Content.ReadAsStringAsync()}");

        d = DeadlineOf(await ClocksAsync(x.Admin, wo), clock);
        Assert.Equal("extended", (string?)d["status"]);
        Assert.Equal(start.AddDays(100), ParseDay(d["dueLocalDate"]));
        ext = Items(d, "extensions").Single();
        Assert.Equal("approved", (string?)ext["status"]);
        Assert.Contains(x.O.Admin2Id.ToString(), ext["decidedBy"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("Vendor lead time confirmed", (string?)ext["decisionReason"]);
        Assert.True(await DeadlineAuditAsync(fx, x.Org, ClockRetargeted, wo) >= 2, "request and decision are both workorders.clock.retargeted");
        Assert.Contains("extension", await DeadlineAuditTextAsync(fx, x.Org, ClockRetargeted, wo), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // E20: extension_max_count 0 means no extension at all: refused on newDueLocalDate, nothing stored
    public async Task PMS21_E20_GivenMaxCountZero_WhenExtending_ThenRefusedNothingStored()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-ext0");
        var tid = await TemplateIdAsync(x, ClockVersion(30, extensionMaxCount: 0, extensionCapDays: 120, effectiveFrom: LocalToday(Chicago)));
        var wo = await DraftAsync(x);
        var view = await StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow);

        await FieldErrorAsync(await ExtendAsync(x.Admin, wo, Id(view), ParseDay(view["startLocalDate"]).AddDays(40), "Need more time"), "no extensions allowed", "newDueLocalDate");
        Assert.Equal(0L, await ExtensionRowsAsync(fx, x.Org, Id(view)));
    }

    [Fact] // E20: with extension_max_count 1 a second request after an approved one is refused on newDueLocalDate (count reached)
    public async Task PMS21_E20_GivenMaxCountReached_WhenExtendingAgain_ThenRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-ext1");
        var tid = await TemplateIdAsync(x, ClockVersion(30, extensionMaxCount: 1, extensionCapDays: 120, effectiveFrom: LocalToday(Chicago)));
        var wo = await DraftAsync(x);
        var view = await StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow);
        var clock = Id(view);
        var start = ParseDay(view["startLocalDate"]);
        var first = await ExtendAsync(x.Admin, wo, clock, start.AddDays(60), "Parts late");
        Assert.True(first.IsSuccessStatusCode, $"first extension: {(int)first.StatusCode}");
        var ext = Id(Items(DeadlineOf(await ClocksAsync(x.Admin, wo), clock), "extensions").Single());
        await OkAsync(await DecideAsync(await fx.Admin2Async(x.O), wo, clock, ext, approve: true), "approve");

        await FieldErrorAsync(await ExtendAsync(x.Admin, wo, clock, start.AddDays(90), "Parts late again"), "count reached", "newDueLocalDate");
        Assert.Equal(1L, await ExtensionRowsAsync(fx, x.Org, clock));
    }

    [Fact] // 6.3: a refused extension leaves the clock running on its due date; a requester withdraws a pending request (another user cannot: 403 or 409); a withdrawn request cannot be withdrawn again (409)
    public async Task PMS21_63_GivenPendingRequests_WhenRefusedOrWithdrawn_ThenDueUnchangedAndOnlyRequesterWithdraws()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-ext-wd");
        var tid = await TemplateIdAsync(x, ClockVersion(30, extensionMaxCount: 3, extensionCapDays: 120, effectiveFrom: LocalToday(Chicago)));
        var wo = await DraftAsync(x);
        var view = await StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow);
        var clock = Id(view);
        var start = ParseDay(view["startLocalDate"]);
        var admin2 = await fx.Admin2Async(x.O);

        Assert.True((await ExtendAsync(x.Admin, wo, clock, start.AddDays(50), "Parts late")).IsSuccessStatusCode);
        var e1 = Id(Items(DeadlineOf(await ClocksAsync(x.Admin, wo), clock), "extensions").Single());
        await OkAsync(await DecideAsync(admin2, wo, clock, e1, approve: false, reason: "Use the loan unit instead"), "refuse");
        var d = DeadlineOf(await ClocksAsync(x.Admin, wo), clock);
        Assert.Equal("running", (string?)d["status"]);
        Assert.Equal(start.AddDays(30), ParseDay(d["dueLocalDate"]));
        Assert.Equal("refused", (string?)Items(d, "extensions").Single(e => Id(e) == e1)["status"]);

        Assert.True((await ExtendAsync(x.Admin, wo, clock, start.AddDays(45), "Contractor delayed")).IsSuccessStatusCode);
        var e2 = Id(Items(DeadlineOf(await ClocksAsync(x.Admin, wo), clock), "extensions").Single(e => (string?)e["status"] == "requested"));
        var other = await WithdrawAsync(admin2, wo, clock, e2);
        Assert.True(other.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Conflict, $"another user withdraws: {(int)other.StatusCode}");
        await OkAsync(await WithdrawAsync(x.Admin, wo, clock, e2), "requester withdraws");
        Assert.Equal("withdrawn", (string?)Items(DeadlineOf(await ClocksAsync(x.Admin, wo), clock), "extensions").Single(e => Id(e) == e2)["status"]);
        Assert.Equal(HttpStatusCode.Conflict, (await WithdrawAsync(x.Admin, wo, clock, e2)).StatusCode);
        Assert.Equal(start.AddDays(30), ParseDay(DeadlineOf(await ClocksAsync(x.Admin, wo), clock)["dueLocalDate"]));
    }

    // ============================================================================ DC10 correction (PMS-21-AC4)

    [Fact] // PMS-21-AC4 / DC10: a start entered on the wrong date is corrected with a reason: due recomputed from the corrected local date on the clock's own version; the old start and due stay visible (append-only row); retargeted audited with the actor kind; a technician (no work_orders.correct) gets 403; a blank reason is 422
    public async Task PMS21_AC4_GivenWrongStart_WhenCorrected_ThenDueRecomputedOldValuesKeptAndAudited()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-corr");
        var today = LocalToday(Chicago);
        var tid = await TemplateIdAsync(x, ClockVersion(30, effectiveFrom: today));
        await BackdateTemplateAsync(fx, tid, today.AddDays(-60));
        var wo = await DraftAsync(x);
        await BackdateOrderAsync(fx, wo, 20);
        var wrongAt = DateTimeOffset.UtcNow.AddDays(-5);
        var view = await StartClockOkAsync(x.Admin, wo, tid, wrongAt);
        var clock = Id(view);
        var oldStart = Local(wrongAt);
        Assert.Equal(oldStart.AddDays(30), ParseDay(view["dueLocalDate"]));
        var rightAt = DateTimeOffset.UtcNow.AddDays(-8);
        var newStart = Local(rightAt);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await CorrectAsync(await fx.TechAsync(x.O), wo, clock, rightAt, "Tech tries"));
        await FieldErrorAsync(await CorrectAsync(x.Admin, wo, clock, rightAt, "  "), "blank reason", "reason");
        Assert.Equal(0L, await CorrectionRowsAsync(fx, x.Org, clock));

        await OkAsync(await CorrectAsync(x.Admin, wo, clock, rightAt, "Leak was reported on the earlier shift"), "correct start");

        var d = DeadlineOf(await ClocksAsync(x.Admin, wo), clock);
        Assert.Equal(newStart, ParseDay(d["startLocalDate"]));
        Assert.Equal(newStart.AddDays(30), ParseDay(d["dueLocalDate"]));
        Assert.Equal(1, (int)d["version"]!);
        var c = Assert.Single(Items(d, "corrections"));
        Assert.Equal(oldStart, ParseDay(c["oldStartLocalDate"]));
        Assert.Equal(oldStart.AddDays(30), ParseDay(c["oldDueLocalDate"]));
        Assert.Equal(newStart, ParseDay(c["newStartLocalDate"]));
        Assert.Equal(newStart.AddDays(30), ParseDay(c["newDueLocalDate"]));
        Assert.Equal("Leak was reported on the earlier shift", (string?)c["reason"]);
        Assert.Contains(x.O.Org.AdminId.ToString(), c["correctedBy"]!.ToJsonString(), StringComparison.Ordinal);
        var row = await R6aQa.RowAsync(fx, x.Org, "SELECT to_jsonb(r)::text FROM app.work_order_clock_correction r WHERE clock_id = @id", clock);
        Assert.Equal(Day(oldStart), (string?)row["old_start_local_date"]);
        Assert.Equal(Day(oldStart.AddDays(30)), (string?)row["old_due_local_date"]);
        Assert.Equal(1L, await DeadlineAuditAsync(fx, x.Org, ClockRetargeted, wo));
        var text = await DeadlineAuditTextAsync(fx, x.Org, ClockRetargeted, wo);
        Assert.Contains("correction", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("user", text, StringComparison.Ordinal); // the actor kind
    }

    // ============================================================================ DC8 close with reason

    [Fact] // DC8: close with a reason: status closed, workorders.clock.stopped with closed_with_reason; a blank reason is 422 reasonText; closing again 409; a technician (no work_orders.close) gets 403
    public async Task PMS21_DC8_GivenRunningClock_WhenClosedWithReason_ThenClosedAndStoppedAudited()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-close");
        var tid = await TemplateIdAsync(x, ClockVersion(30, effectiveFrom: LocalToday(Chicago)));
        var wo = await DraftAsync(x);
        var clock = Id(await StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow));

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await CloseClockAsync(await fx.TechAsync(x.O), wo, clock, "Tech tries"));
        await FieldErrorAsync(await CloseClockAsync(x.Admin, wo, clock, " "), "blank reason", "reasonText", "reason");
        Assert.Equal(0L, await DeadlineAuditAsync(fx, x.Org, ClockStopped, wo));

        await OkAsync(await CloseClockAsync(x.Admin, wo, clock, "Asset replaced under warranty; repair no longer required"), "close clock");

        Assert.Equal("closed", (string?)DeadlineOf(await ClocksAsync(x.Admin, wo), clock)["status"]);
        Assert.Equal(1L, await DeadlineAuditAsync(fx, x.Org, ClockStopped, wo));
        Assert.Contains("closed_with_reason", await DeadlineAuditTextAsync(fx, x.Org, ClockStopped, wo), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, (await CloseClockAsync(x.Admin, wo, clock, "Again")).StatusCode);
    }

    // ============================================================================ DC5 breach (job)

    [Fact] // DC5 / E13 / E14: a 1-day clock is not breached today; with the clock moved 3 days ahead the job marks it breached exactly once (a second run writes nothing more)
    public async Task PMS21_DC5_GivenDuePassedInSiteLocalDate_WhenClockJobRuns_ThenBreachedExactlyOnce()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-breach");
        var tid = await TemplateIdAsync(x, ClockVersion(1, effectiveFrom: LocalToday(Chicago)));
        var wo = await DraftAsync(x);
        var clock = Id(await StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow));

        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.Zero);
        Assert.Equal(0L, await DeadlineAuditAsync(fx, x.Org, ClockBreached, wo));
        Assert.Equal("running", (string?)DeadlineOf(await ClocksAsync(x.Admin, wo), clock)["status"]);

        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.FromDays(3));
        Assert.Equal(1L, await DeadlineAuditAsync(fx, x.Org, ClockBreached, wo));
        Assert.Equal("breached", (string?)DeadlineOf(await ClocksAsync(x.Admin, wo), clock)["status"]);

        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.FromDays(3));
        Assert.Equal(1L, await DeadlineAuditAsync(fx, x.Org, ClockBreached, wo));
    }

    // ============================================================================ PMS-21-AC7 permission, tenant and site isolation

    [Fact] // PMS-21-AC7 / E22: an out-of-site technician and organization B's administrator get 404 on the panel and every write; a Technician (no work_orders.edit) gets 403 on start; a Requester (no work_orders.view) 403 on the panel; nothing stored; control: the in-site technician reads it
    public async Task PMS21_AC7_GivenOtherSiteOrOrganization_WhenUsingClockPanel_Then404And403AndNothingStored()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-iso");
        var b = await WoQa.SetupAsync(fx, "r4b-dc-iso-b");
        var tid = await TemplateIdAsync(x, ClockVersion(30, extensionMaxCount: 1, extensionCapDays: 120, effectiveFrom: LocalToday(Chicago)));
        var wo = await DraftAsync(x);
        var view = await StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow);
        var clock = Id(view);
        var start = ParseDay(view["startLocalDate"]);
        var far = await R3bQa.UserAsync(fx, x, "PLN", "farsite", x.S.Site2); // Developer fix: a Planner at Site 2 holds work_orders.edit, so the out-of-site answer (404) is what is tested, not the missing verb (403)
        var requester = await R3bQa.UserAsync(fx, x, "REQ", "dcreq");

        await ClocksAsync(await fx.TechAsync(x.O), wo); // negative control: the in-site technician reads the panel
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await far.Client.GetAsync($"{Wo}/{wo}/clocks"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await ExtendAsync(far.Client, wo, clock, start.AddDays(40), "Out of site"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await b.Admin.GetAsync($"{Wo}/{wo}/clocks"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await StartClockAsync(b.Admin, wo, tid, DateTimeOffset.UtcNow, "event:cross-org"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await ExtendAsync(b.Admin, wo, clock, start.AddDays(40), "Cross-org"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await CorrectAsync(b.Admin, wo, clock, DateTimeOffset.UtcNow, "Cross-org"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await CloseClockAsync(b.Admin, wo, clock, "Cross-org"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await StartClockAsync(await fx.TechAsync(x.O), wo, tid, DateTimeOffset.UtcNow, "event:tech"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await requester.Client.GetAsync($"{Wo}/{wo}/clocks"));

        Assert.Equal(1L, await DeadlineRowsAsync(fx, x.Org, wo));
        Assert.Equal(0L, await ExtensionRowsAsync(fx, x.Org, clock));
        Assert.Equal(0L, await CorrectionRowsAsync(fx, x.Org, clock));
        Assert.Equal("running", (string?)DeadlineOf(await ClocksAsync(x.Admin, wo), clock)["status"]);
        Assert.Equal(1L, await DeadlineAuditAsync(fx, x.Org, ClockStarted, wo));
    }

    [Fact] // checklist floor: the clock panel and every clock write refuse an unauthenticated call with 401
    public async Task PMS21_GivenNoSession_WhenCallingClockRoutes_Then401()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-dc-anon");
        var tid = await TemplateIdAsync(x, ClockVersion(30, effectiveFrom: LocalToday(Chicago)));
        var wo = await DraftAsync(x);
        var clock = Id(await StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow));
        var anon = new ApiClient(fx.Api);

        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync($"{Wo}/{wo}/clocks"));
        Assert.True(anon.HasCookie("XSRF-TOKEN"), "control: the anonymous client holds the XSRF cookie");
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await StartClockAsync(anon, wo, tid, DateTimeOffset.UtcNow));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await ExtendAsync(anon, wo, clock, LocalToday(Chicago).AddDays(40), "x"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await DecideAsync(anon, wo, clock, R3.NewId(), true));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await WithdrawAsync(anon, wo, clock, R3.NewId()));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await CorrectAsync(anon, wo, clock, DateTimeOffset.UtcNow, "x"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await CloseClockAsync(anon, wo, clock, "x"));
    }
}
