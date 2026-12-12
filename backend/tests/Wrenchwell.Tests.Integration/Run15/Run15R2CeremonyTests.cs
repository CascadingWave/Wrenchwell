using System.Net;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R2 ceremony (QA, red first): REC-15 (two distinct components; named refusal for a person without an authenticator app, PD9),
/// REC-16 (the session rule; step-up drafting needs the pack, PD1/RC7c), REC-17 (strict default; the settings read names the mode), REC-18
/// (badge session refused at Part 11 on both ceremonies, RC10). Contracts C1, C4, C7 and C8 of R15b. Every new refusal has a red case, a
/// cross-organization case (another organization's id = the random-id 404) and a replay or concurrency case. Not tested here (reason): the idle
/// and absolute expiry halves of REC-16-AC1/AC2 (R9Clk keeps sessions to 2099; the expiry rules are pre-existing PLT behaviour proven by
/// SessionAndIpAllowTests; a new sign-in starting a new period is proven by case D), REC-18-AC3's workstation-mode relaxed refusal (Run 9
/// PEN21_AC4 proves it on a shared device), the badge half of REC-18-AC4 on the work order path (a badge operator needs a work order he can
/// execute; the record path proves the badge code, the work order path the second-factor code), REC-17-AC3 (REC-16-AC5 covers the step-up isolation).
/// Finding for the Developer: R3Sig.RelaxedAsync (Run 9 R3StepUpTests and siblings) drafts a session_relaxed setting with regulated_records
/// off; PD1 makes that 409 pack_not_active, so those Run 9 tests need the pack on (a disclosed sibling change, not made here).
/// </summary>
public sealed class Run15R2CeremonyTests(TestDatabase fx)
{
    private Task<string> AuthMethodAsync(Guid org, Guid record, int slot) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT auth_method FROM app.record_signature WHERE pack_record_id = @r AND slot_no = @s", ("r", record), ("s", slot)));

    private Task<long> FailedAttemptsOfAsync(Guid org, Guid user) =>
        fx.CountAsync(org, "SELECT coalesce(sum(failed_attempts), 0)::bigint FROM app.credential WHERE user_id = @u", ("u", user));

    // ============================================================================ REC-15

    [Fact] // REC-15-AC1: Dana's session posts a Part 11 signing with the password and Marcus's current code: refused, no signature, a failed-attempt or refusal row names Dana, Marcus's counters untouched
    public async Task REC15_AC1_GivenOtherPersonsCode_WhenSignedInDanasSession_ThenRefusedAndMarcusUntouched()
    {
        var w = await Part11Async(fx, "r15-15a1");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "R-100");
        Now = Day16(9);
        var before = await AttemptsAsync(fx, w.X.Org, w.Dana.Id) + await RowsWithAsync(fx, w.X.Org, Refused, w.Dana.Id.ToString());
        var res = await PostSigAsync(w.Dana.Client, rec, SigBody(1, await VersionAsync(w.Dana.Client, rec), fx.Password, CodeOf(w.Marcus)));
        Assert.True((int)res.StatusCode is 401 or 403 or 422, $"another person's code in Dana's session: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        Assert.True(await AttemptsAsync(fx, w.X.Org, w.Dana.Id) + await RowsWithAsync(fx, w.X.Org, Refused, w.Dana.Id.ToString()) > before, "a row names Dana");
        Assert.Equal(0L, await FailedAttemptsOfAsync(w.X.Org, w.Marcus.Id));
        Assert.Equal(0L, await AttemptsAsync(fx, w.X.Org, w.Marcus.Id));
    }

    [Fact] // REC-15-AC2: right person, wrong password, valid code: 403 credential invalid, nothing stored, one failed-attempt row in its own unit
    public async Task REC15_AC2_GivenWrongPassword_WhenPart11Signing_Then403CountedAndNothingStored()
    {
        var w = await Part11Async(fx, "r15-15a2");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "R-100");
        Now = Day16(9);
        var before = await AttemptsAsync(fx, w.X.Org, w.Dana.Id);
        var res = await PostSigAsync(w.Dana.Client, rec, SigBody(1, await VersionAsync(w.Dana.Client, rec), "Not-The-Password-2027", CodeOf(w.Dana)));
        Assert.True((int)res.StatusCode is 403 or 422, $"wrong password: {(int)res.StatusCode}"); // the entry says 403; disk answers 422 signature_credential_invalid (spec-accuracy note)
        await R9Calc.RefusedAsync(res, (int)res.StatusCode, "credential_invalid", null, "wrong password");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        Assert.Equal(before + 1, await AttemptsAsync(fx, w.X.Org, w.Dana.Id));
    }

    [Fact] // REC-15-AC3 (red first, PD9): Sam holds only a passkey (no authenticator app): a Part 11 signing with the password is 403 signature_second_factor_unavailable, one records.signature.refused row with the code, no failed attempt counted; today the generic factor refusal
    public async Task REC15_AC3_GivenPasskeyOnlySigner_WhenPart11Signing_Then403SecondFactorUnavailable()
    {
        var w = await Part11Async(fx, "r15-15a3");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "R-100");
        await PasskeyOnlyAsync(fx, w.Dana.Id);
        Now = Day16(9);
        var attempts = await AttemptsAsync(fx, w.X.Org, w.Dana.Id);
        var refused = await RowsWithAsync(fx, w.X.Org, Refused, SecondFactorUnavailable);
        await R9Calc.RefusedAsync(await PostSigAsync(w.Dana.Client, rec, SigBody(1, await VersionAsync(w.Dana.Client, rec), fx.Password, null)), 403, SecondFactorUnavailable,
            null, "passkey-only signer");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        Assert.Equal(refused + 1, await RowsWithAsync(fx, w.X.Org, Refused, SecondFactorUnavailable));
        Assert.Equal(attempts, await AttemptsAsync(fx, w.X.Org, w.Dana.Id));
    }

    [Fact] // REC-15-AC3 replay: the same passkey-only refusal sent three times with one operation id is refused each time with its code (never a stored signature), and never counted as a failed attempt
    public async Task REC15_AC3_Replay_GivenPasskeyOnlySigner_WhenReplayed_ThenRefusedEachTime()
    {
        var w = await Part11Async(fx, "r15-15a3r");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "R-100");
        await PasskeyOnlyAsync(fx, w.Dana.Id);
        Now = Day16(9);
        var op = Guid.NewGuid().ToString();
        var attempts = await AttemptsAsync(fx, w.X.Org, w.Dana.Id);
        for (var i = 0; i < 3; i++)
            await R9Calc.RefusedAsync(await PostSigAsync(w.Dana.Client, rec, SigBody(1, await VersionAsync(w.Dana.Client, rec), fx.Password, null), op), 403, SecondFactorUnavailable, null, $"replay {i}");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        Assert.Equal(attempts, await AttemptsAsync(fx, w.X.Org, w.Dana.Id));
    }

    [Fact] // REC-15-AC4: Dana's code signs slot 1; the same code is refused for slot 2 of another record (no replay); twenty parallel signings by two people of one slot store exactly one row, every loser 403/409
    public async Task REC15_AC4_GivenUsedCodeAndParallelSigners_WhenSigned_ThenNoReplayAndOneRow()
    {
        var w = await Part11Async(fx, "r15-15a4");
        var r1 = await SlottedAsync(w.Dana.Client, w.X, "R-100");
        var r2 = await SlottedAsync(w.Dana.Client, w.X, "R-101");
        var contested = await SlottedAsync(w.Dana.Client, w.X, "R-102");
        Now = Day16(9);
        var code = CodeOf(w.Dana);
        await R9Calc.OkAsync(await PostSigAsync(w.Dana.Client, r1, SigBody(1, await VersionAsync(w.Dana.Client, r1), fx.Password, code)), "first use of the code");
        var replay = await PostSigAsync(w.Dana.Client, r2, SigBody(1, await VersionAsync(w.Dana.Client, r2), fx.Password, code));
        Assert.True((int)replay.StatusCode is 401 or 403 or 422, $"a used code: {(int)replay.StatusCode} {await replay.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, r2));

        Now = Day16(9, 5);
        var v = await VersionAsync(w.Dana.Client, contested);
        var cd = CodeOf(w.Dana);
        var cm = CodeOf(w.Marcus);
        var calls = Enumerable.Range(0, 20).Select(i => i % 2 == 0
            ? PostSigAsync(w.Dana.Client, contested, SigBody(1, v, fx.Password, cd))
            : PostSigAsync(w.Marcus.Client, contested, SigBody(1, v, fx.Password, cm))).ToList();
        var results = await Task.WhenAll(calls);
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, contested, 1));
        Assert.True(results.Count(r => r.IsSuccessStatusCode) >= 1, "one signing won");
        Assert.All(results.Where(r => !r.IsSuccessStatusCode), r => Assert.True((int)r.StatusCode is 403 or 409 or 422, $"a loser: {(int)r.StatusCode}"));
    }

    [Fact] // REC-15-AC5: Nadia (signer of Bravo) posts a signing to Alpha's R-100: the random-id 404 body, no row in either organization; control: Dana signs R-100, 200
    public async Task REC15_AC5_GivenBravoSigner_WhenSigningAlphaRecord_ThenSame404AndControl()
    {
        var w = await Part11Async(fx, "r15-15a5");
        var b = await Part11Async(fx, "r15-15a5b");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "R-100");
        Now = Day16(9);
        var random = await R15.NotFoundAsync(await PostSigAsync(b.Dana.Client, Guid.CreateVersion7(), SigBody(1, 1, fx.Password, CodeOf(b.Dana))), "random id");
        var nadia = await R15.NotFoundAsync(await PostSigAsync(b.Dana.Client, rec, SigBody(1, 1, fx.Password, CodeOf(b.Dana))), "Nadia signs Alpha");
        Assert.Equal(random, nadia);
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.record_signature"));
        await SignOkAsync(fx, w.Dana, rec, 1, F.Both);
    }

    // ============================================================================ REC-16

    [Fact] // REC-16-AC1: an approved session_relaxed setting (regulated_records on): A asks both, B ten minutes later accepts the password alone (credential_in_session), after a sign-out and new sign-in D asks both again
    public async Task REC16_AC1_GivenRelaxedType_WhenSigningAcrossSessions_ThenBothThenPasswordThenBothAgain()
    {
        var w = await Part11Async(fx, "r15-16a1");
        Now = Day16(7, 30);
        await RelaxedAsync(fx, w.X, Slotted, "2027-01-18");
        Now = Day16(8);
        var fresh = await SignInAgainAsync(fx, w.X, w.Dana);
        var a = await SlottedAsync(fresh, w.X, "R-A");
        var b = await SlottedAsync(fresh, w.X, "R-B");
        var d = await SlottedAsync(fresh, w.X, "R-D");
        Now = Day16(9, 30);
        await FactorRefusedAsync(await SignAsync(fx, w.Dana, a, 1, F.Password, client: fresh), "A: the first signing needs both");
        await SignOkAsync(fx, w.Dana, a, 1, F.Both, client: fresh);
        Now = Day16(9, 40);
        await SignOkAsync(fx, w.Dana, b, 1, F.Password, client: fresh);
        Assert.Equal("credential_in_session", await AuthMethodAsync(w.X.Org, b, 1));
        await R9Calc.OkAsync(await fresh.PostAsync("/api/v1/auth/sign-out", new { }), "sign out");
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignAsync(fx, w.Dana, d, 1, F.Both, client: fresh)).StatusCode);
        Now = Day16(10);
        var again = await SignInAgainAsync(fx, w.X, w.Dana);
        await FactorRefusedAsync(await SignAsync(fx, w.Dana, d, 1, F.Password, client: again), "D: a new session needs both");
        await SignOkAsync(fx, w.Dana, d, 1, F.Both, client: again);
        Assert.Equal("credential_and_second_factor", await AuthMethodAsync(w.X.Org, d, 1));
    }

    [Fact] // REC-16-AC2 (negative): a type with no approved row asks both at the second signing; a relaxed type's session revoked by an administrator answers "sign in again" (401); no signature on the password alone
    public async Task REC16_AC2_GivenStrictTypeAndRevokedSession_WhenSecondSigning_ThenBothOr401()
    {
        var w = await Part11Async(fx, "r15-16a2");
        var r1 = await SlottedAsync(w.Dana.Client, w.X, "R-1");
        var r2 = await SlottedAsync(w.Dana.Client, w.X, "R-2");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, r1, 1, F.Both);
        Now = Day16(9, 10);
        await FactorRefusedAsync(await SignAsync(fx, w.Dana, r2, 1, F.Password), "strict: the password alone");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, r2));

        var sid = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.session WHERE user_id = @u AND ended_at IS NULL ORDER BY created_at DESC LIMIT 1", ("u", w.Dana.Id)));
        var revoke = await w.X.AdminA.PostAsync($"/api/v1/users/{w.Dana.Id}/sessions/{sid}/revoke", new { reason = "Device lost (QA)" });
        Assert.True(revoke.IsSuccessStatusCode, $"administrator revokes the session: {(int)revoke.StatusCode} {await revoke.Content.ReadAsStringAsync()}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignAsync(fx, w.Dana, r2, 1, F.Both)).StatusCode);
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, r2));
    }

    [Fact] // REC-16-AC3 (red first, PD1/RC7c): Imani drafts session_relaxed with regulated_records off: 409 pack_not_active; with the pack on the draft succeeds, her own approval is refused, Lee approves; records.stepupsetting rows written; today the first draft succeeds
    public async Task REC16_AC3_GivenPackOff_WhenRelaxedDrafted_Then409PackNotActiveThenSecondAdministrator()
    {
        var x = await OrgAsync(fx, "r15-16a3");
        Now = Day16(7);
        var typeId = await fx.RecordTypeIdAsync(x.Org, Slotted);
        await R9Calc.RefusedAsync(await DraftStepUpAsync(x.AdminA, Slotted, typeId, "session_relaxed", "2027-01-19"), 409, PackNotActive, null, "draft with the pack off");
        Assert.Equal(0L, await R15.AuditCountAsync(fx, x.Org, StepUpDrafted));

        await R15.RrOnAsync(fx, x);
        var draft = R9Calc.Id(await R9Calc.OkAsync(await DraftStepUpAsync(x.AdminA, Slotted, typeId, "session_relaxed", "2027-01-19"), "draft with the pack on"));
        var self = await ApproveStepUpAsync(x.AdminA, draft);
        Assert.True((int)self.StatusCode is 403 or 409 or 422, $"the drafter approves her own draft: {(int)self.StatusCode}");
        await R9Calc.OkAsync(await ApproveStepUpAsync(x.AdminB, draft), "Lee approves");
        Assert.Equal(1L, await R15.AuditCountAsync(fx, x.Org, StepUpDrafted));
        Assert.Equal(1L, await R15.AuditCountAsync(fx, x.Org, StepUpApproved));
    }

    [Fact] // REC-16-AC3 replay: the pack-off draft sent twice with one operation id is refused both times and writes no setting row; an approved row in force keeps working after the pack is switched off (existing signing never stops)
    public async Task REC16_AC3_Replay_GivenPackOffReplay_WhenDrafted_ThenRefusedTwiceAndInForceRowKept()
    {
        var w = await Part11Async(fx, "r15-16a3r");
        Now = Day16(7, 30);
        await RelaxedAsync(fx, w.X, Slotted, "2027-01-18");
        var packId = await R15.RrLoadedAsync(fx);
        await R9Calc.OkAsync(await R15.RrSwitchAsync(w.X.AdminA, packId, "off", null, "Pilot paused (QA)"), "regulated_records off");
        var typeId = await fx.RecordTypeIdAsync(w.X.Org, Extension);
        var op = Guid.NewGuid().ToString();
        for (var i = 0; i < 2; i++)
            await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(w.X.AdminA, StepUp, new { recordTypeCode = Extension, recordTypeId = typeId, stepUpMode = "session_relaxed", effectiveFrom = "2027-01-19", reason = "Audit agreed the session rule (QA)" }, op),
                409, PackNotActive, null, $"pack-off draft {i}");
        Assert.Equal(1L, await R15.AuditCountAsync(fx, w.X.Org, StepUpDrafted));

        Now = Day16(8);
        var fresh = await SignInAgainAsync(fx, w.X, w.Dana);
        var a = await SlottedAsync(fresh, w.X, "R-A");
        var b = await SlottedAsync(fresh, w.X, "R-B");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, a, 1, F.Both, client: fresh);
        Now = Day16(9, 10);
        await SignOkAsync(fx, w.Dana, b, 1, F.Password, client: fresh);
    }

    [Fact] // REC-16-AC4 (concurrency): two strict signings of different records at the same instant in one fresh session: each stored signature names both components, the first-signed stamp is set once
    public async Task REC16_AC4_GivenFreshSession_WhenTwoSigningsAtOnce_ThenStampOnceNoDowngrade()
    {
        var w = await Part11Async(fx, "r15-16a4");
        var fresh = await SignInAgainAsync(fx, w.X, w.Dana);
        var r1 = await SlottedAsync(fresh, w.X, "R-1");
        var r2 = await SlottedAsync(fresh, w.X, "R-2");
        Now = Day16(9).AddSeconds(45);
        while (Totp.StepAt(Now) - 1 <= w.Dana.LastStep) Now = Now.AddSeconds(30);
        var s = Totp.StepAt(Now);
        var c1 = Totp.Code(w.Dana.Secret, s - 1);
        var c2 = Totp.Code(w.Dana.Secret, s);
        w.Dana.LastStep = s;
        var v1 = await VersionAsync(fresh, r1);
        var v2 = await VersionAsync(fresh, r2);
        await Task.WhenAll(PostSigAsync(fresh, r1, SigBody(1, v1, fx.Password, c1)), PostSigAsync(fresh, r2, SigBody(1, v2, fx.Password, c2)));
        var methods = await fx.AsAppAsync(w.X.Org, c => Sql.RowsAsync(c, "SELECT auth_method FROM app.record_signature WHERE pack_record_id IN (@a, @b)", ("a", r1), ("b", r2)));
        Assert.True(methods.Count >= 1, "at least one signing stored");
        Assert.All(methods, m => Assert.Equal("credential_and_second_factor", m));
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(DISTINCT session_id) FROM app.record_signature WHERE pack_record_id IN (@a, @b)", ("a", r1), ("b", r2)));
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, """
            SELECT count(*) FROM app.session WHERE id IN (SELECT session_id FROM app.record_signature WHERE pack_record_id IN (@a, @b)) AND first_signed_at IS NOT NULL
            """, ("a", r1), ("b", r2)));
    }

    [Fact] // REC-16-AC5: Bravo's administrator approves Alpha's relaxed draft id: the random-id 404 and nothing changes; Bravo's own type is strict (the second signing asks both); control: Alpha's Dana gets the relaxed mode
    public async Task REC16_AC5_GivenBravoAdministrator_WhenApprovingAlphaDraft_ThenSame404()
    {
        var w = await Part11Async(fx, "r15-16a5");
        var b = await Part11Async(fx, "r15-16a5b");
        Now = Day16(7, 30);
        var draft = R9Calc.Id(await R9Calc.OkAsync(await DraftStepUpAsync(w.X.AdminA, Slotted, await fx.RecordTypeIdAsync(w.X.Org, Slotted), "session_relaxed", "2027-01-18"), "Alpha draft"));
        var random = await R15.NotFoundAsync(await ApproveStepUpAsync(b.X.AdminB, Guid.CreateVersion7()), "random");
        Assert.Equal(random, await R15.NotFoundAsync(await ApproveStepUpAsync(b.X.AdminB, draft), "Nadia approves Alpha"));
        Assert.Equal(0L, await R15.AuditCountAsync(fx, w.X.Org, StepUpApproved));

        Now = Day16(9);
        var br1 = await SlottedAsync(b.Dana.Client, b.X, "B-1");
        var br2 = await SlottedAsync(b.Dana.Client, b.X, "B-2");
        await SignOkAsync(fx, b.Dana, br1, 1, F.Both);
        Now = Day16(9, 10);
        await FactorRefusedAsync(await SignAsync(fx, b.Dana, br2, 1, F.Password), "Bravo strict");
        await R9Calc.OkAsync(await ApproveStepUpAsync(w.X.AdminB, draft), "Alpha's Lee approves (control)");
    }

    // ============================================================================ REC-17

    [Fact] // REC-17-AC1 (Should): no setting row: both signings ask password and code; the regulated records settings read names the type's mode in force as strict; no records.stepupsetting row exists
    public async Task REC17_AC1_GivenNoSetting_WhenSigningTwice_ThenBothEachTimeAndReadShowsStrict()
    {
        var w = await Part11Async(fx, "r15-17a1");
        var a = await SlottedAsync(w.Dana.Client, w.X, "R-A");
        var b = await SlottedAsync(w.Dana.Client, w.X, "R-B");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, a, 1, F.Both);
        Now = Day16(9, 10);
        await FactorRefusedAsync(await SignAsync(fx, w.Dana, b, 1, F.Password), "strict default");
        var read = (await R9Calc.OkAsync(await w.X.AdminA.GetAsync(R15.Settings), "settings read")).ToJsonString();
        Assert.Contains(Slotted, read, StringComparison.Ordinal);
        Assert.Contains("strict", read, StringComparison.Ordinal);
        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'records.stepupsetting.%'"));
    }

    [Fact] // REC-17-AC2 (Should, negative): a relaxed row effective next week is not in force: both signings today ask both, the settings read shows strict and the future date 2027-01-25
    public async Task REC17_AC2_GivenFutureRelaxedRow_WhenSigningToday_ThenStrictAndFutureDateShown()
    {
        var w = await Part11Async(fx, "r15-17a2");
        Now = Day16(7, 30);
        await RelaxedAsync(fx, w.X, Slotted, "2027-01-25");
        Now = Day16(8);
        var fresh = await SignInAgainAsync(fx, w.X, w.Dana);
        var a = await SlottedAsync(fresh, w.X, "R-A");
        var b = await SlottedAsync(fresh, w.X, "R-B");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, a, 1, F.Both, client: fresh);
        Now = Day16(9, 10);
        await FactorRefusedAsync(await SignAsync(fx, w.Dana, b, 1, F.Password, client: fresh), "future row not in force");
        var read = (await R9Calc.OkAsync(await w.X.AdminA.GetAsync(R15.Settings), "settings read")).ToJsonString();
        Assert.Contains("strict", read, StringComparison.Ordinal);
        Assert.Contains("2027-01-25", read, StringComparison.Ordinal);
    }

    // ============================================================================ REC-18

    /// <summary>A Part 11 world plus Omar, an operator signed in by badge and PIN (R15b.BadgeSignerAsync), attested (C8).</summary>
    private async Task<(P11 W, R2Pack.Person Omar)> BadgeWorldAsync(string key)
    {
        var w = await Part11Async(fx, key);
        var omar = await BadgeSignerAsync(fx, w.X, "Omar");
        await AttestAsync(w.X.AdminB, omar.Id);
        return (w, omar);
    }

    private Task<HttpResponseMessage> BadgeSignAsync(R2Pack.Person p, Guid record, int slot, string? op = null) =>
        PostSigAsync(p.Client, record, SigBody(slot, 1, fx.Password, "000000"), op);

    [Fact] // REC-18-AC1 (red first): Omar's badge session at a Part 11 slot is 403 signature_badge_session_not_allowed, nothing stored, one records.signature.refused row, no failed attempt; today the ceremony answers (a factor or credential refusal)
    public async Task REC18_AC1_GivenBadgeSession_WhenPart11Signing_Then403BadgeNotAllowed()
    {
        var (w, omar) = await BadgeWorldAsync("r15-18a1");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "R-100");
        Now = Day16(9);
        var attempts = await AttemptsAsync(fx, w.X.Org, omar.Id);
        await R9Calc.RefusedAsync(await BadgeSignAsync(omar, rec, 1), 403, BadgeNotAllowed, null, "badge session at Part 11");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        Assert.Equal(1L, await RowsWithAsync(fx, w.X.Org, Refused, BadgeNotAllowed));
        Assert.Equal(attempts, await AttemptsAsync(fx, w.X.Org, omar.Id));
    }

    [Fact] // REC-18-AC2 (control): the badge session at a simple-level slot is never refused with the badge code (simple keeps the D9 device rules, the person's own PIN)
    public async Task REC18_AC2_GivenBadgeSession_WhenSimpleSlot_ThenNoBadgeRefusal()
    {
        var (w, omar) = await BadgeWorldAsync("r15-18a2");
        var rec = await RecordAsync(w.Dana.Client, w.X, Extension, "EXT-1", new() { ["reason"] = "Parts delayed (QA)" });
        Now = Day16(9);
        var body = SigBody(1, 1, null, null);
        body["pin"] = "2580";
        var res = await PostSigAsync(omar.Client, rec, body);
        Assert.DoesNotContain(BadgeNotAllowed, await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0L, await RowsWithAsync(fx, w.X.Org, Refused, BadgeNotAllowed));
    }

    [Fact] // REC-18-AC3: Marcus at Dana's open session gives his own code: refused (the signer is the session owner); Marcus in his own session with password and code: stored under Marcus's id
    public async Task REC18_AC3_GivenSecondPersonAtStation_WhenSigningThroughOthersSession_ThenRefusedThenOwnStored()
    {
        var w = await Part11Async(fx, "r15-18a3");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "R-100");
        Now = Day16(9);
        var res = await PostSigAsync(w.Dana.Client, rec, SigBody(1, await VersionAsync(w.Dana.Client, rec), fx.Password, CodeOf(w.Marcus)));
        Assert.False(res.IsSuccessStatusCode, "Marcus through Dana's session is refused");
        await SignOkAsync(fx, w.Marcus, rec, 1, F.Both);
        Assert.Equal(w.Marcus.Id.ToString(), (await SigRowsAsync(fx, w.X.Org, rec)).Single().Split('|')[1]);
    }

    [Fact] // REC-18-AC4 (red first, REC-15 on the work order path): a person in a personal session without an authenticator app signing a Part 11 work order step gets 403 signature_second_factor_unavailable; no signature
    public async Task REC18_AC4_GivenWorkOrderPart11_WhenNoAuthenticator_ThenSecondFactorUnavailable()
    {
        var x = await WoQa.SetupAsync(fx, "r15-18a4");
        await R4bQa.SignatureRulesAsync(fx, x, part11: true, throttleCount: 10, noticeCount: 10);
        var tec = await R4bQa.PersonAsync(fx, x, "TEC", "omar", false, x.O.Org.SiteId);
        var (t, _) = await R4bQa.TemplateAsync(x, "R15 factor " + Hex(4), [R4aQa.Step("signature", "Technician sign-off", meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");
        var step = await R4aQa.StepIdAsync(x.Admin, wo, "Technician sign-off");
        await PasskeyOnlyAsync(fx, tec.Id);
        await R9Calc.RefusedAsync(await R4bQa.SignStepAsync(tec.Client, step, credential: fx.Password), 403, SecondFactorUnavailable, null, "no authenticator app on the work order path");
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, x.Org, step));
    }

    [Fact] // REC-18-AC4 (red first): the badge holder's pack_records grant (the widened operator role) never carries a Part 11 signature: the badge code with its row on every attempt (replayed with one operation id), never a stored signature
    public async Task REC18_AC4_GivenWidenedBadgeRole_WhenReplayed_ThenBadgeRefusalEachTime()
    {
        var (w, omar) = await BadgeWorldAsync("r15-18a4b");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "R-101");
        Now = Day16(9);
        var op = Guid.NewGuid().ToString();
        for (var i = 0; i < 2; i++) await R9Calc.RefusedAsync(await BadgeSignAsync(omar, rec, 1, op), 403, BadgeNotAllowed, null, $"attempt {i}");
        Assert.Equal(2L, await RowsWithAsync(fx, w.X.Org, Refused, BadgeNotAllowed));
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
    }

    [Fact] // REC-18-AC5: the badge session posting to Bravo's record id answers the random-id 404 with no row; with the refusal audit forced to fail the Alpha badge refusal is 500, never a clean 403 (PD10); control: with the audit working the refusal is 403 with its row
    public async Task REC18_AC5_GivenBadgeSession_WhenForeignIdOrAuditFails_Then404Or500()
    {
        var (w, omar) = await BadgeWorldAsync("r15-18a5");
        var b = await Part11Async(fx, "r15-18a5b");
        var alpha = await SlottedAsync(w.Dana.Client, w.X, "R-100");
        var bravo = await SlottedAsync(b.Dana.Client, b.X, "B-100");
        Now = Day16(9);
        Assert.Equal(await R15.NotFoundAsync(await BadgeSignAsync(omar, Guid.CreateVersion7(), 1), "random"), await R15.NotFoundAsync(await BadgeSignAsync(omar, bravo, 1), "Bravo id"));
        Assert.Equal(0L, await SigCountAsync(fx, b.X.Org, bravo));

        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.X.Org, Refused, () => BadgeSignAsync(omar, alpha, 1));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, alpha));
        await R9Calc.RefusedAsync(await BadgeSignAsync(omar, alpha, 1), 403, BadgeNotAllowed, null, "control: audit working");
        Assert.Equal(1L, await RowsWithAsync(fx, w.X.Org, Refused, BadgeNotAllowed));
    }
}
