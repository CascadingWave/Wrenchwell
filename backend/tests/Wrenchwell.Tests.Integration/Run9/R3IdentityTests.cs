using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3, PEN-23 identity attestation and security contact (AC1 to AC6) and AM-05 password aging default-on-with-pack (AC1, AC2, AC4; AC3
/// is the structural doc scan in Run9RoundR3Tests), red first. Routes: R3Sig Q8. "Priya" is administrator A, the "other administrator" is B.
/// AM-05 (D39, K524): aging is active whenever tenant_configuration.password_aging_days is set, pack on or off; switching on a pack whose
/// content declares identity.password_aging_default_days sets it once when NULL (audited identity.passwordpolicy.defaulted, same transaction).
/// The default rides the separate fixture pack test_pack_aging (R3Sig Q1). Not tested: AM-05-AC1's SSO user (no SSO session is driven; the
/// aging check runs on the password path only, pre-existing).
/// </summary>
public sealed class R3IdentityTests(TestDatabase fx)
{
    private static string AttPath(Guid user) => $"{R3Sig.V1}/users/{user}/identity-attestations";

    private static Task<HttpResponseMessage> AttestAsync(ApiClient c, Guid user, string method = "other", string verifiedOn = "2027-01-15", string? note = "Photo ID checked at the gate (QA)") =>
        R9Calc.OpPostAsync(c, AttPath(user), new { methodCode = method, verifiedOn, note });

    private Task<long> AttRowsAsync(Guid org, Guid user) => fx.CountAsync(org, "SELECT count(*) FROM app.user_identity_attestation WHERE user_id = @u", ("u", user));

    // ============================================================================ PEN-23

    [Fact] // PEN-23-AC1: Priya records method "other" verified on 2027-01-15 for Eli: the row has verified_by Priya and the date, Eli's attestation list shows it, identity.attestation.recorded written
    public async Task PEN23_AC1_GivenAdministrator_WhenRecordingAttestation_ThenRowListedAndAudited()
    {
        var x = await OrgAsync(fx, "p23-ac1");
        Now = Day16(8);
        var eli = await SignerAsync(fx, x, "Eli");
        var att = R9Calc.Id(await R9Calc.OkAsync(await AttestAsync(x.AdminA, eli.Id), "attest Eli"));
        Assert.Equal($"{x.AdminAId}|2027-01-15|other", (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT verified_by_user_id::text, verified_on::text, method_code FROM app.user_identity_attestation WHERE id = @i", ("i", att)))).Single());
        var listed = (await R9Calc.ListAsync(x.AdminA, AttPath(eli.Id))).Single(r => R9Calc.G(r, "id") == att);
        Assert.Equal("2027-01-15", R9Calc.S(listed, "verifiedOn"));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, AttRecorded, att));
    }

    [Fact] // PEN-23-AC1 / RS audit: with identity.attestation.recorded refused the attestation is not stored (same transaction); control: then stored
    public async Task PEN23_AC1_GivenForcedAuditFailure_WhenRecording_ThenNoRow()
    {
        var x = await OrgAsync(fx, "p23-ac1f");
        Now = Day16(8);
        var eli = await SignerAsync(fx, x, "Eli");
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, AttRecorded, () => AttestAsync(x.AdminA, eli.Id));
        Assert.False(res.IsSuccessStatusCode, $"attestation with the audit refused must fail: {(int)res.StatusCode}");
        Assert.Equal(0L, await AttRowsAsync(x.Org, eli.Id));
        await R9Calc.OkAsync(await AttestAsync(x.AdminA, eli.Id), "control");
    }

    [Fact] // PEN-23-AC2: Sam without an attestation signs a slot requiring one: 403 signature_identity_unverified with the entry's text, nothing stored, refused audit; after B attests Sam the signing succeeds; after a revocation a new record is blocked again
    public async Task PEN23_AC2_GivenSlotRequiringAttestation_WhenUnverifiedThenVerifiedThenRevoked_ThenRefusedSignedRefused()
    {
        var x = await OrgAsync(fx, "p23-ac2");
        Now = Day16(8);
        var sam = await SignerAsync(fx, x, "Sam");
        var r1 = await RecordAsync(sam.Client, x, Attested, "AT-1", new() { ["root_cause"] = "bearing wear" });
        Now = Day16(9, 30);
        await R9Calc.RefusedAsync(await SignAsync(fx, sam, r1, 1), 403, IdentityUnverified, "Identity verification is required before you can sign this.", "unverified signer");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, r1));
        Assert.Contains(IdentityUnverified, await AuditTextAboutAsync(fx, x.Org, Refused, r1), StringComparison.Ordinal);

        var att = R9Calc.Id(await R9Calc.OkAsync(await AttestAsync(x.AdminB, sam.Id), "B attests Sam"));
        Now = Day16(9, 40);
        await SignOkAsync(fx, sam, r1, 1, what: "after the attestation");

        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{AttPath(sam.Id)}/{att}/revoke", new { reason = "Photo ID found expired (QA)" }), "revoke");
        var r2 = await RecordAsync(sam.Client, x, Attested, "AT-2", new() { ["root_cause"] = "seal" });
        await R9Calc.RefusedAsync(await SignAsync(fx, sam, r2, 1), 403, IdentityUnverified, null, "revoked attestation blocks again");
    }

    [Fact] // PEN-23-AC2 control: the work-order path and a slot without the requirement never ask for an attestation (Sam signs slot 1 of a slotted record)
    public async Task PEN23_AC2_Control_GivenSlotWithoutRequirement_WhenUnverifiedSigns_ThenSigned()
    {
        var x = await OrgAsync(fx, "p23-ac2c");
        Now = Day16(8);
        var sam = await SignerAsync(fx, x, "Sam");
        var rec = await SlottedAsync(sam.Client, x);
        await SignOkAsync(fx, sam, rec, 1);
    }

    [Fact] // PEN-23-AC3: Priya attests herself (422 attestation_verifier_must_differ) and sends an unknown method (422 attestation_method_unknown); nothing stored
    public async Task PEN23_AC3_GivenSelfOrUnknownMethod_WhenRecording_Then422AndNothingStored()
    {
        var x = await OrgAsync(fx, "p23-ac3");
        Now = Day16(8);
        var eli = await SignerAsync(fx, x, "Eli");
        await R9Calc.RefusedAsync(await AttestAsync(x.AdminA, x.AdminAId), 422, VerifierMustDiffer, null, "self attestation");
        await R9Calc.RefusedAsync(await AttestAsync(x.AdminA, eli.Id, method: "no_such_method"), 422, MethodUnknown, null, "unknown method");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.user_identity_attestation"));
    }

    [Fact] // PEN-23-AC4: with the role "Security Contact" (holder Tara) named in settings: a lockout of Sam sends account_locked to Tara and to the administrators; signature failures send signature.failures to Tara too; three work_orders.sign denials within 15 minutes send ONE security.unauthorized_use to Tara (a fourth sends none)
    public async Task PEN23_AC4_GivenSecurityContactRole_WhenLockoutFailuresAndDenials_ThenContactAlertedOncePerWindow()
    {
        var x = await OrgAsync(fx, "p23-ac4");
        Now = Day16(8);
        var contactRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Security Contact", "users.view");
        var tara = await fx.CreateUserWithRoleAsync(x.Org, "Tara Voss", $"tara.{Hex(8)}@{x.O.Org.Code}.test", contactRole);
        await R9Calc.OkAsync(await x.AdminA.PutAsync(SecurityContact, new { roleId = contactRole }), "name the security contact role");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, ContactChanged));

        var sam = await SignerAsync(fx, x, "Sam");
        var rec = await SlottedAsync(sam.Client, x);
        // repeated signature failures (wrong password) reach the notice count of the rule data: the attempts are 40 s apart, past the
        // throttle wait (30 s after the newest failure once 3 fall in the 10-minute window), so each attempt is a counted failure (6 >= 5)
        for (var i = 0; i < 6; i++)
        {
            Now = Now.AddSeconds(40);
            await PostSigAsync(sam.Client, rec, SigBody(1, await VersionAsync(sam.Client, rec), "wrong-" + i, null));
        }

        Assert.True(await NoticesAsync(fx, x.Org, "signature.failures", tara) >= 1, "the security contact receives signature.failures");
        Assert.True(await NoticesAsync(fx, x.Org, "signature.failures", x.AdminAId) >= 1, "administrators still receive signature.failures");

        // three denials of work_orders.sign within 15 minutes (Sam holds pack_records verbs only)
        Now = Day16(10);
        for (var i = 0; i < 4; i++)
        {
            Now = Now.AddMinutes(2);
            var denied = await R9Calc.OpPostAsync(sam.Client, "/api/v1/signatures", new { subjectType = "work_order_step", subjectId = Guid.CreateVersion7(), meaning = "Completed" });
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        Assert.Equal(1L, await NoticesAsync(fx, x.Org, "security.unauthorized_use", tara));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, UnauthorizedUse));

        // lockout: account_locked to Tara and to the administrators
        var anon = new ApiClient(Host(fx));
        for (var i = 0; i < 12; i++)
        {
            var res = await anon.PostAsync("/api/v1/auth/sign-in", new { organization = x.O.Org.Code, email = sam.Email, password = "wrong-password-" + i });
            if ((int)res.StatusCode == 423) break;
        }

        Assert.Equal(1L, await NoticesAsync(fx, x.Org, "account_locked", tara));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, "account_locked", x.AdminAId));
    }

    [Fact] // PEN-23-AC4 control: with no role named, only administrators receive account_locked (the Security Contact holder gets none)
    public async Task PEN23_AC4_Control_GivenNoContactRole_WhenLockout_ThenOnlyAdministrators()
    {
        var x = await OrgAsync(fx, "p23-ac4c");
        Now = Day16(8);
        var contactRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Security Contact", "users.view");
        var tara = await fx.CreateUserWithRoleAsync(x.Org, "Tara Voss", $"tara.{Hex(8)}@{x.O.Org.Code}.test", contactRole);
        var sam = await SignerAsync(fx, x, "Sam");
        var anon = new ApiClient(Host(fx));
        for (var i = 0; i < 12; i++)
        {
            if ((int)(await anon.PostAsync("/api/v1/auth/sign-in", new { organization = x.O.Org.Code, email = sam.Email, password = "wrong-password-" + i })).StatusCode == 423) break;
        }

        Assert.Equal(1L, await NoticesAsync(fx, x.Org, "account_locked", x.AdminAId));
        Assert.Equal(0L, await NoticesAsync(fx, x.Org, "account_locked", tara));
    }

    [Fact] // PEN-23-AC5: an administrator of B lists A's user's attestations (404), sets A's role id as B's security contact (404); B sees no A row; NC: A's administrator sees them
    public async Task PEN23_AC5_GivenOtherOrganization_WhenReadingOrSettingContact_Then404()
    {
        var a = await OrgAsync(fx, "p23-ac5a");
        Now = Day16(8);
        var eli = await SignerAsync(fx, a, "Eli");
        var att = R9Calc.Id(await R9Calc.OkAsync(await AttestAsync(a.AdminA, eli.Id), "attest"));
        var aRole = await CustodyQa.CustomRoleAsync(a.AdminA, "Security Contact", "users.view");
        await R9Calc.OkAsync(await a.AdminA.PutAsync(SecurityContact, new { roleId = aRole }), "A names its role");

        var b = await OrgAsync(fx, "p23-ac5b");
        Assert.Equal(HttpStatusCode.NotFound, (await b.AdminA.GetAsync(AttPath(eli.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R9Calc.OpPostAsync(b.AdminA, $"{AttPath(eli.Id)}/{att}/revoke", new { reason = "stranger" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.AdminA.PutAsync(SecurityContact, new { roleId = aRole })).StatusCode);
        var bContact = await R9Calc.OkAsync(await b.AdminA.GetAsync(SecurityContact), "B's contact");
        Assert.NotEqual(aRole.ToString(), R9Calc.S(bContact, "roleId"));
        Assert.Contains(await R9Calc.ListAsync(a.AdminA, AttPath(eli.Id)), r => R9Calc.G(r, "id") == att); // NC1
        Assert.Equal(aRole.ToString(), R9Calc.S(await R9Calc.OkAsync(await a.AdminA.GetAsync(SecurityContact), "A's contact"), "roleId"));
    }

    [Fact] // PEN-23-AC6: an owner-context UPDATE of method_code is refused WW001; a revoke sets the write-once columns and writes identity.attestation.revoked; a second revoke is 409
    public async Task PEN23_AC6_GivenAttestation_WhenOwnerUpdatesThenRevokedTwice_ThenWW001RevokedThen409()
    {
        var x = await OrgAsync(fx, "p23-ac6");
        Now = Day16(8);
        var eli = await SignerAsync(fx, x, "Eli");
        var att = R9Calc.Id(await R9Calc.OkAsync(await AttestAsync(x.AdminA, eli.Id), "attest"));
        // the probe runs as ww_app in the organization's context inside a transaction (rolled back): ww_app holds UPDATE (the revoke path)
        // and the policy admits the row, so the WW001 freeze trigger is what refuses (the owner role sees no row under FORCE RLS)
        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, "UPDATE app.user_identity_attestation SET method_code = 'in_person_photo_id' WHERE id = @i", ("i", att)));
        Assert.True(ex?.SqlState == "WW001", $"attestation rows are frozen: {ex?.SqlState} {ex?.MessageText}");

        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{AttPath(eli.Id)}/{att}/revoke", new { reason = "Identity document withdrawn (QA)" }), "revoke");
        Assert.Equal("true|Identity document withdrawn (QA)", (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT (revoked_at IS NOT NULL AND revoked_by IS NOT NULL)::text, revoked_reason FROM app.user_identity_attestation WHERE id = @i", ("i", att)))).Single());
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, AttRevoked, att));
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(x.AdminA, $"{AttPath(eli.Id)}/{att}/revoke", new { reason = "again" }), 409, null, null, "second revoke");
    }

    // ============================================================================ AM-05

    private const string AgingManifest = """
        { "pack_code": "test_pack_aging", "version": "1", "effective_from": "2027-01-04", "citation": "Test source (QA aging fixture)",
          "identity": { "password_aging_default_days": 90 } }
        """;

    private Task<int?> AgingAsync(Guid org) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<int?>(c, "SELECT password_aging_days FROM app.tenant_configuration"));

    [Fact] // AM-05-AC1: the Regulated records pack off, password_aging_days 90 set by an administrator, Eli's password 107 days old: sign-in answers password_expired and security.password_expired is audited (before AM-05 the setting was ignored)
    public async Task AM05_AC1_GivenPackOffAndAgingSet_WhenAgedPasswordSignsIn_ThenPasswordExpired()
    {
        var x = await OrgAsync(fx, "am05-ac1", packOn: false);
        Now = Day16(7, 45);
        var email = $"eli.{Hex(8)}@{x.O.Org.Code}.test";
        var eli = await fx.CreateUserAsync(x.Org, "Eli Marsh", email, BaselineRoles.Technician, [x.South]);
        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, "UPDATE app.tenant_configuration SET password_aging_days = 90, row_version = row_version + 1"), commit: true);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.credential SET password_set_at = @t WHERE user_id = @u", ("t", Now.AddDays(-107)), ("u", eli));
        var res = await new ApiClient(Host(fx)).PostAsync("/api/v1/auth/sign-in", new { organization = x.O.Org.Code, email, password = fx.Password });
        Assert.Equal("password_expired", (string?)(await ApiClient.JsonAsync(res))["status"]);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, "security.password_expired", eli));
    }

    [Fact] // AM-05-AC2: aging NULL; switching on a pack whose content gives 90 days sets 90 once (identity.passwordpolicy.defaulted); an administrator's 120 is kept and switching the pack off leaves 120; an organization that never switches it on stays NULL
    public async Task AM05_AC2_GivenNullAging_WhenPackOnThenAdminSetsThenPackOff_ThenDefaultOnceAndAdminValueKept()
    {
        Assert.True(await ExtraPackAsync(fx, "test_pack_aging", AgingManifest), "the aging fixture pack registers");
        var x = await OrgAsync(fx, "am05-ac2", packOn: false);
        var never = await OrgAsync(fx, "am05-ac2n", packOn: false);
        Now = Day16(8);
        Assert.Null(await AgingAsync(x.Org));
        await R9Calc.OkAsync(await SwitchPackAsync(x.AdminA, "test_pack_aging", "on"), "switch on");
        Assert.Equal(90, await AgingAsync(x.Org));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, AgingDefaulted));

        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, "UPDATE app.tenant_configuration SET password_aging_days = 120, row_version = row_version + 1"), commit: true);
        Now = Day16(9);
        await R9Calc.OkAsync(await SwitchPackAsync(x.AdminA, "test_pack_aging", "off"), "switch off");
        Assert.Equal(120, await AgingAsync(x.Org));
        Now = Day16(10);
        await R9Calc.OkAsync(await SwitchPackAsync(x.AdminA, "test_pack_aging", "on"), "switch on again");
        Assert.Equal(120, await AgingAsync(x.Org));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, AgingDefaulted));
        Assert.Null(await AgingAsync(never.Org));
    }

    [Fact] // AM-05-AC4: B (aging NULL) with a 200-day-old password is not forced; A's switch-on default is not visible to B; with the defaulted audit refused the switch-on leaves A's value NULL (same transaction)
    public async Task AM05_AC4_GivenTwoOrganizations_WhenADefaults_ThenBUntouchedAndAuditSameTransaction()
    {
        Assert.True(await ExtraPackAsync(fx, "test_pack_aging", AgingManifest), "the aging fixture pack registers");
        var a = await OrgAsync(fx, "am05-ac4a", packOn: false);
        var b = await OrgAsync(fx, "am05-ac4b", packOn: false);
        Now = Day16(8);
        var res = await R9Calc.WithAuditRefusedAsync(fx, a.Org, AgingDefaulted, () => SwitchPackAsync(a.AdminA, "test_pack_aging", "on"));
        Assert.False(res.IsSuccessStatusCode, $"switch-on with the defaulted audit refused must fail: {(int)res.StatusCode}");
        Assert.Null(await AgingAsync(a.Org));
        Now = Day16(8, 30);
        await R9Calc.OkAsync(await SwitchPackAsync(a.AdminA, "test_pack_aging", "on"), "control: switch on");
        Assert.Equal(90, await AgingAsync(a.Org));
        Assert.Null(await AgingAsync(b.Org));

        var email = $"old.{Hex(8)}@{b.O.Org.Code}.test";
        var user = await fx.CreateUserAsync(b.Org, "Olive Old", email, BaselineRoles.Technician, [b.South]);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.credential SET password_set_at = @t WHERE user_id = @u", ("t", Now.AddDays(-200)), ("u", user));
        var signIn = await new ApiClient(Host(fx)).PostAsync("/api/v1/auth/sign-in", new { organization = b.O.Org.Code, email, password = fx.Password });
        Assert.NotEqual("password_expired", (string?)(await ApiClient.JsonAsync(signIn))["status"]);
    }
}
