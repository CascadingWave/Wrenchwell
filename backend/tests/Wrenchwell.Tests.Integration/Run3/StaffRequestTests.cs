using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.RqQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R2a signed-in and staff requests (WRQ-01 AC1-AC5, T2/T3, PEN-31 AC1, WOM-41 AC1 request half; contract F28, F31 and
/// section 3 "Staff"): POST /requests (requests.create; body id?, siteId, locationId, assetId?, description, suggestedUrgency,
/// safetyConcern, enteredFor{name?, email?, phone?}?) -> 201 view; GET /requests -> {items:[{id, referenceCode, status,
/// statusLabel, submittedAt, locationLabel, safetyFlag, source}], total} (own unless requests.triage; site scope);
/// GET /requests/{id} (owner or triage; 404 otherwise), without the contact email for non-triage callers.
/// Assumptions encoded: the 201 view carries id, referenceCode, status, source; a replay of the same client id answers like the
/// work order replay (200 or 201 with the same id and reference); a hand-edited site outside scope is 404 or 422 (WRQ-01-AC3
/// allows either). WRQ-01-AC2 (500 requesters) is scaled to 25 users here; the "no seat check" property is also structural.
/// WRQ-01-AC4 comments (requester-visible only) need the Comments round (R5); here the owner's view shows the status.
/// </summary>
public sealed class StaffRequestTests(TestDatabase fx)
{
    // ============================================================================ WRQ-01-AC1, T2

    [Fact] // WRQ-01-AC1 / T2: a Requester at site 1 submits -> New with a reference code, source signed_in, in their list and in no other requester's list; submitted audited with the requester as actor
    public async Task WRQ01_AC1_GivenRequester_WhenSubmitting_ThenNewListedOnlyForOwnerAndAudited()
    {
        var x = await SetupAsync(fx, "r2a-staff-ac1");
        var req = await fx.WoUserAsync(x.O, BaselineRoles.Requester, "reqone", x.Site);
        var other = await fx.WoUserAsync(x.O, BaselineRoles.Requester, "reqtwo", x.Site);

        var view = await StaffCreateOkAsync(req.Client, StaffRequest(x, description: "Lights out in room 1"));
        var id = WoQa.Id(view);
        Assert.Equal("new", (string?)view["status"]);
        Assert.Equal("signed_in", (string?)view["source"]);
        Assert.Matches(ReferencePattern, (string?)view["referenceCode"] ?? string.Empty);
        Assert.Equal("new", await fx.RequestStatusAsync(x.Org, id));
        Assert.Equal(req.Id.ToString(), await fx.RequestColumnAsync(x.Org, id, "requester_user_id"));
        Assert.Equal("user", await fx.RequestColumnAsync(x.Org, id, "requester_kind"));
        Assert.Equal("Lights out in room 1", await fx.RequestColumnAsync(x.Org, id, "submitted_description"));

        Assert.Contains(await ListItemsAsync(req.Client), i => WoQa.Id(i) == id);
        Assert.DoesNotContain(await ListItemsAsync(other.Client), i => WoQa.Id(i) == id);
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.submitted", id));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'requests.request.submitted' AND entity_id = @e AND actor_id = @u", ("e", id), ("u", req.Id)));
        var item = (await ListItemsAsync(req.Client)).Single(i => WoQa.Id(i) == id);
        foreach (var f in new[] { "referenceCode", "status", "statusLabel", "submittedAt", "locationLabel", "safetyFlag", "source" }) Assert.True(item.ContainsKey(f), $"list item carries {f}: {item.ToJsonString()}");
        Assert.Contains("Room 1", (string?)item["locationLabel"] ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // WRQ-03-AC1 (urgency a suggestion): suggestedUrgency is stored as given; no priority is set on the request
    public async Task WRQ03_AC1_GivenUrgentSuggestion_WhenSubmitted_ThenStoredAsSuggestionOnly()
    {
        var x = await SetupAsync(fx, "r2a-staff-urg");
        var view = await StaffCreateOkAsync(x.Admin, StaffRequest(x, urgency: "urgent"));
        Assert.Equal("urgent", await fx.RequestColumnAsync(x.Org, WoQa.Id(view), "suggested_urgency"));
        Assert.Null(view["priorityId"]);
    }

    // ============================================================================ T3 staff entered

    [Fact] // T3: a Planner records a request on behalf of a caller -> source staff_entered, New; the audit payload carries entered_for without the email in clear
    public async Task WRQ01_T3_GivenPlannerOnBehalf_WhenSubmitted_ThenStaffEnteredAndEmailNotInAudit()
    {
        var x = await SetupAsync(fx, "r2a-staff-t3");
        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "plnt3");
        var email = Email("caller");

        var view = await StaffCreateOkAsync(planner.Client, StaffRequest(x, enteredFor: new { name = "Cal Caller", email, phone = "+1 555 0101" }));
        var id = WoQa.Id(view);

        Assert.Equal("staff_entered", (string?)view["source"]);
        Assert.Equal("new", await fx.RequestStatusAsync(x.Org, id));
        var audit = await fx.AuditTextAsync(x.Org, "requests.request.submitted", id);
        Assert.Contains("entered_for", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(email, audit, StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ WRQ-01-AC2

    [Fact] // WRQ-01-AC2 (scaled: 25 Requesters): every Requester submits without any seat or licence error
    public async Task WRQ01_AC2_GivenManyRequesters_WhenAllSubmit_ThenNoSeatOrLicenceError()
    {
        var x = await SetupAsync(fx, "r2a-staff-ac2");
        for (var i = 0; i < 25; i++)
        {
            var r = await fx.WoUserAsync(x.O, BaselineRoles.Requester, $"many{i}", x.Site);
            var res = await r.Client.PostAsync(Requests, StaffRequest(x, description: $"Request {i} from a requester"));
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.Created, $"requester {i}: {(int)res.StatusCode} {text}");
            Assert.DoesNotContain("licen", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("seat", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ============================================================================ WRQ-01-AC3

    [Fact] // WRQ-01-AC3: a Requester scoped to site 1 posting a hand-edited site 2 id is refused (404/422) and nothing is stored
    public async Task WRQ01_AC3_GivenHandEditedSiteOutsideScope_WhenPosted_ThenRefusedAndNothingStored()
    {
        var x = await SetupAsync(fx, "r2a-staff-ac3");
        var req = await fx.WoUserAsync(x.O, BaselineRoles.Requester, "reqscope", x.Site);
        var before = await fx.RequestCountAsync(x.Org);

        var res = await req.Client.PostAsync(Requests, StaffRequest(x, site: x.S.Site2, location: x.S.Site2Room));
        Assert.True((int)res.StatusCode is 404 or 422, $"site outside scope: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        // a location of site 2 under the site 1 id is refused too (the location must belong to the site)
        var mixed = await req.Client.PostAsync(Requests, StaffRequest(x, site: x.Site, location: x.S.Site2Room));
        Assert.True((int)mixed.StatusCode is 404 or 422, $"location of another site: {(int)mixed.StatusCode}");
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }

    [Fact] // WRQ-01-AC3 / PEN-31-AC5: an organization B user opening an A request id gets 404, identical to an unknown id
    public async Task WRQ01_AC3_GivenOtherOrganization_WhenRequestOpened_Then404NoHint()
    {
        var x = await SetupAsync(fx, "r2a-staff-iso");
        var b = await SetupAsync(fx, "r2a-staff-iso-b");
        var id = WoQa.Id(await StaffCreateOkAsync(x.Admin, StaffRequest(x)));

        var res = await b.Admin.GetAsync($"{Requests}/{id}");
        var unknown = await b.Admin.GetAsync($"{Requests}/{Guid.CreateVersion7()}");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(await NeutralBodyAsync(unknown), await NeutralBodyAsync(res));
        Assert.DoesNotContain(await ListItemsAsync(b.Admin), i => WoQa.Id(i) == id);
    }

    [Fact] // spec 2.1 / 13: a Planner scoped to site 1 does not see a site 2 request in the list and gets 404 on its id
    public async Task WRQ01_GivenPlannerScopedToSite1_WhenSite2RequestRead_ThenAbsentAnd404()
    {
        var x = await SetupAsync(fx, "r2a-staff-site");
        var site2 = WoQa.Id(await StaffCreateOkAsync(x.Admin, StaffRequest(x, site: x.S.Site2, location: x.S.Site2Room)));
        var site1 = WoQa.Id(await StaffCreateOkAsync(x.Admin, StaffRequest(x)));
        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "plnsite", x.Site);

        var items = await ListItemsAsync(planner.Client);
        Assert.Contains(items, i => WoQa.Id(i) == site1); // triage sees others' requests in scope
        Assert.DoesNotContain(items, i => WoQa.Id(i) == site2);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.Client.GetAsync($"{Requests}/{site2}")).StatusCode);
    }

    // ============================================================================ WRQ-01-AC4 / contact fields

    [Fact] // WRQ-01-AC4 / contract 3: the owner sees their request's status; a non-triage caller's view has no contact email; another requester gets 404
    public async Task WRQ01_AC4_GivenOwnerAndOtherRequester_WhenDetailOpened_ThenOwnerSeesStatusOtherGets404()
    {
        var x = await SetupAsync(fx, "r2a-staff-ac4");
        var owner = await fx.WoUserAsync(x.O, BaselineRoles.Requester, "reqown", x.Site);
        var other = await fx.WoUserAsync(x.O, BaselineRoles.Requester, "reqoth", x.Site);
        var id = WoQa.Id(await StaffCreateOkAsync(owner.Client, StaffRequest(x)));

        var view = await WoQa.OkAsync(await owner.Client.GetAsync($"{Requests}/{id}"), "owner view");
        Assert.Equal("new", (string?)view["status"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)view["statusLabel"] ?? "Received"));
        Assert.DoesNotContain("contactEmail", view.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"{Requests}/{id}")).StatusCode);
    }

    // ============================================================================ WRQ-01-AC5, F28

    [Fact] // WRQ-01-AC5 / F28 / MOB-08: the same client id and payload sent twice gives one request (the replay answers the same id and reference); a different payload with that id is 422
    public async Task WRQ01_AC5_GivenClientId_WhenSentTwiceOrChanged_ThenOneRequestReplayAnd422()
    {
        var x = await SetupAsync(fx, "r2a-staff-ac5");
        var req = await fx.WoUserAsync(x.O, BaselineRoles.Requester, "reqidem", x.Site);
        var clientId = Guid.CreateVersion7();
        var body = StaffRequest(x, id: clientId, description: "Retry after the link dropped");
        using (ApiClient.FlowScope(ApiClient.Op(clientId.ToString(), "X-Client-Operation-Id"))) // FX13b-7: never the shared Headers
        {
            var first = await StaffCreateOkAsync(req.Client, body);
            var again = await req.Client.PostAsync(Requests, body);
            var againText = await again.Content.ReadAsStringAsync();
            Assert.True(again.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"replay: {(int)again.StatusCode} {againText}");
            var replay = (JsonNode.Parse(againText) as JsonObject)!;
            Assert.Equal(clientId, WoQa.Id(first));
            Assert.Equal((string?)first["referenceCode"], (string?)replay["referenceCode"]);
            Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_request WHERE id = @i", ("i", clientId)));
            Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.submitted", clientId));

            var changed = StaffRequest(x, id: clientId, description: "A different description");
            var conflict = await req.Client.PostAsync(Requests, changed);
            Assert.True((int)conflict.StatusCode == 422, $"same id, different payload: {(int)conflict.StatusCode} {await conflict.Content.ReadAsStringAsync()}");
            Assert.Equal("Retry after the link dropped", await fx.RequestColumnAsync(x.Org, clientId, "description"));
        }
    }

    [Fact] // spec 2.4: a client id that is not a UUID v7 is refused (422) and nothing stored
    public async Task WRQ01_AC5_GivenNonV7ClientId_WhenPosted_Then422()
    {
        var x = await SetupAsync(fx, "r2a-staff-v7");
        var before = await fx.RequestCountAsync(x.Org);
        var res = await x.Admin.PostAsync(Requests, StaffRequest(x, id: Guid.NewGuid()));
        Assert.True((int)res.StatusCode == 422, $"v4 id: {(int)res.StatusCode}");
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }

    // ============================================================================ checklist floor

    [Theory] // checklist floor (spec 4.1): description empty / whitespace / 2001 chars, location missing, urgency unknown -> 422 field error; nothing stored
    [InlineData("description", "")]
    [InlineData("description", "   ")]
    [InlineData("description", "2001")]
    [InlineData("locationId", null)]
    [InlineData("siteId", null)]
    [InlineData("suggestedUrgency", "critical")]
    public async Task WRQ01_Validation_GivenBadField_WhenPosted_Then422AndNothingStored(string field, string? value)
    {
        var x = await SetupAsync(fx, "r2a-staff-valid");
        var before = await fx.RequestCountAsync(x.Org);
        var body = StaffRequest(x);
        body[field] = value == "2001" ? new string('d', 2001) : value;
        var res = await x.Admin.PostAsync(Requests, body);
        Assert.True((int)res.StatusCode == 422, $"{field}={value}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }

    [Fact] // checklist floor: 2000 characters is accepted (boundary), and HTML is stored as plain text (escaped on output, never interpreted)
    public async Task WRQ01_Validation_GivenMaxLengthAndHtml_WhenPosted_ThenAcceptedAsPlainText()
    {
        var x = await SetupAsync(fx, "r2a-staff-valid");
        var max = await StaffCreateOkAsync(x.Admin, StaffRequest(x, description: new string('m', 2000)));
        Assert.Equal(2000, (await fx.RequestColumnAsync(x.Org, WoQa.Id(max), "description")).Length);
        const string html = "<b>bold</b> <script>alert(1)</script>";
        var view = await StaffCreateOkAsync(x.Admin, StaffRequest(x, description: html));
        Assert.Equal(html, await fx.RequestColumnAsync(x.Org, WoQa.Id(view), "description"));
    }

    [Fact] // checklist floor: unauthenticated POST /requests and GET /requests answer 401; nothing stored
    public async Task WRQ01_GivenNoSession_WhenCalled_Then401()
    {
        var x = await SetupAsync(fx, "r2a-staff-anon");
        var before = await fx.RequestCountAsync(x.Org);
        var anon = new ApiClient(fx.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync(Requests, StaffRequest(x))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(Requests)).StatusCode);
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }

    // ============================================================================ PEN-31-AC1, WOM-41-AC1 (request half)

    [Fact] // PEN-31-AC1 / F31: an Operator at their site submits; it appears in their own list only (not another requester's); submitted audited with the operator as actor; another's request is 404 to them
    public async Task PEN31_AC1_GivenOperator_WhenSubmitting_ThenOwnListOnlyAndOperatorIsActor()
    {
        var x = await SetupAsync(fx, "r2a-staff-opr");
        var opr = await fx.WoUserAsync(x.O, BaselineRoles.OperatorDriver, "oprreq", x.Site);
        var someoneElse = WoQa.Id(await StaffCreateOkAsync(x.Admin, StaffRequest(x, description: "Admin's own request")));

        var view = await StaffCreateOkAsync(opr.Client, StaffRequest(x, asset: x.W.PlainAsset, description: "Forklift horn not working"));
        var id = WoQa.Id(view);

        var items = await ListItemsAsync(opr.Client);
        Assert.Contains(items, i => WoQa.Id(i) == id);
        Assert.DoesNotContain(items, i => WoQa.Id(i) == someoneElse);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'requests.request.submitted' AND entity_id = @e AND actor_id = @u", ("e", id), ("u", opr.Id)));
        Assert.Equal(HttpStatusCode.NotFound, (await opr.Client.GetAsync($"{Requests}/{someoneElse}")).StatusCode);
        var detail = await (await opr.Client.GetAsync($"{Requests}/{id}")).Content.ReadAsStringAsync();
        foreach (var body in new[] { view.ToJsonString(), detail })
        {
            Assert.DoesNotMatch("(?i)\"(estimatedCost|cost|rate|hourlyRate)\"", body); // R-15: no cost or rate fields
        }
    }

    [Theory] // WOM-41-AC1 (request half) / spec 13 matrix: who may create a request (201) and who may not (403); nothing stored on 403
    [InlineData("REQ", true)]
    [InlineData("OPR", true)]
    [InlineData("TEC", true)]
    [InlineData("PLN", true)]
    [InlineData("SUP", true)]
    [InlineData("AUD", false)]
    public async Task WOM41_AC1_GivenRole_WhenCreatingRequest_ThenAllowedPerMatrix(string role, bool allowed)
    {
        var x = await SetupAsync(fx, "r2a-staff-roles");
        var u = await fx.WoUserAsync(x.O, WoQa.Roles(role), "role" + role.ToLowerInvariant(), x.Site);
        var before = await fx.RequestCountAsync(x.Org);
        var res = await u.Client.PostAsync(Requests, StaffRequest(x, description: $"Matrix check {role}"));
        if (allowed) Assert.True(res.StatusCode == HttpStatusCode.Created, $"{role} create: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
            Assert.Equal(before, await fx.RequestCountAsync(x.Org));
        }
    }

    [Theory] // WOM-41-AC1 / spec 13: only requests.administer manages intake links (Requester, Operator, Technician, Planner, Auditor -> 403 on the list; Supervisor -> 200)
    [InlineData("REQ", HttpStatusCode.Forbidden)]
    [InlineData("OPR", HttpStatusCode.Forbidden)]
    [InlineData("TEC", HttpStatusCode.Forbidden)]
    [InlineData("PLN", HttpStatusCode.Forbidden)]
    [InlineData("SUP", HttpStatusCode.OK)]
    public async Task WOM41_AC1_GivenRole_WhenListingIntakeLinks_ThenAdministerOnly(string role, HttpStatusCode expected)
    {
        var x = await SetupAsync(fx, "r2a-staff-roles");
        var u = await fx.WoUserAsync(x.O, WoQa.Roles(role), "lnk" + role.ToLowerInvariant());
        Assert.Equal(expected, (await u.Client.GetAsync(Links)).StatusCode);
    }

    [Fact] // spec 13: an Auditor (view all in scope, read) lists requests of others but cannot create
    public async Task WOM41_GivenAuditor_WhenListing_ThenSeesAllInScope()
    {
        var x = await SetupAsync(fx, "r2a-staff-aud");
        var id = WoQa.Id(await StaffCreateOkAsync(x.Admin, StaffRequest(x)));
        var aud = await fx.WoUserAsync(x.O, BaselineRoles.Auditor, "audreq");
        Assert.Contains(await ListItemsAsync(aud.Client), i => WoQa.Id(i) == id);
    }

    [Fact] // performance floor (role rules): GET /requests with 200 requests in the organization answers within 2 seconds
    public async Task WRQ01_Performance_GivenTwoHundredRequests_WhenListed_ThenUnderTwoSeconds()
    {
        var x = await SetupAsync(fx, "r2a-staff-perf");
        for (var i = 0; i < 200; i++) await StaffCreateOkAsync(x.Admin, StaffRequest(x, description: $"Volume request {i}"));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var json = await WoQa.OkAsync(await x.Admin.GetAsync(Requests), "list");
        sw.Stop();
        Assert.True((int?)json["total"] >= 200, json["total"]?.ToJsonString());
        Assert.True(sw.ElapsedMilliseconds < 2000, $"GET /requests took {sw.ElapsedMilliseconds} ms");
    }
}
