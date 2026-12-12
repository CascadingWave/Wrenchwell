using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 round R2b, CO-R7-15 CSE-24 (Run 3 ruling 2; Gate 3 accepted): withdrawing a safety-flagged, unacknowledged request
/// notifies the reviewers (signed-in owner and anonymous code+token paths) with the NEW notice type request_safety_withdrawn
/// (recipients as RequestNotices.SafetyFlaggedAsync: designated, else fallback, else triage holders; dedupe suffix "withdrawn";
/// body reference, site and link only), the audit requests.request.withdrawn gains safety_flag, safety_acknowledged and
/// reviewers_notified, the request stays acknowledgeable (T22 from withdrawn) and keeps escalating (T23 includes withdrawn).
/// The DB freeze trigger app.tg_request_snapshot_freeze must let a withdrawn, safety-flagged, unacknowledged row change exactly
/// safety_ack_at, safety_ack_by and safety_escalated_level (WW001 for every other column, and for those columns once acknowledged
/// or on a row that is not safety-flagged).
/// Seams assumed: POST /requests/{id}/withdraw (owner) and /ack-safety; POST /public/requests/status/withdraw {code, token};
/// the escalation runs inside RequestJobs (Tq.RunRequestJobsAsync with a shifted clock); 409 code safety_already_acknowledged.
/// </summary>
public sealed class R2bRequestSafetyTests(TestDatabase fx)
{
    private const string Withdrawn = "request_safety_withdrawn";
    private const string WithdrawnEvent = "requests.request.withdrawn";

    // ---------------------------------------------------------------------------------------------------------------- helpers

    private Task<long> NoticesAsync(Guid org, Guid request, Guid? to = null) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.subject_record_id = @r AND (@u::uuid IS NULL OR n.recipient_user_id = @u)
            """, ("t", Withdrawn), ("r", request), ("u", to));

    private Task<string> NoticeTextAsync(Guid org, Guid request) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(n.subject || ' ' || n.body, ' | '), '') FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.subject_record_id = @r
            """, ("t", Withdrawn), ("r", request)));

    private Task<string> FieldAsync(Guid org, Guid request, string field) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(new_value->>@f, '<absent>') FROM audit.audit_event WHERE action = @a AND entity_id = @e LIMIT 1",
            ("f", field), ("a", WithdrawnEvent), ("e", request)));

    private async Task AssertPayloadAsync(Guid org, Guid request, bool flag, bool acknowledged, int notified)
    {
        Assert.Equal(1L, await RqQa.AuditCountAsync(fx, org, WithdrawnEvent, request));
        Assert.Equal(flag ? "true" : "false", await FieldAsync(org, request, "safety_flag"));
        Assert.Equal(acknowledged ? "true" : "false", await FieldAsync(org, request, "safety_acknowledged"));
        Assert.Equal(notified.ToString(System.Globalization.CultureInfo.InvariantCulture), await FieldAsync(org, request, "reviewers_notified"));
    }

    /// <summary>A Tq context with an enabled link at site 1 (designated D, fallback F), so a staff request at the site has a designated reviewer.</summary>
    private static async Task<(Tq.Ctx X, RqQa.Link Link, Tq.User Owner)> ContextAsync(TestDatabase fx, string key)
    {
        var x = await Tq.SetupAsync(fx, key);
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var owner = await Tq.UserAsync(fx, x, BaselineRoles.Requester, "wdowner", x.Site);
        return (x, link, owner);
    }

    // ================================================================================================================ AC1

    [Fact] // CO-R7-15-AC1 (CSE-24, red): the owner withdraws a safety-flagged, unacknowledged request in New: withdrawn; one request_safety_withdrawn notice to the designated reviewer (reference, site, link; no description); the withdrawn audit states safety_flag true, safety_acknowledged false, reviewers_notified 1; the requester gets no such notice
    public async Task CO_R7_15_AC1_GivenUnacknowledgedSafetyRequest_WhenOwnerWithdraws_ThenDesignatedReviewerNotifiedAndAudited()
    {
        var (x, _, owner) = await ContextAsync(fx, "r7-2b-wd-ac1");
        const string description = "Exposed live cable behind panel 4 QA-R2B-SECRET-TEXT";
        var id = await Tq.StaffRequestAsync(x, owner.Client, description: description, safety: true);
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));

        var view = await Tq.ActOkAsync(owner.Client, id, "withdraw");

        Assert.Equal("withdrawn", (string?)view["status"]);
        Assert.Equal(1L, await NoticesAsync(x.Org, id, x.D.Id));
        Assert.Equal(1L, await NoticesAsync(x.Org, id)); // the designated reviewer only (no fallback when a designated one exists)
        Assert.Equal(0L, await NoticesAsync(x.Org, id, owner.Id)); // the requester is never told
        var text = await NoticeTextAsync(x.Org, id);
        Assert.Contains($"/requests/{id}", text, StringComparison.Ordinal);
        Assert.DoesNotContain("QA-R2B-SECRET-TEXT", text, StringComparison.Ordinal);
        Assert.DoesNotContain("live cable", text, StringComparison.Ordinal);
        await AssertPayloadAsync(x.Org, id, flag: true, acknowledged: false, notified: 1);
    }

    // ================================================================================================================ AC2

    [Fact] // CO-R7-15-AC2 (a): an anonymous safety request withdrawn by code and token on a link with NO active designated reviewer: the fallback reviewer gets the notice (the designated none); the audit states the three fields
    public async Task CO_R7_15_AC2a_GivenAnonymousSafetyRequestWithoutDesignatedReviewer_WhenWithdrawnByToken_ThenFallbackNotified()
    {
        var x = await Tq.SetupAsync(fx, "r7-2b-wd-ac2a");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link, safety: true);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.intake_reviewer SET active = false WHERE link_id = @l AND kind = 'designated'", ("l", link.Id));

        var res = await Tq.WithdrawAsync(RqQa.PublicClient(fx), k.Code, k.Token);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"public withdraw: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");

        Assert.Equal("withdrawn", await Tq.StatusAsync(fx, x.Org, k.Id));
        Assert.Equal(1L, await NoticesAsync(x.Org, k.Id, x.F.Id));
        Assert.Equal(0L, await NoticesAsync(x.Org, k.Id, x.D.Id));
        await AssertPayloadAsync(x.Org, k.Id, flag: true, acknowledged: false, notified: 1);
    }

    [Fact] // CO-R7-15-AC2 (b): a withdrawn request that was never safety-flagged writes no notice; the audit still states safety_flag false, safety_acknowledged false, reviewers_notified 0
    public async Task CO_R7_15_AC2b_GivenRequestNotFlagged_WhenWithdrawn_ThenNoNoticeAndFieldsStated()
    {
        var (x, _, owner) = await ContextAsync(fx, "r7-2b-wd-ac2b");
        var id = await Tq.StaffRequestAsync(x, owner.Client);

        await Tq.ActOkAsync(owner.Client, id, "withdraw");

        Assert.Equal(0L, await NoticesAsync(x.Org, id));
        await AssertPayloadAsync(x.Org, id, flag: false, acknowledged: false, notified: 0);
    }

    [Fact] // CO-R7-15-AC2 (c): a safety request already acknowledged writes no notice when withdrawn; the audit states safety_flag true, safety_acknowledged true, reviewers_notified 0
    public async Task CO_R7_15_AC2c_GivenAcknowledgedSafetyRequest_WhenWithdrawn_ThenNoNoticeAndFieldsStated()
    {
        var (x, _, owner) = await ContextAsync(fx, "r7-2b-wd-ac2c");
        var id = await Tq.StaffRequestAsync(x, owner.Client, safety: true);
        await Tq.ActOkAsync(x.D.Client, id, "ack-safety");

        await Tq.ActOkAsync(owner.Client, id, "withdraw");

        Assert.Equal(0L, await NoticesAsync(x.Org, id));
        await AssertPayloadAsync(x.Org, id, flag: true, acknowledged: true, notified: 0);
    }

    // ================================================================================================================ AC3

    [Fact] // CO-R7-15-AC3 (red): a withdrawn, unacknowledged safety request keeps escalating (level 1 at +31 min, level 2 at +61, once each, safety_escalated audited), a reviewer acknowledges it (200, status still withdrawn), escalation stops, a second acknowledge is 409 safety_already_acknowledged; a withdrawn request never flagged is never escalated
    public async Task CO_R7_15_AC3_GivenWithdrawnUnacknowledgedSafetyRequest_WhenJobRunsAndAcknowledged_ThenEscalatesThenStops()
    {
        var (x, _, owner) = await ContextAsync(fx, "r7-2b-wd-ac3");
        var id = await Tq.StaffRequestAsync(x, owner.Client, safety: true);
        var plain = await Tq.StaffRequestAsync(x, owner.Client);
        await Tq.ActOkAsync(owner.Client, id, "withdraw");
        await Tq.ActOkAsync(owner.Client, plain, "withdraw");

        await Tq.RunRequestJobsAsync(x.Org, TimeSpan.FromMinutes(31));
        Assert.Equal("1", await fx.RequestColumnAsync(x.Org, id, "safety_escalated_level"));
        Assert.Equal(1L, await RqQa.AuditCountAsync(fx, x.Org, "requests.request.safety_escalated", id));
        await Tq.RunRequestJobsAsync(x.Org, TimeSpan.FromMinutes(32)); // same level: nothing more
        Assert.Equal(1L, await RqQa.AuditCountAsync(fx, x.Org, "requests.request.safety_escalated", id));

        await Tq.RunRequestJobsAsync(x.Org, TimeSpan.FromMinutes(61));
        Assert.Equal("2", await fx.RequestColumnAsync(x.Org, id, "safety_escalated_level"));
        Assert.Equal(2L, await RqQa.AuditCountAsync(fx, x.Org, "requests.request.safety_escalated", id));

        var acked = await Tq.ActOkAsync(x.D.Client, id, "ack-safety");
        Assert.Equal("withdrawn", (string?)acked["status"]);
        Assert.Equal(x.D.Id.ToString(), await fx.RequestColumnAsync(x.Org, id, "safety_ack_by"));
        Assert.Equal(1L, await RqQa.AuditCountAsync(fx, x.Org, "requests.request.safety_acknowledged", id));

        var again = await Tq.ActAsync(x.F.Client, id, "ack-safety");
        var againText = await again.Content.ReadAsStringAsync();
        Assert.True(again.StatusCode == HttpStatusCode.Conflict, $"second acknowledge: {(int)again.StatusCode} {againText}");
        Assert.Equal("safety_already_acknowledged", (string?)(JsonNode.Parse(againText) as JsonObject)?["code"]);

        await Tq.RunRequestJobsAsync(x.Org, TimeSpan.FromMinutes(600));
        Assert.Equal(2L, await RqQa.AuditCountAsync(fx, x.Org, "requests.request.safety_escalated", id));
        Assert.Equal("0", await fx.RequestColumnAsync(x.Org, plain, "safety_escalated_level"));
        Assert.Equal(0L, await RqQa.AuditCountAsync(fx, x.Org, "requests.request.safety_escalated", plain));
    }

    [Fact] // CO-R7-15-AC3 (freeze trigger, Gate 3): on a withdrawn, safety-flagged, unacknowledged row ww_app may change exactly safety_ack_at, safety_ack_by and safety_escalated_level (RED today: WW001); any other column stays WW001; once acknowledged, or on a withdrawn row that is not flagged, those columns are WW001 as well
    public async Task CO_R7_15_AC3_GivenWithdrawnSafetyRow_WhenAckColumnsOrOtherColumnsUpdated_ThenOnlyAckColumnsWhileUnacknowledged()
    {
        var (x, _, owner) = await ContextAsync(fx, "r7-2b-wd-frz");
        var id = await Tq.StaffRequestAsync(x, owner.Client, safety: true);
        var plain = await Tq.StaffRequestAsync(x, owner.Client);
        await Tq.ActOkAsync(owner.Client, id, "withdraw");
        await Tq.ActOkAsync(owner.Client, plain, "withdraw");

        var escalated = await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, "UPDATE app.work_request SET safety_escalated_level = 1, row_version = row_version + 1 WHERE id = @i", ("i", id)));
        Assert.Equal(1, escalated);
        var ackd = await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, "UPDATE app.work_request SET safety_ack_at = now(), safety_ack_by = @u, row_version = row_version + 1 WHERE id = @i", ("i", id), ("u", x.D.Id)));
        Assert.Equal(1, ackd);

        var other = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.work_request SET description = 'changed after withdraw', row_version = row_version + 1 WHERE id = @i", ("i", id)));
        Assert.Equal("WW001", other.SqlState);
        var mixed = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.work_request SET safety_escalated_level = 1, safety_flag = false, row_version = row_version + 1 WHERE id = @i", ("i", id)));
        Assert.Equal("WW001", mixed.SqlState);
        var notFlagged = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.work_request SET safety_escalated_level = 1, row_version = row_version + 1 WHERE id = @i", ("i", plain)));
        Assert.Equal("WW001", notFlagged.SqlState);

        // acknowledged (committed through the API): the acknowledgement columns are frozen again
        await Tq.ActOkAsync(x.D.Client, id, "ack-safety");
        var reAck = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.work_request SET safety_ack_at = now(), row_version = row_version + 1 WHERE id = @i", ("i", id)));
        Assert.Equal("WW001", reAck.SqlState);
    }
}
