using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Audit;

/// <summary>PLT-22 audit trail (round R2): immutability, one row per change, rollback on audit failure, seal + verify, isolation, redaction.</summary>
public sealed class AuditTrailR2Tests(TestDatabase fx)
{
    private Guid A => fx.Alpha.OrgId;

    private static Task<JsonObject> Ok(HttpResponseMessage res) => R2.OkJsonAsync(res);

    private Task<long> MaxSeqAsync(Guid org) => fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT coalesce(max(seq), 0) FROM audit.audit_event"));

    private static object UpdateBody(JsonObject user, string fullName) => new
    {
        fullName,
        employeeNumber = (string?)user["employeeNumber"],
        primarySiteId = (string?)user["primarySiteId"],
        timeZone = (string?)user["timeZone"],
        rowVersion = (int)user["rowVersion"]!,
    };

    // ---------------------------------------------------------------- AC1

    [Fact] // PLT-22 AC1 (with NC-6): DROP TABLE on the parent audit.audit_event as ww_app is refused (42501) and the table remains
    public async Task PLT22_AC1_GivenWwApp_WhenDroppingParentAuditTable_ThenRefusedAndTableRemains()
    {
        var ex = await fx.AsAppAsync(A, c => Sql.RaisesAsync(c, "DROP TABLE audit.audit_event"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        Assert.True(await fx.AsAppAsync(A, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event")) > 0);
        Assert.True(await fx.AsAppAsync(A, c => Sql.ScalarAsync<bool>(c, "SELECT to_regclass('audit.audit_event') IS NOT NULL")));
    }

    // ---------------------------------------------------------------- AC2

    [Fact] // PLT-22 AC2: one change (PUT /users/{id}) writes exactly one audit row with actor, kind, role at the time, time, old/new, request id, chained hashes
    public async Task PLT22_AC2_GivenOneUserChange_WhenAudited_ThenExactlyOneCompleteChainedRow()
    {
        var userId = await fx.CreateUserAsync(A, "Una Update", $"una-{Guid.NewGuid():N}@qa-alpha.test", BaselineRoles.Technician);
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var user = await Ok(await admin.GetAsync($"/api/v1/users/{userId}"));
        var before = await MaxSeqAsync(A);
        var started = DateTimeOffset.UtcNow.AddSeconds(-5);

        await Ok(await admin.PutAsync($"/api/v1/users/{userId}", UpdateBody(user, "Una Updated")));

        var rows = await fx.RunAsync(A, sp => sp.GetRequiredService<AppDbContext>().Set<AuditEvent>().AsNoTracking().Where(e => e.Seq > before).OrderBy(e => e.Seq).ToListAsync());
        var e = Assert.Single(rows);
        Assert.Equal("user.updated", e.Action);
        Assert.Equal(userId, e.EntityId);
        Assert.Equal(fx.Alpha.AdminId, e.ActorId);
        Assert.Equal("user", e.ActorKind);
        Assert.Equal("Ada Admin", e.ActorName);
        Assert.Equal(BaselineRoles.Administrator, e.ActorRoleSnapshot); // the role the actor held when acting
        Assert.InRange(e.OccurredAt, started, DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Equal("Una Update", (string?)JsonNode.Parse(e.OldValue!)!["full_name"]);
        Assert.Equal("Una Updated", (string?)JsonNode.Parse(e.NewValue!)!["full_name"]);
        Assert.NotEqual(Guid.Empty, e.RequestId);
        Assert.Equal("ui", e.Source);

        var prev = await fx.RunAsync(A, sp => sp.GetRequiredService<AppDbContext>().Set<AuditEvent>().AsNoTracking().SingleAsync(x => x.Seq == e.Seq - 1));
        Assert.Equal(prev.RowHash, e.PrevHash);
        Assert.Equal(Convert.ToHexString(AuditWriter.ComputeRowHash(e)), Convert.ToHexString(e.RowHash));

        // the API detail view shows the same row
        var detail = await Ok(await admin.GetAsync($"/api/v1/audit/events/{e.Id}"));
        Assert.Equal(Convert.ToHexStringLower(e.RowHash), (string?)detail["rowHash"]);
        Assert.Equal(Convert.ToHexStringLower(e.PrevHash), (string?)detail["prevHash"]);
        Assert.Equal(e.RequestId.ToString(), (string?)detail["requestId"]);
        Assert.Equal(BaselineRoles.Administrator, (string?)detail["actorRoleSnapshot"]);
    }

    // ---------------------------------------------------------------- AC3

    /// <summary>
    /// PLT-22 AC3: when the audit write fails the business change rolls back. The failure is injected deterministically:
    /// as the superuser a temporary CHECK constraint on audit.audit_event refuses any row whose new_value carries a probe
    /// marker, so only this test's change fails (removed in finally). Control: once removed, the same change succeeds.
    /// (The brief's suggested injection - advancing audit_chain_head.last_seq - does not make the write fail, because the
    /// writer continues from the head; that case is covered by the gap-detection test below.)
    /// </summary>
    [Fact]
    public async Task PLT22_AC3_GivenAuditWriteFails_WhenChangingUserThroughApi_ThenBusinessRowUnchanged()
    {
        const string marker = "QA-AUDIT-FAIL-PROBE";
        var userId = await fx.CreateUserAsync(A, "Rolf Rollback", $"rolf-{Guid.NewGuid():N}@qa-alpha.test", BaselineRoles.Technician);
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var user = await Ok(await admin.GetAsync($"/api/v1/users/{userId}"));
        var seqBefore = await MaxSeqAsync(A);

        await fx.SuperExecAsync($"ALTER TABLE audit.audit_event ADD CONSTRAINT qa_probe_audit_fail CHECK (position('{marker}' in coalesce(new_value::text, '')) = 0)");
        try
        {
            var res = await admin.PutAsync($"/api/v1/users/{userId}", UpdateBody(user, marker));
            Assert.False(res.IsSuccessStatusCode, $"the change must fail when its audit row cannot be written, got {(int)res.StatusCode}");
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        }
        finally
        {
            await fx.SuperExecAsync("ALTER TABLE audit.audit_event DROP CONSTRAINT IF EXISTS qa_probe_audit_fail");
        }

        var after = await Ok(await admin.GetAsync($"/api/v1/users/{userId}"));
        Assert.Equal("Rolf Rollback", (string?)after["fullName"]);
        Assert.Equal((int)user["rowVersion"]!, (int)after["rowVersion"]!);
        Assert.Equal(0L, await fx.AsAppAsync(A, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND entity_id = @u AND action = 'user.updated'", ("s", seqBefore), ("u", userId))));

        // control: the identical change succeeds once the audit write can succeed
        var ok = await Ok(await admin.PutAsync($"/api/v1/users/{userId}", UpdateBody(user, marker)));
        Assert.Equal(marker, (string?)ok["fullName"]);
    }

    /// <summary>
    /// PLT-22 AC3/AC4 (brief's head-corruption scenario): the superuser advances audit_chain_head.last_seq by 5 for a
    /// throwaway organization. Observed design: the writer continues from the (corrupted) head, so the next change is
    /// accepted, and the resulting gap is caught by verification at the exact position. Head restored is impossible
    /// (rows are immutable), hence the throwaway organization.
    /// </summary>
    [Fact]
    public async Task PLT22_AC4_GivenChainHeadAdvancedOutsideTheApp_WhenVerifying_ThenSequenceGapFoundAtPosition()
    {
        var o = await R2.OrgAsync(fx, "chain-gap");
        var org = o.Org.OrgId;
        var admin = await fx.AdminAsync(o);
        var user = await Ok(await admin.GetAsync($"/api/v1/users/{o.Org.TechId}"));
        var last = await MaxSeqAsync(org);

        Assert.Equal(1, await fx.SuperExecAsync("UPDATE audit.audit_chain_head SET last_seq = last_seq + 5 WHERE org_id = @o", ("o", org)));
        var res = await admin.PutAsync($"/api/v1/users/{o.Org.TechId}", UpdateBody(user, "Theo Gap"));
        var status = res.StatusCode;

        var v = await fx.RunAsync(org, sp => sp.GetRequiredService<AuditChainService>().VerifyAsync());
        Assert.Equal("break_found", v.Result);
        Assert.Equal(last + 1, v.BreakSeq);
        Assert.Contains("Sequence gap", v.Detail, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, status); // observed: the change itself is accepted (see summary)
    }

    // ---------------------------------------------------------------- AC4

    /// <summary>
    /// PLT-22 AC4: after activity, seal + verify report intact and the nightly job succeeds; then, as the superuser with
    /// triggers off for one statement (the owner cannot by design, NC-6), one audit row's new_value is altered in the test
    /// database: verification reports break_found at that exact sequence and the nightly job leaves a failed
    /// background_job_record naming the sequence. The row is restored afterwards (throwaway organization as well).
    /// </summary>
    [Fact]
    public async Task PLT22_AC4_GivenTamperedRow_WhenVerifyingAndRunningNightly_ThenBreakAtExactSeqAndFailedJob()
    {
        var o = await R2.OrgAsync(fx, "tamper");
        var org = o.Org.OrgId;
        var admin = await fx.AdminAsync(o);
        var user = await Ok(await admin.GetAsync($"/api/v1/users/{o.Org.TechId}"));
        await Ok(await admin.PutAsync($"/api/v1/users/{o.Org.TechId}", UpdateBody(user, "Theo Tamper")));

        var intact = await Ok(await admin.PostAsync("/api/v1/audit/verify", null));
        Assert.Equal("intact", (string?)intact["result"]);
        Assert.True((long)intact["eventsChecked"]! >= 5);
        // Run 2 L-DD1 (Orchestrator ruling): a verify on the organization's first, still open business day seals nothing;
        // the result is answered (intact) and seals start once a day has closed (AuditSealingTests LDD1_*)
        var seals = await Ok(await admin.GetAsync("/api/v1/audit/seals"));
        Assert.Empty(seals["seals"]!.AsArray());

        var jobs = fx.Services.GetRequiredService<OrganizationJobs>();
        var okJob = await jobs.RunNightlyIfDueAsync(org, force: true, CancellationToken.None);
        Assert.Equal("succeeded", await JobStatusAsync(org, okJob!.Value)); // control: an intact chain passes the nightly job

        var target = await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT seq FROM audit.audit_event WHERE action = 'user.updated' AND entity_id = @u ORDER BY seq DESC LIMIT 1", ("u", o.Org.TechId)));
        var original = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT new_value::text FROM audit.audit_event WHERE seq = @s", ("s", target)));
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync(
            "UPDATE audit.audit_event SET new_value = jsonb_set(new_value, '{full_name}', '\"Someone Else\"') WHERE org_id = @o AND seq = @s", ("o", org), ("s", target)));
        try
        {
            var v = await fx.RunAsync(org, sp => sp.GetRequiredService<AuditChainService>().VerifyAsync());
            Assert.Equal("break_found", v.Result);
            Assert.Equal(target, v.BreakSeq);
            Assert.Equal("Row content does not match its hash.", v.Detail);

            var failedJob = await jobs.RunNightlyIfDueAsync(org, force: true, CancellationToken.None);
            Assert.Equal("failed", await JobStatusAsync(org, failedJob!.Value));
            var detail = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT failure_detail FROM app.background_job_record WHERE id = @id", ("id", failedJob.Value)));
            Assert.Contains($"sequence {target}", detail, StringComparison.Ordinal);

            // Run 2 L-DD1: on a first, still open day there is no seal to mark; the break is recorded by the failed nightly
            // job above (failure_detail names the sequence) and a closed day's seal is never written over a broken chain
            var view = await Ok(await admin.GetAsync("/api/v1/audit/seals"));
            Assert.Empty(view["seals"]!.AsArray());
        }
        finally
        {
            await fx.SuperExecWithoutTriggersAsync("UPDATE audit.audit_event SET new_value = @v::jsonb WHERE org_id = @o AND seq = @s", ("v", original), ("o", org), ("s", target));
        }

        var restored = await fx.RunAsync(org, sp => sp.GetRequiredService<AuditChainService>().VerifyAsync());
        Assert.Equal("intact", restored.Result);
    }

    private Task<string> JobStatusAsync(Guid org, Guid jobId) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.background_job_record WHERE id = @id", ("id", jobId)));

    // ---------------------------------------------------------------- AC5

    [Fact] // PLT-22 AC5: A's auditor never sees B's audit rows: search by B's entity id is empty, B's event id is 404 (controls: A's own are visible)
    public async Task PLT22_AC5_GivenAuditorOfA_WhenQueryingOrgBEntitiesAndEvents_ThenNothingAnd404()
    {
        var email = $"auditor-{Guid.NewGuid():N}@qa-alpha.test";
        await fx.CreateUserAsync(A, "Audrey Auditor", email, BaselineRoles.Auditor);
        var auditor = await fx.SessionAsync(fx.Alpha.Code, email);
        var bEventId = await fx.AsAppAsync(fx.Bravo.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM audit.audit_event WHERE entity_id = @u ORDER BY seq LIMIT 1", ("u", fx.Bravo.TechId)));
        var aEventId = await fx.AsAppAsync(A, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM audit.audit_event WHERE entity_id = @u ORDER BY seq LIMIT 1", ("u", fx.Alpha.TechId)));
        Assert.NotEqual(Guid.Empty, bEventId);

        var bSearch = await Ok(await auditor.GetAsync($"/api/v1/audit/events?entityId={fx.Bravo.TechId}"));
        Assert.Empty(bSearch["items"]!.AsArray());
        Assert.Equal(0, (int)bSearch["total"]!);
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await auditor.GetAsync($"/api/v1/audit/events/{bEventId}"));

        // controls: the same queries for A's own entity and event return data
        var aSearch = await Ok(await auditor.GetAsync($"/api/v1/audit/events?entityId={fx.Alpha.TechId}"));
        Assert.NotEmpty(aSearch["items"]!.AsArray());
        await R2.AssertStatusAsync(HttpStatusCode.OK, await auditor.GetAsync($"/api/v1/audit/events/{aEventId}"));
    }

    // ---------------------------------------------------------------- AC6

    [Fact] // PLT-22 AC6: a change carrying secret-looking members is stored redacted while business values are kept in full
    public async Task PLT22_AC6_GivenSecretLookingMembers_WhenWrittenThroughAuditWriter_ThenStoredRedactedBusinessValuesFull()
    {
        var entityId = Ids.New();
        var written = await fx.RunAsync(A, sp => sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry("qa.secret_probe", "qa_probe", entityId,
            new { FullName = "Old Name", Password = "old-pass-123456" },
            new { FullName = "Wanda Worker", EmployeeNumber = "E-7731", Password = "hunter2-hunter2", ApiToken = "tok-abcdef", Pin = "9876", Nested = new { ClientSecret = "deep-s3cr3t", Site = "North" } })));

        var (oldValue, newValue) = await fx.AsAppAsync(A, async c => (
            await Sql.ScalarAsync<string>(c, "SELECT old_value::text FROM audit.audit_event WHERE id = @id", ("id", written.Id)),
            await Sql.ScalarAsync<string>(c, "SELECT new_value::text FROM audit.audit_event WHERE id = @id", ("id", written.Id))));
        var n = JsonNode.Parse(newValue)!;
        Assert.Equal("Wanda Worker", (string?)n["full_name"]);
        Assert.Equal("E-7731", (string?)n["employee_number"]);
        Assert.Equal("North", (string?)n["nested"]!["site"]);
        Assert.Equal("[redacted]", (string?)n["password"]);
        Assert.Equal("[redacted]", (string?)n["api_token"]);
        Assert.Equal("[redacted]", (string?)n["pin"]);
        Assert.Equal("[redacted]", (string?)n["nested"]!["client_secret"]);
        Assert.Equal("[redacted]", (string?)JsonNode.Parse(oldValue)!["password"]);
        Assert.Equal("Old Name", (string?)JsonNode.Parse(oldValue)!["full_name"]);
        foreach (var leaked in new[] { "hunter2", "tok-abcdef", "9876", "deep-s3cr3t", "old-pass" })
        {
            Assert.DoesNotContain(leaked, newValue + oldValue, StringComparison.Ordinal);
        }
    }
}
