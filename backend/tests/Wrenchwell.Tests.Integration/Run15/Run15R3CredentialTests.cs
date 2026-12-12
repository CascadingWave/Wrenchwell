using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run15.R15c;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R3 REC-31 (periodic check, recall or revision of credentials) and REC-32 (loss management and deauthorization), QA red first.
/// Contracts E1 to E3 of R15c (Run15R3Support.cs) and C2/C3 of R15b. People of the entries: Dana and Rosalie are signers at South; Priya Raman is
/// administrator A, Walter Boyd administrator B, Hana Ito a third administrator; Nadia Cole is administrator A of a second organization (Bravo).
/// Already green from R2 and not repeated here: must_change at sign-in for every tenant (F1603, Run15R2CredentialRequestTests REC20_AC3_F1603_*),
/// second_factor_reset and password_recall lifecycles, self-target 422, expiry, reject and withdraw (REC20_*). Not tested here (reason): the
/// reset-link completion (the token is mailed and stored hashed; Identity/PasswordResetAndSecretsTests covers the public route).
/// </summary>
public sealed class Run15R3CredentialTests(TestDatabase fx)
{
    private Task<Guid> FactorIdAsync(Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.mfa_factor WHERE user_id = @u AND active ORDER BY enrolled_at LIMIT 1", ("u", user)));

    private Task<long> UnusedCodesAsync(Guid org, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.recovery_code WHERE user_id = @u AND used_at IS NULL AND voided_at IS NULL", ("u", user));

    private async Task CodeAsync(Guid org, Guid user)
    {
        await fx.SuperExecAsync("""
            INSERT INTO app.recovery_code (org_id, id, user_id, code_verifier, batch_number, issued_at, created_by, updated_by)
            VALUES (@o, uuidv7(), @u, 'qa-r15-r3-verifier-' || md5(random()::text), 1, now(), @u, @u)
            """, ("o", org), ("u", user));
    }

    // ============================================================================ REC-31

    [Fact] // REC-31-AC1 (red first, spec 4.1 long-session gap): aging 90, Dana's password 80 days old with a session open; day 91 passes in the session: the signing is 403 signature_credential_reset_pending with a records.signature.refused row, nothing signed; her next sign-in answers password_expired
    public async Task REC31_AC1_GivenPasswordAgedDuringSession_WhenSigning_ThenResetPendingRefusedAndSignInExpired()
    {
        var w = await WorldAsync(fx, "r15-31a1");
        var rec = await HoldAsync(w.Dana.Client, w.X, "Cooler 2 sanitation check");
        await SetAgingAsync(fx, w.X.Org, 90);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.credential SET password_set_at = @t WHERE user_id = @u", ("t", Now.AddDays(-80)), ("u", w.Dana.Id));
        Now = Now.AddDays(11);
        await KeepSessionsAsync(fx, w.X.Org);
        var refused = await RowsWithAsync(fx, w.X.Org, Refused, ResetPending);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Dana, rec, 1, F.Both), 403, ResetPending, null, "signing on day 91 in a live session");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        Assert.Equal(refused + 1, await RowsWithAsync(fx, w.X.Org, Refused, ResetPending));
        var json = await ApiClient.JsonAsync(await SignInRawAsync(new ApiClient(Host(fx)), w.X, w.Dana.Email, fx.Password));
        Assert.Equal("password_expired", (string?)json["status"]);
    }

    [Fact] // REC-31-AC1 control: the same signer with a password 80 days old (not aged) signs in the live session; no refusal row
    public async Task REC31_AC1_Control_GivenPasswordNotAged_WhenSigning_ThenSigned()
    {
        var w = await WorldAsync(fx, "r15-31a1c");
        var rec = await HoldAsync(w.Dana.Client, w.X, "Cooler 2 sanitation check");
        await SetAgingAsync(fx, w.X.Org, 90);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.credential SET password_set_at = @t WHERE user_id = @u", ("t", Now.AddDays(-80)), ("u", w.Dana.Id));
        await SignOkAsync(fx, w.Dana, rec, 1, F.Both);
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec));
    }

    [Fact] // REC-31-AC2 (red first): Priya requests a password_recall of Rosalie, Walter approves: her sessions end, her live session cannot sign, the old password never signs in, a reset is issued, must_change true, identity.credential.recalled audited and credential.recalled sent to her
    public async Task REC31_AC2_GivenRecallApproved_WhenOldCredentialUsed_ThenRefusedAndRecalledAudited()
    {
        var w = await WorldAsync(fx, "r15-31a2");
        var rec = await HoldAsync(w.Rosalie.Client, w.X, "Cooler 2 sanitation check");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Rosalie.Id, PasswordRecall));
        await R9Calc.OkAsync(await ApproveReqAsync(w.X.AdminB, id), "Walter approves the recall");
        Assert.Equal(0L, await LiveSessionsAsync(fx, w.X.Org, w.Rosalie.Id));
        var sign = await SignAsync(fx, w.Rosalie, rec, 1, F.Both);
        Assert.False(sign.IsSuccessStatusCode, $"the old session cannot sign: {(int)sign.StatusCode}");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        var json = await ApiClient.JsonAsync(await SignInRawAsync(new ApiClient(Host(fx)), w.X, w.Rosalie.Email, fx.Password));
        Assert.True((string?)json["status"] is "password_expired" or "failed" or "invalid_credentials", "the old password never signs in: " + json.ToJsonString());
        Assert.True(await MustChangeOfAsync(fx, w.X.Org, w.Rosalie.Id));
        Assert.True(await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.password_reset_request WHERE user_id = @u", ("u", w.Rosalie.Id)) >= 1, "a reset is issued");
        Assert.True(await R9Calc.AuditAsync(fx, w.X.Org, Recalled, w.Rosalie.Id) + await RowsWithAsync(fx, w.X.Org, Recalled, w.Rosalie.Id.ToString()) >= 1, "identity.credential.recalled names Rosalie");
        Assert.True(await NoticesAsync(fx, w.X.Org, NoticeRecalled, w.Rosalie.Id) >= 1, "credential.recalled reaches Rosalie");
    }

    [Fact] // REC-31-AC4 (red first): aging already 365 is kept when regulated_records is switched on (no 90 written); with aging 90 and Dana's password 100 days old sign-in is password_expired; the periodic-review policy drafted by Priya cannot be approved by Priya (409 approver_must_differ); approved by Walter, aging stops blocking her sign-in and the approval names Walter
    public async Task REC31_AC4_GivenPeriodicPolicyApprovedBySecondAdmin_WhenAgedPasswordSignsIn_ThenNotBlocked()
    {
        var w = await WorldAsync(fx, "r15-31a4");
        Assert.Equal(365, await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<int?>(c, "SELECT password_aging_days FROM app.tenant_configuration")));
        await SetAgingAsync(fx, w.X.Org, 90);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.credential SET password_set_at = @t WHERE user_id = @u", ("t", Now.AddDays(-100)), ("u", w.Dana.Id));
        Assert.Equal("password_expired", (string?)(await ApiClient.JsonAsync(await SignInRawAsync(new ApiClient(Host(fx)), w.X, w.Dana.Email, fx.Password)))["status"]);

        var draft = await DraftSettingAsync(w.X.AdminA, KeyPeriodic, null, true, "2027-01-18", "Counsel agreed the periodic credential review (QA)");
        var draftId = R9Calc.Id(await R9Calc.OkAsync(draft, "Priya drafts the periodic review mode"));
        await R9Calc.RefusedAsync(await ApproveSettingAsync(w.X.AdminA, draftId), 409, "approver_must_differ", null, "Priya approves her own draft");
        await R9Calc.OkAsync(await ApproveSettingAsync(w.X.AdminB, draftId), "Walter approves");
        Assert.True(await fx.CountAsync(w.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'config.packsetting.approved' AND actor_id = @b", ("b", w.X.O.Admin2Id)) >= 1, "the approval names Walter");

        var after = await ApiClient.JsonAsync(await SignInRawAsync(new ApiClient(Host(fx)), w.X, w.Dana.Email, fx.Password));
        Assert.Equal("mfa_required", (string?)after["status"]);
    }

    [Fact] // REC-31-AC5 (isolation): Nadia (Bravo administrator) posts a recall for Alpha's Rosalie: the unknown-id 404 and no request row in either organization
    public async Task REC31_AC5_GivenForeignAdministrator_WhenRecallPosted_Then404AndNoRows()
    {
        var w = await WorldAsync(fx, "r15-31a5");
        var bravo = await WorldAsync(fx, "r15-31a5b");
        var res = await RequestAsync(bravo.X.AdminA, w.Rosalie.Id, PasswordRecall);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(0L, await ReqRowsAsync(fx, w.X.Org, w.Rosalie.Id));
        Assert.Equal(0L, await fx.CountAsync(bravo.X.Org, "SELECT count(*) FROM app.credential_reset_request"));
    }

    [Fact] // REC-31-AC5 (race of a credential change against signing, F1603 at signing): must_change is set while Dana signs, ten times: each signing either stores its signature or is 403 signature_credential_reset_pending, never both and never anything else
    public async Task REC31_AC5_GivenMustChangeRacingSigning_WhenRepeated_ThenEachAttemptOneOutcome()
    {
        var w = await WorldAsync(fx, "r15-31a5r");
        for (var i = 0; i < 10; i++)
        {
            await MustChangeAsync(fx, w.Dana.Id, false);
            var rec = await HoldAsync(w.Dana.Client, w.X, $"Race {i}");
            var sign = SignAsync(fx, w.Dana, rec, 1, F.Both);
            await Task.WhenAll(sign, MustChangeAsync(fx, w.Dana.Id, true));
            var res = await sign;
            var stored = await SigCountAsync(fx, w.X.Org, rec);
            if (res.IsSuccessStatusCode) Assert.Equal(1L, stored);
            else
            {
                await R9Calc.RefusedAsync(res, 403, ResetPending, null, $"race {i}");
                Assert.Equal(0L, stored);
            }
        }
    }

    // ============================================================================ REC-32

    [Fact] // REC-32-AC1 (red first): Priya requests factor_deauthorize of Rosalie's authenticator (targetFactorId) with reason "Phone lost on the dock", Walter approves: applied, the factor inactive, every session of hers ended, requested|approved|applied rows; today the kind answers 422 credential_request_kind_not_available
    public async Task REC32_AC1_GivenFactorDeauthorizeApproved_WhenApplied_ThenFactorInactiveAndSessionsEnded()
    {
        var w = await WorldAsync(fx, "r15-32a1");
        var factor = await FactorIdAsync(w.X.Org, w.Rosalie.Id);
        Now = Day16(9);
        var made = await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.X.AdminA, CredReq, new { targetUserId = w.Rosalie.Id, kind = FactorDeauthorize, targetFactorId = factor, reason = "Phone lost on the dock" }), "factor_deauthorize request");
        var id = R9Calc.Id(made);
        Assert.Equal("pending", R9Calc.S(made, "status"));
        Assert.Equal(factor.ToString(), R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "target_factor_id"));
        await R9Calc.OkAsync(await ApproveReqAsync(w.X.AdminB, id), "Walter approves");
        Assert.False(await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<bool>(c, "SELECT active FROM app.mfa_factor WHERE id = @f", ("f", factor))));
        Assert.Equal(0L, await LiveSessionsAsync(fx, w.X.Org, w.Rosalie.Id));
        foreach (var a in new[] { ReqRequested, ReqApproved, ReqApplied }) Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, a, id));
    }

    [Fact] // REC-32-AC1 (negative): factor_deauthorize naming Dana's factor for target Rosalie is 422 (never the kind-not-available code) and no row
    public async Task REC32_AC1_GivenAnotherPersonsFactor_WhenDeauthorizeRequested_Then422AndNoRow()
    {
        var w = await WorldAsync(fx, "r15-32a1n");
        var danaFactor = await FactorIdAsync(w.X.Org, w.Dana.Id);
        var res = await R9Calc.OpPostAsync(w.X.AdminA, CredReq, new { targetUserId = w.Rosalie.Id, kind = FactorDeauthorize, targetFactorId = danaFactor, reason = "Phone lost on the dock" });
        var body = await R9Calc.RefusedAsync(res, 422, null, null, "another person's factor");
        Assert.DoesNotContain(KindNotAvailable, body, StringComparison.Ordinal);
        Assert.Equal(0L, await ReqRowsAsync(fx, w.X.Org, w.Rosalie.Id));
        Assert.True(await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<bool>(c, "SELECT active FROM app.mfa_factor WHERE id = @f", ("f", danaFactor))));
    }

    [Fact] // REC-32-AC2 (red first): recovery_codes_void of signer Rosalie approved by Walter: her unused recovery codes are voided, the answer and the audit rows carry no secret (no verifier, password, token or code text)
    public async Task REC32_AC2_GivenRecoveryCodesVoidApproved_WhenApplied_ThenCodesVoidedAndNoSecretShown()
    {
        var w = await WorldAsync(fx, "r15-32a2");
        await CodeAsync(w.X.Org, w.Rosalie.Id);
        Assert.True(await UnusedCodesAsync(w.X.Org, w.Rosalie.Id) >= 1);
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Rosalie.Id, CodesVoid));
        var approved = await ApproveReqAsync(w.X.AdminB, id);
        var text = await approved.Content.ReadAsStringAsync();
        Assert.True(approved.IsSuccessStatusCode, $"Walter approves: {(int)approved.StatusCode} {text}");
        Assert.Equal(0L, await UnusedCodesAsync(w.X.Org, w.Rosalie.Id));
        var audit = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(string_agg(coalesce(new_value::text, ''), ' '), '') FROM audit.audit_event WHERE action LIKE 'identity.credential%'"));
        foreach (var t in new[] { text, audit })
        {
            Assert.DoesNotContain("qa-r15-r3-verifier", t, StringComparison.Ordinal);
            Assert.DoesNotContain(fx.Password, t, StringComparison.Ordinal);
            Assert.DoesNotContain("token", t, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // REC-32-AC3 (negative): Priya approves her own factor_deauthorize request: 409 second_administrator_required (F1602: the R3 entry's 403 separate_approver_required is R2's built code) and the row stays pending; a request about herself is 422 credential_self_target
    public async Task REC32_AC3_GivenRequesterApproves_WhenOwnRequest_ThenRefusedAndPending()
    {
        var w = await WorldAsync(fx, "r15-32a3");
        var factor = await FactorIdAsync(w.X.Org, w.Rosalie.Id);
        var id = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.X.AdminA, CredReq, new { targetUserId = w.Rosalie.Id, kind = FactorDeauthorize, targetFactorId = factor, reason = "Phone lost on the dock" }), "request"));
        var res = await ApproveReqAsync(w.X.AdminA, id);
        Assert.True((int)res.StatusCode is 403 or 409, $"the requester approves: {(int)res.StatusCode}");
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        await R9Calc.RefusedAsync(await RequestAsync(w.X.AdminA, w.X.AdminAId, CodesVoid), 422, SelfTarget, null, "a request about oneself");
    }

    [Fact] // REC-32-AC3 (red first): Delta's only administrator requests recovery_codes_void for a signer: applied at once with single_administrator true and the flag in the applied audit row
    public async Task REC32_AC3_GivenSoleAdministrator_WhenCodesVoidRequested_ThenAppliedAndFlagged()
    {
        var w = await WorldAsync(fx, "r15-32a3s");
        await SoleAdminAsync(fx, w.X);
        await CodeAsync(w.X.Org, w.Rosalie.Id);
        var made = await RequestOkAsync(w.X.AdminA, w.Rosalie.Id, CodesVoid);
        Assert.Equal("applied", R9Calc.S(made, "status"));
        Assert.Equal("true", R9Calc.S(await ReqRowAsync(fx, w.X.Org, R9Calc.Id(made)), "single_administrator"));
        Assert.True(await RowsWithAsync(fx, w.X.Org, ReqApplied, "single_administrator") >= 1);
        Assert.Equal(0L, await UnusedCodesAsync(w.X.Org, w.Rosalie.Id));
    }

    [Fact] // REC-32-AC4 (isolation and non-person actors): Nadia (Bravo) approves Alpha's request id: 404, the row stays pending, nothing in Bravo; an automation rule and a service account creating a request are refused 403 with identity.credentialreset.refused carrying the actor kind; control: Priya reads her own request (200)
    public async Task REC32_AC4_GivenForeignAdminAndNonPersonActors_WhenActing_Then404And403()
    {
        var w = await WorldAsync(fx, "r15-32a4");
        var bravo = await WorldAsync(fx, "r15-32a4b");
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Rosalie.Id, PasswordRecall));
        Assert.Equal(HttpStatusCode.NotFound, (await ApproveReqAsync(bravo.X.AdminA, id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.X.AdminA.GetAsync($"{CredReq}/{id}")).StatusCode);
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal(0L, await fx.CountAsync(bravo.X.Org, "SELECT count(*) FROM app.credential_reset_request"));

        foreach (var (kind, db) in new[] { (ActorKind.Rule, "rule"), (ActorKind.ServiceAccount, "service_account") })
        {
            var ex = await ActAsync(w.X.Org, kind, Guid.CreateVersion7(), "CredentialRequestService", "CreateAsync", null,
                new { targetUserId = w.Dana.Id, kind = CodesVoid, reason = "Automated reset attempt (QA)" });
            Assert.True(ex is CodedException { Status: 403 }, $"{kind} is refused 403: {ex?.GetType().Name} {ex?.Message}");
            Assert.True(await RowsByActorKindAsync(fx, w.X.Org, ReqRefused, db) >= 1, $"the refusal row carries actor_kind {db}");
        }

        Assert.Equal(0L, await ReqRowsAsync(fx, w.X.Org, w.Dana.Id));
        Assert.Equal(HttpStatusCode.OK, (await w.X.AdminA.GetAsync($"{CredReq}/{id}")).StatusCode);
    }

    [Fact] // REC-32-AC5 (red first, concurrency): a pending factor_deauthorize and Walter and Hana approving at the same instant, three fresh requests: one applies each time, the other 409 request_not_pending, one applied row per request
    public async Task REC32_AC5_GivenTwoApprovers_WhenRacing_ThenOneAppliesPerRequest()
    {
        var w = await WorldAsync(fx, "r15-32a5");
        var hana = await ThirdAdminAsync(fx, w.X, "Hana");
        for (var i = 0; i < 3; i++)
        {
            var who = i % 2 == 0 ? w.Rosalie : w.Dana;
            var factor = await FactorIdAsync(w.X.Org, who.Id);
            var id = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.X.AdminA, CredReq, new { targetUserId = who.Id, kind = FactorDeauthorize, targetFactorId = factor, reason = "Phone lost on the dock" }), $"request {i}"));
            var results = await Task.WhenAll(ApproveReqAsync(w.X.AdminB, id), ApproveReqAsync(hana.Client, id));
            Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
            await R9Calc.RefusedAsync(results.Single(r => !r.IsSuccessStatusCode), 409, NotPending, null, $"the second approval {i}");
            Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, id));
            Assert.False(await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<bool>(c, "SELECT active FROM app.mfa_factor WHERE id = @f", ("f", factor))));
            if (who == w.Rosalie)
            {
                // a fresh factor for the next round (harness): the factor row re-activated
                await fx.SuperExecWithoutTriggersAsync("UPDATE app.mfa_factor SET active = true WHERE id = @f", ("f", factor));
            }
        }
    }

    [Fact] // REC-32 spec 4.1 (red first): Rosalie removes one of her two factors in one session: her other session ends, the current one stays, identity.credential.deauthorized audited; removing her last factor stays refused
    public async Task REC32_OwnRemoval_GivenTwoSessions_WhenFactorRemoved_ThenOtherSessionEndsAndAudited()
    {
        var w = await WorldAsync(fx, "r15-32own");
        var second = await SignInAgainAsync(fx, w.X, w.Rosalie);
        var copy = await R9Calc.RowCopyAsync(fx, w.X.Org, "mfa_factor", o => { o["kind"] = "passkey"; o["label"] = "QA second factor"; o["secret_enc"] = null; }, "user_id = @u", ("u", w.Rosalie.Id));
        await fx.SuperExecAsync(await R9Calc.InsertCopySqlAsync(fx, "mfa_factor"), ("j", copy));
        var passkey = Guid.Parse((string)JsonNode.Parse(copy)!["id"]!);
        Assert.Equal(2L, await LiveSessionsAsync(fx, w.X.Org, w.Rosalie.Id));

        await R9Calc.OkAsync(await w.Rosalie.Client.PostAsync($"{R15c.Api}/account/mfa/{passkey}/remove", new { }), "Rosalie removes the passkey");
        Assert.Equal(1L, await LiveSessionsAsync(fx, w.X.Org, w.Rosalie.Id));
        Assert.Equal(HttpStatusCode.OK, (await w.Rosalie.Client.GetAsync($"{R15c.Api}/account/mfa")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await second.GetAsync($"{R15c.Api}/account/mfa")).StatusCode);
        Assert.True(await R9Calc.AuditAsync(fx, w.X.Org, Deauthorized) >= 1, "identity.credential.deauthorized");
        var last = await FactorIdAsync(w.X.Org, w.Rosalie.Id);
        Assert.False((await w.Rosalie.Client.PostAsync($"{R15c.Api}/account/mfa/{last}/remove", new { })).IsSuccessStatusCode, "the last factor is never removed");
    }
}
