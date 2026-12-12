using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R1b;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R1b, site time zone and its history (PLN-09 AC4, AC5, AC6; AC1-AC3 are unit tests in SiteDateMathTests; AC7 is in
/// DeadlineClockApiTests). Clocks spec 7.3, 14 E12/E23; Planning spec 4.4, 7.1; DBE finding S2. Routes (Developer's R1b contract, /api/v1,
/// area scheduling; a site outside the caller's sites or of another organization answers 404):
///   GET  /scheduling/sites/{siteId}/time-zone          -> { siteId, siteName, timeZone, confirmed, history: [{ tzId, previousTzId, effectiveFrom,
///                                                          reason, changedBy, changedByName }], rowVersion }                     scheduling.view
///   POST /scheduling/sites/{siteId}/time-zone/preview  -> { valid, openDeadlineClocks, note }, nothing written                  scheduling.administer
///   PUT  /scheduling/sites/{siteId}/time-zone          { timeZone, reason, effectiveFrom?, rowVersion } -> the GET shape          scheduling.administer
///        one transaction: app.site_timezone_history row + app.site.time_zone + audit scheduling.sitetimezone.changed (old zone, new zone,
///        effective_from); blank/unknown zone 422 on timeZone; the same zone 422; no history row on any refusal.
/// scheduling.administer is Administrator only (fork K5 / Q1). QA assumptions: <see cref="R1b"/> A1, A3; the GET carries "rowVersion" (the
/// value the PUT expects, contract "use the value GET returns"). Red until the round exists.
/// </summary>
public sealed class SiteTimeZoneApiTests(TestDatabase fx)
{
    private static int Rv(JsonObject zone) => (int)zone["rowVersion"]!;

    private static JsonObject[] History(JsonObject zone) => Items(zone, "history");

    // ============================================================================ read

    [Fact] // spec 7.3: the zone screen reads the site's zone, its confirmation state and the history (the first row seeded at site creation, S2)
    public async Task PLN09_GivenSite_WhenZoneRead_ThenZoneAndHistoryShown()
    {
        var o = await R2.OrgAsync(fx, "r4b-tz-read");
        var admin = await fx.AdminAsync(o);

        var zone = await ZoneAsync(admin, o.Org.SiteId);

        Assert.Equal(o.Org.SiteId.ToString(), (string?)zone["siteId"]);
        Assert.Equal("Main Plant", (string?)zone["siteName"]);
        Assert.Equal(Chicago, (string?)zone["timeZone"]);
        Assert.NotNull(zone["confirmed"]);
        var history = History(zone);
        Assert.NotEmpty(history);
        Assert.Contains(history, h => (string?)h["tzId"] == Chicago);
    }

    [Theory] // Developer test, fork K30: the change takes effect today; the GET carries siteToday; an earlier or later effective date is a 422 on effectiveDate and writes nothing; today is accepted
    [InlineData(-1)]
    [InlineData(1)]
    public async Task K30_GivenEffectiveDateOtherThanSiteToday_WhenZoneChanged_Then422AndNothingWritten(int days)
    {
        var o = await R2.OrgAsync(fx, days < 0 ? "r4b-tz-k30p" : "r4b-tz-k30f");
        var admin = await fx.AdminAsync(o);
        var site = o.Org.SiteId;
        var current = await ZoneAsync(admin, site);
        var today = ParseDay(current["siteToday"]);
        Assert.Equal(LocalToday(Chicago), today);
        var rows = await HistoryRowsAsync(fx, o.Org.OrgId, site);

        var res = await admin.PutAsync($"{Sched}/{site}/time-zone", new Dictionary<string, object?>
        {
            ["timeZone"] = Auckland, ["reason"] = "K30 other date", ["effectiveDate"] = Day(today.AddDays(days)), ["rowVersion"] = Rv(current),
        });
        await FieldErrorAsync(res, "effective date not today", "effectiveDate");
        Assert.Equal(rows, await HistoryRowsAsync(fx, o.Org.OrgId, site));

        var ok = await admin.PutAsync($"{Sched}/{site}/time-zone", new Dictionary<string, object?>
        {
            ["timeZone"] = Auckland, ["reason"] = "K30 today", ["effectiveDate"] = Day(today), ["rowVersion"] = Rv(current),
        });
        await OkAsync(ok, "effective today");
        Assert.Equal(rows + 1, await HistoryRowsAsync(fx, o.Org.OrgId, site));
    }

    [Fact] // DBE S2 / Planning 4.4: a NEW site created through the existing site API gets its first history row (zone as created, no previous zone)
    public async Task PLN09_S2_GivenNewSiteThroughSiteApi_WhenCreated_ThenFirstHistoryRowWritten()
    {
        var o = await R2.OrgAsync(fx, "r4b-tz-newsite");
        var admin = await fx.AdminAsync(o);
        var site = Id(await OkAsync(await admin.PostAsync("/api/v1/sites", new
        {
            name = "Harbor Annex " + Guid.NewGuid().ToString("N")[..4], shortCode = (string?)null, addressLine1 = "1 Sample Street", addressLine2 = (string?)null,
            city = "Springfield", region = "IL", postalCode = (string?)null, country = "US", timeZone = Chicago, contactName = "Sam Supervisor",
            contactDetails = "site.contact@example.test", latitude = 39.7817m, longitude = -89.6501m,
        }), "create site"));

        Assert.Equal(1L, await HistoryRowsAsync(fx, o.Org.OrgId, site));
        var row = Assert.Single(History(await ZoneAsync(admin, site)));
        Assert.Equal(Chicago, (string?)row["tzId"]);
        Assert.Null((string?)row["previousTzId"]);
    }

    // ============================================================================ AC4 change affects only the future

    [Fact] // PLN-09-AC4 / E12: Chicago -> Auckland with a reason: a history row (previous zone kept), scheduling.sitetimezone.changed with old zone, new zone and effective date; an open clock keeps its start, zone, due date and instant; a NEW clock uses the new zone
    public async Task PLN09_AC4_GivenOpenClock_WhenZoneChanged_ThenHistoryAuditedStoredDatesUntouchedAndNewComputationUsesNewZone()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-tz-change");
        var site = x.O.Org.SiteId;
        var tid = Id(await TemplateAsync(x.Admin, ClockVersion(30, effectiveFrom: LocalToday(Chicago))));
        await BackdateTemplateAsync(fx, tid, LocalToday(Chicago).AddDays(-30));
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        var open = Id(await StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow, "event:before-change"));
        var before = await ClockRowAsync(fx, x.Org, open);
        var current = await ZoneAsync(x.Admin, site);
        var historyBefore = await HistoryRowsAsync(fx, x.Org, site);

        var preview = await OkAsync(await PreviewZoneAsync(x.Admin, site, Auckland), "preview");
        Assert.True((bool)preview["valid"]!);
        Assert.True((int)preview["openDeadlineClocks"]! >= 1, $"the warning counts the open clock: {preview.ToJsonString()}");
        Assert.Equal(historyBefore, await HistoryRowsAsync(fx, x.Org, site)); // the preview writes nothing

        var changed = await OkAsync(await PutZoneAsync(x.Admin, site, Auckland, "Site relocated to the Auckland depot", Rv(current)), "change zone");

        Assert.Equal(Auckland, (string?)changed["timeZone"]);
        Assert.Equal(Auckland, await SiteZoneSqlAsync(fx, x.Org, site));
        Assert.Equal(historyBefore + 1, await HistoryRowsAsync(fx, x.Org, site));
        var newest = History(changed).Single(h => (string?)h["tzId"] == Auckland);
        Assert.Equal(Chicago, (string?)newest["previousTzId"]);
        Assert.Equal("Site relocated to the Auckland depot", (string?)newest["reason"]);
        Assert.Contains(x.O.Org.AdminId.ToString(), newest["changedBy"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.NotNull(newest["effectiveFrom"]);
        Assert.Equal(1L, await ZoneAuditAsync(fx, x.Org, site));
        var text = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(actor_id::text, '') FROM audit.audit_event
            WHERE action = @a AND (entity_id = @s OR entity_id IN (SELECT id FROM app.site_timezone_history WHERE site_id = @s))
            """, ("a", ZoneChanged), ("s", site)));
        Assert.Contains(Chicago, text, StringComparison.Ordinal);
        Assert.Contains(Auckland, text, StringComparison.Ordinal);
        Assert.Contains("effective", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(x.O.Org.AdminId.ToString(), text, StringComparison.Ordinal);

        var after = await ClockRowAsync(fx, x.Org, open);
        foreach (var col in new[] { "started_at", "start_local_date", "due_local_date", "site_tz_id" })
        {
            Assert.Equal(before[col]?.ToJsonString(), after[col]?.ToJsonString()); // stored local dates and instants never rewritten
        }

        var fresh = await StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow, "event:after-change");
        Assert.Equal(Auckland, (string?)fresh["siteTzId"]);
        Assert.Equal(LocalToday(Auckland), ParseDay(fresh["startLocalDate"]));
    }

    // ============================================================================ AC5 invalid zone refused

    [Theory] // PLN-09-AC5 / E23: a blank zone, an unknown id, a Windows name with no mapping, and the zone already in force are each refused 422 on timeZone; nothing written; the zone is unchanged (never a silent UTC fallback)
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Mars/Olympus")]
    [InlineData("Pacific Standard Time")]
    [InlineData("America/Chicago")]
    public async Task PLN09_AC5_GivenInvalidOrSameZone_WhenSaved_Then422OnTimeZoneAndNothingWritten(string zone)
    {
        var o = await R2.OrgAsync(fx, "r4b-tz-invalid");
        var admin = await fx.AdminAsync(o);
        var site = o.Org.SiteId;
        var current = await ZoneAsync(admin, site);
        var rows = await HistoryRowsAsync(fx, o.Org.OrgId, site);
        var audits = await ZoneAuditAsync(fx, o.Org.OrgId, site);

        await FieldErrorAsync(await PutZoneAsync(admin, site, zone, "QA invalid zone", Rv(current)), $"zone '{zone}'", "timeZone");

        Assert.Equal(rows, await HistoryRowsAsync(fx, o.Org.OrgId, site));
        Assert.Equal(audits, await ZoneAuditAsync(fx, o.Org.OrgId, site));
        Assert.Equal(Chicago, await SiteZoneSqlAsync(fx, o.Org.OrgId, site));
    }

    [Fact] // PLN-09-AC5 (preview): an unknown zone previews as not valid and writes nothing
    public async Task PLN09_AC5_GivenUnknownZone_WhenPreviewed_ThenNotValidAndNothingWritten()
    {
        var o = await R2.OrgAsync(fx, "r4b-tz-invalid");
        var admin = await fx.AdminAsync(o);
        var rows = await HistoryRowsAsync(fx, o.Org.OrgId, o.Org.SiteId);

        var res = await PreviewZoneAsync(admin, o.Org.SiteId, "Mars/Olympus");

        if (res.StatusCode == HttpStatusCode.OK) Assert.False((bool)(await OkAsync(res, "preview"))["valid"]!);
        else await FieldErrorAsync(res, "preview unknown zone", "timeZone");
        Assert.Equal(rows, await HistoryRowsAsync(fx, o.Org.OrgId, o.Org.SiteId));
    }

    [Fact] // checklist floor: a missing reason is 422 on reason; a stale row version is refused (409 or 412); nothing written
    public async Task PLN09_GivenNoReasonOrStaleRowVersion_WhenSaved_ThenRefusedNothingWritten()
    {
        var o = await R2.OrgAsync(fx, "r4b-tz-floor");
        var admin = await fx.AdminAsync(o);
        var site = o.Org.SiteId;
        var current = await ZoneAsync(admin, site);
        var rows = await HistoryRowsAsync(fx, o.Org.OrgId, site);

        await FieldErrorAsync(await PutZoneAsync(admin, site, Auckland, null, Rv(current)), "no reason", "reason");
        await FieldErrorAsync(await PutZoneAsync(admin, site, Auckland, "  ", Rv(current)), "blank reason", "reason");
        var stale = await PutZoneAsync(admin, site, Auckland, "Stale edit", Rv(current) + 7);
        Assert.True(stale.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed, $"stale row version: {(int)stale.StatusCode}");

        Assert.Equal(rows, await HistoryRowsAsync(fx, o.Org.OrgId, site));
        Assert.Equal(Chicago, await SiteZoneSqlAsync(fx, o.Org.OrgId, site));
    }

    // ============================================================================ AC6 permission and isolation

    [Fact] // PLN-09-AC6: a Technician (scheduling.view only) and a Planner (no scheduling.administer) get 403 on change and preview; organization B's administrator gets 404 on A's history and change; an out-of-site technician gets 404 on read; no history row for any refused attempt; control: the in-site technician reads
    public async Task PLN09_AC6_GivenNoAdministerOtherOrgOrOtherSite_WhenChangingOrReading_Then403Or404AndNoHistoryRow()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-tz-iso");
        var b = await WoQa.SetupAsync(fx, "r4b-tz-iso-b");
        var site = x.O.Org.SiteId;
        var tech = await fx.TechAsync(x.O);
        var planner = await R3bQa.UserAsync(fx, x, "PLN", "tzpln");
        var far = await R3bQa.UserAsync(fx, x, "TEC", "tzfar", x.S.Site2);
        var current = await ZoneAsync(x.Admin, site);
        var rows = await HistoryRowsAsync(fx, x.Org, site);

        await ZoneAsync(tech, site); // negative control: scheduling.view reads at an in-scope site
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await PutZoneAsync(tech, site, Auckland, "Tech tries", Rv(current)));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await PreviewZoneAsync(tech, site, Auckland));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await PutZoneAsync(planner.Client, site, Auckland, "Planner tries", Rv(current)));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await b.Admin.GetAsync($"{Sched}/{site}/time-zone"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await PutZoneAsync(b.Admin, site, Auckland, "Cross-org", Rv(current)));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await PreviewZoneAsync(b.Admin, site, Auckland));
        var outOfSite = await far.Client.GetAsync($"{Sched}/{site}/time-zone");
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, outOfSite);
        Assert.DoesNotContain("Main Plant", await outOfSite.Content.ReadAsStringAsync(), StringComparison.Ordinal); // no hint

        Assert.Equal(rows, await HistoryRowsAsync(fx, x.Org, site));
        Assert.Equal(0L, await ZoneAuditAsync(fx, x.Org, site));
        Assert.Equal(Chicago, await SiteZoneSqlAsync(fx, x.Org, site));
    }

    [Fact] // checklist floor: the zone routes refuse an unauthenticated call with 401
    public async Task PLN09_GivenNoSession_WhenCallingZoneRoutes_Then401()
    {
        var o = await R2.OrgAsync(fx, "r4b-tz-anon");
        var anon = new ApiClient(fx.Api);

        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync($"{Sched}/{o.Org.SiteId}/time-zone"));
        Assert.True(anon.HasCookie("XSRF-TOKEN"), "control: the anonymous client holds the XSRF cookie");
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await PreviewZoneAsync(anon, o.Org.SiteId, Auckland));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await PutZoneAsync(anon, o.Org.SiteId, Auckland, "x", 1));
    }
}
