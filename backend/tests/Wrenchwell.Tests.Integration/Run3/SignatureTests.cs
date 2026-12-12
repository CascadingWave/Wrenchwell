using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R4bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R4b, signatures (WOM-25, WOM-51; Checklists spec 10 and 10.1 SG1, SG3; D9; contract F61, F63, F64). A checklist signature
/// step is signed through POST /signatures, which records the step in the same transaction. Routes, bodies and reads: <see cref="R4bQa"/>
/// D1-D5, D13. Red until the round exists.
/// D9 is binding over the WOM-51-AC2 wording ("full credentials at the first signing, one component afterwards" is NOT built): the
/// Part-11-style test asks for password AND second factor at every signing.
/// Not demonstrable here (Gate 3): the positive "personal PIN" path on a shared device - a badge (the only PIN today) is issued only
/// to an Operator and Driver holding only that role (PLT-53 AC7), and that role has no work_orders.sign; the negative half (a PIN
/// for a person without one stores nothing) is covered.
/// </summary>
public sealed class SignatureTests(TestDatabase fx)
{
    private const string Sig1 = "Technician sign-off";
    private const string Sig2 = "Supervisor witness sign-off";

    /// <summary>An organization with signature rules, a technician (personal or shared session), an order In progress assigned to them with two signature steps.</summary>
    private async Task<(WoQa.Ctx X, Person Tec, Guid Wo, Guid Step1, Guid Step2)> SignableAsync(string key, bool shared = false, bool part11 = false,
        int throttleCount = 10, int throttleSeconds = 60, int noticeCount = 10)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await SignatureRulesAsync(fx, x, part11: part11, throttleCount: throttleCount, throttleSeconds: throttleSeconds, noticeCount: noticeCount);
        var tec = await PersonAsync(fx, x, "TEC", "tess", shared, x.O.Org.SiteId);
        var (t, _) = await TemplateAsync(x, "Signoff " + key,
            [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", Sig1, meaning: "Completed"), R4aQa.Step("signature", Sig2, meaning: "Completed")]);
        var wo = await AssignedOrderAsync(fx, x, t, tec.Id);
        await WoQa.OkAsync(await StartAsync(tec.Client, wo), "start by the assignee");
        return (x, tec, wo, await R4aQa.StepIdAsync(x.Admin, wo, Sig1), await R4aQa.StepIdAsync(x.Admin, wo, Sig2));
    }

    // ============================================================================ SG1 simple level, personal device (WOM-25-AC1, WOM-51-AC1)

    [Fact] // WOM-25-AC1 / WOM-51-AC1: on a personal device the logged-in technician confirms; name snapshot, role, meaning, time, level simple, session method and the record hash are stored; the step is recorded and shows the signature; workorders.signature.signed once
    public async Task WOM25_AC1_GivenPersonalDeviceSimpleLevel_WhenTechnicianSigns_ThenSignatureStoredStepRecordedAndAudited()
    {
        var (x, tec, wo, step, _) = await SignableAsync("r4b-sig-simple");
        var policy = await PolicyAsync(tec.Client, step);
        Assert.Equal("simple", (string?)policy["level"]);
        Assert.Equal("personal", (string?)policy["deviceClass"]);
        Assert.Empty(Requires(policy)); // D9: confirm in the dialog, nothing else asked

        var sig = await SignedAsync(await SignStepAsync(tec.Client, step), "sign (personal, simple)");

        Assert.Equal(tec.Name, (string?)sig["signerName"]);
        Assert.Equal(tec.Id.ToString(), (string?)sig["signerUserId"]);
        Assert.Equal("simple", (string?)sig["level"]);
        Assert.Equal("session", (string?)sig["authMethod"]);
        Assert.Equal("personal", (string?)sig["deviceClass"]);
        Assert.Equal("signed", (string?)sig["state"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)sig["meaning"]), "the meaning is recorded");
        Assert.False(string.IsNullOrWhiteSpace((string?)sig["recordHash"]), "the record hash links the signature to the record version signed (WOM-51-AC1)");
        Assert.True(sig["signedAt"] is not null, "the server signing time is recorded");

        var id = WoQa.Id(sig);
        var row = (await SignatureRowAsync(fx, x.Org, id)).Split('|');
        Assert.Equal(new[] { tec.Name, "simple", "session", "personal", "signed", "work_order_step", tec.Id.ToString(), "true" }, row);
        var stepRow = (await StepSignatureAsync(fx, x.Org, step)).Split('|');
        Assert.NotEqual("pending", stepRow[0]);
        Assert.Equal("true", stepRow[1]);
        Assert.Contains(tec.Name, (await R4aQa.StepAsync(tec.Client, wo, Sig1)).ToJsonString(), StringComparison.Ordinal); // shown on the step
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Signed, wo));

        var read = await WoQa.OkAsync(await SignatureAsync(tec.Client, id), "GET signature");
        Assert.Equal(tec.Name, (string?)read["signerName"]);
        Assert.Equal((string?)sig["recordHash"], (string?)read["recordHash"]);
        Assert.False((bool?)read["changedAfterSigning"] ?? false);
    }

    [Fact] // WOM-25-AC5 / WOM-51-AC5: a lost response retried with the same client operation id stores exactly one signature and answers the same one
    public async Task WOM25_AC5_GivenSameOperationIdTwice_WhenSigning_ThenExactlyOneSignature()
    {
        var (x, tec, wo, step, _) = await SignableAsync("r4b-sig-replay");
        var op = Guid.CreateVersion7().ToString();

        var first = await SignedAsync(await SignStepAsync(tec.Client, step, op: op), "first send");
        var again = await SignedAsync(await SignStepAsync(tec.Client, step, op: op), "retry with the same operation id");

        Assert.Equal(WoQa.Id(first), WoQa.Id(again));
        Assert.Equal(1L, await SignatureRowsAsync(fx, x.Org, step));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Signed, wo));
    }

    // ============================================================================ shared device (WOM-25-AC2; D9)

    [Fact] // WOM-25-AC2: on a shared device a fresh credential is required for EVERY signature; no credential and a wrong one store nothing (the wrong one is audited, never echoed); the right password signs with method credential
    public async Task WOM25_AC2_GivenSharedDevice_WhenSigningTwoSteps_ThenFreshCredentialEachTimeAndWrongStoresNothing()
    {
        var (x, tec, wo, step1, step2) = await SignableAsync("r4b-sig-shared", shared: true);
        var policy = await PolicyAsync(tec.Client, step1);
        Assert.Equal("shared", (string?)policy["deviceClass"]);
        Assert.NotEmpty(Requires(policy));

        await WoQa.RefusedAsync(await SignStepAsync(tec.Client, step1), (HttpStatusCode)422, null, "shared device without a credential");
        const string Wrong = "NotMyPassword-913!";
        var refused = await SignStepAsync(tec.Client, step1, credential: Wrong);
        await WoQa.RefusedAsync(refused, (HttpStatusCode)422, "signature_credential_invalid", "wrong password");
        Assert.DoesNotContain(Wrong, await TextAsync(refused), StringComparison.Ordinal);
        Assert.Equal(0L, await SignatureRowsAsync(fx, x.Org, step1));
        Assert.StartsWith("pending|", await StepSignatureAsync(fx, x.Org, step1), StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, AttemptFailed, wo, tec.Id));
        Assert.DoesNotContain(Wrong, await AuditTextAsync(fx, x.Org, AttemptFailed, wo, tec.Id), StringComparison.Ordinal);

        var sig = await SignedAsync(await SignStepAsync(tec.Client, step1, credential: fx.Password), "shared device, right password");
        Assert.Equal("credential", (string?)sig["authMethod"]);
        Assert.Equal("shared", (string?)sig["deviceClass"]);

        // the second signature in the same session asks again
        await WoQa.RefusedAsync(await SignStepAsync(tec.Client, step2), (HttpStatusCode)422, null, "second signature without a credential");
        Assert.Equal(0L, await SignatureRowsAsync(fx, x.Org, step2));
        Assert.Equal("credential", (string?)(await SignedAsync(await SignStepAsync(tec.Client, step2, credential: fx.Password), "second signature"))["authMethod"]);
        Assert.Equal(2L, await AuditAsync(fx, x.Org, Signed, wo));
    }

    [Fact] // D9 / F63: a PIN offered by a person who has none (never a role PIN) is refused like a wrong credential and stores nothing
    public async Task WOM25_AC2_GivenSharedDeviceAndPersonWithoutPin_WhenSigningWithPin_ThenRefusedNothingStored()
    {
        var (x, tec, _, step, _) = await SignableAsync("r4b-sig-nopin", shared: true);
        await WoQa.RefusedAsync(await SignStepAsync(tec.Client, step, pin: "2580"), (HttpStatusCode)422, "signature_credential_invalid", "PIN of a person without one");
        Assert.Equal(0L, await SignatureRowsAsync(fx, x.Org, step));
    }

    // ============================================================================ Part-11-style (WOM-51-AC2 as ruled by D9)

    [Fact] // WOM-51-AC2 (D9): with part11 enabled the password AND a second factor are required at EACH signing; password only, PIN only and a wrong code store nothing; the event records the level
    public async Task WOM51_AC2_GivenPart11Enabled_WhenSigningTwice_ThenPasswordAndSecondFactorEachTime()
    {
        var (x, tec, wo, step1, step2) = await SignableAsync("r4b-sig-p11", part11: true);
        var policy = await PolicyAsync(tec.Client, step1);
        Assert.Equal("part11", (string?)policy["level"]);
        Assert.Contains("credential", Requires(policy));
        Assert.Contains("second_factor", Requires(policy));

        await WoQa.RefusedAsync(await SignStepAsync(tec.Client, step1, credential: fx.Password), (HttpStatusCode)422, null, "part11 with the password only");
        await WoQa.RefusedAsync(await SignStepAsync(tec.Client, step1, pin: "2580"), (HttpStatusCode)422, null, "part11 with a PIN alone");
        await WoQa.RefusedAsync(await SignStepAsync(tec.Client, step1, credential: fx.Password, secondFactor: "000000"), (HttpStatusCode)422, "signature_credential_invalid",
            "part11 with a wrong second factor");
        Assert.Equal(0L, await SignatureRowsAsync(fx, x.Org, step1));

        var first = await SignedAsync(await SignStepAsync(tec.Client, step1, credential: fx.Password, secondFactor: await NextCodeAsync(tec)), "part11 first signing");
        Assert.Equal("part11", (string?)first["level"]);
        Assert.Equal("credential_and_second_factor", (string?)first["authMethod"]);

        // D9 (not the WOM-51 "one component afterwards" wording): the second signing in the same session needs both again
        await WoQa.RefusedAsync(await SignStepAsync(tec.Client, step2, credential: fx.Password), (HttpStatusCode)422, null, "part11 second signing with the password only");
        Assert.Equal(0L, await SignatureRowsAsync(fx, x.Org, step2));
        var second = await SignedAsync(await SignStepAsync(tec.Client, step2, credential: fx.Password, secondFactor: await NextCodeAsync(tec)), "part11 second signing");
        Assert.Equal("credential_and_second_factor", (string?)second["authMethod"]);

        Assert.Equal(2L, await AuditAsync(fx, x.Org, Signed, wo));
        Assert.Contains("part11", await AuditTextAsync(fx, x.Org, Signed, wo), StringComparison.Ordinal);
    }

    // ============================================================================ SG3 failed attempts (WOM-51-AC3; F63)

    [Fact] // WOM-51-AC3 / SG3: repeated wrong credentials are each audited, throttled after the rule count (429 with Retry-After, even for the right password), one signature.failures notice to the administrators at the threshold; never an account lock - after the wait the right password signs and sign-in still works
    public async Task WOM51_AC3_GivenRepeatedWrongCredentials_WhenSigning_ThenThrottledNoticeOnceNoLock()
    {
        var (x, tec, wo, step, _) = await SignableAsync("r4b-sig-throttle", shared: true, throttleCount: 3, throttleSeconds: 3, noticeCount: 3);
        const string Wrong = "Wrong-Credential-77!";
        for (var i = 1; i <= 3; i++)
        {
            await WoQa.RefusedAsync(await SignStepAsync(tec.Client, step, credential: Wrong), (HttpStatusCode)422, "signature_credential_invalid", $"wrong password {i}");
        }

        var throttled = await SignStepAsync(tec.Client, step, credential: fx.Password);
        await WoQa.RefusedAsync(throttled, (HttpStatusCode)429, "signature_throttled", "fourth attempt inside the window");
        Assert.True(throttled.Headers.RetryAfter is not null, "the throttle answer carries Retry-After");
        Assert.Equal(0L, await SignatureRowsAsync(fx, x.Org, step));
        Assert.Equal(3L, await AuditAsync(fx, x.Org, AttemptFailed, wo, tec.Id));
        Assert.DoesNotContain(Wrong, await AuditTextAsync(fx, x.Org, AttemptFailed, wo, tec.Id), StringComparison.Ordinal);
        Assert.Equal(1L, await NoticesToAsync(fx, x.Org, NoticeSignatureFailures, x.O.Org.AdminId));

        var wait = throttled.Headers.RetryAfter!.Delta ?? TimeSpan.FromSeconds(3);
        await Task.Delay(wait + TimeSpan.FromSeconds(1));
        var sig = await SignedAsync(await SignStepAsync(tec.Client, step, credential: fx.Password), "right password after the wait");
        Assert.Equal("signed", (string?)sig["state"]);
        Assert.Equal(1L, await NoticesToAsync(fx, x.Org, NoticeSignatureFailures, x.O.Org.AdminId)); // once, at the threshold

        // never an account lock: the password step of sign-in still answers for MFA
        var probe = await R2.OkJsonAsync(await new ApiClient(fx.Api).PostAsync("/api/v1/auth/sign-in", SignInBody(x, tec.Email, fx.Password, false)));
        Assert.Equal("mfa_required", (string?)probe["status"]);
    }

    // ============================================================================ who can sign (WOM-25-AC3, WOM-51-AC3 negative)

    [Fact] // WOM-25-AC3 / WOM-51-AC3: without work_orders.sign 403; a service account key refused; organization B 404; no session 401; nothing stored
    public async Task WOM25_AC3_GivenNoSignRightMachineOrgBOrAnonymous_WhenSigning_ThenRefusedAndNothingStored()
    {
        var (x, _, _, step, _) = await SignableAsync("r4b-sig-who");
        var b = await WoQa.SetupAsync(fx, "r4b-sig-who-b");
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pia"); // spec 8: the Planner has no work_orders.sign

        await WoQa.RefusedAsync(await SignStepAsync(pln.Client, step), HttpStatusCode.Forbidden, null, "planner without sign");
        await WoQa.RefusedAsync(await SignStepAsync(b.Admin, step), HttpStatusCode.NotFound, null, "organization B administrator");
        await WoQa.RefusedAsync(await SignStepAsync(new ApiClient(fx.Api), step), HttpStatusCode.Unauthorized, null, "no session");

        // CG-18: only a human can sign - a service account key is refused whatever its scopes
        var account = await R3.CreatedJsonAsync(await x.Admin.PostAsync("/api/v1/service-accounts",
            new { name = "QA signer " + Guid.NewGuid().ToString("N")[..4], purpose = "QA machine client", ownerUserId = x.O.Org.AdminId, scopes = new[] { "work_orders.view" } }));
        var key = (string)(await R6.KeyAsync(x.Admin, WoQa.Id(account), DateOnly.FromDateTime(DateTime.UtcNow).AddDays(9)))["key"]!;
        using var machine = R6.Machine(fx, key);
        var res = await R6.PostJsonAsync(machine, Signatures, SignBody("work_order_step", step));
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, $"service account: expected 403/401, got {(int)res.StatusCode}");

        Assert.Equal(0L, await SignatureRowsAsync(fx, x.Org, step));
    }

    [Fact] // spec 10 / WOM-25-AC3: a stored signature is not readable from organization B (404); an unknown subject 404; a missing subject type 422; signing a step of an order not In progress 409; nothing stored
    public async Task WOM25_GivenOtherOrgUnknownSubjectOrOrderNotStarted_WhenReadingOrSigning_ThenRefused()
    {
        var (x, tec, _, step, _) = await SignableAsync("r4b-sig-neg");
        var b = await WoQa.SetupAsync(fx, "r4b-sig-neg-b");
        var id = WoQa.Id(await SignedAsync(await SignStepAsync(tec.Client, step), "sign"));
        await WoQa.RefusedAsync(await SignatureAsync(b.Admin, id), HttpStatusCode.NotFound, null, "organization B reads the signature");
        await WoQa.RefusedAsync(await SignatureAsync(tec.Client, Guid.CreateVersion7()), HttpStatusCode.NotFound, null, "unknown signature");

        await WoQa.RefusedAsync(await SignStepAsync(tec.Client, Guid.CreateVersion7()), HttpStatusCode.NotFound, null, "unknown step");
        await WoQa.RefusedAsync(await SignAsync(tec.Client, new { subjectType = (string?)null, subjectId = step, meaning = "Completed" }), (HttpStatusCode)422, null, "no subject type");
        await WoQa.RefusedAsync(await SignAsync(tec.Client, new { subjectType = "spreadsheet", subjectId = step, meaning = "Completed" }), (HttpStatusCode)422, null, "unknown subject type");

        // SG1 guard "subject in a state that expects this signature": an Approved (not started) order's signature step
        var (t, _) = await TemplateAsync(x, "Unstarted", [R4aQa.Step("signature", "Sign-off", meaning: "Completed")]);
        var wo2 = await AssignedOrderAsync(fx, x, t, tec.Id);
        var unstarted = await R4aQa.StepIdAsync(x.Admin, wo2, "Sign-off");
        await WoQa.RefusedAsync(await SignStepAsync(tec.Client, unstarted), HttpStatusCode.Conflict, null, "order not In progress");
        Assert.Equal(0L, await SignatureRowsAsync(fx, x.Org, unstarted));
    }

    // ============================================================================ the signature stays linked (WOM-51-AC4; spec 10 signer_name)

    [Fact] // WOM-51-AC4 / spec 10.1: when the signed content changes later (an addendum-like change), the signature shows "Record changed after signing" and is itself never altered
    public async Task WOM51_AC4_GivenSignedStepChangedLater_WhenSignatureRead_ThenChangedAfterSigningAndSignatureUnchanged()
    {
        var (x, tec, _, step, _) = await SignableAsync("r4b-sig-hash");
        var sig = await SignedAsync(await SignStepAsync(tec.Client, step), "sign");
        var id = WoQa.Id(sig);
        var before = await SignatureRowAsync(fx, x.Org, id);

        // the content changes after signing (an addendum would; R6 builds addenda): the step's note and label, bypassing the API
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_step SET note = 'Addendum: torque re-checked', label = label || ' (amended)' WHERE id = @s", ("s", step));

        var res = await SignatureAsync(tec.Client, id);
        var read = await WoQa.OkAsync(res, "GET signature after the change");
        Assert.True((bool?)read["changedAfterSigning"] == true || read.ToJsonString().Contains(ChangedMessage, StringComparison.Ordinal),
            $"the signature reports the change: {read.ToJsonString()}");
        Assert.Equal((string?)sig["recordHash"], (string?)read["recordHash"]);
        Assert.Equal(before, await SignatureRowAsync(fx, x.Org, id));
    }

    [Fact] // spec 10 "signer_name (snapshot of the printed name at signing; a later profile rename never changes it)" / scr-sig-dialog acceptance
    public async Task WOM25_GivenSignerRenamedLater_WhenSignatureRead_ThenPrintedNameIsTheSnapshot()
    {
        var (x, tec, _, step, _) = await SignableAsync("r4b-sig-rename");
        var id = WoQa.Id(await SignedAsync(await SignStepAsync(tec.Client, step), "sign"));

        await fx.SuperExecWithoutTriggersAsync("UPDATE app.app_user SET full_name = 'Renamed Person' WHERE id = @u", ("u", tec.Id));

        Assert.Equal(tec.Name, (string?)(await WoQa.OkAsync(await SignatureAsync(x.Admin, id), "GET signature after the rename"))["signerName"]);
        Assert.StartsWith(tec.Name + "|", await SignatureRowAsync(fx, x.Org, id), StringComparison.Ordinal);
    }

    [Fact] // spec 10.1 / F61: the signature row is immutable for the application (content columns cannot be updated, rows cannot be deleted)
    public async Task WOM25_GivenStoredSignature_WhenAppRoleUpdatesOrDeletes_ThenDatabaseRefuses()
    {
        var (x, tec, _, step, _) = await SignableAsync("r4b-sig-immutable");
        var id = WoQa.Id(await SignedAsync(await SignStepAsync(tec.Client, step), "sign"));

        await fx.AsAppAsync(x.Org, async c => await Sql.RaisesAsync(c, "UPDATE app.signature SET signer_name = 'Someone else' WHERE id = @s", ("s", id)));
        await fx.AsAppAsync(x.Org, async c => await Sql.RaisesAsync(c, "DELETE FROM app.signature WHERE id = @s", ("s", id)));
        Assert.StartsWith(tec.Name + "|", await SignatureRowAsync(fx, x.Org, id), StringComparison.Ordinal);
    }

}
