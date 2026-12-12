using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15d;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R4 REC-48 (written policy and acknowledgment; PD19, RS-1, F1614) and the signing statement setting (REC-48 item 8, RC13), QA red first.
/// Contracts D1 to D3 of R15d. World: R15c E1 (regulated_records on, Dana and Rosalie attested, 2027-01-18). Synthetic data, fixed 2027 dates on
/// the mutable clock. The database-level guards (frozen row, self rule, FORCE RLS) are in Run15PolicyAcknowledgmentIsolationTests.
/// </summary>
public sealed class Run15R4PolicyAckTests(TestDatabase fx)
{
    [Fact] // REC-48-AC1 (red first): revision 1 acknowledged, revision 2 takes effect the next day: Dana's part11 signing is refused 409 policy_ack_required naming revision 2 (records.signature.refused); her pending list shows revision 2 in force; she acknowledges it with the stored hash and signs; the row shows Dana, revision 2, the DB time and the hash
    public async Task REC48_AC1_GivenNewRevisionInForce_WhenSigningBeforeAck_ThenRefusedUntilAcknowledged()
    {
        var w = await R15c.WorldAsync(fx, "r15-48a1");
        var doc = await PolicyAsync(fx, w.X);
        await AckOkAsync(fx, w.X, w.Dana, doc, 1);
        await ReviseAsync(fx, w.X, doc, Day(1, 19));
        Now = Local(19, 9);
        var rec = await Part11RecordAsync(w.X, w.Dana.Client, "CA-48");

        var body = await R9Calc.RefusedAsync(await SignAsync(fx, w.Dana, rec, 1, F.Both), 409, AckRequired, null, "signing before revision 2 is acknowledged");
        Assert.Contains(doc.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"revisionNo\":2", body.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        Assert.True(await RefusedWithAsync(fx, w.X.Org, rec, AckRequired) >= 1, "records.signature.refused names policy_ack_required");

        var pending = await R9Calc.ListAsync(w.Dana.Client, Pending);
        var item = pending.SingleOrDefault(p => R9Calc.G(p, "documentId") == doc);
        Assert.True(item is not null && (int?)item["revisionNo"] == 2 && R9Calc.S(item, "state") == "in_force", "pending lists revision 2 in force: " + string.Join(", ", pending.Select(p => p.ToJsonString())));

        var hash = await FileHashAsync(fx, w.X.Org, doc, 2);
        var created = await R9Calc.OkAsync(await AckAsync(w.Dana.Client, doc, 2, hash.ToUpperInvariant()), "acknowledge revision 2 (hash compared case-insensitively)");
        var db = await R15c.DbNowAsync(fx);
        var rows = await AckRowsAsync(fx, w.X.Org, w.Dana.Id, doc);
        Assert.Equal(["1", "2"], rows.Select(r => r.Split('|')[0]));
        var two = rows[1].Split('|');
        Assert.Equal(hash, two[1]);
        Assert.True(Math.Abs((DateTimeOffset.Parse(two[2], System.Globalization.CultureInfo.InvariantCulture) - db).TotalMinutes) < 5, $"acknowledged_at is the DB clock ({two[2]} vs {db:o}), never the mutable API clock {Now:o}");
        Assert.True(two[3].Length > 0, "the session that acknowledged is stored");
        Assert.True(R9Calc.G(created, "id") is not null, "the answer carries the row id: " + created.ToJsonString());
        Assert.Equal(2L, await R9Calc.AuditAsync(fx, w.X.Org, Acknowledged));

        await R9Calc.OkAsync(await SignAsync(fx, w.Dana, rec, 1, F.Both), "signing after the acknowledgment");
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec));
    }

    [Fact] // REC-48-AC1 / PD19 (red first): a revision approved but not yet effective is listed upcoming and not required; once its date comes the earlier acknowledgment no longer satisfies it; the current revision and a wrong hash are refused
    public async Task REC48_AC1_GivenUpcomingRevision_WhenListedThenEffective_ThenRequiredOnlyFromItsDate()
    {
        var w = await R15c.WorldAsync(fx, "r15-48up");
        var doc = await PolicyAsync(fx, w.X);
        await AckOkAsync(fx, w.X, w.Dana, doc, 1);
        await ReviseAsync(fx, w.X, doc, Day(1, 25));
        var rec = await Part11RecordAsync(w.X, w.Dana.Client, "CA-48U");
        var upcoming = (await R9Calc.ListAsync(w.Dana.Client, Pending)).SingleOrDefault(p => R9Calc.G(p, "documentId") == doc && (int?)p["revisionNo"] == 2);
        Assert.True(upcoming is not null && R9Calc.S(upcoming, "state") == "upcoming", "revision 2 is listed upcoming");
        await R9Calc.RefusedAsync(await AckAsync(w.Dana.Client, doc, 2, await FileHashAsync(fx, w.X.Org, doc, 2)), 409, NotCurrent, null, "revision 2 is not the revision in force yet");
        await R9Calc.OkAsync(await SignAsync(fx, w.Dana, rec, 1, F.Both), "revision 1 acknowledged and in force: Dana signs");

        Now = Local(25, 9);
        var later = await SlottedAsync(w.Dana.Client, w.X, "CA-48V-" + Hex(4));
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Dana, later, 1, F.Both), 409, AckRequired, null, "revision 2 in force: the revision 1 acknowledgment does not satisfy it (PD19)");
        await R9Calc.RefusedAsync(await AckAsync(w.Dana.Client, doc, 2, new string('0', 64)), 422, FileChanged, null, "a hash that is not the stored file's");
        await R9Calc.RefusedAsync(await AckAsync(w.Dana.Client, doc, 2, await FileHashAsync(fx, w.X.Org, doc, 2), confirm: false), 422, null, null, "confirm false");
        Assert.Equal(["1"], (await AckRowsAsync(fx, w.X.Org, w.Dana.Id, doc)).Select(r => r.Split('|')[0]));
    }

    [Fact] // REC-48-AC2 (red first): a shared-device session is refused 403 policy_ack_shared_device; a second device gives one row and one 409 already_acknowledged carrying the first row's id; an API key, a rule and an import batch are refused 403 regulated_action_person_only with one identity.policyack.refused row each and nothing stored; a simple slot signs without the acknowledgment
    public async Task REC48_AC2_GivenReplaySharedDeviceAndNonPersons_WhenAcknowledging_ThenOneRowAndRefusals()
    {
        var w = await R15c.WorldAsync(fx, "r15-48a2");
        var doc = await PolicyAsync(fx, w.X);
        var hash = await FileHashAsync(fx, w.X.Org, doc, 1);

        var shared = await SignInAgainAsync(fx, w.X, w.Dana, shared: true);
        await R9Calc.RefusedAsync(await AckAsync(shared, doc, 1, hash), 403, SharedDevice, null, "shared-device session");
        Assert.Empty(await AckRowsAsync(fx, w.X.Org, w.Dana.Id, doc));

        var second = await SignInAgainAsync(fx, w.X, w.Dana);
        var first = R9Calc.Id(await R9Calc.OkAsync(await AckAsync(w.Dana.Client, doc, 1, hash), "the first acknowledgment"));
        var lost = await R9Calc.RefusedAsync(await AckAsync(second, doc, 1, hash), 409, AlreadyAcked, null, "the second device (sequential replay; the unique key and the xact lock carry the race)");
        Assert.Contains(first.ToString(), lost, StringComparison.OrdinalIgnoreCase);
        Assert.Single(await AckRowsAsync(fx, w.X.Org, w.Dana.Id, doc));

        foreach (var (kind, source, db) in new[] { (ActorKind.ServiceAccount, "api", "service_account"), (ActorKind.Rule, "rule", "rule"), (ActorKind.User, "import_batch", "user") })
        {
            var seq = await SeqAsync(fx, w.X.Org);
            var ex = await ActAsync(w.X.Org, kind, w.Rosalie.Id, source, "PolicyAcknowledgmentService", "AcknowledgeAsync",
                new { documentId = doc, revisionNo = 1, fileSha256 = hash, confirm = true }, [doc], [hash], 1, true);
            Assert.True(Is(ex, 403, "regulated_action_person_only"), $"{kind}/{source}: 403 regulated_action_person_only, got {Show(ex)}");
            var rows = await SinceOfAsync(fx, w.X.Org, seq, AckRefused);
            Assert.True(rows.Count == 1 && rows[0].Split('|')[1] == db, $"{kind}/{source}: one {AckRefused} row with actor_kind {db}: {string.Join(" || ", rows)}");
        }

        Assert.Empty(await AckRowsAsync(fx, w.X.Org, w.Rosalie.Id, doc));
        var hold = await R15c.HoldAsync(w.Rosalie.Client, w.X, "Cooler 3 sanitation check");
        await R9Calc.OkAsync(await SignAsync(fx, w.Rosalie, hold, 1, F.Both), "a simple-level slot is never gated by the policy (control)");
    }

    [Fact] // REC-48-AC3 (red first): Nadia (Bravo) posting an acknowledgment of Alpha's document gets the unknown 404 (same body as a missing document) and her list is empty; with policy_ack_block false (A drafts, B approves) Dana signs a part11 slot without acknowledging; the drafter cannot approve her own draft
    public async Task REC48_AC3_GivenForeignCallerAndBlockOff_WhenActing_Then404AndSigningOpen()
    {
        var w = await R15c.WorldAsync(fx, "r15-48a3");
        var doc = await PolicyAsync(fx, w.X);
        var hash = await FileHashAsync(fx, w.X.Org, doc, 1);
        var b = await R15c.WorldAsync(fx, "r15-48a3b");
        var random = await R15.NotFoundAsync(await AckAsync(b.X.AdminA, Guid.CreateVersion7(), 1, hash), "random document");
        Assert.Equal(random, await R15.NotFoundAsync(await AckAsync(b.X.AdminA, doc, 1, hash), "Nadia acknowledges Alpha's policy"));
        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.policy_acknowledgment"));
        Assert.Empty(await R9Calc.ListAsync(b.X.AdminA, $"{Acks}?documentId={doc}"));

        var rec = await Part11RecordAsync(w.X, w.Dana.Client, "CA-48C");
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Dana, rec, 1, F.Both), 409, AckRequired, null, "block on by default (protected setting default true)");
        var draft = R9Calc.Id(await R9Calc.OkAsync(await R15b.DraftSettingAsync(w.X.AdminA, KeyAckBlock, null, false, "2027-01-18", "Policy roll-out phase, warn only (QA)"), "draft block off"));
        await R9Calc.RefusedAsync(await R15b.ApproveSettingAsync(w.X.AdminA, draft), 409, "approver_must_differ", null, "the drafter approves");
        await R9Calc.OkAsync(await R15b.ApproveSettingAsync(w.X.AdminB, draft), "B approves block off");
        await R9Calc.OkAsync(await SignAsync(fx, w.Dana, rec, 1, F.Both), "block off: Dana signs without the acknowledgment");
    }

    [Fact] // REC-48 item 8 / RC13 (red first): the customer's own statement (protected setting signing_statement_text, A drafts, B approves) is the statement of the signing policy, code customer, ahead of the placeholder content item; before approval no statement is shown
    public async Task REC48_Statement_GivenCustomerTextApproved_WhenPolicyRead_ThenCustomerStatementShown()
    {
        var w = await R15c.WorldAsync(fx, "r15-48st");
        var rec = await Part11RecordAsync(w.X, w.Dana.Client, "CA-48S");
        const string text = "I sign this record as my own act and I am accountable for it (QA synthetic statement).";
        var draft = R9Calc.Id(await R9Calc.OkAsync(await R15b.DraftSettingAsync(w.X.AdminA, KeyStatement, null, text, "2027-01-18", "Quality approved our own signing statement (QA)"), "draft the statement"));
        var before = await R9Calc.OkAsync(await w.Dana.Client.GetAsync($"{PackRecords}/{rec}/signature-policy?slotNo=1"), "policy before approval");
        Assert.True(before["statement"] is null, "a draft is not in force: no statement: " + before.ToJsonString());
        await R9Calc.OkAsync(await R15b.ApproveSettingAsync(w.X.AdminB, draft), "B approves the statement");
        var policy = await R9Calc.OkAsync(await w.Dana.Client.GetAsync($"{PackRecords}/{rec}/signature-policy?slotNo=1"), "policy after approval");
        var statement = policy["statement"] as JsonObject;
        Assert.True(statement is not null && R9Calc.S(statement, "text") == text && R9Calc.S(statement, "code") == "customer", "the customer statement: " + policy.ToJsonString());
    }
}
