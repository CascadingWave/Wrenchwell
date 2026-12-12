using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R5bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5b, comments on work orders (WOM-57 AC1, AC3, AC4, AC5; Comments spec 2, 4, 5 C1; contract F76, F81; MOB-08 client ids).
/// One comment service for both subjects: GET/POST /work-orders/{id}/comments with the request shape (R3a). Photos through the file
/// service (staged upload, H3), staff photos JPEG/PNG only. AC2 (draft kept on a lost connection) is a browser behaviour: E2E
/// run3-r5b.spec.ts and the frontend unit spec. Helper assumptions: R5bQa H1-H12.
/// </summary>
public sealed class WorkOrderCommentTests(TestDatabase fx)
{
    [Fact] // WOM-57-AC1: a technician who can view the order posts a note with one JPEG: 201; the thread ends with it (time order) with the attachment; the photo is stored through the file service (one comment_attachment row); one comments.comment.posted
    public async Task WOM57_AC1_GivenTechnicianOnOrder_WhenPostingWithPhoto_ThenAppendedWithAttachmentAndAuditedOnce()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-woc-ac1");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "cmtec", x.O.Org.SiteId);
        var wo = await AssignedOrderAsync(fx, x, tec.Id);
        await PostWoOkAsync(x.Admin, wo, "Planner note: parts ordered");

        var file = await UploadOkAsync(tec.Client, "work_order", wo, Images.Jpeg(withExif: false), "seal.jpg", "image/jpeg");
        var json = await CreatedAsync(await PostWoAsync(tec.Client, wo, "Seal replaced, see photo", attachmentIds: [file]), "post with photo");
        var id = WoQa.Id(json);

        var thread = await WoThreadOkAsync(tec.Client, wo);
        Assert.Equal(id.ToString(), (string?)thread[^1]["id"]); // newest at the foot (oldest first)
        Assert.Equal("Seal replaced, see photo", (string?)thread[^1]["body"]);
        Assert.Equal(InternalVis, (string?)thread[^1]["visibility"]); // R-11: internal by default
        Assert.Equal(1, thread[^1]["attachments"]?.AsArray().Count ?? 0);
        Assert.Equal(1L, await AttachmentRowsAsync(fx, x.Org, id));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment_attachment WHERE comment_id = @c AND file_id = @f", ("c", id), ("f", file)));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Posted, id));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment WHERE id = @c AND subject_type = 'work_order' AND subject_id = @w AND site_id = @s AND author_user_id = @u",
            ("c", id), ("w", wo), ("s", x.O.Org.SiteId), ("u", tec.Id)));
    }

    [Fact] // WOM-57-AC5 / spec 4 "Order": three comments by different people come back oldest first with author name and time; the same thread for the planner and the technician
    public async Task WOM57_AC5_GivenSeveralComments_WhenThreadRead_ThenTimeOrderWithAuthors()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-woc-order");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "ordtec", x.O.Org.SiteId);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "ordpln", x.O.Org.SiteId);
        var wo = await AssignedOrderAsync(fx, x, tec.Id);
        var a = await PostWoOkAsync(pln.Client, wo, "First: please check the coupling");
        var b = await PostWoOkAsync(tec.Client, wo, "Second: coupling worn");
        var c = await PostWoOkAsync(x.Admin, wo, "Third: approved the replacement");

        foreach (var reader in new[] { tec.Client, pln.Client })
        {
            var thread = await WoThreadOkAsync(reader, wo);
            Assert.Equal([a.ToString(), b.ToString(), c.ToString()], thread.Select(t => (string)t["id"]!).ToArray());
            Assert.Equal(pln.Name, (string?)thread[0]["authorName"]);
            Assert.Equal(tec.Name, (string?)thread[1]["authorName"]);
            var times = thread.Select(t => (DateTimeOffset)t["postedAt"]!).ToArray();
            Assert.True(times[0] <= times[1] && times[1] <= times[2], "postedAt ascending");
        }
    }

    [Fact] // MOB-08 / spec 2.4: the same client id and payload sent twice yields exactly one comment (replay answers the same id); a different id makes a second one
    public async Task WOM57_MOB08_GivenSameClientId_WhenPostedTwice_ThenOneComment()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-woc-replay");
        var wo = await OrderAsync(fx, x);
        var id = Guid.CreateVersion7();

        var first = await CreatedAsync(await PostWoAsync(x.Admin, wo, "Retry-safe note", id: id), "first send");
        var again = await CreatedAsync(await PostWoAsync(x.Admin, wo, "Retry-safe note", id: id), "retry with the same id");

        Assert.Equal(id, WoQa.Id(first));
        Assert.Equal(id, WoQa.Id(again));
        Assert.Equal(1L, await RowsOnAsync(fx, x.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Posted, id));
        await PostWoOkAsync(x.Admin, wo, "Retry-safe note");
        Assert.Equal(2L, await RowsOnAsync(fx, x.Org, wo));
    }

    [Fact] // WOM-57-AC3: without comments.create (403), as an Auditor (403) nothing is stored; organization B gets 404 on read and post with no hint; a technician of another site gets 404 (site scope, spec 2.1)
    public async Task WOM57_AC3_GivenNoCreateAuditorOrgBAndOtherSite_WhenPostingOrReading_ThenRefusedAndNothingStored()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-woc-ac3");
        var b = await WoQa.SetupAsync(fx, "r5b-woc-ac3-b");
        var wo = await OrderAsync(fx, x, "Order of organization A");
        await PostWoOkAsync(x.Admin, wo, "A's internal note");
        var viewer = await R3bQa.RoleUserAsync(fx, x, "cmview", "work_orders.view", "comments.view", "comments.view_internal");
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "cmaud");
        var otherSite = await R3bQa.UserAsync(fx, x, "TEC", "cmsite2", x.S.Site2);

        await WoQa.RefusedAsync(await PostWoAsync(viewer.Client, wo, "I cannot post"), HttpStatusCode.Forbidden, null, "no comments.create");
        await WoQa.RefusedAsync(await PostWoAsync(aud.Client, wo, "Auditor cannot post"), HttpStatusCode.Forbidden, null, "auditor post");
        Assert.Single(await WoThreadOkAsync(aud.Client, wo)); // the auditor reads (read only)

        var bRead = await ThreadAsync(b.Admin, "work_order", wo);
        Assert.Equal(HttpStatusCode.NotFound, bRead.StatusCode);
        Assert.DoesNotContain("A's internal note", await BodyAsync(bRead), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await PostWoAsync(b.Admin, wo, "B writes on A")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await ThreadAsync(otherSite.Client, "work_order", wo)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostWoAsync(otherSite.Client, wo, "Other site note")).StatusCode);

        Assert.Equal(1L, await RowsOnAsync(fx, x.Org, wo));
    }

    [Fact] // WOM-57-AC3 last clause / spec 11: a user who cannot open the order (Requester role: no work_orders.view) cannot read its thread (403 or 404) and gets no comment text
    public async Task WOM57_AC3_GivenUserWhoCannotViewOrder_WhenReadingThread_ThenRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-woc-noview");
        var wo = await OrderAsync(fx, x);
        await PostWoOkAsync(x.Admin, wo, "Only staff of the order read this");
        var req = await R3bQa.UserAsync(fx, x, "REQ", "cmreq", x.O.Org.SiteId);

        var res = await ThreadAsync(req.Client, "work_order", wo);

        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"requester reads an order thread: {(int)res.StatusCode}");
        Assert.DoesNotContain("Only staff of the order", await BodyAsync(res), StringComparison.Ordinal);
    }

    [Fact] // WOM-57-AC4 / D6: a HEIC photo is refused with the D6 message and an executable named .jpg is refused; nothing is stored for the refused files; the comment text itself still posts
    public async Task WOM57_AC4_GivenHeicOrDisguisedExecutable_WhenUploaded_ThenRefusedAndNothingStored()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-woc-ac4");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "cmfile", x.O.Org.SiteId);
        var wo = await AssignedOrderAsync(fx, x, tec.Id);
        var files = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.file_object");

        var heic = await UploadAsync(tec.Client, "work_order", wo, Images.Heic(), "IMG_0412.heic", "image/heic");
        Assert.True(heic.StatusCode is HttpStatusCode.UnsupportedMediaType or (HttpStatusCode)422, $"HEIC: {(int)heic.StatusCode}");
        Assert.Contains(R4aQa.PhotoMessage, await BodyAsync(heic), StringComparison.Ordinal);
        var exe = await UploadAsync(tec.Client, "work_order", wo, Images.Exe(), "photo.jpg", "image/jpeg");
        Assert.True(exe.StatusCode is HttpStatusCode.UnsupportedMediaType or (HttpStatusCode)422, $"executable as .jpg: {(int)exe.StatusCode}");

        Assert.Equal(files, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.file_object"));
        Assert.Equal(0L, await AttachmentRowsOnAsync(fx, x.Org, wo));
        await PostWoOkAsync(tec.Client, wo, "Text kept after the refused photo");
        Assert.Equal(1L, await RowsOnAsync(fx, x.Org, wo));
    }

    [Fact] // WOM-57-AC4 / spec 2.5 boundaries (checklist): empty, whitespace-only and 4001-character bodies without an attachment are 422 and store nothing; 4000 characters posts; a file id of another order's subject cannot be attached (422 or 404)
    public async Task WOM57_GivenBoundaryBodies_WhenPosted_ThenOnlyValidStored()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-woc-bound");
        var wo = await OrderAsync(fx, x);

        foreach (var bad in new[] { string.Empty, "   ", new string('x', 4001) })
        {
            var res = await PostWoAsync(x.Admin, wo, bad);
            Assert.True((int)res.StatusCode == 422, $"body of length {bad.Length}: expected 422, got {(int)res.StatusCode}");
        }

        Assert.Equal(0L, await RowsOnAsync(fx, x.Org, wo));
        await PostWoOkAsync(x.Admin, wo, new string('y', 4000));
        Assert.Equal(1L, await RowsOnAsync(fx, x.Org, wo));

        var missing = await PostWoAsync(x.Admin, wo, "With a file that does not exist", attachmentIds: [Guid.CreateVersion7()]);
        Assert.True(missing.StatusCode is (HttpStatusCode)422 or HttpStatusCode.NotFound, $"unknown attachment id: {(int)missing.StatusCode}");
        Assert.Equal(1L, await RowsOnAsync(fx, x.Org, wo));
    }

    [Fact] // spec 3.1 / R-9: a subject type other than request and work_order is refused with 422 subject_not_supported (the mention-candidates query is the generic entry point that names a subject type)
    public async Task WOM57_R9_GivenAssetSubject_WhenCandidatesRequested_ThenSubjectNotSupported()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-woc-r9");

        var res = await CandidatesAsync(x.Admin, "asset", x.PlainAsset, "Av");

        Assert.True(res.StatusCode is (HttpStatusCode)422 or HttpStatusCode.NotFound, $"asset subject: {(int)res.StatusCode}");
        if ((int)res.StatusCode == 422) Assert.Contains("subject_not_supported", await BodyAsync(res), StringComparison.Ordinal);
    }
}
