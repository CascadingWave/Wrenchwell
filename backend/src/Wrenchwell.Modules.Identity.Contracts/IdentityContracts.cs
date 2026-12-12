namespace Wrenchwell.Modules.Identity.Contracts;

/// <summary>
/// <see cref="SharedDevice"/> (Run 3 R4b F62): the person ticked "This is a shared device"; absent means false. The flag is carried
/// through the second-factor step to the session, which then signs only with a fresh credential or PIN and ends after the
/// shared-device idle time (rule signature.shared_idle_minutes).
/// </summary>
public sealed record SignInRequest(string? Organization, string Email, string Password, bool? SharedDevice = null)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(SignInRequest);
}

/// <summary>
/// Outcome of a sign-in step. Status: signed_in, mfa_required, mfa_enrolment_required, locked, failed, org_inactive.
/// Ticket is a short-lived protected continuation for the MFA step (never a session).
/// </summary>
/// <param name="Methods">C-02: the second-factor methods of the person (totp, passkey, recovery), only after a correct password.</param>
public sealed record SignInResult(string Status, string? Ticket = null, DateTimeOffset? LockedUntil = null, SessionIssued? Session = null, bool NeedsCode = false,
    IReadOnlyList<string>? Methods = null)
{
    /// <summary>Run 15 R2 (F1603): why a password_expired answer was given ("must_change" for a recalled credential; null for aging).</summary>
    public string? Reason { get; init; }
}

/// <summary>PLT-12 AC4: the new password for a password stopped by aging, with the second-factor code when the person has one.</summary>
public sealed record ExpiredPasswordChange(string? Ticket, string? NewPassword, string? Code)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(ExpiredPasswordChange);
}

public sealed record SessionIssued(Guid OrgId, Guid UserId, Guid SessionId, string CookieValue, DateTimeOffset IdleExpiresAt, DateTimeOffset AbsoluteExpiresAt);

public sealed record MfaVerifyRequest(string Ticket, string? Code, string? RecoveryCode) { public override string ToString() => "MfaVerifyRequest { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }

public sealed record MfaEnrolStart(string EnrolmentId, string ManualKey, string OtpAuthUri, string QrSvg);

public sealed record MfaEnrolConfirm(string? Ticket, string EnrolmentId, string Code, string? Label);

public sealed record MfaEnrolResult(IReadOnlyList<string> RecoveryCodes, SessionIssued? Session);

/// <summary>A validated session: who, which organization, when it expires.</summary>
public sealed record SessionPrincipal(Guid OrgId, Guid UserId, Guid SessionId, string FullName, string Email, DateTimeOffset IdleExpiresAt, DateTimeOffset AbsoluteExpiresAt, int WarningSeconds);

public interface ISessionValidator
{
    /// <summary>Validates the cookie value, slides the idle expiry, and returns the principal or null. Own scope.</summary>
    Task<SessionPrincipal?> ValidateAsync(string cookieValue, System.Net.IPAddress? source, CancellationToken ct = default);
}

/// <summary>A paged list request. Sort and Dir are the server sort (UX1 contract E): Sort is a whitelisted key of the list, Dir asc or desc.</summary>
public sealed record PageRequest(int Page = 1, int PageSize = 25, string? Search = null, string? Status = null, string? Sort = null, string? Dir = null);

public sealed record Page<T>(IReadOnlyList<T> Items, int Total, int PageNumber, int PageSize);

/// <remarks>Run 14 R6 (REF-59-AC3): <see cref="Certification"/> is the person-picker badge (state and type names held today; never a number).</remarks>
public sealed record UserListItem(Guid Id, string FullName, string Email, string? EmployeeNumber, string Status, IReadOnlyList<string> Roles, DateTimeOffset? LastSignInAt,
    PersonCertification? Certification = null);

public sealed record RoleAssignmentView(Guid Id, Guid RoleId, string RoleName, bool AllSites, IReadOnlyList<Guid> SiteIds, DateTimeOffset EffectiveFrom, DateTimeOffset? EffectiveTo, string GrantReason);

public sealed record UserDetail(
    Guid Id, string FullName, string Email, string? EmployeeNumber, string Status, Guid? PrimarySiteId, string? TimeZone,
    bool IsOperatorDriver, DateTimeOffset? DeactivatedAt, string? DeactivationReason, bool MfaEnrolled, int RowVersion,
    IReadOnlyList<RoleAssignmentView> Assignments, int ActiveSessions)
{
    /// <summary>Run 15 R2 (REC-25-AC2): the person's latest identity attestation (null when none).</summary>
    public IdentityAttestationSummary? IdentityAttestation { get; init; }

    /// <summary>Run 15 R3 (REC-32): the person's active, verified factors (id, label, kind; never a secret), to name one in a factor_deauthorize request.</summary>
    public IReadOnlyList<UserFactorView> Factors { get; init; } = [];
}

/// <summary>Run 15 R3 (REC-32): a factor of a person as an administrator sees it.</summary>
public sealed record UserFactorView(Guid Id, string? Label, string Kind);

public sealed record InviteUserRequest(string FullName, string Email, string? EmployeeNumber, Guid? RoleId, bool AllSites, IReadOnlyList<Guid>? SiteIds, string? Reason, Guid? PrimarySiteId, bool IsOperatorDriver = false);

/// <remarks>Run 16 R5 (FX16-43, RS-R5-6): Warnings carries the advisory e-record training warning of the attached role (empty when none).</remarks>
public sealed record InviteUserResult(Guid UserId, Guid InvitationId, string AcceptPath, DateTimeOffset ExpiresAt, IReadOnlyList<GrantWarningView>? Warnings = null);

public sealed record UpdateUserRequest(string FullName, string? EmployeeNumber, Guid? PrimarySiteId, string? TimeZone, int RowVersion);

public sealed record DeactivateUserRequest(string Reason, int RowVersion);

public sealed record AssignRoleRequest(Guid RoleId, bool AllSites, IReadOnlyList<Guid>? SiteIds, string Reason);

public sealed record RevokeAssignmentRequest(string Reason);

public sealed record InvitationView(string OrganizationCode, string OrganizationName, string Email, string FullName, DateTimeOffset ExpiresAt, int PasswordMinLength);

/// <summary>UX1 (Standard 10.9 step 1 "Set name and password"): the name may be corrected at acceptance; absent keeps the invited name.</summary>
public sealed record AcceptInvitationRequest(string Password, string? FullName = null)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(AcceptInvitationRequest);
}

public sealed record RoleListItem(Guid Id, string Name, string? Description, bool Baseline, string Status, int PermissionCount, int AssignedUsers);

public sealed record RoleDetail(Guid Id, string Name, string? Description, bool Baseline, string Status, int? SessionTimeoutOverrideMinutes, int RowVersion, IReadOnlyList<string> Permissions);

public sealed record SaveRoleRequest(string Name, string? Description, int? SessionTimeoutOverrideMinutes, IReadOnlyList<string> Permissions, int? RowVersion);

public sealed record PermissionItem(string Key, string Area, string Action, string Description, bool Sensitive);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(ChangePasswordRequest);
}

public sealed record SessionView(Guid Id, string Kind, DateTimeOffset StartedAt, DateTimeOffset LastActivityAt, string? DeviceDescription, string? SourceAddress, bool Current);
