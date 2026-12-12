using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.RqQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R2b request routing (WRQ-10 AC1-AC5 server halves; contract F34 and API "Routing"; spec 14). Routes (requests.administer):
/// GET/POST/PUT /admin/requests/routing-rules[/{id}], POST /{id}/retire; GET/PUT /admin/requests/site-queues/{siteId} {teamId}.
/// Resolution at submit (T1 after confirm, T2, T3) writes work_request.routed_team_id and routing_reason and audits
/// requests.request.routed (payload team and reason). Rule changes audit requests.routingrule.created|updated|retired with before
/// and after and never re-route existing requests. A retired team falls to the default queue and notifies the administrator
/// (notification type requests.routing_team_retired). The intake enable precondition routing_queue checks the site queue.
/// The specificity order itself is proven at unit level (RoutingResolverTests); here one case per rule kind end to end.
/// WRQ-10-AC3 reading (F34 routes to teams, not people): a rule naming a team of another site is refused at save (422, scope
/// stated); a reviewer limited to site 1 who belongs to the team that receives a site 2 request still cannot see it (404).
/// </summary>
public sealed class RequestRoutingTests(TestDatabase fx)
{
    private static async Task<Guid> StaffRequestIdAsync(Ctx x, Guid? category = null, Guid? location = null, Guid? site = null, ApiClient? as_ = null) =>
        WoQa.Id(await StaffCreateOkAsync(as_ ?? x.Admin, Rb.WithCategory(StaffRequest(x, site: site, location: location), category, null)));

    // ============================================================================ AC1

    [Fact] // WRQ-10-AC1: rule "Electrical at Building 2 -> Team E": a matching request is routed to Team E (routed_team_id, reason, routed audit), appears under "my teams" for a Team E member and in the all-requests view of a wider-scope user
    public async Task WRQ10_AC1_GivenCategoryLocationRule_WhenMatchingRequestSubmitted_ThenRoutedToTeamAndVisible()
    {
        var x = await SetupAsync(fx, "r2b-route-ac1");
        var building2 = await fx.LocationAsync(x.Org, x.Site, "Building 2 " + Guid.NewGuid().ToString("N")[..4]);
        var room = await fx.LocationAsync(x.Org, building2, "Switch room");
        var member = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "teame", x.Site);
        var teamE = await Rb.TeamAsync(x.Admin, "Team E", x.Site, member.Id);
        var fallback = await Rb.TeamAsync(x.Admin, "Facilities queue", x.Site);
        await Rb.SiteQueueAsync(x.Admin, x.Site, fallback);
        var electrical = await Rb.CategoryIdAsync(x.Admin, "Electrical");
        var rule = await Rb.CreateRuleAsync(x.Admin, Rb.NewRule(x.Site, teamE, electrical, building2));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "requests.routingrule.created", rule));

        var id = await StaffRequestIdAsync(x, electrical, room);
        Assert.Equal(teamE.ToString(), await Rb.ColumnAsync(fx, x.Org, id, "routed_team_id"));
        Assert.False(string.IsNullOrWhiteSpace(await Rb.ColumnAsync(fx, x.Org, id, "routing_reason")));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "requests.request.routed", id));
        Assert.Contains(teamE.ToString(), await fx.AuditTextAsync(x.Org, "requests.request.routed", id), StringComparison.Ordinal);

        Assert.Contains(id, Rb.QueueIds(await Rb.QueueAsync(member.Client, "myTeams=true")));
        var wide = Rb.QueueItems(await Rb.QueueAsync(x.Admin));
        var item = wide.Single(i => WoQa.Id(i) == id);
        Assert.StartsWith("Team E", (string?)item["routedTeamName"] ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("Electrical", (string?)item["categoryName"]);

        // a non-matching request (another category) goes to the site default queue, not Team E
        var other = await StaffRequestIdAsync(x, await Rb.CategoryIdAsync(x.Admin, "Plumbing or leak"), room);
        Assert.Equal(fallback.ToString(), await Rb.ColumnAsync(fx, x.Org, other, "routed_team_id"));
        Assert.DoesNotContain(other, Rb.QueueIds(await Rb.QueueAsync(member.Client, "myTeams=true")));
    }

    [Fact] // F34 end to end: a location-subtree rule (no category) and a category rule (no location) each route; the location rule wins over the category rule
    public async Task WRQ10_GivenLocationRuleAndCategoryRule_WhenBothMatch_ThenLocationRuleWins()
    {
        var x = await SetupAsync(fx, "r2b-route-kinds");
        var byLocation = await Rb.TeamAsync(x.Admin, "Room 2 crew", x.Site);
        var byCategory = await Rb.TeamAsync(x.Admin, "Plumbers", x.Site);
        await Rb.SiteQueueAsync(x.Admin, x.Site, await Rb.TeamAsync(x.Admin, "Default", x.Site));
        var plumbing = await Rb.CategoryIdAsync(x.Admin, "Plumbing or leak");
        await Rb.CreateRuleAsync(x.Admin, Rb.NewRule(x.Site, byLocation, location: x.S.Room2));
        await Rb.CreateRuleAsync(x.Admin, Rb.NewRule(x.Site, byCategory, category: plumbing));

        Assert.Equal(byLocation.ToString(), await Rb.ColumnAsync(fx, x.Org, await StaffRequestIdAsync(x, plumbing, x.S.Room2), "routed_team_id"));
        Assert.Equal(byCategory.ToString(), await Rb.ColumnAsync(fx, x.Org, await StaffRequestIdAsync(x, plumbing, x.S.Room1), "routed_team_id"));
        Assert.Equal(byLocation.ToString(), await Rb.ColumnAsync(fx, x.Org, await StaffRequestIdAsync(x, null, x.S.Room2), "routed_team_id"));
    }

    [Fact] // F34 / T1: an anonymous request is routed when it is confirmed (it becomes New); the routed event exists once
    public async Task WRQ10_AC1_GivenPublicRequest_WhenConfirmed_ThenRouted()
    {
        var x = await SetupAsync(fx, "r2b-route-pub");
        await using var sink = new SmtpSink();
        var queue = await Rb.TeamAsync(x.Admin, "Default", x.Site);
        var roomTeam = await Rb.TeamAsync(x.Admin, "Room 1 crew", x.Site);
        await Rb.CreateRuleAsync(x.Admin, Rb.NewRule(x.Site, roomTeam, location: x.S.Room1));
        var link = await Rb.EnabledLinkWithQueueAsync(x, sink, queue, NewLink(x, hold: false));
        var email = Email("route");
        var (code, _) = await SubmitOkAsync(fx, link.Token, x.S.Room1, email);
        var id = await fx.RequestIdAsync(x.Org, code);
        await R2.AssertStatusAsync(HttpStatusCode.OK, await ConfirmAsync(PublicClient(fx), await fx.ConfirmTokenAsync(x.Org, sink, email)));

        Assert.Equal("new", await fx.RequestStatusAsync(x.Org, id));
        Assert.Equal(roomTeam.ToString(), await Rb.ColumnAsync(fx, x.Org, id, "routed_team_id"));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "requests.request.routed", id));
    }

    // ============================================================================ AC2

    [Fact] // WRQ-10-AC2: no matching rule -> the site default queue; a rule whose team was retired -> the default queue too, the administrator is notified (requests.routing_team_retired); no request is unrouted
    public async Task WRQ10_AC2_GivenNoRuleAndRetiredTeam_WhenSubmitted_ThenBothToDefaultQueueAndAdminFlagged()
    {
        var x = await SetupAsync(fx, "r2b-route-ac2");
        var queue = await Rb.TeamAsync(x.Admin, "Default", x.Site);
        var doomed = await Rb.TeamAsync(x.Admin, "Old electricians", x.Site);
        await Rb.SiteQueueAsync(x.Admin, x.Site, queue);
        var electrical = await Rb.CategoryIdAsync(x.Admin, "Electrical");
        await Rb.CreateRuleAsync(x.Admin, Rb.NewRule(x.Site, doomed, category: electrical));
        await Rb.RetireTeamAsync(x.Admin, doomed);
        var noticesBefore = await Rb.NoticesAsync(fx, x.Org, Rb.RetiredTeamNotice);

        var unmatched = await StaffRequestIdAsync(x, await Rb.CategoryIdAsync(x.Admin, "Heating and cooling"));
        var retired = await StaffRequestIdAsync(x, electrical);

        Assert.Equal(queue.ToString(), await Rb.ColumnAsync(fx, x.Org, unmatched, "routed_team_id"));
        Assert.Equal(queue.ToString(), await Rb.ColumnAsync(fx, x.Org, retired, "routed_team_id"));
        Assert.True(await Rb.NoticesAsync(fx, x.Org, Rb.RetiredTeamNotice) > noticesBefore, "the administrator is told the rule's team is retired");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_request WHERE id = ANY(@i) AND routed_team_id IS NULL", ("i", new[] { unmatched, retired })));
        Assert.Contains("retired", await fx.AuditTextAsync(x.Org, "requests.request.routed", retired), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // F34 "never lost": no rule and no default queue -> the request stays unrouted (routed_team_id null) and every reviewer of the site still sees it in Needs triage
    public async Task WRQ10_AC2_GivenNoRuleAndNoDefaultQueue_WhenSubmitted_ThenUnroutedButVisibleToSiteReviewers()
    {
        var x = await SetupAsync(fx, "r2b-route-none");
        var reviewer = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "unrouted", x.Site);
        var id = await StaffRequestIdAsync(x);
        Assert.Null(await Rb.ColumnAsync(fx, x.Org, id, "routed_team_id"));
        Assert.Contains(id, Rb.QueueIds(await Rb.QueueAsync(reviewer.Client, $"tab={Rb.TabTriage}")));
        Assert.Contains(id, Rb.QueueIds(await Rb.QueueAsync(x.Admin)));
    }

    // ============================================================================ AC3

    [Fact] // WRQ-10-AC3: a rule at site 2 naming a team of site 1 is refused at save (422, the scope mismatch stated), nothing stored or audited
    public async Task WRQ10_AC3_GivenTeamOfAnotherSite_WhenRuleSaved_Then422ScopeMismatch()
    {
        var x = await SetupAsync(fx, "r2b-route-ac3");
        var site1Team = await Rb.TeamAsync(x.Admin, "Site 1 crew", x.Site);
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_routing_rule");
        var res = await x.Admin.PostAsync(Rb.RoutingRules, Rb.NewRule(x.S.Site2, site1Team, location: x.S.Site2Room));
        var text = await Rb.TextAsync(res);
        Assert.True((int)res.StatusCode == 422, $"team of site 1 on a site 2 rule: {(int)res.StatusCode} {text}");
        Assert.Contains("scope", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_routing_rule"));
        Assert.Equal(0L, await Rb.AuditAnyAsync(fx, x.Org, "requests.routingrule.created"));
        // a location of site 1 on a site 2 rule is refused as well
        var mixed = await x.Admin.PostAsync(Rb.RoutingRules, Rb.NewRule(x.S.Site2, await Rb.TeamAsync(x.Admin, "Depot crew", x.S.Site2), location: x.S.Room1));
        Assert.True((int)mixed.StatusCode is 404 or 422, $"site 1 location on a site 2 rule: {(int)mixed.StatusCode}");
    }

    [Fact] // WRQ-10-AC3 / Priya Nair lens: a reviewer limited to site 1 who belongs to the team that receives a site 2 request cannot see it (not in any list or "my teams", 404 by id)
    public async Task WRQ10_AC3_GivenSite1ReviewerInReceivingTeam_WhenSite2RequestRouted_ThenNotVisibleAnd404()
    {
        var x = await SetupAsync(fx, "r2b-route-ac3v");
        var site1Reviewer = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "s1rev", x.Site);
        // Developer ruling (disclosed test edit): teams keep the Run 1 site rule, so the receiving team belongs to site 2 and has the site-1-only reviewer as a member
        var site2Team = await Rb.TeamAsync(x.Admin, "Depot crew", x.S.Site2, site1Reviewer.Id);
        await Rb.SiteQueueAsync(x.Admin, x.S.Site2, site2Team);

        var id = await StaffRequestIdAsync(x, null, x.S.Site2Room, x.S.Site2);
        Assert.Equal(site2Team.ToString(), await Rb.ColumnAsync(fx, x.Org, id, "routed_team_id"));
        Assert.DoesNotContain(id, Rb.QueueIds(await Rb.QueueAsync(site1Reviewer.Client, "myTeams=true")));
        Assert.DoesNotContain(id, Rb.QueueIds(await Rb.QueueAsync(site1Reviewer.Client)));
        Assert.Equal(HttpStatusCode.NotFound, (await site1Reviewer.Client.GetAsync($"{Requests}/{id}")).StatusCode);
    }

    // ============================================================================ AC4

    [Fact] // WRQ-10-AC4: editing a rule keeps the earlier request's queue; requests.routingrule.updated records before and after; later requests use the new team; retire audited and stops matching
    public async Task WRQ10_AC4_GivenRoutedRequest_WhenRuleEdited_ThenEarlierKeepsQueueAndChangeAudited()
    {
        var x = await SetupAsync(fx, "r2b-route-ac4");
        var queue = await Rb.TeamAsync(x.Admin, "Default", x.Site);
        var first = await Rb.TeamAsync(x.Admin, "First crew", x.Site);
        var second = await Rb.TeamAsync(x.Admin, "Second crew", x.Site);
        await Rb.SiteQueueAsync(x.Admin, x.Site, queue);
        var rule = await Rb.CreateRuleAsync(x.Admin, Rb.NewRule(x.Site, first, location: x.S.Room1));
        var earlier = await StaffRequestIdAsync(x, null, x.S.Room1);
        Assert.Equal(first.ToString(), await Rb.ColumnAsync(fx, x.Org, earlier, "routed_team_id"));

        var current = await Rb.RuleAsync(x.Admin, rule);
        var put = await x.Admin.PutAsync($"{Rb.RoutingRules}/{rule}", new { siteId = x.Site, categoryId = (Guid?)null, locationId = x.S.Room1, teamId = second, rowVersion = (int)current["rowVersion"]! });
        Assert.True(put.StatusCode == HttpStatusCode.OK, $"PUT rule: {(int)put.StatusCode} {await Rb.TextAsync(put)}");

        Assert.Equal(first.ToString(), await Rb.ColumnAsync(fx, x.Org, earlier, "routed_team_id")); // prospective only
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "requests.routingrule.updated", rule));
        var audit = await fx.AuditTextAsync(x.Org, "requests.routingrule.updated", rule);
        Assert.Contains(first.ToString(), audit, StringComparison.Ordinal);
        Assert.Contains(second.ToString(), audit, StringComparison.Ordinal);
        Assert.Equal(second.ToString(), await Rb.ColumnAsync(fx, x.Org, await StaffRequestIdAsync(x, null, x.S.Room1), "routed_team_id"));

        var rv = (int)(await Rb.RuleAsync(x.Admin, rule))["rowVersion"]!;
        var retire = await x.Admin.PostAsync($"{Rb.RoutingRules}/{rule}/retire", new { rowVersion = rv, note = "QA" });
        Assert.True(retire.StatusCode == HttpStatusCode.OK, $"retire rule: {(int)retire.StatusCode} {await Rb.TextAsync(retire)}");
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "requests.routingrule.retired", rule));
        Assert.Equal(queue.ToString(), await Rb.ColumnAsync(fx, x.Org, await StaffRequestIdAsync(x, null, x.S.Room1), "routed_team_id"));
        Assert.Equal(first.ToString(), await Rb.ColumnAsync(fx, x.Org, earlier, "routed_team_id"));
    }

    [Fact] // F34: changing the site default queue is audited (requests.sitequeue.updated) and does not re-route earlier requests
    public async Task WRQ10_AC4_GivenSiteQueueChanged_WhenSaved_ThenAuditedAndProspective()
    {
        var x = await SetupAsync(fx, "r2b-route-sq");
        var a = await Rb.TeamAsync(x.Admin, "Queue A", x.Site);
        var b = await Rb.TeamAsync(x.Admin, "Queue B", x.Site);
        await Rb.SiteQueueAsync(x.Admin, x.Site, a);
        var earlier = await StaffRequestIdAsync(x);
        await Rb.SiteQueueAsync(x.Admin, x.Site, b);
        Assert.True(await Rb.AuditAnyAsync(fx, x.Org, "requests.sitequeue.updated") >= 2);
        Assert.Contains(b.ToString(), await Rb.LastAuditTextAsync(fx, x.Org, "requests.sitequeue.updated"), StringComparison.Ordinal);
        Assert.Equal(a.ToString(), await Rb.ColumnAsync(fx, x.Org, earlier, "routed_team_id"));
        var got = await WoQa.OkAsync(await x.Admin.GetAsync($"{Rb.SiteQueues}/{x.Site}"), "GET site queue");
        Assert.Equal(b.ToString(), (string?)got["teamId"]);
    }

    // ============================================================================ AC5, permissions, checklist

    [Fact] // WRQ-10-AC5: organization B gets 404 for A's rules and A's site queue, does not list them, and cannot point its rules at A's team
    public async Task WRQ10_AC5_GivenOrganizationB_WhenRequestingARules_Then404()
    {
        var x = await SetupAsync(fx, "r2b-route-iso");
        var b = await SetupAsync(fx, "r2b-route-iso-b");
        var team = await Rb.TeamAsync(x.Admin, "A crew", x.Site);
        var rule = await Rb.CreateRuleAsync(x.Admin, Rb.NewRule(x.Site, team, location: x.S.Room1));
        await Rb.SiteQueueAsync(x.Admin, x.Site, team);

        var get = await b.Admin.GetAsync($"{Rb.RoutingRules}/{rule}");
        var unknown = await b.Admin.GetAsync($"{Rb.RoutingRules}/{Guid.CreateVersion7()}");
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(await NeutralBodyAsync(unknown), await NeutralBodyAsync(get));
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PutAsync($"{Rb.RoutingRules}/{rule}", new { siteId = b.Site, locationId = b.S.Room1, teamId = team, rowVersion = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"{Rb.RoutingRules}/{rule}/retire", new { rowVersion = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Rb.SiteQueues}/{x.Site}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PutAsync($"{Rb.SiteQueues}/{x.Site}", new { teamId = team })).StatusCode);
        Assert.DoesNotContain(rule.ToString(), (await Rb.TextAsync(await b.Admin.GetAsync(Rb.RoutingRules))), StringComparison.Ordinal);
        var foreignTeam = await b.Admin.PostAsync(Rb.RoutingRules, Rb.NewRule(b.Site, team, location: b.S.Room1));
        Assert.True((int)foreignTeam.StatusCode is 404 or 422, $"B rule with A's team: {(int)foreignTeam.StatusCode}");
        Assert.Equal(team.ToString(), await Rb.ColumnAsync(fx, x.Org, await StaffRequestIdAsync(x, null, x.S.Room1), "routed_team_id"));
    }

    [Theory] // spec 13: routing is requests.administer only (Planner, Requester, Technician -> 403 on rule create and site queue PUT; nothing stored)
    [InlineData("PLN")]
    [InlineData("REQ")]
    [InlineData("TEC")]
    public async Task WRQ10_GivenRoleWithoutAdminister_WhenChangingRouting_Then403(string role)
    {
        var x = await SetupAsync(fx, "r2b-route-403");
        var team = await Rb.TeamAsync(x.Admin, "Crew", x.Site);
        var u = await fx.WoUserAsync(x.O, WoQa.Roles(role), "rt" + role.ToLowerInvariant());
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_routing_rule");
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PostAsync(Rb.RoutingRules, Rb.NewRule(x.Site, team, location: x.S.Room1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PutAsync($"{Rb.SiteQueues}/{x.Site}", new { teamId = team })).StatusCode);
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_routing_rule"));
    }

    [Fact] // checklist floor: unauthenticated 401; a rule without a team or a site, or with an unknown team, is refused 422/404; nothing stored
    public async Task WRQ10_Validation_GivenBadRule_WhenSaved_ThenRefused()
    {
        var x = await SetupAsync(fx, "r2b-route-valid");
        var team = await Rb.TeamAsync(x.Admin, "Crew", x.Site);
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_routing_rule");
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).PostAsync(Rb.RoutingRules, Rb.NewRule(x.Site, team))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync(Rb.RoutingRules)).StatusCode);
        var noTeam = Rb.NewRule(x.Site, team, location: x.S.Room1);
        noTeam["teamId"] = null;
        var noSite = Rb.NewRule(x.Site, team, location: x.S.Room1);
        noSite["siteId"] = null;
        foreach (var (what, body) in new[] { ("no team", noTeam), ("no site", noSite), ("unknown team", Rb.NewRule(x.Site, Guid.CreateVersion7(), location: x.S.Room1)) })
        {
            var res = await x.Admin.PostAsync(Rb.RoutingRules, body);
            Assert.True((int)res.StatusCode is 422 or 404 or 400, $"{what}: {(int)res.StatusCode} {await Rb.TextAsync(res)}");
        }

        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_routing_rule"));
        var sq = await x.Admin.PutAsync($"{Rb.SiteQueues}/{x.Site}", new { teamId = Guid.CreateVersion7() });
        Assert.True((int)sq.StatusCode is 422 or 404, $"site queue with an unknown team: {(int)sq.StatusCode}");
    }

    // ============================================================================ enable precondition (R2a "routing queue", now enforced)

    [Fact] // F34 / spec 5.2: enabling a link whose site has no default queue is refused 422 intake_not_ready listing routing_queue; once the site queue is set, enable succeeds
    public async Task WRQ12_GivenNoSiteQueue_WhenEnabled_ThenRoutingQueueMissingThenEnabledOnceSet()
    {
        var x = await SetupAsync(fx, "r2b-route-enable");
        await using var sink = new SmtpSink();
        await MailToAsync(x.Admin, sink);
        var link = await CreateLinkAsync(x.Admin, NewLink(x));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await ReviewersAsync(x.Admin, link.Id, [x.Designated], [x.Fallback]));

        var problem = await WoQa.RefusedAsync(await ActAsync(x.Admin, link.Id, "enable"), (HttpStatusCode)422, "intake_not_ready", "enable without a site queue");
        var missing = problem?["missing"]?.AsArray().Select(n => (string)n!).ToArray() ?? [];
        Assert.Equal(["routing_queue"], missing);
        Assert.Equal("disabled", await fx.LinkStatusAsync(x.Org, link.Id));

        await Rb.SiteQueueAsync(x.Admin, x.Site, await Rb.TeamAsync(x.Admin, "Default", x.Site));
        var ok = await ActAsync(x.Admin, link.Id, "enable");
        Assert.True(ok.StatusCode == HttpStatusCode.OK, $"enable with a site queue: {(int)ok.StatusCode} {await Rb.TextAsync(ok)}");
        Assert.Equal("enabled", await fx.LinkStatusAsync(x.Org, link.Id));
    }
}
