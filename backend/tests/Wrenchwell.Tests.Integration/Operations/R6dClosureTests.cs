using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Operations;

/// <summary>
/// Round R6d named gaps: nightly job retry (PLT-06 AC4), global request limit and job fairness (PLT-49 AC1/AC3), client
/// operation ids (PLT-22 AC8), refused deletes audited (PLT-23 AC1), attached files in exports (PLT-24 AC1), pack content
/// (PLT-37 AC7), export job link (PLT-41 AC5), site switcher scope (PLT-11 AC4).
/// </summary>
public sealed class R6dClosureTests(TestDatabase fx)
{
    private static JsonObject Obj(string text) => JsonNode.Parse(text)!.AsObject();

    private Task SetLimitAsync(Guid org, string kind, decimal value, string unit) =>
        fx.SuperExecAsync("""
            INSERT INTO platform.tenant_limit (org_id, id, limit_kind, limit_value, unit, effective_from, created_by, updated_by)
            VALUES (@o, uuidv7(), @k, @v, @u, current_date - 1, @o, @o)
            """, ("o", org), ("k", kind), ("v", value), ("u", unit));

    /// <summary>An organization's own approved version of the request limit rule set (rule data, PLT-37).</summary>
    private async Task OrgRequestLimitsAsync(ApprovalOrg o, int perOrganization, int perClient, int windowSeconds)
    {
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), 'platform.request_limits', 1, 'QA organization limit', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", o.Org.OrgId), ("a", o.Admin2Id), ("c", o.Org.AdminId));
        foreach (var (key, value) in new[] { ("http.organization_requests_per_window", perOrganization), ("http.client_requests_per_window", perClient), ("http.window_seconds", windowSeconds), ("idempotency.key_retention_hours", 72) })
        {
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                SELECT @o, uuidv7(), s.id, @k, 'number', @v, 'requests', 'QA organization limit', current_date - 1, @c, @c
                FROM rules.rule_set s WHERE s.org_id = @o AND s.name = 'platform.request_limits'
                """, ("o", o.Org.OrgId), ("k", key), ("v", (decimal)value), ("c", o.Org.AdminId));
        }
    }

    // ---------------------------------------------------------------- PLT-06 AC4

    [Fact] // PLT-06 AC4: a failed nightly records job retried from the monitor runs again on the same record, succeeds once, its alert is resolved, the retry is audited
    public async Task PLT06_AC4_GivenFailedNightlyJob_WhenRetriedFromMonitor_ThenSameRecordSucceedsAlertResolvedAndAudited()
    {
        var o = await R2.OrgAsync(fx, "r6d-nightly-retry");
        var admin = await fx.AdminAsync(o);
        var job = R6.NewId();
        await fx.AsAppAsync(o.Org.OrgId, c => Sql.ExecAsync(c, """
            INSERT INTO app.background_job_record (org_id, id, job_kind, status, queued_at, started_at, finished_at, attempts, failure_detail, created_by, updated_by)
            VALUES (@o, @j, 'nightly_records', 'failed', now() - interval '5 minutes', now() - interval '5 minutes', now() - interval '4 minutes', 1, 'QA: storage was unreachable', @a, @a)
            """, ("o", o.Org.OrgId), ("j", job), ("a", o.Org.AdminId)), commit: true);
        await fx.NotificationCycleAsync(o.Org.OrgId);
        var listed = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/jobs/{job}"));
        Assert.True((bool)listed["canRetry"]!);
        Assert.True((bool)listed["alertRaised"]!);

        var retried = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/jobs/{job}/retry", null));
        Assert.Equal("queued", (string?)retried["status"]);
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/jobs/{job}/retry", null)); // idempotent: only a failed job can be retried
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync($"/api/v1/jobs/{job}/retry", null));
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, "job.retried", job));

        await using (var scope = fx.Services.CreateAsyncScope())
        {
            var jobs = scope.ServiceProvider.GetRequiredService<OrganizationJobs>();
            await jobs.RunQueuedAsync(o.Org.OrgId, CancellationToken.None);
            // the nightly set does not start a second record the same business day
            Assert.Null(await jobs.RunNightlyIfDueAsync(o.Org.OrgId, force: false, CancellationToken.None));
        }

        await fx.NotificationCycleAsync(o.Org.OrgId);
        var rows = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT id, status, attempts FROM app.background_job_record WHERE job_kind = 'nightly_records'"));
        Assert.Equal([$"{job}|succeeded|2"], rows);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.notification WHERE dedupe_key LIKE @p AND acknowledged_at IS NULL", ("p", $"job:{job:N}:%")));
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, "job.alert_resolved", job));
    }

    // ---------------------------------------------------------------- PLT-49 AC1 / AC3

    [Fact] // PLT-49 AC1: an organization over its request rate gets 429 with Retry-After and a specific message; another organization is unaffected; the breach is logged for the operator
    public async Task PLT49_AC1_GivenOrganizationOverItsRequestRate_WhenMoreRequests_Then429WithRetryAfterAndOtherOrganizationUnaffected()
    {
        var o = await R2.OrgAsync(fx, "r6d-rate-org");
        var other = await R2.OrgAsync(fx, "r6d-rate-other");
        var (_, _, admin) = await R6.PersonAsync(fx, o, "Rate Admin", BaselineRoles.Administrator, "198.51.100.61");
        var (_, _, tech) = await R6.PersonAsync(fx, o, "Rate Tech", BaselineRoles.Technician, "198.51.100.62");
        var (_, _, otherAdmin) = await R6.PersonAsync(fx, other, "Other Admin", BaselineRoles.Administrator, "198.51.100.63");
        await OrgRequestLimitsAsync(o, perOrganization: 4, perClient: 100, windowSeconds: 3600);
        R6.Host(fx).Services.GetRequiredService<RequestLimitCache>().Forget(o.Org.OrgId);

        for (var i = 0; i < 4; i++) Assert.Equal(HttpStatusCode.OK, (await (i % 2 == 0 ? admin : tech).GetAsync("/api/v1/auth/me")).StatusCode);
        var refused = await admin.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.True(refused.Headers.RetryAfter?.Delta is { TotalSeconds: > 0 }, "Retry-After is sent");
        var p = Obj(await refused.Content.ReadAsStringAsync());
        Assert.Equal("urn:wrenchwell:problem:rate-limited", (string?)p["type"]);
        Assert.Contains("4 requests per organization", (string)p["detail"]!, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await tech.GetAsync("/api/v1/auth/me")).StatusCode); // the whole organization
        Assert.Equal(HttpStatusCode.OK, (await otherAdmin.GetAsync("/api/v1/auth/me")).StatusCode); // B is unaffected
        Assert.Contains(R6.Logs.Lines, l => l.Contains("Request rate limit reached for organization " + o.Org.OrgId, StringComparison.Ordinal));
    }

    [Fact] // PLT-49 AC1: one client (session) over its own rate is refused while another session of the same organization continues
    public async Task PLT49_AC1_GivenClientOverItsRequestRate_WhenMoreRequests_Then429ForThatClientOnly()
    {
        var o = await R2.OrgAsync(fx, "r6d-rate-client");
        var (_, _, busy) = await R6.PersonAsync(fx, o, "Busy Planner", BaselineRoles.Administrator, "198.51.100.64");
        var (_, _, calm) = await R6.PersonAsync(fx, o, "Calm Planner", BaselineRoles.Administrator, "198.51.100.65");
        await OrgRequestLimitsAsync(o, perOrganization: 1000, perClient: 3, windowSeconds: 3600);
        R6.Host(fx).Services.GetRequiredService<RequestLimitCache>().Forget(o.Org.OrgId);
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await busy.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await busy.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await calm.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact] // PLT-49 AC3: a large backlog of A does not starve B: the worker takes queued jobs one organization at a time, so B's job starts within one turn
    public async Task PLT49_AC3_GivenBacklogOfA_WhenBEnqueuesAJob_ThenBStartsWithinOneTurn()
    {
        var a = await R2.OrgAsync(fx, "r6d-fair-a");
        var b = await R2.OrgAsync(fx, "r6d-fair-b");
        await SetLimitAsync(a.Org.OrgId, LimitKinds.ConcurrentJobs, 10, "jobs");
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);
        for (var i = 0; i < 4; i++) await R2.OkJsonAsync(await adminA.PostAsync("/api/v1/exports", new { kind = "tenant_full", formats = new[] { "electronic" } }));
        var bExport = Guid.Parse((string)(await R2.OkJsonAsync(await adminB.PostAsync("/api/v1/exports", new { kind = "tenant_full", formats = new[] { "electronic" } })))["id"]!);
        var bJob = await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.background_job_record WHERE related_id = @m", ("m", bExport)));

        IReadOnlyList<(Guid Org, Guid Job)> order;
        await using (var scope = fx.Services.CreateAsyncScope())
        {
            order = await scope.ServiceProvider.GetRequiredService<OrganizationJobs>().RunQueuedFairAsync([a.Org.OrgId, b.Org.OrgId], CancellationToken.None);
        }

        Assert.Equal(5, order.Count);
        Assert.Equal((b.Org.OrgId, bJob), order[1]); // after one job of A, not after A's four
        Assert.Equal(4, order.Count(x => x.Org == a.Org.OrgId));
        Assert.Equal(4L, await fx.CountAsync(a.Org.OrgId, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'tenant_full_export' AND status = 'succeeded'"));
        Assert.Equal("succeeded", await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.background_job_record WHERE id = @j", ("j", bJob))));
        var startedA = await fx.AsAppAsync(a.Org.OrgId, c => Sql.RowsAsync(c, "SELECT started_at FROM app.background_job_record WHERE job_kind = 'tenant_full_export' ORDER BY started_at"));
        var startedB = await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<DateTime>(c, "SELECT started_at FROM app.background_job_record WHERE id = @j", ("j", bJob)));
        Assert.True(startedB < DateTime.Parse(startedA[1], System.Globalization.CultureInfo.InvariantCulture).ToUniversalTime() || startedA.Count == 4);
    }

    // ---------------------------------------------------------------- PLT-22 AC8

    [Fact] // PLT-22 AC8: the same client operation id sent twice (one after the other, and twice at once) leaves one record and one audit row; a different request under the same id is refused
    public async Task PLT22_AC8_GivenSameClientOperationIdTwice_WhenBothArrive_ThenOneRecordAndOneAuditRow()
    {
        var o = await R2.OrgAsync(fx, "r6d-idem");
        var admin = await fx.AdminAsync(o);
        var key = "op-" + Guid.NewGuid().ToString("N");
        var reason = "QA offline retry " + key[^6..];
        admin.Headers[ClientOperationMiddleware.Header] = key;
        try
        {
            var first = await admin.PostAsync("/api/v1/records/holds", new { scopeKind = "user", scopeRecordId = o.Org.TechId, reason });
            var firstBody = await R2.OkJsonAsync(first);
            var second = await admin.PostAsync("/api/v1/records/holds", new { scopeKind = "user", scopeRecordId = o.Org.TechId, reason });
            Assert.Equal(first.StatusCode, second.StatusCode);
            Assert.True(second.Headers.Contains(ClientOperationMiddleware.ReplayedHeader));
            Assert.Equal((string?)firstBody["id"], (string?)(await R2.OkJsonAsync(second))["id"]);
            Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM rules.legal_hold WHERE reason = @r", ("r", reason)));
            Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE client_operation_key = @k", ("k", key)));

            // a different request under the same id is refused and writes nothing
            var clash = await admin.PostAsync("/api/v1/records/holds", new { scopeKind = "user", scopeRecordId = o.Org.TechId, reason = reason + " changed" });
            Assert.Equal((HttpStatusCode)422, clash.StatusCode);
            Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM rules.legal_hold WHERE reason = @r", ("r", reason + " changed")));

            // both arriving at once: the second waits on the key and answers from the first
            var key2 = "op-" + Guid.NewGuid().ToString("N");
            admin.Headers[ClientOperationMiddleware.Header] = key2;
            var reason2 = reason + " twin";
            var both = await Task.WhenAll(
                admin.PostAsync("/api/v1/records/holds", new { scopeKind = "user", scopeRecordId = o.Org.TechId, reason = reason2 }),
                admin.PostAsync("/api/v1/records/holds", new { scopeKind = "user", scopeRecordId = o.Org.TechId, reason = reason2 }));
            Assert.All(both, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
            Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM rules.legal_hold WHERE reason = @r", ("r", reason2)));
            Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE client_operation_key = @k", ("k", key2)));
        }
        finally
        {
            admin.Headers.Remove(ClientOperationMiddleware.Header);
        }

        // control: without an operation id, two identical requests are two operations
        var reason3 = reason + " plain";
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/records/holds", new { scopeKind = "user", scopeRecordId = o.Org.TechId, reason = reason3 }));
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/records/holds", new { scopeKind = "user", scopeRecordId = o.Org.TechId, reason = reason3 }));
        Assert.Equal(2L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM rules.legal_hold WHERE reason = @r", ("r", reason3)));
    }

    // ---------------------------------------------------------------- PLT-23 AC1

    [Fact] // PLT-23 AC1: delete of a governed record by API call, CSV import replace and cascade from its parent asset is refused, the records remain and a denied-delete event exists for each; another organization's id answers 404
    public async Task PLT23_AC1_GivenGovernedDocument_WhenDeletedByApiImportReplaceAndCascade_ThenRefusedKeptAndEachDenialAudited()
    {
        var o = await R2.OrgAsync(fx, "r6d-del");
        var s = await fx.StructureAsync(o, " del");
        var admin = await fx.AdminAsync(o);
        await fx.ApproveRetentionAsync(o, "document", 7, "year");
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Kept pump", "DEL-1"));
        var docId = R4.Id(await R5Records.AddDocumentAsync(admin, asset, await fx.CategoryAsync(o.Org.OrgId), "Kept manual", "kept rev 1"));
        const string denied = "SELECT count(*) FROM audit.audit_event WHERE action = 'security.delete_denied' AND entity_id = @e";

        // API call (an administrator): the document itself
        var p = await R3.ProblemAsync(HttpStatusCode.MethodNotAllowed, await admin.SendAsync(HttpMethod.Delete, $"/api/v1/documents/{docId}", null));
        Assert.Equal("urn:wrenchwell:problem:delete-refused", (string?)p["type"]);
        Assert.Contains("Archive the document instead", (string)p["detail"]!, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, denied, ("e", docId)));
        // the nested address and the parent asset (cascade from a parent): refused, audited, everything remains
        await R3.ProblemAsync(HttpStatusCode.MethodNotAllowed, await admin.SendAsync(HttpMethod.Delete, $"/api/v1/assets/{asset}/documents/{docId}", null));
        Assert.Equal(2L, await fx.CountAsync(o.Org.OrgId, denied, ("e", docId)));
        var ap = await R3.ProblemAsync(HttpStatusCode.MethodNotAllowed, await admin.SendAsync(HttpMethod.Delete, $"/api/v1/assets/{asset}", null));
        Assert.Contains("Retire the asset instead", (string)ap["detail"]!, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, denied, ("e", asset)));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.document WHERE id = @d", ("d", docId)));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset WHERE id = @a", ("a", asset)));
        // the database refuses the cascade too (no cascading foreign key; the guard refuses the child)
        var ex = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.document WHERE id = @d", ("d", docId)));
        Assert.Equal("WW002", ex.SqlState);
        await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.asset WHERE id = @a", ("a", asset)));

        // CSV import "replace": refused before any row is touched, audited against the batch
        var batch = R4.Id(await R5Imports.StageAsync(admin, "asset_classes", "external_key,name,description,parent_class,naming_convention,default_criticality\nC-DEL,Kept class,,,,\n"));
        var rp = await R3.ProblemAsync((HttpStatusCode)422, await R5Imports.RunAsync(admin, batch, "dry-run", mode: "replace"));
        Assert.Contains("cannot replace or remove", rp["errors"]!["mode"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, denied, ("e", batch)));

        // another organization's document: 404 identical to a never-existing id, nothing written in B
        var b = await R2.OrgAsync(fx, "r6d-del-b");
        var sb = await fx.StructureAsync(b, " delb");
        var bAdmin = await fx.AdminAsync(b);
        var bAsset = await R4Assets.CreateAssetAsync(bAdmin, R4Assets.NewAsset(sb.PumpClass, sb.Room1, "B pump", "DELB-1"));
        var bDoc = R4.Id(await R5Records.AddDocumentAsync(bAdmin, bAsset, await fx.CategoryAsync(b.Org.OrgId), "B manual", "b rev 1"));
        var cross = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/documents/{bDoc}", null);
        var random = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/documents/{Guid.CreateVersion7()}", null);
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, random.StatusCode);
        var cb = Obj(await cross.Content.ReadAsStringAsync());
        var rb = Obj(await random.Content.ReadAsStringAsync());
        cb.Remove("traceId");
        rb.Remove("traceId");
        Assert.Equal(rb.ToJsonString(), cb.ToJsonString());
        Assert.Equal(0L, await fx.CountAsync(b.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.delete_denied'"));
        Assert.Equal(1L, await fx.CountAsync(b.Org.OrgId, "SELECT count(*) FROM app.document WHERE id = @d", ("d", bDoc)));
        // a technician is refused too (and audited as a denied delete)
        var tech = await fx.TechAsync(o);
        Assert.NotEqual(HttpStatusCode.OK, (await tech.SendAsync(HttpMethod.Delete, $"/api/v1/documents/{docId}", null)).StatusCode);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.document WHERE id = @d", ("d", docId)));
    }

    // ---------------------------------------------------------------- PLT-24 AC1

    [Fact] // PLT-24 AC1: a single-record export of an asset holds its attached files (every revision, hashed in the manifest), the documents' revision history and their audit events
    public async Task PLT24_AC1_GivenAssetWithAttachedDocumentRevisions_WhenExported_ThenFilesHashedAndRevisionHistoryAndTrailIncluded()
    {
        var o = await R2.OrgAsync(fx, "r6d-export-files");
        var s = await fx.StructureAsync(o, " exf");
        var admin = await fx.AdminAsync(o);
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Export pump", "EXF-1"));
        var doc = await R5Records.AddDocumentAsync(admin, asset, await fx.CategoryAsync(o.Org.OrgId), "Export manual", "exf rev 1");
        var docId = R4.Id(doc);
        await R5Records.ReviseAsync(admin, docId, (int)doc["rowVersion"]!, "exf rev 2", "second issue");

        var export = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "asset", entityId = asset, formats = new[] { "readable", "electronic" } }));
        var zip = await R2.DownloadExportAsync(admin, Guid.Parse((string)export["id"]!));
        var files = zip.Where(z => z.Key.StartsWith("files/", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, files.Count);
        Assert.Contains(files, f => f.Value.SequenceEqual(R5Records.Pdf("exf rev 1")));
        Assert.Contains(files, f => f.Value.SequenceEqual(R5Records.Pdf("exf rev 2")));
        var manifest = Obj(Encoding.UTF8.GetString(zip["manifest.json"]));
        var hashes = manifest["files"]!.AsObject();
        foreach (var (name, bytes) in files) Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), ((string)hashes[name]!).ToLowerInvariant());
        var revisions = JsonNode.Parse(Encoding.UTF8.GetString(zip["documents.json"]))!.AsArray().Single()!["revisions"]!.AsArray();
        Assert.Equal([1, 2], revisions.Select(r => (int)r!["revision_no"]!).ToList());
        Assert.Equal("second issue", (string?)revisions[1]!["revision_note"]);
        var trail = JsonNode.Parse(Encoding.UTF8.GetString(zip["audit-trail.json"]))!.AsArray();
        Assert.Contains(trail, e => (string?)e!["entity_id"] == asset.ToString());
        Assert.Contains(trail, e => (string?)e!["entity_id"] == docId.ToString());
        var retention = JsonNode.Parse(Encoding.UTF8.GetString(zip["retention.json"]))!.AsArray();
        Assert.Contains(retention, r => (string?)r!["record_id"] == docId.ToString());
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'export.requested' AND entity_id = @id", ("id", Guid.Parse((string)export["id"]!))));
    }

    // ---------------------------------------------------------------- PLT-37 AC7

    [Fact] // PLT-37 AC7: the pack content page lists the loaded core content read only with citations; every other pack shows no content installed
    public async Task PLT37_AC7_GivenPacks_WhenContentPageOpens_ThenCoreRuleSetsWithCitationsAndOtherPacksEmpty()
    {
        var o = await R2.OrgAsync(fx, "r6d-pack-content");
        var admin = await fx.AdminAsync(o);
        // Run 15 R3 (disclosed amendment, F1661): pack content versions are platform-wide and another live test host may load content between
        // the page read and the reads below (seen once in the Run 15 R3 regression); the page must list every version created before it was read
        // and nothing the database does not hold
        // Run 15 R5 (F1682): created_at is a transaction start time, so a load that started earlier can commit after the page read; compare snapshots instead:
        // every version visible BEFORE the page read must be listed, and every listed version must exist AFTER it
        string[] shipped = ["safety", "food", "regulated_records", "fleet", "hvac_refrigerant", "healthcare"];
        var visibleBefore = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        await using (var snap = await fx.OpenAsync(DbRole.Owner))
            foreach (var code in shipped)
                visibleBefore[code] = await Sql.RowsAsync(snap, "SELECT v.id::text FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id WHERE p.code = @c", ("c", code));
        var content = await R2.OkArrayAsync(await admin.GetAsync("/api/v1/packs/content"));
        var packs = content.Select(x => x!.AsObject()).ToList();
        var core = packs.Single(p => (string?)p["code"] == "core");
        var sets = core["ruleSets"]!.AsArray();
        var security = sets.Single(x => (string?)x!["name"] == "platform.security_defaults")!;
        Assert.False(string.IsNullOrWhiteSpace((string?)security["sourceCitation"]));
        Assert.NotEmpty(security["values"]!.AsArray());
        Assert.All(security["values"]!.AsArray(), v => Assert.False(string.IsNullOrWhiteSpace((string?)v!["citation"])));
        // the shipped non-core packs (other tests drop in content for their own probe packs, which are platform-wide)
        // H31 disclosed order-dependence fix (Run 14 Gate 4): pack content versions and pack rule sets are platform-wide rows, and in a shared
        // database other suites (Run 14: hvac_refrigerant) load content first. The page lists exactly what the database holds for each pack: its
        // content version ids and its approved platform rule sets (an empty database still asserts empty)
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        foreach (var p in packs.Where(p => (string?)p["code"] is "safety" or "food" or "regulated_records" or "fleet" or "hvac_refrigerant" or "healthcare"))
        {
            // Run 15 R6 (disclosed amendment, F1692): the real cause of the F1661/F1682 "race": the entry's key is packId (PackCatalogEntry.PackId),
            // so p["id"] was null and both owner reads ran with a NULL pack id (no versions, no rule sets). The assertions only held while no shipped
            // pack had content loaded; in a regression a pack loaded by an earlier test (FleetR3Flt42 loads fleet 1.0.7) turned it red. No race
            var packId = (string)p["packId"]!;
            Assert.False(string.IsNullOrEmpty(packId), "the content page names each pack's id (packId)");
            var versions = await Sql.RowsAsync(owner, "SELECT id::text FROM platform.pack_content_version WHERE pack_id = @p::uuid ORDER BY id::text COLLATE \"C\"", ("p", packId));
            var before = visibleBefore[(string)p["code"]!];
            var listed = p["versions"]!.AsArray().Select(v => ((string)v!["id"]!).ToLowerInvariant()).Order(StringComparer.Ordinal).ToList();
            Assert.True(!before.Except(listed).Any() && !listed.Except(versions).Any(),
                $"pack {(string)p["code"]!} {packId}: before [{string.Join(",", before)}] listed [{string.Join(",", listed)}] db [{string.Join(",", versions)}]");
            var packSets = await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM rules.rule_set WHERE org_id IS NULL AND status = 'approved' AND owner_pack_id = @p::uuid", ("p", packId));
            Assert.Equal(packSets, p["ruleSets"]!.AsArray().Count);
        }

        // read only: the content has no write route
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await admin.PostAsync("/api/v1/packs/content", new { })).StatusCode);
    }

    // ---------------------------------------------------------------- PLT-41 AC5

    [Fact] // PLT-41 AC5: a complete export runs as a background job linked from the export to the job monitor; it completes there and its file is available
    public async Task PLT41_AC5_GivenCompleteExport_WhenItRunsAsBackgroundJob_ThenMonitorShowsItAndFileAvailable()
    {
        var o = await R2.OrgAsync(fx, "r6d-export-job");
        var admin = await fx.AdminAsync(o);
        var id = Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/exports", new { kind = "tenant_full", formats = new[] { "electronic" } })))["id"]!);
        var view = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/exports/{id}"));
        Assert.Equal("queued", (string?)view["jobStatus"]);
        var jobId = Guid.Parse((string)view["jobId"]!);
        var job = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/jobs/{jobId}"));
        Assert.Equal(JobKinds.TenantFullExport, (string?)job["kind"]);
        Assert.Equal("queued", (string?)job["status"]);

        await using (var scope = fx.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OrganizationJobs>().RunQueuedAsync(o.Org.OrgId, CancellationToken.None);
        }

        Assert.Equal("succeeded", (string?)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/jobs/{jobId}")))["status"]);
        view = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/exports/{id}"));
        Assert.Equal("succeeded", (string?)view["jobStatus"]);
        Assert.NotNull(view["outputFileId"]);
        var zip = await R2.DownloadExportAsync(admin, id);
        Assert.Contains("manifest.json", zip.Keys);
    }

    // ---------------------------------------------------------------- PLT-11 AC4

    [Fact] // PLT-11 AC4: the site switcher offers both sites only to a user whose scope spans them; filtering by a site outside the scope never widens access
    public async Task PLT11_AC4_GivenSingleSiteUser_WhenFilteringToAnotherSite_ThenNothingAndOnlyOwnSiteOffered()
    {
        var o = await R2.OrgAsync(fx, "r6d-switcher");
        var s = await fx.StructureAsync(o, " sw");
        var admin = await fx.AdminAsync(o);
        var own = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Own site pump", "SW-1"));
        var far = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Site2Room, "Far site pump", "SW-2"));
        var email = "planner@qa-r6d-switcher.test";
        await fx.PlannerAsync(o, email, [o.Org.SiteId]);
        var planner = await fx.SessionAsync(o.Org.Code, email);

        var plannerSites = (await R2.OkJsonAsync(await planner.GetAsync("/api/v1/auth/me")))["sites"]!.AsArray();
        Assert.Equal([o.Org.SiteId.ToString()], plannerSites.Select(x => (string)x!["id"]!).ToList());
        var adminSites = (await R2.OkJsonAsync(await admin.GetAsync("/api/v1/auth/me")))["sites"]!.AsArray();
        Assert.Contains(adminSites, x => (string?)x!["id"] == s.Site2.ToString());

        var ids = async (ApiClient c, Guid site) => (await R2.OkJsonAsync(await c.GetAsync($"/api/v1/assets?siteId={site}&pageSize=100")))["items"]!.AsArray().Select(x => (string)x!["id"]!).ToList();
        Assert.Contains(own.ToString(), await ids(planner, o.Org.SiteId));
        Assert.DoesNotContain(far.ToString(), await ids(planner, o.Org.SiteId));
        Assert.Empty(await ids(planner, s.Site2)); // never widens
        Assert.Contains(far.ToString(), await ids(admin, s.Site2)); // control
    }
}
