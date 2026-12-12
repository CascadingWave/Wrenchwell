namespace Wrenchwell.Modules.Identity.Contracts;

/// <summary>
/// Run 15 R2 (Pack D ceremony, identity and authority; REC-15 to REC-21, REC-25, REC-30; spec Pack D R2 4.1 to 4.6, PD9, PD10): the named
/// signing refusals. Each is a 403 that is never a failed attempt (it is decided before the ceremony checks a factor) and is audited
/// (records.signature.refused on the record path, workorders.signature.refused on the work order path) through the required refusal audit
/// (a refusal whose row cannot be written is a 500, F1620).
/// </summary>
public static class SigningR2Codes
{
    public const string SecondFactorUnavailable = "signature_second_factor_unavailable";
    public const string SecondFactorUnavailableText = "Part 11 style signing needs an authenticator app. Add one under your account, or ask an administrator.";

    public const string BadgeSessionNotAllowed = "signature_badge_session_not_allowed";
    public const string BadgeSessionNotAllowedText = "A badge sign-in cannot give a Part 11 style signature. Sign in with your own password and code.";

    public const string DelegateNotAllowed = "signature_delegate_not_allowed";
    public const string DelegateNotAllowedText = "A delegation never covers a signature.";

    public const string CredentialResetPending = "signature_credential_reset_pending";
    public const string CredentialResetPendingText = "Set a new password before signing.";

    public const string DeviceNotAllowed = "signature_device_not_allowed";
    public const string DeviceNotAllowedText = "Signing is not allowed from this device or network. Sign from a device or network your organization set for signing.";

    /// <summary>The device check reasons named in the refusal row (REC-30).</summary>
    public const string DeviceOutsideRanges = "outside_ranges";
    public const string DeviceNoAddress = "no_address";
    public const string DeviceNoRegisteredDevice = "no_registered_device";
    public const string DeviceNotActive = "device_not_active";

    /// <summary>REC-25 grant time (422): a Part 11 signing permission needs an identity attestation first (pack on).</summary>
    public const string IdentityAttestationRequired = "identity_attestation_required";
    public const string IdentityAttestationRequiredText = "Record an identity verification for this person before giving a Part 11 signing permission.";

    /// <summary>REC-19 (spec 4.3 item 1): a body field naming another signer is refused (422 naming the field).</summary>
    public static readonly IReadOnlyList<string> SignerFields = ["signerUserId", "signer", "onBehalfOf"];
}

/// <summary>Run 15 R2 (REC-20; fork F1602, R3 names): the credential request refusals.</summary>
public static class CredentialRequestCodes
{
    public const string AlreadyPending = "request_already_pending";
    public const string NotPending = "request_not_pending";
    public const string Expired = "request_expired";
    public const string SecondAdministratorRequired = "second_administrator_required";
    public const string SelfTarget = "credential_self_target";
    public const string TargetApproves = "credential_target_cannot_decide";
    /// <summary>Run 16 R3 (FX16-1, F1723, RS-R16-1): the requester withdraws; a reject is always another administrator's decision.</summary>
    public const string RequesterRejects = "credential_requester_cannot_reject";
    public const string KindNotAvailable = "credential_request_kind_not_available";

    /// <summary>REC-20 / R3 4.1: with the regulated records pack on, the direct administrator reset answers 409 and points to the request route.</summary>
    public const string RequestRequired = "credential_request_required";
}

/// <summary>Run 15 R2 (REC-20, REC-25; spec Pack D R2 6, F1602): the three-segment events.</summary>
public static class CredentialRequestEvents
{
    public const string Requested = "identity.credentialreset.requested";
    public const string Approved = "identity.credentialreset.approved";
    public const string Rejected = "identity.credentialreset.rejected";
    public const string Withdrawn = "identity.credentialreset.withdrawn";
    public const string Applied = "identity.credentialreset.applied";
    public const string Refused = "identity.credentialreset.refused";
    public const string Expired = "identity.credentialreset.expired";

    /// <summary>REC-25: a role grant refused because a person has no identity attestation (own unit, required).</summary>
    public const string RoleAssignmentRefused = "identity.roleassignment.refused";

    public const string EntityType = "credential_reset_request";
}

/// <summary>Run 15 R2 (REC-20): the notification types of a credential request (system-seed.json).</summary>
public static class CredentialRequestNotices
{
    /// <summary>To the approver pool: a request waits for a second administrator.</summary>
    public const string Pending = "credential_reset_pending";

    /// <summary>To the administrators: a sole administrator applied a signer's reset alone (flagged for the access review).</summary>
    public const string Flagged = "credential_reset_flagged";

    /// <summary>To the person: an administrator recalled the password (a reset link follows by its own notice).</summary>
    public const string Password = "credential_reset_password";
}

/// <summary>Run 15 R2 rule key (seed platform.security_defaults): hours a pending credential request can still be approved.</summary>
public static class CredentialRequestRules
{
    public const string ExpiryHours = "security.credential_request_expiry_hours";
}

/// <summary>POST /credential-requests (REC-20; F1602).</summary>
/// <remarks>Run 15 R3 (REC-32): TargetFactorId names the target's own factor of a factor_deauthorize request.</remarks>
public sealed record CreateCredentialRequest(Guid? TargetUserId, string? Kind, string? Reason, Guid? TargetFactorId = null);

/// <summary>POST /credential-requests/{id}/reject and /withdraw.</summary>
public sealed record DecideCredentialRequest(string? Reason);

/// <summary>A credential request (ids, kinds, states and times; never a secret, a link or a token).</summary>
public sealed record CredentialRequestView(Guid Id, Guid TargetUserId, string? TargetName, string Kind, string Status, string Reason, Guid RequestedBy, string? RequestedByName,
    DateTimeOffset RequestedAt, bool TargetIsSigner, bool SingleAdministrator, Guid? DecidedBy, string? DecidedByName, DateTimeOffset? DecidedAt, string? DecisionReason, DateTimeOffset? AppliedAt,
    DateTimeOffset ExpiresAt);

/// <summary>Run 15 R2 (REC-25-AC2): the latest identity attestation of a person on the user detail (null when none).</summary>
public sealed record IdentityAttestationSummary(string MethodCode, string? MethodLabel, DateOnly VerifiedOn, string? VerifiedByName, string Status);

/// <summary>Run 16 R4 (FX16-16, C9): what a signing route signs: a work order signature or a record slot (a permit slot is a record slot).</summary>
public enum SigningRouteKind
{
    WorkOrder,
    RecordSlot,
}

/// <summary>Run 16 R4 (FX16-16): endpoint metadata naming the route's signing kind (a route without it counts as <see cref="SigningRouteKind.WorkOrder"/>).</summary>
public sealed record SigningRouteKindMetadata(SigningRouteKind Kind);

/// <summary>
/// Run 16 R4 (FX16-16, C9, RS): the signing refusal event of a delegate refused a route's sign verb, by the route's area AND kind: a work order
/// signature writes workorders.signature.refused; a record slot (the permit slot route included) and pack records write records.signature.refused;
/// any other area the records event. Run 16 Gate 4 (F1877, W6): the healthcare area's own event is chosen by the Api pipeline from the Healthcare
/// module's contract (HcfR2Events.SignRefused), so no core module names a healthcare event.
/// </summary>
public static class SigningRefusalEvents
{
    public const string WorkOrders = "workorders.signature.refused";
    public const string Records = "records.signature.refused";

    public static string For(string area, SigningRouteKind routeKind) => area switch
    {
        "work_orders" => routeKind == SigningRouteKind.RecordSlot ? Records : WorkOrders,
        _ => Records,
    };
}
