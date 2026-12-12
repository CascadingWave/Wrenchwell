using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R5bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5b, internal versus requester-visible (WOM-60 AC1-AC4; PEN-31 AC3; Comments spec 4, 5 C3, 10, 11; contract F78; ruling
/// R-11, R-15). Internal by default everywhere; requester-visible only by explicit choice; the change is one way (internal ->
/// requester, never back; hide removes it from the requester at once); a safety-flagged subject needs the explicit confirm; the
/// requester paths are filtered on the server query (visibility requester AND status posted): the signed-in requester on their own
/// request (plus visible comments carried to the converted order through the request link) and the public status page. Operator:
/// reads visible comments on own requests, never posts. AC5 (320 px status page) is in the E2E. Helper assumptions: R5bQa H1-H12.
/// </summary>
public sealed class CommentVisibilityTests(TestDatabase fx)
{
    [Fact] // WOM-60-AC1 / spec 10 contract test: a request with one internal and one visible comment: the signed-in requester's thread and request view, and the public status page, carry only the visible one; the internal text is in no response
    public async Task WOM60_AC1_GivenInternalAndVisible_WhenRequesterPathsRead_ThenOnlyVisibleOnBoth()
    {
        var t = await Tq.SetupAsync(fx, "r5b-vis-ac1");
        await using var sink = new SmtpSink();
        var req = await R3bQa.UserAsync(fx, t.W, "REQ", "visreq", t.Site);
        var request = await Tq.StaffRequestAsync(t, req.Client);
        var secret = $"Internal: blame the night shift {Guid.NewGuid():N}"[..40];
        var shown = $"We ordered the part {Guid.NewGuid():N}"[..30];
        await PostRqOkAsync(t.D.Client, request, secret, InternalVis);
        await PostRqOkAsync(t.D.Client, request, shown, Visible);

        var thread = await RqThreadOkAsync(req.Client, request);
        Assert.Contains(thread, c => (string?)c["body"] == shown);
        Assert.DoesNotContain(secret, string.Join(" ", thread.Select(c => c.ToJsonString())), StringComparison.Ordinal);
        Assert.DoesNotContain(secret, (await Tq.ViewAsync(req.Client, request)).ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(t.D.Name, string.Join(" ", thread.Select(c => c.ToJsonString())), StringComparison.Ordinal); // no staff names on the requester path

        var link = await Tq.OpenLinkAsync(t, sink);
        var k = await Tq.PublicRequestAsync(fx, t, sink, link);
        await PostRqOkAsync(t.D.Client, k.Id, secret, InternalVis);
        await PostRqOkAsync(t.D.Client, k.Id, shown, Visible);
        var status = (await Tq.StatusOkAsync(fx, k)).ToJsonString();
        Assert.Contains(shown, status, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, status, StringComparison.Ordinal);
    }

    [Fact] // spec 10 path 1: after conversion the signed-in requester's request thread carries the visible comments of the order (through the request link) and never its internal ones; the requester cannot read the order thread itself
    public async Task WOM60_AC1_GivenConvertedRequest_WhenRequesterReads_ThenVisibleOrderCommentsOnlyThroughRequest()
    {
        var t = await Tq.SetupAsync(fx, "r5b-vis-conv");
        var req = await R3bQa.UserAsync(fx, t.W, "REQ", "convreq", t.Site);
        var request = await Tq.StaffRequestAsync(t, req.Client, description: "Door closer broken at the east entrance");
        var wo = await Tq.ConvertOkAsync(t.Admin, request, Tq.ConvertBody(t));
        var shown = $"Technician booked for Tuesday {Guid.NewGuid():N}"[..40];
        var secret = $"Internal: closer is out of warranty {Guid.NewGuid():N}"[..44];
        await PostWoOkAsync(t.Admin, wo, shown, Visible);
        await PostWoOkAsync(t.Admin, wo, secret, InternalVis);

        var text = string.Join(" ", (await RqThreadOkAsync(req.Client, request)).Select(c => c.ToJsonString()));

        Assert.Contains(shown, text, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        var order = await ThreadAsync(req.Client, "work_order", wo);
        Assert.True(order.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"requester reads the order thread: {(int)order.StatusCode}");
        Assert.DoesNotContain(secret, await BodyAsync(order), StringComparison.Ordinal);
    }

    [Fact] // R-11 / spec 4: no visibility given = internal on both subjects, for any staff role
    public async Task WOM60_R11_GivenNoVisibility_WhenStaffPosts_ThenInternalOnBothSubjects()
    {
        var t = await Tq.SetupAsync(fx, "r5b-vis-def");
        var request = await Tq.StaffRequestAsync(t);
        var wo = await OrderAsync(fx, t.W);

        var onRequest = WoQa.Id(await CreatedAsync(await PostRqAsync(t.D.Client, request, "Default on request", visibility: null), "request default"));
        var onOrder = WoQa.Id(await CreatedAsync(await PostWoAsync(t.Admin, wo, "Default on order", visibility: null), "order default"));

        Assert.Equal(InternalVis, (await RowPartsAsync(fx, t.Org, onRequest))[2]);
        Assert.Equal(InternalVis, (await RowPartsAsync(fx, t.Org, onOrder))[2]);
    }

    [Fact] // WOM-60-AC4: the author makes an internal comment visible (C3): one visibility_changed; the requester then reads it and first_shown_to_requester_at is stamped; a planner's attempt to make it internal again is refused and nothing changes; hiding it removes it from the requester view and the status page at once
    public async Task WOM60_AC4_GivenInternalComment_WhenMadeVisibleThenReversedThenHidden_ThenOneWayAndHiddenGone()
    {
        var t = await Tq.SetupAsync(fx, "r5b-vis-ac4");
        await using var sink = new SmtpSink();
        var pln = await R3bQa.UserAsync(fx, t.W, "PLN", "ac4pln", t.Site);
        var link = await Tq.OpenLinkAsync(t, sink);
        var k = await Tq.PublicRequestAsync(fx, t, sink, link);
        var text = $"The part arrives Friday {Guid.NewGuid():N}"[..32];
        var id = await PostRqOkAsync(t.D.Client, k.Id, text, InternalVis);
        Assert.DoesNotContain(text, (await Tq.StatusOkAsync(fx, k)).ToJsonString(), StringComparison.Ordinal);

        await WoQa.OkAsync(await VisibilityAsync(fx, t.Org, t.D.Client, id), "make visible");
        Assert.Equal(Visible, (await RowPartsAsync(fx, t.Org, id))[2]);
        Assert.Equal(1L, await AuditAsync(fx, t.Org, VisibilityChanged, id));
        Assert.Contains(text, (await Tq.StatusOkAsync(fx, k)).ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.comment WHERE id = @c AND first_shown_to_requester_at IS NOT NULL", ("c", id)));

        var back = await VisibilityAsync(fx, t.Org, pln.Client, id, InternalVis);
        Assert.True(back.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422 or HttpStatusCode.Forbidden, $"back to internal: {(int)back.StatusCode}");
        Assert.Equal(Visible, (await RowPartsAsync(fx, t.Org, id))[2]);
        Assert.Equal(1L, await AuditAsync(fx, t.Org, VisibilityChanged, id));

        await WoQa.OkAsync(await HideAsync(fx, t.Org, t.Admin, id, "Wrong date given"), "hide the visible comment");
        Assert.DoesNotContain(text, (await Tq.StatusOkAsync(fx, k)).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // spec 5 C3 / 3.2 item 2: a work order without a request (no requester) refuses requester-visible on post and on change with 422 visibility_requires_requester; nothing stored or changed
    public async Task WOM60_C3_GivenOrderWithoutRequester_WhenVisibleRequested_ThenRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-vis-noreq");
        var wo = await OrderAsync(fx, x);

        await WoQa.RefusedAsync(await PostWoAsync(x.Admin, wo, "For the requester", Visible), (HttpStatusCode)422, NeedsRequester, "visible on an order without requester");
        Assert.Equal(0L, await RowsOnAsync(fx, x.Org, wo));
        var id = await PostWoOkAsync(x.Admin, wo, "Internal note");
        await WoQa.RefusedAsync(await VisibilityAsync(fx, x.Org, x.Admin, id), (HttpStatusCode)422, NeedsRequester, "change to visible without requester");
        Assert.Equal(InternalVis, (await RowPartsAsync(fx, x.Org, id))[2]);
    }

    [Fact] // WOM-60-AC2: on a safety-flagged work order (converted safety request) a visible comment without the explicit confirm is refused (422, nothing stored) and with confirmSafety true it posts; the same on the change route
    public async Task WOM60_AC2_GivenSafetyFlaggedOrder_WhenVisibleWithoutConfirm_ThenRefusedUntilConfirmed()
    {
        var t = await Tq.SetupAsync(fx, "r5b-vis-ac2");
        var req = await R3bQa.UserAsync(fx, t.W, "REQ", "safreq", t.Site);
        var request = await Tq.StaffRequestAsync(t, req.Client, safety: true, description: "Sparks from the panel by the dryer");
        var wo = await Tq.ConvertOkAsync(t.Admin, request, Tq.ConvertBody(t));
        Assert.True(await fx.AsAppAsync(t.Org, c => Sql.ScalarAsync<bool>(c, "SELECT safety_flag FROM app.work_order WHERE id = @w", ("w", wo))), "the converted order carries the safety flag");
        var before = await RowsOnAsync(fx, t.Org, wo);

        var unconfirmed = await PostWoAsync(t.Admin, wo, "Electrician on the way", Visible);
        Assert.Equal(422, (int)unconfirmed.StatusCode);
        Assert.Equal(before, await RowsOnAsync(fx, t.Org, wo));
        await PostWoOkAsync(t.Admin, wo, "Electrician on the way", Visible, confirmSafety: true);
        Assert.Equal(before + 1, await RowsOnAsync(fx, t.Org, wo));

        var internalId = await PostWoOkAsync(t.Admin, wo, "Panel isolated");
        Assert.Equal(422, (int)(await VisibilityAsync(fx, t.Org, t.Admin, internalId)).StatusCode);
        Assert.Equal(InternalVis, (await RowPartsAsync(fx, t.Org, internalId))[2]);
        await WoQa.OkAsync(await VisibilityAsync(fx, t.Org, t.Admin, internalId, confirmSafety: true), "confirmed change");
        Assert.Equal(Visible, (await RowPartsAsync(fx, t.Org, internalId))[2]);
    }

    [Fact] // WOM-60-AC2 (request side): a staff visible comment on a safety-flagged request needs the confirm as well
    public async Task WOM60_AC2_GivenSafetyFlaggedRequest_WhenVisibleWithoutConfirm_ThenRefused()
    {
        var t = await Tq.SetupAsync(fx, "r5b-vis-ac2r");
        var request = await Tq.StaffRequestAsync(t, safety: true, description: "Gas smell near the boiler room door");
        var before = await RowsOnAsync(fx, t.Org, request);

        Assert.Equal(422, (int)(await PostRqAsync(t.D.Client, request, "We are coming", Visible)).StatusCode);
        Assert.Equal(before, await RowsOnAsync(fx, t.Org, request));
        await PostRqOkAsync(t.D.Client, request, "We are coming", Visible, confirmSafety: true);
    }

    [Fact] // WOM-60-AC3: a staff user of organization B gets 404 on the request thread (read and post) with no hint
    public async Task WOM60_AC3_GivenOrgB_WhenRequestThreadRead_Then404()
    {
        var t = await Tq.SetupAsync(fx, "r5b-vis-ac3");
        var b = await Tq.SetupAsync(fx, "r5b-vis-ac3-b");
        var request = await Tq.StaffRequestAsync(t);
        await PostRqOkAsync(t.D.Client, request, "A's note on A's request");

        var read = await ThreadAsync(b.Admin, "request", request);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.DoesNotContain("A's note", await BodyAsync(read), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await PostRqAsync(b.Admin, request, "B writes")).StatusCode);
    }

    [Fact] // PEN-31-AC3 / R-15 / F78: the Operator who submitted a request reads only the requester-visible comment (thread and request view); the Operator cannot post (403, nothing stored)
    public async Task PEN31_AC3_GivenOperatorOwnRequest_WhenReading_ThenVisibleOnlyAndCannotPost()
    {
        var t = await Tq.SetupAsync(fx, "r5b-vis-opr");
        var opr = await fx.WoUserAsync(t.W.O, BaselineRoles.OperatorDriver, "visopr", t.Site);
        var request = await Tq.StaffRequestAsync(t, opr.Client, description: "Forklift horn not working");
        var secret = $"Internal: driver may have broken it {Guid.NewGuid():N}"[..44];
        var shown = $"A mechanic will check it today {Guid.NewGuid():N}"[..40];
        await PostRqOkAsync(t.D.Client, request, secret, InternalVis);
        await PostRqOkAsync(t.D.Client, request, shown, Visible);

        var thread = await RqThreadOkAsync(opr.Client, request);
        Assert.Contains(thread, c => (string?)c["body"] == shown);
        Assert.DoesNotContain(secret, string.Join(" ", thread.Select(c => c.ToJsonString())), StringComparison.Ordinal);
        Assert.DoesNotContain(secret, (await Tq.ViewAsync(opr.Client, request)).ToJsonString(), StringComparison.Ordinal);

        var before = await RowsOnAsync(fx, t.Org, request);
        await WoQa.RefusedAsync(await PostRqAsync(opr.Client, request, "Operator adds information", Visible), HttpStatusCode.Forbidden, null, "operator posts");
        Assert.Equal(before, await RowsOnAsync(fx, t.Org, request));
    }

    [Fact] // spec 10 / spec 3.2: a hidden comment is absent from the signed-in requester's thread as soon as it is hidden (server filter visibility requester AND status posted)
    public async Task WOM60_GivenVisibleCommentHidden_WhenSignedInRequesterReads_ThenAbsent()
    {
        var t = await Tq.SetupAsync(fx, "r5b-vis-hid");
        var req = await R3bQa.UserAsync(fx, t.W, "REQ", "hidreq", t.Site);
        var request = await Tq.StaffRequestAsync(t, req.Client);
        var text = $"Your phone number is 555-0123 {Guid.NewGuid():N}"[..40];
        var id = await PostRqOkAsync(t.D.Client, request, text, Visible);
        Assert.Contains(await RqThreadOkAsync(req.Client, request), c => (string?)c["body"] == text);

        await WoQa.OkAsync(await HideAsync(fx, t.Org, t.Admin, id, "Personal data"), "hide");

        var after = await RqThreadOkAsync(req.Client, request);
        Assert.Null(Find(after, id));
        Assert.DoesNotContain(text, string.Join(" ", after.Select(c => c.ToJsonString())), StringComparison.Ordinal);
        Assert.DoesNotContain(text, (await Tq.ViewAsync(req.Client, request)).ToJsonString(), StringComparison.Ordinal);
    }
}
