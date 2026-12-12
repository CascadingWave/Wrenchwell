using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.RqQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R2b triage queue and request detail, read parts (spec 8.1, 8.2; contract F35, F36, API "Queue" and "Detail"; PEN-31-AC5
/// and MOB-02-AC2 server halves). GET /requests?tab=&amp;siteId=&amp;locationId=&amp;categoryId=&amp;status=&amp;safety=&amp;source=&amp;myTeams=&amp;q=&amp;page=
/// -> {items:[{id, referenceCode, status, statusLabel, safetyFlag, siteName, locationLabel, assetName, categoryName, suggestedUrgency,
/// requesterName, ageDays, source, routedTeamName}], total, counts:{needsTriage, held, needsInformation, closed, spam?}}.
/// GET /requests/{id} gains category, routedTeam, history [{from, to, actorName, at, reason}], attachments [{id, held, name?}].
/// Assumptions: tab values snake_case (Rb); the default tab is needs_triage; users without requests.triage see their own requests
/// of any status whatever the tab; tab=spam without requests.spam or administer is 403 and their counts carry no "spam" key.
/// States after New other than Held (In review, Needs information, Closed, Spam) need the R3 transitions; their tabs are checked
/// here only for not holding New requests (persisted edge states are Database Engineer data setup).
/// </summary>
public sealed class RequestQueueTests(TestDatabase fx)
{
    private static async Task<Guid> NewRequestAsync(Ctx x, ApiClient? as_ = null, bool safety = false, string? description = null, Guid? category = null) =>
        WoQa.Id(await StaffCreateOkAsync(as_ ?? x.Admin, Rb.WithCategory(StaffRequest(x, safety: safety, description: description), category, null)));

    // ============================================================================ visibility per role (F35, spec 13)

    [Theory] // F35 / spec 8.1: Requester, Operator and Technician (no triage) see only their own requests, on every tab and filter; another's request id is 404
    [InlineData("REQ")]
    [InlineData("OPR")]
    [InlineData("TEC")]
    public async Task WRQ_F35_GivenRoleWithoutTriage_WhenQueueRead_ThenOwnOnly(string role)
    {
        var x = await SetupAsync(fx, "r2b-q-own");
        var u = await fx.WoUserAsync(x.O, WoQa.Roles(role), "own" + role.ToLowerInvariant(), x.Site);
        var mine = await NewRequestAsync(x, u.Client, description: $"Own request {role}");
        var others = await NewRequestAsync(x, x.Admin, safety: true, description: "Someone else's safety request");

        foreach (var query in new[] { "", $"tab={Rb.TabTriage}", "safety=true", $"siteId={x.Site}", "myTeams=true" })
        {
            var ids = Rb.QueueIds(await Rb.QueueAsync(u.Client, query));
            Assert.DoesNotContain(others, ids);
            if (query is "" or "tab=needs_triage") Assert.Contains(mine, ids);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync($"{Requests}/{others}")).StatusCode);
    }

    [Fact] // PEN-31-AC5 (server half): an Operator's list shows only the Operator's own requests, without cost fields; an organization B user gets 404 for an A request id
    public async Task PEN31_AC5_GivenOperatorAndOrganizationB_WhenListAndIdRead_ThenOwnOnlyAndB404()
    {
        var x = await SetupAsync(fx, "r2b-q-opr");
        var b = await SetupAsync(fx, "r2b-q-opr-b");
        var opr = await fx.WoUserAsync(x.O, BaselineRoles.OperatorDriver, "oprq", x.Site);
        var mine = await NewRequestAsync(x, opr.Client, description: "Forklift horn silent");
        var notMine = await NewRequestAsync(x);

        var queue = await Rb.QueueAsync(opr.Client);
        Assert.Equal([mine], Rb.QueueIds(queue).Where(i => i == mine || i == notMine).ToArray());
        Assert.DoesNotMatch("(?i)\"(estimatedCost|cost|rate|hourlyRate)\"", queue.ToJsonString());
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Requests}/{mine}")).StatusCode);
        Assert.DoesNotContain(mine, Rb.QueueIds(await Rb.QueueAsync(b.Admin)));
    }

    [Fact] // spec 13 / R2a deviation 4: a Planner (triage) and an Auditor (audit view, read) see others' requests in scope; a site-1 Planner never sees a site-2 request
    public async Task WRQ_F35_GivenTriageAndAuditor_WhenQueueRead_ThenAllInScope()
    {
        var x = await SetupAsync(fx, "r2b-q-scope");
        var requester = await fx.WoUserAsync(x.O, BaselineRoles.Requester, "scopereq", x.Site);
        var site1 = await NewRequestAsync(x, requester.Client);
        var site2 = WoQa.Id(await StaffCreateOkAsync(x.Admin, StaffRequest(x, site: x.S.Site2, location: x.S.Site2Room)));
        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "scopepln", x.Site);
        var auditor = await fx.WoUserAsync(x.O, BaselineRoles.Auditor, "scopeaud");

        var p = Rb.QueueIds(await Rb.QueueAsync(planner.Client));
        Assert.Contains(site1, p);
        Assert.DoesNotContain(site2, p);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.Client.GetAsync($"{Requests}/{site2}")).StatusCode);
        var a = Rb.QueueIds(await Rb.QueueAsync(auditor.Client));
        Assert.Contains(site1, a);
        Assert.Contains(site2, a);
    }

    // ============================================================================ awaiting confirmation, pinned safety (spec 8.1)

    [Fact] // spec 8.1 / scr-wrq-queue acceptance: an unconfirmed (Awaiting confirmation, not safety-flagged) public request appears on no tab of a reviewer; a safety-flagged public request (New at once, T1) does, flagged
    public async Task WRQ_GivenAwaitingConfirmation_WhenReviewerReadsTabs_ThenOnlySafetyFlaggedShows()
    {
        var x = await SetupAsync(fx, "r2b-q-await");
        await using var sink = new SmtpSink();
        var link = await Rb.EnabledLinkWithQueueAsync(x, sink, await Rb.TeamAsync(x.Admin, "Default", x.Site));
        var (plainCode, _) = await SubmitOkAsync(fx, link.Token, x.S.Room1);
        var (safetyCode, _) = await SubmitOkAsync(fx, link.Token, x.S.Room1, safety: true);
        var plain = await fx.RequestIdAsync(x.Org, plainCode);
        var safety = await fx.RequestIdAsync(x.Org, safetyCode);
        Assert.Equal("awaiting_confirmation", await fx.RequestStatusAsync(x.Org, plain));

        foreach (var tab in new[] { Rb.TabTriage, Rb.TabHeld, Rb.TabInfo, Rb.TabClosed, Rb.TabSpam })
        {
            Assert.DoesNotContain(plain, Rb.QueueIds(await Rb.QueueAsync(x.Admin, $"tab={tab}")));
        }

        var item = Rb.QueueItems(await Rb.QueueAsync(x.Admin, $"tab={Rb.TabTriage}")).Single(i => WoQa.Id(i) == safety);
        Assert.True((bool)item["safetyFlag"]!);
    }

    [Fact] // spec 8.1 / scr-wrq-queue acceptance: safety-flagged requests are pinned on top (safety first, then oldest first) and the item says so in text (safetyFlag + statusLabel or a "Safety" label, not colour)
    public async Task WRQ_GivenSafetyAndOrdinaryRequests_WhenNeedsTriageRead_ThenSafetyPinnedThenOldestFirst()
    {
        var x = await SetupAsync(fx, "r2b-q-pin");
        var oldest = await NewRequestAsync(x, description: "Oldest ordinary");
        await Task.Delay(50);
        var middle = await NewRequestAsync(x, description: "Middle ordinary");
        await Task.Delay(50);
        var safetyNew = await NewRequestAsync(x, safety: true, description: "Newest but safety");
        await Task.Delay(50);
        var safetyNewer = await NewRequestAsync(x, safety: true, description: "Second safety");

        var order = Rb.QueueIds(await Rb.QueueAsync(x.Admin, $"tab={Rb.TabTriage}")).Where(i => i == oldest || i == middle || i == safetyNew || i == safetyNewer).ToArray();
        Assert.Equal([safetyNew, safetyNewer, oldest, middle], order);

        // a filter keeps the pin (category filter on a fresh category holding one safety and one ordinary request)
        var cat = WoQa.Id(await Rb.CreateCategoryAsync(x.Admin, Rb.NewCategory(null, null)));
        var plainCat = await NewRequestAsync(x, category: cat);
        await Task.Delay(50);
        var safetyCat = await NewRequestAsync(x, safety: true, category: cat);
        Assert.Equal([safetyCat, plainCat], Rb.QueueIds(await Rb.QueueAsync(x.Admin, $"tab={Rb.TabTriage}&categoryId={cat}")));
    }

    // ============================================================================ tabs and counts (F35)

    [Fact] // F35: a held public request (unknown contact, link holds) is on the Held tab and not on Needs triage; counts carry needsTriage and held matching the tab totals
    public async Task WRQ_F35_GivenHeldAndNewRequests_WhenTabsRead_ThenEachOnItsTabAndCountsMatch()
    {
        var x = await SetupAsync(fx, "r2b-q-tabs");
        await using var sink = new SmtpSink();
        var link = await Rb.EnabledLinkWithQueueAsync(x, sink, await Rb.TeamAsync(x.Admin, "Default", x.Site), NewLink(x, hold: true));
        var email = Email("held");
        var (code, _) = await SubmitOkAsync(fx, link.Token, x.S.Room1, email);
        await R2.AssertStatusAsync(HttpStatusCode.OK, await ConfirmAsync(PublicClient(fx), await fx.ConfirmTokenAsync(x.Org, sink, email)));
        var held = await fx.RequestIdAsync(x.Org, code);
        Assert.Equal("held", await fx.RequestStatusAsync(x.Org, held));
        var fresh = await NewRequestAsync(x);

        var triage = await Rb.QueueAsync(x.Admin, $"tab={Rb.TabTriage}");
        var heldTab = await Rb.QueueAsync(x.Admin, $"tab={Rb.TabHeld}");
        Assert.Contains(fresh, Rb.QueueIds(triage));
        Assert.DoesNotContain(held, Rb.QueueIds(triage));
        Assert.Contains(held, Rb.QueueIds(heldTab));
        Assert.DoesNotContain(fresh, Rb.QueueIds(heldTab));
        Assert.DoesNotContain(fresh, Rb.QueueIds(await Rb.QueueAsync(x.Admin, $"tab={Rb.TabClosed}")));
        Assert.DoesNotContain(fresh, Rb.QueueIds(await Rb.QueueAsync(x.Admin, $"tab={Rb.TabInfo}")));

        var counts = triage["counts"]!.AsObject();
        Assert.Equal((int)triage["total"]!, (int)counts["needsTriage"]!);
        Assert.Equal((int)heldTab["total"]!, (int)counts["held"]!);
        Assert.True((int)counts["held"]! >= 1);
        Assert.NotNull(counts["needsInformation"]);
        Assert.NotNull(counts["closed"]);
        Assert.NotNull(counts["spam"]); // the administrator holds requests.administer
    }

    [Fact] // F35: the Spam tab needs requests.spam or administer: a Requester gets 403 and no spam count; a Supervisor gets 200 with a spam count
    public async Task WRQ_F35_GivenSpamTab_WhenReadWithoutAndWithPermission_Then403And200()
    {
        var x = await SetupAsync(fx, "r2b-q-spam");
        var req = await fx.WoUserAsync(x.O, BaselineRoles.Requester, "spamreq", x.Site);
        await NewRequestAsync(x, req.Client);
        Assert.Equal(HttpStatusCode.Forbidden, (await req.Client.GetAsync($"{Requests}?tab={Rb.TabSpam}")).StatusCode);
        Assert.Null((await Rb.QueueAsync(req.Client))["counts"]?["spam"]);

        var sup = await fx.WoUserAsync(x.O, BaselineRoles.Supervisor, "spamsup", x.Site);
        var spam = await Rb.QueueAsync(sup.Client, $"tab={Rb.TabSpam}");
        Assert.NotNull(spam["counts"]?["spam"]);
    }

    // ============================================================================ filters and item shape (spec 8.1)

    [Fact] // spec 8.1 filters: categoryId, safety, source, locationId and q (reference code) each narrow the list; an unknown tab or a malformed id is 400/422 (checklist)
    public async Task WRQ_GivenFilters_WhenApplied_ThenListNarrowed()
    {
        var x = await SetupAsync(fx, "r2b-q-filter");
        var cat = WoQa.Id(await Rb.CreateCategoryAsync(x.Admin, Rb.NewCategory(null, null)));
        var withCat = await NewRequestAsync(x, category: cat);
        var safety = await NewRequestAsync(x, safety: true);
        var room2 = WoQa.Id(await StaffCreateOkAsync(x.Admin, StaffRequest(x, location: x.S.Room2)));
        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "fltpln");
        var staffEntered = WoQa.Id(await StaffCreateOkAsync(planner.Client, StaffRequest(x, enteredFor: new { name = "Cal Caller" })));

        Assert.Equal([withCat], Rb.QueueIds(await Rb.QueueAsync(x.Admin, $"categoryId={cat}")));
        var safe = Rb.QueueIds(await Rb.QueueAsync(x.Admin, "safety=true"));
        Assert.Contains(safety, safe);
        Assert.DoesNotContain(withCat, safe);
        var bySource = Rb.QueueIds(await Rb.QueueAsync(x.Admin, "source=staff_entered"));
        Assert.Contains(staffEntered, bySource);
        Assert.DoesNotContain(withCat, bySource);
        var byLocation = Rb.QueueIds(await Rb.QueueAsync(x.Admin, $"locationId={x.S.Room2}"));
        Assert.Contains(room2, byLocation);
        Assert.DoesNotContain(withCat, byLocation);
        var code = (string)(await WoQa.OkAsync(await x.Admin.GetAsync($"{Requests}/{withCat}"), "detail"))["referenceCode"]!;
        Assert.Equal([withCat], Rb.QueueIds(await Rb.QueueAsync(x.Admin, $"q={Uri.EscapeDataString(code)}")));

        Assert.True((int)(await x.Admin.GetAsync($"{Requests}?tab=everything")).StatusCode is 400 or 422);
        Assert.True((int)(await x.Admin.GetAsync($"{Requests}?categoryId=not-a-guid")).StatusCode is 400 or 422);
    }

    [Fact] // contract "Queue": every item carries the listed fields (category, routed team, requester, age and source included)
    public async Task WRQ_GivenRequest_WhenListed_ThenItemCarriesContractFields()
    {
        var x = await SetupAsync(fx, "r2b-q-shape");
        var team = await Rb.TeamAsync(x.Admin, "Shape crew", x.Site);
        await Rb.SiteQueueAsync(x.Admin, x.Site, team);
        var electrical = await Rb.CategoryIdAsync(x.Admin, "Electrical");
        var id = WoQa.Id(await StaffCreateOkAsync(x.Admin, Rb.WithCategory(StaffRequest(x, asset: x.W.PlainAsset, urgency: "urgent"), electrical, null)));
        var item = Rb.QueueItems(await Rb.QueueAsync(x.Admin)).Single(i => WoQa.Id(i) == id);
        foreach (var f in new[] { "referenceCode", "status", "statusLabel", "safetyFlag", "siteName", "locationLabel", "assetName", "categoryName", "suggestedUrgency", "requesterName", "ageDays", "source", "routedTeamName" })
        {
            Assert.True(item.ContainsKey(f), $"queue item carries {f}: {item.ToJsonString()}");
        }

        Assert.Equal("Electrical", (string?)item["categoryName"]);
        Assert.Equal("Main Plant", (string?)item["siteName"]);
        Assert.Equal("Transfer pump 2", (string?)item["assetName"]);
        Assert.Equal("urgent", (string?)item["suggestedUrgency"]);
        Assert.Equal(0, (int)item["ageDays"]!);
        Assert.StartsWith("Shape crew", (string?)item["routedTeamName"] ?? string.Empty, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace((string?)item["requesterName"]));
    }

    [Fact] // WRQ-10-AC5 (server half) / F35: "my teams" lists the requests routed to the caller's teams only
    public async Task WRQ10_GivenMyTeams_WhenApplied_ThenOnlyRequestsOfCallersTeams()
    {
        var x = await SetupAsync(fx, "r2b-q-myteams");
        var me = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "myteam", x.Site);
        var mine = await Rb.TeamAsync(x.Admin, "My crew", x.Site, me.Id);
        var theirs = await Rb.TeamAsync(x.Admin, "Their crew", x.Site);
        await Rb.SiteQueueAsync(x.Admin, x.Site, theirs);
        await Rb.CreateRuleAsync(x.Admin, Rb.NewRule(x.Site, mine, location: x.S.Room2));
        var toMine = WoQa.Id(await StaffCreateOkAsync(x.Admin, StaffRequest(x, location: x.S.Room2)));
        var toTheirs = WoQa.Id(await StaffCreateOkAsync(x.Admin, StaffRequest(x, location: x.S.Room1)));

        var ids = Rb.QueueIds(await Rb.QueueAsync(me.Client, "myTeams=true"));
        Assert.Contains(toMine, ids);
        Assert.DoesNotContain(toTheirs, ids);
        Assert.Contains(toTheirs, Rb.QueueIds(await Rb.QueueAsync(me.Client))); // without the filter the reviewer sees the whole site
    }

    // ============================================================================ detail read view (F36)

    [Fact] // F36: the detail carries the category at its version with values, the routed team, the status history (to "new", actor, time) and the attachments list; triage sees the contact email of a public request, a non-triage reader (Auditor) does not
    public async Task WRQ_F36_GivenPublicRequest_WhenDetailRead_ThenCategoryRoutedTeamHistoryAndEmailOnlyForTriage()
    {
        var x = await SetupAsync(fx, "r2b-q-detail");
        await using var sink = new SmtpSink();
        var team = await Rb.TeamAsync(x.Admin, "Detail crew", x.Site);
        var cat = WoQa.Id(await Rb.CreateCategoryAsync(x.Admin, Rb.NewCategory(null, null, Rb.Field("water_on_floor", "Is water on the floor?", "yesno", required: true, visibleToAnonymous: true))));
        var link = await Rb.EnabledLinkWithQueueAsync(x, sink, team, NewLink(x, hold: false));
        var email = Email("detail");
        var c = PublicClient(fx);
        var f = await FormAsync(c, link.Token);
        var code = await SubmittedAsync(await SubmitAsync(c, link.Token, f, Rb.WithCategory(Submission(f, x.S.Room1, email), cat, new Dictionary<string, object?> { ["water_on_floor"] = true })));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await ConfirmAsync(PublicClient(fx), await fx.ConfirmTokenAsync(x.Org, sink, email)));
        var id = await fx.RequestIdAsync(x.Org, code);

        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "detpln", x.Site);
        var view = await WoQa.OkAsync(await planner.Client.GetAsync($"{Requests}/{id}"), "triage detail");
        var category = view["category"]!.AsObject();
        Assert.Equal(cat, WoQa.Id(category));
        Assert.Equal(1, (int)category["version"]!);
        Assert.Equal("Is water on the floor?", (string?)category["fields"]![0]!["label"]);
        Assert.Equal("true", category["values"]!["water_on_floor"]!.ToJsonString());
        Assert.Equal(team, Guid.Parse((string)(view["routedTeam"]?["id"] ?? view["routedTeamId"])!));
        var history = view["history"]!.AsArray().Select(h => h!.AsObject()).ToList();
        Assert.Contains(history, h => (string?)h["to"] == "awaiting_confirmation");
        Assert.Contains(history, h => (string?)h["to"] == "new" && (string?)h["from"] == "awaiting_confirmation" && h["at"] is not null);
        Assert.NotNull(view["attachments"]);
        Assert.Equal(email, (string?)view["contactEmail"]);

        var auditor = await fx.WoUserAsync(x.O, BaselineRoles.Auditor, "detaud");
        var read = await WoQa.OkAsync(await auditor.Client.GetAsync($"{Requests}/{id}"), "auditor detail");
        Assert.DoesNotContain("contactEmail", read.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(email, read.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // F36: a staff request's history has its submit entry (to "new") with the actor's name; the owner's own view has the history too
    public async Task WRQ_F36_GivenStaffRequest_WhenDetailRead_ThenHistoryHasSubmitEntry()
    {
        var x = await SetupAsync(fx, "r2b-q-hist");
        var req = await fx.WoUserAsync(x.O, BaselineRoles.Requester, "histreq", x.Site);
        var id = await NewRequestAsync(x, req.Client);
        var view = await WoQa.OkAsync(await req.Client.GetAsync($"{Requests}/{id}"), "owner detail");
        var entry = view["history"]!.AsArray().Select(h => h!.AsObject()).Single(h => (string?)h["to"] == "new");
        Assert.Equal(req.Name, (string?)entry["actorName"]);
        Assert.InRange((DateTimeOffset)entry["at"]!, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5));
    }

    [Fact] // checklist floor: the queue and detail answer 401 unauthenticated
    public async Task WRQ_GivenNoSession_WhenQueueOrDetailRead_Then401()
    {
        var x = await SetupAsync(fx, "r2b-q-anon");
        var id = await NewRequestAsync(x);
        var anon = new ApiClient(fx.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync($"{Requests}?tab={Rb.TabTriage}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync($"{Requests}/{id}")).StatusCode);
    }

    [Fact] // performance floor (role rules): the Needs triage tab with counts over 150 requests (a third safety-flagged) answers within 2 seconds
    public async Task WRQ_Performance_GivenManyRequests_WhenNeedsTriageRead_ThenUnderTwoSeconds()
    {
        var x = await SetupAsync(fx, "r2b-q-perf");
        for (var i = 0; i < 150; i++) await NewRequestAsync(x, safety: i % 3 == 0, description: $"Queue volume {i}");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var q = await Rb.QueueAsync(x.Admin, $"tab={Rb.TabTriage}");
        sw.Stop();
        Assert.True((int)q["counts"]!["needsTriage"]! >= 150);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"GET /requests?tab=needs_triage took {sw.ElapsedMilliseconds} ms");
        Assert.True((bool)Rb.QueueItems(q)[0]["safetyFlag"]!, "the first item of the page is a pinned safety request");
    }
}
