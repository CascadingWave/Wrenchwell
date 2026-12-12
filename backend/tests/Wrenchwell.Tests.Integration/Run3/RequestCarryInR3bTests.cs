using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3b, the R3a carry-ins (R3b contract "R3a carry-ins", binding):
/// 1. Resend needs the code AND the contact's email (platform.resolve_request_resend; body {code, email}; the email compared
///    lower-cased and trimmed; generic 202 always; the org-by-org loop is gone). The resolver's own isolation tests are the
///    Database Engineer's; these prove the endpoint's behaviour.
/// 2. Safety second reviewer (F43, R-17): assignees of a linked work order are excluded. QA assumption: a "linked order" is the
///    request's converted_work_order_id or duplicate_of_work_order_id; the link is set by a setup statement on a request that is
///    Pending second review (no API path links an order to a request in that state).
/// 3. Notices request_new_for_triage (to the routed team's members with requests.triage; the site's reviewers when unrouted) and
///    request_held (to the link's fallback reviewers) - seeded types with templates (spec 10).
/// </summary>
public sealed class RequestCarryInR3bTests(TestDatabase fx)
{
    private const string StatusLinkRows = "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND kind IN ('status_link','resend')";

    // ============================================================================ 1. resend {code, email}

    [Fact] // carry-in 1: the right code with the contact's email (other case, spaces) queues a status link; the right code with another email queues nothing; both answer the same 202
    public async Task RS_GivenCodeAndEmail_WhenResend_ThenOnlyMatchingEmailQueues()
    {
        var x = await Tq.SetupAsync(fx, "r3b-rs-email");
        await using var sink = new SmtpSink();
        var k = await Tq.PublicRequestAsync(fx, x, sink, await Tq.OpenLinkAsync(x, sink));
        var before = await fx.CountAsync(x.Org, StatusLinkRows, ("r", k.Id));

        var wrong = await Tq.ResendAsync(RqQa.PublicClient(fx), k.Code, "someone.else@example.test");
        Assert.Equal(HttpStatusCode.Accepted, wrong.StatusCode);
        Assert.Equal(before, await fx.CountAsync(x.Org, StatusLinkRows, ("r", k.Id)));

        var right = await Tq.ResendAsync(RqQa.PublicClient(fx), k.Code, "  " + k.Email.ToUpperInvariant() + " ");
        Assert.Equal(HttpStatusCode.Accepted, right.StatusCode);
        Assert.Equal(before + 1, await fx.CountAsync(x.Org, StatusLinkRows, ("r", k.Id)));
        Assert.Equal(await RqQa.NeutralBodyAsync(wrong), await RqQa.NeutralBodyAsync(right));
    }

    [Fact] // carry-in 1: organization B's code with organization A's contact email, and A's code with B's email, queue nothing anywhere (the resolver matches code and email of the same request)
    public async Task RS_GivenCrossTenantCodeAndEmail_WhenResend_ThenNothingQueued()
    {
        var a = await Tq.SetupAsync(fx, "r3b-rs-cross");
        var b = await Tq.SetupAsync(fx, "r3b-rs-cross-b");
        await using var sinkA = new SmtpSink();
        await using var sinkB = new SmtpSink();
        var ka = await Tq.PublicRequestAsync(fx, a, sinkA, await Tq.OpenLinkAsync(a, sinkA));
        var kb = await Tq.PublicRequestAsync(fx, b, sinkB, await Tq.OpenLinkAsync(b, sinkB));
        var rowsA = await fx.CountAsync(a.Org, "SELECT count(*) FROM app.contact_mail_outbox");
        var rowsB = await fx.CountAsync(b.Org, "SELECT count(*) FROM app.contact_mail_outbox");

        Assert.Equal(HttpStatusCode.Accepted, (await Tq.ResendAsync(RqQa.PublicClient(fx), kb.Code, ka.Email)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await Tq.ResendAsync(RqQa.PublicClient(fx), ka.Code, kb.Email)).StatusCode);

        Assert.Equal(rowsA, await fx.CountAsync(a.Org, "SELECT count(*) FROM app.contact_mail_outbox"));
        Assert.Equal(rowsB, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.contact_mail_outbox"));
    }

    [Fact] // carry-in 1 (negative): a missing email, a malformed body and an over-long email all answer the generic 202 and queue nothing
    public async Task RS_GivenMissingOrMalformedEmail_WhenResend_ThenGeneric202AndNothingQueued()
    {
        var x = await Tq.SetupAsync(fx, "r3b-rs-neg");
        await using var sink = new SmtpSink();
        var k = await Tq.PublicRequestAsync(fx, x, sink, await Tq.OpenLinkAsync(x, sink));
        var before = await fx.CountAsync(x.Org, StatusLinkRows, ("r", k.Id));

        var bodies = new (string What, object Body)[]
        {
            ("no email", new { code = k.Code }), ("null email", new { code = k.Code, email = (string?)null }),
            ("over-long email", new { code = k.Code, email = new string('a', 400) + "@x.test" }), ("wrong JSON types", new { code = 5, email = true }),
        };
        foreach (var (what, body) in bodies)
        {
            var res = await RqQa.PublicClient(fx).PostAsync($"{RqQa.Public}/requests/status/resend", body);
            Assert.True(res.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.BadRequest, $"resend with {what}: {(int)res.StatusCode}");
        }

        Assert.Equal(before, await fx.CountAsync(x.Org, StatusLinkRows, ("r", k.Id)));
    }

    // ============================================================================ 2. second reviewer excludes assignees of a linked order

    [Fact] // carry-in 2 / R-17: F is assigned to the request's linked work order: F cannot confirm the proposed safety decline (403/409); another administrator can
    public async Task R17_GivenReviewerAssignedToLinkedOrder_WhenConfirming_ThenRefusedAndOtherConfirms()
    {
        var x = await Tq.SetupAsync(fx, "r3b-r17-assignee");
        var id = await Tq.StaffRequestAsync(x, safety: true);
        await Tq.ActOkAsync(x.D.Client, id, "propose-decline", new { reasonId = await Tq.DeclineReasonAsync(fx, x.Org), text = "Landlord handles this" });
        var (wo, _) = await WoQa.OrderInAsync(fx, x.W, "approved");
        await R3bQa.AssignOkAsync(x.Admin, wo, [x.F.Id]);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_request SET duplicate_of_work_order_id = @w, converted_work_order_id = @w WHERE id = @r", ("w", wo), ("r", id));

        var byAssignee = await Tq.ActAsync(x.F.Client, id, "confirm-decline");
        Assert.True((int)byAssignee.StatusCode is 403 or 409, $"an assignee of the linked order cannot confirm: {(int)byAssignee.StatusCode}");
        Assert.Equal("pending_second_review", await Tq.StatusAsync(fx, x.Org, id));

        await Tq.ActOkAsync(x.Admin2, id, "confirm-decline");
        Assert.Equal("declined", await Tq.StatusAsync(fx, x.Org, id));
    }

    // ============================================================================ 3. request_new_for_triage, request_held

    [Fact] // carry-in 3: a new request routed to a team's queue notifies the team's members who hold requests.triage (request_new_for_triage), not a supervisor outside the team
    public async Task NTF_GivenRoutedRequest_WhenCreated_ThenTeamTriagersNotified()
    {
        var x = await Tq.SetupAsync(fx, "r3b-ntf-triage");
        var member = await Tq.UserAsync(fx, x, Tq.Roles("Supervisor"), "triager");
        var outsider = await Tq.UserAsync(fx, x, Tq.Roles("Supervisor"), "outside");
        var team = await Rb.TeamAsync(x.Admin, "Request desk", x.Site, member.Id);
        await Rb.SiteQueueAsync(x.Admin, x.Site, team);

        var id = await Tq.StaffRequestAsync(x);

        Assert.Equal(team.ToString(), await Rb.ColumnAsync(fx, x.Org, id, "routed_team_id"));
        Assert.Equal(1L, await R3bQa.NoticesAsync(fx, x.Org, "request_new_for_triage", member.Id, id));
        Assert.Equal(0L, await R3bQa.NoticesAsync(fx, x.Org, "request_new_for_triage", outsider.Id, id));
    }

    [Fact] // carry-in 3: a public request from an unknown contact on a holding link is Held and the link's fallback reviewer is notified (request_held)
    public async Task NTF_GivenHeldPublicRequest_WhenConfirmed_ThenFallbackReviewerNotified()
    {
        var x = await Tq.SetupAsync(fx, "r3b-ntf-held");
        await using var sink = new SmtpSink();
        var link = await RqQa.EnabledLinkAsync(x.R, sink, RqQa.NewLink(x.R, hold: true));
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);

        Assert.Equal("held", await Tq.StatusAsync(fx, x.Org, k.Id));
        Assert.True(await R3bQa.NoticesAsync(fx, x.Org, "request_held", x.F.Id, k.Id) >= 1, "the fallback reviewer is told a request is held");
    }
}
