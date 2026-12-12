namespace Wrenchwell.Modules.Identity.Contracts;

/// <summary>
/// The operator and driver badge (PLT-53, fn-idn-badge-token): an opaque random code (never a user identifier) printed
/// as a QR, plus a PIN hashed like a password. Badge sign-in is exempt from MFA by design (trigger spec section 4, A10
/// amendment, reversible) and opens a shared-device session limited to the Operator and Driver role.
/// </summary>
public sealed record BadgeView(
    Guid? Id, string Status, DateTimeOffset? IssuedAt, DateTimeOffset? RevokedAt, string? RevokeReason, DateTimeOffset? LockedUntil, int FailedPinAttempts,
    bool PinSet, bool Eligible, string? IneligibleReason);

public sealed record IssueBadgeRequest(string Pin, string? Reason)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(IssueBadgeRequest);
}

/// <summary>The badge code is shown once, at issue, for printing; only its hash is stored.</summary>
public sealed record BadgeIssued(Guid Id, string Code, string QrPayload, string QrSvg, DateTimeOffset IssuedAt, string UserName, string OrganizationName);

public sealed record RevokeBadgeRequest(string Reason);

public sealed record ResetPinRequest(string Pin, string? Reason)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(ResetPinRequest);
}

/// <summary>Step 1 of badge sign-in: is this badge usable here (no user data is returned)?</summary>
public sealed record BadgeCheckRequest(string? Organization, string Code, string? DeviceId);

public sealed record BadgeSignInRequest(string? Organization, string Code, string Pin, string? DeviceId)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(BadgeSignInRequest);
}

/// <summary>Status: pin_required, signed_in, failed (generic), locked, rate_limited, org_inactive.</summary>
public sealed record BadgeSignInResult(
    string Status, int? AttemptsUsed = null, int? AttemptsAllowed = null, DateTimeOffset? LockedUntil = null, SessionIssued? Session = null,
    string? UserName = null, IReadOnlyList<string>? SiteNames = null);

/// <summary>Run 13 R2 (FL8, FLT-24 AC2 to AC4, FLT-31 AC3): the outcome of a signature PIN checked against the signer's own active badge.</summary>
public enum BadgePinOutcome
{
    Valid,
    Invalid,
    Locked,
    NoBadge,
}

/// <summary>
/// Run 13 R2 (FL8; contract 8): the signer's own badge PIN on a pack record signature. A wrong PIN counts toward the badge lockout exactly as a
/// wrong badge sign-in PIN (failed_pin_attempts, locked_until at the organization's lockout threshold for security badge.lockout_minutes); a
/// correct one resets the counter. Called in a unit of work of its own by the signing caller, so the count outlives the refused signature.
/// </summary>
public interface IBadgePinCheck
{
    Task<BadgePinOutcome> CheckAsync(Guid userId, string pin, CancellationToken ct = default);

    /// <summary>True when the person's active badge is locked now (the start screen names who resets the PIN).</summary>
    Task<bool> LockedAsync(Guid userId, CancellationToken ct = default);
}
