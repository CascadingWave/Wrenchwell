using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R2 REC-20 (QA, red first): use of a signature by anyone else needs two people. Fork F1602 governs (R3 names: app.credential_reset_request
/// M266, routes /credential-requests, kinds password_recall and second_factor_reset, codes request_already_pending, request_not_pending,
/// request_expired, second_administrator_required 409, credential_self_target 422, events identity.credentialreset.*), F1603 (must_change at sign-in
/// and at signing for every tenant). Contract C2/C3 of R15b. The organization of R9Clk has three administrators (A Imani, B Lee, the Main Plant
/// administrator); the sole-administrator world deactivates the other two (harness). Not tested here (reason): the reset link itself (the token
/// is stored hashed and is mailed; the self-service completion is Run 6's PasswordResetAndSecretsTests), the R3 kinds and the old mfa-reset route
/// under the pack (R3, REC-32).
/// </summary>
public sealed class Run15R2CredentialRequestTests(TestDatabase fx)
{
    private Task<long> NoticesOfAsync(Guid org, Guid user) => fx.CountAsync(org, "SELECT count(*) FROM app.notification WHERE recipient_user_id = @u", ("u", user));

    private static string St(JsonObject o) => R9Calc.S(o, "status") ?? string.Empty;

    [Fact] // REC-20-AC1 (red first): Imani requests a second-factor reset of signer Marcus: pending, his factors and sessions unchanged, Lee is notified; Lee approves: applied, factors inactive, sessions ended, Marcus notified, requested|approved|applied rows
    public async Task REC20_AC1_GivenSecondAdministrator_WhenSignerResetRequested_ThenPendingUntilApproved()
    {
        var w = await Part11Async(fx, "r15-20a1");
        Now = Day16(9);
        var factors = await ActiveFactorsAsync(fx, w.X.Org, w.Marcus.Id);
        var sessions = await LiveSessionsAsync(fx, w.X.Org, w.Marcus.Id);
        var leeNotices = await NoticesLikeAsync(fx, w.X.Org, "credential", w.X.O.Admin2Id);
        var made = await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset);
        var id = R9Calc.Id(made);
        Assert.Equal("pending", St(made));
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal("true", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "target_is_signer"));
        Assert.Equal(factors, await ActiveFactorsAsync(fx, w.X.Org, w.Marcus.Id));
        Assert.Equal(sessions, await LiveSessionsAsync(fx, w.X.Org, w.Marcus.Id));
        Assert.True(await NoticesLikeAsync(fx, w.X.Org, "credential", w.X.O.Admin2Id) > leeNotices, "Lee (approver pool) is notified");

        var marcusNotices = await NoticesOfAsync(w.X.Org, w.Marcus.Id);
        Now = Day16(9, 30);
        Assert.Equal("applied", St(await R9Calc.OkAsync(await ApproveReqAsync(w.X.AdminB, id), "Lee approves")));
        Assert.Equal("applied", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal(0L, await ActiveFactorsAsync(fx, w.X.Org, w.Marcus.Id));
        Assert.Equal(0L, await LiveSessionsAsync(fx, w.X.Org, w.Marcus.Id));
        Assert.True(await NoticesOfAsync(w.X.Org, w.Marcus.Id) > marcusNotices, "Marcus is told");
        foreach (var a in new[] { ReqRequested, ReqApproved, ReqApplied }) Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, a, id));
    }

    [Fact] // REC-20-AC2 (negative): Imani approves her own request: 409 second_administrator_required; Lee approves a request about herself: refused; both stay pending with a refusal row; a request naming the requester herself is 422 credential_self_target
    public async Task REC20_AC2_GivenRequesterOrTargetApproving_WhenApproved_ThenRefusedAndPending()
    {
        var w = await Part11Async(fx, "r15-20a2");
        Now = Day16(9);
        var aboutMarcus = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        var aboutLee = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.X.O.Admin2Id, SecondFactorReset, "request about Lee"));
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, aboutLee), "status"));
        var refusedBefore = await RowsAsync(fx, w.X.Org, ReqRefused);

        await R9Calc.RefusedAsync(await ApproveReqAsync(w.X.AdminA, aboutMarcus), 409, SecondAdminRequired, null, "the requester approves");
        var self = await ApproveReqAsync(w.X.AdminB, aboutLee);
        Assert.True((int)self.StatusCode is 403 or 409, $"the target approves her own reset: {(int)self.StatusCode} {await self.Content.ReadAsStringAsync()}");
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, aboutMarcus), "status"));
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, aboutLee), "status"));
        Assert.True(await RowsAsync(fx, w.X.Org, ReqRefused) >= refusedBefore + 2, "each refused approval writes a row");

        await R9Calc.RefusedAsync(await RequestAsync(w.X.AdminA, w.X.AdminAId, SecondFactorReset), 422, SelfTarget, null, "a request about oneself");
        Assert.Equal(0L, await ReqRowsAsync(fx, w.X.Org, w.X.AdminAId));
    }

    [Fact] // REC-20-AC3 (red first): Lee approves a password_recall of Marcus: must_change is set, his sessions end, a reset is issued to him; no secret or link is in the answer; signing in with the old password never signs him in
    public async Task REC20_AC3_GivenPasswordRecall_WhenApproved_ThenMustChangeAndNoSecretShown()
    {
        var w = await Part11Async(fx, "r15-20a3");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, PasswordRecall));
        var approved = await ApproveReqAsync(w.X.AdminB, id);
        var text = await approved.Content.ReadAsStringAsync();
        Assert.True(approved.IsSuccessStatusCode, $"Lee approves the recall: {(int)approved.StatusCode} {text}");
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password-reset/", text, StringComparison.OrdinalIgnoreCase);
        Assert.True(await MustChangeOfAsync(fx, w.X.Org, w.Marcus.Id), "must_change is set");
        Assert.Equal(0L, await LiveSessionsAsync(fx, w.X.Org, w.Marcus.Id));
        Assert.True(await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.password_reset_request WHERE user_id = @u", ("u", w.Marcus.Id)) >= 1, "a reset is issued to the person");
        var json = await ApiClient.JsonAsync(await SignInRawAsync(new ApiClient(Host(fx)), w.X, w.Marcus.Email, fx.Password));
        Assert.True((string?)json["status"] is "password_expired" or "failed", "the old password never signs in: " + json.ToJsonString());
    }

    [Fact] // REC-20-AC3 / F1603 (red first): must_change set on a person with a live session: a Part 11 signing is 403 signature_credential_reset_pending, not counted; sign-in answers password_expired with a ticket; the change through /auth/password-expired clears it; today must_change is never read
    public async Task REC20_AC3_F1603_GivenMustChange_WhenSigningAndSigningIn_ThenRefusedThenChangeClears()
    {
        var w = await Part11Async(fx, "r15-20a3m");
        var rec = await SlottedAsync(w.Marcus.Client, w.X, "R-300");
        await MustChangeAsync(fx, w.Marcus.Id);
        Now = Day16(9);
        var attempts = await AttemptsAsync(fx, w.X.Org, w.Marcus.Id);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Marcus, rec, 1, F.Both), 403, ResetPending, null, "signing while must_change");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        Assert.Equal(attempts, await AttemptsAsync(fx, w.X.Org, w.Marcus.Id));

        var c = new ApiClient(Host(fx));
        var json = await ApiClient.JsonAsync(await SignInRawAsync(c, w.X, w.Marcus.Email, fx.Password));
        Assert.True((string?)json["status"] == "password_expired" && json["ticket"] is not null, "sign-in asks for a new password: " + json.ToJsonString());
        var changed = await c.PostAsync("/api/v1/auth/password-expired", new { ticket = (string)json["ticket"]!, newPassword = NewPassword, code = CodeOf(w.Marcus) });
        Assert.True(changed.IsSuccessStatusCode, $"the change is accepted: {(int)changed.StatusCode} {await changed.Content.ReadAsStringAsync()}");
        Assert.False(await MustChangeOfAsync(fx, w.X.Org, w.Marcus.Id), "must_change cleared");
        var again = await ApiClient.JsonAsync(await SignInRawAsync(new ApiClient(Host(fx)), w.X, w.Marcus.Email, NewPassword));
        Assert.Equal("mfa_required", (string?)again["status"]);
    }

    [Fact] // REC-20-AC3 / F1603 (every tenant): with regulated_records off, a person whose must_change is set gets password_expired at sign-in (never signed in on the old password)
    public async Task REC20_AC3_F1603_GivenPackOff_WhenMustChangeSignIn_ThenPasswordExpired()
    {
        var x = await OrgAsync(fx, "r15-20a3o");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        await MustChangeAsync(fx, dana.Id);
        var json = await ApiClient.JsonAsync(await SignInRawAsync(new ApiClient(Host(fx)), x, dana.Email, fx.Password));
        Assert.Equal("password_expired", (string?)json["status"]);
    }

    [Fact] // REC-20-AC4 (red first): Imani is the only administrator: her reset of signer Marcus applies at once, single_administrator true on the row and in the applied audit payload, the administrators are notified, and the request is listed
    public async Task REC20_AC4_GivenSoleAdministrator_WhenSignerResetRequested_ThenAppliedAndFlagged()
    {
        var w = await Part11Async(fx, "r15-20a4");
        await SoleAdminAsync(fx, w.X);
        Now = Day16(9);
        var made = await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset);
        var id = R9Calc.Id(made);
        Assert.Equal("applied", St(made));
        var row = await ReqRowAsync(fx, w.X.Org, id);
        Assert.Equal("true", R9Calc.S(row, "single_administrator"));
        Assert.Equal(0L, await ActiveFactorsAsync(fx, w.X.Org, w.Marcus.Id));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, id));
        Assert.True(await RowsWithAsync(fx, w.X.Org, ReqApplied, "single_administrator") >= 1, "the applied row carries the flag");
        Assert.True(await NoticesLikeAsync(fx, w.X.Org, "credential", w.X.AdminAId) >= 1, "the administrators are notified of the flagged reset");
        var listed = await R9Calc.ListAsync(w.X.AdminA, CredReq + "?status=applied");
        Assert.Contains(listed, r => R9Calc.G(r, "id") == id);
    }

    [Fact] // REC-20-AC4 (concurrency and replay): Lee and a third administrator approve at the same instant: one applied, the other 409 request_not_pending; the create replayed with its operation id returns the same request; a second create is 409 request_already_pending
    public async Task REC20_AC4_GivenTwoApproversAndReplay_WhenRacing_ThenOneAppliedAndOnePending()
    {
        var w = await Part11Async(fx, "r15-20a4c");
        var third = await ThirdAdminAsync(fx, w.X);
        Now = Day16(9);
        var op = Guid.NewGuid().ToString();
        var first = R9Calc.Id(await R9Calc.OkAsync(await RequestAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset, op: op), "create"));
        var replay = R9Calc.Id(await R9Calc.OkAsync(await RequestAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset, op: op), "replayed create"));
        Assert.Equal(first, replay);
        Assert.Equal(1L, await ReqRowsAsync(fx, w.X.Org, w.Marcus.Id, "pending"));
        await R9Calc.RefusedAsync(await RequestAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset), 409, AlreadyPending, null, "a second create");

        var results = await Task.WhenAll(ApproveReqAsync(w.X.AdminB, first), ApproveReqAsync(third.Client, first));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        var loser = results.Single(r => !r.IsSuccessStatusCode);
        await R9Calc.RefusedAsync(loser, 409, NotPending, null, "the second approval");
        Assert.Equal(1L, await ReqRowsAsync(fx, w.X.Org, w.Marcus.Id, "applied"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqApplied, first));
    }

    [Fact] // REC-20 / rule security.credential_request_expiry_hours: a request past its expiry (harness moves both times into 2026-01) answers 409 request_expired on approval and nothing is applied
    public async Task REC20_Expiry_GivenExpiredRequest_WhenApproved_Then409AndFactorsKept()
    {
        var w = await Part11Async(fx, "r15-20exp");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.credential_reset_request SET requested_at = '2026-01-01T00:00:00Z', expires_at = '2026-01-04T00:00:00Z' WHERE id = @i", ("i", id));
        var factors = await ActiveFactorsAsync(fx, w.X.Org, w.Marcus.Id);
        await R9Calc.RefusedAsync(await ApproveReqAsync(w.X.AdminB, id), 409, Expired, null, "approval after expiry");
        Assert.NotEqual("applied", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal(factors, await ActiveFactorsAsync(fx, w.X.Org, w.Marcus.Id));
    }

    [Fact] // REC-20 control: a target who holds no signing permission is reset at once by one administrator, still a recorded request with single_administrator false.
    // Run 16 R3 (FX16-10, RS-R16-10, F1846, disclosed amendment): the target is now a Read-only/Auditor person; Sol (a baseline Technician) holds
    // work_orders.sign and is a signer under the one signer definition (a second administrator decides, Run16RoundR3SignerDefinitionTests)
    public async Task REC20_Control_GivenNonSigner_WhenResetRequested_ThenAppliedAtOnceNotFlagged()
    {
        var w = await Part11Async(fx, "r15-20ns");
        var sol = await fx.CreateUserAsync(w.X.Org, "Rory Readonly", $"rory.{Guid.NewGuid():N}@r15.test", BaselineRoles.Auditor, [w.X.South]);
        Now = Day16(9);
        var made = await RequestOkAsync(w.X.AdminA, sol, SecondFactorReset);
        Assert.Equal("applied", St(made));
        var row = await ReqRowAsync(fx, w.X.Org, R9Calc.Id(made));
        Assert.Equal("false", R9Calc.S(row, "single_administrator"));
        Assert.Equal("false", R9Calc.S(row, "target_is_signer"));
    }

    [Fact] // REC-20 reject and withdraw: Lee rejects one pending request (rejected, a reason kept); only the requester withdraws another (Lee is refused, Imani withdraws); factors stay active
    public async Task REC20_RejectWithdraw_GivenPendingRequests_WhenEnded_ThenTerminalAndFactorsKept()
    {
        var w = await Part11Async(fx, "r15-20rw");
        Now = Day16(9);
        var one = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        var two = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Dana.Id, PasswordRecall, "request about Dana"));
        await R9Calc.OkAsync(await RejectReqAsync(w.X.AdminB, one), "Lee rejects");
        Assert.Equal("rejected", R9Calc.S(await ReqRowAsync(fx, w.X.Org, one), "status"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqRejected, one));
        var notMine = await WithdrawReqAsync(w.X.AdminB, two);
        Assert.True((int)notMine.StatusCode is 403 or 409, $"only the requester withdraws: {(int)notMine.StatusCode}");
        await R9Calc.OkAsync(await WithdrawReqAsync(w.X.AdminA, two), "Imani withdraws");
        Assert.Equal("withdrawn", R9Calc.S(await ReqRowAsync(fx, w.X.Org, two), "status"));
        Assert.Equal(1L, await ReqAuditAsync(fx, w.X.Org, ReqWithdrawn, two));
        Assert.True(await ActiveFactorsAsync(fx, w.X.Org, w.Marcus.Id) >= 1, "a rejected request changes nothing");
        Assert.False(await MustChangeOfAsync(fx, w.X.Org, w.Dana.Id), "a withdrawn recall changes nothing");
    }

    [Fact] // REC-20-AC5: Nadia (administrator of Bravo) reads, approves, rejects and withdraws Alpha's request and creates one about Alpha's Marcus: every call answers the random-id 404 body and nothing changes; control: Alpha's Lee approves, 200
    public async Task REC20_AC5_GivenBravoAdministrator_WhenActingOnAlphaRequests_ThenSame404AndControl()
    {
        var w = await Part11Async(fx, "r15-20a5");
        var b = await Part11Async(fx, "r15-20a5b");
        Now = Day16(9);
        var id = R9Calc.Id(await RequestOkAsync(w.X.AdminA, w.Marcus.Id, SecondFactorReset));
        var random = await R15.NotFoundAsync(await b.X.AdminA.GetAsync($"{CredReq}/{Guid.CreateVersion7()}"), "random");
        Assert.Equal(random, await R15.NotFoundAsync(await b.X.AdminA.GetAsync($"{CredReq}/{id}"), "Nadia reads"));
        Assert.Equal(random, await R15.NotFoundAsync(await ApproveReqAsync(b.X.AdminB, id), "Nadia approves"));
        Assert.Equal(random, await R15.NotFoundAsync(await RejectReqAsync(b.X.AdminB, id), "Nadia rejects"));
        Assert.Equal(random, await R15.NotFoundAsync(await WithdrawReqAsync(b.X.AdminA, id), "Nadia withdraws"));
        await R15.NotFoundAsync(await RequestAsync(b.X.AdminA, w.Marcus.Id, PasswordRecall), "Nadia targets Alpha's Marcus");
        Assert.DoesNotContain(await R9Calc.ListAsync(b.X.AdminA, CredReq), r => R9Calc.G(r, "id") == id);
        Assert.Equal("pending", R9Calc.S(await ReqRowAsync(fx, w.X.Org, id), "status"));
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.credential_reset_request"));
        Assert.Equal(HttpStatusCode.OK, (await ApproveReqAsync(w.X.AdminB, id)).StatusCode);
    }
}
