using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 wiring round W3b (register K8-91 item 6; MR8-19-AC1 server half; MR8-10 / G10 idempotency). RED FIRST: today the
/// Requests module has no STAFF route to add a photo to a request (only the public intake form stores request_attachment rows,
/// plus GET /requests/{id} and GET /requests/{id}/attachments/{attachmentId}), so every POST below answers 404 (no route) and
/// the list route GET /requests/{id}/attachments does not exist either. Everything is reached by URL, so the file compiles today.
///
/// Contract pinned here (QA assumptions, each stated ONCE; the Developer rules on a difference and edits only this header + the
/// constant):
/// C1. POST /api/v1/requests/{id}/attachments, multipart: `file` (required) + `clientFileId` (optional UUIDv7, form field).
///     New -> 201 Created with the attachment view {id, fileId, ordinal, sniffedType, sizeBytes, scanStatus, held}
///     (RequestAttachmentView). Same clientFileId on the same request -> 200 + header Idempotent-Replayed: true and the SAME id,
///     no second file_object / request_attachment row (uq_file_object_client_id, as POST /work-orders/{id}/attachments).
///     Same clientFileId on ANOTHER request -> 422 client_id_conflict. Non-v7 -> 422 invalid_id; not a UUID -> 422 field error.
/// C2. JPEG/PNG only (a request photo, not a general file): PDF -> 422 (field error on `file` or photo_type_refused);
///     HEIC/WebP -> 422 photo_type_refused (ChecklistCodes, same as the work-order route). Bytes cleaned by IImageCleaner
///     (EXIF stripped, never the sender's name kept). Size cap = IFileService.UploadRulesAsync().MaxBytes (operational rule
///     file.max_bytes, the rule the work-order route reads) -> 422 "too large" on max + 1. Empty / missing file -> 422.
/// C3. Permission: the request's AUTHOR (created_by, e.g. a Technician who holds only requests.view + requests.create) OR a holder
///     of requests.edit at the request's site (Planner, Supervisor, Administrator baselines). A visible request without either
///     -> 403 (another Technician; an Auditor). Scope: another org's request -> 404; a request at a site outside the caller's
///     sites -> 404 (house rule of RequestEndpoints: scope 404, permission at the site 403). Unauthenticated -> 401.
/// C4. Storage: app.request_attachment row (added_by_kind 'user', added_by_user_id = caller, exif_stripped true, ordinal next
///     per request) over app.file_object (client_file_id set) - the storage the public intake already uses.
/// C5. Audit: RequestEvents.AttachmentAdded = "requests.attachment.added" (the request-side twin of ExecutionEvents
///     "workorders.attachment.added"), entity_type RequestEntityTypes.Attachment, entity_id = the attachment id or its file id,
///     new_value carries request_id and added_by_kind 'user'; exactly one per stored photo (a replay writes none).
/// C6. GET /api/v1/requests/{id}/attachments -> 200 {items: [RequestAttachmentView...]} (requests.view, same scope as
///     GET /requests/{id}); GET /requests/{id} keeps listing them under `attachments`.
/// </summary>
public sealed class W3bRequestAttachmentTests(TestDatabase fx)
{
    private const string Requests = "/api/v1/requests";
    private const string AttachmentAdded = "requests.attachment.added";

    private static string Attachments(Guid requestId) => $"{Requests}/{requestId}/attachments";

    private static MultipartFormDataContent Form(byte[] bytes, string contentType, string fileName, string? clientFileId)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        if (clientFileId is not null) form.Add(new StringContent(clientFileId), "clientFileId");
        return form;
    }

    private static async Task<HttpResponseMessage> UploadAsync(ApiClient c, Guid requestId, byte[] bytes, string contentType = "image/jpeg",
        string fileName = "photo.jpg", string? clientFileId = null)
    {
        using var form = Form(bytes, contentType, fileName, clientFileId);
        return await c.PostAsync(Attachments(requestId), form);
    }

    private static async Task<JsonObject> CreatedAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"{what}: expected 201, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    private Task<long> RowsAsync(Guid org, Guid requestId) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.request_attachment WHERE request_id = @r AND linked_work_order_id IS NULL", ("r", requestId));

    private Task<long> FilesWithClientIdAsync(Guid org, Guid clientFileId) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.file_object WHERE client_file_id = @c", ("c", clientFileId));

    private Task<long> AuditForRequestAsync(Guid org, Guid requestId) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value->>'request_id' = @r",
            ("a", AttachmentAdded), ("r", requestId.ToString()));

    private static async Task<Guid> RequestAsync(RqQa.Ctx x, ApiClient author, Guid? site = null, Guid? location = null) =>
        WoQa.Id(await RqQa.StaffCreateOkAsync(author, RqQa.StaffRequest(x, site: site, location: location, description: $"W3b leaking valve {Guid.NewGuid():N}"[..34])));

    // =========================================================================== MR8-19-AC1 + MR8-10: two photos, sent twice

    [Fact] // MR8-19-AC1 (server half): an offline request's 2 photos sent twice -> each stored once, listed, audited once; the replay answers 200 + the same id
    public async Task W3b_MR819_AC1_GivenAuthorWithTwoPhotos_WhenEachSentTwice_ThenStoredOnceListedAndAudited()
    {
        var x = await RqQa.SetupAsync(fx, "w3b-req-att");
        var tec = await R3bQa.UserAsync(fx, x.W, "TEC", "w3bauth", x.Site);
        var rq = await RequestAsync(x, tec.Client);
        var cidA = Guid.CreateVersion7();
        var cidB = Guid.CreateVersion7();

        var a1 = await CreatedAsync(await UploadAsync(tec.Client, rq, Images.Jpeg(withExif: true), clientFileId: cidA.ToString()), "photo A (author)");
        var b1 = await CreatedAsync(await UploadAsync(tec.Client, rq, Images.Png(withText: false), "image/png", "photo.png", cidB.ToString()), "photo B (author)");

        // the first response was lost: the same two uploads again
        var a2 = await UploadAsync(tec.Client, rq, Images.Jpeg(withExif: true), clientFileId: cidA.ToString());
        var a2Text = await a2.Content.ReadAsStringAsync();
        Assert.True(a2.StatusCode == HttpStatusCode.OK, $"replay A answers 200, got {(int)a2.StatusCode}: {a2Text}");
        Assert.True(a2.Headers.TryGetValues("Idempotent-Replayed", out var flag) && flag.Single() == "true", "replay A carries Idempotent-Replayed: true");
        Assert.Equal((string?)a1["id"], (string?)(JsonNode.Parse(a2Text) as JsonObject)!["id"]);
        var b2 = await UploadAsync(tec.Client, rq, Images.Png(withText: false), "image/png", "photo.png", cidB.ToString());
        Assert.Equal(HttpStatusCode.OK, b2.StatusCode);
        Assert.Equal((string?)b1["id"], (string?)(await ApiClient.JsonAsync(b2))["id"]);

        // both photos attached once
        Assert.Equal(1L, await FilesWithClientIdAsync(x.Org, cidA));
        Assert.Equal(1L, await FilesWithClientIdAsync(x.Org, cidB));
        Assert.Equal(2L, await RowsAsync(x.Org, rq));
        Assert.Equal(2L, await fx.CountAsync(x.Org,
            "SELECT count(*) FROM app.request_attachment WHERE request_id = @r AND added_by_kind = 'user' AND added_by_user_id = @u AND exif_stripped",
            ("r", rq), ("u", tec.Id)));
        Assert.Equal(2L, await AuditForRequestAsync(x.Org, rq)); // the replays wrote no audit
        Assert.Equal(1L, await fx.CountAsync(x.Org,
            "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value->>'request_id' = @r AND new_value->>'added_by_kind' = 'user' AND (entity_id = @i OR entity_id = @f)",
            ("a", AttachmentAdded), ("r", rq.ToString()), ("i", WoQa.Id(a1)), ("f", Guid.Parse((string)a1["fileId"]!))));

        // EXIF stripped: the GPS text of the fixture is not in the stored bytes (C2)
        var storedA = await fx.RunAsync(x.Org, async sp => await sp.GetRequiredService<IFileService>().ReadAsync(Guid.Parse((string)a1["fileId"]!)));
        Assert.NotNull(storedA);
        Assert.DoesNotContain("GPS-LAT", Encoding.Latin1.GetString(storedA.Value.Content), StringComparison.Ordinal);

        // C6: the list route and the detail both show the two photos
        var list = R5aQa.Items(await R5aQa.OkNodeAsync(await tec.Client.GetAsync(Attachments(rq)), "GET /requests/{id}/attachments"));
        Assert.Equal(2, list.Length);
        Assert.Contains(list, a => (string?)a["id"] == (string?)a1["id"]);
        Assert.Contains(list, a => (string?)a["id"] == (string?)b1["id"]);
        Assert.Contains(list, a => (string?)a["sniffedType"] == "image/png");
        var detail = await WoQa.OkAsync(await tec.Client.GetAsync($"{Requests}/{rq}"), "GET request");
        Assert.Equal(2, detail["attachments"]!.AsArray().Count);
    }

    // =========================================================================== C3: permission

    [Fact] // C3: requests.edit at the site may add a photo to someone else's request; a visible request without authorship or requests.edit is 403, nothing stored
    public async Task W3b_C3_GivenEditorAndNonAuthors_WhenPhotoPosted_ThenEditor201AndOthers403()
    {
        var x = await RqQa.SetupAsync(fx, "w3b-req-att");
        var author = await R3bQa.UserAsync(fx, x.W, "TEC", "w3bown", x.Site);
        var rq = await RequestAsync(x, author.Client);

        var sup = await R3bQa.UserAsync(fx, x.W, "SUP", "w3bsup", x.Site); // Supervisor baseline holds requests.edit
        await CreatedAsync(await UploadAsync(sup.Client, rq, Images.Jpeg(withExif: false), clientFileId: Guid.CreateVersion7().ToString()), "photo by a requests.edit holder");
        Assert.Equal(1L, await RowsAsync(x.Org, rq));

        var otherTec = await R3bQa.UserAsync(fx, x.W, "TEC", "w3bothr", x.Site); // requests.view + create only, not the author
        await WoQa.RefusedAsync(await UploadAsync(otherTec.Client, rq, Images.Jpeg(withExif: false), clientFileId: Guid.CreateVersion7().ToString()),
            HttpStatusCode.Forbidden, null, "another technician (not the author, no requests.edit)");
        var aud = await R3bQa.UserAsync(fx, x.W, "AUD", "w3baud", x.Site);
        await WoQa.RefusedAsync(await UploadAsync(aud.Client, rq, Images.Jpeg(withExif: false)), HttpStatusCode.Forbidden, null, "auditor (view only)");
        Assert.Equal(1L, await RowsAsync(x.Org, rq));
        Assert.Equal(1L, await AuditForRequestAsync(x.Org, rq));

        Assert.Equal(HttpStatusCode.Unauthorized, (await UploadAsync(new ApiClient(fx.Api), rq, Images.Jpeg(withExif: false))).StatusCode);
        Assert.Equal(1L, await RowsAsync(x.Org, rq));
    }

    // =========================================================================== C3: scope (tenant, site)

    [Fact] // C3 scope: another org's request and a request at a site outside the caller's sites both answer 404 (never 403), nothing stored; the list route too
    public async Task W3b_C3_GivenOtherOrgAndOtherSite_WhenPhotoPostedOrListed_Then404()
    {
        var x = await RqQa.SetupAsync(fx, "w3b-req-att");
        var b = await RqQa.SetupAsync(fx, "w3b-req-att-b");
        var rq = await RequestAsync(x, x.Admin);

        await WoQa.RefusedAsync(await UploadAsync(b.Admin, rq, Images.Jpeg(withExif: false), clientFileId: Guid.CreateVersion7().ToString()),
            HttpStatusCode.NotFound, null, "another org's administrator");
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync(Attachments(rq))).StatusCode);

        var site2Rq = await RequestAsync(x, x.Admin, x.S.Site2, x.S.Site2Room);
        var site1Sup = await R3bQa.UserAsync(fx, x.W, "SUP", "w3bs1", x.Site); // requests.edit, but only at site 1
        await WoQa.RefusedAsync(await UploadAsync(site1Sup.Client, site2Rq, Images.Jpeg(withExif: false)), HttpStatusCode.NotFound, null, "a request at a site outside the caller's sites");

        Assert.Equal(0L, await RowsAsync(x.Org, rq));
        Assert.Equal(0L, await RowsAsync(x.Org, site2Rq));
        Assert.Equal(0L, await AuditForRequestAsync(x.Org, rq));
    }

    // =========================================================================== C1 + C2: refusals

    [Fact] // C2: JPEG/PNG only, the file.max_bytes cap, empty and missing file; C1: non-v7, non-UUID, and a client file id reused on another request - all 422, nothing stored
    public async Task W3b_C1C2_GivenBadUploads_WhenPosted_Then422AndNothingStored()
    {
        var x = await RqQa.SetupAsync(fx, "w3b-req-att");
        var tec = await R3bQa.UserAsync(fx, x.W, "TEC", "w3bneg", x.Site);
        var rq = await RequestAsync(x, tec.Client);
        var other = await RequestAsync(x, tec.Client);

        // a PDF is not a request photo (the request route is JPEG/PNG only)
        await WoQa.RefusedAsync(await UploadAsync(tec.Client, rq, Encoding.ASCII.GetBytes("%PDF-1.4 w3b probe"), "application/pdf", "probe.pdf"),
            (HttpStatusCode)422, null, "PDF on a request");
        await WoQa.RefusedAsync(await UploadAsync(tec.Client, rq, Images.WebP(), "image/webp", "photo.webp"), (HttpStatusCode)422, "photo_type_refused", "WebP");
        await WoQa.RefusedAsync(await UploadAsync(tec.Client, rq, Images.Heic(), "image/heic", "photo.heic"), (HttpStatusCode)422, "photo_type_refused", "HEIC");
        await WoQa.RefusedAsync(await UploadAsync(tec.Client, rq, Images.Exe(), "image/jpeg", "photo.jpg"), (HttpStatusCode)422, null, "bytes that are not an image");

        // the size cap is the same rule the work-order route reads (file.max_bytes)
        var max = await fx.RunAsync(x.Org, async sp => (await sp.GetRequiredService<IFileService>().UploadRulesAsync()).MaxBytes);
        Assert.True(max > 0, "file.max_bytes is set");
        var big = await UploadAsync(tec.Client, rq, Images.Jpeg(withExif: false, padding: checked((int)max + 1)));
        var bigText = await big.Content.ReadAsStringAsync();
        Assert.True((int)big.StatusCode == 422, $"over file.max_bytes: expected 422, got {(int)big.StatusCode}: {bigText}");
        Assert.Contains("too large", bigText, StringComparison.OrdinalIgnoreCase);

        await WoQa.RefusedAsync(await UploadAsync(tec.Client, rq, [], "image/jpeg", "photo.jpg"), (HttpStatusCode)422, null, "empty file");
        using (var noFile = new MultipartFormDataContent { { new StringContent(Guid.CreateVersion7().ToString()), "clientFileId" } })
        {
            await WoQa.RefusedAsync(await tec.Client.PostAsync(Attachments(rq), noFile), (HttpStatusCode)422, null, "missing file part");
        }

        await WoQa.RefusedAsync(await tec.Client.PostAsync(Attachments(rq), new { file = "not multipart" }), (HttpStatusCode)422, null, "JSON body, not a form upload");
        await WoQa.RefusedAsync(await UploadAsync(tec.Client, rq, Images.Jpeg(withExif: false), clientFileId: Guid.NewGuid().ToString()),
            (HttpStatusCode)422, "invalid_id", "a v4 client file id");
        await WoQa.FieldErrorAsync(await UploadAsync(tec.Client, rq, Images.Jpeg(withExif: false), clientFileId: "not-a-uuid"), "clientFileId", "a client file id that is not a UUID");

        Assert.Equal(0L, await RowsAsync(x.Org, rq));
        Assert.Equal(0L, await AuditForRequestAsync(x.Org, rq));

        // one client file id belongs to one photo of one request
        var cid = Guid.CreateVersion7().ToString();
        await CreatedAsync(await UploadAsync(tec.Client, rq, Images.Jpeg(withExif: false), clientFileId: cid), "first use of a client file id");
        await WoQa.RefusedAsync(await UploadAsync(tec.Client, other, Images.Jpeg(withExif: false), clientFileId: cid), (HttpStatusCode)422, "client_id_conflict",
            "the same client file id on another request");
        Assert.Equal(1L, await RowsAsync(x.Org, rq));
        Assert.Equal(0L, await RowsAsync(x.Org, other));
    }
}
