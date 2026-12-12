using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R5bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5b, @mentions (WOM-58 AC1-AC5; Comments spec 6, 9; contract F77, F79). Candidates are the active users of the tenant who
/// can view the subject at its site (role grant incl. team membership); roles expand at post time to members who can view (cap 25,
/// snapshot in app.comment_mention); every mentioned id is re-validated at post time and a refusal is one generic 422
/// mention_not_allowed; max 10 mentions; requesters cannot mention. Notices: comment_mentioned (no body for an internal comment),
/// comment_on_assigned, one notice per record per user per window, the author never notified. Helper assumptions: R5bQa H1-H12.
/// </summary>
public sealed class MentionTests(TestDatabase fx)
{
    private static string Tag() => "Mq" + Guid.NewGuid().ToString("N")[..6];

    [Fact] // WOM-58-AC1: on an order at Site A the typeahead lists active users who can view it at Site A; not a Site B-only user, a deactivated user, a Requester (no work_orders.view) or a user of organization B with the same name
    public async Task WOM58_AC1_GivenOrderAtSiteA_WhenTypeaheadQueried_ThenOnlyViewersAtSiteA()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-men-ac1");
        var b = await WoQa.SetupAsync(fx, "r5b-men-ac1-b");
        var tag = Tag();
        var wo = await OrderAsync(fx, x);
        var siteA = await PlainUserAsync(fx, x, "TEC", $"{tag} Ada", x.O.Org.SiteId);
        var allSites = await PlainUserAsync(fx, x, "PLN", $"{tag} Bea");
        var siteB = await PlainUserAsync(fx, x, "TEC", $"{tag} Cy", x.S.Site2);
        var gone = await PlainUserAsync(fx, x, "TEC", $"{tag} Dee", x.O.Org.SiteId);
        await R3bQa.DeactivateAsync(x.Admin, gone);
        var requester = await PlainUserAsync(fx, x, "REQ", $"{tag} Eve", x.O.Org.SiteId);
        var other = await PlainUserAsync(fx, b, "TEC", $"{tag} Fay");

        var found = (await CandidatesOkAsync(x.Admin, "work_order", wo, tag)).Where(c => c.Kind == "user").Select(c => c.Id).ToList();

        Assert.Contains(siteA, found);
        Assert.Contains(allSites, found);
        Assert.DoesNotContain(siteB, found);
        Assert.DoesNotContain(gone, found);
        Assert.DoesNotContain(requester, found);
        Assert.DoesNotContain(other, found);
    }

    [Fact] // spec 6 / F77: the typeahead needs at least 2 characters (1 character: empty or 422) and answers at most 8 results
    public async Task WOM58_F77_GivenShortQueryAndManyMatches_WhenQueried_ThenMinimumTwoAndAtMostEight()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-men-cap");
        var tag = Tag();
        var wo = await OrderAsync(fx, x);
        for (var i = 0; i < 9; i++) await PlainUserAsync(fx, x, "TEC", $"{tag} Person{i}", x.O.Org.SiteId);

        var many = await CandidatesOkAsync(x.Admin, "work_order", wo, tag);
        Assert.InRange(many.Length, 1, 8);

        var one = await CandidatesAsync(x.Admin, "work_order", wo, "M");
        if (one.StatusCode == HttpStatusCode.OK) Assert.Empty(Items(JsonNode.Parse(await BodyAsync(one))));
        else Assert.Equal(422, (int)one.StatusCode);
    }

    [Fact] // WOM-58-AC2: a comment mentioning U on an order assigned to V: U gets comment_mentioned and V comment_on_assigned in-app and by email; the email carries a link and no body text (internal comment); posted and mention_notified audited; the author is not notified
    public async Task WOM58_AC2_GivenMentionOnAssignedOrder_WhenPosted_ThenMentionedAndAssigneeNotifiedWithoutBody()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-men-ac2");
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(x.Admin, sink);
        var u = await R3bQa.UserAsync(fx, x, "TEC", "menu", x.O.Org.SiteId);
        var v = await R3bQa.UserAsync(fx, x, "TEC", "menv", x.O.Org.SiteId);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "menpln", x.O.Org.SiteId);
        var wo = await AssignedOrderAsync(fx, x, v.Id);
        var number = (string)(await WoQa.ViewAsync(x.Admin, wo))["number"]!;
        var secret = $"Internal: supplier owes us {Guid.NewGuid():N}"[..40];

        var id = WoQa.Id(await CreatedAsync(await PostWoAsync(pln.Client, wo, $"@{u.Name} {secret}", mentions: [Mention("user", u.Id)]), "post with mention"));
        await DeliverAsync(fx, x.Org);

        Assert.Equal(1L, await NoticesAsync(fx, x.Org, NoticeMentioned, u.Id, wo));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, NoticeOnAssigned, v.Id, wo));
        Assert.Equal(0L, await AnyCommentNoticesAsync(fx, x.Org, pln.Id, wo)); // the author never
        Assert.Equal(1L, await MentionRowsAsync(fx, x.Org, id, u.Id));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Posted, id));
        Assert.True(await AuditOnSubjectAsync(fx, x.Org, MentionNotified, wo) >= 1, "comments.comment.mention_notified written (actor system)");
        Assert.Contains(sink.Messages, m => m.To.Any(t => string.Equals(t, u.Email, StringComparison.OrdinalIgnoreCase)) && m.Unfold().Contains(number, StringComparison.Ordinal));
        Assert.Contains(sink.Messages, m => m.To.Any(t => string.Equals(t, v.Email, StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(sink.Messages, m => m.Unfold().Contains(secret, StringComparison.Ordinal)); // R-8: internal text never in email
        Assert.Equal(0L, await NoticesContainingAsync(fx, x.Org, secret)); // nor in the in-app preview (spec 9 rule 6)
    }

    [Fact] // WOM-58-AC3: a forced id of a user with no Site A access, of a deactivated user or of an unknown id is refused with the one generic message (no probing: same answer each time); nothing stored; organization B's id answers 422 or 404 and never its name
    public async Task WOM58_AC3_GivenForcedIds_WhenPosted_ThenGenericRefusalAndNothingStored()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-men-ac3");
        var b = await WoQa.SetupAsync(fx, "r5b-men-ac3-b");
        var tag = Tag();
        var wo = await OrderAsync(fx, x);
        var siteB = await PlainUserAsync(fx, x, "TEC", $"{tag} Other site", x.S.Site2);
        var gone = await PlainUserAsync(fx, x, "TEC", $"{tag} Gone", x.O.Org.SiteId);
        await R3bQa.DeactivateAsync(x.Admin, gone);
        var otherOrg = await PlainUserAsync(fx, b, "TEC", $"{tag} Org B person");

        var bodies = new List<string>();
        foreach (var target in new[] { siteB, gone, Guid.CreateVersion7() })
        {
            var res = await PostWoAsync(x.Admin, wo, "Can you look at this?", mentions: [Mention("user", target)]);
            var json = await WoQa.RefusedAsync(res, (HttpStatusCode)422, MentionNotAllowed, "forced mention");
            Assert.Contains(MentionMessage, json!.ToJsonString(), StringComparison.Ordinal);
            Assert.DoesNotContain(tag, json.ToJsonString(), StringComparison.Ordinal);
            bodies.Add((string?)json["detail"] ?? (string?)json["title"] ?? string.Empty);
        }

        Assert.Single(bodies.Distinct()); // one message whether the person exists, is elsewhere or is gone

        var cross = await PostWoAsync(x.Admin, wo, "Org B person?", mentions: [Mention("user", otherOrg)]);
        Assert.True(cross.StatusCode is (HttpStatusCode)422 or HttpStatusCode.NotFound, $"org B id: {(int)cross.StatusCode}");
        Assert.DoesNotContain("Org B person", await BodyAsync(cross), StringComparison.Ordinal);
        Assert.Equal(0L, await RowsOnAsync(fx, x.Org, wo));
        Assert.Equal(0L, await AuditOnSubjectAsync(fx, x.Org, Posted, wo));
    }

    [Fact] // WOM-58-AC4 / spec 9 rule 4: two mentions of U on the same order within the digest window: both comments save, both mention rows exist, U gets one comment_mentioned notice (no loop)
    public async Task WOM58_AC4_GivenTwoMentionsInWindow_WhenPosted_ThenBothSavedOneNotice()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-men-ac4");
        var u = await R3bQa.UserAsync(fx, x, "TEC", "mendig", x.O.Org.SiteId);
        var wo = await OrderAsync(fx, x);

        var first = await PostWoOkAsync(x.Admin, wo, $"@{u.Name} first", mentions: [Mention("user", u.Id)]);
        var second = await PostWoOkAsync(x.Admin, wo, $"@{u.Name} second", mentions: [Mention("user", u.Id)]);

        Assert.Equal(2L, await RowsOnAsync(fx, x.Org, wo));
        Assert.Equal(1L, await MentionRowsAsync(fx, x.Org, first, u.Id));
        Assert.Equal(1L, await MentionRowsAsync(fx, x.Org, second, u.Id));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, NoticeMentioned, u.Id, wo));
    }

    [Fact] // WOM-58-AC5: mentioning the role Supervisor expands at post time to supervisors who can view the order at its site (snapshot rows); a Site B-only supervisor is not included; a supervisor added later receives nothing
    public async Task WOM58_AC5_GivenRoleMention_WhenPosted_ThenSnapshotOfViewersOnly()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-men-ac5");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "menrole", x.O.Org.SiteId);
        var wo = await AssignedOrderAsync(fx, x, tec.Id);
        var supA = await PlainUserAsync(fx, x, "SUP", $"{Tag()} Sup A", x.O.Org.SiteId);
        var supB = await PlainUserAsync(fx, x, "SUP", $"{Tag()} Sup B", x.S.Site2);
        var role = await RoleIdAsync(fx, x.Org, BaselineRoles.Supervisor);
        Assert.NotEqual(Guid.Empty, role);

        var id = await PostWoOkAsync(tec.Client, wo, "@Supervisor please check the guard", mentions: [Mention("role", role)]);
        var later = await PlainUserAsync(fx, x, "SUP", $"{Tag()} Sup Later", x.O.Org.SiteId);

        Assert.Equal(1L, await MentionRowsAsync(fx, x.Org, id, supA));
        Assert.Equal(0L, await MentionRowsAsync(fx, x.Org, id, supB));
        Assert.Equal(0L, await MentionRowsAsync(fx, x.Org, id, later));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment_mention WHERE comment_id = @c AND user_id = @u AND source_role_id = @r",
            ("c", id), ("u", supA), ("r", role)));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, NoticeMentioned, supA, wo));
        Assert.Equal(0L, await NoticesAsync(fx, x.Org, NoticeMentioned, supB, wo));
        Assert.Equal(0L, await NoticesAsync(fx, x.Org, NoticeMentioned, later, wo));
    }

    [Fact] // spec 6 / F77: at most 10 mentions per comment: 11 valid mentions are refused (422) and nothing is stored; 10 post
    public async Task WOM58_F77_GivenElevenMentions_WhenPosted_ThenRefusedAndTenAccepted()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-men-max");
        var tag = Tag();
        var wo = await OrderAsync(fx, x);
        var people = new List<Guid>();
        for (var i = 0; i < 11; i++) people.Add(await PlainUserAsync(fx, x, "TEC", $"{tag} M{i}", x.O.Org.SiteId));

        var eleven = await PostWoAsync(x.Admin, wo, "Everyone look", mentions: [.. people.Select(p => Mention("user", p))]);
        Assert.Equal(422, (int)eleven.StatusCode);
        Assert.Equal(0L, await RowsOnAsync(fx, x.Org, wo));

        var ten = await PostWoOkAsync(x.Admin, wo, "Ten of you look", mentions: [.. people.Take(10).Select(p => Mention("user", p))]);
        Assert.Equal(10L, await MentionRowsAsync(fx, x.Org, ten));
    }

    [Fact] // spec 6 / F77: requesters cannot mention: a Requester's comment on their own request carrying a mention is refused (403 or 422) and nothing is stored
    public async Task WOM58_F77_GivenRequester_WhenMentioning_ThenRefused()
    {
        var t = await Tq.SetupAsync(fx, "r5b-men-req");
        var req = await R3bQa.UserAsync(fx, t.W, "REQ", "menreq", t.Site);
        var request = await Tq.StaffRequestAsync(t, req.Client);
        var before = await RowsOnAsync(fx, t.Org, request);

        var res = await PostRqAsync(req.Client, request, "@Reviewer please hurry", Visible, mentions: [Mention("user", t.D.Id)]);

        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)422, $"requester mention: {(int)res.StatusCode}");
        Assert.Equal(before, await RowsOnAsync(fx, t.Org, request));
    }

    [Fact] // spec 5 C2: an edit that adds a mention of W notifies W once; U, mentioned at posting, is not notified again (none un-notified)
    public async Task WOM58_C2_GivenEditAddingMention_WhenSaved_ThenOnlyNewMentionNotified()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-men-edit");
        var u = await R3bQa.UserAsync(fx, x, "TEC", "meneu", x.O.Org.SiteId);
        var w = await R3bQa.UserAsync(fx, x, "TEC", "menew", x.O.Org.SiteId);
        var wo = await OrderAsync(fx, x);
        var id = await PostWoOkAsync(x.Admin, wo, $"@{u.Name} check this", mentions: [Mention("user", u.Id)]);

        var res = await EditAsync(fx, x.Org, x.Admin, id, $"@{u.Name} @{w.Name} check this", mentions: [Mention("user", u.Id), Mention("user", w.Id)]);

        await WoQa.OkAsync(res, "edit adding a mention");
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, NoticeMentioned, u.Id, wo));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, NoticeMentioned, w.Id, wo));
        Assert.Equal(1L, await MentionRowsAsync(fx, x.Org, id, w.Id));
    }
}
