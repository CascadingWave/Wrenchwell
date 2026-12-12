using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Records;

/// <summary>PLT-24 exports with audit trail and PLT-41 complete organization export (round R2).</summary>
public sealed class ExportTests(TestDatabase fx)
{
    private Guid A => fx.Alpha.OrgId;

    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    private static JsonNode Json(byte[] bytes) => JsonNode.Parse(Encoding.UTF8.GetString(bytes))!;

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Every entry except manifest.json is listed in manifest.files with its SHA-256, and nothing else is listed.</summary>
    private static JsonObject AssertManifestHashes(Dictionary<string, byte[]> zip)
    {
        var manifest = Json(zip["manifest.json"]).AsObject();
        var files = manifest["files"]!.AsObject();
        Assert.Equal(zip.Keys.Where(k => k != "manifest.json").Order(StringComparer.Ordinal), files.Select(f => f.Key).Order(StringComparer.Ordinal));
        foreach (var (name, hash) in files)
        {
            Assert.Equal(Sha(zip[name]), (string?)hash);
        }

        return manifest;
    }

    private Task<string> PasswordVerifierAsync(Guid org, Guid userId) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT password_verifier FROM app.credential WHERE user_id = @u", ("u", userId)));

    // ---------------------------------------------------------------- PLT-24

    /// <summary>
    /// PLT-24 AC1 + AC4: a single-record export of a user holds record.json (no password verifier), audit-trail.json
    /// with the create event, retention.json, readable.html and manifest.json whose files map lists the SHA-256 of each
    /// entry and quotes the chain verification result (intact).
    /// </summary>
    [Fact]
    public async Task PLT24_AC1_AC4_GivenUserRecord_WhenExported_ThenZipHasRecordTrailRetentionReadableAndHashedManifest()
    {
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var id = await R2.ExportUserAsync(admin, fx.Alpha.TechId);
        var zip = await R2.DownloadExportAsync(admin, id);

        Assert.Equal(["audit-trail.json", "manifest.json", "readable.html", "record.json", "retention.json"], zip.Keys.Order(StringComparer.Ordinal).ToArray());
        var record = Json(zip["record.json"]).AsObject();
        Assert.Equal(fx.Alpha.TechId.ToString(), (string?)record["id"]);
        Assert.Equal("Theo Tech", (string?)record["full_name"]);
        if (record.ContainsKey("password_verifier")) Assert.Equal("[redacted]", (string?)record["password_verifier"]);
        var verifier = await PasswordVerifierAsync(A, fx.Alpha.TechId);
        Assert.False(string.IsNullOrEmpty(verifier));
        foreach (var (name, bytes) in zip)
        {
            Assert.DoesNotContain(verifier, Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        }

        var trail = Json(zip["audit-trail.json"]).AsArray();
        Assert.Contains(trail, e => (string?)e!["action"] == "user.invited" && (string?)e["entity_id"] == fx.Alpha.TechId.ToString());
        Assert.All(trail, e => Assert.Equal(fx.Alpha.TechId.ToString(), (string?)e!["entity_id"]));
        var retention = Json(zip["retention.json"]).AsArray();
        Assert.Equal(fx.Alpha.TechId.ToString(), (string?)Assert.Single(retention)!["record_id"]);
        Assert.Contains("Audit trail", Encoding.UTF8.GetString(zip["readable.html"]), StringComparison.Ordinal);

        var manifest = AssertManifestHashes(zip);
        Assert.Equal(id.ToString(), (string?)manifest["manifest_id"]);
        Assert.Equal(A.ToString(), (string?)manifest["organization_id"]);
        Assert.Equal("single_record", (string?)manifest["kind"]);
        Assert.Equal("Ada Admin", (string?)manifest["requested_by"]);
        Assert.Equal("intact", (string?)manifest["audit_chain"]!["result"]);
        // L-DD1 (Run 2 Round D ruling): the fixture organization has no closed business day yet, so the export recomputes the
        // chain (result intact, in the manifest) but no verification row exists to point at: verification_id is null, never
        // the empty id, and the export view says "not verified at export"
        Assert.Null(manifest["audit_chain"]!["verification_id"]?.GetValue<string?>());

        var view = await Ok(await admin.GetAsync($"/api/v1/exports/{id}"));
        Assert.Equal("not verified at export", (string?)view["chainResult"]); // L-DD1: no verification row before the first closed day
        Assert.Equal(1L, await fx.AsAppAsync(A, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE action = 'export.requested' AND entity_id = @id", ("id", id))));
    }

    [Fact] // PLT-24 AC2: a Technician (no records.export) gets 403 and a security.access_denied audit row is written
    public async Task PLT24_AC2_GivenTechnician_WhenExporting_Then403AndAccessDeniedAudited()
    {
        var tech = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.TechEmail);
        var before = await fx.AsAppAsync(A, c => Sql.ScalarAsync<long>(c, "SELECT coalesce(max(seq), 0) FROM audit.audit_event"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync("/api/v1/exports",
            new { kind = "single_record", entityType = "app_user", entityId = fx.Alpha.TechId, formats = new[] { "electronic" } }));

        var rows = await fx.AsAppAsync(A, c => Sql.RowsAsync(c, "SELECT actor_id, new_value->>'path', new_value->>'status' FROM audit.audit_event WHERE seq > @s AND action = 'security.access_denied'", ("s", before)));
        Assert.Equal($"{fx.Alpha.TechId}|/api/v1/exports|403", Assert.Single(rows));
        Assert.Equal(0L, await fx.AsAppAsync(A, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = 'export.requested'", ("s", before))));
    }

    // PLT-10 AC1: cross-tenant export refused
    [Fact] // PLT-24 AC3: exporting B's record as A returns 404 and creates no manifest (control: A's own record exports)
    public async Task PLT24_AC3_GivenOrgBRecordId_WhenOrgAExports_Then404AndNoManifest()
    {
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var manifests = await fx.AsAppAsync(A, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.export_manifest"));
        // B may hold its own exports of this record (other tests export it as B's admin); A's refused request must add none
        var bManifests = await fx.AsAppAsync(fx.Bravo.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.export_manifest"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await admin.PostAsync("/api/v1/exports",
            new { kind = "single_record", entityType = "app_user", entityId = fx.Bravo.TechId, formats = new[] { "readable", "electronic" } }));
        Assert.Equal(manifests, await fx.AsAppAsync(A, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.export_manifest")));
        Assert.Equal(bManifests, await fx.AsAppAsync(fx.Bravo.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.export_manifest")));
    }

    /// <summary>PLT-24 AC5: the hash check passes on the stored zip; after one entry is altered on disk (test file root) it reports the mismatch; restored, it passes again.</summary>
    [Fact]
    public async Task PLT24_AC5_GivenStoredExport_WhenAnEntryIsAlteredOnDisk_ThenVerifyReportsMismatch()
    {
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var id = await R2.ExportUserAsync(admin, fx.Alpha.TechId);
        var check = await Ok(await admin.PostAsync($"/api/v1/exports/{id}/verify", null));
        Assert.True((bool)check["passed"]!);
        Assert.Equal(4, (int)check["filesChecked"]!);

        var key = await fx.AsAppAsync(A, c => Sql.ScalarAsync<string>(c,
            "SELECT f.storage_key FROM app.file_object f JOIN audit.export_manifest m ON m.output_file_id = f.id WHERE m.id = @id", ("id", id)));
        var path = Path.Combine(TestEnvironment.FilesRoot, key.Replace('/', Path.DirectorySeparatorChar));
        Assert.StartsWith(TestEnvironment.QaScratch, path, StringComparison.OrdinalIgnoreCase);
        var original = await File.ReadAllBytesAsync(path);
        var tampered = await RewriteEntryAsync(original, "record.json", s => s.Replace("Theo Tech", "Theo Forged", StringComparison.Ordinal));
        await File.WriteAllBytesAsync(path, tampered);
        try
        {
            var bad = await Ok(await admin.PostAsync($"/api/v1/exports/{id}/verify", null));
            Assert.False((bool)bad["passed"]!);
            var mismatches = bad["mismatches"]!.AsArray().Select(m => (string)m!).ToList();
            Assert.Contains("record.json: hash differs", mismatches);
            Assert.Contains("The export file changed after it was produced.", mismatches);
            Assert.DoesNotContain(mismatches, m => m.StartsWith("audit-trail.json", StringComparison.Ordinal));
        }
        finally
        {
            await File.WriteAllBytesAsync(path, original);
        }

        Assert.True((bool)(await Ok(await admin.PostAsync($"/api/v1/exports/{id}/verify", null)))["passed"]!);
    }

    private static async Task<byte[]> RewriteEntryAsync(byte[] zip, string entryName, Func<string, string> change)
    {
        var entries = await R2.UnzipAsync(zip);
        var before = Encoding.UTF8.GetString(entries[entryName]);
        var after = change(before);
        Assert.NotEqual(before, after);
        entries[entryName] = Encoding.UTF8.GetBytes(after);
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries)
            {
                await using var s = archive.CreateEntry(name).Open();
                await s.WriteAsync(bytes);
            }
        }

        return ms.ToArray();
    }

    [Fact] // PLT-24 AC6: a record with only its create event still exports a non-empty audit trail (JSON and readable)
    public async Task PLT24_AC6_GivenRecordWithOnlyCreateEvent_WhenExported_ThenAuditTrailNotEmpty()
    {
        var siteId = await fx.CreateSiteAsync(A, $"QA Export Site {Guid.NewGuid():N}", "QX");
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var res = await admin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "site", entityId = siteId, formats = new[] { "readable", "electronic" } });
        var id = Guid.Parse((string)(await Ok(res))["id"]!);
        var zip = await R2.DownloadExportAsync(admin, id);

        var trail = Json(zip["audit-trail.json"]).AsArray();
        var only = Assert.Single(trail);
        Assert.Equal("site.created", (string?)only!["action"]);
        Assert.Contains("site.created", Encoding.UTF8.GetString(zip["readable.html"]), StringComparison.Ordinal);
        AssertManifestHashes(zip);
    }

    // ---------------------------------------------------------------- PLT-41

    /// <summary>
    /// PLT-41 AC1 + AC3: POST /exports {tenant_full} queues a job; OrganizationJobs.RunQueuedAsync completes it. The
    /// manifest is completed, row_count equals the lines across data/*.jsonl, every file hash matches, no row contains
    /// organization B's id (control: A's id is present), and secrets are redacted.
    /// </summary>
    [Fact]
    public async Task PLT41_AC1_AC3_GivenCompleteExport_WhenJobRuns_ThenCountsAndHashesMatchAndNoOrgBRows()
    {
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var id = Guid.Parse((string)(await Ok(await admin.PostAsync("/api/v1/exports", new { kind = "tenant_full", formats = new[] { "electronic" } })))["id"]!);
        var queued = await Ok(await admin.GetAsync($"/api/v1/exports/{id}"));
        Assert.Null(queued["completedAt"]?.GetValue<string?>());
        Assert.Equal("queued", (string?)queued["jobStatus"]);

        await fx.Services.GetRequiredService<OrganizationJobs>().RunQueuedAsync(A, CancellationToken.None);

        var done = await Ok(await admin.GetAsync($"/api/v1/exports/{id}"));
        Assert.NotNull(done["completedAt"]?.GetValue<string?>());
        Assert.Equal("succeeded", (string?)done["jobStatus"]);
        Assert.Equal("not verified at export", (string?)done["chainResult"]); // L-DD1: no verification row before the first closed day

        var zip = await R2.DownloadExportAsync(admin, id);
        var manifest = AssertManifestHashes(zip);
        var data = zip.Where(e => e.Key.StartsWith("data/", StringComparison.Ordinal) && e.Key.EndsWith(".jsonl", StringComparison.Ordinal)).ToList();
        Assert.Contains(data, e => e.Key == "data/app.app_user.jsonl");
        Assert.Contains(data, e => e.Key == "data/audit.audit_event.jsonl");
        Assert.True(zip.ContainsKey("schema.json"));
        var lines = data.Sum(e => Encoding.UTF8.GetString(e.Value).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal((long)lines, (long)manifest["row_count"]!);
        Assert.Equal((long)lines, (long)done["rowCount"]!);

        var b = fx.Bravo.OrgId.ToString();
        var text = string.Concat(zip.Where(e => e.Key.EndsWith(".jsonl", StringComparison.Ordinal) || e.Key.EndsWith(".json", StringComparison.Ordinal)).Select(e => Encoding.UTF8.GetString(e.Value)));
        Assert.DoesNotContain(b, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(A.ToString(), text, StringComparison.OrdinalIgnoreCase); // control: the search is not blind
        foreach (var (_, bytes) in data)
        {
            foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var orgId = (string?)JsonNode.Parse(line)!["org_id"];
                Assert.True(orgId is null || orgId == A.ToString(), $"row of another organization: {orgId}");
            }
        }

        Assert.DoesNotContain(await PasswordVerifierAsync(A, fx.Alpha.TechId), text, StringComparison.Ordinal);
        Assert.Contains("\"password_verifier\":\"[redacted]\"", Encoding.UTF8.GetString(zip["data/app.credential.jsonl"]), StringComparison.Ordinal);
    }

    [Fact] // PLT-41 AC4: a Technician cannot request a complete export (403), nothing is queued
    public async Task PLT41_AC4_GivenTechnician_WhenRequestingCompleteExport_Then403()
    {
        var tech = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.TechEmail);
        var queued = await fx.AsAppAsync(A, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'tenant_full_export'"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync("/api/v1/exports", new { kind = "tenant_full", formats = new[] { "electronic" } }));
        Assert.Equal(queued, await fx.AsAppAsync(A, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'tenant_full_export'")));
    }
}
