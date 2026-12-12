namespace Wrenchwell.Modules.Identity.Contracts;

// Run 9 R3 (PEN-23, PEN-25, AM-05; forks K522, K524, K526; Addendum D10, D36, D39): identity attestations, the security contact role, the
// unauthorized-use alert, sign-only external accounts and the password aging default. Event names are three segments.

/// <summary>The R3 identity audit events (spec 7); each is backticked in docs/audit/event-catalog.md.</summary>
public static class IdentityR3Events
{
    public const string AttestationRecorded = "identity.attestation.recorded";
    public const string AttestationRevoked = "identity.attestation.revoked";
    public const string SignOnlyCreated = "identity.signonlyaccount.created";
    public const string SignOnlyExtended = "identity.signonlyaccount.extended";
    public const string SignOnlyExpired = "identity.signonlyaccount.expired";
    public const string SignOnlyDeactivated = "identity.signonlyaccount.deactivated";
    public const string SecurityContactChanged = "identity.securitycontact.changed";
    public const string PasswordPolicyDefaulted = "identity.passwordpolicy.defaulted";

    /// <summary>PEN-23-AC4: repeated denials of a sensitive action by one person within the rule window (one alert per window).</summary>
    public const string UnauthorizedUse = "security.alert.unauthorized_use";
}

/// <summary>The entity types the R3 identity services audit.</summary>
public static class IdentityR3EntityTypes
{
    public const string Attestation = "user_identity_attestation";
    public const string ExternalAccount = "external_account";
    public const string TenantConfiguration = "tenant_configuration";
}

/// <summary>The R3 identity problem codes (spec 5).</summary>
public static class IdentityR3Codes
{
    public const string VerifierMustDiffer = "attestation_verifier_must_differ";
    public const string MethodUnknown = "attestation_method_unknown";
    public const string SignOnlyExpiryTooLong = "sign_only_expiry_too_long";
    public const string SignOnlyExpired = "sign_only_expired";
    public const string SignOnlyNotAllowedForSlot = "sign_only_not_allowed_for_slot";

    /// <summary>The deactivation reason a sign-only account's expiry gives its user.</summary>
    public const string SignOnlyExpiredReason = "sign_only_expired";
}

/// <summary>The rule keys of the unauthorized-use alert (rule set platform.security_defaults).</summary>
public static class SecurityAlertRules
{
    public const string Count = "security.unauthorized_alert_count";
    public const string WindowMinutes = "security.unauthorized_alert_window_minutes";
}

/// <summary>PEN-23-AC4: told by the API after a denied request was audited, inside that audit's unit of work.</summary>
public interface ISecurityAlerts
{
    /// <summary><paramref name="permission"/> is "area.action" of the route that refused the person.</summary>
    Task OnDeniedAsync(string permission, CancellationToken ct = default);
}

// ---------- requests and views ----------

public sealed record RecordAttestation(string? MethodCode, DateOnly? VerifiedOn, string? Note);

public sealed record RevokeAttestation(string? Reason);

public sealed record AttestationView(Guid Id, Guid UserId, string MethodCode, string? MethodLabel, Guid VerifiedByUserId, string? VerifiedByName, DateOnly VerifiedOn, string? Note,
    DateTimeOffset RecordedAt, DateTimeOffset? RevokedAt, Guid? RevokedBy, string? RevokedReason);

public sealed record SetSecurityContact(Guid? RoleId);

public sealed record SecurityContactView(Guid? RoleId, string? RoleName);

public sealed record CreateSignOnlyAccount(string? Name, string? Email, string? RecordTypeCode, int? SlotNo, DateTimeOffset? ExpiresAt);

public sealed record ExtendSignOnlyAccount(DateTimeOffset? ExpiresAt, string? Reason);

public sealed record DeactivateSignOnlyAccount(string? Reason);

public sealed record SignOnlyAccountView(Guid Id, Guid UserId, string Name, string Email, string Kind, string Status, string? RecordTypeCode, int? SlotNo, DateTimeOffset ExpiresAt,
    int ExtendedCount, string? LastExtensionReason, DateTimeOffset? DeactivatedAt, string? DeactivatedReason, DateTimeOffset CreatedAt, string? AcceptPath = null);
