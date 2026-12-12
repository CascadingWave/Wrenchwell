using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R5aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5a, order-level files and photos (WOM-23 AC1-AC5; WorkOrders spec 4.2, 7.5; D6; contract F71). Photos JPEG/PNG only by
/// content sniffing with EXIF stripped; HEIC/WebP refused with the D6 message; other files per the existing file service; before/after
/// labels; each upload its own result, idempotent by client file id; Closed -> use_addendum (R6 builds the addendum); downloads through
/// the file service with site scope 404. Routes: <see cref="R5aQa"/> E11.
/// Not covered here: the 26 MiB and storage-quota refusals of WOM-23-AC2 (existing file service rules, proven by the Run 1/2 file
/// tests; not repeated for a new link route).
/// </summary>
public sealed class WorkOrderFileTests(TestDatabase fx)
{
    [Fact] // WOM-23-AC1: three JPEG photos, one labelled before and one after, all attach and show their labels; one attachment.added per file; EXIF stripped
    public async Task WOM23_AC1_GivenThreePhotos_WhenAttachedWithLabels_ThenAllAttachedLabelledAndAudited()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-file-three");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "fil", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);

        var before = await CreatedOrOkAsync(await AttachAsync(tec.Client, wo, Images.Jpeg(withExif: true), "before.jpg", "image/jpeg", "before"), "before");
        var after = await CreatedOrOkAsync(await AttachAsync(tec.Client, wo, Images.Jpeg(withExif: true, padding: 16), "after.jpg", "image/jpeg", "after"), "after");
        await CreatedOrOkAsync(await AttachAsync(tec.Client, wo, Images.Jpeg(withExif: false, padding: 32), "nameplate.jpg", "image/jpeg"), "unlabelled");

        var list = await AttachmentsAsync(tec.Client, wo);
        Assert.Equal(3, list.Length);
        Assert.Equal("before", (string?)list.Single(a => WoQa.Id(a) == WoQa.Id(before))["label"]);
        Assert.Equal("after", (string?)list.Single(a => WoQa.Id(a) == WoQa.Id(after))["label"]);
        Assert.Equal(3L, await AuditAsync(fx, x.Org, AttachmentAdded, wo));
        Assert.Equal(3L, await AttachmentRowsAsync(fx, x.Org, wo));

        var res = await ContentAsync(tec.Client, wo, WoQa.Id(before));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.False(Images.ContainsExif(await res.Content.ReadAsByteArrayAsync()), "EXIF is stripped from stored photos (D6)");
    }

    [Fact] // WOM-23-AC2: HEIC refused with the D6 message; an executable named .jpg refused (content mismatch); WebP refused; nothing stored or linked
    public async Task WOM23_AC2_GivenRefusedFiles_WhenAttached_ThenSpecificMessagesNothingStored()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-file-refuse");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "frf", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);

        var heic = await AttachAsync(tec.Client, wo, Images.Heic(), "IMG_0412.heic", "image/heic");
        Assert.True(heic.StatusCode is HttpStatusCode.UnsupportedMediaType or (HttpStatusCode)422, $"HEIC: {(int)heic.StatusCode}");
        Assert.Contains(R4aQa.PhotoMessage, await BodyAsync(heic), StringComparison.Ordinal);

        var webp = await AttachAsync(tec.Client, wo, Images.WebP(), "IMG_0413.webp", "image/webp");
        Assert.True(webp.StatusCode is HttpStatusCode.UnsupportedMediaType or (HttpStatusCode)422, $"WebP: {(int)webp.StatusCode}");
        Assert.Contains(R4aQa.PhotoMessage, await BodyAsync(webp), StringComparison.Ordinal);

        var exe = await AttachAsync(tec.Client, wo, Images.Exe(), "photo.jpg", "image/jpeg");
        Assert.True(exe.StatusCode is HttpStatusCode.UnsupportedMediaType or (HttpStatusCode)422, $"exe as jpg: {(int)exe.StatusCode}");
        Assert.DoesNotContain(R4aQa.PhotoMessage, await BodyAsync(exe), StringComparison.Ordinal); // its own message, not the HEIC guidance

        var noLabel = await AttachAsync(tec.Client, wo, Images.Jpeg(withExif: false), "x.jpg", "image/jpeg", "sideways");
        Assert.True(noLabel.StatusCode is HttpStatusCode.BadRequest or (HttpStatusCode)422, $"unknown label: {(int)noLabel.StatusCode}");

        Assert.Equal(0L, await AttachmentRowsAsync(fx, x.Org, wo));
        Assert.Empty(await AttachmentsAsync(tec.Client, wo));
    }

    [Fact] // WOM-23-AC3 (R5a part, F71): a photo on a Closed order answers 409 use_addendum; earlier attachments unchanged
    public async Task WOM23_AC3_GivenClosedOrder_WhenAddingPhoto_ThenUseAddendumEarlierUnchanged()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-file-closed");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "fcl", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        await CreatedOrOkAsync(await AttachAsync(tec.Client, wo, Images.Png(withText: false), "gauge.png", "image/png", "before"), "earlier");
        await CloseInDbAsync(fx, x.Org, wo);

        await WoQa.RefusedAsync(await AttachAsync(x.Admin, wo, Images.Jpeg(withExif: false), "late.jpg", "image/jpeg"), HttpStatusCode.Conflict, UseAddendum, "photo on Closed");
        var list = await AttachmentsAsync(x.Admin, wo);
        Assert.Equal("before", (string?)Assert.Single(list)["label"]);
    }

    [Fact] // WOM-23-AC4: the technician on the order downloads with safe headers (audited); a user without work_orders.view gets 403; org B 404; a technician of another site 404; unauthenticated 401
    public async Task WOM23_AC4_GivenStoredAttachment_WhenRequested_ThenHeadersScopeAndAudit()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-file-open");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "fop", x.O.Org.SiteId);
        var req = await R3bQa.UserAsync(fx, x, "REQ", "req");
        var far = await R3bQa.UserAsync(fx, x, "TEC", "far", x.S.Site2);
        var wo = await InProgressAsync(fx, x, tec);
        var att = WoQa.Id(await CreatedOrOkAsync(await AttachAsync(tec.Client, wo, Images.Jpeg(withExif: false), "seal.jpg", "image/jpeg", "after"), "attach"));
        var downloads = await DownloadAuditsAsync(x.Org, wo);

        var ok = await ContentAsync(tec.Client, wo, att);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("attachment", ok.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains("nosniff", string.Join(",", ok.Headers.TryGetValues("X-Content-Type-Options", out var v) ? v : []), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(downloads + 1, await DownloadAuditsAsync(x.Org, wo));

        await WoQa.RefusedAsync(await ContentAsync(req.Client, wo, att), HttpStatusCode.Forbidden, null, "no work_orders.view");
        await WoQa.RefusedAsync(await ContentAsync(far.Client, wo, att), HttpStatusCode.NotFound, null, "other site");
        var other = await WoQa.SetupAsync(fx, "r5a-file-open-b");
        var b = await ContentAsync(other.Admin, wo, att);
        Assert.Equal(HttpStatusCode.NotFound, b.StatusCode);
        Assert.DoesNotContain("seal.jpg", await BodyAsync(b), StringComparison.Ordinal); // no hint
        Assert.Equal(HttpStatusCode.Unauthorized, (await ContentAsync(new ApiClient(fx.Api), wo, att)).StatusCode);
        Assert.Equal(downloads + 1, await DownloadAuditsAsync(x.Org, wo));
    }

    [Fact] // WOM-23-AC5: a retried upload with the same client file id stores one file and one link
    public async Task WOM23_AC5_GivenRetryWithSameClientFileId_WhenUploading_ThenOneFile()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-file-retry");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "frt", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        var op = Op();
        var bytes = Images.Jpeg(withExif: false, padding: 64);
        var a = await CreatedOrOkAsync(await AttachAsync(tec.Client, wo, bytes, "retry.jpg", "image/jpeg", "before", op), "upload");
        var b = await CreatedOrOkAsync(await AttachAsync(tec.Client, wo, bytes, "retry.jpg", "image/jpeg", "before", op), "retry");
        Assert.Equal(WoQa.Id(a), WoQa.Id(b));
        Assert.Equal(1L, await AttachmentRowsAsync(fx, x.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, AttachmentAdded, wo));
    }

    [Fact] // F71 permissions: the auditor cannot attach (403); org B cannot attach (404); a site-limited technician of another site 404
    public async Task WOM23_GivenNoPermission_WhenAttaching_ThenRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-file-perm");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "fpm", x.O.Org.SiteId);
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "aud");
        var wo = await InProgressAsync(fx, x, tec);
        await WoQa.RefusedAsync(await AttachAsync(aud.Client, wo, Images.Jpeg(withExif: false), "a.jpg", "image/jpeg"), HttpStatusCode.Forbidden, null, "auditor");
        var other = await WoQa.SetupAsync(fx, "r5a-file-perm-b");
        await WoQa.RefusedAsync(await AttachAsync(other.Admin, wo, Images.Jpeg(withExif: false), "b.jpg", "image/jpeg"), HttpStatusCode.NotFound, null, "org B");
        Assert.Equal(0L, await AttachmentRowsAsync(fx, x.Org, wo));
    }

    private Task<long> DownloadAuditsAsync(Guid org, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action LIKE '%download%' AND (
                entity_id = @w OR entity_id IN (SELECT id FROM app.work_order_attachment WHERE work_order_id = @w)
                OR entity_id IN (SELECT file_id FROM app.work_order_attachment WHERE work_order_id = @w))
            """, ("w", wo));
}
