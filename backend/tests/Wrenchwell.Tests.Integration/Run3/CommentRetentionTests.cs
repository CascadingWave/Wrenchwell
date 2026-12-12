using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R5bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5b, comment retention and legal hold (PEN-13 AC1, AC3 for the comment types; WOM-59-AC4 hold half; Comments spec 12; contract
/// F82). comment and comment_attachment are registered record types (through the system-seed registration call); revisions and
/// mentions follow the comment; request comments follow the request and work order comments the work order (never purgeable, D18);
/// a legal hold blocks the purge; no user purge (no DELETE outside a purge). The purge flow is R3a's (RequestSpamTests): spam ->
/// stamp backdated -> eligibility -> purge policy approved by a second administrator -> execute. Helper assumptions: R5bQa H1-H12.
/// </summary>
public sealed class CommentRetentionTests(TestDatabase fx)
{
    private async Task<T> SuperScalarAsync<T>(string sql, params (string, object?)[] p)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<T>(c, sql, p);
    }

    private Task<Guid> StampTypeAsync(Guid org, Guid id) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT record_type_id FROM rules.retention_stamp WHERE record_id = @r ORDER BY retain_until LIMIT 1", ("r", id)));

    /// <summary>A spam-marked public request carrying an edited internal comment with a mention (revision and mention rows), its stamp backdated and eligible.</summary>
    private async Task<(Tq.Ctx T, Tq.Contact K, Guid Comment)> SpamWithThreadAsync(string key, SmtpSink sink)
    {
        var t = await Tq.SetupAsync(fx, key);
        var link = await Tq.OpenLinkAsync(t, sink);
        var k = await Tq.PublicRequestAsync(fx, t, sink, link);
        var comment = await PostRqOkAsync(t.D.Client, k.Id, "Internal: looks like a bot");
        await WoQa.OkAsync(await EditAsync(fx, t.Org, t.D.Client, comment, "Internal: certainly a bot", mentions: [Mention("user", t.F.Id)]), "edit with a mention");
        Assert.Equal(1L, await RevisionRowsAsync(fx, t.Org, comment));
        await Tq.ActOkAsync(t.Admin, k.Id, "spam", new { reason = "Bot text" });
        await fx.BackdateStampAsync(t.Org, k.Id, new DateOnly(2020, 1, 1));
        return (t, k, comment);
    }

    private async Task<string> PurgeAsync(Tq.Ctx t, Guid request)
    {
        await R2.OkJsonAsync(await t.Admin.PostAsync("/api/v1/records/eligibility/run", null));
        var typeId = await StampTypeAsync(t.Org, request);
        var policyId = (string)(await R2.OkJsonAsync(await t.Admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!;
        await R2.OkJsonAsync(await t.Admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/preview", null)); // the dry run comes before approval (R3a RequestSpamTests flow)
        var draft = await R2.OkJsonAsync(await t.Admin2.GetAsync($"/api/v1/records/purge-policies/{policyId}"));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await t.Admin2.PostAsync($"/api/v1/records/purge-policies/{policyId}/approve", new { rowVersion = (int)draft["policy"]!["rowVersion"]! }));
        await R2.OkJsonAsync(await t.Admin.PostAsync($"/api/v1/records/purge-policies/{policyId}/execute", null));
        return policyId;
    }

    [Fact] // PEN-13-AC1 (comment part) / F82: the catalog holds comment (app.comment) and comment_attachment, comment_revision and comment_mention following comment; the Record types API lists comment
    public async Task PEN13_AC1_GivenRun3Seed_WhenCatalogRead_ThenCommentTypesRegistered()
    {
        Assert.Equal(1L, await SuperScalarAsync<long>("SELECT count(*) FROM rules.record_type WHERE code = 'comment' AND table_name = 'app.comment'"));
        foreach (var table in new[] { "app.comment_attachment", "app.comment_revision", "app.comment_mention" })
        {
            var parent = await SuperScalarAsync<string>("""
                SELECT coalesce((SELECT p.code FROM rules.record_type c JOIN rules.record_type p ON p.id = c.follows_record_type_id WHERE c.table_name = @t), '')
                """, ("t", table));
            Assert.Equal("comment", parent);
        }

        var x = await WoQa.SetupAsync(fx, "r5b-ret-ac1");
        var types = await WoQa.OkArrayAsync(await x.Admin.GetAsync("/api/v1/records/record-types"), "record types");
        Assert.Contains(types, t => (string?)t!["code"] == "comment");
    }

    [Fact] // PEN-13-AC3 / WOM-59-AC4: a legal hold on the request keeps the request, its comment, the revision and the mention row through an executed purge
    public async Task PEN13_AC3_GivenHeldRequest_WhenPurgeExecuted_ThenCommentsRevisionsAndMentionsKept()
    {
        await using var sink = new SmtpSink();
        var (t, k, comment) = await SpamWithThreadAsync("r5b-ret-hold", sink);
        await R2.OkJsonAsync(await t.Admin.PostAsync("/api/v1/records/holds", new { scopeKind = "record", scopeRecordId = k.Id, reason = "QA claim about this request" }));

        await PurgeAsync(t, k.Id);

        Assert.Equal(1L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.work_request WHERE id = @i", ("i", k.Id)));
        Assert.Equal(1L, await RowsOnAsync(fx, t.Org, k.Id));
        Assert.Equal(1L, await RevisionRowsAsync(fx, t.Org, comment));
        Assert.Equal(1L, await MentionRowsAsync(fx, t.Org, comment));
    }

    [Fact] // spec 12 control: without a hold the purge removes the request's comments with their revisions and mention rows; the comment audit rows remain
    public async Task PEN13_GivenUnheldSpamRequest_WhenPurged_ThenCommentChildrenGoAndAuditStays()
    {
        await using var sink = new SmtpSink();
        var (t, k, comment) = await SpamWithThreadAsync("r5b-ret-purge", sink);
        var audit = await AuditAsync(fx, t.Org, Posted, comment) + await AuditAsync(fx, t.Org, Edited, comment);
        Assert.True(audit >= 2);

        await PurgeAsync(t, k.Id);

        Assert.Equal(0L, await RowsOnAsync(fx, t.Org, k.Id));
        Assert.Equal(0L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.comment_revision WHERE comment_id = @c", ("c", comment)));
        Assert.Equal(0L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.comment_mention WHERE comment_id = @c", ("c", comment)));
        Assert.Equal(audit, await AuditAsync(fx, t.Org, Posted, comment) + await AuditAsync(fx, t.Org, Edited, comment));
    }

    [Fact] // spec 12 "no user can purge" / D18: outside a purge the database refuses a delete of a work order comment, its revision, its mention and its attachment link (WW002 or no grant)
    public async Task PEN13_GivenWorkOrderCommentChildren_WhenDeletedOutsidePurge_ThenRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-ret-del");
        var u = await R3bQa.UserAsync(fx, x, "TEC", "retu", x.O.Org.SiteId);
        var wo = await OrderAsync(fx, x);
        var file = await UploadOkAsync(x.Admin, "work_order", wo, Images.Jpeg(withExif: false), "gauge.jpg", "image/jpeg");
        var id = await PostWoOkAsync(x.Admin, wo, "Gauge reading attached", mentions: [Mention("user", u.Id)], attachmentIds: [file]);
        await WoQa.OkAsync(await EditAsync(fx, x.Org, x.Admin, id, "Gauge reading attached (corrected)", mentions: [Mention("user", u.Id)]), "edit");

        foreach (var sql in new[]
        {
            "DELETE FROM app.comment WHERE id = @i",
            "DELETE FROM app.comment_revision WHERE comment_id = @i",
            "DELETE FROM app.comment_mention WHERE comment_id = @i",
            "DELETE FROM app.comment_attachment WHERE comment_id = @i",
        })
        {
            var pg = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, sql, ("i", id)));
            Assert.True(pg.SqlState is "WW002" or "42501" or "WW001", $"{sql}: {pg.SqlState} {pg.MessageText}");
        }

        Assert.Equal(1L, await RowsOnAsync(fx, x.Org, wo));
        Assert.Equal(1L, await RevisionRowsAsync(fx, x.Org, id));
        Assert.Equal(1L, await AttachmentRowsAsync(fx, x.Org, id));
    }
}
