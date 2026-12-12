using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Operator;

/// <summary>
/// PLT-46 (export request hook, operations register) and PLT-47 (offboarding: export, then keep or purge). The export is
/// produced and the purge executed by the application role under the organization's context (ExportService tenant_full,
/// RetentionService purge); the operator sees references, statuses and numbers only.
/// </summary>
public sealed class OffboardingTests(TestDatabase fx)
{
    private static readonly DateOnly LongAgo = new(2020, 1, 1);

    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    private Task<long> CountAsync(Guid org, string sql, params (string, object?)[] p) => fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, sql, p));

    private static async Task<JsonObject> ActAsync(OperatorSession op, Guid org, string path, object? extra = null)
    {
        var rv = await Ops.RowVersionAsync(op, org);
        var body = extra is null ? (object)new { reason = "QA " + path, rowVersion = rv } : extra;
        return await Ok(await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/{path}", body is IRowVersioned r ? r.With(rv) : body));
    }

    private interface IRowVersioned
    {
        object With(int rowVersion);
    }

    private sealed record Delivery(Guid ExportManifestId, string DeliveredTo) : IRowVersioned
    {
        public object With(int rowVersion) => new { exportManifestId = ExportManifestId, deliveredTo = DeliveredTo, rowVersion };
    }

    private sealed record Decision(string Choice, string Reason) : IRowVersioned
    {
        public object With(int rowVersion) => new { decision = Choice, reason = Reason, rowVersion };
    }

    [Fact] // PLT-46 hook: the operator REQUESTS a tenant export; it is produced under the tenant's context; the console gets status only, never contents
    public async Task PLT46_GivenOperator_WhenRequestingTenantExport_ThenProducedByTenantSideAndContentsNotShown()
    {
        var op = await fx.AdminAsync();
        var o = await R2.OrgAsync(fx, "op-export");
        var org = o.Org.OrgId;
        var status = await Ok(await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/exports", null));
        Assert.Equal("succeeded", (string?)status["jobStatus"]);
        Assert.NotNull(status["completedAt"]);
        Assert.Equal(["manifestId", "jobStatus", "requestedAt", "completedAt", "fileCount", "deliveredTo"], status.Select(p => p.Key).ToList());
        var manifestId = Guid.Parse((string)status["manifestId"]!);

        // produced under the organization's context: a tenant_full manifest with an output file and an export.requested audit event by the operator
        Assert.Equal("tenant_full|True", (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT export_kind, output_file_id IS NOT NULL FROM audit.export_manifest WHERE id = @m", ("m", manifestId))))[0]);
        Assert.Contains(await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT action, actor_kind FROM audit.audit_event WHERE entity_id = @m", ("m", manifestId))), r => r == "export.requested|operator");
        Assert.Single(await fx.ActionLogAsync("tenant.export_requested", org));

        // the operator cannot download it: the only download route is a staff route
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await op.Client.GetAsync($"/api/v1/exports/{manifestId}/download"));
        // a manifest the console did not request (or of another organization) is not found through the console
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await op.Client.GetAsync($"/api/v1/operator/tenants/{fx.Alpha.OrgId}/exports/{manifestId}"));
        var again = await Ok(await op.Client.GetAsync($"/api/v1/operator/tenants/{org}/exports/{manifestId}"));
        Assert.Equal("succeeded", (string?)again["jobStatus"]);
    }

    [Fact] // PLT-46: the operations register lists backups, restore tests and upgrades with outcome, checksum and the pre-upgrade backup; an upgrade without a good backup shows refused
    public async Task PLT46_GivenOperationsRecords_WhenRegisterRead_ThenKindScopeOutcomeChecksumShown()
    {
        var op = await fx.AdminAsync();
        await using (var conn = await fx.OpenAsync(DbRole.Operator))
        {
            var checksum = "9f2c" + new string('0', 56) + "41ab";
            await Sql.ExecAsync(conn, """
                INSERT INTO platform.backup_restore_record (id, org_id, kind, scope, started_at, finished_at, outcome, content_checksum, includes_files_and_audit, performed_by, created_by, updated_by)
                VALUES (uuidv7(), NULL, 'backup', 'installation', '2026-10-28 21:30Z', '2026-10-28 21:40Z', 'succeeded', @c, true, 'QA ops script', @a, @a),
                       (uuidv7(), NULL, 'backup', 'installation', '2026-10-01 21:30Z', '2026-10-01 21:35Z', 'failed', NULL, true, 'QA ops script', @a, @a),
                       (uuidv7(), @o, 'restore_test', 'organization', '2026-10-16 03:00Z', '2026-10-16 03:20Z', 'succeeded', @c, true, 'QA ops script', @a, @a)
                """, ("c", checksum), ("a", op.OperatorId), ("o", fx.Bravo.OrgId));
            await Sql.ExecAsync(conn, """
                INSERT INTO platform.upgrade_record (id, from_version, to_version, started_at, finished_at, backup_record_id, outcome, performed_by, created_by, updated_by)
                SELECT uuidv7(), '1.0.0', '1.0.1', '2026-10-28 22:00Z'::timestamptz, '2026-10-28 22:10Z'::timestamptz, id, 'succeeded', 'QA ops script', @a, @a FROM platform.backup_restore_record WHERE outcome = 'succeeded' AND kind = 'backup' AND performed_by = 'QA ops script'
                UNION ALL
                SELECT uuidv7(), '1.0.0', '1.0.1', '2026-10-02 22:00Z'::timestamptz, NULL::timestamptz, id, 'failed', 'QA ops script', @a, @a FROM platform.backup_restore_record WHERE outcome = 'failed' AND performed_by = 'QA ops script'
                """, ("a", op.OperatorId));
        }

        var page = await Ok(await op.Client.GetAsync("/api/v1/operator/operations"));
        var items = page["items"]!.AsArray().Where(i => (string?)i!["performedBy"] == "QA ops script").ToList();
        Assert.Equal(5, items.Count);
        Assert.Contains(items, i => (string?)i!["kind"] == "upgrade" && (string?)i["outcome"] == "succeeded" && ((string?)i["note"])!.Contains("pre-upgrade backup BK-", StringComparison.Ordinal));
        Assert.Contains(items, i => (string?)i!["kind"] == "upgrade" && (string?)i["outcome"] == "refused" && (string?)i["note"] == "No successful pre-upgrade backup");
        Assert.Contains(items, i => (string?)i!["kind"] == "restore_test" && (string?)i["outcome"] == "passed" && (string?)i["organizationName"] == fx.Bravo.Name);
        Assert.NotNull(page["lastPassedRestoreTest"]);
        var filtered = await Ok(await op.Client.GetAsync("/api/v1/operator/operations?kind=upgrade&outcome=refused"));
        Assert.All(filtered["items"]!.AsArray(), i => Assert.Equal("refused", (string?)i!["outcome"]));
        var orgOnly = await Ok(await op.Client.GetAsync($"/api/v1/operator/tenants/{fx.Bravo.OrgId}/backups"));
        Assert.All(orgOnly["items"]!.AsArray(), i => Assert.Equal(fx.Bravo.Name, (string?)i!["organizationName"]));
        Assert.NotEmpty(orgOnly["items"]!.AsArray());
    }

    /// <summary>
    /// PLT-47 AC1 + AC3: keep-or-purge is refused until the export is produced AND its delivery recorded; keep is the
    /// default and purges nothing (also after a worker cycle); mark offboarded closes the tenant read only.
    /// </summary>
    [Fact]
    public async Task PLT47_AC1_AC3_GivenOffboarding_WhenKeepOrPurgeBeforeDelivery_ThenRefusedAndKeepPurgesNothing()
    {
        var op = await fx.AdminAsync();
        var o = await R2.OrgAsync(fx, "op-keep");
        var org = o.Org.OrgId;
        var admin = await fx.AdminAsync(o);
        await R2.ExportUserAsync(admin, o.Org.TechId); // some exportable business data
        var manifestsBefore = await CountAsync(org, "SELECT count(*) FROM audit.export_manifest");
        var usersBefore = await CountAsync(org, "SELECT count(*) FROM app.app_user");

        var started = await ActAsync(op, org, "offboarding/start");
        Assert.Equal("offboarding", (string?)started["status"]);
        Assert.False((bool)started["offboarding"]!["canChooseKeepOrPurge"]!);
        // AC1: before any export
        var early = await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/offboarding/decision", new Decision("keep", "Contract ended").With(await Ops.RowVersionAsync(op, org)));
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Contains("export", (string?)(await ApiClient.JsonAsync(early))["detail"], StringComparison.OrdinalIgnoreCase);
        // delivery cannot be recorded for an export that was never requested here
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/offboarding/export-delivery",
            new Delivery(Guid.NewGuid(), "Customer IT by secure transfer").With(await Ops.RowVersionAsync(op, org))));

        var export = await Ok(await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/exports", null));
        var manifestId = Guid.Parse((string)export["manifestId"]!);
        // AC1: produced but delivery not recorded yet
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/offboarding/decision", new Decision("keep", "Contract ended").With(await Ops.RowVersionAsync(op, org))));
        await R2.AssertStatusAsync((HttpStatusCode)422, await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/offboarding/export-delivery", new Delivery(manifestId, " ").With(await Ops.RowVersionAsync(op, org))));
        var delivered = await ActAsync(op, org, "offboarding/export-delivery", new Delivery(manifestId, "Customer IT by secure transfer"));
        Assert.True((bool)delivered["offboarding"]!["canChooseKeepOrPurge"]!);
        Assert.Equal("Customer IT by secure transfer", await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT delivered_to FROM audit.export_manifest WHERE id = @m", ("m", manifestId))));

        // mark offboarded before the decision: refused
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/offboarding/complete", new { reason = "Done", rowVersion = await Ops.RowVersionAsync(op, org) }));
        await R2.AssertStatusAsync((HttpStatusCode)422, await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/offboarding/decision", new Decision("archive", "x").With(await Ops.RowVersionAsync(op, org))));
        var keep = await ActAsync(op, org, "offboarding/decision", new Decision("keep", "Contract keeps data for the retention period"));
        Assert.Equal("keep", (string?)keep["decision"]);
        Assert.Empty(keep["purges"]!.AsArray());
        // a second decision is refused
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/offboarding/decision", new Decision("purge", "Changed mind").With(await Ops.RowVersionAsync(op, org))));

        // AC3: time passes - the organization's queued jobs and its nightly records set (seal, verify, retention
        // eligibility) run; nothing is purged silently (the Worker's cycle skips an organization that is not active anyway)
        await using (var scope = fx.Services.CreateAsyncScope())
        {
            var jobs = scope.ServiceProvider.GetRequiredService<OrganizationJobs>();
            Assert.DoesNotContain(org, await jobs.ActiveOrganizationsAsync(default));
            await jobs.RunQueuedAsync(org, default);
            await jobs.RunNightlyIfDueAsync(org, force: true, default);
        }

        Assert.Equal(manifestsBefore + 1, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest"));
        Assert.Equal(usersBefore, await CountAsync(org, "SELECT count(*) FROM app.app_user"));
        Assert.Equal(0L, await CountAsync(org, "SELECT count(*) FROM rules.purge_record"));

        var done = await ActAsync(op, org, "offboarding/complete");
        Assert.Equal("offboarded", (string?)done["status"]);
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/reactivate", new { reason = "x", rowVersion = await Ops.RowVersionAsync(op, org) }));
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/exports", null));
        Assert.Equal(["offboard_started|QA offboarding/start||", $"export_delivered||{manifestId}|"], await fx.LifecycleAsync(org));
        Assert.Single(await fx.ActionLogAsync("tenant.offboarding_keep", org));
    }

    /// <summary>
    /// PLT-47 AC2 + AC4 (+ AC5): purge runs the organization's approved purge policy through the retention engine under
    /// the organization's context: the record under legal hold and the record inside retention are refused, the eligible
    /// one is purged with a purge record; the platform ledger keeps the purge record reference with no business content.
    /// </summary>
    [Fact]
    public async Task PLT47_AC2_AC4_GivenHeldAndRetainedRecords_WhenPurged_ThenRefusedRestPurgedLedgerKeepsReference()
    {
        var op = await fx.AdminAsync();
        var o = await R2.OrgAsync(fx, "op-purge");
        var org = o.Org.OrgId;
        await fx.ApproveRetentionAsync(o, RecordTypes.ExportManifest, 1, "day");
        var admin = await fx.AdminAsync(o);
        var approver = await fx.Admin2Async(o);
        var eligible = await R2.ExportUserAsync(admin, o.Org.TechId);
        var held = await R2.ExportUserAsync(admin, o.Org.TechId);
        var retained = await R2.ExportUserAsync(admin, o.Org.TechId);
        await fx.BackdateStampAsync(org, eligible, LongAgo);
        await fx.BackdateStampAsync(org, held, LongAgo);
        await Ok(await admin.PostAsync("/api/v1/records/holds", new { scopeKind = "record", scopeRecordId = held, reason = "QA litigation hold" }));
        var typeId = await fx.RecordTypeIdAsync(org, RecordTypes.ExportManifest);
        var policyId = Guid.Parse((string)(await Ok(await admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!);
        await Ok(await admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/preview", null));
        var rv = (int)(await Ok(await admin.GetAsync($"/api/v1/records/purge-policies/{policyId}")))["policy"]!["rowVersion"]!;
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await approver.PostAsync($"/api/v1/records/purge-policies/{policyId}/approve", new { rowVersion = rv }));

        await ActAsync(op, org, "offboarding/start");
        // AC5: while offboarding, the operator still cannot open the organization's records
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await op.Client.GetAsync("/api/v1/records/purge-policies"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await op.Client.GetAsync($"/api/v1/exports/{eligible}"));
        var export = await Ok(await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/exports", null));
        var exportId = Guid.Parse((string)export["manifestId"]!);
        await ActAsync(op, org, "offboarding/export-delivery", new Delivery(exportId, "Customer records officer"));

        var result = await ActAsync(op, org, "offboarding/decision", new Decision("purge", "Contract requires purge after export"));
        var purge = result["purges"]!.AsArray().Single()!;
        Assert.Equal(1L, (long)purge["recordsPurged"]!);
        Assert.Matches("^[0-9a-f]{64}$", (string)purge["manifestHash"]!);
        var purgeRecordId = Guid.Parse((string)purge["purgeRecordId"]!);

        Assert.Equal(0L, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest WHERE id = @id", ("id", eligible)));
        Assert.Equal(1L, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest WHERE id = @id", ("id", held))); // legal hold: refused
        Assert.Equal(1L, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest WHERE id = @id", ("id", retained))); // inside retention: refused
        Assert.Equal(1L, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest WHERE id = @id", ("id", exportId))); // the delivered export stays
        Assert.Equal($"1|{o.Admin2Id}", (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT records_purged, approved_by FROM rules.purge_record WHERE id = @id", ("id", purgeRecordId))))[0]);

        // AC4: the platform ledger holds the purge record reference and no tenant business content
        var ledger = await fx.LifecycleAsync(org);
        Assert.Contains($"purged|Contract requires purge after export||{purgeRecordId}", ledger);
        await using var conn = await fx.OpenAsync(DbRole.Operator);
        var rows = await Sql.RowsAsync(conn, "SELECT row_to_json(e)::text FROM platform.tenant_lifecycle_event e WHERE org_id = @o", ("o", org));
        foreach (var forbidden in new[] { o.Org.AdminEmail, o.Org.TechEmail, "Ada Admin", "Theo Tech", eligible.ToString(), held.ToString() })
        {
            Assert.DoesNotContain(rows, r => r.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }

        var log = await fx.ActionLogAsync("tenant.offboarding_purge", org);
        Assert.Contains(purgeRecordId.ToString(), Assert.Single(log));
    }

    [Fact] // PLT-47 negative: purge with no approved purge policy is refused and nothing is recorded; keep stays available
    public async Task PLT47_GivenNoApprovedPurgePolicy_WhenPurgeChosen_ThenRefusedNothingRecorded()
    {
        var op = await fx.AdminAsync();
        var o = await R2.OrgAsync(fx, "op-nopolicy");
        var org = o.Org.OrgId;
        await ActAsync(op, org, "offboarding/start");
        var export = await Ok(await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/exports", null));
        await ActAsync(op, org, "offboarding/export-delivery", new Delivery(Guid.Parse((string)export["manifestId"]!), "Customer IT"));
        var res = await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/offboarding/decision", new Decision("purge", "Purge please").With(await Ops.RowVersionAsync(op, org)));
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal(0L, await CountAsync(org, "SELECT count(*) FROM rules.purge_record"));
        Assert.DoesNotContain(await fx.LifecycleAsync(org), e => e.StartsWith("purged", StringComparison.Ordinal));
        Assert.Empty(await fx.ActionLogAsync("tenant.offboarding_purge", org));
        var keep = await ActAsync(op, org, "offboarding/decision", new Decision("keep", "Keep instead"));
        Assert.Equal("keep", (string?)keep["decision"]);
    }

    [Fact] // PLT-43 AC1 + limits: limits are editable by the operator and shown with storage use; invalid values refused
    public async Task PLT43_GivenLimits_WhenOperatorEdits_ThenStoredWithBreachAgainstStorage()
    {
        var op = await fx.AdminAsync();
        var org = fx.Bravo.OrgId;
        await op.Client.PostAsync($"/api/v1/operator/tenants/{org}/usage/refresh", null);
        await R2.AssertStatusAsync((HttpStatusCode)422, await op.Client.PutAsync($"/api/v1/operator/tenants/{org}/limits", new { limitKind = "seats", limitValue = 5, unit = "users" }));
        await R2.AssertStatusAsync((HttpStatusCode)422, await op.Client.PutAsync($"/api/v1/operator/tenants/{org}/limits", new { limitKind = "concurrent_jobs", limitValue = -1, unit = "jobs" }));
        await R2.AssertStatusAsync((HttpStatusCode)422, await op.Client.PutAsync($"/api/v1/operator/tenants/{org}/limits", new { limitKind = "concurrent_jobs", limitValue = 2, unit = "" }));
        var limits = await R2.OkArrayAsync(await op.Client.PutAsync($"/api/v1/operator/tenants/{org}/limits", new { limitKind = "file_storage_bytes", limitValue = 0, unit = "bytes" }));
        var storage = limits.Single(l => (string?)l!["limitKind"] == "file_storage_bytes")!;
        Assert.Equal(0m, (decimal)storage["limitValue"]!);
        Assert.NotNull(storage["currentUse"]);
        var jobs = limits.Single(l => (string?)l!["limitKind"] == "concurrent_jobs")!;
        Assert.Null(jobs["limitValue"]); // not set: no value invented
        Assert.Single(await fx.ActionLogAsync("tenant.limit_set", org));
        // cleanup (integrator, R3 merge): Bravo is a shared organization; a 0-byte storage quota left here made later
        // limit tests that use Bravo as the unaffected tenant fail depending on order
        await fx.SuperExecAsync("DELETE FROM platform.tenant_limit WHERE org_id = @o AND limit_kind = 'file_storage_bytes'", ("o", org));
    }
}
