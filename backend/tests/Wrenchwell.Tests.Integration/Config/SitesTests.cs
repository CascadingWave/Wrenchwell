using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Config;

/// <summary>Sites and site scope (PLT-11), time zones and business calendars (PLT-39), round R3.</summary>
public sealed class SitesTests(TestDatabase fx)
{
    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    private static object NewSite(string name, string? zone = "America/Chicago") => new
    {
        name, shortCode = (string?)null, addressLine1 = "1 Sample Street", addressLine2 = (string?)null, city = "Springfield", region = "IL", postalCode = (string?)null,
        country = "US", timeZone = zone, contactName = "Sam Supervisor", contactDetails = "site.contact@example.test", latitude = 39.7817m, longitude = -89.6501m,
    };

    [Fact] // PLT-11 AC1: a user with a role at site 1 only sees site 1; an empty scope lists nothing (empty, not an error)
    public async Task PLT11_AC1_GivenSiteScopedUser_WhenListing_ThenOnlyScopeSitesAndEmptyScopeIsEmpty()
    {
        var o = await R2.OrgAsync(fx, "sites-scope");
        var site2 = await fx.CreateSiteAsync(o.Org.OrgId, "Scope Depot", "SD2");
        await fx.CreateSiteAsync(o.Org.OrgId, "Scope Annex", "SA3");
        var email = "planner@qa-sites-scope.test";
        await fx.CreateUserAsync(o.Org.OrgId, "Pat Planner", email, BaselineRoles.Planner, [o.Org.SiteId]);
        var planner = await fx.SessionAsync(o.Org.Code, email);
        var list = await R2.OkArrayAsync(await planner.GetAsync("/api/v1/sites"));
        Assert.Equal([o.Org.SiteId.ToString()], list.Select(s => (string)s!["id"]!).ToList());
        var me = await Ok(await planner.GetAsync("/api/v1/auth/me"));
        Assert.Single(me["sites"]!.AsArray()); // the site picker offers no second site (PLT-11 AC4, single-site user)

        // control: the administrator (all sites) sees all three
        Assert.Equal(3, (await R2.OkArrayAsync(await (await fx.AdminAsync(o)).GetAsync("/api/v1/sites"))).Count);

        // empty scope: the API refuses an assignment without sites, so test setup (superuser) empties one user's scope
        var emptyEmail = "nobody-sites@qa-sites-scope.test";
        var nia = await fx.CreateUserAsync(o.Org.OrgId, "Nia Noscope", emptyEmail, BaselineRoles.Planner, [site2]);
        await fx.SuperExecWithoutTriggersAsync(
            "DELETE FROM app.site_scope_site WHERE site_scope_id IN (SELECT site_scope_id FROM app.role_assignment WHERE user_id = @u)", ("u", nia));
        var empty = await fx.SessionAsync(o.Org.Code, emptyEmail);
        var res = await empty.GetAsync("/api/v1/sites");
        Assert.Empty(await R2.OkArrayAsync(res)); // 200 with no rows: the empty state, not an error
    }

    [Fact] // PLT-11 AC4: a user whose permission spans sites 1 and 2 is offered both (cross-site view)
    public async Task PLT11_AC4_GivenTwoSiteUser_WhenListing_ThenBothOffered()
    {
        var o = await R2.OrgAsync(fx, "sites-two");
        var site2 = await fx.CreateSiteAsync(o.Org.OrgId, "Two Depot", "TD2");
        await fx.CreateSiteAsync(o.Org.OrgId, "Two Annex", "TA3");
        var email = "super@qa-sites-two.test";
        await fx.CreateUserAsync(o.Org.OrgId, "Sam Supervisor", email, BaselineRoles.Supervisor, [o.Org.SiteId, site2]);
        var sup = await fx.SessionAsync(o.Org.Code, email);
        var ids = (await R2.OkArrayAsync(await sup.GetAsync("/api/v1/sites"))).Select(s => Guid.Parse((string)s!["id"]!)).Order().ToList();
        Assert.Equal(new[] { o.Org.SiteId, site2 }.Order().ToList(), ids);
        Assert.Equal(2, (await Ok(await sup.GetAsync("/api/v1/auth/me")))["sites"]!.AsArray().Count);
    }

    [Fact] // PLT-11 AC2: add site -> root location node and audit; no time zone refused at the field; duplicate name refused in the organization, allowed in another
    public async Task PLT11_AC2_GivenAdministrator_WhenAddingSites_ThenRootNodeAuditAndValidation()
    {
        var a = await R2.OrgAsync(fx, "sites-add-a");
        var b = await R2.OrgAsync(fx, "sites-add-b");
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);
        var id = Guid.Parse((string)(await Ok(await adminA.PostAsync("/api/v1/sites", NewSite("Harbor Annex"))))["id"]!);
        Assert.Equal("true", await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT is_root::text FROM app.location_node WHERE id = @id", ("id", id))));
        Assert.Equal(1L, await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE action = 'site.created' AND entity_id = @id", ("id", id))));
        var detail = await Ok(await adminA.GetAsync($"/api/v1/sites/{id}"));
        Assert.Equal("America/Chicago", (string?)detail["timeZone"]);
        Assert.Equal(39.7817m, (decimal)detail["latitude"]!);

        var noZone = await adminA.PostAsync("/api/v1/sites", NewSite("No Zone Yard", zone: null));
        await R2.AssertStatusAsync((HttpStatusCode)422, noZone);
        Assert.NotNull((await ApiClient.JsonAsync(noZone))["errors"]!["timeZone"]);
        var badZone = await adminA.PostAsync("/api/v1/sites", NewSite("Bad Zone Yard", zone: "Mars/Olympus"));
        Assert.NotNull((await ApiClient.JsonAsync(badZone))["errors"]!["timeZone"]);
        Assert.Empty((await R2.OkArrayAsync(await adminA.GetAsync("/api/v1/sites?search=Zone Yard"))));

        var dup = await adminA.PostAsync("/api/v1/sites", NewSite("harbor annex"));
        await R2.AssertStatusAsync((HttpStatusCode)422, dup);
        Assert.NotNull((await ApiClient.JsonAsync(dup))["errors"]!["name"]);
        await Ok(await adminB.PostAsync("/api/v1/sites", NewSite("Harbor Annex"))); // same name in another organization is allowed
        // a technician cannot add a site
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await (await fx.TechAsync(a)).PostAsync("/api/v1/sites", NewSite("Tech Yard")));
    }

    [Fact] // PLT-11 AC3 + AC6: a site-1 user asking for site 2 by id gets 404 and a denial is audited; another organization's site is 404 for its administrator
    public async Task PLT11_AC3_AC6_GivenOutOfScopeOrOtherOrganizationSite_WhenRequested_Then404AndDenialAudited()
    {
        var a = await R2.OrgAsync(fx, "sites-404-a");
        var b = await R2.OrgAsync(fx, "sites-404-b");
        var site2 = await fx.CreateSiteAsync(a.Org.OrgId, "Far Depot", "FD2");
        var email = "planner@qa-sites-404-a.test";
        var plannerId = await fx.CreateUserAsync(a.Org.OrgId, "Pat Planner", email, BaselineRoles.Planner, [a.Org.SiteId]);
        var planner = await fx.SessionAsync(a.Org.Code, email);
        await Ok(await planner.GetAsync($"/api/v1/sites/{a.Org.SiteId}")); // control: own site
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await planner.GetAsync($"/api/v1/sites/{site2}"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await planner.GetAsync($"/api/v1/sites/{site2}/calendar"));
        var denied = await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied' AND actor_id = @u AND new_value::text LIKE @p", ("u", plannerId), ("p", $"%{site2}%")));
        Assert.True(denied >= 1, "a permission-denied event names the refused request");

        var adminA = await fx.AdminAsync(a);
        var res = await adminA.GetAsync($"/api/v1/sites/{b.Org.SiteId}");
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, res);
        Assert.Equal("The record was not found.", (string?)(await ApiClient.JsonAsync(res))["detail"]); // no existence hint
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminA.PutAsync($"/api/v1/sites/{b.Org.SiteId}", new { name = "Hijack", addressLine1 = "x", city = "x", country = "US", timeZone = "UTC", rowVersion = 1 }));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await adminA.PostAsync($"/api/v1/sites/{b.Org.SiteId}/close", new { reason = "x", rowVersion = 1 }));
    }

    [Fact] // PLT-11 AC5 + edit: a site is closed and reopened with a reason, never deleted; a closed site refuses edits and calendar changes; records stay readable
    public async Task PLT11_AC5_GivenSite_WhenClosedAndReopened_ThenLockedNotDeleted()
    {
        var o = await R2.OrgAsync(fx, "sites-close");
        var admin = await fx.AdminAsync(o);
        var id = Guid.Parse((string)(await Ok(await admin.PostAsync("/api/v1/sites", NewSite("Old Yard"))))["id"]!);
        var d = await Ok(await admin.GetAsync($"/api/v1/sites/{id}"));
        var edited = await Ok(await admin.PutAsync($"/api/v1/sites/{id}", new
        {
            name = "Old Yard", shortCode = "OY3", addressLine1 = "7 Test Lane", city = "Springfield", country = "US", timeZone = "America/Chicago", rowVersion = (int)d["rowVersion"]!,
        })); // review fix round 1 F7 (disclosed edit): the site form no longer changes the zone (409 site_time_zone_use_dedicated_route); the edit keeps it
        Assert.Equal("OY3", (string?)edited["shortCode"]);
        Assert.Equal("America/Chicago", (string?)edited["timeZone"]);
        await R2.AssertStatusAsync((HttpStatusCode)422, await admin.PostAsync($"/api/v1/sites/{id}/close", new { reason = "", rowVersion = (int)edited["rowVersion"]! }));
        var closed = await Ok(await admin.PostAsync($"/api/v1/sites/{id}/close", new { reason = "Lease ended", rowVersion = (int)edited["rowVersion"]! }));
        Assert.Equal("closed", (string?)closed["status"]);
        Assert.Contains(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/sites?status=closed")), s => (string?)s!["id"] == id.ToString());
        Assert.DoesNotContain(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/sites?status=active")), s => (string?)s!["id"] == id.ToString());
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PutAsync($"/api/v1/sites/{id}", new
        {
            name = "Old Yard 2", addressLine1 = "7 Test Lane", city = "Springfield", country = "US", timeZone = "America/Chicago", rowVersion = (int)closed["rowVersion"]!,
        }));
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/sites/{id}/calendar/exceptions", new { date = "2026-12-25", kind = "closed", repeatsYearly = true }));
        await Ok(await admin.GetAsync($"/api/v1/sites/{id}")); // still readable
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await admin.SendAsync(HttpMethod.Delete, $"/api/v1/sites/{id}", null)).StatusCode);
        Assert.Equal("42501", (await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.site WHERE id = @id", ("id", id)))).SqlState); // no DELETE grant (and tg_reject_delete behind it)
        var reopened = await Ok(await admin.PostAsync($"/api/v1/sites/{id}/reopen", new { reason = "New lease", rowVersion = (int)closed["rowVersion"]! }));
        Assert.Equal("active", (string?)reopened["status"]);
        var actions = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT action || '|' || coalesce(reason, '') FROM audit.audit_event WHERE entity_id = @id AND action IN ('site.closed', 'site.reopened') ORDER BY seq", ("id", id)));
        Assert.Equal(["site.closed|Lease ended", "site.reopened|New lease"], actions);
    }

    [Fact] // PLT-39 AC3 + AC5: a changed exception keeps the earlier entry as superseded; a pattern with end before start is refused; changes are in the change log
    public async Task PLT39_AC3_AC5_GivenCalendar_WhenExceptionChangedAndBadPattern_ThenSupersededAndRefused()
    {
        var o = await R2.OrgAsync(fx, "sites-cal");
        var admin = await fx.AdminAsync(o);
        var site = o.Org.SiteId;
        var bad = await admin.PutAsync($"/api/v1/sites/{site}/calendar/pattern", new { days = new[] { new { weekday = 1, start = "14:30", end = "06:00" } }, note = "x" });
        await R2.AssertStatusAsync((HttpStatusCode)422, bad);
        Assert.Empty((await Ok(await admin.GetAsync($"/api/v1/sites/{site}/calendar")))["pattern"]!.AsArray());

        var days = Enumerable.Range(1, 5).Select(d => new { weekday = d, start = "06:00", end = "14:30" }).ToArray();
        var cal = await Ok(await admin.PutAsync($"/api/v1/sites/{site}/calendar/pattern", new { days, note = "Day shift" }));
        Assert.Equal(5, cal["pattern"]!.AsArray().Count);
        Assert.Equal("06:00", (string?)cal["pattern"]![0]!["start"]);

        cal = await Ok(await admin.PostAsync($"/api/v1/sites/{site}/calendar/exceptions", new { date = "2026-11-26", kind = "extra_working_day", start = "06:00", end = "10:00", repeatsYearly = false, note = "Half day" }));
        var first = cal["exceptions"]!.AsArray().Single()!;
        // the same date twice is refused (change the entry instead)
        await R2.AssertStatusAsync((HttpStatusCode)422, await admin.PostAsync($"/api/v1/sites/{site}/calendar/exceptions", new { date = "2026-11-26", kind = "closed", repeatsYearly = false }));
        // extra working day without times refused
        await R2.AssertStatusAsync((HttpStatusCode)422, await admin.PostAsync($"/api/v1/sites/{site}/calendar/exceptions", new { date = "2026-12-01", kind = "extra_working_day", repeatsYearly = false }));

        cal = await Ok(await admin.PutAsync($"/api/v1/sites/{site}/calendar/exceptions/{(string)first["id"]!}", new { date = "2026-11-26", kind = "closed", repeatsYearly = false, note = "Thanksgiving" }));
        var entries = cal["exceptions"]!.AsArray().Select(e => e!.AsObject()).ToList();
        Assert.Equal(2, entries.Count);
        var old = entries.Single(e => (string?)e["id"] == (string?)first["id"]);
        var now = entries.Single(e => (string?)e["id"] != (string?)first["id"]);
        Assert.Equal("superseded", (string?)old["state"]);
        Assert.Equal("extra_working_day", (string?)old["kind"]); // the earlier entry is kept as it was
        Assert.Equal((string?)now["id"], (string?)old["supersededById"]);
        Assert.Equal("current", (string?)now["state"]);
        Assert.Equal("closed", (string?)now["kind"]);
        // changing a superseded entry is refused
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PutAsync($"/api/v1/sites/{site}/calendar/exceptions/{(string)old["id"]!}", new { date = "2026-11-26", kind = "closed", repeatsYearly = false }));
        cal = await Ok(await admin.PostAsync($"/api/v1/sites/{site}/calendar/exceptions/{(string)now["id"]!}/withdraw", new { note = "Plant open after all" }));
        Assert.Equal("withdrawn", (string?)cal["exceptions"]!.AsArray().Single(e => (string?)e!["id"] == (string?)now["id"])!["state"]);
        Assert.Equal(2L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.business_calendar_exception")));

        var log = (await Ok(await admin.GetAsync("/api/v1/config-changes?itemType=business_calendar")))["items"]!.AsArray();
        Assert.Contains(log, e => (string?)e!["note"] == "Thanksgiving" && ((string)e["summary"]!).Contains("superseded", StringComparison.Ordinal));
        Assert.Contains(log, e => (string?)e!["note"] == "Day shift");
    }

    [Fact] // PLT-39 AC1/AC2/AC4 (server side): instants are stored once in UTC and the database zone data converts them per site, correct across a DST change
    public async Task PLT39_AC1_AC2_AC4_GivenTwoSitesInTwoZones_WhenConverting_ThenEachInItsOwnZoneAcrossDst()
    {
        var o = await R2.OrgAsync(fx, "sites-tz");
        var admin = await fx.AdminAsync(o);
        var ny = Guid.Parse((string)(await Ok(await admin.PostAsync("/api/v1/sites", NewSite("East Plant", "America/New_York"))))["id"]!);
        var chi = Guid.Parse((string)(await Ok(await admin.PostAsync("/api/v1/sites", NewSite("Central Plant", "America/Chicago"))))["id"]!);
        // 2026-11-01: DST ends in both zones at 02:00 local. 05:30Z is before the change in New York (01:30 EDT), 06:30Z after it (01:30 EST).
        string Local(Guid site, string utc) => fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c,
            "SELECT to_char((@t::timestamptz AT TIME ZONE s.time_zone), 'YYYY-MM-DD HH24:MI') FROM app.site s WHERE s.id = @s", ("t", DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture)), ("s", site))).GetAwaiter().GetResult();
        Assert.Equal("2026-11-01 01:30", Local(ny, "2026-11-01T05:30:00Z"));
        Assert.Equal("2026-11-01 01:30", Local(ny, "2026-11-01T06:30:00Z"));
        Assert.Equal("2026-11-01 00:30", Local(chi, "2026-11-01T05:30:00Z"));
        Assert.Equal("2026-11-01 01:30", Local(chi, "2026-11-01T07:30:00Z"));
        // each site carries its own zone for the screens to name
        Assert.Equal("America/New_York", (string?)(await Ok(await admin.GetAsync($"/api/v1/sites/{ny}")))["timeZone"]);
        Assert.Equal("America/Chicago", (string?)(await Ok(await admin.GetAsync($"/api/v1/sites/{chi}/calendar")))["timeZone"]);
    }
}
