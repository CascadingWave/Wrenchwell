using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Wrenchwell.Modules.Audit;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work.Contracts;

// ---------- signatures (Run 3 R4b: WOM-25, WOM-51; Functional Spec Checklists v1 sections 10 and 10.1; ruling D9; contract F61-F64) ----------

/// <summary>The two signature levels (spec 10; app.signature.level).</summary>
public static class SignatureLevels
{
    public const string Simple = "simple";
    public const string Part11 = "part11";
}

/// <summary>The device class of a signing session (F62; app.signature.device_class).</summary>
public static class DeviceClasses
{
    public const string Personal = "personal";
    public const string Shared = "shared";
}

/// <summary>How the signer proved who they are (app.signature.auth_method).</summary>
public static class SignatureAuthMethods
{
    public const string Session = "session";
    public const string Credential = "credential";
    public const string Pin = "pin";
    public const string CredentialAndSecondFactor = "credential_and_second_factor";

    /// <summary>Run 8 R3a (WOM-51-R8, M204): verified by the signer's own device PIN while offline; accepted only
    /// for a mobile-bearer session of the same user on that registered, active device at the SIMPLE level.</summary>
    public const string DevicePinOffline = "device_pin_offline";

    /// <summary>Run 9 R3 (PEN-21, K523): the password re-entered in a session that already signed with both factors (relaxed record types only).</summary>
    public const string CredentialInSession = "credential_in_session";
}

/// <summary>
/// Run 9 R3 (PEN-24, D9; K520): the one human-only guard every signature writer calls before it inserts a signature, a record signature or a
/// certification. Only a person signs: a service account, rule, import, sync job, system job, operator, contact or AI is refused 403
/// signature_human_only. The database backs it (signer_actor_kind CHECK and the K520 insert backstop).
/// </summary>
public static class HumanSigner
{
    public const string Message = "Only a person can sign.";
    private const int Forbidden = 403;

    public static void Ensure(ActorKind kind)
    {
        if (kind != ActorKind.User) throw new CodedException(Forbidden, SignatureCodes.HumanOnly, Message);
    }

    public static bool IsPerson(ActorKind kind) => kind == ActorKind.User;
}

/// <summary>Run 8 R3a (MOB-18/WOM-51-R8, G9): what the offline op carries INSTEAD of a credential - who verified,
/// on which install, when. Never a secret; the server re-checks the session, the device and the level at apply.</summary>
public sealed record DeviceAttestation(string? Method, Guid? DeviceId, DateTimeOffset? VerifiedAt);

/// <summary>
/// What the signature dialog must ask for (GET /signature-policy "requires"). Nothing = the person confirms in the dialog;
/// <see cref="CredentialOrPin"/> = the password or the person's own PIN; <see cref="Credential"/> and <see cref="SecondFactor"/> =
/// the password and an authenticator code, both.
/// </summary>
public sealed record SignatureRequirement(bool CredentialOrPin, bool Credential, bool SecondFactor);

/// <summary>
/// Ruling D9 as pure functions (contract F62, F63). Simple on a personal device: confirm in the dialog. Simple on a shared
/// device: a fresh password or the person's PIN for every signature. Part-11-style (either device): the password AND a second
/// factor at each signing, never a PIN alone. The record hash is the SHA-256 of the RFC 8785 canonical JSON of the subject
/// content (the audit chain's canonicalizer).
/// </summary>
public static class SignaturePolicy
{
    public const string SessionKindSharedDevice = "shared_device";

    public static SignatureRequirement Required(string level, string deviceClass)
    {
        if (level == SignatureLevels.Part11) return new SignatureRequirement(false, true, true);
        return deviceClass == DeviceClasses.Shared ? new SignatureRequirement(true, false, false) : new SignatureRequirement(false, false, false);
    }

    /// <summary>The auth method the supplied factors satisfy, or null when they do not satisfy the level and device.</summary>
    public static string? AuthMethod(string level, string deviceClass, bool password, bool pin, bool secondFactor)
    {
        if (level == SignatureLevels.Part11) return password && secondFactor && !pin ? SignatureAuthMethods.CredentialAndSecondFactor : null;
        if (deviceClass != DeviceClasses.Shared) return SignatureAuthMethods.Session;
        if (password) return SignatureAuthMethods.Credential;
        if (pin) return SignatureAuthMethods.Pin;
        return null;
    }

    /// <summary>F62: a badge sign-in session (kind shared_device) or a sign-in that ticked "This is a shared device".</summary>
    public static string DeviceClass(string sessionKind, bool sharedDeviceFlag) =>
        sessionKind == SessionKindSharedDevice || sharedDeviceFlag ? DeviceClasses.Shared : DeviceClasses.Personal;

    /// <summary>Part-11-style only when the organization switched it on (signature.part11_enabled) AND the policy asks for it.</summary>
    public static string Level(bool part11Enabled, bool policyAsksPart11) => part11Enabled && policyAsksPart11 ? SignatureLevels.Part11 : SignatureLevels.Simple;

    /// <summary>F63: SHA-256 of the RFC 8785 canonical JSON of the subject content.</summary>
    public static byte[] RecordHash(JsonElement content) => SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJson.Serialize(content)));

    /// <summary>The wire names of <see cref="SignatureRequirement"/> (D3: a subset of credential, pin, second_factor; empty = confirm only).</summary>
    public static IReadOnlyList<string> RequiresList(SignatureRequirement r)
    {
        var list = new List<string>();
        if (r.CredentialOrPin || r.Credential) list.Add(SignatureFactors.Credential);
        if (r.CredentialOrPin) list.Add(SignatureFactors.Pin);
        if (r.SecondFactor) list.Add(SignatureFactors.SecondFactor);
        return list;
    }
}

/// <summary>The factor names of GET /signature-policy "requires".</summary>
public static class SignatureFactors
{
    public const string Credential = "credential";
    public const string Pin = "pin";
    public const string SecondFactor = "second_factor";
}

/// <summary>The throttle rule values (rule set workorders.signature): signature.failure_throttle_count, failure_window_minutes, throttle_seconds, failures_notice_count.</summary>
public sealed record SignatureThrottleRules(int ThrottleCount, int WindowMinutes, int ThrottleSeconds, int NoticeCount);

/// <summary>
/// Throttling of failed signing attempts (spec 10 "Failed attempts", SG3; F63): a short wait after repeated failures inside the
/// window, never an account lock; the administrators' notice at the threshold and every failure past it (CSE-8). Every number is rule data.
/// </summary>
public static class SignatureThrottle
{
    /// <summary>The wait before the person may sign again (null = now): the failures inside the window reach the count; the wait runs from the newest.</summary>
    [RuleGoverned]
    public static TimeSpan? WaitFor(IReadOnlyList<DateTimeOffset> failures, DateTimeOffset now, SignatureThrottleRules rules)
    {
        var from = now.AddMinutes(-rules.WindowMinutes);
        var inWindow = failures.Where(f => f >= from && f <= now).ToList();
        if (inWindow.Count == 0 || inWindow.Count < rules.ThrottleCount) return null;
        var until = inWindow.Max().AddSeconds(rules.ThrottleSeconds);
        return until > now ? until - now : null;
    }

    /// <summary>The signature.failures notice is due when the failures inside the window reach the notice count or more (CSE-8, F150).</summary>
    [RuleGoverned]
    public static bool NoticeDue(int failuresInWindow, SignatureThrottleRules rules) => failuresInWindow >= rules.NoticeCount;
}

/// <summary>Review round 2 (F167): signature.pin_failures_suspend_count and signature.pin_failures_suspend_hours (rule set workorders.signature).</summary>
public sealed record SignaturePinSuspendRules(int Count, int Hours);

/// <summary>
/// Review round 2 (F167): the person-level escalation of wrong signature PINs. No badge is presented when signing, so no badge is
/// counted (F164); instead, once the person's wrong signature PINs within the rule window reach the rule count, the PIN method is
/// paused for that person until the window no longer holds that many. The password still signs. Every number is rule data.
/// </summary>
public static class SignaturePinSuspension
{
    /// <summary>True when the wrong signature PINs inside the window reach the suspension count.</summary>
    [RuleGoverned]
    public static bool Suspended(int pinFailuresInWindow, SignaturePinSuspendRules rules) => pinFailuresInWindow >= rules.Count;
}

/// <summary>The R4b audit events (three segments; contract "Events").</summary>
public static class SignatureEvents
{
    public const string Signed = "workorders.signature.signed";
    public const string Superseded = "workorders.signature.superseded";
    public const string AttemptFailed = "workorders.signature.attempt_failed";
    public const string PinSuspended = "workorders.signature.pin_suspended"; // review round 2 F167: once per person per window
    public const string SafetyAcknowledged = "workorders.safety.acknowledged";
    public const string SafetyPanelEdited = "workorders.workorder.safety_panel_edited";
    public const string GateOverridden = "workorders.workorder.gate_overridden";
    public const string StartBlocked = "workorders.workorder.start_blocked";
    public const string PermitAdded = "workorders.permit.added";
    public const string PermitCancelled = "workorders.permit.cancelled";
    public const string PermitExpired = "workorders.permit.expired";

    /// <summary>Run 8 W5a (MOB-05-AC2, D25, K8-101 (2)): an offline closeout applied after the order's permit had expired; a flag, never a block.</summary>
    public const string PermitExpiredOffline = "workorders.permit.expired_offline";

    /// <summary>Run 9 R3 (PEN-19, K521): an auditor re-checked a work-order signature (the result).</summary>
    public const string Verified = "workorders.signature.verified";

    /// <summary>Run 9 R3 (PEN-22): a work-order signing refused by the session rules (offline first, offline on a shared device).</summary>
    public const string Refused = "workorders.signature.refused";
}

/// <summary>Refusal codes of the signing service.</summary>
public static class SignatureCodes
{
    public const string CredentialInvalid = "signature_credential_invalid";
    public const string RoleNotHeld = "signature_role_not_held"; // Run 4 R1b CO-3 (CSE-12)
    public const string Throttled = "signature_throttled";
    public const string FactorRequired = "signature_factor_required";
    public const string NotExpected = "signature_not_expected";
    public const string AlreadySigned = "signature_already_signed";
    public const string HumanOnly = "signature_human_only";

    /// <summary>Run 8 R3a (WOM-51-R8-AC2): a Part 11 tenant never accepts an offline attestation (422).</summary>
    public const string OfflineNotAllowed = "offline_signature_not_allowed";

    /// <summary>Review round 2 (F167): the PIN method is paused for the person after too many wrong signature PINs (403).</summary>
    public const string PinSuspended = "signature_pin_suspended";

    /// <summary>Review round 2 (F167): the words of <see cref="PinSuspended"/>.</summary>
    public const string PinSuspendedMessage = "PIN signing is paused after too many wrong PINs. Sign with your password, or ask an administrator.";

    /// <summary>Spec 13 scr-sig-dialog "Wrong credential: message Not recognized" - never echoing what was typed.</summary>
    public const string NotRecognized = "Not recognized. Check what you typed and try again.";

    /// <summary>Spec 10.1: shown when the live content no longer hashes to the stored record hash.</summary>
    public const string ChangedAfterSigning = "Record changed after signing - see addenda";
}

/// <summary>The entity types the signing and safety services audit.</summary>
public static class SignatureEntityTypes
{
    public const string Signature = "signature";
    public const string SafetyAck = "work_order_safety_ack";
    public const string Permit = "work_order_permit";
}

/// <summary>
/// POST /signatures (F64): the subject (work_order_step now; work_order, inspection_record, work_order_closeout and
/// work_order_approval arrive with their screens), the meaning, the signer role (default completer) and the factors the
/// policy asks for. The factor values are never stored, logged or audited.
/// </summary>
public sealed record SignRequest(string? SubjectType, Guid? SubjectId, string? Meaning, string? SignerRole, string? Credential, string? Pin, string? SecondFactor,
    DateTimeOffset? OccurredAt = null, string? LateReason = null, bool? CapturedOffline = null, DateTimeOffset? ClientTime = null, string? DeviceId = null,
    string? QualificationAckReason = null,
    Guid? Id = null, // Run 8 MR8-10 (D10): optional client UUIDv7 id of the signature row; a replay never re-signs
    DeviceAttestation? DeviceAttestation = null) // Run 8 R3a WOM-51-R8 (R8-33): the offline device-PIN attestation
{
    /// <summary>Never printed (a record's generated ToString would include every member).</summary>
    public override string ToString() => nameof(SignRequest);
}

/// <summary>A stored signature (D1). <see cref="Meaning"/> is the label snapshot; <see cref="RecordHash"/> is hex.</summary>
public sealed record SignatureView(
    Guid Id, string SubjectType, Guid SubjectId, Guid WorkOrderId, Guid SignerUserId, string SignerName, string SignerRole, Guid MeaningId, string Meaning, string Level,
    string AuthMethod, string DeviceClass, DateTimeOffset SignedAt, DateTimeOffset OccurredAt, string RecordHash, string State, DateTimeOffset? SupersededAt,
    string? SupersedeReason, bool ChangedAfterSigning,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChangedMessage = null, string HashAlg = "sha256-jcs", int? RecordVersion = null);

public sealed record SignatureMeaningView(Guid Id, string Code, string Label);

/// <summary>GET /signature-policy (D3): what the dialog asks for the caller's session.</summary>
public sealed record SignaturePolicyView(string Level, string DeviceClass, IReadOnlyList<string> Requires, bool CredentialOrPin, bool PinAvailable,
    IReadOnlyList<SignatureMeaningView> Meanings, string? SubjectMeaning)
{
    /// <summary>Run 15 R1 (REC-09): the caller's full name now (recorded as the printed name when the signature is made).</summary>
    public string? SignerName { get; init; }

    /// <summary>Run 15 R1 (REC-09, PD6): the supplied signing statement in force (null when only a placeholder is in force).</summary>
    public SignatureStatementView? Statement { get; init; }
}

/// <summary>Run 15 R1 (REC-09): a signing statement shown before the credential prompt.</summary>
public sealed record SignatureStatementView(string Code, int Version, string Text);

/// <summary>
/// Run 9 R2 (PEN-13, PEN-14; spec 4): the signing ceremony of the one signing service, for a subject outside work orders (a pack record). The
/// caller resolves the level (IRecordTypeSignatureLevel) and passes the factors; the ceremony refuses a non-person, an ended session, a
/// throttled person or wrong factors (audited and counted exactly as a work order signature) and answers what was checked.
/// </summary>
public interface ISigningCeremony
{
    Task<SigningCeremonyResult> VerifyAsync(SigningCeremonyRequest request, CancellationToken ct = default);
}

/// <summary>A ceremony at <see cref="Level"/> (simple or part11) for a subject at a site. Never printed (it carries the typed factors).</summary>
/// <remarks>
/// Run 9 R3 (PEN-21, PEN-25; K523): <see cref="Requirement"/> narrows what is asked: null = the level and device rules of D9; "both" = the
/// password AND the authenticator code (Part 11 and every sign-only signing); "in_session" = the password re-entered in a session that already
/// signed with both (relaxed record types only). <see cref="FailureEvent"/> names the failed-attempt event (default the work-order one).
/// </remarks>
public sealed record SigningCeremonyRequest(string Level, string SubjectType, Guid SubjectId, Guid SiteId, string? Credential, string? Pin, string? SecondFactor,
    string? Requirement = null, string? FailureEvent = null)
{
    public const string RequireBoth = "both";
    public const string RequireInSession = "in_session";

    public override string ToString() => $"SigningCeremonyRequest {{ Level = {Level}, SubjectType = {SubjectType}, SubjectId = {SubjectId} }}";
}

/// <summary>What the ceremony checked: the level, the auth method, the device class, the signer and the signer's printed name, the session.</summary>
public sealed record SigningCeremonyResult(string Level, string AuthMethod, string DeviceClass, Guid SignerUserId, string SignerName, Guid? SessionId);
