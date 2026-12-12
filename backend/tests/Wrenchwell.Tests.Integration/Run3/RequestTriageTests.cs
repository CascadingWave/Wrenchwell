using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3a triage actions (WRQ-06 AC2-AC4; spec 4.4 T5, T7, T8, T9, T10, T21; F39 comments subset; contract "API additions").
/// Routes: POST /requests/{id}/start-review | ask {question} | decline {reasonId, text?} | reopen {reason} | release | comments
/// {body, visibility}; every action carries rowVersion (412 row_version_conflict on a stale one). Conversion (AC1) is in
/// RequestConversionTests; the public reply half of T9 is in PublicStatusTests. Helper assumptions: Tq (TriageQa.cs).
/// </summary>
public sealed class RequestTriageTests(TestDatabase fx)
{
    // ============================================================================ T7 start review

    [Fact] // T7: start-review moves New -> In review, one requests.request.review_started, one history row; a second start-review is 409 request_not_open
    public async Task WRQ06_T7_GivenNewRequest_WhenReviewStarted_ThenInReviewAuditedOnce()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-t7");
        var id = await Tq.StaffRequestAsync(x);

        var view = await Tq.ActOkAsync(x.Admin, id, "start-review");

        Assert.Equal("in_review", (string?)view["status"]);
        Assert.Equal("in_review", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.review_started", id));
        Assert.Equal(1L, await Tq.HistoryRowsAsync(fx, x.Org, id, "in_review"));
        await WoQa.RefusedAsync(await Tq.ActAsync(x.Admin, id, "start-review"), HttpStatusCode.Conflict, "request_not_open", "second start-review");
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.review_started", id));
    }

    // ============================================================================ AC2 ask for information (T8) and the signed-in reply (T9)

    [Fact] // WRQ-06-AC2 third part / T8 / R-18: ask -> Needs information, a requester-visible comment with the question on the thread, info_requested (payload comment id), the signed-in requester notified (request_info_needed)
    public async Task WRQ06_AC2_GivenRequest_WhenAskedForInformation_ThenNeedsInformationVisibleCommentNoticeAndAudit()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-ask");
        var requester = await Tq.UserAsync(fx, x, BaselineRoles.Requester, "askreq", x.Site);
        var id = await Tq.StaffRequestAsync(x, requester.Client);
        var question = $"Which door is the dryer next to? {Guid.NewGuid():N}"[..44];

        var view = await Tq.ActOkAsync(x.Admin, id, "ask", new { question });

        Assert.Equal("needs_information", (string?)view["status"]);
        Assert.Equal("needs_information", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment WHERE subject_type = 'request' AND subject_id = @r AND visibility = 'requester' AND body = @b",
            ("r", id), ("b", question)));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.info_requested", id));
        var commentId = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.comment WHERE subject_id = @r AND body = @b", ("r", id), ("b", question)));
        Assert.Contains(commentId.ToString(), await fx.AuditTextAsync(x.Org, "requests.request.info_requested", id), StringComparison.Ordinal); // 4.5: payload carries the comment id
        Assert.True(await Tq.NoticesToAsync(fx, x.Org, "request_info_needed", requester.Id) >= 1, "the signed-in requester is notified (request_info_needed)");
        Assert.True(await fx.AuditAnyAsync(x.Org, "comments.comment.posted") >= 1, "comments.comment.posted written (F39)");

        // the owner sees the question in their requester view
        var own = await Tq.ViewAsync(requester.Client, id);
        Assert.Contains(Tq.CommentsOf(own), c => (string?)c["body"] == question);
    }

    [Fact] // T8 guard: ask without a question is 422 (field question) and nothing changes
    public async Task WRQ06_T8_GivenNoQuestion_WhenAsked_Then422AndUnchanged()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-askneg");
        var id = await Tq.StaffRequestAsync(x);
        foreach (var q in new string?[] { null, "", "   " })
        {
            var res = await Tq.ActAsync(x.Admin, id, "ask", new { question = q });
            Assert.True((int)res.StatusCode == 422, $"question '{q}': expected 422, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        }

        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(0L, await Tq.CommentRowsAsync(fx, x.Org, id));
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.request.info_requested", id));
    }

    [Fact] // T9 (signed-in owner via the thread): the owner's requester-visible comment while Needs information returns it to In review, info_provided (actor user), the reviewer who asked is notified (request_info_reply)
    public async Task WRQ06_T9_GivenNeedsInformation_WhenOwnerReplies_ThenInReviewAuditedAndAskerNotified()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-t9");
        var requester = await Tq.UserAsync(fx, x, BaselineRoles.Requester, "t9req", x.Site);
        var id = await Tq.StaffRequestAsync(x, requester.Client);
        await Tq.ActOkAsync(x.D.Client, id, "ask", new { question = "Is the floor wet?" });

        await Rb.CreatedAsync(await Tq.CommentAsync(requester.Client, id, "Yes, near the door.", "requester"), "owner reply");

        Assert.Equal("in_review", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.info_provided", id));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'requests.request.info_provided' AND entity_id = @e AND actor_kind = 'user' AND actor_id = @u",
            ("e", id), ("u", requester.Id)));
        Assert.True(await Tq.NoticesToAsync(fx, x.Org, "request_info_reply", x.D.Id) >= 1, "the reviewer who asked is notified (request_info_reply)");
    }

    [Fact] // F39 / R-11: a requester cannot post an internal comment (403 or 422, nothing stored); staff "add a note" defaults to internal and is absent from the owner's view
    public async Task WRQ06_F39_GivenStaffNoteAndRequester_WhenPosted_ThenInternalDefaultAndHiddenFromOwner()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-note");
        var requester = await Tq.UserAsync(fx, x, BaselineRoles.Requester, "notereq", x.Site);
        var id = await Tq.StaffRequestAsync(x, requester.Client);
        var secret = $"Internal: supplier quote 1200 {Guid.NewGuid():N}"[..40];

        var res = await x.Admin.PostAsync($"{Tq.Requests}/{id}/comments", new { body = secret }); // no visibility: internal (R-11)
        await Rb.CreatedAsync(res, "staff note");
        Assert.Equal(1L, await Tq.CommentRowsAsync(fx, x.Org, id, "internal"));

        var own = await WoQa.OkAsync(await Tq.GetAsync(requester.Client, id), "owner view");
        Assert.DoesNotContain(secret, own.ToJsonString(), StringComparison.Ordinal);

        var forced = await Tq.CommentAsync(requester.Client, id, "I want this internal", "internal");
        Assert.True(forced.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)422, $"requester internal comment: {(int)forced.StatusCode}");
        Assert.Equal(1L, await Tq.CommentRowsAsync(fx, x.Org, id, "internal"));

        foreach (var bad in new[] { "", "   ", new string('x', 4001) })
        {
            var r = await Tq.CommentAsync(x.Admin, id, bad);
            Assert.True((int)r.StatusCode == 422, $"comment body of length {bad.Length}: expected 422, got {(int)r.StatusCode}");
        }

        await Rb.CreatedAsync(await Tq.CommentAsync(x.Admin, id, new string('y', 4000)), "4000-character comment (boundary)");
    }

    // ============================================================================ AC2 decline (T10)

    [Fact] // WRQ-06-AC2 first and second parts / T10: decline without a reason is 422 decline_reason_required (unchanged); with a reason -> Declined, declined audited with reason id and text, history row
    public async Task WRQ06_AC2_GivenRequest_WhenDeclinedWithoutThenWithReason_ThenRefusedThenDeclined()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-dec");
        var id = await Tq.StaffRequestAsync(x);
        var reason = await Tq.DeclineReasonAsync(fx, x.Org);
        Assert.NotEqual(Guid.Empty, reason); // the "Request decline reason" list is seeded

        await WoQa.RefusedAsync(await Tq.ActAsync(x.Admin, id, "decline", new { reasonId = (Guid?)null, text = "No reason id" }), (HttpStatusCode)422, "decline_reason_required", "decline without reason");
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));

        var text = $"Already scheduled for next week {Guid.NewGuid():N}"[..40];
        var view = await Tq.ActOkAsync(x.Admin, id, "decline", new { reasonId = reason, text });

        Assert.Equal("declined", (string?)view["status"]);
        Assert.Equal("declined", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(reason.ToString(), await fx.RequestColumnAsync(x.Org, id, "declined_reason_id"));
        Assert.Equal(text, await fx.RequestColumnAsync(x.Org, id, "declined_reason_text"));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.declined", id));
        var audit = await fx.AuditTextAsync(x.Org, "requests.request.declined", id);
        Assert.Contains(reason.ToString(), audit, StringComparison.Ordinal);
        Assert.Contains(text, audit, StringComparison.Ordinal);
        Assert.Equal(1L, await Tq.HistoryRowsAsync(fx, x.Org, id, "declined"));
    }

    [Fact] // F (contract): the request decline reasons are their own list "Request decline reason" (not the work order "Decline reason"), seeded with at least five values
    public async Task WRQ06_GivenOrganization_WhenDeclineReasonsRead_ThenSeparateSeededList()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-list");
        var count = await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id WHERE l.name_normalized = 'request decline reason'
            """);
        Assert.True(count >= 5, $"Request decline reason seeded (duplicate, not a maintenance issue, out of scope, already fixed, other): {count}");
        var workOrderReason = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id WHERE l.name_normalized = @n LIMIT 1
            """, ("n", WoQa.ListDecline.ToLowerInvariant())));
        Assert.NotEqual(Guid.Empty, workOrderReason);
        var id = await Tq.StaffRequestAsync(x);
        var res = await Tq.ActAsync(x.Admin, id, "decline", new { reasonId = workOrderReason, text = "wrong list" });
        Assert.True((int)res.StatusCode == 422, $"a work order decline reason is refused for a request: {(int)res.StatusCode}");
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));
    }

    // ============================================================================ T21 reopen; T5 release

    [Fact] // T21: reopen needs requests.administer and a reason: Planner 403, no reason 422, Administrator -> In review, reopened audited
    public async Task WRQ06_T21_GivenDeclined_WhenReopened_ThenAdministerAndReasonRequired()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-reopen");
        var planner = await Tq.UserAsync(fx, x, BaselineRoles.Planner, "plnreo");
        var id = await Tq.StaffRequestAsync(x);
        await Tq.ActOkAsync(x.Admin, id, "decline", new { reasonId = await Tq.DeclineReasonAsync(fx, x.Org), text = "Out of scope" });

        Assert.Equal(HttpStatusCode.Forbidden, (await Tq.ActAsync(planner.Client, id, "reopen", new { reason = "Planner tries" }, rvFrom: x.Admin)).StatusCode);
        Assert.Equal((HttpStatusCode)422, (await Tq.ActAsync(x.Admin, id, "reopen", new { reason = "" })).StatusCode);
        Assert.Equal("declined", await Tq.StatusAsync(fx, x.Org, id));

        var view = await Tq.ActOkAsync(x.Admin, id, "reopen", new { reason = "Declined by mistake" });
        Assert.Equal("in_review", (string?)view["status"]);
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.reopened", id));
    }

    [Fact] // T5: a held request (unknown contact) is released to New by the fallback reviewer; released audited
    public async Task WRQ06_T5_GivenHeldRequest_WhenReleased_ThenNewAndAudited()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-held");
        await using var sink = new SmtpSink();
        var link = await RqQa.EnabledLinkAsync(x.R, sink, RqQa.NewLink(x.R, hold: true));
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        Assert.Equal("held", await Tq.StatusAsync(fx, x.Org, k.Id));

        var view = await Tq.ActOkAsync(x.F.Client, k.Id, "release");

        Assert.Equal("new", (string?)view["status"]);
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.released", k.Id));
    }

    // ============================================================================ AC3 permission and isolation

    [Fact] // WRQ-06-AC3: requests.view only (Requester owner) sees no triage actions and a forced action is 403; a planner of site 2 and an org B administrator get 404; nothing changes
    public async Task WRQ06_AC3_GivenViewOnlySiteBAndOrgB_WhenActing_Then403And404AndUnchanged()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-ac3");
        var b = await Tq.SetupAsync(fx, "r3a-tri-ac3b");
        var owner = await Tq.UserAsync(fx, x, BaselineRoles.Requester, "ac3own", x.Site);
        var site2 = await Tq.UserAsync(fx, x, BaselineRoles.Planner, "ac3pl2", x.S.Site2);
        var id = await Tq.StaffRequestAsync(x, owner.Client);
        var rv = await Tq.RvAsync(x.Admin, id);
        var reason = await Tq.DeclineReasonAsync(fx, x.Org);

        Assert.DoesNotContain(Tq.AllowedActions(await Tq.ViewAsync(owner.Client, id)), a => a is "start-review" or "ask" or "decline" or "convert" or "merge" or "spam");
        Assert.NotEmpty(Tq.AllowedActions(await Tq.ViewAsync(x.Admin, id))); // control: the administrator is offered the triage actions

        foreach (var (action, fields) in new (string, object?)[] { ("start-review", null), ("ask", new { question = "Q?" }), ("decline", new { reasonId = reason, text = "t" }) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Tq.ActAsync(owner.Client, id, action, fields, rowVersion: rv)).StatusCode);
            var s2 = await Tq.ActAsync(site2.Client, id, action, fields, rowVersion: rv);
            Assert.Equal(HttpStatusCode.NotFound, s2.StatusCode);
            var ob = await Tq.ActAsync(b.Admin, id, action, fields, rowVersion: rv);
            Assert.Equal(HttpStatusCode.NotFound, ob.StatusCode);
            Assert.Equal(await RqQa.NeutralBodyAsync(s2), await RqQa.NeutralBodyAsync(ob)); // 404 with no hint which case it was
        }

        Assert.Equal(HttpStatusCode.NotFound, (await Tq.GetAsync(site2.Client, id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"{Tq.Requests}/{id}/comments", new { body = "B note", visibility = "internal" })).StatusCode);
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(rv, await Tq.RvAsync(x.Admin, id));
        Assert.Equal(0L, await Tq.CommentRowsAsync(fx, x.Org, id));
    }

    [Theory] // WRQ-06 test notes (unauthorized per endpoint): an anonymous call to each staff action is 401 and changes nothing
    [InlineData("start-review")]
    [InlineData("ask")]
    [InlineData("decline")]
    [InlineData("convert")]
    [InlineData("merge")]
    [InlineData("spam")]
    [InlineData("ack-safety")]
    [InlineData("comments")]
    public async Task WRQ06_GivenNoSession_WhenStaffActionCalled_Then401(string action)
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-401");
        var id = await Tq.StaffRequestAsync(x);
        var anon = RqQa.PublicClient(fx);
        var res = await anon.PostAsync($"{Tq.Requests}/{id}/{action}", new { rowVersion = 1, question = "q", reason = "r", body = "b" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));
    }

    [Fact] // malformed payload: a non-JSON body to an action is 400 (or 422) and changes nothing
    public async Task WRQ06_GivenMalformedBody_WhenActionCalled_Then400()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-400");
        var id = await Tq.StaffRequestAsync(x);
        var res = await x.Admin.SendAsync(HttpMethod.Post, $"{Tq.Requests}/{id}/ask", new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"));
        Assert.True(res.StatusCode is HttpStatusCode.BadRequest or (HttpStatusCode)422, $"malformed body: {(int)res.StatusCode}");
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));
    }

    // ============================================================================ AC4 concurrent decisions

    [Fact] // WRQ-06-AC4: two planners at the same row version; one converts, the other then declines with the old row version -> 412 row_version_conflict carrying the current status; exactly one work order
    public async Task WRQ06_AC4_GivenTwoPlannersSameRowVersion_WhenOneConvertsAndOtherDeclines_Then412AndOneOrder()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-ac4");
        var p1 = await Tq.UserAsync(fx, x, BaselineRoles.Planner, "ac4p1");
        var p2 = await Tq.UserAsync(fx, x, BaselineRoles.Planner, "ac4p2");
        var id = await Tq.StaffRequestAsync(x);
        var rv = await Tq.RvAsync(p2.Client, id);

        var wo = await Tq.ConvertOkAsync(p1.Client, id, Tq.ConvertBody(x));
        var res = await Tq.ActAsync(p2.Client, id, "decline", new { reasonId = await Tq.DeclineReasonAsync(fx, x.Org), text = "late" }, rowVersion: rv);

        var problem = await WoQa.RefusedAsync(res, HttpStatusCode.PreconditionFailed, "row_version_conflict", "stale decline");
        Assert.Contains("converted", problem!.ToJsonString(), StringComparison.OrdinalIgnoreCase); // the message shows the current status
        Assert.Equal("converted", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE request_id = @r", ("r", id)));
        Assert.Equal(wo.ToString(), await fx.RequestColumnAsync(x.Org, id, "converted_work_order_id"));
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.request.declined", id));
    }

    // ============================================================================ performance (list volume)

    [Fact] // performance floor: the triage queue with 60 more requests answers within 2 s
    public async Task WRQ06_GivenSixtyRequests_WhenQueueListed_ThenWithinTwoSeconds()
    {
        var x = await Tq.SetupAsync(fx, "r3a-tri-perf");
        for (var i = 0; i < 60; i++) await Tq.StaffRequestAsync(x, description: $"Volume request {i} {Guid.NewGuid():N}"[..30]);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var queue = await Rb.QueueAsync(x.Admin, "pageSize=50");
        sw.Stop();
        Assert.True(Rb.QueueItems(queue).Length >= 50);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"queue took {sw.ElapsedMilliseconds} ms");
    }
}
