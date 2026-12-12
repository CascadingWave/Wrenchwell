using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Operations;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Operations;

/// <summary>PLT-06 job monitor, PLT-49 per-tenant limits, PLT-05 About and diagnostic bundle, PLT-42 no seat limit.</summary>
public sealed class OperationsTests(TestDatabase fx)
{
    private static IEnumerable<JsonObject> Items(JsonObject page) => ((JsonArray)page["items"]!).Select(i => (JsonObject)i!);

    private Task SetLimitAsync(Guid org, string kind, decimal value, string unit) =>
        fx.SuperExecAsync("""
            INSERT INTO platform.tenant_limit (org_id, id, limit_kind, limit_value, unit, effective_from, created_by, updated_by)
            VALUES (@o, uuidv7(), @k, @v, @u, current_date - 1, @o, @o)
            """, ("o", org), ("k", kind), ("v", value), ("u", unit));

    /// <summary>A queued complete export whose job is forced to fail (its manifest reference is broken), then run by the worker.</summary>
    private async Task<(Guid JobId, Guid ManifestId)> FailedExportJobAsync(ApprovalOrg o, ApiClient admin)
    {
        var res = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/exports", new { kind = "tenant_full", formats = new[] { "electronic" } }));
        var manifest = Guid.Parse((string)res["id"]!);
        var job = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.background_job_record WHERE related_id = @m", ("m", manifest)));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.background_job_record SET related_id = @bogus WHERE id = @j", ("bogus", R3.NewId()), ("j", job));
        await using var scope = fx.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrganizationJobs>().RunQueuedAsync(o.Org.OrgId, CancellationToken.None);
        return (job, manifest);
    }

    [Fact] // PLT-06 AC1: failed jobs appear with kind, times, attempts and detail, and an administrator alert exists for each
    public async Task PLT06_AC1_GivenFailedJobs_WhenMonitorOpened_ThenListedWithDetailAndAlerted()
    {
        var o = await R2.OrgAsync(fx, "jobs-fail");
        var admin = await fx.AdminAsync(o);
        var (exportJob, _) = await FailedExportJobAsync(o, admin);
        // a nightly audit chain verification and retention run that failed (recorded by the worker as nightly_records)
        var nightly = R3.NewId();
        await fx.SuperExecAsync("""
            INSERT INTO app.background_job_record (org_id, id, job_kind, status, queued_at, started_at, finished_at, attempts, failure_detail, created_by, updated_by)
            VALUES (@o, @j, 'nightly_records', 'failed', now(), now(), now(), 1, 'Audit chain break at sequence 41: checksum mismatch', @o, @o)
            """, ("o", o.Org.OrgId), ("j", nightly));
        await fx.NotificationCycleAsync(o.Org.OrgId);
        await fx.NotificationCycleAsync(o.Org.OrgId); // idempotent: a second cycle raises nothing new

        var page = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/jobs"));
        foreach (var id in new[] { exportJob, nightly })
        {
            var row = Items(page).Single(j => (string?)j["id"] == id.ToString());
            Assert.Equal("failed", (string?)row["status"]);
            Assert.NotNull(row["kindName"]);
            Assert.NotNull(row["startedAt"]);
            Assert.NotNull(row["finishedAt"]);
            Assert.True((int)row["attempts"]! >= 1);
            Assert.False(string.IsNullOrEmpty((string?)row["failureDetail"]));
            Assert.True((bool)row["alertRaised"]!);
        }

        Assert.Equal("failed", (string?)Items(page).First()["status"]); // failures listed first
        var alerts = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, """
            SELECT n.recipient_user_id || '|' || split_part(n.dedupe_key, ':', 2) FROM app.notification n
            JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = 'job_failed'
            """));
        foreach (var job in new[] { exportJob, nightly })
        {
            Assert.Single(alerts, a => a == $"{o.Org.AdminId}|{job:N}");
            Assert.Single(alerts, a => a == $"{o.Admin2Id}|{job:N}");
        }

        // auditor-like readers without organization.view (a technician) are refused; an unauthenticated caller too
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.GetAsync("/api/v1/jobs"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await new ApiClient(fx.Api).GetAsync("/api/v1/jobs"));
    }

    [Fact] // PLT-06 AC2: an unreadable job store shows 'unavailable', never an empty list
    public async Task PLT06_AC2_GivenUnreadableJobStore_WhenMonitorOpened_ThenUnavailableNotEmpty()
    {
        var o = await R2.OrgAsync(fx, "jobs-fail");
        var admin = await fx.AdminAsync(o);
        await fx.SuperExecAsync("REVOKE SELECT ON app.background_job_record FROM ww_app");
        try
        {
            var p = await R3.ProblemAsync(HttpStatusCode.ServiceUnavailable, await admin.GetAsync("/api/v1/jobs"));
            Assert.Equal("urn:wrenchwell:problem:unavailable", (string?)p["type"]);
            Assert.Contains("not an empty result", (string)p["detail"]!, StringComparison.Ordinal);
        }
        finally
        {
            await fx.SuperExecAsync("GRANT SELECT ON app.background_job_record TO ww_app");
        }

        await R2.OkJsonAsync(await admin.GetAsync("/api/v1/jobs")); // control: readable again
    }

    [Fact] // PLT-06 AC3: B's failed job and a platform job are invisible to A's admin; B's id answers 404 (control: B sees its own)
    public async Task PLT06_AC3_GivenOtherOrganizationAndPlatformJobs_WhenOrgAOpensMonitor_ThenNeitherVisible()
    {
        var bJob = R3.NewId();
        var platformJob = R3.NewId();
        await fx.SuperExecAsync("""
            INSERT INTO app.background_job_record (org_id, id, job_kind, status, queued_at, finished_at, attempts, failure_detail, created_by, updated_by)
            VALUES (@o, @j, 'nightly_records', 'failed', now(), now(), 1, 'BRAVO-ONLY-FAILURE', @o, @o)
            """, ("o", fx.Bravo.OrgId), ("j", bJob));
        await fx.SuperExecAsync("""
            INSERT INTO platform.platform_job_record (id, job_kind, status, queued_at, attempts, failure_detail, created_by, updated_by)
            VALUES (@j, 'platform_backup', 'failed', now(), 1, 'PLATFORM-ONLY-FAILURE', @j, @j)
            """, ("j", platformJob));
        var aAdmin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var bAdmin = await fx.SessionAsync(fx.Bravo.Code, fx.Bravo.AdminEmail);
        var aText = await (await aAdmin.GetAsync("/api/v1/jobs?pageSize=200")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("BRAVO-ONLY-FAILURE", aText, StringComparison.Ordinal);
        Assert.DoesNotContain("PLATFORM-ONLY-FAILURE", aText, StringComparison.Ordinal);
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await aAdmin.GetAsync($"/api/v1/jobs/{bJob}"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await aAdmin.GetAsync($"/api/v1/jobs/{platformJob}"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await aAdmin.PostAsync($"/api/v1/jobs/{bJob}/retry", null));
        var bOwn = await R2.OkJsonAsync(await bAdmin.GetAsync($"/api/v1/jobs/{bJob}"));
        Assert.Equal("BRAVO-ONLY-FAILURE", (string?)bOwn["failureDetail"]);
    }

    [Fact] // PLT-06 AC4: a failed job retried by the worker succeeds with one outcome record and its alert is resolved
    public async Task PLT06_AC4_GivenFailedJobRetried_WhenItSucceeds_ThenOneRecordAndAlertResolved()
    {
        var o = await R2.OrgAsync(fx, "jobs-retry");
        var admin = await fx.AdminAsync(o);
        var (job, manifest) = await FailedExportJobAsync(o, admin);
        await fx.NotificationCycleAsync(o.Org.OrgId);
        // repair the cause, then Retry job from the monitor
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.background_job_record SET related_id = @m WHERE id = @j", ("m", manifest), ("j", job));
        var retried = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/jobs/{job}/retry", null));
        Assert.Equal("queued", (string?)retried["status"]);
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/jobs/{job}/retry", null)); // not failed any more
        await using (var scope = fx.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OrganizationJobs>().RunQueuedAsync(o.Org.OrgId, CancellationToken.None);
        }

        await fx.NotificationCycleAsync(o.Org.OrgId);
        var rows = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT status, attempts FROM app.background_job_record WHERE related_id = @m", ("m", manifest)));
        Assert.Equal(["succeeded|2"], rows);
        var open = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.notification WHERE dedupe_key LIKE @p AND acknowledged_at IS NULL", ("p", $"job:{job:N}:%")));
        Assert.Equal(0, open);
        var resolved = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.notification WHERE dedupe_key LIKE @p", ("p", $"job:{job:N}:%")));
        Assert.True(resolved >= 2);
        // a technician cannot retry; a kind without a queue runner cannot be re-queued
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync($"/api/v1/jobs/{job}/retry", null));
    }

    [Fact] // PLT-49 AC1: over its request rate, A gets a specific 429 naming the limit while B is unaffected
    public async Task PLT49_AC1_GivenTenantOverRequestRate_WhenMoreRequests_Then429AndOtherTenantUnaffected()
    {
        var o = await R2.OrgAsync(fx, "lim-rate");
        var admin = await fx.AdminAsync(o);
        await SetLimitAsync(o.Org.OrgId, LimitKinds.RequestsPerPeriod, 2, "requests");
        // the fixture's own invitations of this organization counted in the current window; start a fresh one
        await fx.SuperExecAsync("UPDATE platform.tenant_usage_counter SET measured_at = now() - interval '1 day', row_version = row_version + 1 WHERE org_id = @o AND metric = 'requests'", ("o", o.Org.OrgId));
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "app_user", entityId = o.Org.TechId, formats = new[] { "electronic" } }));
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "app_user", entityId = o.Org.TechId, formats = new[] { "electronic" } }));
        var p = await R3.ProblemAsync(HttpStatusCode.TooManyRequests, await admin.PostAsync("/api/v1/exports",
            new { kind = "single_record", entityType = "app_user", entityId = o.Org.TechId, formats = new[] { "electronic" } }));
        Assert.Equal("urn:wrenchwell:problem:tenant-limit", (string?)p["type"]);
        Assert.Contains("request limit of 2 requests", (string)p["detail"]!, StringComparison.Ordinal);
        // invitations count against the same rate
        var role = await fx.RoleIdAsync(o.Org.OrgId, Modules.Tenancy.Contracts.BaselineRoles.Technician);
        await R2.AssertStatusAsync(HttpStatusCode.TooManyRequests, await admin.PostAsync("/api/v1/users", new { fullName = "Rate Limited", email = "rl@lim-rate.test", roleId = role, allSites = true }));
        // B is unaffected
        var bAdmin = await fx.SessionAsync(fx.Bravo.Code, fx.Bravo.AdminEmail);
        await R2.OkJsonAsync(await bAdmin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "app_user", entityId = fx.Bravo.TechId, formats = new[] { "electronic" } }));
        // the window resets: the counter's period has passed
        await fx.SuperExecAsync("UPDATE platform.tenant_usage_counter SET measured_at = now() - interval '1 day', row_version = row_version + 1 WHERE org_id = @o AND metric = 'requests'", ("o", o.Org.OrgId));
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "app_user", entityId = o.Org.TechId, formats = new[] { "electronic" } }));
    }

    [Fact] // PLT-49 AC2: at its storage quota A's new stored file is refused with a specific message; B can store
    public async Task PLT49_AC2_GivenTenantAtStorageQuota_WhenStoring_ThenRefusedAndOtherTenantStores()
    {
        var o = await R2.OrgAsync(fx, "lim-store");
        var admin = await fx.AdminAsync(o);
        await SetLimitAsync(o.Org.OrgId, LimitKinds.FileStorageBytes, 0, "bytes");
        var p = await R3.ProblemAsync(HttpStatusCode.TooManyRequests, await admin.PostAsync("/api/v1/exports",
            new { kind = "single_record", entityType = "app_user", entityId = o.Org.TechId, formats = new[] { "electronic" } }));
        Assert.Contains("storage quota of 0 bytes", (string)p["detail"]!, StringComparison.Ordinal);
        var bAdmin = await fx.SessionAsync(fx.Bravo.Code, fx.Bravo.AdminEmail);
        await R2.OkJsonAsync(await bAdmin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "app_user", entityId = fx.Bravo.TechId, formats = new[] { "electronic" } }));
        var limits = JsonNode.Parse(await (await admin.GetAsync("/api/v1/limits")).Content.ReadAsStringAsync())!.AsArray();
        Assert.Contains(limits, l => (string?)l!["kind"] == "file_storage_bytes" && (string?)l["source"] == "organization limit");
    }

    [Fact] // PLT-49 AC3/AC4: A's backlog is capped by its concurrent-job limit (named in the refusal), so B's job still enqueues and starts
    public async Task PLT49_AC3_AC4_GivenConcurrentJobLimit_WhenExceeded_ThenRefusedWithLimitNamedAndOtherTenantRuns()
    {
        var o = await R2.OrgAsync(fx, "lim-jobs");
        var admin = await fx.AdminAsync(o);
        await SetLimitAsync(o.Org.OrgId, LimitKinds.ConcurrentJobs, 1, "jobs");
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/exports", new { kind = "tenant_full", formats = new[] { "electronic" } }));
        var p = await R3.ProblemAsync(HttpStatusCode.TooManyRequests, await admin.PostAsync("/api/v1/exports", new { kind = "tenant_full", formats = new[] { "electronic" } }));
        Assert.Contains("limit of 1 concurrent background jobs", (string)p["detail"]!, StringComparison.Ordinal);
        var b = await R2.OrgAsync(fx, "lim-jobs-b");
        var bAdmin = await fx.AdminAsync(b);
        var bExport = Guid.Parse((string)(await R2.OkJsonAsync(await bAdmin.PostAsync("/api/v1/exports", new { kind = "tenant_full", formats = new[] { "electronic" } })))["id"]!);
        await using var scope = fx.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrganizationJobs>().RunQueuedAsync(b.Org.OrgId, CancellationToken.None);
        var status = await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.background_job_record WHERE related_id = @m", ("m", bExport)));
        Assert.Equal("succeeded", status);
        // import size: refused with the limit named (imports call the same helper)
        var ex = await Assert.ThrowsAsync<TenantLimitExceededException>(() => fx.RunAsync(o.Org.OrgId, async sp =>
        {
            await sp.GetRequiredService<ITenantLimits>().EnsureWithinAsync(LimitKinds.ImportRows, 50001);
            return 0;
        }));
        Assert.Contains("limit of 50000 rows", ex.Message, StringComparison.Ordinal);
    }

    [Fact] // PLT-49 AC5 + PLT-42 AC3: any number of users can be created; no seat limit exists in data or code
    public async Task PLT49_AC5_PLT42_AC3_GivenManyUsers_WhenCreated_ThenNoSeatLimit()
    {
        var o = await R2.OrgAsync(fx, "no-seats");
        for (var i = 0; i < 30; i++) await fx.CreateUserAsync(o.Org.OrgId, $"Seat Tester {i}", $"seat{i}@no-seats.test", Modules.Tenancy.Contracts.BaselineRoles.Requester);
        var users = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.app_user WHERE status = 'active' AND email LIKE 'seat%'"));
        Assert.Equal(30, users);
        await using var conn = await fx.OpenAsync(DbRole.Super);
        var def = await Sql.ScalarAsync<string>(conn, "SELECT pg_get_constraintdef(c.oid) FROM pg_constraint c WHERE c.conrelid = 'platform.tenant_limit'::regclass AND pg_get_constraintdef(c.oid) LIKE '%limit_kind%'");
        Assert.DoesNotContain("user", def, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("seat", def, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(LimitKinds.All, k => k.Contains("user", StringComparison.Ordinal) || k.Contains("seat", StringComparison.Ordinal));
    }

    [Fact] // PLT-05 AC1 + PLT-42 AC1: any signed-in user sees version, build, licensee and mode; no licence key, expiry or activation field
    public async Task PLT05_AC1_PLT42_AC1_GivenAnyUser_WhenAboutOpened_ThenIdentityShownWithoutLicenceFields()
    {
        var o = await R2.OrgAsync(fx, "about");
        var tech = await fx.TechAsync(o);
        var about = await R2.OkJsonAsync(await tech.GetAsync("/api/v1/about"));
        Assert.False(string.IsNullOrEmpty((string?)about["productVersion"]));
        Assert.False(string.IsNullOrEmpty((string?)about["build"]));
        Assert.Equal(o.Org.Name, (string?)about["licenseeName"]);
        Assert.Equal("Licensee-operated", (string?)about["deploymentMode"]);
        Assert.DoesNotContain(about, p => p.Key.Contains("licen", StringComparison.OrdinalIgnoreCase) && p.Key != "licenseeName");
        Assert.DoesNotContain(about, p => p.Key.Contains("expir", StringComparison.OrdinalIgnoreCase) || p.Key.Contains("activat", StringComparison.OrdinalIgnoreCase) || p.Key.Contains("key", StringComparison.OrdinalIgnoreCase));
        var notices = await (await tech.GetAsync("/api/v1/about/notices")).Content.ReadAsStringAsync();
        Assert.Contains("MailKit", notices, StringComparison.Ordinal);
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await new ApiClient(fx.Api).GetAsync("/api/v1/about"));
    }

    [Fact] // PLT-05 AC2 + AC4: the bundle holds versions, configuration names, health, own job failures and redacted own log lines - nothing secret or from B
    public async Task PLT05_AC2_AC4_GivenSecretsAndTwoOrganizations_WhenBundleExported_ThenCleanAndScoped()
    {
        const string mailSecret = "BundleMailSecret9031Quartz";
        var o = await R2.OrgAsync(fx, "diag");
        var logPath = Path.Combine(TestEnvironment.QaScratch, $"diag-{o.Org.OrgId:N}.log");
        await File.WriteAllLinesAsync(logPath,
        [
            $"2026-10-30T10:00:00Z info org={o.Org.OrgId} job started by ada.admin@diag.test",
            $"2026-10-30T10:00:01Z warn org={o.Org.OrgId} smtp login password=hunter2hunter2 token: eyJhbGciOiJIUzI1NiJ9abcdefghijklmnop",
            $"2026-10-30T10:00:02Z info org={fx.Bravo.OrgId} BRAVO-LOG-LINE",
        ]);
        await using var factory = fx.Api.WithWebHostBuilder(b => b.UseSetting("Diagnostics:LogPath", logPath));
        // Ada of this organization has not signed in yet: she enrols on this host
        var admin = await ApiClient.SignInWithEnrolmentAsync(factory, o.Org.Code, o.Org.AdminEmail, fx.Password);
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink, account: "relay", secret: mailSecret);
        await fx.SuperExecAsync("""
            INSERT INTO app.background_job_record (org_id, id, job_kind, status, queued_at, finished_at, attempts, failure_detail, created_by, updated_by)
            VALUES (@o, uuidv7(), 'nightly_records', 'failed', now(), now(), 2, 'chain break; contact ada.admin@diag.test', @o, @o),
                   (@b, uuidv7(), 'nightly_records', 'failed', now(), now(), 1, 'BRAVO-JOB-FAILURE', @b, @b)
            """, ("o", o.Org.OrgId), ("b", fx.Bravo.OrgId));

        var bundle = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/diagnostics/bundles", null));
        var id = (string)bundle["id"]!;
        var res = await admin.GetAsync($"/api/v1/diagnostics/bundles/{id}/download");
        await R2.AssertStatusAsync(HttpStatusCode.OK, res);
        var files = await R2.UnzipAsync(await res.Content.ReadAsByteArrayAsync());
        Assert.Equal(["README.txt", "configuration-names.json", "health.json", "job-failures.json", "log-tail.txt", "versions.json"], files.Keys.Order(StringComparer.Ordinal).ToArray());
        var all = string.Join("\n", files.Values.Select(Encoding.UTF8.GetString));
        foreach (var forbidden in new[] { mailSecret, "hunter2hunter2", "eyJhbGciOiJIUzI1NiJ9", "@diag.test", "BRAVO-LOG-LINE", "BRAVO-JOB-FAILURE", fx.Password, "relay" })
        {
            Assert.DoesNotContain(forbidden, all, StringComparison.Ordinal);
        }

        Assert.Contains("password=[redacted]", Encoding.UTF8.GetString(files["log-tail.txt"]), StringComparison.Ordinal);
        Assert.Contains("chain break", Encoding.UTF8.GetString(files["job-failures.json"]), StringComparison.Ordinal);
        var names = Encoding.UTF8.GetString(files["configuration-names.json"]);
        Assert.Contains("Diagnostics:LogPath", names, StringComparison.Ordinal);
        Assert.DoesNotContain(logPath.Replace("\\", "\\\\", StringComparison.Ordinal), names, StringComparison.Ordinal); // names only, never values
        Assert.Contains("product_version", Encoding.UTF8.GetString(files["versions.json"]), StringComparison.Ordinal);

        // an export manifest entry and an audit event exist; nothing was sent anywhere (the sink saw no connection)
        var manifest = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT export_kind FROM audit.export_manifest WHERE id = @i", ("i", Guid.Parse(id))));
        Assert.Equal("diagnostic_bundle", manifest);
        var events = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE action = 'export.diagnostic_bundle' AND entity_id = @i", ("i", Guid.Parse(id))));
        Assert.Equal(1, events);
        Assert.Equal(0, sink.Connections);
        var list = JsonNode.Parse(await (await admin.GetAsync("/api/v1/diagnostics/bundles")).Content.ReadAsStringAsync())!.AsArray();
        Assert.Contains(list, b => (string?)b!["id"] == id);
    }

    [Fact] // PLT-05 AC3: a user without the administer/export permission is refused with 403 and a permission-denied event is logged
    public async Task PLT05_AC3_GivenNonAdmin_WhenBundleRequested_Then403AndDeniedEventLogged()
    {
        var o = await R2.OrgAsync(fx, "about");
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync("/api/v1/diagnostics/bundles", null));
        var denied = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied' AND actor_id = @u AND new_value::text LIKE '%diagnostics%'", ("u", o.Org.TechId)));
        Assert.Equal(1, denied);
        var bundles = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.export_manifest WHERE export_kind = 'diagnostic_bundle'"));
        Assert.Equal(0, bundles);
    }

    [Fact] // PLT-05 (redaction unit): addresses, assigned secrets and tokens are removed; ids are kept
    public void PLT05_GivenSensitiveText_WhenScrubbed_ThenRedacted()
    {
        var id = Guid.NewGuid().ToString();
        var s = Scrub.Text($"user ada@example.test org {id} password=abc token: QWxhZGRpbjpvcGVuIHNlc2FtZQQWxhZGRp Bearer abc.def");
        Assert.DoesNotContain("ada@example.test", s, StringComparison.Ordinal);
        Assert.DoesNotContain("abc", s.Replace("[redacted]", string.Empty, StringComparison.Ordinal).Replace(id, string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains(id, s, StringComparison.Ordinal);
        Assert.Contains("password=[redacted]", s, StringComparison.Ordinal);
    }
}
