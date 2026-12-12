using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3a public status page (WRQ-08 AC2, AC3; WRQ-15 AC2; spec 7.2, 7.6, 11; contract F45). POST /public/requests/status
/// gains requester-visible comments (author "You" or "Maintenance team", never staff names), the decline reason and actions;
/// POST /public/requests/status/reply {code, token, body} (T9 when Needs information, else a requester-visible comment; rate
/// limited intake.status_reply_per_request_per_day = 5), /withdraw {code, token} (T19; not after converted), /resend {code, email} (R3b carry-in)
/// (F40, tested in ContactMailOutboxTests). Every miss = the one generic 404 body (RqQa.NotFoundText).
/// Assumption (WRQ-15-AC2): the capped duplicate indicator rides the existing public asset answer
/// (GET /public/intake/{token}/assets/{code}) as the fixed text "1 or more open reports exist for this item".
/// </summary>
public sealed class PublicStatusTests(TestDatabase fx)
{
    private const string Capped = "1 or more open reports exist for this item";

    // ============================================================================ AC2 visible content only

    [Fact] // WRQ-08-AC2 / 7.6: after Ask, the status answer shows the question as a "Maintenance team" comment (no staff name), never the internal comment, and Needs information maps to "More information needed"
    public async Task WRQ08_AC2_GivenVisibleAndInternalComments_WhenStatusRead_ThenOnlyVisibleWithoutStaffNames()
    {
        var x = await Tq.SetupAsync(fx, "r3a-pst-ac2");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        var secret = $"Internal: blame the cleaner {Guid.NewGuid():N}"[..36];
        await Tq.CommentOkAsync(x.D.Client, k.Id, secret, "internal");
        await Tq.ActOkAsync(x.D.Client, k.Id, "ask", new { question = "Which door is the dryer next to?" });

        var status = await Tq.StatusOkAsync(fx, k);
        var text = status.ToJsonString();

        Assert.Equal("More information needed", (string?)status["statusLabel"]);
        var comments = status["comments"]!.AsArray().Select(n => n!.AsObject()).ToList();
        Assert.Contains(comments, c => (string?)c["body"] == "Which door is the dryer next to?" && (string?)c["author"] == "Maintenance team");
        Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain(x.D.Name, text, StringComparison.Ordinal);
        foreach (var never in new[] { "priority", "assetId", "workOrder", "cost" }) Assert.False(status.ContainsKey(never), $"the status answer never carries {never}");
        RqQa.NoTenantData(text, x.R, "status with comments");
    }

    [Fact] // WRQ-08-AC2 / spec 7.6 acceptance: a Declined request shows the reason text exactly as entered; the internal comment is absent; label "Declined"
    public async Task WRQ08_AC2_GivenDeclined_WhenStatusRead_ThenReasonAsEnteredAndNoInternal()
    {
        var x = await Tq.SetupAsync(fx, "r3a-pst-dec");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        var secret = $"Internal: not worth it {Guid.NewGuid():N}"[..32];
        await Tq.CommentOkAsync(x.D.Client, k.Id, secret, "internal");
        var reason = "Thank you. This is already scheduled for next week.";
        await Tq.ActOkAsync(x.D.Client, k.Id, "decline", new { reasonId = await Tq.DeclineReasonAsync(fx, x.Org), text = reason });

        var status = await Tq.StatusOkAsync(fx, k);

        Assert.Equal("Declined", (string?)status["statusLabel"]);
        Assert.Contains(reason, status.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(reason, status["declineReason"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, status.ToJsonString(), StringComparison.Ordinal);
        // the decline notice to the contact carries the reason and never the internal text (R-8)
        var mails = await Tq.MailsToAsync(fx, x.Org, sink, k.Email);
        Assert.Contains(mails, m => m.Contains(reason, StringComparison.Ordinal));
        Assert.DoesNotContain(mails, m => m.Contains(secret, StringComparison.Ordinal));
    }

    // ============================================================================ reply (T9) and withdraw (T19)

    [Fact] // F45 / T9: a reply while Needs information returns the request to In review (info_provided); the reply shows as "You"; reviewers see it as a requester-visible comment by the contact
    public async Task WRQ08_T9_GivenNeedsInformation_WhenContactReplies_ThenInReviewAndShownAsYou()
    {
        var x = await Tq.SetupAsync(fx, "r3a-pst-reply");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        await Tq.ActOkAsync(x.D.Client, k.Id, "ask", new { question = "Is water on the floor?" });

        var res = await Tq.ReplyAsync(RqQa.PublicClient(fx), k.Code, k.Token, "Yes, a small puddle by the sink.");
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.Accepted, $"reply: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");

        Assert.Equal("in_review", await Tq.StatusAsync(fx, x.Org, k.Id));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.info_provided", k.Id));
        var status = await Tq.StatusOkAsync(fx, k);
        Assert.Contains(status["comments"]!.AsArray(), c => (string?)c!["body"] == "Yes, a small puddle by the sink." && (string?)c["author"] == "You");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment WHERE subject_id = @r AND author_kind = 'contact' AND visibility = 'requester'", ("r", k.Id)));
        Assert.Contains(Tq.CommentsOf(await Tq.ViewAsync(x.D.Client, k.Id)), c => (string?)c["body"] == "Yes, a small puddle by the sink.");
    }

    [Fact] // F45: the reply limit (intake.status_reply_per_request_per_day = 5): five replies are stored, the sixth is 429 rate_limited and stores nothing; an empty reply is 422
    public async Task WRQ08_F45_GivenFiveReplies_WhenSixthSent_Then429()
    {
        var x = await Tq.SetupAsync(fx, "r3a-pst-limit");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);

        Assert.Equal((HttpStatusCode)422, (await Tq.ReplyAsync(RqQa.PublicClient(fx), k.Code, k.Token, "  ")).StatusCode);
        for (var i = 1; i <= 5; i++)
        {
            var ok = await Tq.ReplyAsync(RqQa.PublicClient(fx), k.Code, k.Token, $"More detail number {i}");
            Assert.True((int)ok.StatusCode < 300, $"reply {i}: {(int)ok.StatusCode}");
        }

        var sixth = await Tq.ReplyAsync(RqQa.PublicClient(fx), k.Code, k.Token, "More detail number 6");
        Assert.Equal((HttpStatusCode)429, sixth.StatusCode);
        Assert.Contains("rate_limited", await sixth.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(5L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment WHERE subject_id = @r AND author_kind = 'contact'", ("r", k.Id)));
    }

    [Fact] // F45 / T19: withdraw with code and token -> Withdrawn (withdrawn audited), label "Withdrawn"; a converted request cannot be withdrawn (refused, stays converted)
    public async Task WRQ08_T19_GivenOpenThenConverted_WhenWithdrawn_ThenWithdrawnThenRefused()
    {
        var x = await Tq.SetupAsync(fx, "r3a-pst-wd");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var open = await Tq.PublicRequestAsync(fx, x, sink, link);
        var converted = await Tq.PublicRequestAsync(fx, x, sink, link);
        await Tq.ConvertOkAsync(x.Admin, converted.Id, Tq.ConvertBody(x));

        var res = await Tq.WithdrawAsync(RqQa.PublicClient(fx), open.Code, open.Token);
        Assert.True((int)res.StatusCode < 300, $"withdraw: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("withdrawn", await Tq.StatusAsync(fx, x.Org, open.Id));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.withdrawn", open.Id));
        Assert.Equal("Withdrawn", (string?)(await Tq.StatusOkAsync(fx, open))["statusLabel"]);

        var refused = await Tq.WithdrawAsync(RqQa.PublicClient(fx), converted.Code, converted.Token);
        Assert.True((int)refused.StatusCode >= 400, $"withdraw after conversion: {(int)refused.StatusCode}");
        Assert.Equal("converted", await Tq.StatusAsync(fx, x.Org, converted.Id));
    }

    [Fact] // T19 (signed-in owner): the owner withdraws their own request; another requester gets 404; a planner's withdraw is refused (403): only the requester withdraws
    public async Task WRQ08_T19_GivenSignedInOwner_WhenWithdrawn_ThenOwnerOnly()
    {
        var x = await Tq.SetupAsync(fx, "r3a-pst-wdown");
        var owner = await Tq.UserAsync(fx, x, Tq.Roles("Requester"), "wdown", x.Site);
        var other = await Tq.UserAsync(fx, x, Tq.Roles("Requester"), "wdoth", x.Site);
        var planner = await Tq.UserAsync(fx, x, Tq.Roles("Planner"), "wdpln");
        var id = await Tq.StaffRequestAsync(x, owner.Client);
        var rv = await Tq.RvAsync(owner.Client, id);

        Assert.Equal(HttpStatusCode.NotFound, (await Tq.ActAsync(other.Client, id, "withdraw", rowVersion: rv)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Tq.ActAsync(planner.Client, id, "withdraw", rowVersion: rv)).StatusCode);
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));

        await Tq.ActOkAsync(owner.Client, id, "withdraw");
        Assert.Equal("withdrawn", await Tq.StatusAsync(fx, x.Org, id));
    }

    // ============================================================================ AC3 misses are identical

    [Fact] // WRQ-08-AC3 / F45: reply, withdraw and status with a wrong token, an unknown code, another organization's code, and a Spam request all answer the one identical generic 404; nothing changes
    public async Task WRQ08_AC3_GivenMisses_WhenReplyWithdrawStatus_ThenOneIdenticalGenericAnswer()
    {
        var a = await Tq.SetupAsync(fx, "r3a-pst-ac3a");
        var b = await Tq.SetupAsync(fx, "r3a-pst-ac3b");
        await using var sinkA = new SmtpSink();
        await using var sinkB = new SmtpSink();
        var linkA = await Tq.OpenLinkAsync(a, sinkA);
        var linkB = await Tq.OpenLinkAsync(b, sinkB);
        var ka = await Tq.PublicRequestAsync(fx, a, sinkA, linkA);
        var spam = await Tq.PublicRequestAsync(fx, a, sinkA, linkA);
        var kb = await Tq.PublicRequestAsync(fx, b, sinkB, linkB);
        await Tq.ActOkAsync(a.Admin, spam.Id, "spam", new { reason = "Junk" });
        var wrong = ka.Token[..^4] + (ka.Token.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBB" : "AAAA");

        var cases = new (string What, string Code, string Token)[]
        {
            ("wrong token", ka.Code, wrong),
            ("unknown code", "ZZZZ-ZZZZ", ka.Token),
            ("other organization's code", kb.Code, ka.Token),
            ("other request's token", ka.Code, kb.Token),
            ("spam request", spam.Code, spam.Token),
        };
        var bodies = new List<string>();
        foreach (var (what, code, token) in cases)
        {
            foreach (var res in new[]
            {
                await Tq.StatusAsync(RqQa.PublicClient(fx), code, token),
                await Tq.ReplyAsync(RqQa.PublicClient(fx), code, token, "hello"),
                await Tq.WithdrawAsync(RqQa.PublicClient(fx), code, token),
            })
            {
                var body = await RqQa.NeutralBodyAsync(res);
                Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"{what} ({res.RequestMessage?.RequestUri?.AbsolutePath}): expected 404, got {(int)res.StatusCode}: {body}");
                Assert.Contains(RqQa.NotFoundText, body, StringComparison.Ordinal);
                bodies.Add(body);
            }
        }

        Assert.All(bodies, body => Assert.Equal(bodies[0], body));
        Assert.Equal("new", await Tq.StatusAsync(fx, a.Org, ka.Id));
        Assert.Equal("spam", await Tq.StatusAsync(fx, a.Org, spam.Id));
        Assert.Equal("new", await Tq.StatusAsync(fx, b.Org, kb.Id));
        Assert.Equal(0L, await fx.CountAsync(a.Org, "SELECT count(*) FROM app.comment WHERE author_kind = 'contact'"));
    }

    [Fact] // malformed payload: reply without a body field / not JSON -> 400 or 422 (never 500), nothing stored
    public async Task WRQ08_GivenMalformedReply_WhenPosted_Then400Or422()
    {
        var x = await Tq.SetupAsync(fx, "r3a-pst-bad");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        var c = RqQa.PublicClient(fx);
        var res = await c.SendAsync(HttpMethod.Post, $"{Tq.Public}/requests/status/reply", new StringContent("{oops", System.Text.Encoding.UTF8, "application/json"));
        Assert.True((int)res.StatusCode is 400 or 404 or 422, $"malformed reply: {(int)res.StatusCode}");
        var missing = await c.PostAsync($"{Tq.Public}/requests/status/reply", new { code = k.Code, token = k.Token });
        Assert.True((int)missing.StatusCode is 400 or 422, $"reply without body: {(int)missing.StatusCode}");
        Assert.Equal(0L, await Tq.CommentRowsAsync(fx, x.Org, k.Id));
    }

    // ============================================================================ WRQ-15 AC2 capped indicator

    [Fact] // WRQ-15-AC2: an asset with an open report: the in-scope public asset answer carries only the capped text (no description, reference, status or order number); an out-of-scope link shows nothing
    public async Task WRQ15_AC2_GivenOpenReportOnAsset_WhenAnonymousLooksUp_ThenCappedTextOnlyInScope()
    {
        var x = await Tq.SetupAsync(fx, "r3a-pst-cap");
        await using var sink = new SmtpSink();
        var inScope = await RqQa.EnabledLinkAsync(x.R, sink, RqQa.NewLink(x.R, hold: false, scope: x.S.Room1));
        var outScope = await RqQa.EnabledLinkAsync(x.R, sink, RqQa.NewLink(x.R, hold: false, scope: x.S.Room2));
        var description = $"Pump seal weeping oil {Guid.NewGuid():N}"[..30];
        var id = await Tq.StaffRequestAsync(x, description: description, asset: x.W.PlainAsset);
        var code = (string)(await Tq.ViewAsync(x.Admin, id))["referenceCode"]!;
        var tag = (string)(await R4Assets.DetailAsync(x.Admin, x.W.PlainAsset))["tag"]!;

        var res = await RqQa.PublicClient(fx).GetAsync($"{Tq.Public}/intake/{inScope.Token}/assets/{tag}");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"in-scope asset: {(int)res.StatusCode} {text}");
        Assert.Contains(Capped, text, StringComparison.Ordinal);
        foreach (var never in new[] { description, code, RqQa.Bare(code), "\"new\"", "referenceCode" }) Assert.DoesNotContain(never, text, StringComparison.Ordinal);

        var res2 = await RqQa.PublicClient(fx).GetAsync($"{Tq.Public}/intake/{outScope.Token}/assets/{tag}");
        Assert.DoesNotContain(Capped, await res2.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact] // WRQ-15-AC2 control: an asset with no open report shows no indicator
    public async Task WRQ15_AC2_GivenNoOpenReport_WhenAnonymousLooksUp_ThenNoIndicator()
    {
        var x = await Tq.SetupAsync(fx, "r3a-pst-cap0");
        await using var sink = new SmtpSink();
        var link = await RqQa.EnabledLinkAsync(x.R, sink, RqQa.NewLink(x.R, hold: false, scope: x.S.Room1));
        var asset = await R4Assets.CreateAssetAsync(x.Admin, R4Assets.NewAsset(x.S.PumpClass, x.S.Room1, "Quiet fan", WoQa.Tag("Q")));
        var tag = (string)(await R4Assets.DetailAsync(x.Admin, asset))["tag"]!;
        var text = await (await RqQa.PublicClient(fx).GetAsync($"{Tq.Public}/intake/{link.Token}/assets/{tag}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(Capped, text, StringComparison.Ordinal);
        _ = JsonNode.Parse(text);
    }
}
