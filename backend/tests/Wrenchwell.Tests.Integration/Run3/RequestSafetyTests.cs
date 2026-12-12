using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3a safety path (WRQ-09 AC1-AC4; spec 4.4 T11-T13, T22-T24; contract F43; rulings R-13, R-17). Routes: POST
/// /requests/{id}/ack-safety | unflag-safety {reason} | propose-decline {reasonId, text?} | confirm-decline | reject-decline {reason}.
/// Escalation (T23) runs in the per-organization request job (Tq A8) with a shifted clock: unacknowledged after
/// requests.safety_ack_minutes (30) -> level 1 (fallback reviewers notified), after 2x -> level 2 (users with requests.administer
/// at the site), never more than one notice per level. Notification type of alerts and escalations: request_safety_alert.
/// "No eligible second reviewer" cannot be built live here (every test organization has two administrators with
/// requests.triage on every site); that branch is proved at unit level (RequestTransitionGuardTests) - see the QA report.
/// Assumption: a decline sent to a safety-flagged request never ends Declined (it is refused, or routed to Pending second review).
/// </summary>
public sealed class RequestSafetyTests(TestDatabase fx)
{
    private const string Alert = "request_safety_alert";

    // ============================================================================ AC1 bypass reaches reviewers at once

    [Fact] // WRQ-09-AC1 / R-13: an anonymous safety submission from an unconfirmed contact on a holding link skips the hold: New at once, designated reviewer notified in-app, visible in the queue, safety_flagged audited
    public async Task WRQ09_AC1_GivenUnconfirmedSafetySubmission_WhenSubmitted_ThenNewDesignatedNotifiedAndAudited()
    {
        var x = await Tq.SetupAsync(fx, "r3a-saf-ac1");
        await using var sink = new SmtpSink();
        var link = await RqQa.EnabledLinkAsync(x.R, sink, RqQa.NewLink(x.R, hold: true));

        var k = await Tq.PublicRequestAsync(fx, x, sink, link, safety: true, confirm: false);

        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, k.Id));
        Assert.True(await Tq.NoticesToAsync(fx, x.Org, Alert, x.D.Id) >= 1, "the designated reviewer is notified at once");
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.safety_flagged", k.Id));
        Assert.Contains(Rb.QueueIds(await Rb.QueueAsync(x.D.Client)), i => i == k.Id);
        var view = await Tq.ViewAsync(x.D.Client, k.Id);
        Assert.True((bool?)view["safetyFlag"] ?? false);
        Assert.False((bool?)view["contactVerified"] ?? true, "reviewers see the contact as not confirmed");
    }

    // ============================================================================ T22 acknowledge, T24 unflag

    [Fact] // T22: the designated reviewer acknowledges once (safety_ack_at/by set, safety_acknowledged audited); a second acknowledge is refused (409) and writes nothing
    public async Task WRQ09_T22_GivenSafetyRequest_WhenAcknowledged_ThenStampedOnceAndAudited()
    {
        var x = await Tq.SetupAsync(fx, "r3a-saf-ack");
        var id = await Tq.StaffRequestAsync(x, safety: true);

        var view = await Tq.ActOkAsync(x.D.Client, id, "ack-safety");

        Assert.Equal("new", (string?)view["status"]); // a flag transition: status unchanged
        Assert.Equal(x.D.Id.ToString(), await fx.RequestColumnAsync(x.Org, id, "safety_ack_by"));
        Assert.False(string.IsNullOrEmpty(await fx.RequestColumnAsync(x.Org, id, "safety_ack_at")));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.safety_acknowledged", id));
        Assert.Equal(HttpStatusCode.Conflict, (await Tq.ActAsync(x.F.Client, id, "ack-safety")).StatusCode);
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.safety_acknowledged", id));
    }

    [Fact] // T22 guard: acknowledging a request that is not safety-flagged is refused (409) and writes nothing
    public async Task WRQ09_T22_GivenNotFlagged_WhenAcknowledged_ThenRefused()
    {
        var x = await Tq.SetupAsync(fx, "r3a-saf-acknf");
        var id = await Tq.StaffRequestAsync(x);
        Assert.Equal(HttpStatusCode.Conflict, (await Tq.ActAsync(x.D.Client, id, "ack-safety")).StatusCode);
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.request.safety_acknowledged", id));
    }

    [Fact] // T24: unflag needs requests.triage and a reason: the Requester who set the flag gets 403, no reason 422; a reviewer with a reason clears it (safety_unflagged audited with the reason)
    public async Task WRQ09_T24_GivenFlag_WhenUnflagged_ThenReviewerWithReasonOnly()
    {
        var x = await Tq.SetupAsync(fx, "r3a-saf-unflag");
        var requester = await Tq.UserAsync(fx, x, BaselineRoles.Requester, "unflreq", x.Site);
        var id = await Tq.StaffRequestAsync(x, requester.Client, safety: true);

        Assert.Equal(HttpStatusCode.Forbidden, (await Tq.ActAsync(requester.Client, id, "unflag-safety", new { reason = "Not a hazard" })).StatusCode);
        Assert.Equal((HttpStatusCode)422, (await Tq.ActAsync(x.D.Client, id, "unflag-safety", new { reason = "  " })).StatusCode);
        Assert.Equal("true", await fx.RequestColumnAsync(x.Org, id, "safety_flag"));

        await Tq.ActOkAsync(x.D.Client, id, "unflag-safety", new { reason = "Cosmetic only, checked on site" });
        Assert.Equal("false", await fx.RequestColumnAsync(x.Org, id, "safety_flag"));
        Assert.Contains("Cosmetic only", await fx.AuditTextAsync(x.Org, "requests.request.safety_unflagged", id), StringComparison.Ordinal);
    }

    // ============================================================================ AC2 second reviewer (T11-T13, R-17)

    [Fact] // WRQ-09-AC2: one reviewer's decline of a safety-flagged request never ends Declined (refused or Pending second review)
    public async Task WRQ09_AC2_GivenSafetyFlag_WhenOneReviewerDeclines_ThenNotDeclined()
    {
        var x = await Tq.SetupAsync(fx, "r3a-saf-onedec");
        var id = await Tq.StaffRequestAsync(x, safety: true);
        var res = await Tq.ActAsync(x.D.Client, id, "decline", new { reasonId = await Tq.DeclineReasonAsync(fx, x.Org), text = "Not ours" });
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"decline on a safety request: {(int)res.StatusCode}");
        Assert.NotEqual("declined", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.request.declined", id));
    }

    [Fact] // WRQ-09-AC2 / T11 / T12: D proposes -> Pending second review (decline_proposed, proposer recorded); D cannot confirm own proposal; F (a different reviewer) confirms -> Declined with decline_confirmed
    public async Task WRQ09_AC2_GivenProposal_WhenProposerThenOtherConfirms_ThenOnlyOtherDeclines()
    {
        var x = await Tq.SetupAsync(fx, "r3a-saf-two");
        var id = await Tq.StaffRequestAsync(x, safety: true);
        var reason = await Tq.DeclineReasonAsync(fx, x.Org);

        var proposed = await Tq.ActOkAsync(x.D.Client, id, "propose-decline", new { reasonId = reason, text = "Handled by the landlord" });
        Assert.Equal("pending_second_review", (string?)proposed["status"]);
        Assert.Equal(x.D.Id.ToString(), await fx.RequestColumnAsync(x.Org, id, "decline_proposed_by"));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.decline_proposed", id));
        Assert.True(await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = 'request_safety_decline_review' AND n.recipient_user_id <> @d
            """, ("d", x.D.Id)) >= 1, "a different eligible reviewer is asked (request_safety_decline_review)");

        var self = await Tq.ActAsync(x.D.Client, id, "confirm-decline");
        Assert.True((int)self.StatusCode is 403 or 409, $"the proposer cannot confirm: {(int)self.StatusCode}");
        Assert.Equal("pending_second_review", await Tq.StatusAsync(fx, x.Org, id));

        var confirmed = await Tq.ActOkAsync(x.F.Client, id, "confirm-decline");
        Assert.Equal("declined", (string?)confirmed["status"]);
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.decline_confirmed", id));
        Assert.Equal(reason.ToString(), await fx.RequestColumnAsync(x.Org, id, "declined_reason_id"));
    }

    [Fact] // R-17: the requester is excluded as second reviewer (F submitted the request: F cannot confirm); another administrator can
    public async Task WRQ09_R17_GivenRequesterIsReviewer_WhenRequesterConfirms_ThenRefusedAndOtherConfirms()
    {
        var x = await Tq.SetupAsync(fx, "r3a-saf-r17");
        var id = await Tq.StaffRequestAsync(x, x.F.Client, safety: true);
        await Tq.ActOkAsync(x.D.Client, id, "propose-decline", new { reasonId = await Tq.DeclineReasonAsync(fx, x.Org), text = "Duplicate of a planned job" });

        var byRequester = await Tq.ActAsync(x.F.Client, id, "confirm-decline");
        Assert.True((int)byRequester.StatusCode is 403 or 409, $"the requester cannot confirm: {(int)byRequester.StatusCode}");
        Assert.Equal("pending_second_review", await Tq.StatusAsync(fx, x.Org, id));

        await Tq.ActOkAsync(x.Admin2, id, "confirm-decline");
        Assert.Equal("declined", await Tq.StatusAsync(fx, x.Org, id));
    }

    [Fact] // T13: the second reviewer rejects with a reason -> In review (decline_rejected); a reject without a reason is 422
    public async Task WRQ09_T13_GivenProposal_WhenRejected_ThenInReview()
    {
        var x = await Tq.SetupAsync(fx, "r3a-saf-rej");
        var id = await Tq.StaffRequestAsync(x, safety: true);
        await Tq.ActOkAsync(x.D.Client, id, "propose-decline", new { reasonId = await Tq.DeclineReasonAsync(fx, x.Org), text = "x" });

        Assert.Equal((HttpStatusCode)422, (await Tq.ActAsync(x.F.Client, id, "reject-decline", new { reason = "" })).StatusCode);
        var view = await Tq.ActOkAsync(x.F.Client, id, "reject-decline", new { reason = "The cable is exposed; we fix it" });
        Assert.Equal("in_review", (string?)view["status"]);
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.decline_rejected", id));
    }

    [Fact] // T11 guard: propose-decline on a request that is not safety-flagged is refused (409) and nothing changes
    public async Task WRQ09_T11_GivenNoFlag_WhenProposed_ThenRefused()
    {
        var x = await Tq.SetupAsync(fx, "r3a-saf-t11");
        var id = await Tq.StaffRequestAsync(x);
        Assert.Equal(HttpStatusCode.Conflict, (await Tq.ActAsync(x.D.Client, id, "propose-decline", new { reasonId = await Tq.DeclineReasonAsync(fx, x.Org), text = "x" })).StatusCode);
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));
    }

    // ============================================================================ AC3 escalation (T23)

    [Fact] // WRQ-09-AC3 / T23: not acknowledged: at +31 min level 1 (fallback notified, one safety_escalated), again at +31 nothing more; at +61 level 2 (administrator notified); again nothing more; acknowledging stops escalation
    public async Task WRQ09_AC3_GivenUnacknowledged_WhenJobRuns_ThenLevelsOnceEachAndAckStops()
    {
        var x = await Tq.SetupAsync(fx, "r3a-saf-esc");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link, safety: true, confirm: false);
        var admin = x.R.O.Org.AdminId;

        await Tq.RunRequestJobsAsync(x.Org, TimeSpan.Zero); // control: inside the window nothing escalates
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.request.safety_escalated", k.Id));
        Assert.Equal("0", await fx.RequestColumnAsync(x.Org, k.Id, "safety_escalated_level"));
        var fallbackBefore = await Tq.NoticesToAsync(fx, x.Org, Alert, x.F.Id);

        await Tq.RunRequestJobsAsync(x.Org, TimeSpan.FromMinutes(31));
        Assert.Equal("1", await fx.RequestColumnAsync(x.Org, k.Id, "safety_escalated_level"));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.safety_escalated", k.Id));
        Assert.True(await Tq.NoticesToAsync(fx, x.Org, Alert, x.F.Id) > fallbackBefore, "level 1 notifies the fallback reviewer");
        var adminBefore = await Tq.NoticesToAsync(fx, x.Org, Alert, admin);
        var totalAfterLevel1 = await Rb.NoticesAsync(fx, x.Org, Alert);

        await Tq.RunRequestJobsAsync(x.Org, TimeSpan.FromMinutes(32)); // same level: no second notice
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.safety_escalated", k.Id));
        Assert.Equal(totalAfterLevel1, await Rb.NoticesAsync(fx, x.Org, Alert));

        await Tq.RunRequestJobsAsync(x.Org, TimeSpan.FromMinutes(61));
        Assert.Equal("2", await fx.RequestColumnAsync(x.Org, k.Id, "safety_escalated_level"));
        Assert.Equal(2L, await fx.AuditCountAsync(x.Org, "requests.request.safety_escalated", k.Id));
        Assert.True(await Tq.NoticesToAsync(fx, x.Org, Alert, admin) > adminBefore, "level 2 notifies the administrators of the site");
        var totalAfterLevel2 = await Rb.NoticesAsync(fx, x.Org, Alert);

        await Tq.RunRequestJobsAsync(x.Org, TimeSpan.FromMinutes(120));
        Assert.Equal(2L, await fx.AuditCountAsync(x.Org, "requests.request.safety_escalated", k.Id));
        Assert.Equal(totalAfterLevel2, await Rb.NoticesAsync(fx, x.Org, Alert));

        await Tq.ActOkAsync(x.D.Client, k.Id, "ack-safety");
        await Tq.RunRequestJobsAsync(x.Org, TimeSpan.FromMinutes(600));
        Assert.Equal(2L, await fx.AuditCountAsync(x.Org, "requests.request.safety_escalated", k.Id));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.safety_acknowledged", k.Id));
    }

    [Fact] // WRQ-09-AC3 (ack in time): acknowledged inside the window -> the job never escalates it
    public async Task WRQ09_AC3_GivenAcknowledgedInTime_WhenJobRunsLater_ThenNoEscalation()
    {
        var x = await Tq.SetupAsync(fx, "r3a-saf-escok");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var id = (await Tq.PublicRequestAsync(fx, x, sink, link, safety: true, confirm: false)).Id;
        await Tq.ActOkAsync(x.D.Client, id, "ack-safety");

        await Tq.RunRequestJobsAsync(x.Org, TimeSpan.FromMinutes(90));

        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.request.safety_escalated", id));
        Assert.Equal("0", await fx.RequestColumnAsync(x.Org, id, "safety_escalated_level"));
    }

    // ============================================================================ AC4 tenant scope

    [Fact] // WRQ-09-AC4 (scope half): a reviewer of site 2 and an org B administrator get 404 on read and on acknowledge; nothing is acknowledged
    public async Task WRQ09_AC4_GivenOtherSiteAndOrg_WhenAcknowledging_Then404()
    {
        var x = await Tq.SetupAsync(fx, "r3a-saf-ac4");
        var b = await Tq.SetupAsync(fx, "r3a-saf-ac4b");
        var site2 = await Tq.UserAsync(fx, x, BaselineRoles.Supervisor, "ac4sup2", x.S.Site2);
        var id = await Tq.StaffRequestAsync(x, safety: true);
        var rv = await Tq.RvAsync(x.Admin, id);

        Assert.Equal(HttpStatusCode.NotFound, (await Tq.GetAsync(site2.Client, id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Tq.ActAsync(site2.Client, id, "ack-safety", rowVersion: rv)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Tq.ActAsync(b.Admin, id, "ack-safety", rowVersion: rv)).StatusCode);
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.request.safety_acknowledged", id));
        Assert.True(string.IsNullOrEmpty(await fx.RequestColumnAsync(x.Org, id, "safety_ack_at")));
    }
}
