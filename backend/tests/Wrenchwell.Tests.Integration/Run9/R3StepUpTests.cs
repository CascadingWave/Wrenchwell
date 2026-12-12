using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3, PEN-21 session and step-up (AC1 to AC8) and PEN-22 server half (AC1 to AC5), red first. The record type test_pack_slotted_action is
/// set to Part 11 (PEN-14 resolver, R2). K523: relaxed ("first in session two components, later one") only for record types whose signatures
/// live in app.record_signature, per-type setting off by default, switched on by a second administrator. K522 replaces PEN-21-AC5: an SSO-only
/// signer (no credential row) cannot satisfy the Part 11 password component and is refused with a named code (R3Sig Q3); no "trust the IdP
/// second factor" relaxation is built. The SSO-only session is simulated (stated): a person signed in by password whose credential row is
/// removed by the harness and whose session is marked signin_method sso_oidc (the federation callback is not driven here). PEN-22 is the
/// server half only (D26: the device component and the offline queue are Run 8's). Not tested: PEN-21-AC3's old-session 401 at the idle
/// timeout (R9Clk keeps sessions to 2099; the idle rule is pre-existing PLT behaviour) and PEN-22-AC2's closeout half (the step path proves the
/// client_time/device_id columns of app.signature).
/// </summary>
public sealed class R3StepUpTests(TestDatabase fx)
{
    private async Task<(R9Calc.Ctx X, R2Pack.Person Dana)> Part11OrgAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(7);
        await Part11Async(x, Slotted);
        Now = Day16(8);
        return (x, await SignerAsync(fx, x, "Dana"));
    }

    private Task<string> SessionOfSignatureAsync(Guid org, Guid record, int slot) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(session_id::text, '') FROM app.record_signature WHERE pack_record_id = @r AND slot_no = @s", ("r", record), ("s", slot)));

    private Task<string> FirstSignedAsync(Guid org, string session) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(to_char(first_signed_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI'), '') FROM app.session WHERE id = @s::uuid", ("s", session)));

    private Task<string> AuthMethodAsync(Guid org, Guid record, int slot) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT auth_method FROM app.record_signature WHERE pack_record_id = @r AND slot_no = @s", ("r", record), ("s", slot)));

    // ============================================================================ PEN-21

    [Fact] // PEN-21-AC1: no setting row: Dana signs at 09:30 and 09:40 in one session; each signing needs password and code (password alone refused), both store credential_and_second_factor; first_signed_at is 09:30 and not changed at 09:40
    public async Task PEN21_AC1_GivenNoSetting_WhenSigningTwiceInSession_ThenStrictEachTimeAndFirstSignedOnce()
    {
        var (x, dana) = await Part11OrgAsync("p21-ac1");
        var r1 = await SlottedAsync(dana.Client, x, "CA-1");
        var r2 = await SlottedAsync(dana.Client, x, "CA-2");
        Now = Day16(9, 30);
        await SignOkAsync(fx, dana, r1, 1, F.Both);
        Now = Day16(9, 40);
        await FactorRefusedAsync(await SignAsync(fx, dana, r2, 1, F.Password), "strict: password alone at the second signing");
        await SignOkAsync(fx, dana, r2, 1, F.Both);
        Assert.Equal("credential_and_second_factor", await AuthMethodAsync(x.Org, r1, 1));
        Assert.Equal("credential_and_second_factor", await AuthMethodAsync(x.Org, r2, 1));
        var session = await SessionOfSignatureAsync(x.Org, r1, 1);
        Assert.False(string.IsNullOrEmpty(session), "the signature stores the session id");
        Assert.Equal(session, await SessionOfSignatureAsync(x.Org, r2, 1));
        Assert.Equal("2027-01-18T15:30", await FirstSignedAsync(x.Org, session));
    }

    [Fact] // PEN-21-AC2: an approved session_relaxed setting from 2027-01-18: at 09:30 password only is refused (the first signing needs two), password and code succeed; at 09:40 password only succeeds with credential_in_session and the same session id; a signing with no re-entered component is refused
    public async Task PEN21_AC2_GivenRelaxedType_WhenSigningInSession_ThenTwoFirstThenOne()
    {
        var (x, dana) = await Part11OrgAsync("p21-ac2");
        Now = Day16(7, 30);
        await RelaxedAsync(fx, x, Slotted, "2027-01-18");
        Now = Day16(8);
        var fresh = await SignInAgainAsync(fx, x, dana);
        var r1 = await SlottedAsync(fresh, x, "CA-1");
        var r2 = await SlottedAsync(fresh, x, "CA-2");
        var r3 = await SlottedAsync(fresh, x, "CA-3");
        Now = Day16(9, 30);
        await FactorRefusedAsync(await SignAsync(fx, dana, r1, 1, F.Password, client: fresh), "first signing with one component");
        await SignOkAsync(fx, dana, r1, 1, F.Both, client: fresh);
        Now = Day16(9, 40);
        await SignOkAsync(fx, dana, r2, 1, F.Password, client: fresh);
        Assert.Equal("credential_in_session", await AuthMethodAsync(x.Org, r2, 1));
        Assert.Equal(await SessionOfSignatureAsync(x.Org, r1, 1), await SessionOfSignatureAsync(x.Org, r2, 1));
        await FactorRefusedAsync(await SignAsync(fx, dana, r3, 1, F.None, client: fresh), "session confirm only");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, r3));
    }

    [Fact] // PEN-21-AC3: after AC2 Dana signs in again (a new session): its first_signed_at is NULL and the 10:20 signing needs both components again
    public async Task PEN21_AC3_GivenNewSession_WhenSigning_ThenBothComponentsAgain()
    {
        var (x, dana) = await Part11OrgAsync("p21-ac3");
        Now = Day16(7, 30);
        await RelaxedAsync(fx, x, Slotted, "2027-01-18");
        Now = Day16(9, 30);
        var r1 = await SlottedAsync(dana.Client, x, "CA-1");
        var r2 = await SlottedAsync(dana.Client, x, "CA-2");
        await SignOkAsync(fx, dana, r1, 1, F.Both);
        Now = Day16(10, 15);
        var again = await SignInAgainAsync(fx, x, dana);
        Now = Day16(10, 20);
        await FactorRefusedAsync(await SignAsync(fx, dana, r2, 1, F.Password, client: again), "new session: one component");
        await SignOkAsync(fx, dana, r2, 1, F.Both, client: again);
        var s1 = await SessionOfSignatureAsync(x.Org, r1, 1);
        var s2 = await SessionOfSignatureAsync(x.Org, r2, 1);
        Assert.NotEqual(s1, s2);
        Assert.Equal("2027-01-18T16:20", await FirstSignedAsync(x.Org, s2));
    }

    [Fact] // PEN-21-AC4: a relaxed type on a shared_device session: the second signing with one component is refused signature_factor_required (strict applies)
    public async Task PEN21_AC4_GivenSharedDeviceSession_WhenSecondSigningOneComponent_ThenRefused()
    {
        var (x, _) = await Part11OrgAsync("p21-ac4");
        Now = Day16(7, 30);
        await RelaxedAsync(fx, x, Slotted, "2027-01-18");
        Now = Day16(8);
        var kiosk = await SharedSignerAsync(fx, x, "Kim");
        await AttestSignersAsync(fx, x); // Run 15 R2 (disclosed amendment, F1639): Kim is granted after the switch-on; attested like the others (PD13)
        var r1 = await SlottedAsync(kiosk.Client, x, "CA-1");
        var r2 = await SlottedAsync(kiosk.Client, x, "CA-2");
        Now = Day16(9, 30);
        await SignOkAsync(fx, kiosk, r1, 1, F.Both);
        Now = Day16(9, 40);
        await FactorRefusedAsync(await SignAsync(fx, kiosk, r2, 1, F.Password), "shared device: one component");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, r2));
    }

    [Fact] // PEN-21-AC5 as ruled by K522: an SSO-only signer (no credential row, session signin_method sso_oidc) at Part 11 is refused with the named code, never signature_credential_invalid, and nothing is stored; the relaxed setting does not change that
    public async Task PEN21_AC5_K522_GivenSsoOnlySigner_WhenPart11Signing_ThenRefusedWithNamedCode()
    {
        var (x, dana) = await Part11OrgAsync("p21-k522");
        Now = Day16(7, 30);
        await RelaxedAsync(fx, x, Slotted, "2027-01-18");
        Now = Day16(9, 28);
        var rec = await SlottedAsync(dana.Client, x, "CA-SSO");
        await fx.SuperExecWithoutTriggersAsync("DELETE FROM app.credential WHERE user_id = @u", ("u", dana.Id));
        await fx.SuperExecWithoutTriggersAsync("""
            DO $do$ BEGIN
              IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'session' AND column_name = 'signin_method') THEN
                EXECUTE 'UPDATE app.session SET signin_method = ''sso_oidc'', idp_authenticated_at = now() WHERE user_id = ''' || @u::text || ''' AND ended_at IS NULL';
              END IF;
            END $do$;
            """.Replace("@u::text", $"'{dana.Id}'", StringComparison.Ordinal));
        Now = Day16(9, 30);
        var body = await R9Calc.RefusedAsync(await SignAsync(fx, dana, rec, 1, F.Code), 403, SsoPasswordUnavailable, null, "SSO-only signer with a code");
        Assert.DoesNotContain("signature_credential_invalid", body, StringComparison.Ordinal);
        var body2 = await SignAsync(fx, dana, rec, 1, F.Both);
        Assert.Contains(SsoPasswordUnavailable, await body2.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec));
    }

    [Fact] // PEN-21-AC6: administrator A drafts relaxed; A's approval is 403; B approves (records.stepupsetting.approved); signing stays strict until effective_from; a work order record type is refused 422 step_up_mode_not_supported
    public async Task PEN21_AC6_GivenDraftByA_WhenAApprovesThenB_Then403ThenApprovedAndStrictUntilEffective()
    {
        var (x, dana) = await Part11OrgAsync("p21-ac6");
        Now = Day16(7, 30);
        await RrOnAttestedAsync(fx, x); // Run 15 R2 (disclosed amendment, F1639/PD1): drafting needs regulated_records on; its signers attested (PD13)
        var draft = R9Calc.Id(await R9Calc.OkAsync(await DraftStepUpAsync(x.AdminA, Slotted, await fx.RecordTypeIdAsync(x.Org, Slotted), "session_relaxed", "2027-01-19"), "A drafts"));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, StepUpDrafted, draft));
        Assert.Equal(HttpStatusCode.Forbidden, (await ApproveStepUpAsync(x.AdminA, draft)).StatusCode);
        await R9Calc.OkAsync(await ApproveStepUpAsync(x.AdminB, draft), "B approves");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, StepUpApproved, draft));

        // the records are created at 09:30 (after Dana's 08:00 role grant): the shared clock was set back to 07:30 for the draft
        Now = Day16(9, 30);
        var r1 = await SlottedAsync(dana.Client, x, "CA-1");
        var r2 = await SlottedAsync(dana.Client, x, "CA-2");
        await SignOkAsync(fx, dana, r1, 1, F.Both);
        Now = Day16(9, 40);
        await FactorRefusedAsync(await SignAsync(fx, dana, r2, 1, F.Password), "before effective_from the type stays strict");

        await R9Calc.RefusedAsync(await DraftStepUpAsync(x.AdminA, "work_order", await fx.RecordTypeIdAsync(x.Org, "work_order"), "session_relaxed", "2027-01-19"), 422, ModeNotSupported, null,
            "a work order type cannot be relaxed (K523)");
    }

    [Fact] // PEN-21-AC7: B (no setting) signs twice in one session and stays strict; A's setting id answers 404 for B on approve and withdraw; B's list holds none of A's rows; NC: A's administrator lists the A setting
    public async Task PEN21_AC7_GivenOtherOrganization_WhenUsingSettings_ThenStrictAnd404()
    {
        var (a, _) = await Part11OrgAsync("p21-ac7a");
        Now = Day16(7, 30);
        var aSetting = await RelaxedAsync(fx, a, Slotted, "2027-01-18");
        var (b, bert) = await Part11OrgAsync("p21-ac7b");
        var r1 = await SlottedAsync(bert.Client, b, "CA-1");
        var r2 = await SlottedAsync(bert.Client, b, "CA-2");
        Now = Day16(9, 30);
        await SignOkAsync(fx, bert, r1, 1, F.Both);
        Now = Day16(9, 40);
        await FactorRefusedAsync(await SignAsync(fx, bert, r2, 1, F.Password), "B stays strict");
        var unknown = await Inv.NotFoundBodyAsync(await R9Calc.OpPostAsync(b.AdminB, $"{StepUp}/{Guid.CreateVersion7()}/withdraw", new { reason = "QA unknown" }), "withdraw unknown id");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await R9Calc.OpPostAsync(b.AdminB, $"{StepUp}/{aSetting}/withdraw", new { reason = "QA stranger" }), "B withdraws A's setting"));
        Assert.Equal(HttpStatusCode.NotFound, (await ApproveStepUpAsync(b.AdminB, aSetting)).StatusCode);
        Assert.DoesNotContain(await R9Calc.ListAsync(b.AdminA, StepUp), r => R9Calc.G(r, "id") == aSetting);
        Assert.Contains(await R9Calc.ListAsync(a.AdminA, StepUp), r => R9Calc.G(r, "id") == aSetting); // NC1
    }

    [Fact] // PEN-21-AC8: a relaxed type, 20 new sessions; in each a two-component and a one-component signing (two records) are submitted together: the two-component one always succeeds, the one-component one succeeds only after it (credential_in_session), first_signed_at is stamped exactly once per session
    public async Task PEN21_AC8_GivenNewSessionParallelSignings_WhenRepeated20Times_ThenFirstStampedOnce()
    {
        var (x, dana) = await Part11OrgAsync("p21-ac8");
        Now = Day16(7, 30);
        await RelaxedAsync(fx, x, Slotted, "2027-01-18");
        Now = Day16(8);
        for (var i = 0; i < 20; i++)
        {
            var c = await SignInAgainAsync(fx, x, dana);
            var both = await SlottedAsync(c, x, $"CA-B{i:00}");
            var one = await SlottedAsync(c, x, $"CA-O{i:00}");
            var code = CodeOf(dana);
            var results = await Task.WhenAll(
                PostSigAsync(c, both, SigBody(1, await VersionAsync(c, both), fx.Password, code)),
                PostSigAsync(c, one, SigBody(1, await VersionAsync(c, one), fx.Password, null)));
            Assert.True(results[0].IsSuccessStatusCode, $"run {i}: two components always sign: {(int)results[0].StatusCode} {await results[0].Content.ReadAsStringAsync()}");
            var session = await SessionOfSignatureAsync(x.Org, both, 1);
            Assert.False(string.IsNullOrEmpty(await FirstSignedAsync(x.Org, session)), $"run {i}: first_signed_at stamped");
            if (results[1].IsSuccessStatusCode)
            {
                Assert.Equal("credential_in_session", await AuthMethodAsync(x.Org, one, 1));
            }
            else
            {
                await FactorRefusedAsync(results[1], $"run {i}: one component before the first signing committed");
            }

            Now = Now.AddMinutes(1);
        }
    }

    // ============================================================================ PEN-22 (server half)

    [Fact] // PEN-22-AC1: a new session (first_signed_at NULL) sends capturedOffline with clientTime 07:55; received 08:30: 409 signature_first_online_required, nothing stored, records.signature.refused carries the code
    public async Task PEN22_AC1_GivenNewSession_WhenOfflineCapturedFirst_Then409FirstOnline()
    {
        var x = await OrgAsync(fx, "p22-ac1");
        Now = Day16(7, 50);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await SlottedAsync(dana.Client, x);
        Now = Day16(8, 30);
        await R9Calc.RefusedAsync(await SignAsync(fx, dana, rec, 1, offline: true, clientTime: Day16(7, 55)), 409, FirstOnline, "The first signing in a session must be made online.", "offline first");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec));
        Assert.Contains(FirstOnline, await AuditTextAboutAsync(fx, x.Org, Refused, rec), StringComparison.Ordinal);
    }

    [Fact] // PEN-22-AC2: after an online signing at 09:30, a signing captured offline at 10:05 and received at 10:42 is stored with captured_offline true, client_time 10:05 and signed_at 10:42 (server receipt)
    public async Task PEN22_AC2_GivenOnlineFirst_WhenOfflineCapturedLater_ThenServerReceiptIsTimeOfRecord()
    {
        var x = await OrgAsync(fx, "p22-ac2");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var r1 = await SlottedAsync(dana.Client, x, "CA-1");
        var r2 = await SlottedAsync(dana.Client, x, "CA-2");
        Now = Day16(9, 30);
        await SignOkAsync(fx, dana, r1, 1);
        Now = Day16(10, 42);
        var signFrom = await R7.DbNowAsync(fx);
        var sig = await R9Calc.OkAsync(await SignAsync(fx, dana, r2, 1, offline: true, clientTime: Day16(10, 5), deviceId: "tablet-07"), "offline-captured signing");
        var signTo = await R7.DbNowAsync(fx);
        // Run 9 R7 (disclosed amendment, register K741, authorized by the Orchestrator): the signing time is the database clock (DE4); was Day16(10, 42)
        Assert.InRange(DateTimeOffset.Parse(R9Calc.S(sig, "signedAt")!, System.Globalization.CultureInfo.InvariantCulture), signFrom.AddMilliseconds(-5), signTo.AddMilliseconds(5));
        var row = (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, """
            SELECT captured_offline::text, to_char(client_time AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI'), coalesce(device_id, '')
            FROM app.record_signature WHERE pack_record_id = @r
            """, ("r", r2)))).Single();
        // Run 9 R7 (disclosed amendment, register K741, authorized by the Orchestrator): the signing time is the database clock (DE4); signed_at
        // (was 2027-01-18T16:42) is asserted by the window above, captured_offline, client_time and device_id stay exact
        Assert.Equal("true|2027-01-18T16:05|tablet-07", row);
        var stored = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT signed_at AT TIME ZONE 'UTC' FROM app.record_signature WHERE pack_record_id = @r", ("r", r2)));
        Assert.InRange(new DateTimeOffset(DateTime.SpecifyKind(stored, DateTimeKind.Utc)), signFrom.AddMilliseconds(-5), signTo.AddMilliseconds(5));
    }

    [Fact] // PEN-22-AC2 (work order): a step signing captured offline after an online signing in the session stores client_time and device_id on app.signature and keeps the server signed_at
    public async Task PEN22_AC2_GivenStepSigning_WhenOfflineCaptured_ThenClientTimeAndDeviceStored()
    {
        var x = await WoQa.SetupAsync(fx, "p22-wo");
        await R4bQa.SignatureRulesAsync(fx, x, throttleCount: 10, noticeCount: 10);
        var tec = await R4bQa.PersonAsync(fx, x, "TEC", "tess", false, x.O.Org.SiteId);
        var (t, _) = await R4bQa.TemplateAsync(x, "R3 offline", [R4aQa.Step("signature", "First sign-off", meaning: "Completed"), R4aQa.Step("signature", "Second sign-off", meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");
        await R4bQa.SignedAsync(await R4bQa.SignStepAsync(tec.Client, await R4aQa.StepIdAsync(x.Admin, wo, "First sign-off")), "online step signing");
        var claimed = DateTimeOffset.UtcNow.AddMinutes(-20);
        var step2 = await R4aQa.StepIdAsync(x.Admin, wo, "Second sign-off");
        var sig = WoQa.Id(await R4bQa.SignedAsync(await R4bQa.SignAsync(tec.Client,
            new { subjectType = "work_order_step", subjectId = step2, meaning = "Completed", capturedOffline = true, clientTime = claimed, deviceId = "phone-12" }), "offline step signing"));
        var row = (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT (client_time IS NOT NULL)::text, coalesce(device_id, ''), (signed_at > client_time)::text FROM app.signature WHERE id = @s", ("s", sig)))).Single();
        Assert.Equal("true|phone-12|true", row);
    }

    [Fact] // PEN-22-AC3: a shared_device session that has signed online sends capturedOffline: 403 signature_offline_shared_device, nothing stored
    public async Task PEN22_AC3_GivenSharedDevice_WhenOfflineCaptured_Then403()
    {
        var x = await OrgAsync(fx, "p22-ac3");
        Now = Day16(8);
        var kiosk = await SharedSignerAsync(fx, x, "Kim");
        var r1 = await SlottedAsync(kiosk.Client, x, "CA-1");
        var r2 = await SlottedAsync(kiosk.Client, x, "CA-2");
        Now = Day16(9, 30);
        await SignOkAsync(fx, kiosk, r1, 1);
        Now = Day16(9, 45);
        await R9Calc.RefusedAsync(await SignAsync(fx, kiosk, r2, 1, offline: true, clientTime: Day16(9, 40)), 403, OfflineShared, null, "offline on a shared device");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, r2));
    }

    [Fact] // PEN-22-AC4: the accepted offline-captured request replayed with the same X-Client-Operation-Id returns the same signature id; exactly one row
    public async Task PEN22_AC4_GivenAcceptedRequest_WhenReplayed_ThenSameSignatureOneRow()
    {
        var x = await OrgAsync(fx, "p22-ac4");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var r1 = await SlottedAsync(dana.Client, x, "CA-1");
        var r2 = await SlottedAsync(dana.Client, x, "CA-2");
        Now = Day16(9, 30);
        await SignOkAsync(fx, dana, r1, 1);
        Now = Day16(10, 42);
        const string op = "0197a3c2-5e10-7b0e-9c44-2f6a1d3b8e55";
        var body = SigBody(1, await VersionAsync(dana.Client, r2), fx.Password, null, offline: true, clientTime: Day16(10, 5));
        var first = await R9Calc.OkAsync(await PostSigAsync(dana.Client, r2, body, op), "first");
        var again = await R9Calc.OkAsync(await PostSigAsync(dana.Client, r2, body, op), "replay");
        Assert.Equal(R9Calc.Id(first), R9Calc.Id(again));
        Assert.Equal(1L, await SigCountAsync(fx, x.Org, r2));
    }

    [Fact] // PEN-22-AC5: B reads A's offline-captured signature (404) and replays A's operation id against A's record (404, no row); B's own record with A's operation id signs B's record only; NC: A's administrator reads it
    public async Task PEN22_AC5_GivenOtherOrganization_WhenReadingOrReplaying_Then404AndOwnDataOnly()
    {
        var a = await OrgAsync(fx, "p22-ac5a");
        Now = Day16(8);
        var dana = await SignerAsync(fx, a, "Dana");
        var r1 = await SlottedAsync(dana.Client, a, "CA-1");
        var r2 = await SlottedAsync(dana.Client, a, "CA-2");
        Now = Day16(9, 30);
        await SignOkAsync(fx, dana, r1, 1);
        Now = Day16(10, 42);
        var op = Guid.NewGuid().ToString();
        var aSig = R9Calc.Id(await R9Calc.OkAsync(await SignAsync(fx, dana, r2, 1, op: op, offline: true, clientTime: Day16(10, 5)), "A offline"));

        var b = await OrgAsync(fx, "p22-ac5b");
        Now = Day16(10, 50);
        var bert = await SignerAsync(fx, b, "Bert");
        var bRec = await SlottedAsync(bert.Client, b, "CA-B");
        Assert.Equal(HttpStatusCode.NotFound, (await AsSignedRecAsync(b.AdminA, aSig)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostSigAsync(bert.Client, r2, SigBody(1, 1, fx.Password, null), op)).StatusCode);
        var bSig = await R9Calc.OkAsync(await PostSigAsync(bert.Client, bRec, SigBody(1, await VersionAsync(bert.Client, bRec), fx.Password, null), op), "B's own record with A's op id");
        Assert.NotEqual(aSig, R9Calc.Id(bSig));
        Assert.Equal(1L, await SigCountAsync(fx, a.Org, r2));
        Assert.Equal(HttpStatusCode.OK, (await AsSignedRecAsync(a.AdminA, aSig)).StatusCode); // NC1
    }
}
