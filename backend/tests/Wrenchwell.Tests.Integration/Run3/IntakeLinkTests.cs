using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.RqQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R2a intake link aggregate L1-L6 (spec 5.1-5.3; WRQ-12 AC1/AC3, MOB-03 AC1/AC3; contract section 3 "Admin").
/// Routes: GET/POST/PUT /admin/requests/intake-links[/{id}], POST /{id}/enable|disable|rotate|extend, PUT /{id}/reviewers,
/// GET /{id}/qr. Enable refusal: 422 intake_not_ready {missing:[designated_reviewer, fallback_reviewer, distinct_reviewers,
/// emergency_notice, mail_test]} (routing_queue is R2b and must not be listed in R2a).
/// Assumptions encoded: the "mail test" precondition is met by saved SMTP settings plus one passed test send (both readings of
/// contract section 3); a QR is served once: either the create answer holds it, or the first GET /qr after create or rotate
/// answers 200 image/svg+xml; any later GET /qr answers 409 token_not_retrievable. L6 (expire job) is not exercised here: the
/// job name is not fixed by the contract (Developer names it at Gate 3; a test is added then).
/// </summary>
public sealed class IntakeLinkTests(TestDatabase fx)
{
    private static string[] Missing(JsonObject? problem) =>
        problem?["missing"]?.AsArray().Select(n => (string)n!).ToArray() ?? [];

    // ============================================================================ L1 create

    [Fact] // L1 / 5.1: create -> disabled, the plain token is in the answer once (192-bit, URL-safe), only its SHA-256 is stored, created audited
    public async Task L1_GivenAdministrator_WhenLinkCreated_ThenDisabledTokenShownOnceAndOnlyHashStored()
    {
        var x = await SetupAsync(fx, "r2a-link-l1");
        var link = await CreateLinkAsync(x.Admin, NewLink(x));

        Assert.Equal("disabled", (string?)link.View["status"]);
        Assert.Matches("^[A-Za-z0-9_-]{32,}$", link.Token); // 192 bits base64url = 32 characters
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.intake_link WHERE id = @i AND token_hash = @h", ("i", link.Id), ("h", Sha256(link.Token))));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.intake_link l WHERE row_to_json(l)::text LIKE '%' || @t || '%'", ("t", link.Token)));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.intakelink.created", link.Id));
        Assert.DoesNotContain(link.Token, await fx.AuditTextAsync(x.Org, "requests.intakelink.created", link.Id), StringComparison.Ordinal);

        // GET of the link later never returns the plain token
        var later = await WoQa.OkAsync(await x.Admin.GetAsync($"{Links}/{link.Id}"), "GET link");
        Assert.DoesNotContain(link.Token, later.ToJsonString(), StringComparison.Ordinal);
        var list = await x.Admin.GetAsync(Links);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.DoesNotContain(link.Token, await list.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Theory] // checklist floor: create without a site, a label or a scope location is refused (422/400) and nothing stored
    [InlineData("siteId")]
    [InlineData("label")]
    [InlineData("scopeLocationId")]
    public async Task L1_GivenMissingRequiredField_WhenCreated_ThenRefusedAndNothingStored(string field)
    {
        var x = await SetupAsync(fx, "r2a-link-valid");
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.intake_link");
        var body = NewLink(x);
        body[field] = null;
        var res = await x.Admin.PostAsync(Links, body);
        Assert.True((int)res.StatusCode is 422 or 400, $"{field} missing: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.intake_link"));
    }

    // ============================================================================ L2 enable (5.2)

    [Fact] // WRQ-12-AC3 / 5.2 / R-3: enable with nothing set is refused 422 intake_not_ready listing designated, fallback, notice, mail test and (R2b) routing queue; still disabled; nothing audited
    public async Task WRQ12_AC3_GivenNoReviewersNoNoticeNoMail_WhenEnabled_ThenIntakeNotReadyWithMissingList()
    {
        var x = await SetupAsync(fx, "r2a-link-notready"); // this organization never configures mail
        var link = await CreateLinkAsync(x.Admin, NewLink(x, notice: null));

        var res = await ActAsync(x.Admin, link.Id, "enable");

        var problem = await WoQa.RefusedAsync(res, (HttpStatusCode)422, "intake_not_ready", "enable not ready");
        var missing = Missing(problem);
        foreach (var m in new[] { "designated_reviewer", "fallback_reviewer", "emergency_notice", "mail_test" }) Assert.Contains(m, missing);
        Assert.Contains("routing_queue", missing); // R2b (disclosed test edit): this organization never sets a site queue, so the precondition is listed
        Assert.Equal("disabled", await fx.LinkStatusAsync(x.Org, link.Id));
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.intakelink.enabled", link.Id));
        await NeutralAsync(await GetFormAsync(PublicClient(fx), link.Token), "form of a not-ready link");
    }

    [Fact] // 5.2 R-3: the same person as designated and fallback reviewer -> intake_not_ready with distinct_reviewers
    public async Task WRQ12_AC3_GivenSamePersonBothReviewers_WhenEnabled_ThenDistinctReviewersMissing()
    {
        var x = await SetupAsync(fx, "r2a-link-distinct");
        await using var sink = new SmtpSink();
        await MailToAsync(x.Admin, sink);
        await Rb.SiteQueueAsync(x.Admin, x.Site, await Rb.TeamAsync(x.Admin, "Default queue", x.Site)); // R2b (disclosed test edit): routing_queue met, so distinct_reviewers is the only gap
        var link = await CreateLinkAsync(x.Admin, NewLink(x));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await ReviewersAsync(x.Admin, link.Id, [x.Designated], [x.Designated]));

        var problem = await WoQa.RefusedAsync(await ActAsync(x.Admin, link.Id, "enable"), (HttpStatusCode)422, "intake_not_ready", "same reviewer");
        Assert.Equal(["distinct_reviewers"], Missing(problem));
        Assert.Equal("disabled", await fx.LinkStatusAsync(x.Org, link.Id));
    }

    [Fact] // 5.2: a reviewer outside the site scope does not count (a Supervisor limited to the second site)
    public async Task WRQ12_AC3_GivenReviewerOutsideSiteScope_WhenEnabled_ThenRefused()
    {
        var x = await SetupAsync(fx, "r2a-link-scope");
        await using var sink = new SmtpSink();
        await MailToAsync(x.Admin, sink);
        var outside = await fx.CreateUserAsync(x.Org, "Otto Outside", Email("otto"), BaselineRoles.Supervisor, [x.S.Site2]);
        var link = await CreateLinkAsync(x.Admin, NewLink(x));
        var put = await ReviewersAsync(x.Admin, link.Id, [x.Designated], [outside]);
        if (put.StatusCode == HttpStatusCode.OK)
        {
            var problem = await WoQa.RefusedAsync(await ActAsync(x.Admin, link.Id, "enable"), (HttpStatusCode)422, "intake_not_ready", "out-of-scope fallback");
            Assert.Contains("fallback_reviewer", Missing(problem));
        }
        else
        {
            Assert.Equal((HttpStatusCode)422, put.StatusCode); // refused at the picker is equally fine
        }

        Assert.Equal("disabled", await fx.LinkStatusAsync(x.Org, link.Id));
    }

    [Fact] // WRQ-12-AC3 / MOB-03-AC3: a Planner (no requests.administer) gets 403 on create, enable, rotate and QR; an org B administrator gets 404 for A's link; nothing changes
    public async Task WRQ12_AC3_GivenPlannerAndOtherOrg_WhenManagingLink_Then403And404()
    {
        var x = await SetupAsync(fx, "r2a-link-perm");
        var other = await SetupAsync(fx, "r2a-link-perm-b");
        await using var sink = new SmtpSink();
        var link = await CreateLinkAsync(x.Admin, NewLink(x));
        await MailToAsync(x.Admin, sink);
        await R2.AssertStatusAsync(HttpStatusCode.OK, await ReviewersAsync(x.Admin, link.Id, [x.Designated], [x.Fallback]));
        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "planlink");

        Assert.Equal(HttpStatusCode.Forbidden, (await planner.Client.PostAsync(Links, NewLink(x))).StatusCode);
        foreach (var action in new[] { "enable", "disable", "rotate", "extend" })
        {
            var res = await ActAsync(planner.Client, link.Id, action, new() { ["rowVersion"] = 1, ["expiresAt"] = DateTimeOffset.UtcNow.AddDays(30), ["reason"] = "x" });
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"planner {action}: {(int)res.StatusCode}");
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await planner.Client.GetAsync($"{Links}/{link.Id}/qr")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await planner.Client.PutAsync($"{Links}/{link.Id}/reviewers", new { designated = new[] { x.Designated }, fallback = new[] { x.Fallback } })).StatusCode);

        foreach (var (method, path) in new[] { ("GET", $"{Links}/{link.Id}"), ("GET", $"{Links}/{link.Id}/qr"), ("POST", $"{Links}/{link.Id}/enable"), ("POST", $"{Links}/{link.Id}/rotate") })
        {
            var res = method == "GET" ? await other.Admin.GetAsync(path) : await other.Admin.PostAsync(path, new { rowVersion = 1, reason = "x" });
            Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"org B {method} {path}: {(int)res.StatusCode}");
        }

        Assert.Equal("disabled", await fx.LinkStatusAsync(x.Org, link.Id));
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.intakelink.qr_printed", link.Id));
    }

    [Fact] // L2/L3: enable with everything set -> enabled (audited), the form opens; disable -> the neutral page at once (audited)
    public async Task L2_L3_GivenReadyLink_WhenEnabledThenDisabled_ThenFormOpensThenNeutral()
    {
        var x = await SetupAsync(fx, "r2a-link-l2");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.intakelink.enabled", link.Id));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.intakelink.reviewers_updated", link.Id));
        await FormAsync(PublicClient(fx), link.Token);

        var res = await ActAsync(x.Admin, link.Id, "disable");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("disabled", await fx.LinkStatusAsync(x.Org, link.Id));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.intakelink.disabled", link.Id));
        await NeutralAsync(await GetFormAsync(PublicClient(fx), link.Token), "form after disable");
    }

    // ============================================================================ L4 rotate

    [Fact] // WRQ-12-AC1 / L4 / R-4: rotate without grace -> the old token is neutral at once (GET and POST, nothing stored), the old row retired, the new link enabled with a new token; rotated audited
    public async Task WRQ12_AC1_GivenRotation_WhenOldTokenUsed_ThenNeutralAtOnceAndNewLinkWorks()
    {
        var x = await SetupAsync(fx, "r2a-link-rotate");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var c = PublicClient(fx);
        var oldForm = await FormAsync(c, link.Token);
        var before = await fx.RequestCountAsync(x.Org);

        var res = await ActAsync(x.Admin, link.Id, "rotate", new() { ["reason"] = "Poster photographed and shared" });
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"rotate: {(int)res.StatusCode} {text}");
        var answer = (JsonNode.Parse(text) as JsonObject)!;
        var newToken = TokenOf(answer);
        Assert.NotEqual(link.Token, newToken);

        Assert.Equal("retired", await fx.LinkStatusAsync(x.Org, link.Id));
        var newId = await fx.AsAppAsync(x.Org, cn => Sql.ScalarAsync<Guid>(cn, "SELECT id FROM app.intake_link WHERE rotated_from_id = @o", ("o", link.Id)));
        Assert.NotEqual(Guid.Empty, newId);
        Assert.Equal("enabled", await fx.LinkStatusAsync(x.Org, newId)); // same state as the old one
        Assert.True(await fx.AuditCountAsync(x.Org, "requests.intakelink.rotated", link.Id) + await fx.AuditCountAsync(x.Org, "requests.intakelink.rotated", newId) >= 1, "rotated audited");

        var neutral = await NeutralAsync(await GetFormAsync(PublicClient(fx), link.Token), "old token GET");
        NoTenantData(neutral, x, "old token", "Main Plant");
        await NeutralAsync(await SubmitAsync(c, link.Token, oldForm, Submission(oldForm, x.S.Room1)), "old token POST");
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
        await FormAsync(PublicClient(fx), newToken);
    }

    [Fact] // L4 / R-4: rotation with grace days and a reason keeps the old token working until grace_until (recorded, audited)
    public async Task L4_GivenGraceDays_WhenRotated_ThenOldTokenWorksUntilGraceUntil()
    {
        var x = await SetupAsync(fx, "r2a-link-grace");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);

        var res = await ActAsync(x.Admin, link.Id, "rotate", new() { ["graceDays"] = 7, ["reason"] = "Posters being replaced this week" });
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"rotate with grace: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");

        var grace = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT grace_until FROM app.intake_link WHERE id = @i", ("i", link.Id)));
        Assert.InRange(new DateTimeOffset(grace, TimeSpan.Zero), DateTimeOffset.UtcNow.AddDays(6.9), DateTimeOffset.UtcNow.AddDays(7.1));
        await FormAsync(PublicClient(fx), link.Token); // still served inside the grace period
        var newId = await fx.AsAppAsync(x.Org, cn => Sql.ScalarAsync<Guid>(cn, "SELECT id FROM app.intake_link WHERE rotated_from_id = @o", ("o", link.Id)));
        var audit = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') FROM audit.audit_event WHERE action = 'requests.intakelink.rotated' AND entity_id = ANY(@ids) ORDER BY seq DESC LIMIT 1",
            ("ids", new[] { link.Id, newId })));
        Assert.Contains("Posters being replaced", audit ?? string.Empty, StringComparison.Ordinal); // the grace and its reason are audited
    }

    [Theory] // L4 boundary: grace over 30 days, negative, or grace without a reason is refused (422); the link is not rotated
    [InlineData(31, "Too long")]
    [InlineData(-1, "Negative")]
    [InlineData(5, null)]
    public async Task L4_GivenBadGrace_WhenRotated_Then422AndNotRotated(int days, string? reason)
    {
        var x = await SetupAsync(fx, "r2a-link-grace-bad");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var res = await ActAsync(x.Admin, link.Id, "rotate", new() { ["graceDays"] = days, ["reason"] = reason });
        Assert.True((int)res.StatusCode == 422, $"grace {days} reason {reason}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("enabled", await fx.LinkStatusAsync(x.Org, link.Id));
    }

    // ============================================================================ L5 extend

    [Fact] // L5: extend to a past date is refused (422); to a future date stores expires_at and audits expiry_extended
    public async Task L5_GivenExtend_WhenPastThenFuture_ThenRefusedThenStoredAndAudited()
    {
        var x = await SetupAsync(fx, "r2a-link-extend");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);

        var past = await ActAsync(x.Admin, link.Id, "extend", new() { ["expiresAt"] = DateTimeOffset.UtcNow.AddDays(-1) });
        Assert.True((int)past.StatusCode == 422, $"past expiry: {(int)past.StatusCode}");
        var until = DateTimeOffset.UtcNow.AddDays(60);
        var ok = await ActAsync(x.Admin, link.Id, "extend", new() { ["expiresAt"] = until });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var stored = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT expires_at FROM app.intake_link WHERE id = @i", ("i", link.Id)));
        Assert.InRange(new DateTimeOffset(stored, TimeSpan.Zero), until.AddMinutes(-1), until.AddMinutes(1));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.intakelink.expiry_extended", link.Id));
    }

    // ============================================================================ auto-disable

    [Fact] // 5.2 / scr-wrq-intake-admin acceptance: when the fallback reviewer is deactivated the link is disabled by the system, audited, and the form shows the neutral page
    public async Task L3_GivenFallbackReviewerDeactivated_WhenUserDeactivated_ThenLinkAutoDisabledAndAudited()
    {
        var x = await SetupAsync(fx, "r2a-link-auto");
        await using var sink = new SmtpSink();
        var fallback = await fx.CreateUserAsync(x.Org, "Flo Fallback", Email("flo"), BaselineRoles.Supervisor);
        await MailToAsync(x.Admin, sink);
        await Rb.SiteQueueAsync(x.Admin, x.Site, await Rb.TeamAsync(x.Admin, "Default queue", x.Site)); // R2b (disclosed test edit): enable precondition routing_queue
        var link = await CreateLinkAsync(x.Admin, NewLink(x));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await ReviewersAsync(x.Admin, link.Id, [x.Designated], [fallback]));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await ActAsync(x.Admin, link.Id, "enable"));

        var user = await WoQa.OkAsync(await x.Admin.GetAsync($"/api/v1/users/{fallback}"), "GET user");
        var res = await x.Admin.PostAsync($"/api/v1/users/{fallback}/deactivate", new { reason = "Left the company", rowVersion = (int)user["rowVersion"]! });
        Assert.True(res.IsSuccessStatusCode, $"deactivate: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");

        Assert.Equal("disabled", await fx.LinkStatusAsync(x.Org, link.Id));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.intakelink.disabled", link.Id));
        await NeutralAsync(await GetFormAsync(PublicClient(fx), link.Token), "form after auto-disable");
    }

    // ============================================================================ QR (MOB-03)

    [Fact] // MOB-03-AC1/AC3 / contract 3: the QR is served once after create (SVG, audited qr_printed); afterwards GET /qr answers 409 token_not_retrievable; after a rotation a new QR is served once
    public async Task MOB03_AC3_GivenNewLink_WhenQrRequestedTwice_ThenOnceThen409AndRotationGivesANewOne()
    {
        var x = await SetupAsync(fx, "r2a-link-qr");
        var res = await x.Admin.PostAsync(Links, NewLink(x));
        var created = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;
        var id = IdOf(created);
        var inAnswer = created.Select(p => p.Value?.ToJsonString() ?? string.Empty).FirstOrDefault(v => v.Contains("<svg", StringComparison.Ordinal));

        var first = await x.Admin.GetAsync($"{Links}/{id}/qr");
        if (inAnswer is null)
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal("image/svg+xml", first.Content.Headers.ContentType?.MediaType);
            Assert.Contains("<svg", await first.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.True(await fx.AuditCountAsync(x.Org, "requests.intakelink.qr_printed", id) >= 1, "the print is audited");
            var second = await x.Admin.GetAsync($"{Links}/{id}/qr");
            await WoQa.RefusedAsync(second, HttpStatusCode.Conflict, "token_not_retrievable", "second QR");
        }
        else
        {
            await WoQa.RefusedAsync(first, HttpStatusCode.Conflict, "token_not_retrievable", "QR after the create answer");
        }

        // rotation shows a new code once
        var rot = await ActAsync(x.Admin, id, "rotate", new() { ["reason"] = "New poster" });
        Assert.True(rot.IsSuccessStatusCode, $"rotate: {(int)rot.StatusCode}");
        var newId = await fx.AsAppAsync(x.Org, cn => Sql.ScalarAsync<Guid>(cn, "SELECT id FROM app.intake_link WHERE rotated_from_id = @o", ("o", id)));
        var rotText = await rot.Content.ReadAsStringAsync();
        if (!rotText.Contains("<svg", StringComparison.Ordinal))
        {
            var qr = await x.Admin.GetAsync($"{Links}/{newId}/qr");
            Assert.Equal(HttpStatusCode.OK, qr.StatusCode);
        }

        await WoQa.RefusedAsync(await x.Admin.GetAsync($"{Links}/{newId}/qr"), HttpStatusCode.Conflict, "token_not_retrievable", "second QR of the new link");
    }

    [Fact] // MOB-03-AC1: the link's URL is {PublicBaseUrl}/r/{token} - the token carries no tenant or site data (it is not the org id, code or site id)
    public async Task MOB03_AC1_GivenCreatedLink_WhenUrlRead_ThenRPathWithOpaqueToken()
    {
        var x = await SetupAsync(fx, "r2a-link-url");
        var res = await x.Admin.PostAsync(Links, NewLink(x));
        var text = await res.Content.ReadAsStringAsync();
        var token = TokenOf((JsonNode.Parse(text) as JsonObject)!);
        Assert.Contains("/r/" + token, text, StringComparison.Ordinal);
        foreach (var s in new[] { x.Org.ToString("N"), x.Org.ToString(), x.O.Org.Code, x.Site.ToString("N") }) Assert.DoesNotContain(s, token, StringComparison.OrdinalIgnoreCase);
    }
}
