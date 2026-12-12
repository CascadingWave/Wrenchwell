using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R5bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5b, request-side comment notices (E4-COMMENTS AC1, AC2, AC4; Comments spec 9, 10; contract F79; R-8). comment_requester_visible
/// to the requester (first 500 characters of the visible text only), comment_requester_reply to the reviewers when the requester
/// replies (link only), comment_safety to the designated reviewers on a safety-flagged request (link only); internal text never in
/// any email or in-app preview; the author never notified; one notice per record per user per window. AC3 (conversion carries the
/// thread) is R3a's RequestConversionTests; AC5 isolation is CommentVisibilityTests WOM60_AC3 and the E2E. Helper assumptions: R5bQa.
/// </summary>
public sealed class RequestCommentNoticeTests(TestDatabase fx)
{
    /// <summary>The largest number of notices of one type about the subject received by any one person.</summary>
    private Task<long> MaxPerRecipientAsync(Guid org, string type, Guid subject) =>
        fx.CountAsync(org, """
            SELECT coalesce(max(n), 0) FROM (
              SELECT count(*) AS n FROM app.notification x JOIN platform.notification_type t ON t.id = x.notification_type_id
              WHERE t.code = @t AND (x.subject_record_id = @s OR x.subject_record_id IN (SELECT id FROM app.comment WHERE subject_id = @s))
              GROUP BY x.recipient_user_id) q
            """, ("t", type), ("s", subject));

    [Fact] // E4-COMMENTS-AC1: staff ask for information (requester-visible info_request), the contact answers on the status page: a requester_reply authored by the contact, back to In review, comments.comment.posted for both, and the reviewers get comment_requester_reply without the reply text
    public async Task E4_AC1_GivenAskAndPublicReply_WhenReplied_ThenReplyCommentAuditedAndReviewersNotifiedLinkOnly()
    {
        var t = await Tq.SetupAsync(fx, "r5b-ntc-ac1");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(t, sink);
        var k = await Tq.PublicRequestAsync(fx, t, sink, link);
        await Tq.ActOkAsync(t.D.Client, k.Id, "start-review");
        await Tq.ActOkAsync(t.D.Client, k.Id, "ask", new { question = "Which floor is the leak on?" });
        var reply = $"Second floor by the lift {Guid.NewGuid():N}"[..36];

        var res = await Tq.ReplyAsync(RqQa.PublicClient(fx), k.Code, k.Token, reply);
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.Accepted, $"reply: {(int)res.StatusCode} {await BodyAsync(res)}");

        Assert.Equal("in_review", await Tq.StatusAsync(fx, t.Org, k.Id));
        Assert.Equal(1L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.comment WHERE subject_id = @r AND kind = 'requester_reply' AND author_kind = 'contact' AND body = @b",
            ("r", k.Id), ("b", reply)));
        Assert.Equal(1L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.comment WHERE subject_id = @r AND kind = 'info_request' AND visibility = 'requester'", ("r", k.Id)));
        Assert.True(await AuditOnSubjectAsync(fx, t.Org, Posted, k.Id) >= 2, "comments.comment.posted for the question and the reply");
        Assert.True(await NoticesOfTypeAsync(fx, t.Org, NoticeRequesterReply, k.Id) >= 1, "the reviewers are told of the reply (comment_requester_reply)");
        Assert.Equal(0L, await NoticesContainingAsync(fx, t.Org, reply)); // link only
    }

    [Fact] // E4-COMMENTS-AC2 / spec 9: the signed-in requester gets comment_requester_visible for a visible comment carrying at most its first 500 characters; nothing for the internal one; the internal text is in no email and no notice; the author is not notified
    public async Task E4_AC2_GivenInternalAndLongVisibleComment_WhenNotified_ThenOnlyVisibleTextUpTo500()
    {
        var t = await Tq.SetupAsync(fx, "r5b-ntc-ac2");
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(t.Admin, sink);
        var req = await R3bQa.UserAsync(fx, t.W, "REQ", "ntcreq", t.Site);
        var request = await Tq.StaffRequestAsync(t, req.Client, description: "Window in room 12 will not close");
        var secret = $"Internal: room 12 tenant is difficult {Guid.NewGuid():N}"[..48];
        var head = $"Visible start {Guid.NewGuid():N} ";
        var tail = $"TAILPAST500{Guid.NewGuid():N}";
        var visible = head + new string('w', 500 - head.Length) + " " + tail;
        Assert.True(visible.IndexOf(tail, StringComparison.Ordinal) >= 500, "the tail starts after character 500");

        await PostRqOkAsync(t.D.Client, request, secret, InternalVis);
        await PostRqOkAsync(t.D.Client, request, visible, Visible);
        await DeliverAsync(fx, t.Org);

        Assert.Equal(1L, await NoticesAsync(fx, t.Org, NoticeRequesterVisible, req.Id, request));
        Assert.Equal(1L, await fx.CountAsync(t.Org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.recipient_user_id = @u AND n.body LIKE '%' || @h || '%'
            """, ("t", NoticeRequesterVisible), ("u", req.Id), ("h", head.Trim())));
        Assert.Equal(0L, await NoticesContainingAsync(fx, t.Org, tail));
        Assert.Equal(0L, await NoticesContainingAsync(fx, t.Org, secret));
        Assert.DoesNotContain(sink.Messages, m => m.Unfold().Contains(secret, StringComparison.Ordinal));
        Assert.DoesNotContain(sink.Messages, m => m.Unfold().Replace("=\r\n", string.Empty, StringComparison.Ordinal).Contains(tail, StringComparison.Ordinal));
        Assert.Contains(sink.Messages, m => m.To.Any(a => string.Equals(a, req.Email, StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(0L, await AnyCommentNoticesAsync(fx, t.Org, t.D.Id, request)); // the author
    }

    [Fact] // E4-COMMENTS-AC2 (anonymous contact): the contact's email never carries the internal comment; a visible comment queues a contact email (or a digest row) for the request
    public async Task E4_AC2_GivenPublicRequest_WhenInternalAndVisiblePosted_ThenContactMailNeverCarriesInternal()
    {
        var t = await Tq.SetupAsync(fx, "r5b-ntc-contact");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(t, sink);
        var k = await Tq.PublicRequestAsync(fx, t, sink, link);
        var secret = $"Internal: contact is a known complainer {Guid.NewGuid():N}"[..48];
        var rowsBefore = await Tq.ContactMailRowsAsync(fx, t.Org, k.Id);

        await PostRqOkAsync(t.D.Client, k.Id, secret, InternalVis);
        Assert.Equal(rowsBefore, await Tq.ContactMailRowsAsync(fx, t.Org, k.Id)); // nothing to the contact for an internal comment
        await PostRqOkAsync(t.D.Client, k.Id, "We will fix the tap on Monday", Visible);

        Assert.True(await Tq.ContactMailRowsAsync(fx, t.Org, k.Id) > rowsBefore, "a visible comment queues a contact email (or digest)");
        var mails = await Tq.MailsToAsync(fx, t.Org, sink, k.Email);
        Assert.DoesNotContain(mails, m => m.Contains(secret, StringComparison.Ordinal));
        Assert.Equal(0L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = @r AND payload::text LIKE '%' || @s || '%'", ("r", k.Id), ("s", secret)));
    }

    [Fact] // E4-COMMENTS-AC4 / spec 9: a comment on a safety-flagged request notifies the designated reviewers (comment_safety, link only); a second comment within the window adds no second notice for anyone; the author is not notified
    public async Task E4_AC4_GivenSafetyFlaggedRequest_WhenCommentsPosted_ThenSafetyNoticeOncePerWindowLinkOnly()
    {
        var t = await Tq.SetupAsync(fx, "r5b-ntc-ac4");
        var request = await Tq.StaffRequestAsync(t, safety: true, description: "Exposed wire at the loading bay");
        var first = $"Isolated the circuit {Guid.NewGuid():N}"[..30];

        await PostRqOkAsync(t.Admin, request, first, InternalVis);
        await PostRqOkAsync(t.Admin, request, "Electrician booked", InternalVis);

        Assert.True(await NoticesOfTypeAsync(fx, t.Org, NoticeSafety, request) >= 1, "the designated reviewers get comment_safety");
        Assert.True(await NoticesAsync(fx, t.Org, NoticeSafety, t.D.Id, request) >= 1, "the site's designated reviewer is among them");
        Assert.Equal(1L, await MaxPerRecipientAsync(t.Org, NoticeSafety, request)); // one per record per user per window
        Assert.Equal(0L, await NoticesAsync(fx, t.Org, NoticeSafety, t.R.O.Org.AdminId, request)); // the author
        Assert.Equal(0L, await NoticesContainingAsync(fx, t.Org, first)); // link only
    }
}
