using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data.Setup;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 round R3 QA helpers (signatures, identity, sign-off: PEN-19 to PEN-28, AM-05, AM-13, AM-22), written red first. Routes are JSON over
/// HTTP, new tables SQL text, new services and jobs found by name (the project compiles before the round exists). Synthetic data only. The
/// rulings of dev_status (K519 to K526) and the addendum D33 to D36 govern the R3 spec where they differ (SAF-R9-27). Reuses R9Clk (ONE mutable
/// clock, sessions kept to 2099), R9Calc (bodies, refusal matching, forced audit failure) and R2Pack (the test_pack fixture seam P1, extended
/// additively by P6). QA seams assumed (each lives here once; the Developer honours them or raises them at Gate 4):
/// Q1. Fixture (D1, D30): the R3 content rides the ONE test_pack manifest (R2Pack.Manifest P6): record types test_pack_slotted_action (slots 1
///     Author/authored, 2 Reviewer/reviewed, 3 Approver/approved; field root_cause), test_pack_attested_action (slot 1 requires an identity
///     attestation), test_pack_extension_request (slot 2 Company official, sign_only_max_days 7), test_pack_periodic_inspection (exclusion
///     sets, procedure_ref_field procedure_ref, override on slot 4 only), test_pack_safety_meeting (slot 1 group, slot 2 single), test_pack_toolbox_talk
///     (group, min_signers 2), test_pack_vehicle_hold (statuses held, released, closed; field template); meanings reviewed, responsible,
///     authored; identity method in_person_photo_id; certification type repair_certification "Repair certification"; three status clearance
///     rules on vehicle_hold released (generic no override; template yard_move with override; template road without). Switch-on materializes
///     slot rules (app.signature_slot_rule), meanings and methods (config list values), certification types (config list "Certification type")
///     and clearance rules (app.status_clearance_rule) as tenant rows. A content whose slot rules are invalid is refused (registration throws
///     or the switch-on answers 422 slot_rule_invalid) and stores no slot rule. AM-05's default period rides a SEPARATE fixture pack
///     test_pack_aging (key identity.password_aging_default_days 90): in the shared manifest it would age every R2/R3 fixture password on the
///     2027 clock.
/// Q2. Signing route (K525: area pack_records; R2 prefix /pack-records): POST /pack-records/{id}/signatures {slotNo, recordVersion, meaning?,
///     password, secondFactorCode (also credential, secondFactor), capturedOffline?, clientTime?, deviceId?, overrideReason?} with
///     X-Client-Operation-Id; answers 200/201 the signature {id, slotNo, signerUserId, signerName, meaning, meaningLabel, signedAt, clientTime,
///     capturedOffline, recordVersion, hashAlg, level, authMethod, sessionId, overrideReason}. recordVersion = the record view's recordVersion
///     (stale: 409 record_version_changed). Reads: GET /pack-records/{id}/signatures, /signature-slots {slotNo, label, meaning, state open|blocked|
///     signed|complete, reason}, /signatures/pending {slotNo, userId, name, state signed|pending, signedAt}; POST /pack-records/{id}/slot-assignments
///     {slotNo, userId}, POST .../slot-assignments/{aid}/withdraw {reason}. The R2 route POST /pack-records/{id}/sign stays for slot-less types.
/// Q3. A missing factor is code signature_factor_required (403 or 422; the R2 route's signature_credentials_required is also accepted on the
///     record path). Other codes and texts are the entries' (spec 5). K522: an SSO-only signer (no credential row) at Part 11 is refused with the
///     named code signature_sso_password_unavailable (QA name; any 4xx with that code), never signature_credential_invalid.
/// Q4. Verify (K521, D38 audit.view): POST /signatures/{id}/verify and /record-signatures/{id}/verify answer {result, hash, hashAlg,
///     recordVersion}; results verified | changed_after_signing | stored_content_altered | superseded_stored_only | content_not_stored (a
///     signature without stored content, never "verified"). GET .../as-signed answers {signedContent (object or null), recordVersion, hashAlg,
///     notice}; legacy notice "As-signed content not stored (signed before Run 9)."
/// Q5. Step-up settings (K523): GET|POST /signing/step-up-settings {recordTypeCode, recordTypeId, stepUpMode, effectiveFrom, reason}; POST
///     .../{id}/approve; POST .../{id}/withdraw {reason}; area pack_records (administer). GET /signature-policy?recordId= gains stepUpMode,
///     firstInSession, componentsRequired.
/// Q6. Sign-only accounts (K526: table app.external_account, kind sign_only): POST /sign-only-accounts {name, email, recordTypeCode, slotNo,
///     expiresAt} answers 201 {id, userId, acceptPath, status, expiresAt}; the person accepts the invitation (POST /auth/invitations/accept) and
///     enrols an authenticator at the first sign-in. POST .../{id}/extend {expiresAt, reason}, .../{id}/deactivate {reason}. The Worker job is
///     ExternalAccountExpiryJobs (or SignOnlyExpiryJobs) with the R9Clk job shape.
/// Q7. Certifications: POST /certifications {certificationTypeCode, outcome, subjectType, subjectId, reason, supersedesId, password,
///     secondFactorCode} answers 201 {id, signature{...}}; GET /certifications, /certifications/{id}, /certifications/for-subject?subjectType=
///     &amp;subjectId=; GET /status-clearance-rules. A pack record status change carries clearanceOverrideReason; the clearance looks at the
///     effective certification of the record's asset (or the record itself). The clearance template is the record's field "template".
/// Q8. Identity: POST|GET /users/{id}/identity-attestations {methodCode, verifiedOn, note}; POST .../{attId}/revoke {reason};
///     GET|PUT /settings/security-contact {roleId}. Procedure authorizations: POST /procedure-authorizations {procedureRef, userId, basis,
///     effectiveFrom}; POST .../{id}/end {effectiveTo}; GET ?procedureRef=.
/// Q9. Services driven directly (D9): RecordSignatureService.SignAsync(Guid recordId, request, CancellationToken) and
///     CertificationService.CreateAsync(request, CancellationToken); the request is built from camelCase JSON into the method's parameter type.
/// Q10. Dates: the entries' 2026-11-16 scenarios run on 2027-01-18 (a Monday after the 2027-01-04 switch-on); Chicago is UTC-6 in January.
/// </summary>
public static class R3Sig
{
    public const string V1 = "/api/v1";
    public const string PackRecords = R2Pack.PackRecords;
    public const string SlotRules = V1 + "/signing/slot-rules";
    public const string StepUp = V1 + "/signing/step-up-settings";
    public const string Policy = V1 + "/signature-policy";
    public const string SignOnly = V1 + "/sign-only-accounts";
    public const string Certs = V1 + "/certifications";
    public const string ClearanceRules = V1 + "/status-clearance-rules";
    public const string ProcAuth = V1 + "/procedure-authorizations";
    public const string SecurityContact = V1 + "/settings/security-contact";
    public const string Problem404 = R2Pack.Problem404;

    public const string Slotted = "test_pack_slotted_action";
    public const string Attested = "test_pack_attested_action";
    public const string Extension = "test_pack_extension_request";
    public const string Periodic = "test_pack_periodic_inspection";
    public const string Meeting = "test_pack_safety_meeting";
    public const string Toolbox = "test_pack_toolbox_talk";
    public const string Hold = "test_pack_vehicle_hold";
    public const string RepairCert = "repair_certification";
    public const string RepairCertLabel = "Repair certification";

    // spec 7: the 29 R3 events (three segments)
    public const string Signed = "records.signature.signed";
    public const string AttemptFailed = "records.signature.attempt_failed";
    public const string Refused = "records.signature.refused";
    public const string RecVerified = "records.signature.verified";
    public const string WoVerified = "workorders.signature.verified";
    public const string WoRefused = "workorders.signature.refused";
    public const string SodOverridden = "records.separation.overridden";
    public const string SlotRuleRegistered = "records.slotrule.registered";
    public const string Assigned = "records.slotassignment.assigned";
    public const string Withdrawn = "records.slotassignment.withdrawn";
    public const string SlotCompleted = "records.slot.completed";
    public const string StepUpDrafted = "records.stepupsetting.drafted";
    public const string StepUpApproved = "records.stepupsetting.approved";
    public const string StepUpWithdrawn = "records.stepupsetting.withdrawn";
    public const string ProcRecorded = "records.procedureauthorization.recorded";
    public const string ProcEnded = "records.procedureauthorization.ended";
    public const string AttRecorded = "identity.attestation.recorded";
    public const string AttRevoked = "identity.attestation.revoked";
    public const string SoCreated = "identity.signonlyaccount.created";
    public const string SoExtended = "identity.signonlyaccount.extended";
    public const string SoExpired = "identity.signonlyaccount.expired";
    public const string SoDeactivated = "identity.signonlyaccount.deactivated";
    public const string ContactChanged = "identity.securitycontact.changed";
    public const string UnauthorizedUse = "security.alert.unauthorized_use";
    public const string CertRecorded = "records.certification.recorded";
    public const string ClearanceRuleRegistered = "records.clearancerule.registered";
    public const string ClearanceRefused = "records.clearance.refused";
    public const string ClearanceOverridden = "records.clearance.overridden";
    public const string AgingDefaulted = "identity.passwordpolicy.defaulted";
    public const string WoSigned = "workorders.signature.signed";

    // spec 5 codes (new) and reused codes
    public const string OutOfOrder = "signature_slot_out_of_order";
    public const string MeaningNotAllowed = "signature_meaning_not_allowed";
    public const string SoD = "signature_separation_of_duties";
    public const string OverrideNotAllowed = "signature_override_not_allowed";
    public const string OverrideReasonRequired = "signature_override_reason_required";
    public const string IdentityUnverified = "signature_identity_unverified";
    public const string AccountExpired = "signature_account_expired";
    public const string FirstOnline = "signature_first_online_required";
    public const string OfflineShared = "signature_offline_shared_device";
    public const string VersionChanged = "record_version_changed";
    public const string SlotRuleInvalid = "slot_rule_invalid";
    public const string ClearanceRequired = "status_clearance_required";
    public const string ClearanceOverrideNotAllowed = "status_clearance_override_not_allowed";
    public const string ModeNotSupported = "step_up_mode_not_supported";
    public const string SoExpiryTooLong = "sign_only_expiry_too_long";
    public const string SoExpiredCode = "sign_only_expired";
    public const string VerifierMustDiffer = "attestation_verifier_must_differ";
    public const string MethodUnknown = "attestation_method_unknown";
    public const string HumanOnly = "signature_human_only";
    public const string NotExpected = "signature_not_expected";
    public const string AlreadySigned = "signature_already_signed";
    public const string FactorRequired = "signature_factor_required";
    public const string SsoPasswordUnavailable = "signature_sso_password_unavailable";

    public const string Slot1First = "Slot 1 (Author, authored) must be signed first.";
    public const string LegacyNotice = "As-signed content not stored (signed before Run 9)";

    // ------------------------------------------------------------------------------------------- time (Q10)

    /// <summary>A Chicago winter wall-clock instant (UTC-6) of January 2027.</summary>
    public static DateTimeOffset Local(int day, int hour, int minute = 0, int month = 1) => new DateTimeOffset(2027, month, day, hour, minute, 0, TimeSpan.FromHours(-6)).ToUniversalTime();

    /// <summary>"2026-11-16" of the entries.</summary>
    public static DateTimeOffset Day16(int hour, int minute = 0) => Local(18, hour, minute);

    // ------------------------------------------------------------------------------------------- organizations and people

    public static Task<R9Calc.Ctx> OrgAsync(TestDatabase fx, string key, bool packOn = true) => R2Pack.OrgAsync(fx, "r3-" + key, packOn);

    private static readonly Dictionary<string, Guid> Roles = [];
    private static readonly SemaphoreSlim RoleGate = new(1, 1);

    /// <summary>One custom role per organization and verb set (pack_records verbs, K525), reused (a role name is unique per organization).</summary>
    public static async Task<Guid> RoleAsync(R9Calc.Ctx x, params string[] verbs)
    {
        var perms = (verbs.Length == 0 ? ["view", "create", "edit", "sign"] : verbs).Select(v => v.Contains('.') ? v : "pack_records." + v).Order(StringComparer.Ordinal).ToArray();
        var key = x.Org + ":" + string.Join(",", perms);
        await RoleGate.WaitAsync();
        try
        {
            if (Roles.TryGetValue(key, out var id)) return id;
            id = await CustodyQa.CustomRoleAsync(x.AdminA, "R3 signer " + Hex(6), perms);
            Roles[key] = id;
            return id;
        }
        finally
        {
            RoleGate.Release();
        }
    }

    /// <summary>A person holding the pack_records verbs at South (Plant 1 / "Houma Plant"), signed in on the mutable host (personal device).</summary>
    public static async Task<R2Pack.Person> SignerAsync(TestDatabase fx, R9Calc.Ctx x, string who, params string[] verbs) =>
        await R2Pack.PersonAsync(fx, x, await RoleAsync(x, verbs), who, x.South);

    /// <summary>A person whose sign-in declares a shared device (Run 3 D5 body field sharedDevice), signed in on the mutable host.</summary>
    public static async Task<R2Pack.Person> SharedSignerAsync(TestDatabase fx, R9Calc.Ctx x, string who)
    {
        var role = await RoleAsync(x);
        var email = $"{who}.{Hex(8)}@{x.O.Org.Code}.test";
        var name = $"{who} {Hex(4)}";
        var id = await fx.CreateUserWithRoleAsync(x.Org, name, email, role, [x.South]);
        return await EnrolAsync(fx, x, id, email, name, shared: true);
    }

    /// <summary>The first sign-in with enrolment of an existing user (code at <see cref="R9Clk.Now"/>), sessions kept.</summary>
    public static async Task<R2Pack.Person> EnrolAsync(TestDatabase fx, R9Calc.Ctx x, Guid id, string email, string name, bool shared = false, string? password = null)
    {
        var client = new ApiClient(Host(fx));
        object body = shared ? new { organization = x.O.Org.Code, email, password = password ?? fx.Password, sharedDevice = true } : new { organization = x.O.Org.Code, email, password = password ?? fx.Password };
        var res = await client.PostAsync("/api/v1/auth/sign-in", body);
        var json = await ApiClient.JsonAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK && (string?)json["status"] == "mfa_enrolment_required", $"sign-in {email}: {(int)res.StatusCode} {json.ToJsonString()}");
        var ticket = (string)json["ticket"]!;
        var start = await ApiClient.JsonAsync(await client.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var step = Totp.StepAt(Now);
        res = await client.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId = (string)start["enrolmentId"]!, code = Totp.Code(secret, step) });
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"enrol/confirm {email}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        await KeepSessionsAsync(fx, x.Org);
        return new R2Pack.Person(id, email, name, client, secret, step);
    }

    /// <summary>A second sign-in (password then code) of an enrolled person on a NEW client (a new session); sessions kept.</summary>
    public static async Task<ApiClient> SignInAgainAsync(TestDatabase fx, R9Calc.Ctx x, R2Pack.Person p, bool shared = false)
    {
        var c = new ApiClient(Host(fx));
        object body = shared ? new { organization = x.O.Org.Code, email = p.Email, password = fx.Password, sharedDevice = true } : new { organization = x.O.Org.Code, email = p.Email, password = fx.Password };
        var json = await ApiClient.JsonAsync(await c.PostAsync("/api/v1/auth/sign-in", body));
        Assert.True((string?)json["status"] == "mfa_required", "second sign-in asks the code: " + json.ToJsonString());
        var verified = await ApiClient.JsonAsync(await c.PostAsync("/api/v1/auth/mfa/verify", new { ticket = (string)json["ticket"]!, code = CodeOf(p), recoveryCode = (string?)null }));
        Assert.True((string?)verified["status"] == "signed_in", "mfa verify: " + verified.ToJsonString());
        await KeepSessionsAsync(fx, x.Org);
        return c;
    }

    /// <summary>A fresh TOTP of the person; when the current step was used, the clock moves to the next step first (30 s).</summary>
    public static string CodeOf(R2Pack.Person p)
    {
        while (Totp.StepAt(Now) <= p.LastStep) Now = Now.AddSeconds(30);
        return R2Pack.Code(p);
    }

    // ------------------------------------------------------------------------------------------- records and signing (Q2)

    public static async Task<Guid> RecordAsync(ApiClient c, R9Calc.Ctx x, string type, string title, Dictionary<string, object?> fields, Guid? asset = null) =>
        R9Calc.Id(await R2Pack.CreateOkAsync(c, R2Pack.RecordBody(type, x.South, title, fields, asset), $"create {title}"));

    public static Task<Guid> SlottedAsync(ApiClient c, R9Calc.Ctx x, string title = "CA-R3", string rootCause = "worn seal") =>
        RecordAsync(c, x, Slotted, title, new() { ["root_cause"] = rootCause });

    public static async Task<int> VersionAsync(ApiClient c, Guid record) => (int)(await R2Pack.GetAsync(c, record))["recordVersion"]!;

    public enum F
    {
        None,
        Password,
        Code,
        Both,
    }

    public static Dictionary<string, object?> SigBody(int slot, int? version, string? password, string? code, string? meaning = null, bool? offline = null,
        DateTimeOffset? clientTime = null, string? deviceId = null, string? overrideReason = null) => new()
    {
        ["slotNo"] = slot, ["recordVersion"] = version, ["meaning"] = meaning, ["password"] = password, ["secondFactorCode"] = code, ["credential"] = password,
        ["secondFactor"] = code, ["capturedOffline"] = offline, ["clientTime"] = clientTime, ["deviceId"] = deviceId, ["overrideReason"] = overrideReason,
    };

    public static string SignaturesPath(Guid record) => $"{PackRecords}/{record}/signatures";

    public static Task<HttpResponseMessage> PostSigAsync(ApiClient c, Guid record, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, SignaturesPath(record), body, op);

    /// <summary>The person signs <paramref name="slot"/> of <paramref name="record"/> with the factors (the version read first unless given).</summary>
    public static async Task<HttpResponseMessage> SignAsync(TestDatabase fx, R2Pack.Person p, Guid record, int slot, F f = F.Password, int? version = null, string? op = null,
        string? meaning = null, bool? offline = null, DateTimeOffset? clientTime = null, string? deviceId = null, string? overrideReason = null, ApiClient? client = null)
    {
        var c = client ?? p.Client;
        var v = version ?? await VersionOrZeroAsync(c, record);
        var password = f is F.Password or F.Both ? fx.Password : null;
        var code = f is F.Code or F.Both ? CodeOf(p) : null;
        return await PostSigAsync(c, record, SigBody(slot, v, password, code, meaning, offline, clientTime, deviceId, overrideReason), op);
    }

    private static async Task<int> VersionOrZeroAsync(ApiClient c, Guid record)
    {
        var res = await c.GetAsync($"{PackRecords}/{record}");
        if (!res.IsSuccessStatusCode) return 1;
        return (int?)(await ApiClient.JsonAsync(res))["recordVersion"] ?? 1;
    }

    public static async Task<JsonObject> SignOkAsync(TestDatabase fx, R2Pack.Person p, Guid record, int slot, F f = F.Password, string? what = null, ApiClient? client = null) =>
        await R9Calc.OkAsync(await SignAsync(fx, p, record, slot, f, client: client), what ?? $"{p.Name} signs slot {slot}");

    /// <summary>Q3: a missing-factor refusal (signature_factor_required, or the R2 code) with 403 or 422; nothing else.</summary>
    public static async Task<string> FactorRefusedAsync(HttpResponseMessage res, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is 403 or 422, $"{what}: expected 403/422, got {(int)res.StatusCode}: {body}");
        Assert.True(body.Contains(FactorRequired, StringComparison.Ordinal) || body.Contains("signature_credentials_required", StringComparison.Ordinal), $"{what}: a missing-factor code: {body}");
        return body;
    }

    /// <summary>The record_signature rows of a pack record as "slot|signer|record_version|hash_alg|auth_method|session_id".</summary>
    public static Task<List<string>> SigRowsAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(slot_no::text, ''), signer_user_id::text, record_version::text, hash_alg, auth_method, coalesce(session_id::text, '')
            FROM app.record_signature WHERE pack_record_id = @r ORDER BY slot_no, signed_at
            """, ("r", record)));

    public static Task<long> SigCountAsync(TestDatabase fx, Guid org, Guid record, int? slot = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r AND (@s::int IS NULL OR slot_no = @s::int)", ("r", record), ("s", slot));

    public static Task<Guid> SigIdAsync(TestDatabase fx, Guid org, Guid record, int slot) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.record_signature WHERE pack_record_id = @r AND slot_no = @s ORDER BY signed_at LIMIT 1", ("r", record), ("s", slot)));

    /// <summary>Audit rows of <paramref name="action"/> about the record or one of its signatures (entity_id), or naming the record in new_value.</summary>
    public static Task<long> AuditAboutAsync(TestDatabase fx, Guid org, string action, Guid record) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a
            AND (entity_id = @r OR entity_id IN (SELECT id FROM app.record_signature WHERE pack_record_id = @r) OR new_value::text LIKE '%' || @t || '%')
            """, ("a", action), ("r", record), ("t", record.ToString()));

    public static Task<string> AuditTextAboutAsync(TestDatabase fx, Guid org, string action, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | ' ORDER BY seq), '') FROM audit.audit_event WHERE action = @a
            AND (entity_id = @r OR entity_id IN (SELECT id FROM app.record_signature WHERE pack_record_id = @r) OR new_value::text LIKE '%' || @t || '%')
            """, ("a", action), ("r", record), ("t", record.ToString())));

    // ------------------------------------------------------------------------------------------- slot assignments (PEN-25, PEN-27)

    public static async Task<Guid> AssignAsync(ApiClient c, Guid record, int slot, Guid user) =>
        R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(c, $"{PackRecords}/{record}/slot-assignments", new { slotNo = slot, userId = user }), $"assign slot {slot}"));

    public static Task<HttpResponseMessage> WithdrawAsync(ApiClient c, Guid record, Guid assignment, string? reason = "Left the site before the meeting (QA)") =>
        R9Calc.OpPostAsync(c, $"{PackRecords}/{record}/slot-assignments/{assignment}/withdraw", new { reason });

    public static Task<JsonObject[]> PendingAsync(ApiClient c, Guid record) => R9Calc.ListAsync(c, $"{PackRecords}/{record}/signatures/pending");

    public static Task<JsonObject[]> SlotsAsync(ApiClient c, Guid record) => R9Calc.ListAsync(c, $"{PackRecords}/{record}/signature-slots");

    // ------------------------------------------------------------------------------------------- levels and step-up (PEN-14, PEN-21)

    /// <summary>Part 11 for <paramref name="type"/> from the site date of <see cref="R9Clk.Now"/> (a raise, in force at once, R2 L1).</summary>
    public static async Task Part11Async(R9Calc.Ctx x, string type)
    {
        var day = Day(SiteDateMath.ToSiteLocalDate(Now, Chicago));
        await R9Calc.OkAsync(await R2Pack.SaveLevelAsync(x.AdminA, type, "part11", day), $"{type} part11 from {day}");
    }

    public static Task<HttpResponseMessage> DraftStepUpAsync(ApiClient c, string typeCode, Guid? typeId, string mode, string effectiveFrom, string? reason = "Audit agreed the session rule for this record type (QA)") =>
        R9Calc.OpPostAsync(c, StepUp, new { recordTypeCode = typeCode, recordTypeId = typeId, stepUpMode = mode, effectiveFrom, reason });

    public static Task<HttpResponseMessage> ApproveStepUpAsync(ApiClient c, Guid id) => R9Calc.OpPostAsync(c, $"{StepUp}/{id}/approve", new { });

    /// <summary>A session_relaxed setting for the type drafted by A and approved by B, effective <paramref name="from"/>.</summary>
    public static async Task<Guid> RelaxedAsync(TestDatabase fx, R9Calc.Ctx x, string type, string from)
    {
        // Run 15 R2 (disclosed amendment, F1635/PD1): drafting a step-up setting needs regulated_records on for the organization (409
        // pack_not_active otherwise), so the helper switches it on first (confirming the notice) when it is not on yet
        // Run 15 R2 (disclosed amendment, F1639/PD13): and, when it switches the pack on, attests the organization's pack_records.sign holders
        await RrOnAttestedAsync(fx, x);
        var id = R9Calc.Id(await R9Calc.OkAsync(await DraftStepUpAsync(x.AdminA, type, await fx.RecordTypeIdAsync(x.Org, type), "session_relaxed", from), "draft relaxed"));
        await R9Calc.OkAsync(await ApproveStepUpAsync(x.AdminB, id), "B approves relaxed");
        return id;
    }

    /// <summary>
    /// Run 15 R2 (disclosed amendment, F1635/F1639; PD1, PD13): regulated_records on for the organization (notice confirmed) when it is not on yet,
    /// and then the organization's current pack_records.sign holders attested (with the pack on, a Part 11 signer without an attestation is refused
    /// signature_identity_unverified); nothing when the pack was already on. True when this call switched it on.
    /// </summary>
    public static async Task<bool> RrOnAttestedAsync(TestDatabase fx, R9Calc.Ctx x)
    {
        if (await fx.CountAsync(x.Org, """
                SELECT count(*) FROM app.pack_switch s JOIN platform.pack p ON p.id = s.pack_id
                WHERE p.code = 'regulated_records' AND s.state = 'on' AND s.effective_to IS NULL AND s.site_id IS NULL
                """) > 0)
            return false;
        await Wrenchwell.Tests.Integration.Run15.R15.RrOnAsync(fx, x);
        await AttestSignersAsync(fx, x);
        return true;
    }

    /// <summary>
    /// Run 15 R2 (disclosed amendment, F1639; PD13): an identity attestation (harness row, ww_app in the organization) for every active holder of
    /// pack_records.sign without an unrevoked one; verified by administrator A (another person of the organization for A itself: the row is never
    /// self-made). Call it again after a signer is created later.
    /// </summary>
    public static Task<int> AttestSignersAsync(TestDatabase fx, R9Calc.Ctx x) =>
        fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, """
            INSERT INTO app.user_identity_attestation (org_id, id, user_id, method_code, verified_by_user_id, verified_on, note, created_by, updated_by)
            SELECT @o, uuidv7(), h.user_id, 'in_person_photo_id', h.verifier, DATE '2027-01-11', 'Badge photo checked (QA harness, F1639)', h.verifier, h.verifier
            FROM (
              SELECT DISTINCT u.id AS user_id,
                     CASE WHEN u.id = @a THEN (SELECT o.id FROM app.app_user o WHERE o.id <> @a AND o.status = 'active' ORDER BY o.id LIMIT 1) ELSE @a END AS verifier
              FROM app.app_user u
              JOIN app.role_assignment ra ON ra.user_id = u.id AND ra.effective_to IS NULL
              JOIN app.role_permission rp ON rp.role_id = ra.role_id AND rp.effective_to IS NULL
              JOIN platform.permission p ON p.id = rp.permission_id AND p.area = 'pack_records' AND p.action = 'sign'
              WHERE u.status = 'active'
                AND NOT EXISTS (SELECT 1 FROM app.user_identity_attestation a WHERE a.user_id = u.id AND a.revoked_at IS NULL)
            ) h
            """, ("o", x.Org), ("a", x.AdminAId)), commit: true);

    /// <summary>The session row of the person's current client as "first_signed_at|shared_device_declared|kind" (latest open session of the user).</summary>
    public static Task<List<string>> SessionsAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text, coalesce(to_char(first_signed_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"'), ''), created_at::text
            FROM app.session WHERE user_id = @u ORDER BY created_at
            """, ("u", user)));

    // ------------------------------------------------------------------------------------------- verify (PEN-19, Q4)

    public static Task<HttpResponseMessage> VerifyRecAsync(ApiClient c, Guid sig) => R9Calc.OpPostAsync(c, $"{V1}/record-signatures/{sig}/verify", new { });

    public static Task<HttpResponseMessage> AsSignedRecAsync(ApiClient c, Guid sig) => c.GetAsync($"{V1}/record-signatures/{sig}/as-signed");

    public static Task<HttpResponseMessage> VerifyWoAsync(ApiClient c, Guid sig) => R9Calc.OpPostAsync(c, $"{V1}/signatures/{sig}/verify", new { });

    public static Task<HttpResponseMessage> AsSignedWoAsync(ApiClient c, Guid sig) => c.GetAsync($"{V1}/signatures/{sig}/as-signed");

    public static async Task<string?> ResultAsync(HttpResponseMessage res, string what) => R9Calc.S(await R9Calc.OkAsync(res, what), "result");

    /// <summary>SHA-256 of the RFC 8785 canonical text of <paramref name="json"/> (the stored content re-hashed the way the product hashes it).</summary>
    public static byte[] JcsHash(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJson.Serialize(doc.RootElement)));
    }

    // ------------------------------------------------------------------------------------------- sign-only accounts (PEN-25, Q6)

    public static Task<HttpResponseMessage> CreateSignOnlyAsync(ApiClient admin, string name, string email, string type, int slot, DateTimeOffset expiresAt) =>
        R9Calc.OpPostAsync(admin, SignOnly, new { name, email, recordTypeCode = type, slotNo = slot, expiresAt });

    /// <summary>A sign-only account created by administrator A, its invitation accepted and the authenticator enrolled; (account id, person).</summary>
    public static async Task<(Guid Account, R2Pack.Person P)> SignOnlyPersonAsync(TestDatabase fx, R9Calc.Ctx x, string who, DateTimeOffset expiresAt, string type = Extension, int slot = 2)
    {
        var email = $"{who.ToLowerInvariant()}.{Hex(8)}@outside.{x.O.Org.Code}.test";
        var name = $"{who} {Hex(4)}";
        var created = await R9Calc.OkAsync(await CreateSignOnlyAsync(x.AdminA, name, email, type, slot, expiresAt), "create sign-only account");
        var account = R9Calc.Id(created);
        var user = R9Calc.G(created, "userId") ?? throw new InvalidOperationException("the sign-only account answer carries userId (Q6)");
        var path = R9Calc.S(created, "acceptPath") ?? throw new InvalidOperationException("the sign-only account answer carries acceptPath (Q6)");
        var anon = new ApiClient(Host(fx));
        await R9Calc.OkAsync(await anon.PostAsync("/api/v1/auth/invitations/accept", new { token = LinkTokens.Of(path), password = fx.Password, fullName = name }), "accept the sign-only invitation");
        return (account, await EnrolAsync(fx, x, user, email, name));
    }

    /// <summary>Q6: the expiry job (ExternalAccountExpiryJobs, else SignOnlyExpiryJobs) for one organization at <paramref name="at"/>.</summary>
    public static Task ExpiryJobAsync(Guid org, DateTimeOffset at, int times = 1) =>
        JobAsync(JobType("ExternalAccountExpiryJobs") is not null ? "ExternalAccountExpiryJobs" : "SignOnlyExpiryJobs", org, at, times);

    // ------------------------------------------------------------------------------------------- certifications (PEN-28, Q7)

    public static Dictionary<string, object?> CertBody(string outcome, string subjectType, Guid subjectId, string? reason, string? password, string? code, Guid? supersedes = null,
        string type = RepairCert) => new()
    {
        ["certificationTypeCode"] = type, ["outcome"] = outcome, ["subjectType"] = subjectType, ["subjectId"] = subjectId, ["reason"] = reason,
        ["supersedesId"] = supersedes, ["password"] = password, ["secondFactorCode"] = code, ["credential"] = password, ["secondFactor"] = code,
    };

    public static Task<HttpResponseMessage> CertifyAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Certs, body, op);

    public static Task<HttpResponseMessage> StatusAsync(ApiClient c, Guid record, string toStatus, string? overrideReason = null) =>
        R9Calc.OpPostAsync(c, $"{PackRecords}/{record}/status", new Dictionary<string, object?> { ["toStatus"] = toStatus, ["reason"] = "Status change (QA)", ["clearanceOverrideReason"] = overrideReason });

    // ------------------------------------------------------------------------------------------- fixture packs (Q1)

    private static readonly SemaphoreSlim PackGate = new(1, 1);
    private static readonly Dictionary<string, bool> Extra = [];

    /// <summary>
    /// A further fixture pack row with content version "1" registered through the P1 seam; true when the registration was accepted, false when
    /// the content was refused at registration (Q1: an invalid content may be refused here or at switch-on). Idempotent per test database.
    /// </summary>
    public static async Task<bool> ExtraPackAsync(TestDatabase fx, string code, string manifest)
    {
        await R2Pack.EnsureTestPackAsync(fx);
        await PackGate.WaitAsync();
        try
        {
            if (Extra.TryGetValue(code, out var ok)) return ok;
            await using var owner = await fx.OpenAsync(DbRole.Owner);
            await Sql.ExecAsync(owner, """
                INSERT INTO platform.pack (id, code, name, installed_version, status, created_by, updated_by)
                SELECT uuidv7(), @c, @n, '1', 'installed', @a, @a WHERE NOT EXISTS (SELECT 1 FROM platform.pack WHERE code = @c)
                """, ("c", code), ("n", "QA fixture " + code), ("a", SystemActor.Id));
            await Sql.ExecAsync(owner, """
                INSERT INTO platform.pack_content_version (id, pack_id, version, source_citation, effective_from, released_on, status, contents_summary, created_by, updated_by)
                SELECT uuidv7(), p.id, '1', 'Test source (QA fixture pack)', DATE '2027-01-04', DATE '2027-01-04', 'available', 'QA fixture content', @a, @a
                FROM platform.pack p WHERE p.code = @c AND NOT EXISTS (SELECT 1 FROM platform.pack_content_version v WHERE v.pack_id = p.id AND v.version = '1')
                """, ("c", code), ("a", SystemActor.Id));
            var content = typeof(SystemSeeder).GetMethod("RegisterPackContentAsync", BindingFlags.Public | BindingFlags.Static,
                [typeof(NpgsqlConnection), typeof(string), typeof(Guid), typeof(CancellationToken)]);
            Assert.True(content is not null, "SystemSeeder.RegisterPackContentAsync exists (R2 P1)");
            try
            {
                await (Task)content!.Invoke(null, [owner, manifest, SystemActor.Id, CancellationToken.None])!;
                ok = true;
            }
            catch (Exception e) when (e is InvalidOperationException || e.InnerException is InvalidOperationException || e is PostgresException)
            {
                ok = false;
            }

            Extra[code] = ok;
            return ok;
        }
        finally
        {
            PackGate.Release();
        }
    }

    /// <summary>Switches a fixture pack (by code) for the organization at <see cref="R9Clk.Now"/>; the raw answer.</summary>
    public static async Task<HttpResponseMessage> SwitchPackAsync(ApiClient admin, string code, string state)
    {
        var list = await R9Calc.ListAsync(admin, V1 + "/packs/switches");
        var p = list.SingleOrDefault(r => (string?)r["code"] == code);
        Assert.True(p is not null, $"{code} is listed by GET /packs/switches");
        return await admin.PostAsync($"{V1}/packs/{(string)p!["packId"]!}/switch", new { scope = "organization", siteId = (Guid?)null, state, reason = $"QA {code} {state}" });
    }

    // ------------------------------------------------------------------------------------------- services driven directly (D9, Q9)

    public static Type? TypeNamed(string name) =>
        AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("Wrenchwell", StringComparison.Ordinal) == true)
            .SelectMany(a =>
            {
                try
                {
                    return a.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    return e.Types.OfType<Type>();
                }
            })
            .FirstOrDefault(t => t.IsClass && t.Name == name);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Calls <paramref name="typeName"/>.<paramref name="method"/> resolved in a unit of work of <paramref name="org"/> as <paramref name="kind"/>
    /// (actor id <paramref name="actorId"/>, source <paramref name="source"/>): Guid parameters take <paramref name="id"/>, the request parameter is
    /// built from <paramref name="request"/> (camelCase), a CancellationToken is None. The exception thrown, or null.
    /// </summary>
    // Run 15 R5 (disclosed amendment, F1681): a service may gain an optional request parameter (AssetService.ClearPackFlagAsync(id, code, ClearPackFlag?, ct));
    // the one request value fills every non-Guid parameter, so a value that does not fit a reference-type parameter passes null (the optional request)
    private static object? ArgOrNull(string json, System.Reflection.ParameterInfo p)
    {
        try { return JsonSerializer.Deserialize(json, p.ParameterType, Web); }
        catch (JsonException) when (!p.ParameterType.IsValueType) { return null; }
    }

    public static async Task<Exception?> InvokeAsActorAsync(Guid org, ActorKind kind, Guid actorId, string source, string typeName, string method, Guid? id, object request)
    {
        foreach (var asm in new[] { "Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Identity" })
        {
            try
            {
                Assembly.Load(asm);
            }
            catch (FileNotFoundException)
            {
            }
        }

        var type = TypeNamed(typeName);
        Assert.True(type is not null, $"the service {typeName} exists (Q9)");
        var m = type!.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(x => x.Name == method).OrderByDescending(x => x.GetParameters().Length).FirstOrDefault();
        Assert.True(m is not null, $"{typeName}.{method} exists (Q9)");
        var json = JsonSerializer.Serialize(request, Web);
        var ex = await Record.ExceptionAsync(() => JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = kind;
            actor.ActorId = actorId;
            actor.ActorName = "QA " + kind;
            actor.Source = source;
            var svc = sp.GetService(type) ?? ActivatorUtilities.CreateInstance(sp, type);
            var args = m!.GetParameters().Select(p => p.ParameterType == typeof(Guid) ? id ?? Guid.Empty
                : p.ParameterType == typeof(CancellationToken) ? CancellationToken.None
                : ArgOrNull(json, p)).ToArray();
            var task = (Task)m.Invoke(svc, args)!;
            await task;
            return 0;
        }));
        return ex is TargetInvocationException t ? t.InnerException : ex;
    }

    /// <summary>True when <paramref name="ex"/> is the 403 signature_human_only refusal.</summary>
    public static bool IsHumanOnly(Exception? ex) => ex is CodedException { Status: 403 } c && c.Code == HumanOnly;

    // ------------------------------------------------------------------------------------------- misc

    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string type, Guid recipient) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t AND n.recipient_user_id = @u",
            ("t", type), ("u", recipient));

    /// <summary>The text of a repo file (path parts under the repo root), found upward from the test binaries.</summary>
    public static string RepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var p = Path.Combine([dir.FullName, .. parts]);
            if (File.Exists(p)) return File.ReadAllText(p);
        }

        throw new FileNotFoundException(string.Join('/', parts));
    }

    public static async Task<string> UnknownBodyAsync(ApiClient c, string pathWithId) =>
        await Inv.NotFoundBodyAsync(await c.GetAsync(pathWithId), "unknown id " + pathWithId);
}
