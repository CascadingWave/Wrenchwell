using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R3a, WOM-51-R8 server acceptance of device-attested offline signatures (QA Engineer, tests first, RED).
/// REUSE+ (Addendum 5.5, D31, G9, R8-33/R8-34): <c>SignRequest</c> gains an OPTIONAL <c>deviceAttestation
/// {method, deviceId, verifiedAt}</c>, additive within v1, on the EXISTING route POST /api/v1/signatures - here
/// reached on the mobile bearer path (R8.BearerAsync). Accepted ONLY when the caller is a mobile-bearer session whose
/// principal device EQUALS attestation.deviceId, that device is registered and active, and the tenant signature level
/// is simple - then the signature stores auth_method 'device_pin_offline' with signer, meaning, occurred_at and a
/// separate recorded_at (signed_at). Every other case refuses: Part 11 tenant 422 offline_signature_not_allowed;
/// a revoked device or another user's device 403 with NO signature (quarantining the op is the CLIENT's job - no
/// server-side quarantine rows are asserted here); a cookie session sending an attestation is refused. M204 widens the
/// app.signature auth_method CHECK with 'device_pin_offline' and couples it to level simple.
/// Red reason today: deviceAttestation is unread by SignRequest (a simple-tenant mobile-bearer sign stores
/// auth_method 'session', not 'device_pin_offline'), and the app.signature CHECK constraints know no
/// 'device_pin_offline' (M204 does not exist).
/// QA pins ruled by the Developer at round time (this file is the one place they live):
///  B1. The attestation field is `deviceAttestation` {method "device_pin", deviceId (the SERVER device row id,
///      R8Support A3 reading), verifiedAt ISO}; the refusal statuses are 422 (Part 11) and 403 (device mismatch,
///      revoked, foreign user) per the entry's ACs.
///  B2. A cookie session sending an attestation answers a 4xx refusal (the entry says only "refused"); the test
///      accepts 400/401/403/422 but NEVER a stored signature.
///  B3. Part 11 is switched on through the rules workflow (rule set workorders.signature, key
///      signature.part11_enabled, bool) like R8.SetMinVersionAsync - not the R4bQa direct-insert shortcut.
/// </summary>
public sealed class R3aSignatureTests(TestDatabase fx)
{
    private const string StepLabel = "Technician sign-off";

    private sealed record MobileSigner(WoQa.Ctx X, R8.MobileUser U, R8.MobileSession S, Guid Wo, Guid Step);

    /// <summary>An organization, a mobile-enrolled technician signed in on the bearer path (device registered by
    /// MobileSignInAsync), an order In progress assigned to them with one signature step.</summary>
    private async Task<MobileSigner> SignableAsync(string key, bool part11 = false)
    {
        var x = await WoQa.SetupAsync(fx, key);
        if (part11) await Part11OnAsync(x);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "tec", WoQa.Roles("TEC"));
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        var (t, _) = await R4bQa.TemplateAsync(x, "Mobile signoff " + key, [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", StepLabel, meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, u.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(u.Web, wo), "start by the assignee");
        return new MobileSigner(x, u, s, wo, await R4aQa.StepIdAsync(x.Admin, wo, StepLabel));
    }

    /// <summary>B3: signature.part11_enabled = true through the drafts/approve rules workflow (different approver).</summary>
    private async Task Part11OnAsync(WoQa.Ctx x)
    {
        var admin = await fx.AdminAsync(x.O);
        var res = await admin.PostAsync("/api/v1/rules/drafts", new
        {
            name = R4bQa.RuleSet,
            effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.Date).ToString("yyyy-MM-dd"),
            sourceCitation = "QA Part 11 style on",
            values = new[] { new { key = R4bQa.KeyPart11, @bool = true } },
        });
        var draft = await ApiClient.JsonAsync(res);
        Assert.True((int)res.StatusCode < 300, $"draft the signature rule ({(int)res.StatusCode}: {draft.ToJsonString()})");
        var versionId = (string?)draft["id"] ?? (string?)draft["versionId"];
        Assert.False(string.IsNullOrEmpty(versionId), "the draft answer carries its version id");
        var admin2 = await fx.Admin2Async(x.O);
        res = await admin2.PostAsync($"/api/v1/rules/versions/{versionId}/approve", new { reason = "QA approve" });
        Assert.True((int)res.StatusCode < 300, $"approve the signature rule ({(int)res.StatusCode})");
    }

    /// <summary>B1: the SignRequest body with the additive deviceAttestation (client UUIDv7 id per MR8-10).</summary>
    private static object AttestedBody(Guid step, Guid deviceId, DateTimeOffset? occurredAt = null, Guid? id = null) => new
    {
        subjectType = "work_order_step",
        subjectId = step,
        meaning = "Completed",
        occurredAt = occurredAt ?? DateTimeOffset.UtcNow.AddHours(-2),
        // Developer adjustment (R3a, disclosed): a 2-hour-old occurred-at is LATE under the margin rule, and an
        // offline signature carries its late reason like every other late entry (MOB-10; the R3b screen prompts)
        lateReason = "Signed offline; synced when back in coverage",
        id = id ?? Guid.CreateVersion7(),
        deviceAttestation = new { method = "device_pin", deviceId, verifiedAt = DateTimeOffset.UtcNow.AddHours(-2).ToString("O") },
    };

    private Task<HttpResponseMessage> SignAttestedAsync(string access, object body) =>
        R8.BearerAsync(fx, access, HttpMethod.Post, R4bQa.Signatures, body, operationId: Guid.CreateVersion7().ToString());

    /// <summary>
    /// Run 9 Gate 4 K766 (disclosed): S2 (K757) makes a device-attested signing an offline capture, so the server's first-online rule applies (the
    /// first signing of a session is online, 409 signature_first_online_required). A test whose attested signing is meant to be ACCEPTED first signs
    /// one step online in the same mobile session (a second order of the same technician); nothing else about the test changes.
    /// </summary>
    private async Task OnlineFirstAsync(MobileSigner m, string key)
    {
        var (t, _) = await R4bQa.TemplateAsync(m.X, "Online first " + key, [R4aQa.Step("signature", "Online sign-off", meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, m.X, t, m.U.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(m.U.Web, wo), "start the online-first order");
        var step = await R4aQa.StepIdAsync(m.X.Admin, wo, "Online sign-off");
        await R4bQa.SignedAsync(await SignAttestedAsync(m.S.AccessToken, new { subjectType = "work_order_step", subjectId = step, meaning = "Completed" }),
            "the session's first signing, online");
    }

    // ============================================================================ WOM-51-R8-AC1 accepted for the right session

    [Fact] // WOM-51-R8-AC1: simple tenant, own registered active device: stored as device_pin_offline with occurred_at and a SEPARATE recorded_at
    public async Task WOM51R8_AC1_GivenSimpleTenantOwnActiveDevice_WhenAttestedOpApplies_ThenDevicePinOfflineSignatureStored()
    {
        var m = await SignableAsync("r8-r3a-sig-ok");
        await OnlineFirstAsync(m, "ok"); // Run 9 Gate 4 K766 (disclosed): the session's first signing is online (S2, K757)
        var occurred = DateTimeOffset.UtcNow.AddHours(-2);

        var sig = await R4bQa.SignedAsync(await SignAttestedAsync(m.S.AccessToken, AttestedBody(m.Step, m.S.DeviceId, occurred)), "device-attested offline signature");

        Assert.Equal("device_pin_offline", (string?)sig["authMethod"]); // the auditor can tell the method (Walter lens)
        Assert.Equal("simple", (string?)sig["level"]);
        Assert.Equal(m.U.Id.ToString(), (string?)sig["signerUserId"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)sig["signerName"]), "the signer snapshot is stored");
        Assert.Equal("Completed", (string?)sig["meaning"]);

        var occurredAt = DateTimeOffset.Parse((string)sig["occurredAt"]!);
        var recordedAt = DateTimeOffset.Parse((string)sig["signedAt"]!); // signed_at is the server recording time
        Assert.True(Math.Abs((occurredAt - occurred).TotalMinutes) < 1, "occurred_at is the technician's time, kept");
        Assert.True(recordedAt - occurredAt > TimeSpan.FromHours(1.5), "recorded_at is the server's own, separate time");

        var row = (await R4bQa.SignatureRowAsync(fx, m.X.Org, WoQa.Id(sig))).Split('|');
        Assert.Equal("simple", row[1]);
        Assert.Equal("device_pin_offline", row[2]); // the database row carries the method, not only the view
    }

    // ============================================================================ WOM-51-R8-AC2 Part 11 tenant refused

    [Fact] // WOM-51-R8-AC2 (negative): a Part 11 tenant answers 422 offline_signature_not_allowed and stores nothing
    public async Task WOM51R8_AC2_GivenPart11Tenant_WhenAttestedOpArrives_Then422AndNoSignature()
    {
        var m = await SignableAsync("r8-r3a-sig-p11", part11: true);

        var res = await SignAttestedAsync(m.S.AccessToken, AttestedBody(m.Step, m.S.DeviceId));

        Assert.Equal((HttpStatusCode)422, res.StatusCode);
        Assert.Contains("offline_signature_not_allowed", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, m.X.Org, m.Step)); // the entry stays unsigned on the app side
    }

    // ============================================================================ WOM-51-R8-AC3 wrong user or revoked device

    [Fact] // WOM-51-R8-AC3 (negative): an attestation naming ANOTHER device of the same user is not the principal device: 403, no signature
    public async Task WOM51R8_AC3_GivenAttestationNamingAnotherOwnDevice_WhenApplied_Then403AndNoSignature()
    {
        var m = await SignableAsync("r8-r3a-sig-dev2");
        var second = await R8.MobileSignInAsync(fx, m.X.O.Org.Code, m.U); // the same user's OTHER registered device

        var res = await SignAttestedAsync(m.S.AccessToken, AttestedBody(m.Step, second.DeviceId));

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode); // principal device must EQUAL attestation.deviceId
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, m.X.Org, m.Step));
    }

    [Fact] // WOM-51-R8-AC3 (negative): a revoked device and another USER's device id both answer 403 with no signature
    public async Task WOM51R8_AC3_GivenRevokedDeviceAndForeignUsersDevice_WhenEachApplied_Then403AndNoSignature()
    {
        var m = await SignableAsync("r8-r3a-sig-rev");
        var other = await R8.EnrolledUserAsync(fx, m.X.Org, m.X.O.Org.Code, "tec2", WoQa.Roles("TEC"));
        var otherSession = await R8.MobileSignInAsync(fx, m.X.O.Org.Code, other);

        // another user's device id in my attestation
        var res = await SignAttestedAsync(m.S.AccessToken, AttestedBody(m.Step, otherSession.DeviceId));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);

        // my own device, after revocation (PLT-62 registry)
        await R8.DeviceRevokeAsync(fx, m.X.Admin, m.S.DeviceId, "QA revoke for WOM-51-R8-AC3");
        res = await SignAttestedAsync(m.S.AccessToken, AttestedBody(m.Step, m.S.DeviceId));
        // R4a K8-59 (Developer, disclosed): the revoke ENDED this device's sessions, so its bearer is dead and the honest answer is
        // 401 (unauthenticated). This assertion was 403 before only because a dead bearer fell into the cookie CSRF check - green for
        // the wrong reason. The attestation-level 403 is still proven above (live bearer, another user's device), and "a revoked
        // device never signs" is proven by the zero signature rows below. On the device, a 401 whose refresh then fails (device
        // revoked) must route the held op to the quarantine intake, never drop it - owed in R4b (MOB-20, K8-54).
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode); // a revoked device never signs

        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, m.X.Org, m.Step)); // held on the CLIENT for review, never stored here
    }

    // ============================================================================ a cookie session never attests

    [Fact] // B2: the web cookie session sending a deviceAttestation is refused - the offline method is for mobile bearers only
    public async Task WOM51R8_GivenCookieSessionWithAttestation_WhenSigning_ThenRefusedAndNothingStored()
    {
        var m = await SignableAsync("r8-r3a-sig-cookie");

        var res = await R4aQa.WithOpAsync(m.U.Web, Guid.CreateVersion7().ToString(),
            () => m.U.Web.PostAsync(R4bQa.Signatures, AttestedBody(m.Step, m.S.DeviceId)));

        Assert.True(res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or (HttpStatusCode)422,
            $"a cookie session with an attestation is refused, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, m.X.Org, m.Step)); // and never quietly stored as a session signature
    }

    // ============================================================================ WOM-51-R8-AC4 tenancy

    [Fact] // WOM-51-R8-AC4: organization B reading A's signature answers 404 (the read route; MR8-23 holds the DB floor)
    public async Task WOM51R8_AC4_GivenOrgASignature_WhenOrgBReads_Then404()
    {
        var m = await SignableAsync("r8-r3a-sig-ten-a");
        await OnlineFirstAsync(m, "ten-a"); // Run 9 Gate 4 K766 (disclosed): the session's first signing is online (S2, K757)
        var sig = await R4bQa.SignedAsync(await SignAttestedAsync(m.S.AccessToken, AttestedBody(m.Step, m.S.DeviceId)), "org A signs");
        var id = WoQa.Id(sig);

        var b = await WoQa.SetupAsync(fx, "r8-r3a-sig-ten-b");
        var res = await R4bQa.SignatureAsync(b.Admin, id);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);

        var text = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("device_pin_offline", text, StringComparison.Ordinal); // nothing about the record leaks
    }

    // ============================================================================ M204 took

    [Fact] // M204: the auth_method CHECK admits device_pin_offline and couples it to level simple (part11 + device_pin_offline raises 23514)
    public async Task M204_GivenSignatureConstraints_ThenDevicePinOfflineAdmittedAndCoupledToSimpleLevel()
    {
        var defs = await fx.AsAppAsync(null, c => Sql.ScalarAsync<string>(c, """
            SELECT string_agg(pg_get_constraintdef(oid), ' | ')
            FROM pg_constraint WHERE conrelid = 'app.signature'::regclass AND contype = 'c'
            """));
        Assert.Contains("device_pin_offline", defs, StringComparison.Ordinal); // RED until M204 exists

        // the coupling: an owner-context INSERT of level part11 with the offline method violates a CHECK (23514)
        var x = await WoQa.SetupAsync(fx, "r8-r3a-sig-m204");
        var ex = await Assert.ThrowsAsync<PostgresException>(() => fx.SuperExecAsync("""
            INSERT INTO app.signature (org_id, id, work_order_id, subject_type, subject_id, signer_user_id, signer_name,
                signer_role, meaning_id, meaning_label, level, auth_method, device_class, occurred_at, record_hash,
                created_by, updated_by)
            VALUES (@o, uuidv7(), uuidv7(), 'work_order_step', uuidv7(), @u, 'QA Probe', 'completer', uuidv7(),
                'Completed', 'part11', 'device_pin_offline', 'personal', now(), sha256('qa-probe'::bytea), @u, @u)
            """, ("o", x.Org), ("u", x.O.Org.AdminId)));
        Assert.Equal("23514", ex.SqlState); // check_violation: part11 never signs with the offline device method
    }
}
