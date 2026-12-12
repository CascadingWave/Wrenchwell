using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Assets;

/// <summary>Documents with revision history (AST-19) and the file store behind IFileStore (A17). Round R5c.</summary>
public sealed class DocumentTests(TestDatabase fx)
{
    private static int FilesOnDisk(Guid org)
    {
        var dir = Path.Combine(TestEnvironment.FilesRoot, org.ToString());
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count() : 0;
    }

    private async Task<(ApprovalOrg O, ApiClient Admin, Guid Asset, Guid Manual)> SetupAsync(string key, string tag)
    {
        var o = await R2.OrgAsync(fx, key);
        var s = await fx.StructureAsync(o, " " + tag);
        var admin = await fx.AdminAsync(o);
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Pump " + tag, tag));
        return (o, admin, asset, await fx.CategoryAsync(o.Org.OrgId));
    }

    [Fact] // AST-19 S1: a PDF manual is stored with file hash, size, uploader and time; the bytes sit under the organization's key; one audit event
    public async Task AST19_S1_GivenAsset_WhenUserUploadsPdfManual_ThenStoredWithHashSizeUploaderTimeAndAudited()
    {
        var (o, admin, asset, manual) = await SetupAsync("doc-s1", "DOC-1");
        var bytes = R5Records.Pdf("pump manual rev 1");
        var created = await R3.CreatedJsonAsync(await R5Records.PostDocumentAsync(admin, asset, manual, "Pump manual", "pump-manual.pdf", "application/pdf", bytes, "As delivered"));
        var id = R4.Id(created);
        var rev = created["revisions"]!.AsArray().Single()!;
        Assert.Equal(1, (int)created["currentRevisionNo"]!);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), (string)rev["sha256"]!);
        Assert.Equal(bytes.Length, (long)rev["sizeBytes"]!);
        Assert.Equal("pump-manual.pdf", (string)rev["fileName"]!);
        Assert.Equal("Ada Admin", (string)rev["uploadedByName"]!);
        Assert.True((bool)rev["current"]!);
        Assert.True(DateTimeOffset.Parse((string)rev["uploadedAt"]!, System.Globalization.CultureInfo.InvariantCulture) > DateTimeOffset.UtcNow.AddMinutes(-5));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'document.added' AND entity_id = @id", ("id", id)));

        var key = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c,
            "SELECT f.storage_key FROM app.document_revision r JOIN app.file_object f ON f.org_id = r.org_id AND f.id = r.file_object_id WHERE r.document_id = @d", ("d", id)));
        Assert.StartsWith(o.Org.OrgId + "/", key);
        Assert.True(await fx.Services.GetRequiredService<IFileStore>().ExistsAsync(key));

        var listed = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets/{asset}/documents"));
        Assert.Contains(listed["items"]!.AsArray(), d => (string)d!["title"]! == "Pump manual");
        Assert.Contains("PDF", listed["rules"]!["extensions"]!.AsArray().Select(e => ((string)e!).TrimStart('.').ToUpperInvariant()));
    }

    [Fact] // AST-19 S2: a new revision becomes current; both revisions stay readable with their own bytes; never an overwrite; a stale version is refused
    public async Task AST19_S2_GivenDocument_WhenNewRevisionAdded_ThenBothReadableAndNewOneCurrent()
    {
        var (o, admin, asset, manual) = await SetupAsync("doc-s2", "DOC-2");
        var doc = await R5Records.AddDocumentAsync(admin, asset, manual, "Wiring drawing", "drawing rev 1");
        var id = R4.Id(doc);
        var revised = await R5Records.ReviseAsync(admin, id, (int)doc["rowVersion"]!, "drawing rev 2", "Terminal numbers corrected");
        Assert.Equal(2, (int)revised["currentRevisionNo"]!);
        var revs = revised["revisions"]!.AsArray();
        Assert.Equal(2, revs.Count);
        Assert.True((bool)revs.Single(r => (int)r!["revisionNo"]! == 2)!["current"]!);
        var first = revs.Single(r => (int)r!["revisionNo"]! == 1)!;
        Assert.False((bool)first["current"]!);
        Assert.NotNull(first["supersededAt"]);

        var one = await admin.GetAsync($"/api/v1/documents/{id}/revisions/1/file");
        var two = await admin.GetAsync($"/api/v1/documents/{id}/revisions/2/file");
        Assert.Equal(R5Records.Pdf("drawing rev 1"), await one.Content.ReadAsByteArrayAsync());
        Assert.Equal(R5Records.Pdf("drawing rev 2"), await two.Content.ReadAsByteArrayAsync());
        Assert.Equal(2L, await fx.CountAsync(o.Org.OrgId, "SELECT count(DISTINCT file_object_id) FROM app.document_revision WHERE document_id = @id", ("id", id)));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'document.revised' AND entity_id = @id", ("id", id)));

        // a stale row version is refused and stores nothing
        var files = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.file_object");
        var stale = await admin.PostAsync($"/api/v1/documents/{id}/revisions", R5Records.Form("x.pdf", "application/pdf", R5Records.Pdf("stale"),
            new Dictionary<string, string?> { ["rowVersion"] = ((int)doc["rowVersion"]!).ToString(System.Globalization.CultureInfo.InvariantCulture) }));
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, stale);
        Assert.Equal(files, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.file_object"));
    }

    public static readonly TheoryData<string, string, string, string> Malicious = new()
    {
        { "executable by type", "setup.exe", "application/x-msdownload", "This file type is not accepted" },
        { "executable disguised as PDF", "manual.pdf", "application/pdf", "Executable files are not accepted." },
        { "web page by type", "page.html", "text/html", "This file type is not accepted" },
        { "web page disguised as text", "notes.txt", "text/plain", "Web pages and markup files are not accepted." },
        { "extension does not match type", "manual.exe", "application/pdf", "This file type is not accepted" },
        { "PNG that is not a PNG", "photo.png", "image/png", "The file is not a PNG image." },
    };

    [Theory] // AST-19 S3 (negative): executables, web pages and mismatched files are refused with the reason, and nothing is stored (row or bytes)
    [MemberData(nameof(Malicious))]
    public async Task AST19_S3_GivenAllowList_WhenMaliciousFileUploaded_ThenRefusedWithReasonAndNothingStored(string why, string name, string type, string reason)
    {
        var (o, admin, asset, manual) = await SetupAsync("doc-s3", "D3-" + name);
        byte[] bytes = why.Contains("executable", StringComparison.Ordinal) ? [(byte)'M', (byte)'Z', 0x90, 0, 3, 0, 0, 0]
            : why.Contains("web page", StringComparison.Ordinal) ? Encoding.UTF8.GetBytes("<!DOCTYPE html><html><script>alert(1)</script></html>")
            : R5Records.Pdf("not what it says");
        var docs = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.document");
        var files = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.file_object");
        var onDisk = FilesOnDisk(o.Org.OrgId);

        var problem = await R5Records.ProblemAsync(await R5Records.PostDocumentAsync(admin, asset, manual, "Bad " + why, name, type, bytes), (HttpStatusCode)422);
        Assert.StartsWith(reason, R5Records.FirstError(problem, "file"));
        Assert.Equal(docs, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.document"));
        Assert.Equal(files, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.file_object"));
        Assert.Equal(onDisk, FilesOnDisk(o.Org.OrgId));
    }

    [Fact] // AST-19 S3 (negative): a file over the size limit (rule data file.max_bytes) is refused with the limit named and nothing is stored; an empty file too
    public async Task AST19_S3_GivenSizeLimit_WhenOversizedOrEmptyFileUploaded_ThenRefusedAndNothingStored()
    {
        var (o, admin, asset, manual) = await SetupAsync("doc-s3", "DOC-3B");
        var max = await fx.RunAsync(o.Org.OrgId, async sp => (await sp.GetRequiredService<IFileService>().UploadRulesAsync()).MaxBytes);
        var big = new byte[max + 1];
        Encoding.ASCII.GetBytes("%PDF-1.4\n").CopyTo(big, 0);
        var files = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.file_object");
        var onDisk = FilesOnDisk(o.Org.OrgId);
        var problem = await R5Records.ProblemAsync(await R5Records.PostDocumentAsync(admin, asset, manual, "Huge manual", "huge.pdf", "application/pdf", big), (HttpStatusCode)422);
        Assert.StartsWith("The file is too large. The limit is", R5Records.FirstError(problem, "file"));
        var empty = await R5Records.ProblemAsync(await R5Records.PostDocumentAsync(admin, asset, manual, "Empty manual", "empty.pdf", "application/pdf", []), (HttpStatusCode)422);
        Assert.Equal("The file is empty.", R5Records.FirstError(empty, "file"));
        var none = await R5Records.ProblemAsync(await admin.PostAsync($"/api/v1/assets/{asset}/documents", R5Records.Form(null, null, null,
            new Dictionary<string, string?> { ["title"] = "No file", ["categoryValueId"] = manual.ToString() })), (HttpStatusCode)422);
        Assert.Equal("Choose a file to upload.", R5Records.FirstError(none, "file"));
        Assert.Equal(files, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.file_object"));
        Assert.Equal(onDisk, FilesOnDisk(o.Org.OrgId));
    }

    [Fact] // fn-ast-documents: missing title or category is refused at the field before any bytes are stored; the file name is sanitised (no path, no markup characters)
    public async Task AST19_GivenAddDocument_WhenFieldsMissingOrNameHostile_ThenFieldErrorsAndSanitisedName()
    {
        var (o, admin, asset, manual) = await SetupAsync("doc-s3", "DOC-3C");
        var files = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.file_object");
        var problem = await R5Records.ProblemAsync(await admin.PostAsync($"/api/v1/assets/{asset}/documents",
            R5Records.Form("m.pdf", "application/pdf", R5Records.Pdf("x"), new Dictionary<string, string?> { ["title"] = "  " })), (HttpStatusCode)422);
        Assert.Equal("Title is required.", R5Records.FirstError(problem, "title"));
        Assert.Equal("Choose a category.", R5Records.FirstError(problem, "categoryValueId"));
        Assert.Equal(files, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.file_object"));

        var doc = await R3.CreatedJsonAsync(await R5Records.PostDocumentAsync(admin, asset, manual, "Hostile name", "..\\..\\evil<script>|.pdf", "application/pdf", R5Records.Pdf("y")));
        var name = (string)doc["revisions"]![0]!["fileName"]!;
        Assert.Equal("evilscript.pdf", name);
    }

    [Fact] // AST-19 S5: another organization's file URL is 404, identical to a never-existing one, with no file bytes; the owner's download is an attachment, nosniff, sandboxed
    public async Task AST19_S5_GivenOrgADocument_WhenOrgBRequestsFileUrl_Then404AndNoBytes()
    {
        var (_, admin, asset, manual) = await SetupAsync("doc-s5a", "DOC-5");
        var bytes = R5Records.Pdf("secret manual of A");
        var doc = await R3.CreatedJsonAsync(await R5Records.PostDocumentAsync(admin, asset, manual, "A's manual", "a.pdf", "application/pdf", bytes));
        var id = R4.Id(doc);

        var own = await admin.GetAsync($"/api/v1/documents/{id}/revisions/1/file");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal("attachment", own.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("nosniff", own.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("sandbox", own.Headers.GetValues("Content-Security-Policy").Single());

        var b = await R2.OrgAsync(fx, "doc-s5b");
        var adminB = await fx.AdminAsync(b);
        var cross = await adminB.GetAsync($"/api/v1/documents/{id}/revisions/1/file");
        var never = await adminB.GetAsync($"/api/v1/documents/{Ids.New()}/revisions/1/file");
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, never.StatusCode);
        var crossBody = await cross.Content.ReadAsByteArrayAsync();
        Assert.DoesNotContain("secret manual", Encoding.UTF8.GetString(crossBody), StringComparison.Ordinal);
        Assert.Equal(StripTrace(await never.Content.ReadAsStringAsync()), StripTrace(Encoding.UTF8.GetString(crossBody)));
    }

    [Fact] // AST-19 S6: no delete action exists for a document (no route, the database refuses a delete); archive keeps it readable and audited
    public async Task AST19_S6_GivenDocumentInRetention_WhenLookingForDelete_ThenNoneExistsAndArchiveKeepsItReadable()
    {
        var (o, admin, asset, manual) = await SetupAsync("doc-s6", "DOC-6");
        var doc = await R5Records.AddDocumentAsync(admin, asset, manual, "Procedure", "procedure");
        var id = R4.Id(doc);
        var del = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/documents/{id}", null);
        Assert.False(del.IsSuccessStatusCode);
        var delAsset = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/assets/{asset}/documents", null);
        Assert.False(delAsset.IsSuccessStatusCode);
        foreach (var table in new[] { "document_revision", "document" })
        {
            var col = table == "document" ? "id" : "document_id";
            var ex = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE {col} = @id", ("id", id)));
            Assert.Equal("WW002", ex.SqlState);
        }

        var fileId = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT file_object_id FROM app.document_revision WHERE document_id = @id", ("id", id)));
        Assert.Equal("WW002", (await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.file_object WHERE id = @id", ("id", fileId)))).SqlState);

        var refused = await R5Records.ProblemAsync(await admin.PostAsync($"/api/v1/documents/{id}/archive", new { reason = " ", rowVersion = (int)doc["rowVersion"]! }), (HttpStatusCode)422);
        Assert.Equal("Give a reason for archiving.", R5Records.FirstError(refused, "reason"));
        var archived = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/documents/{id}/archive", new { reason = "Superseded by the vendor's new procedure", rowVersion = (int)doc["rowVersion"]! }));
        Assert.Equal("archived", (string)archived["status"]!);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/documents/{id}/revisions/1/file")).StatusCode);
        Assert.Contains((await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets/{asset}/documents")))["items"]!.AsArray(), d => (string)d!["id"]! == id.ToString());
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'document.archived' AND entity_id = @id", ("id", id)));
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/documents/{id}/revisions",
            R5Records.Form("r.pdf", "application/pdf", R5Records.Pdf("after archive"), new Dictionary<string, string?> { ["rowVersion"] = ((int)archived["rowVersion"]!).ToString(System.Globalization.CultureInfo.InvariantCulture) })));
    }

    [Fact] // access: a technician (documents.view only) cannot add; a planner without the asset's site gets 404 for the list, the upload and the file
    public async Task AST19_GivenRolesAndSites_WhenNotPermitted_ThenRefusedWithoutDisclosure()
    {
        var (o, admin, asset, manual) = await SetupAsync("doc-acc", "DOC-7");
        var doc = R4.Id(await R5Records.AddDocumentAsync(admin, asset, manual, "Datasheet"));
        var tech = await fx.TechAsync(o);
        Assert.Single((await R2.OkJsonAsync(await tech.GetAsync($"/api/v1/assets/{asset}/documents")))["items"]!.AsArray());
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await R5Records.PostDocumentAsync(tech, asset, manual, "Tech upload", "t.pdf", "application/pdf", R5Records.Pdf("t")));

        var site2 = await fx.CreateSiteAsync(o.Org.OrgId, "Doc Depot", "DD7");
        await fx.PlannerAsync(o, "planner-docs@qa-doc-acc.test", [site2]);
        var planner = await fx.SessionAsync(o.Org.Code, "planner-docs@qa-doc-acc.test");
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await planner.GetAsync($"/api/v1/assets/{asset}/documents"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await planner.GetAsync($"/api/v1/documents/{doc}/revisions/1/file"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await R5Records.PostDocumentAsync(planner, asset, manual, "Other site", "p.pdf", "application/pdf", R5Records.Pdf("p")));
    }

    [Fact] // AST-25: adding and revising a document appear on the asset timeline
    public async Task AST19_AST25_GivenDocumentAddedAndRevised_WhenTimelineOpened_ThenBothEventsShown()
    {
        var (_, admin, asset, manual) = await SetupAsync("doc-tl", "DOC-8");
        var doc = await R5Records.AddDocumentAsync(admin, asset, manual, "Lubrication chart", "chart 1");
        await R5Records.ReviseAsync(admin, R4.Id(doc), (int)doc["rowVersion"]!, "chart 2", "Grease grade changed");
        var page = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/timeline/assets/{asset}?eventType=document"));
        var summaries = page["items"]!.AsArray().Select(i => (string)i!["summary"]!).ToList();
        Assert.Contains("Document Lubrication chart added", summaries);
        Assert.Contains("Document Lubrication chart revised to revision 2 (Grease grade changed)", summaries);
        Assert.DoesNotContain("document", page["notYetAvailableTypes"]!.AsArray().Select(t => (string)t!));
    }

    private static string StripTrace(string json)
    {
        var o = (JsonNode.Parse(json) as JsonObject)!;
        o.Remove("traceId");
        return o.ToJsonString();
    }
}
