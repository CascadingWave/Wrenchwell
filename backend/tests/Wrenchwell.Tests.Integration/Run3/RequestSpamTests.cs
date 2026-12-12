using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3a spam disposition and retention (WRQ-07 AC3, AC4; PEN-16 AC5; spec 4.4 T6, T17, T18, T25, 8.4, 12; contract F44;
/// R-10, D18). Routes: POST /requests/{id}/spam {reason} | restore {reason} | discard {reason} (held).
/// Purge goes through the existing retention engine only (eligibility run, purge policy preview / approve by a second
/// administrator / execute; the RetentionAnchorTests control pattern). The spam stamp is found by record id (QA does not fix
/// the record type code: a spam policy on the request type anchored on spam_marked, or a spam_request type); its retain-until
/// is the spam date + requests.spam_retention_days (30). Before day 30 the eligibility run keeps it; after, it is purged.
/// </summary>
public sealed class RequestSpamTests(TestDatabase fx)
{
    // ============================================================================ AC3 disposition

    [Fact] // WRQ-07-AC3 / T17: a normal request marked spam leaves the queue, spam_marked audited with the reason, no notice to the submitter (no contact mail row)
    public async Task WRQ07_AC3_GivenNormalRequest_WhenMarkedSpam_ThenLeavesQueueAuditedNoNotice()
    {
        var x = await Tq.SetupAsync(fx, "r3a-spm-ac3");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        var mailRows = await Tq.ContactMailRowsAsync(fx, x.Org, k.Id);

        var view = await Tq.ActOkAsync(x.Admin, k.Id, "spam", new { reason = "Advertising text" });

        Assert.Equal("spam", (string?)view["status"]);
        Assert.DoesNotContain(Rb.QueueIds(await Rb.QueueAsync(x.Admin)), i => i == k.Id);
        Assert.Contains(Rb.QueueIds(await Rb.QueueAsync(x.Admin, $"tab={Rb.TabSpam}")), i => i == k.Id);
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.spam_marked", k.Id));
        Assert.Contains("Advertising text", await fx.AuditTextAsync(x.Org, "requests.request.spam_marked", k.Id), StringComparison.Ordinal);
        Assert.Equal(mailRows, await Tq.ContactMailRowsAsync(fx, x.Org, k.Id)); // no notice for spam
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.request.status_notified", k.Id));
    }

    [Fact] // WRQ-07-AC3 / T17 guard: a safety-flagged request is refused 409 spam_not_allowed_safety (unchanged)
    public async Task WRQ07_AC3_GivenSafetyFlag_WhenMarkedSpam_Then409()
    {
        var x = await Tq.SetupAsync(fx, "r3a-spm-saf");
        var id = await Tq.StaffRequestAsync(x, safety: true);
        await WoQa.RefusedAsync(await Tq.ActAsync(x.Admin, id, "spam", new { reason = "Looks fake" }), HttpStatusCode.Conflict, "spam_not_allowed_safety", "spam on safety");
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));
    }

    [Fact] // WRQ-07-AC3: without requests.spam (a triage-only role) 403; org B 404; no reason 422; nothing changes
    public async Task WRQ07_AC3_GivenNoSpamPermissionOrgBOrNoReason_WhenMarkedSpam_ThenRefused()
    {
        var x = await Tq.SetupAsync(fx, "r3a-spm-perm");
        var b = await Tq.SetupAsync(fx, "r3a-spm-permb");
        var triageOnly = await Tq.RoleUserAsync(fx, x, "triageonly", "requests.view", "requests.triage");
        var id = await Tq.StaffRequestAsync(x);
        var rv = await Tq.RvAsync(x.Admin, id);

        Assert.Equal(HttpStatusCode.Forbidden, (await Tq.ActAsync(triageOnly.Client, id, "spam", new { reason = "spam" }, rowVersion: rv)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Tq.ActAsync(b.Admin, id, "spam", new { reason = "spam" }, rowVersion: rv)).StatusCode);
        Assert.Equal((HttpStatusCode)422, (await Tq.ActAsync(x.Admin, id, "spam", new { reason = "" }, rowVersion: rv)).StatusCode);
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.request.spam_marked", id));
    }

    [Fact] // T6: a held request is discarded by the fallback reviewer with a reason -> Spam (spam_marked)
    public async Task WRQ07_T6_GivenHeld_WhenDiscarded_ThenSpam()
    {
        var x = await Tq.SetupAsync(fx, "r3a-spm-t6");
        await using var sink = new SmtpSink();
        var link = await RqQa.EnabledLinkAsync(x.R, sink, RqQa.NewLink(x.R, hold: true));
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        Assert.Equal("held", await Tq.StatusAsync(fx, x.Org, k.Id));

        await Tq.ActOkAsync(x.F.Client, k.Id, "discard", new { reason = "Nonsense text" });

        Assert.Equal("spam", await Tq.StatusAsync(fx, x.Org, k.Id));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.spam_marked", k.Id));
    }

    // ============================================================================ AC4 restore (T18)

    [Fact] // WRQ-07-AC4 first half / T18: restore needs requests.administer (Planner 403) and a reason; the administrator restores -> New, back in the queue, spam_restored audited
    public async Task WRQ07_AC4_GivenSpam_WhenRestored_ThenAdministerOnlyAndBackInQueue()
    {
        var x = await Tq.SetupAsync(fx, "r3a-spm-rest");
        var planner = await Tq.UserAsync(fx, x, Tq.Roles("Planner"), "plnrest");
        var id = await Tq.StaffRequestAsync(x);
        await Tq.ActOkAsync(x.Admin, id, "spam", new { reason = "Test message" });

        Assert.Equal(HttpStatusCode.Forbidden, (await Tq.ActAsync(planner.Client, id, "restore", new { reason = "Planner" }, rvFrom: x.Admin)).StatusCode);
        Assert.Equal((HttpStatusCode)422, (await Tq.ActAsync(x.Admin, id, "restore", new { reason = "" })).StatusCode);
        var view = await Tq.ActOkAsync(x.Admin, id, "restore", new { reason = "A real leak after all" });

        Assert.Equal("new", (string?)view["status"]);
        Assert.Contains(Rb.QueueIds(await Rb.QueueAsync(x.Admin)), i => i == id);
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.spam_restored", id));
    }

    // ============================================================================ AC4 / PEN-16-AC5 retention and purge

    private Task<DateOnly?> SpamRetainUntilAsync(Guid org, Guid id) =>
        fx.AsAppAsync(org, async c =>
        {
            await using var cmd = new Npgsql.NpgsqlCommand("SELECT min(retain_until) FROM rules.retention_stamp WHERE record_id = @r", c);
            cmd.Parameters.AddWithValue("r", id);
            var v = await cmd.ExecuteScalarAsync();
            return v is DateOnly d ? d : v is DateTime dt ? DateOnly.FromDateTime(dt) : (DateOnly?)null;
        });

    private Task<Guid> StampTypeAsync(Guid org, Guid id) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT record_type_id FROM rules.retention_stamp WHERE record_id = @r ORDER BY retain_until LIMIT 1", ("r", id)));

    [Fact] // PEN-16-AC5 / R-10: marking spam stamps the request with retain-until = spam date + 30 days (seeded policy data, own_event spam_marked); the eligibility run before day 30 keeps it running and the request stays
    public async Task PEN16_AC5_GivenSpam_WhenEligibilityRunsBeforeDay30_ThenKept()
    {
        var x = await Tq.SetupAsync(fx, "r3a-spm-keep");
        var id = await Tq.StaffRequestAsync(x);
        await Tq.ActOkAsync(x.Admin, id, "spam", new { reason = "Junk" });

        var today = await fx.TodayAsync(x.Org);
        Assert.Equal(today.AddDays(30), await SpamRetainUntilAsync(x.Org, id));
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/eligibility/run", null));

        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_request WHERE id = @i", ("i", id)));
        Assert.Equal("spam", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.request.purged", id));
    }

    [Fact] // WRQ-07-AC4 second half / PEN-16-AC5 / T25: past day 30 the request is purged only through the retention engine (purge policy approved by a second administrator, executed); the request, its contact, history, comments and contact mail rows are gone; the audit rows remain (purged written)
    public async Task PEN16_AC5_GivenSpamPastDay30_WhenPurgeExecuted_ThenPurgedThroughEngineAndAuditKept()
    {
        var x = await Tq.SetupAsync(fx, "r3a-spm-purge");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        await Tq.CommentOkAsync(x.Admin, k.Id, "Internal: looks like a bot");
        await Tq.ActOkAsync(x.Admin, k.Id, "spam", new { reason = "Bot text" });
        var auditBefore = await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @e", ("e", k.Id));
        Assert.True(auditBefore >= 3);

        await fx.BackdateStampAsync(x.Org, k.Id, new DateOnly(2020, 1, 1));
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/eligibility/run", null));
        Assert.Equal("eligible_kept", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT status FROM rules.retention_stamp WHERE record_id = @r ORDER BY retain_until LIMIT 1", ("r", k.Id))));

        var typeId = await StampTypeAsync(x.Org, k.Id);
        var policyId = (string)(await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!;
        var preview = await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/preview", null));
        Assert.True((int)preview["wouldPurge"]! >= 1);
        var approver = await fx.Admin2Async(x.R.O);
        var draft = await R2.OkJsonAsync(await approver.GetAsync($"/api/v1/records/purge-policies/{policyId}"));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await approver.PostAsync($"/api/v1/records/purge-policies/{policyId}/approve", new { rowVersion = (int)draft["policy"]!["rowVersion"]! }));
        var record = await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/execute", null));

        Assert.True((long)record["recordsPurged"]! >= 1);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_request WHERE id = @i", ("i", k.Id)));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_contact WHERE request_id = @i", ("i", k.Id)));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_status_history WHERE request_id = @i", ("i", k.Id)));
        Assert.Equal(0L, await Tq.CommentRowsAsync(fx, x.Org, k.Id));
        Assert.Equal(0L, await Tq.ContactMailRowsAsync(fx, x.Org, k.Id));
        Assert.True(await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @e", ("e", k.Id)) >= auditBefore, "audit rows remain after purge");
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.purged", k.Id));
        Assert.Contains(policyId, await fx.AuditTextAsync(x.Org, "requests.request.purged", k.Id), StringComparison.Ordinal); // T25 carries the policy id

        // the status page answers the one generic not-found for a purged request
        var res = await Tq.StatusAsync(RqQa.PublicClient(fx), k.Code, k.Token);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact] // WRQ-07-AC4 "no user delete" / F44: no DELETE route exists for a request, and a DELETE of a spam request (and its comment and contact mail rows) outside a purge context is refused by the database
    public async Task WRQ07_AC4_GivenSpamRequest_WhenDeletedOutsidePurge_ThenRefused()
    {
        var x = await Tq.SetupAsync(fx, "r3a-spm-del");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        await Tq.CommentOkAsync(x.Admin, k.Id, "Internal note before spam");
        await Tq.ActOkAsync(x.Admin, k.Id, "spam", new { reason = "Junk" });

        var http = await x.Admin.SendAsync(HttpMethod.Delete, $"{Tq.Requests}/{k.Id}", null);
        Assert.True(http.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"DELETE /requests/{{id}}: {(int)http.StatusCode}");

        foreach (var sql in new[]
        {
            "DELETE FROM app.work_request WHERE id = @i",
            "DELETE FROM app.comment WHERE subject_id = @i",
            "DELETE FROM app.contact_mail_outbox WHERE request_id = @i",
            "DELETE FROM app.request_contact WHERE request_id = @i",
        })
        {
            var pg = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, sql, ("i", k.Id)));
            Assert.True(pg.SqlState is "WW002" or "42501", $"{sql}: {pg.SqlState} {pg.MessageText}");
        }

        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_request WHERE id = @i", ("i", k.Id)));
    }

    [Fact] // spam restored before purge: the stamp no longer makes it purgeable (the eligibility run after restore never lists it)
    public async Task WRQ07_AC4_GivenRestoredBeforePurge_WhenEligibilityRuns_ThenNotEligible()
    {
        var x = await Tq.SetupAsync(fx, "r3a-spm-restkeep");
        var id = await Tq.StaffRequestAsync(x);
        await Tq.ActOkAsync(x.Admin, id, "spam", new { reason = "Junk" });
        await Tq.ActOkAsync(x.Admin, id, "restore", new { reason = "Real" });

        await fx.SuperExecWithoutTriggersAsync("UPDATE rules.retention_stamp SET retain_until = '2020-01-01' WHERE org_id = @o AND record_id = @r AND retain_until < current_date + 60",
            ("o", x.Org), ("r", id));
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/eligibility/run", null));

        var eligible = await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.retention_stamp WHERE record_id = @r AND status = 'eligible_kept'", ("r", id));
        Assert.Equal(0L, eligible);
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));
    }

}
