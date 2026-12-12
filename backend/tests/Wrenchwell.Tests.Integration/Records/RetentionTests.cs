using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Records;

/// <summary>
/// PLT-23 retention, legal holds and purge (round R2). Each scenario uses its own throwaway organization with two
/// administrators, so policies, stamps and purges never disturb Alpha/Bravo or each other. Test setup back-dates
/// retention stamps as the database superuser with triggers off (R2.BackdateStampAsync); every assertion goes through
/// the API or as ww_app.
/// </summary>
public sealed class RetentionTests(TestDatabase fx)
{
    private static readonly DateOnly LongAgo = new(2020, 1, 1);

    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    private Task<long> CountAsync(Guid org, string sql, params (string, object?)[] p) => fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, sql, p));

    // ---------------------------------------------------------------- AC1 + AC2 (database)

    /// <summary>PLT-23 AC1/AC2: deleting governed records as ww_app is refused with WW002 and the rows remain (legal hold, stored file, stamped export manifest).</summary>
    [Theory]
    [InlineData("rules.legal_hold")]
    [InlineData("app.file_object")]
    [InlineData("audit.export_manifest")]
    public async Task PLT23_AC1_AC2_GivenGovernedRecord_WhenDeletedAsWwApp_ThenWW002AndRowRemains(string table)
    {
        var o = await R2.OrgAsync(fx, "ret-delete");
        var org = o.Org.OrgId;
        var ids = await DeleteProbeIdsAsync(o);
        var id = ids[table];

        var ex = await fx.AsAppAsync(org, c => Sql.RaisesAsync(c, $"DELETE FROM {table} WHERE id = @id", ("id", id)));
        Assert.Equal("WW002", ex.SqlState);
        Assert.Equal(1L, await CountAsync(org, $"SELECT count(*) FROM {table} WHERE id = @id", ("id", id)));
    }

    private static readonly SemaphoreSlim ProbeGate = new(1, 1);
    private static Dictionary<string, Guid>? _probeIds;

    private async Task<Dictionary<string, Guid>> DeleteProbeIdsAsync(ApprovalOrg o)
    {
        await ProbeGate.WaitAsync();
        try
        {
            if (_probeIds is not null) return _probeIds;
            var org = o.Org.OrgId;
            await fx.ApproveRetentionAsync(o, RecordTypes.ExportManifest, 1, "year");
            var admin = await fx.AdminAsync(o);
            var manifest = await R2.ExportUserAsync(admin, o.Org.TechId);
            Assert.NotNull(await fx.StampStatusAsync(org, manifest)); // the manifest is stamped (inside retention)
            var fileId = await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT output_file_id FROM audit.export_manifest WHERE id = @id", ("id", manifest)));
            var hold = await Ok(await admin.PostAsync("/api/v1/records/holds", new { scopeKind = "user", scopeRecordId = o.Org.TechId, reason = "QA delete probe" }));
            _probeIds = new Dictionary<string, Guid>
            {
                ["rules.legal_hold"] = Guid.Parse((string)hold["id"]!),
                ["app.file_object"] = fileId,
                ["audit.export_manifest"] = manifest,
            };
            return _probeIds;
        }
        finally
        {
            ProbeGate.Release();
        }
    }

    // ---------------------------------------------------------------- AC3

    [Fact] // PLT-23 AC3: a stamp whose retain_until has passed becomes eligible_kept after the eligibility run and the record is NOT deleted
    public async Task PLT23_AC3_GivenExpiredStamp_WhenEligibilityRuns_ThenEligibleKeptAndRecordStays()
    {
        var o = await R2.OrgAsync(fx, "ret-eligible");
        var org = o.Org.OrgId;
        await fx.ApproveRetentionAsync(o, RecordTypes.ExportManifest, 1, "day");
        var admin = await fx.AdminAsync(o);
        var expired = await R2.ExportUserAsync(admin, o.Org.TechId);
        var current = await R2.ExportUserAsync(admin, o.Org.TechId);
        Assert.Equal("running", await fx.StampStatusAsync(org, expired));
        Assert.Equal(1, await fx.BackdateStampAsync(org, expired, LongAgo));

        var run = await Ok(await admin.PostAsync("/api/v1/records/eligibility/run", null));
        Assert.True((int)run["eligible"]! >= 1);

        Assert.Equal("eligible_kept", await fx.StampStatusAsync(org, expired));
        Assert.Equal("running", await fx.StampStatusAsync(org, current)); // control: a stamp inside its period stays running
        Assert.Equal(1L, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest WHERE id = @id", ("id", expired)));
        var stamps = await Ok(await admin.GetAsync("/api/v1/records/stamps?status=eligible_kept"));
        Assert.Contains(stamps["items"]!.AsArray(), s => (string?)s!["recordId"] == expired.ToString());
    }

    // ---------------------------------------------------------------- AC4 + AC6 (purge workflow)

    /// <summary>
    /// PLT-23 AC6 with AC4: draft -> approve without preview refused -> preview counts and changes nothing -> creator
    /// approval refused (D34) -> second admin approves -> execute deletes only the eligible-kept, unheld export manifest
    /// and writes a purge_record (count, rule version, approver, 64-hex manifest hash) and a purge.executed audit event.
    /// The held manifest is excluded; its hold cannot be released by the person who placed it, another admin can (with a reason).
    /// </summary>
    [Fact]
    public async Task PLT23_AC4_AC6_GivenPurgeWorkflow_WhenExecuted_ThenOnlyEligibleUnheldPurgedWithRecordAndAudit()
    {
        var o = await R2.OrgAsync(fx, "ret-purge");
        var org = o.Org.OrgId;
        var policyVersion = await fx.ApproveRetentionAsync(o, RecordTypes.ExportManifest, 1, "day");
        Assert.NotEqual(Guid.Empty, policyVersion);
        var admin = await fx.AdminAsync(o);
        var approver = await fx.Admin2Async(o);
        var eligible = await R2.ExportUserAsync(admin, o.Org.TechId);
        var held = await R2.ExportUserAsync(admin, o.Org.TechId);
        var running = await R2.ExportUserAsync(admin, o.Org.TechId);
        await fx.BackdateStampAsync(org, eligible, LongAgo);
        await fx.BackdateStampAsync(org, held, LongAgo);
        var hold = await Ok(await admin.PostAsync("/api/v1/records/holds", new { scopeKind = "record", scopeRecordId = held, reason = "QA litigation hold" }));
        var holdId = Guid.Parse((string)hold["id"]!);
        Assert.Equal("eligible_kept", await fx.StampStatusAsync(org, eligible));
        Assert.Equal("held", await fx.StampStatusAsync(org, held));
        Assert.Equal("running", await fx.StampStatusAsync(org, running));

        var typeId = await fx.RecordTypeIdAsync(org, RecordTypes.ExportManifest);
        var policyId = Guid.Parse((string)(await Ok(await admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!);

        // approve before any preview: refused
        var draft = await Ok(await approver.GetAsync($"/api/v1/records/purge-policies/{policyId}"));
        Assert.Equal("draft", (string?)draft["policy"]!["status"]);
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await approver.PostAsync($"/api/v1/records/purge-policies/{policyId}/approve", new { rowVersion = (int)draft["policy"]!["rowVersion"]! }));

        // preview: counts, changes nothing
        var manifestsBefore = await CountAsync(org, "SELECT count(*) FROM audit.export_manifest");
        var preview = await Ok(await admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/preview", null));
        Assert.Equal(1, (int)preview["wouldPurge"]!);
        Assert.Equal(1, (int)preview["excludedByHold"]!);
        Assert.Equal(manifestsBefore, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest"));
        Assert.Equal("eligible_kept", await fx.StampStatusAsync(org, eligible));
        Assert.Equal(0L, await CountAsync(org, "SELECT count(*) FROM rules.purge_record"));

        // execute before approval: refused
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/execute", null));

        // creator cannot approve (D34); a second administrator can
        var previewed = await Ok(await admin.GetAsync($"/api/v1/records/purge-policies/{policyId}"));
        var rv = (int)previewed["policy"]!["rowVersion"]!;
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/approve", new { rowVersion = rv }));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await approver.PostAsync($"/api/v1/records/purge-policies/{policyId}/approve", new { rowVersion = rv }));

        var record = await Ok(await admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/execute", null));
        Assert.Equal(1L, (long)record["recordsPurged"]!);
        Assert.Equal(1, (int)record["ruleVersion"]!);
        Assert.Equal(R2.Admin2Name, (string?)record["approvedByName"]);
        Assert.Equal("Ada Admin", (string?)record["executedByName"]);
        var manifestHash = (string)record["manifestHash"]!;
        Assert.Matches("^[0-9a-f]{64}$", manifestHash);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(eligible.ToString()))), manifestHash);

        Assert.Equal(0L, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest WHERE id = @id", ("id", eligible)));
        Assert.Equal(1L, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest WHERE id = @id", ("id", held)));
        Assert.Equal(1L, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest WHERE id = @id", ("id", running)));
        Assert.Equal(manifestsBefore - 1, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest"));
        Assert.Equal("purged", await fx.StampStatusAsync(org, eligible));

        var recordId = Guid.Parse((string)record["id"]!);
        Assert.Equal($"1|{o.Admin2Id}", (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT records_purged, approved_by FROM rules.purge_record WHERE id = @id", ("id", recordId))))[0]);
        var audit = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT new_value::text FROM audit.audit_event WHERE action = 'purge.executed' AND entity_id = @id", ("id", recordId)));
        var auditValue = JsonNode.Parse(audit)!;
        Assert.Equal(1, (int)auditValue["records_purged"]!);
        Assert.Equal(manifestHash, (string?)auditValue["manifest_hash"]);

        // AC4: the hold is released only by another person, with a reason
        var holdView = await Ok(await admin.GetAsync($"/api/v1/records/holds/{holdId}"));
        var holdRv = (int)holdView["rowVersion"]!;
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await admin.PostAsync($"/api/v1/records/holds/{holdId}/release", new { reason = "Case closed", rowVersion = holdRv }));
        await R2.AssertStatusAsync((HttpStatusCode)422, await approver.PostAsync($"/api/v1/records/holds/{holdId}/release", new { reason = "  ", rowVersion = holdRv }));
        Assert.Equal("held", await fx.StampStatusAsync(org, held));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await approver.PostAsync($"/api/v1/records/holds/{holdId}/release", new { reason = "Case closed", rowVersion = holdRv }));
        var released = await Ok(await admin.GetAsync($"/api/v1/records/holds/{holdId}"));
        Assert.Equal(R2.Admin2Name, (string?)released["releasedByName"]);
        Assert.Equal("Case closed", (string?)released["releaseReason"]);
        Assert.Equal("eligible_kept", await fx.StampStatusAsync(org, held)); // released: back to eligible, still kept
        Assert.Equal(1L, await CountAsync(org, "SELECT count(*) FROM audit.export_manifest WHERE id = @id", ("id", held)));
    }

    // ---------------------------------------------------------------- AC5

    /// <summary>PLT-23 AC5: a stamp is never shortened - a shorter override after a longer one leaves retain_until unchanged (two policy versions), and the trigger refuses a direct shortening UPDATE (WW002).</summary>
    [Fact]
    public async Task PLT23_AC5_GivenLongThenShortOverride_WhenRestamped_ThenRetainUntilUnchangedAndTriggerRefusesShortening()
    {
        var o = await R2.OrgAsync(fx, "ret-shorten");
        var org = o.Org.OrgId;
        var today = await fx.TodayAsync(org);
        await fx.ApproveRetentionAsync(o, RecordTypes.ExportManifest, 10, "year");
        var admin = await fx.AdminAsync(o);
        var manifest = await R2.ExportUserAsync(admin, o.Org.TechId);
        var long1 = await fx.RetainUntilAsync(org, manifest);
        Assert.Equal(today.AddYears(10), long1);

        await fx.ApproveRetentionAsync(o, RecordTypes.ExportManifest, 1, "day");
        var typeId = await fx.RecordTypeIdAsync(org, RecordTypes.ExportManifest);
        var policies = await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/records/policies?recordTypeId={typeId}"));
        Assert.Equal([1, 2], policies.Where(p => (string?)p!["scope"] == "org_override").Select(p => (int)p!["version"]!).Order().ToArray());

        // re-stamping under the newer, shorter version never shrinks the date
        var requestedAt = await fx.AsAppAsync(org, c => Sql.ScalarAsync<DateTime>(c, "SELECT requested_at FROM audit.export_manifest WHERE id = @id", ("id", manifest)));
        await fx.RunAsync(org, sp => sp.GetRequiredService<IRetentionStamper>().StampAsync(RecordTypes.ExportManifest, manifest, new DateTimeOffset(requestedAt, TimeSpan.Zero)));
        Assert.Equal(long1, await fx.RetainUntilAsync(org, manifest));

        var ex = await fx.AsAppAsync(org, c => Sql.RaisesAsync(c, "UPDATE rules.retention_stamp SET retain_until = retain_until - 1, row_version = row_version + 1 WHERE record_id = @r", ("r", manifest)));
        Assert.Equal("WW002", ex.SqlState);
        Assert.Equal(long1, await fx.RetainUntilAsync(org, manifest));
        // control: lengthening is allowed by the same trigger (rolled back)
        Assert.Equal(1, await fx.AsAppAsync(org, c => Sql.ExecAsync(c, "UPDATE rules.retention_stamp SET retain_until = retain_until + 1, row_version = row_version + 1 WHERE record_id = @r", ("r", manifest))));
    }

    // ---------------------------------------------------------------- AC7

    /// <summary>PLT-23 AC7: a hold that targets a deactivated user protects that user's record (expired stamp becomes held, not eligible).</summary>
    [Fact]
    public async Task PLT23_AC7_GivenHoldOnDeactivatedUser_WhenEligibilityRuns_ThenHeld()
    {
        var o = await R2.OrgAsync(fx, "ret-userhold");
        var org = o.Org.OrgId;
        var admin = await fx.AdminAsync(o);
        var userId = await fx.CreateUserAsync(org, "Dee Departed", $"dee@{o.Org.Code}.test", BaselineRoles.Technician);
        var user = await Ok(await admin.GetAsync($"/api/v1/users/{userId}"));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/users/{userId}/deactivate", new { reason = "Left the company", rowVersion = (int)user["rowVersion"]! }));
        await fx.ApproveRetentionAsync(o, RecordTypes.User, 1, "day"); // back-stamps deactivated users
        Assert.Equal("running", await fx.StampStatusAsync(org, userId));
        await fx.BackdateStampAsync(org, userId, LongAgo);
        await Ok(await admin.PostAsync("/api/v1/records/eligibility/run", null));
        Assert.Equal("eligible_kept", await fx.StampStatusAsync(org, userId)); // control: unprotected it would be eligible

        await Ok(await admin.PostAsync("/api/v1/records/holds", new { scopeKind = "user", scopeRecordId = userId, reason = "QA dispute about a former employee" }));
        Assert.Equal("held", await fx.StampStatusAsync(org, userId));
        Assert.True(await fx.RunAsync(org, sp => sp.GetRequiredService<IRetentionStamper>().IsHeldAsync(RecordTypes.User, userId)));
        // the application role has no DELETE privilege on app.app_user at all (users are deactivated, never deleted)
        var ex = await fx.AsAppAsync(org, c => Sql.RaisesAsync(c, "DELETE FROM app.app_user WHERE id = @id", ("id", userId)));
        Assert.Equal(Npgsql.PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        Assert.Equal(1L, await CountAsync(org, "SELECT count(*) FROM app.app_user WHERE id = @id", ("id", userId)));
    }

    // ---------------------------------------------------------------- AC8

    [Fact] // PLT-23 AC8: A's administrator gets 404 for B's hold (view and release); B's hold stays active (control: B sees it)
    public async Task PLT23_AC8_GivenOrgBHold_WhenOrgAAdminViewsOrReleases_Then404()
    {
        var bHold = await fx.RunAsync(fx.Bravo.OrgId, sp => sp.GetRequiredService<RetentionService>()
            .PlaceHoldAsync(new PlaceHoldRequest("user", null, fx.Bravo.TechId, null, null, "QA Bravo hold")));
        var a = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);

        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await a.GetAsync($"/api/v1/records/holds/{bHold}"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await a.PostAsync($"/api/v1/records/holds/{bHold}/release", new { reason = "not mine", rowVersion = 1 }));
        Assert.DoesNotContain(await R2.OkArrayAsync(await a.GetAsync("/api/v1/records/holds")), h => (string?)h!["id"] == bHold.ToString());

        var b = await fx.SessionAsync(fx.Bravo.Code, fx.Bravo.AdminEmail);
        var view = await Ok(await b.GetAsync($"/api/v1/records/holds/{bHold}"));
        Assert.Null(view["releasedAt"]?.GetValue<string?>());
    }
}
