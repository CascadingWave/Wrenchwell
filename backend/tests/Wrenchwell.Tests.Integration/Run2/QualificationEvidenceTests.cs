using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round B, C-03 (PLT-18): a qualification evidence file. Routes under /api/v1, the file is always the multipart form
/// field "file" (nothing about the file in a query string):
///   POST /users/{u}/qualifications/{q}/evidence          multipart file + rowVersion; attach or replace; 200 with the view (evidenceFile)
///   GET  /users/{u}/qualifications/{q}/evidence          the file as an attachment (nosniff, CSP sandbox, no-store); audited per download
///   POST /users/{u}/qualifications/{q}/evidence/remove   JSON { rowVersion }; clears the link only (the file_object row stays)
///   POST /users/{u}/qualifications and PUT /qualifications/{q} also accept multipart: field "data" (today's JSON) + optional "file".
/// A RequiresEvidence type is satisfied by a certificate number OR an evidence file. Evidence accepts PDF, PNG and JPEG only,
/// on top of the file service rules (size, magic bytes, quota). Nothing is stored or linked on any refusal.
/// New members are reached through HTTP only, so the project compiles today and these tests fail at run time.
/// </summary>
public sealed class QualificationEvidenceTests(TestDatabase fx)
{
    private const string NeedsEither = "This qualification type needs a certificate number or an evidence file.";

    private static byte[] PdfOfSize(int size, string marker)
    {
        var head = Encoding.ASCII.GetBytes($"%PDF-1.4\n% {marker}\n");
        var bytes = new byte[size];
        head.CopyTo(bytes, 0);
        for (var i = head.Length; i < size; i++) bytes[i] = (byte)('a' + (i % 26));
        return bytes;
    }

    private static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    private static string Rv(int v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private sealed record Setup(ApprovalOrg O, ApiClient Admin, Guid Type, Guid Person, Guid Qual);

    private static async Task<Guid> TypeAsync(ApiClient admin, string name, bool requiresEvidence) =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/qualification-types",
            new { name, issuerGuidance = "State licensing board", requiresExpiry = false, requiresEvidence })))["id"]!);

    private static object Body(Guid type, string? number) =>
        new { qualificationTypeId = type, certificateNumber = number, issuer = "State board", issuedOn = (DateOnly?)null, expiresOn = (DateOnly?)null, verified = false };

    /// <summary>An organization, a RequiresEvidence type, a person at the seeded site and one qualification with a certificate number.</summary>
    private async Task<Setup> SetupAsync(string key, string? number = "CERT-1")
    {
        var o = await R2.OrgAsync(fx, key);
        var admin = await fx.AdminAsync(o);
        var type = await TypeAsync(admin, "Gas safe " + Guid.NewGuid().ToString("N")[..6], requiresEvidence: true);
        var email = $"ev.{Guid.NewGuid():N}"[..20] + $"@{o.Org.Code}.test";
        var person = await fx.CreateUserAsync(o.Org.OrgId, "Eve Evidence", email, BaselineRoles.Technician, [o.Org.SiteId]);
        var q = number is null ? Guid.Empty : Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/users/{person}/qualifications", Body(type, number))))["id"]!);
        return new Setup(o, admin, type, person, q);
    }

    private static async Task<int> RowVersionAsync(ApiClient c, Guid q) => (int)(await R2.OkJsonAsync(await c.GetAsync($"/api/v1/qualifications/{q}")))["rowVersion"]!;

    private static string EvidenceUrl(Guid person, Guid q) => $"/api/v1/users/{person}/qualifications/{q}/evidence";

    private static async Task<HttpResponseMessage> AttachAsync(ApiClient c, Guid person, Guid q, int rowVersion, string name, string type, byte[] bytes) =>
        await c.PostAsync(EvidenceUrl(person, q), R5Records.Form(name, type, bytes, new Dictionary<string, string?> { ["rowVersion"] = Rv(rowVersion) }));

    private Task<long> FilesAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.file_object");

    private Task<long> AuditAsync(Guid org, string action, Guid q) => R6.AuditCountAsync(fx, org, action, q);

    private Task<string> AuditNewValueAsync(Guid org, string action, Guid q) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(new_value::text, '') || ' ' || coalesce(old_value::text, '') FROM audit.audit_event WHERE action = @a AND entity_id = @q ORDER BY seq DESC LIMIT 1",
            ("a", action), ("q", q)));

    private static Task<HttpResponseMessage> RemoveAsync(ApiClient c, Guid person, Guid q, int rowVersion) =>
        c.PostAsync(EvidenceUrl(person, q) + "/remove", new { rowVersion });

    [Fact] // C-03 AC1: a 1 MiB PDF is attached: 200 with evidenceFile { id, name, sizeBytes, uploadedAt }; one file_object row; audited with id, name, size and sha256, never the content
    public async Task C03_AC1_GivenQualification_WhenOneMiBPdfAttached_ThenViewShowsEvidenceFileAndAttachAudited()
    {
        var x = await SetupAsync("r2b-c03-ac1");
        var bytes = PdfOfSize(1024 * 1024, "evidence-marker-ac1");
        var files = await FilesAsync(x.O.Org.OrgId);

        var view = await R2.OkJsonAsync(await AttachAsync(x.Admin, x.Person, x.Qual, await RowVersionAsync(x.Admin, x.Qual), "gas-safe.pdf", "application/pdf", bytes));

        var ev = view["evidenceFile"]!.AsObject();
        Assert.Equal("gas-safe.pdf", (string?)ev["name"]);
        Assert.Equal(1024L * 1024L, (long)ev["sizeBytes"]!);
        Assert.NotNull(ev["uploadedAt"]);
        var fileId = Guid.Parse((string)ev["id"]!);
        Assert.Equal(files + 1, await FilesAsync(x.O.Org.OrgId));
        Assert.Equal(Sha(bytes), await fx.AsAppAsync(x.O.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT sha256 FROM app.file_object WHERE id = @id", ("id", fileId))));
        // the qualification read and the person's list both carry it
        Assert.Equal(fileId.ToString(), (string?)(await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/qualifications/{x.Qual}")))["evidenceFile"]?["id"]);
        var list = await R2.OkArrayAsync(await x.Admin.GetAsync($"/api/v1/users/{x.Person}/qualifications"));
        Assert.Equal(fileId.ToString(), (string?)list.Single(q => (string)q!["id"]! == x.Qual.ToString())!["evidenceFile"]?["id"]);

        Assert.Equal(1L, await AuditAsync(x.O.Org.OrgId, "identity.qualification.evidence_attached", x.Qual));
        var audit = await AuditNewValueAsync(x.O.Org.OrgId, "identity.qualification.evidence_attached", x.Qual);
        Assert.Contains(fileId.ToString(), audit, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("gas-safe.pdf", audit, StringComparison.Ordinal);
        Assert.Contains(Sha(bytes), audit, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1048576", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("evidence-marker-ac1", audit, StringComparison.Ordinal);
    }

    [Fact] // C-03 AC2: for a RequiresEvidence type a certificate number alone saves (JSON, as today); neither number nor file is 422 with the stated message and nothing is created
    public async Task C03_AC2_GivenRequiresEvidenceType_WhenNumberOrNeither_ThenNumberSavesAndNeitherRefused()
    {
        var x = await SetupAsync("r2b-c03-ac2", number: null);
        var withNumber = await R3.CreatedJsonAsync(await x.Admin.PostAsync($"/api/v1/users/{x.Person}/qualifications", Body(x.Type, "GS-778")));
        Assert.NotNull(withNumber["id"]);
        var saved = await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/qualifications/{withNumber["id"]}"));
        Assert.True(saved.ContainsKey("evidenceFile"), "the view carries evidenceFile");
        Assert.Null(saved["evidenceFile"]);

        var quals = await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", x.Person));
        var problem = await R4Assets.ProblemAsync(await x.Admin.PostAsync($"/api/v1/users/{x.Person}/qualifications", Body(x.Type, " ")), (HttpStatusCode)422);
        var errors = problem["errors"]!.AsObject();
        var field = errors.ContainsKey("evidence") ? "evidence" : "certificateNumber";
        Assert.Equal(NeedsEither, R5Records.FirstError(problem, field));
        // the same through multipart with no file
        var mp = await x.Admin.PostAsync($"/api/v1/users/{x.Person}/qualifications",
            R5Records.Form(null, null, null, new Dictionary<string, string?> { ["data"] = JsonSerializer.Serialize(Body(x.Type, null), JsonOpts) }));
        var mpProblem = await R4Assets.ProblemAsync(mp, (HttpStatusCode)422);
        Assert.Contains(NeedsEither, mpProblem["errors"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(quals, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", x.Person)));
    }

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    [Fact] // C-03 AC2: multipart create with a PDF and no certificate number succeeds for a RequiresEvidence type; the file is linked
    public async Task C03_AC2_GivenRequiresEvidenceType_WhenMultipartCreateWithFileAndNoNumber_ThenCreatedWithEvidence()
    {
        var x = await SetupAsync("r2b-c03-ac2", number: null);
        var files = await FilesAsync(x.O.Org.OrgId);
        var res = await x.Admin.PostAsync($"/api/v1/users/{x.Person}/qualifications",
            R5Records.Form("card.pdf", "application/pdf", R5Records.Pdf("card"), new Dictionary<string, string?> { ["data"] = JsonSerializer.Serialize(Body(x.Type, null), JsonOpts) }));
        var created = await R3.CreatedJsonAsync(res);
        var view = await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/qualifications/{created["id"]}"));
        Assert.Null((string?)view["certificateNumber"]);
        Assert.Equal("card.pdf", (string?)view["evidenceFile"]?["name"]);
        Assert.Equal(files + 1, await FilesAsync(x.O.Org.OrgId));
    }

    [Fact] // C-03 AC2: multipart update (PUT /qualifications/{q}, field data + file) clears the number and attaches a file in one save
    public async Task C03_AC2_GivenQualificationWithNumber_WhenMultipartUpdateWithFileAndNoNumber_ThenSavedWithEvidence()
    {
        var x = await SetupAsync("r2b-c03-ac2u");
        var rv = await RowVersionAsync(x.Admin, x.Qual);
        var data = new { qualificationTypeId = x.Type, certificateNumber = (string?)null, issuer = "State board", issuedOn = (DateOnly?)null, expiresOn = (DateOnly?)null, verified = false, rowVersion = rv };
        var res = await x.Admin.PutAsync($"/api/v1/qualifications/{x.Qual}",
            R5Records.Form("scan.png", "image/png", Png(), new Dictionary<string, string?> { ["data"] = JsonSerializer.Serialize(data, JsonOpts) }));
        var view = await R2.OkJsonAsync(res);
        Assert.Null((string?)view["certificateNumber"]);
        Assert.Equal("scan.png", (string?)view["evidenceFile"]?["name"]);
    }

    private static byte[] Png() => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0];

    public static readonly TheoryData<string, string, string, string> Refusals = new()
    {
        // why, file name, content type, kind of bytes
        { "text file (allowed by the general rule, not for evidence)", "notes.txt", "text/plain", "text" },
        { "csv file (allowed by the general rule, not for evidence)", "list.csv", "text/csv", "text" },
        { "PNG whose bytes are a PDF", "photo.png", "image/png", "pdf" },
        { "PDF whose bytes are not a PDF", "card.pdf", "application/pdf", "text" },
        { "JPEG whose bytes are not a JPEG", "card.jpg", "image/jpeg", "pdf" },
    };

    [Theory] // C-03 AC3: a type not allowed for evidence or bytes that do not match the type: 422 on field file; nothing stored or linked
    [MemberData(nameof(Refusals))]
    public async Task C03_AC3_GivenDisallowedOrMismatchedFile_WhenAttached_Then422AndNothingStored(string why, string name, string type, string kind)
    {
        var x = await SetupAsync("r2b-c03-ac3");
        byte[] bytes = kind == "pdf" ? R5Records.Pdf("not what it says") : Encoding.UTF8.GetBytes("plain words, " + why);
        var files = await FilesAsync(x.O.Org.OrgId);
        var problem = await R4Assets.ProblemAsync(await AttachAsync(x.Admin, x.Person, x.Qual, await RowVersionAsync(x.Admin, x.Qual), name, type, bytes), (HttpStatusCode)422);
        var message = R5Records.FirstError(problem, "file");
        if (type is "text/plain" or "text/csv")
        {
            Assert.Contains("PDF", message, StringComparison.Ordinal);
            Assert.Contains("PNG", message, StringComparison.Ordinal);
            Assert.Contains("JPEG", message, StringComparison.Ordinal);
        }

        Assert.Equal(files, await FilesAsync(x.O.Org.OrgId));
        Assert.Null((await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/qualifications/{x.Qual}")))["evidenceFile"]);
        Assert.Equal(0L, await AuditAsync(x.O.Org.OrgId, "identity.qualification.evidence_attached", x.Qual));
    }

    [Fact] // C-03 AC3: a file over file.max_bytes is 422 "The file is too large..."; an empty file and a missing file are 422; nothing stored
    public async Task C03_AC3_GivenOversizedEmptyOrMissingFile_WhenAttached_Then422AndNothingStored()
    {
        var x = await SetupAsync("r2b-c03-ac3");
        var max = await fx.RunAsync(x.O.Org.OrgId, async sp => (await sp.GetRequiredService<IFileService>().UploadRulesAsync()).MaxBytes);
        var files = await FilesAsync(x.O.Org.OrgId);
        var rv = await RowVersionAsync(x.Admin, x.Qual);
        var big = await R4Assets.ProblemAsync(await AttachAsync(x.Admin, x.Person, x.Qual, rv, "huge.pdf", "application/pdf", PdfOfSize((int)max + 1, "huge")), (HttpStatusCode)422);
        Assert.StartsWith("The file is too large", R5Records.FirstError(big, "file"));
        await R4Assets.ProblemAsync(await AttachAsync(x.Admin, x.Person, x.Qual, rv, "empty.pdf", "application/pdf", []), (HttpStatusCode)422);
        var none = await x.Admin.PostAsync(EvidenceUrl(x.Person, x.Qual), R5Records.Form(null, null, null, new Dictionary<string, string?> { ["rowVersion"] = Rv(rv) }));
        Assert.NotNull((await R4Assets.ProblemAsync(none, (HttpStatusCode)422))["errors"]!["file"]);
        Assert.Equal(files, await FilesAsync(x.O.Org.OrgId));
        Assert.Null((await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/qualifications/{x.Qual}")))["evidenceFile"]);
    }

    [Fact] // C-03 AC3: a stale row version is 412 and stores nothing
    public async Task C03_AC3_GivenStaleRowVersion_WhenAttached_Then412AndNothingStored()
    {
        var x = await SetupAsync("r2b-c03-ac3");
        var files = await FilesAsync(x.O.Org.OrgId);
        var rv = await RowVersionAsync(x.Admin, x.Qual);
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await AttachAsync(x.Admin, x.Person, x.Qual, rv + 5, "card.pdf", "application/pdf", R5Records.Pdf("stale")));
        Assert.Equal(files, await FilesAsync(x.O.Org.OrgId));
    }

    [Fact] // C-03 AC3: at the storage quota the attach gets the existing limit answer (429) and nothing is stored or linked
    public async Task C03_AC3_GivenTenantAtStorageQuota_WhenAttached_ThenLimitAnswerAndNothingStored()
    {
        var x = await SetupAsync("r2b-c03-quota");
        await fx.SuperExecAsync("""
            INSERT INTO platform.tenant_limit (org_id, id, limit_kind, limit_value, unit, effective_from, created_by, updated_by)
            VALUES (@o, uuidv7(), @k, 0, 'bytes', current_date - 1, @o, @o)
            """, ("o", x.O.Org.OrgId), ("k", LimitKinds.FileStorageBytes));
        var files = await FilesAsync(x.O.Org.OrgId);
        var p = await R3.ProblemAsync(HttpStatusCode.TooManyRequests, await AttachAsync(x.Admin, x.Person, x.Qual, await RowVersionAsync(x.Admin, x.Qual), "card.pdf", "application/pdf", R5Records.Pdf("quota")));
        Assert.Contains("storage quota", (string)p["detail"]!, StringComparison.Ordinal);
        Assert.Equal(files, await FilesAsync(x.O.Org.OrgId));
        Assert.Null((await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/qualifications/{x.Qual}")))["evidenceFile"]);
    }

    [Fact] // C-03 AC3: a multipart create whose file is refused creates no qualification and stores no file
    public async Task C03_AC3_GivenMultipartCreateWithRefusedFile_WhenSaved_Then422AndNoQualificationOrFile()
    {
        var x = await SetupAsync("r2b-c03-ac3", number: null);
        var quals = await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", x.Person));
        var files = await FilesAsync(x.O.Org.OrgId);
        var res = await x.Admin.PostAsync($"/api/v1/users/{x.Person}/qualifications",
            R5Records.Form("notes.txt", "text/plain", Encoding.UTF8.GetBytes("not evidence"), new Dictionary<string, string?> { ["data"] = JsonSerializer.Serialize(Body(x.Type, null), JsonOpts) }));
        Assert.NotNull((await R4Assets.ProblemAsync(res, (HttpStatusCode)422))["errors"]!["file"]);
        Assert.Equal(quals, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", x.Person)));
        Assert.Equal(files, await FilesAsync(x.O.Org.OrgId));
    }

    [Fact] // C-03 AC4: Qualifications.View gets the file; no Qualifications.View is 403; another organization is 404 (download, attach and remove); anonymous is 401
    public async Task C03_AC4_GivenEvidence_WhenViewerTechnicianOtherOrgOrAnonymousRequest_ThenFileOr403Or404Or401()
    {
        var x = await SetupAsync("r2b-c03-ac4");
        var bytes = R5Records.Pdf("secret evidence of org A");
        await R2.OkJsonAsync(await AttachAsync(x.Admin, x.Person, x.Qual, await RowVersionAsync(x.Admin, x.Qual), "a.pdf", "application/pdf", bytes));
        var url = EvidenceUrl(x.Person, x.Qual);

        // a planner (Qualifications.View at the person's site) gets the bytes
        var viewerEmail = $"view.{Guid.NewGuid():N}"[..20] + $"@{x.O.Org.Code}.test";
        await fx.CreateUserAsync(x.O.Org.OrgId, "Val Viewer", viewerEmail, BaselineRoles.Planner, [x.O.Org.SiteId]);
        var viewer = await fx.SessionAsync(x.O.Org.Code, viewerEmail);
        var got = await viewer.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, got.StatusCode);
        Assert.Equal(bytes, await got.Content.ReadAsByteArrayAsync());
        // ...but a planner cannot attach or remove (no Qualifications.Edit)
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await AttachAsync(viewer, x.Person, x.Qual, await RowVersionAsync(x.Admin, x.Qual), "b.pdf", "application/pdf", R5Records.Pdf("b")));

        // a technician (no Qualifications.View) is refused
        var tech = await fx.TechAsync(x.O);
        var denied = await tech.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.DoesNotContain("secret evidence", await denied.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // another organization: 404 like a never-existing id, for download, attach and remove; nothing changes in A
        var b = await R2.OrgAsync(fx, "r2b-c03-ac4b");
        var adminB = await fx.AdminAsync(b);
        var files = await FilesAsync(x.O.Org.OrgId);
        var cross = await adminB.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        Assert.DoesNotContain("secret evidence", await cross.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync(EvidenceUrl(x.Person, Ids.New()))).StatusCode);
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await AttachAsync(adminB, x.Person, x.Qual, 1, "hijack.pdf", "application/pdf", R5Records.Pdf("hijack")));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await RemoveAsync(adminB, x.Person, x.Qual, 1));
        Assert.Equal(files, await FilesAsync(x.O.Org.OrgId));
        Assert.Equal("a.pdf", (string?)(await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/qualifications/{x.Qual}")))["evidenceFile"]?["name"]);

        // a qualification addressed under the wrong person is 404
        Assert.Equal(HttpStatusCode.NotFound, (await x.Admin.GetAsync(EvidenceUrl(x.O.Org.TechId, x.Qual))).StatusCode);

        // anonymous: 401 on every evidence route
        var anon = new ApiClient(fx.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AttachAsync(anon, x.Person, x.Qual, 1, "c.pdf", "application/pdf", R5Records.Pdf("c"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RemoveAsync(anon, x.Person, x.Qual, 1)).StatusCode);
    }

    [Fact] // C-03 AC5: replacing F1 with F2 keeps the F1 file_object row, audits evidence_replaced with both ids, and the download returns F2
    public async Task C03_AC5_GivenEvidenceF1_WhenReplacedWithF2_ThenF1KeptAndDownloadReturnsF2()
    {
        var x = await SetupAsync("r2b-c03-ac5");
        var f1Bytes = R5Records.Pdf("first certificate scan");
        var f2Bytes = R5Records.Pdf("second certificate scan");
        var v1 = await R2.OkJsonAsync(await AttachAsync(x.Admin, x.Person, x.Qual, await RowVersionAsync(x.Admin, x.Qual), "first.pdf", "application/pdf", f1Bytes));
        var f1 = Guid.Parse((string)v1["evidenceFile"]!["id"]!);
        var v2 = await R2.OkJsonAsync(await AttachAsync(x.Admin, x.Person, x.Qual, (int)v1["rowVersion"]!, "second.pdf", "application/pdf", f2Bytes));
        var f2 = Guid.Parse((string)v2["evidenceFile"]!["id"]!);
        Assert.NotEqual(f1, f2);
        Assert.Equal("second.pdf", (string?)v2["evidenceFile"]!["name"]);

        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.file_object WHERE id = @id", ("id", f1)));
        Assert.Equal(1L, await AuditAsync(x.O.Org.OrgId, "identity.qualification.evidence_attached", x.Qual));
        Assert.Equal(1L, await AuditAsync(x.O.Org.OrgId, "identity.qualification.evidence_replaced", x.Qual));
        var audit = await AuditNewValueAsync(x.O.Org.OrgId, "identity.qualification.evidence_replaced", x.Qual);
        Assert.Contains(f1.ToString(), audit, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(f2.ToString(), audit, StringComparison.OrdinalIgnoreCase);

        var got = await x.Admin.GetAsync(EvidenceUrl(x.Person, x.Qual));
        Assert.Equal(HttpStatusCode.OK, got.StatusCode);
        Assert.Equal(f2Bytes, await got.Content.ReadAsByteArrayAsync());
    }

    [Fact] // C-03 download: attachment with nosniff, CSP "default-src 'none'; sandbox", Cache-Control private no-store; each download audited
    public async Task C03_Download_GivenEvidence_WhenDownloaded_ThenSafeHeadersAndEachDownloadAudited()
    {
        var x = await SetupAsync("r2b-c03-dl");
        await R2.OkJsonAsync(await AttachAsync(x.Admin, x.Person, x.Qual, await RowVersionAsync(x.Admin, x.Qual), "card.pdf", "application/pdf", R5Records.Pdf("download me")));
        for (var i = 1; i <= 2; i++)
        {
            var res = await x.Admin.GetAsync(EvidenceUrl(x.Person, x.Qual));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("attachment", res.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("default-src 'none'; sandbox", res.Headers.GetValues("Content-Security-Policy").Single());
            var cache = string.Join(",", res.Headers.GetValues("Cache-Control"));
            Assert.Contains("private", cache, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("no-store", cache, StringComparison.OrdinalIgnoreCase);
            Assert.Equal((long)i, await AuditAsync(x.O.Org.OrgId, "identity.qualification.evidence_downloaded", x.Qual));
        }

        // no evidence attached: 404
        var y = await SetupAsync("r2b-c03-dl");
        Assert.Equal(HttpStatusCode.NotFound, (await y.Admin.GetAsync(EvidenceUrl(y.Person, y.Qual))).StatusCode);
    }

    [Fact] // C-03 remove: clears the link only (the file_object row stays), audits evidence_removed; refused 422 when the type requires evidence and no certificate number is left
    public async Task C03_Remove_GivenEvidence_WhenRemoved_ThenLinkClearedFileKept_AndRefusedWhenNothingWouldRemain()
    {
        // with a certificate number left: removed
        var x = await SetupAsync("r2b-c03-rm");
        var v = await R2.OkJsonAsync(await AttachAsync(x.Admin, x.Person, x.Qual, await RowVersionAsync(x.Admin, x.Qual), "card.pdf", "application/pdf", R5Records.Pdf("remove me")));
        var fileId = Guid.Parse((string)v["evidenceFile"]!["id"]!);
        var removed = await R2.OkJsonAsync(await RemoveAsync(x.Admin, x.Person, x.Qual, (int)v["rowVersion"]!));
        Assert.Null(removed["evidenceFile"]);
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM app.file_object WHERE id = @id", ("id", fileId)));
        Assert.Equal(1L, await AuditAsync(x.O.Org.OrgId, "identity.qualification.evidence_removed", x.Qual));
        Assert.Equal(HttpStatusCode.NotFound, (await x.Admin.GetAsync(EvidenceUrl(x.Person, x.Qual))).StatusCode);

        // evidence is the only proof (created with a file, no number): remove is 422 and the link stays
        var created = await R3.CreatedJsonAsync(await x.Admin.PostAsync($"/api/v1/users/{x.Person}/qualifications",
            R5Records.Form("only.pdf", "application/pdf", R5Records.Pdf("only proof"), new Dictionary<string, string?> { ["data"] = JsonSerializer.Serialize(Body(x.Type, null), JsonOpts) })));
        var only = Guid.Parse((string)created["id"]!);
        await R4Assets.ProblemAsync(await RemoveAsync(x.Admin, x.Person, only, await RowVersionAsync(x.Admin, only)), (HttpStatusCode)422);
        Assert.Equal("only.pdf", (string?)(await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/qualifications/{only}")))["evidenceFile"]?["name"]);
        Assert.Equal(0L, await AuditAsync(x.O.Org.OrgId, "identity.qualification.evidence_removed", only));

        // DELETE stays refused by the delete guard (by design): the link stays
        var del = await x.Admin.SendAsync(HttpMethod.Delete, EvidenceUrl(x.Person, only), null);
        Assert.NotEqual(HttpStatusCode.OK, del.StatusCode);
        Assert.NotEqual(HttpStatusCode.NoContent, del.StatusCode);
        Assert.Equal("only.pdf", (string?)(await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/qualifications/{only}")))["evidenceFile"]?["name"]);
    }
}
