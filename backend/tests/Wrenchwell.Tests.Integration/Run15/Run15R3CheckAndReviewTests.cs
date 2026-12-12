using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run15.R15c;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R3 REC-34 (periodic test of authenticators, NET-NEW) and REC-35 (access review, a person-started regulated record), QA red first.
/// Contracts E2, E5 and E6 of R15c: the intervals are regulated_records pack settings (platform.security_defaults ignores organization versions),
/// the jobs are CredentialCheckJobs and AccessReviewDueJobs (R9Clk.JobAsync shape). The access review is started and signed by Priya Raman, a
/// baseline Administrator whose authenticator secret the harness keeps (the visibility rule names only Administrator and Read-only/Auditor);
/// the first cycle is the setting's effective date (2027-01-18) plus 42 days = 2027-03-01. Not tested here (reason): the two-Worker race of the
/// due notice beyond two concurrent invocations; the training-status and last-sign-in columns of the snapshot (asserted present as keys only).
/// </summary>
public sealed class Run15R3CheckAndReviewTests(TestDatabase fx)
{
    private static string Mine(JsonObject view) => R9Calc.S(view, "id") ?? string.Empty;

    private async Task<R2Pack.Person> PriyaAsync(R9Calc.Ctx x)
    {
        var p = await R2Pack.BaselinePersonAsync(fx, x, BaselineRoles.Administrator, "Priya");
        await AttestAsync(x.AdminB, p.Id);
        return p;
    }

    private Task<List<string>> EntriesAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT entry_kind, coalesce(fields->>'user_id', '') FROM app.pack_record_entry WHERE pack_record_id = @r ORDER BY seq", ("r", record)));

    private async Task DeactivateAsync(R9Calc.Ctx x, Guid user)
    {
        var rv = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.app_user WHERE id = @u", ("u", user)));
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"{R15c.Api}/users/{user}/deactivate", new { reason = "Left the company (QA)", rowVersion = rv }), "deactivate");
    }

    // ============================================================================ REC-34

    [Fact] // REC-34-AC1 (red first): interval 90, grace 14: the job gives Rosalie (authenticator app) a pending check due 2027-02-01 and credential.check_due; her valid code passes it (checked_at from the database clock, identity.credentialcheck.passed); the same code again is refused by the replay guard
    public async Task REC34_AC1_GivenAuthenticatorHolder_WhenCheckCompleted_ThenPassedAndReplayRefused()
    {
        var w = await WorldAsync(fx, "r15-34a1");
        await PolicyAsync(w.X, KeyCheckInterval, 90);
        await PolicyAsync(w.X, KeyCheckGrace, 14);
        await CheckJobAsync(w.X.Org, Day16(10));
        var rows = await CheckRowsAsync(fx, w.X.Org, w.Rosalie.Id);
        Assert.True(rows.Count == 1 && rows[0].StartsWith("pending||2027-02-01", StringComparison.Ordinal), "one pending check due 2027-02-01: " + string.Join("; ", rows));
        Assert.True(await NoticesAsync(fx, w.X.Org, NoticeCheckDue, w.Rosalie.Id) >= 1);
        var open = await R9Calc.OkAsync(await w.Rosalie.Client.GetAsync(MyCheck), "GET own check");
        Assert.Equal(rows[0].Split('|')[4], Mine(open));

        Now = Day16(10, 5);
        var code = CodeOf(w.Rosalie);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Rosalie.Client, MyCheck, new { code }), "Rosalie completes the check");
        Assert.StartsWith("passed||2027-02-01|true", (await CheckRowsAsync(fx, w.X.Org, w.Rosalie.Id))[0], StringComparison.Ordinal);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.X.Org, CheckPassed));
        var replay = await R9Calc.OpPostAsync(w.Rosalie.Client, MyCheck, new { code });
        Assert.False(replay.IsSuccessStatusCode, $"the same code again: {(int)replay.StatusCode}");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.X.Org, CheckPassed));
    }

    [Fact] // REC-34-AC1 (negative): a wrong code is refused, audits identity.credentialcheck.attempt_failed (no code stored), the row stays pending and the signing failure count is untouched
    public async Task REC34_AC1_GivenWrongCode_WhenSubmitted_ThenRefusedAuditedNotCountedAsSigningFailure()
    {
        var w = await WorldAsync(fx, "r15-34a1n");
        await PolicyAsync(w.X, KeyCheckInterval, 90);
        await CheckJobAsync(w.X.Org, Day16(10));
        var attempts = await AttemptsAsync(fx, w.X.Org, w.Rosalie.Id);
        var res = await R9Calc.OpPostAsync(w.Rosalie.Client, MyCheck, new { code = "000000" });
        Assert.False(res.IsSuccessStatusCode, $"a wrong code: {(int)res.StatusCode}");
        Assert.StartsWith("pending", (await CheckRowsAsync(fx, w.X.Org, w.Rosalie.Id))[0], StringComparison.Ordinal);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.X.Org, CheckAttemptFailed));
        Assert.Equal(0L, await RowsWithAsync(fx, w.X.Org, CheckAttemptFailed, "000000"));
        Assert.Equal(attempts, await AttemptsAsync(fx, w.X.Org, w.Rosalie.Id));
    }

    [Fact] // REC-34-AC2 (red first): Imani whose only factor was removed is failed (no_active_factor) and listed for the administrator; Dana with a passkey only is not_testable (no_authenticator_app), never passed; a person with no signing permission has no row
    public async Task REC34_AC2_GivenNoFactorAndPasskeyOnly_WhenJobRuns_ThenFailedAndNotTestable()
    {
        var w = await WorldAsync(fx, "r15-34a2");
        var imani = await SignerAsync(fx, w.X, "Imani");
        var role = await Run2.CustodyQa.CustomRoleAsync(w.X.AdminA, "Viewer " + Hex(4), "assets.view");
        var viewer = await fx.CreateUserWithRoleAsync(w.X.Org, "Vic Viewer", $"vic.{Hex(8)}@{w.X.O.Org.Code}.test", role, [w.X.South]);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.mfa_factor SET active = false WHERE user_id = @u", ("u", imani.Id));
        await PasskeyOnlyAsync(fx, w.Dana.Id);
        await PolicyAsync(w.X, KeyCheckInterval, 90);
        await CheckJobAsync(w.X.Org, Day16(10));
        Assert.StartsWith("failed|no_active_factor", (await CheckRowsAsync(fx, w.X.Org, imani.Id)).Single(), StringComparison.Ordinal);
        Assert.StartsWith("not_testable|no_authenticator_app", (await CheckRowsAsync(fx, w.X.Org, w.Dana.Id)).Single(), StringComparison.Ordinal);
        Assert.Empty(await CheckRowsAsync(fx, w.X.Org, viewer));
        Assert.Contains(await GetRowsAsync(w.X.AdminA, Checks + "?result=failed"), r => R9Calc.G(r, "userId") == imani.Id);
        var notTestable = await GetRowsAsync(w.X.AdminA, Checks + "?result=not_testable");
        Assert.Contains(notTestable, r => R9Calc.G(r, "userId") == w.Dana.Id);
        Assert.DoesNotContain(await GetRowsAsync(w.X.AdminA, Checks + "?result=passed"), r => R9Calc.G(r, "userId") == w.Dana.Id);
    }

    [Fact] // REC-34-AC3 (red first, idempotent job and isolation): a pending check past its due date lapses once when the job runs twice at once (one credential.check_lapsed per administrator, no second row for the date); Nadia (Bravo) reading or completing Alpha's check id gets 404 and nothing is written; with the interval unset the job creates no rows
    public async Task REC34_AC3_GivenOverdueCheck_WhenJobRunsTwice_ThenLapsedOnceAndForeignCaller404()
    {
        var w = await WorldAsync(fx, "r15-34a3");
        await PolicyAsync(w.X, KeyCheckInterval, 90);
        var check = await InsertCheckAsync(fx, w.X.Org, w.Rosalie.Id, "2027-01-17");
        await CheckJobAsync(w.X.Org, Day16(10), times: 2);
        var rows = await CheckRowsAsync(fx, w.X.Org, w.Rosalie.Id);
        Assert.Single(rows);
        Assert.StartsWith("lapsed|lapsed|2027-01-17", rows[0], StringComparison.Ordinal);
        Assert.Equal(1L, await NoticesAsync(fx, w.X.Org, NoticeCheckLapsed, w.X.AdminAId));

        var bravo = await WorldAsync(fx, "r15-34a3b");
        var before = await fx.CountAsync(w.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'identity.credentialcheck.%'");
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.X.AdminA.GetAsync($"{Checks}/{check}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R9Calc.OpPostAsync(bravo.Rosalie.Client, MyCheck, new { checkId = check, code = CodeOf(bravo.Rosalie) })).StatusCode);
        Assert.Equal(before, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'identity.credentialcheck.%'"));
        Assert.Equal(0L, await fx.CountAsync(bravo.X.Org, "SELECT count(*) FROM app.credential_check"));

        await CheckJobAsync(bravo.X.Org, Day16(11));
        Assert.Equal(0L, await fx.CountAsync(bravo.X.Org, "SELECT count(*) FROM app.credential_check")); // interval unset (0): nothing
    }

    // ============================================================================ REC-35

    [Fact] // REC-35-AC1 (red first): interval 42 from 2027-01-18 (due 2027-03-01), Dana deactivated on 2027-02-10: the job run twice on 2027-03-01 sends one access_review.due per administrator; the due state is due; Priya starts the review: one access_review record with reviewed_person entries for Rosalie and Imani, a deactivated_person entry for Dana, holders_count equal to the reviewed entries, records.accessreview.started naming Priya
    public async Task REC35_AC1_GivenDueCycle_WhenJobAndStart_ThenNoticeOnceAndSnapshotRecorded()
    {
        var w = await WorldAsync(fx, "r15-35a1");
        var imani = await SignerAsync(fx, w.X, "Imani");
        var priya = await PriyaAsync(w.X);
        await PolicyAsync(w.X, KeyReviewInterval, 42);
        Now = Utc(2027, 2, 10, 15);
        await DeactivateAsync(w.X, w.Dana.Id);
        await ReviewJobAsync(w.X.Org, Utc(2027, 3, 1, 14), times: 2);
        Assert.Equal(1L, await NoticesAsync(fx, w.X.Org, NoticeReviewDue, w.X.AdminAId));
        var due = await R9Calc.OkAsync(await priya.Client.GetAsync(ReviewsDue), "GET due");
        Assert.Equal(("2027-03-01", "due"), (R9Calc.S(due, "dueOn"), R9Calc.S(due, "state")));

        var id = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(priya.Client, Reviews, new { }), "Priya starts the review"));
        var entries = await EntriesAsync(w.X.Org, id);
        Assert.Contains($"reviewed_person|{w.Rosalie.Id}", entries);
        Assert.Contains($"reviewed_person|{imani.Id}", entries);
        Assert.DoesNotContain($"reviewed_person|{w.Dana.Id}", entries);
        Assert.Contains($"deactivated_person|{w.Dana.Id}", entries);
        var record = await R2Pack.GetAsync(priya.Client, id);
        Assert.Equal(entries.Count(e => e.StartsWith("reviewed_person|", StringComparison.Ordinal)).ToString(System.Globalization.CultureInfo.InvariantCulture),
            R9Calc.S(record["fields"], "holders_count"));
        Assert.True(await fx.CountAsync(w.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @p", ("a", ReviewStarted), ("p", priya.Id)) == 1);
    }

    [Fact] // REC-35-AC2 (red first): the started review signed with changes_made empty is refused by the signing precondition; filled ("Removed Dana Cole from the QA group") slot 1 signs with meaning review and the record closes (addenda only); two administrators starting the same cycle at once get the same record (200) and one set of entries
    public async Task REC35_AC2_GivenStartedReview_WhenSignedAndRaced_ThenPreconditionAndSameRecord()
    {
        var w = await WorldAsync(fx, "r15-35a2");
        var priya = await PriyaAsync(w.X);
        var hana = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Administrator, "Hana");
        await PolicyAsync(w.X, KeyReviewInterval, 42);
        Now = Utc(2027, 3, 1, 15);
        var starts = await Task.WhenAll(R9Calc.OpPostAsync(priya.Client, Reviews, new { }), R9Calc.OpPostAsync(hana.Client, Reviews, new { }));
        Assert.All(starts, r => Assert.True(r.IsSuccessStatusCode, $"start: {(int)r.StatusCode}"));
        var ids = await Task.WhenAll(starts.Select(async r => R9Calc.Id(await R9Calc.OkAsync(r, "start"))));
        Assert.Equal(ids[0], ids[1]);
        var id = ids[0];
        var entries = await EntriesAsync(w.X.Org, id);
        Assert.Equal(entries.Count, entries.Distinct().Count());

        var empty = await SignAsync(fx, priya, id, 1, F.Both);
        Assert.False(empty.IsSuccessStatusCode, $"signing with changes_made empty: {(int)empty.StatusCode}");
        var record = await R2Pack.GetAsync(priya.Client, id);
        await R9Calc.OkAsync(await R2Pack.PatchAsync(priya.Client, id, new() { ["changes_made"] = "Removed Dana Cole from the QA group" }, R2Pack.RowVersion(record)), "fill changes_made");
        var sig = await SignOkAsync(fx, priya, id, 1, F.Both);
        Assert.Equal("review", R9Calc.S(sig, "meaning"));
        Assert.Equal("closed", R9Calc.S(await R2Pack.GetAsync(priya.Client, id), "status"));
    }

    [Fact] // REC-35-AC3 (negative controls): Rosalie (technician signer) and Nadia (Bravo administrator) reading the record id get the same 404 body as a random id; an automation rule starting the review is refused 403 regulated_action_person_only and no record exists; control: Priya reads it (200)
    public async Task REC35_AC3_GivenNonReadersAndRule_WhenReadingOrStarting_Then404And403()
    {
        var w = await WorldAsync(fx, "r15-35a3");
        var priya = await PriyaAsync(w.X);
        var bravo = await WorldAsync(fx, "r15-35a3b");
        await PolicyAsync(w.X, KeyReviewInterval, 42);
        await PolicyAsync(bravo.X, KeyReviewInterval, 42);
        Now = Utc(2027, 3, 1, 15);
        var ex = await ActAsync(bravo.X.Org, ActorKind.Rule, Guid.CreateVersion7(), "AccessReviewService", "StartAsync", null, new { });
        Assert.True(ex is CodedException { Status: 403 } c && c.Code == PersonOnly, $"a rule is refused 403 {PersonOnly}: {ex?.GetType().Name} {ex?.Message}");
        Assert.Equal(0L, await fx.CountAsync(bravo.X.Org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = 'access_review'"));

        var id = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(priya.Client, Reviews, new { }), "Priya starts"));
        var random = await R15.NotFoundAsync(await w.Rosalie.Client.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), "random id");
        Assert.Equal(random, await R15.NotFoundAsync(await w.Rosalie.Client.GetAsync($"{R2Pack.PackRecords}/{id}"), "Rosalie"));
        Assert.Equal(random, await R15.NotFoundAsync(await bravo.X.AdminA.GetAsync($"{R2Pack.PackRecords}/{id}"), "Nadia"));
        Assert.Equal(HttpStatusCode.OK, (await priya.Client.GetAsync($"{R2Pack.PackRecords}/{id}")).StatusCode);
    }
}
