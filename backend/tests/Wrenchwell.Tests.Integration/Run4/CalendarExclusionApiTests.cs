using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R1b;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R1b, calendar exclusions (PLN-08 AC1, AC4 part, AC5, AC6; AC2/AC3 and the rest of AC4 need PM generation, R2+). Clocks spec 7.5,
/// Planning spec 4.5 and 7.2; findings F16 (kind closed reused), F28 (new column exclusion_kind). Routes (Developer's R1b contract, /api/v1):
///   GET  /scheduling/sites/{siteId}/exclusions?includeRetired=false -> { timeZone, items: [{ id, rangeId, name, exclusionKind, affects, fromDate,
///                                                                      toDate, repeatsYearly, note, state }] }                 scheduling.view
///   POST /scheduling/sites/{siteId}/exclusions { name, exclusionKind holiday|shutdown, affects generation_and_capacity|capacity_only, fromDate,
///        toDate (null = one day), repeatsYearly, note } -> 201 { exclusion, affectedOrders: [] }; rows kind closed, one row per date sharing
///        range_id; audit scheduling.calendarexception.added (site, range, type, actor); 422 when toDate &lt; fromDate or an identical current
///        exclusion (same dates, same kind) exists                                                                            scheduling.administer
///   POST /scheduling/sites/{siteId}/exclusions/{id}/retire { reason } -> every row of the range retired; audit
///        scheduling.calendarexception.removed; history rows remain (includeRetired=true shows it retired)                      scheduling.administer
/// scheduling.administer is Administrator only (K5 / Q1). QA assumptions: <see cref="R1b"/> A1, A3; the retire route takes the item "id" the
/// list returns. Dates use a future year so no test collides with "today". Red until the round exists.
/// </summary>
public sealed class CalendarExclusionApiTests(TestDatabase fx)
{
    private static readonly int Year = DateTime.UtcNow.Year + 1;

    private static DateOnly D(int month, int day) => new(Year, month, day);

    private static JsonObject Item(JsonObject list, string name) => Items(list).Single(i => (string?)i["name"] == name);

    // ============================================================================ AC1 add and remove

    [Fact] // PLN-08-AC1: a 24-26 December shutdown is added (three closed rows sharing one range, exclusion_kind shutdown), listed with the site zone label, added audited with site, range, type and actor; removed by retirement: every row retired but kept, removed audited, hidden by default and shown retired with includeRetired
    public async Task PLN08_AC1_GivenAdministrator_WhenShutdownAddedThenRemoved_ThenAuditedListedAndHistoryKept()
    {
        var o = await R2.OrgAsync(fx, "r4b-exc-ac1");
        var admin = await fx.AdminAsync(o);
        var site = o.Org.SiteId;
        var name = "Winter shutdown " + Guid.NewGuid().ToString("N")[..4];
        var rowsBefore = await ExclusionRowsAsync(fx, o.Org.OrgId, site);

        var created = await CreatedAsync(await AddExclusionAsync(admin, site, Exclusion(D(12, 24), D(12, 26), name: name)), "add shutdown");

        Assert.Empty(created["affectedOrders"]!.AsArray());
        var exclusion = created["exclusion"]!.AsObject();
        Assert.Equal("shutdown", (string?)exclusion["exclusionKind"]);
        Assert.Equal(D(12, 24), ParseDay(exclusion["fromDate"]));
        Assert.Equal(D(12, 26), ParseDay(exclusion["toDate"]));
        var range = Guid.Parse((string)exclusion["rangeId"]!);
        Assert.Equal(rowsBefore + 3, await ExclusionRowsAsync(fx, o.Org.OrgId, site));
        Assert.Equal(3L, await fx.CountAsync(o.Org.OrgId, """
            SELECT count(*) FROM app.business_calendar_exception
            WHERE range_id = @r AND kind = 'closed' AND exclusion_kind = 'shutdown' AND affects = 'generation_and_capacity' AND name = @n AND retired_at IS NULL
            """, ("r", range), ("n", name)));

        var list = await ExclusionsAsync(admin, site);
        Assert.Equal(Chicago, (string?)list["timeZone"]); // the dates carry the site zone label
        var item = Item(list, name);
        Assert.Equal("active", (string?)item["state"]);
        Assert.Equal(range.ToString(), (string?)item["rangeId"]);
        Assert.Equal(D(12, 24), ParseDay(item["fromDate"]));
        Assert.Equal(D(12, 26), ParseDay(item["toDate"]));
        Assert.Equal(1L, await ExclusionAuditAsync(fx, o.Org.OrgId, ExclusionAdded, site));
        var added = await ExclusionAuditTextAsync(fx, o.Org.OrgId, ExclusionAdded, site);
        Assert.Contains(site.ToString(), added, StringComparison.Ordinal);
        Assert.Contains(range.ToString(), added, StringComparison.Ordinal);
        Assert.Contains("shutdown", added, StringComparison.Ordinal);
        Assert.Contains(o.Org.AdminId.ToString(), added, StringComparison.Ordinal);

        await OkAsync(await RetireExclusionAsync(admin, site, Id(item)), "retire");

        Assert.Equal(rowsBefore + 3, await ExclusionRowsAsync(fx, o.Org.OrgId, site)); // removal keeps the history rows
        Assert.Equal(3L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.business_calendar_exception WHERE range_id = @r AND retired_at IS NOT NULL", ("r", range)));
        Assert.DoesNotContain(Items(await ExclusionsAsync(admin, site)), i => (string?)i["name"] == name);
        Assert.Equal("retired", (string?)Item(await ExclusionsAsync(admin, site, includeRetired: true), name)["state"]);
        Assert.Equal(1L, await ExclusionAuditAsync(fx, o.Org.OrgId, ExclusionRemoved, site));
        var removed = await ExclusionAuditTextAsync(fx, o.Org.OrgId, ExclusionRemoved, site);
        Assert.Contains(range.ToString(), removed, StringComparison.Ordinal);
        Assert.Contains(o.Org.AdminId.ToString(), removed, StringComparison.Ordinal);
    }

    [Fact] // PLN-08-AC1 (one day): a holiday with no end date is one closed row; it is listed as a one-day holiday affecting capacity only
    public async Task PLN08_AC1_GivenHolidayWithoutEndDate_WhenAdded_ThenOneRowOneDay()
    {
        var o = await R2.OrgAsync(fx, "r4b-exc-oneday");
        var admin = await fx.AdminAsync(o);
        var name = "Independence Day " + Guid.NewGuid().ToString("N")[..4];

        var created = await CreatedAsync(await AddExclusionAsync(admin, o.Org.SiteId, Exclusion(D(7, 4), null, kind: "holiday", affects: "capacity_only", name: name, repeatsYearly: true)), "add holiday");

        var range = Guid.Parse((string)created["exclusion"]!["rangeId"]!);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.business_calendar_exception WHERE range_id = @r AND exclusion_kind = 'holiday' AND affects = 'capacity_only'", ("r", range)));
        var item = Item(await ExclusionsAsync(admin, o.Org.SiteId), name);
        Assert.Equal(D(7, 4), ParseDay(item["fromDate"]));
        Assert.True(item["toDate"] is null || ParseDay(item["toDate"]) == D(7, 4), "a one-day exclusion ends on its start date");
        Assert.True((bool)item["repeatsYearly"]!);
        Assert.Equal("capacity_only", (string?)item["affects"]);
    }

    // ============================================================================ AC4 (part) affected orders, nothing moves

    [Fact] // PLN-08-AC4 (R1b part): an exclusion added over a day that already has orders lists affected generated orders (none exist before PM generation, so the list is empty today) and moves nothing
    public async Task PLN08_AC4_GivenOrdersDueOnDay_WhenExclusionAdded_ThenAffectedListEmptyTodayAndNothingMoved()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-exc-ac4");
        var day = D(3, 15);
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x, dueDate: day)));
        var before = await R6aQa.OrderRowAsync(fx, x.Org, wo);

        var created = await CreatedAsync(await AddExclusionAsync(x.Admin, x.O.Org.SiteId, Exclusion(day, null, kind: "holiday", name: "QA holiday " + Guid.NewGuid().ToString("N")[..4])), "add over orders");

        Assert.NotNull(created["affectedOrders"]);
        Assert.Empty(created["affectedOrders"]!.AsArray()); // generated orders only; none before PM generation (R2)
        var after = await R6aQa.OrderRowAsync(fx, x.Org, wo);
        Assert.Equal((string?)before["due_date"], (string?)after["due_date"]); // no order is rescheduled
        Assert.Equal(before["row_version"]?.ToJsonString(), after["row_version"]?.ToJsonString());
    }

    // ============================================================================ AC5 invalid range

    [Fact] // PLN-08-AC5: an end before the start is refused on the date field; nothing written, no audit
    public async Task PLN08_AC5_GivenEndBeforeStart_WhenAdded_Then422OnDateNothingWritten()
    {
        var o = await R2.OrgAsync(fx, "r4b-exc-ac5");
        var admin = await fx.AdminAsync(o);
        var rows = await ExclusionRowsAsync(fx, o.Org.OrgId, o.Org.SiteId);
        var audits = await ExclusionAuditAsync(fx, o.Org.OrgId, ExclusionAdded, o.Org.SiteId);

        await FieldErrorAsync(await AddExclusionAsync(admin, o.Org.SiteId, Exclusion(D(12, 26), D(12, 24))), "end before start", "toDate", "fromDate");

        Assert.Equal(rows, await ExclusionRowsAsync(fx, o.Org.OrgId, o.Org.SiteId));
        Assert.Equal(audits, await ExclusionAuditAsync(fx, o.Org.OrgId, ExclusionAdded, o.Org.SiteId));
    }

    [Fact] // PLN-08-AC5: an identical current exclusion (same dates, same kind) is refused on the date field; nothing written; control: the same dates as a holiday (other kind) are accepted
    public async Task PLN08_AC5_GivenIdenticalCurrentExclusion_WhenAddedAgain_Then422NothingWritten()
    {
        var o = await R2.OrgAsync(fx, "r4b-exc-dup");
        var admin = await fx.AdminAsync(o);
        await CreatedAsync(await AddExclusionAsync(admin, o.Org.SiteId, Exclusion(D(8, 10), D(8, 12), name: "Summer shutdown")), "first");
        var rows = await ExclusionRowsAsync(fx, o.Org.OrgId, o.Org.SiteId);
        var audits = await ExclusionAuditAsync(fx, o.Org.OrgId, ExclusionAdded, o.Org.SiteId);

        await FieldErrorAsync(await AddExclusionAsync(admin, o.Org.SiteId, Exclusion(D(8, 10), D(8, 12), name: "Summer shutdown again")), "identical exclusion", "fromDate", "toDate");

        Assert.Equal(rows, await ExclusionRowsAsync(fx, o.Org.OrgId, o.Org.SiteId));
        Assert.Equal(audits, await ExclusionAuditAsync(fx, o.Org.OrgId, ExclusionAdded, o.Org.SiteId));
        // Developer fix (fork K29, conservative): a date holds ONE live calendar entry (M003 uq_business_calendar_exception_live), so a holiday over the same dates is refused too
        await FieldErrorAsync(await AddExclusionAsync(admin, o.Org.SiteId, Exclusion(D(8, 10), D(8, 12), kind: "holiday", name: "Plant holiday")), "same dates, other kind", "fromDate");
    }

    [Theory] // checklist floor: a missing name, an unknown kind or an unknown "affects" is a 422 on that field; nothing written
    [InlineData("name", null, "shutdown", "generation_and_capacity")]
    [InlineData("name", "   ", "shutdown", "generation_and_capacity")]
    [InlineData("exclusionKind", "Bad kind", "maintenance", "generation_and_capacity")]
    [InlineData("affects", "Bad affects", "shutdown", "everything")]
    public async Task PLN08_GivenInvalidField_WhenAdded_Then422OnFieldNothingWritten(string field, string? name, string kind, string affects)
    {
        var o = await R2.OrgAsync(fx, "r4b-exc-floor");
        var admin = await fx.AdminAsync(o);
        var rows = await ExclusionRowsAsync(fx, o.Org.OrgId, o.Org.SiteId);

        await FieldErrorAsync(await AddExclusionAsync(admin, o.Org.SiteId, Exclusion(D(5, 1), D(5, 2), kind: kind, affects: affects, name: name)), $"invalid {field}", field);

        Assert.Equal(rows, await ExclusionRowsAsync(fx, o.Org.OrgId, o.Org.SiteId));
    }

    [Fact] // removal is retirement once: retiring a retired exclusion is refused (4xx) and writes no second removed audit
    public async Task PLN08_GivenRetiredExclusion_WhenRetiredAgain_ThenRefusedAndOneRemovedAudit()
    {
        var o = await R2.OrgAsync(fx, "r4b-exc-twice");
        var admin = await fx.AdminAsync(o);
        var name = "Strike day " + Guid.NewGuid().ToString("N")[..4];
        await CreatedAsync(await AddExclusionAsync(admin, o.Org.SiteId, Exclusion(D(9, 9), null, name: name)), "add");
        var id = Id(Item(await ExclusionsAsync(admin, o.Org.SiteId), name));
        await OkAsync(await RetireExclusionAsync(admin, o.Org.SiteId, id), "retire");

        var again = await RetireExclusionAsync(admin, o.Org.SiteId, id);

        Assert.True((int)again.StatusCode is >= 400 and < 500, $"retire twice: {(int)again.StatusCode}");
        Assert.Equal(1L, await ExclusionAuditAsync(fx, o.Org.OrgId, ExclusionRemoved, o.Org.SiteId));
    }

    // ============================================================================ AC6 permission, tenant and site isolation

    [Fact] // PLN-08-AC6: a Planner (no scheduling.administer) gets 403 on add and retire; organization B's administrator gets 404 on A's list, add and retire; an out-of-site technician gets 404 on the list; nothing written; control: the in-site technician (scheduling.view) reads the list
    public async Task PLN08_AC6_GivenPlannerOtherOrgOrOtherSite_WhenUsingExclusions_Then403Or404AndNothingWritten()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-exc-iso");
        var b = await WoQa.SetupAsync(fx, "r4b-exc-iso-b");
        var site = x.O.Org.SiteId;
        var name = "Iso shutdown " + Guid.NewGuid().ToString("N")[..4];
        await CreatedAsync(await AddExclusionAsync(x.Admin, site, Exclusion(D(11, 2), D(11, 3), name: name)), "add (control)");
        var id = Id(Item(await ExclusionsAsync(x.Admin, site), name));
        var planner = await R3bQa.UserAsync(fx, x, "PLN", "excpln");
        var far = await R3bQa.UserAsync(fx, x, "TEC", "excfar", x.S.Site2);
        var rows = await ExclusionRowsAsync(fx, x.Org, site);
        var addAudits = await ExclusionAuditAsync(fx, x.Org, ExclusionAdded, site);

        await ExclusionsAsync(await fx.TechAsync(x.O), site); // negative control: scheduling.view reads at an in-scope site
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await AddExclusionAsync(planner.Client, site, Exclusion(D(11, 20), null, name: "Planner tries")));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await RetireExclusionAsync(planner.Client, site, id));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await b.Admin.GetAsync($"{Sched}/{site}/exclusions?includeRetired=false"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await AddExclusionAsync(b.Admin, site, Exclusion(D(11, 21), null, name: "Cross-org")));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await RetireExclusionAsync(b.Admin, site, id));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await far.Client.GetAsync($"{Sched}/{site}/exclusions?includeRetired=false"));

        Assert.Equal(rows, await ExclusionRowsAsync(fx, x.Org, site));
        Assert.Equal(addAudits, await ExclusionAuditAsync(fx, x.Org, ExclusionAdded, site));
        Assert.Equal(0L, await ExclusionAuditAsync(fx, x.Org, ExclusionRemoved, site));
        Assert.Equal("active", (string?)Item(await ExclusionsAsync(x.Admin, site), name)["state"]);
    }

    [Fact] // checklist floor: the exclusion routes refuse an unauthenticated call with 401
    public async Task PLN08_GivenNoSession_WhenCallingExclusionRoutes_Then401()
    {
        var o = await R2.OrgAsync(fx, "r4b-exc-anon");
        var anon = new ApiClient(fx.Api);

        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync($"{Sched}/{o.Org.SiteId}/exclusions?includeRetired=false"));
        Assert.True(anon.HasCookie("XSRF-TOKEN"), "control: the anonymous client holds the XSRF cookie");
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await AddExclusionAsync(anon, o.Org.SiteId, Exclusion(D(6, 1), null)));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await RetireExclusionAsync(anon, o.Org.SiteId, R3.NewId()));
    }
}
