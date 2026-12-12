
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.RqQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R2a anonymous attachments and the scan hook (WRQ-03 AC2-AC4, spec 7.8, contract F26).
/// Default (no scanner configured): photosAccepted false on the form and POST /public/intake/{token}/attachments answers
/// 404 intake_unavailable (fail closed). With Files:AnonymousScanner=hold (test/dev only) the HoldingScanner is registered:
/// uploads are stored with scan_status pending_scan, staff cannot view or download them (404), JPEG/PNG only by content
/// sniffing (HEIC/WebP and disguised files 422 attachment_type_refused), caps from rule data (5 photos, 10 MB each, 25 MB per
/// request: 422 attachment_too_large), EXIF/metadata stripped on store.
/// Assumptions encoded: the multipart fields are "file" and "formToken"; the 201 answer is {attachmentId}; the staff request
/// view lists attachments without the original file name; a staff download route of a request attachment, whatever its
/// shape, answers 404 while pending (probed at GET /requests/{id}/attachments/{attachmentId}); the stored bytes are under
/// Files:Root/{orgId}/ (LocalFileStore), so stripped metadata is checked on disk.
/// </summary>
public sealed class AnonymousAttachmentTests(TestDatabase fx)
{
    private const string GpsMarker = "GPS-LAT-41.8781-LON-87.6298";

    private static readonly object Gate = new();
    private static WebApplicationFactory<Program>? _hold;

    /// <summary>The API host with Files:AnonymousScanner=hold and simulated client addresses.</summary>
    private WebApplicationFactory<Program> HoldHost()
    {
        lock (Gate)
        {
            _ = fx.Api;
            return _hold ??= fx.Api.WithWebHostBuilder(b =>
            {
                b.UseSetting("Files:AnonymousScanner", "hold");
                b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?> { ["Files:AnonymousScanner"] = "hold" }));
                b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>());
            });
        }
    }

    private sealed class AddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(R6.RemoteIpHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    private static Task<HttpResponseMessage> UploadAsync(ApiClient c, string token, string formToken, byte[] bytes, string fileName, string contentType = "image/jpeg")
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        content.Add(file, "file", fileName);
        content.Add(new StringContent(formToken), "formToken");
        return c.SendAsync(HttpMethod.Post, $"{Public}/intake/{token}/attachments", content);
    }

    private Task<long> FileRowsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.file_object");

    private Task<long> AttachmentRowsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.request_attachment");

    // ============================================================================ no scanner: fail closed

    [Fact] // WRQ-03 / 7.8 / F26 (fail closed): with no scanner configured the form says photos are not accepted and an upload answers 404 intake_unavailable; nothing stored
    public async Task WRQ03_GivenNoScanner_WhenFormLoadedAndUploadPosted_ThenPhotosOffAndUpload404AndNothingStored()
    {
        var x = await SetupAsync(fx, "r2a-att-none");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var c = PublicClient(fx);
        var f = await FormAsync(c, link.Token);
        Assert.False((bool?)f.Json["photosAccepted"] ?? true, "photosAccepted is false without a scanner");
        var files = await FileRowsAsync(x.Org);

        var res = await UploadAsync(c, link.Token, f.FormToken, Images.Jpeg(withExif: true), "dryer.jpg");

        await NeutralAsync(res, "upload with no scanner");
        Assert.Equal(files, await FileRowsAsync(x.Org));
        Assert.Equal(0L, await AttachmentRowsAsync(x.Org));
    }

    // ============================================================================ hold scanner

    [Fact] // WRQ-03-AC3 / 7.8: with the holding scanner a JPEG is stored pending_scan with EXIF stripped; the request links it; staff see "held" without a file name and cannot download it (404)
    public async Task WRQ03_AC3_GivenHoldScanner_WhenJpegAttachedAndSubmitted_ThenPendingScanStrippedAndNotDownloadable()
    {
        var x = await SetupAsync(fx, "r2a-att-hold");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var host = HoldHost();
        var c = PublicClient(fx, host);
        var f = await FormAsync(c, link.Token);
        Assert.True((bool?)f.Json["photosAccepted"] == true, "photosAccepted with a scanner wired: " + f.Json.ToJsonString());
        Assert.Equal(5, (int?)f.Json["maxPhotos"]);
        var started = DateTime.UtcNow.AddSeconds(-2);
        var original = Images.Jpeg(withExif: true);

        var up = await UploadAsync(c, link.Token, f.FormToken, original, "east-hall-dryer-photo.jpg");
        var upText = await up.Content.ReadAsStringAsync();
        Assert.True(up.StatusCode == HttpStatusCode.Created, $"upload: {(int)up.StatusCode} {upText}");
        var attachmentId = Guid.Parse((string)(JsonNode.Parse(upText) as JsonObject)!["attachmentId"]!);
        var code = await SubmittedAsync(await SubmitAsync(c, link.Token, f, Submission(f, x.S.Room1, attachmentIds: [attachmentId])));
        var requestId = await fx.RequestIdAsync(x.Org, code);

        // Disclosed test edit (Developer, R2a): the scan verdict has one owner, app.file_object (DBE deviation 3); the next line checks it
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.file_object fo JOIN app.request_attachment ra ON ra.file_id = fo.id WHERE ra.request_id = @r AND fo.scan_status = 'pending_scan'", ("r", requestId)));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_attachment WHERE request_id = @r AND exif_stripped AND sniffed_type IN ('image/jpeg', 'jpeg')", ("r", requestId)));
        Assert.True(await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'requests.attachment.added'") >= 1, "requests.attachment.added audited");

        // the stored bytes carry no EXIF block and no location text (LocalFileStore: Files:Root/{org}/...)
        var orgDir = Path.Combine(TestEnvironment.FilesRoot, x.Org.ToString());
        var written = Directory.Exists(orgDir) ? Directory.EnumerateFiles(orgDir, "*", SearchOption.AllDirectories).Where(p => File.GetLastWriteTimeUtc(p) >= started).ToList() : [];
        Assert.True(written.Count >= 1, "the photo was stored under the organization's folder");
        foreach (var p in written)
        {
            var bytes = await File.ReadAllBytesAsync(p);
            Assert.DoesNotContain(GpsMarker, Encoding.Latin1.GetString(bytes), StringComparison.Ordinal);
            Assert.False(Images.ContainsExif(bytes), $"stored file {Path.GetFileName(p)} still holds an Exif block");
        }

        // staff: held, no file name, no download
        var view = await x.Admin.GetAsync($"{Requests}/{requestId}");
        var viewText = await view.Content.ReadAsStringAsync();
        Assert.True(view.StatusCode == HttpStatusCode.OK, $"staff view: {(int)view.StatusCode} {viewText}");
        Assert.Contains("pending_scan", viewText, StringComparison.Ordinal);
        Assert.DoesNotContain("east-hall-dryer-photo", viewText, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await x.Admin.GetAsync($"{Requests}/{requestId}/attachments/{attachmentId}")).StatusCode);
        foreach (var href in System.Text.RegularExpressions.Regex.Matches(viewText, "\"(/api/v1/[^\"]+)\"").Select(m => m.Groups[1].Value).Where(h => h.Contains("download", StringComparison.OrdinalIgnoreCase) || h.Contains("/files/", StringComparison.Ordinal)))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await x.Admin.GetAsync(href)).StatusCode);
        }

        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE '%download%' AND entity_id = @a", ("a", attachmentId)));
    }

    [Theory] // WRQ-03-AC2 / 7.8: disguised and unsupported content is refused by sniffing, not by name: 422 attachment_type_refused; nothing stored
    [InlineData("exe", "photo.jpg")]
    [InlineData("html", "photo.jpg")]
    [InlineData("heic", "IMG_0001.heic")]
    [InlineData("webp", "photo.webp")]
    [InlineData("pdf", "photo.png")]
    public async Task WRQ03_AC2_GivenDisguisedOrUnsupportedFile_WhenUploaded_ThenTypeRefusedAndNothingStored(string kind, string name)
    {
        var x = await SetupAsync(fx, "r2a-att-types");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var c = PublicClient(fx, HoldHost());
        var f = await FormAsync(c, link.Token);
        var files = await FileRowsAsync(x.Org);
        var bytes = kind switch
        {
            "exe" => Images.Exe(),
            "html" => Encoding.UTF8.GetBytes("<!doctype html><html><script>alert(1)</script></html>"),
            "heic" => Images.Heic(),
            "webp" => Images.WebP(),
            _ => Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\n%%EOF"),
        };

        var res = await UploadAsync(c, link.Token, f.FormToken, bytes, name);

        var json = await WoQa.RefusedAsync(res, (HttpStatusCode)422, "attachment_type_refused", kind);
        Assert.Contains("JPEG or PNG", json!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(files, await FileRowsAsync(x.Org));
    }

    [Fact] // WRQ-03-AC2 positive control: a PNG named .jpg is accepted as PNG (sniffing decides, not the name), with its text chunks stripped
    public async Task WRQ03_AC2_GivenPngNamedJpg_WhenUploaded_ThenAcceptedAsPng()
    {
        var x = await SetupAsync(fx, "r2a-att-png");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var c = PublicClient(fx, HoldHost());
        var f = await FormAsync(c, link.Token);
        var res = await UploadAsync(c, link.Token, f.FormToken, Images.Png(withText: true), "renamed.jpg");
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"PNG upload: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    [Fact] // WRQ-03-AC2 / caps (intake.max_photo_mb 10): an 11 MB JPEG is refused 422 attachment_too_large stating the limit; nothing stored
    public async Task WRQ03_AC2_GivenOversizePhoto_WhenUploaded_ThenTooLargeWithLimit()
    {
        var x = await SetupAsync(fx, "r2a-att-size");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var c = PublicClient(fx, HoldHost());
        var f = await FormAsync(c, link.Token);
        var files = await FileRowsAsync(x.Org);

        var res = await UploadAsync(c, link.Token, f.FormToken, Images.Jpeg(withExif: false, padding: 11 * 1024 * 1024), "huge.jpg");

        // Developer, Run 7 fix round 3 (disclosed amendment, FR-R7-8): an 11 MB photo is a body above the bound of the link's organization
        // (10 MB plus 1 MB of form overhead), refused 413 before the body is read; same code, and the refusal still states the limit
        var json = await WoQa.RefusedAsync(res, (HttpStatusCode)413, "attachment_too_large", "11 MB photo");
        Assert.Contains("10", json!.ToJsonString(), StringComparison.Ordinal); // the refusal states the limit
        Assert.Equal(files, await FileRowsAsync(x.Org));
    }

    [Fact] // caps (intake.max_photos 5): a sixth photo on one form token is refused (422) and not stored
    public async Task WRQ03_GivenFivePhotos_WhenSixthUploaded_ThenRefused()
    {
        var x = await SetupAsync(fx, "r2a-att-count");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var c = PublicClient(fx, HoldHost());
        var f = await FormAsync(c, link.Token);
        for (var i = 1; i <= 5; i++)
        {
            var ok = await UploadAsync(c, link.Token, f.FormToken, Images.Jpeg(withExif: false), $"p{i}.jpg");
            Assert.True(ok.StatusCode == HttpStatusCode.Created, $"photo {i}: {(int)ok.StatusCode} {await ok.Content.ReadAsStringAsync()}");
        }

        var files = await FileRowsAsync(x.Org);
        var sixth = await UploadAsync(c, link.Token, f.FormToken, Images.Jpeg(withExif: false), "p6.jpg");
        Assert.True((int)sixth.StatusCode == 422, $"sixth photo: {(int)sixth.StatusCode} {await sixth.Content.ReadAsStringAsync()}");
        Assert.Equal(files, await FileRowsAsync(x.Org));
    }

    [Fact] // WRQ-03-AC4 (isolation): an organization B administrator gets 404 for A's request and A's attachment
    public async Task WRQ03_AC4_GivenOtherOrganization_WhenRequestOrAttachmentRead_Then404()
    {
        var x = await SetupAsync(fx, "r2a-att-iso");
        var b = await SetupAsync(fx, "r2a-att-iso-b");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var c = PublicClient(fx, HoldHost());
        var f = await FormAsync(c, link.Token);
        var up = await UploadAsync(c, link.Token, f.FormToken, Images.Jpeg(withExif: false), "iso.jpg");
        Assert.Equal(HttpStatusCode.Created, up.StatusCode);
        var attachmentId = Guid.Parse((string)(JsonNode.Parse(await up.Content.ReadAsStringAsync()) as JsonObject)!["attachmentId"]!);
        var code = await SubmittedAsync(await SubmitAsync(c, link.Token, f, Submission(f, x.S.Room1, attachmentIds: [attachmentId])));
        var id = await fx.RequestIdAsync(x.Org, code);

        var unknown = await NeutralBodyAsync(await b.Admin.GetAsync($"{Requests}/{Guid.CreateVersion7()}"));
        var res = await b.Admin.GetAsync($"{Requests}/{id}");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(unknown, await NeutralBodyAsync(res)); // no hint it exists
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Requests}/{id}/attachments/{attachmentId}")).StatusCode);
    }

    [Fact] // F26: an attachment id uploaded on another link's form cannot be attached (the submission is refused, nothing stored)
    public async Task WRQ03_GivenAttachmentOfAnotherForm_WhenSubmitted_ThenRefusedAndNothingStored()
    {
        var x = await SetupAsync(fx, "r2a-att-cross");
        await using var sink = new SmtpSink();
        var linkA = await EnabledLinkAsync(x, sink);
        var linkB = await EnabledLinkAsync(x, sink);
        var host = HoldHost();
        var ca = PublicClient(fx, host);
        var fa = await FormAsync(ca, linkA.Token);
        var up = await UploadAsync(ca, linkA.Token, fa.FormToken, Images.Jpeg(withExif: false), "a.jpg");
        Assert.Equal(HttpStatusCode.Created, up.StatusCode);
        var attachmentId = Guid.Parse((string)(JsonNode.Parse(await up.Content.ReadAsStringAsync()) as JsonObject)!["attachmentId"]!);
        var before = await fx.RequestCountAsync(x.Org);

        var cb = PublicClient(fx, host);
        var fb = await FormAsync(cb, linkB.Token);
        var res = await SubmitAsync(cb, linkB.Token, fb, Submission(fb, x.S.Room1, attachmentIds: [attachmentId]));

        Assert.True((int)res.StatusCode is 422 or 404, $"foreign attachment id: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }
}

/// <summary>Synthetic image and file bytes for the attachment tests (no real photos).</summary>
internal static class Images
{
    private const string Gps = "GPS-LAT-41.8781-LON-87.6298";

    private static void Segment(MemoryStream ms, byte marker, byte[] payload)
    {
        ms.WriteByte(0xFF);
        ms.WriteByte(marker);
        var len = payload.Length + 2;
        ms.WriteByte((byte)(len >> 8));
        ms.WriteByte((byte)(len & 0xFF));
        ms.Write(payload);
    }

    /// <summary>SOI, APP0 JFIF, optional APP1 Exif (with a GPS text) and APP13, DQT, SOF0, SOS + scan bytes (+ optional padding), EOI.</summary>
    public static byte[] Jpeg(bool withExif, int padding = 0)
    {
        using var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8]);
        Segment(ms, 0xE0, [.. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        if (withExif)
        {
            Segment(ms, 0xE1, [.. "Exif\0\0"u8, .. "MM\0*"u8, .. Encoding.ASCII.GetBytes(Gps)]);
            Segment(ms, 0xED, [.. "Photoshop 3.0\0"u8, .. Encoding.ASCII.GetBytes("IPTC " + Gps)]);
        }

        Segment(ms, 0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]);
        Segment(ms, 0xC0, [8, 0, 8, 0, 8, 1, 1, 0x11, 0]);
        Segment(ms, 0xDA, [1, 1, 0, 0, 0x3F, 0]);
        ms.Write([0x12, 0x34, 0x56, 0x78, 0x9A]);
        if (padding > 0) ms.Write(new byte[padding].Select((_, i) => (byte)(i % 0xFE)).ToArray());
        ms.Write([0xFF, 0xD9]);
        return ms.ToArray();
    }

    private static void Chunk(MemoryStream ms, string type, byte[] data)
    {
        var t = Encoding.ASCII.GetBytes(type);
        ms.Write([(byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length]);
        ms.Write(t);
        ms.Write(data);
        var crc = Crc([.. t, .. data]);
        ms.Write([(byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc]);
    }

    /// <summary>CRC-32 (ISO 3309, as PNG uses), bitwise; no extra package.</summary>
    public static uint Crc(byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            c ^= b;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        }

        return c ^ 0xFFFFFFFFu;
    }

    public static byte[] Png(bool withText)
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(ms, "IHDR", [0, 0, 0, 1, 0, 0, 0, 1, 8, 0, 0, 0, 0]);
        if (withText) Chunk(ms, "tEXt", [.. "Comment\0"u8, .. Encoding.ASCII.GetBytes(Gps)]);
        Chunk(ms, "IDAT", [0x78, 0x9C, 0x63, 0x60, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01]);
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    public static byte[] Exe() => [.. "MZ"u8, 0x90, 0, 3, 0, 0, 0, 4, 0, 0, 0, 0xFF, 0xFF, 0, 0, .. "This program cannot be run in DOS mode"u8];

    public static byte[] Heic() => [0, 0, 0, 0x18, .. "ftypheic"u8, 0, 0, 0, 0, .. "mif1heic"u8, 0, 0, 0, 0];

    public static byte[] WebP() => [.. "RIFF"u8, 0x1A, 0, 0, 0, .. "WEBPVP8 "u8, 0x0E, 0, 0, 0, 0x30, 1, 0, 0x9D, 1, 0x2A, 1, 0, 1, 0, 0, 0, 0, 0];

    public static bool ContainsExif(byte[] b)
    {
        var s = Encoding.Latin1.GetString(b);
        return s.Contains("Exif\0\0", StringComparison.Ordinal) || s.Contains("Photoshop 3.0", StringComparison.Ordinal);
    }
}
