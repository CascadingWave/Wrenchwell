using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity.Contracts;

/// <summary>
/// Run 15 R3 (REC-31, spec Pack D R3 4.1): the pure core of the credential block. must_change blocks in every mode; an aged password blocks unless
/// the periodic credential review mode is on (the control is then the access review, REC-35); nothing set: null (may sign in and sign).
/// </summary>
public static class CredentialState
{
    public const string MustChange = "must_change";
    public const string Expired = "expired";

    public static string? Decide(bool mustChange, bool aged, bool periodicReview) => mustChange ? MustChange : aged && !periodicReview ? Expired : null;
}

/// <summary>
/// Run 15 R3 (REC-34, PD12; spec Pack D R3 4.3): the periodic authenticator check dates. The interval and the grace days are pack setting values
/// (F1649); an interval of 0 is "not set" (never due).
/// </summary>
public static class CredentialCheckRules
{
    /// <summary>A person with no earlier check is due; after one, due again once the interval has passed since its request day.</summary>
    [RuleGoverned]
    public static bool IsDue(DateOnly? lastRequestedOn, DateOnly today, int intervalDays) =>
        intervalDays > 0 && (lastRequestedOn is not { } last || today.DayNumber - last.DayNumber >= intervalDays);

    /// <summary>The due date of a new check: business today plus the grace days.</summary>
    [RuleGoverned]
    public static DateOnly DueOn(DateOnly today, int graceDays) => today.AddDays(graceDays);

    /// <summary>A pending check lapses after its due date.</summary>
    [RuleGoverned]
    public static bool IsLapsed(DateOnly dueOn, DateOnly today) => today > dueOn;
}

/// <summary>Run 15 R3 (REC-31 to REC-35; spec Pack D R3 6): the three-segment events of the round's identity controls.</summary>
public static class CredentialR3Events
{
    public const string Recalled = "identity.credential.recalled";
    public const string Deauthorized = "identity.credential.deauthorized";
    public const string LockSet = "identity.signinglock.set";
    public const string LockCleared = "identity.signinglock.cleared";
    public const string CheckRequested = "identity.credentialcheck.requested";
    public const string CheckPassed = "identity.credentialcheck.passed";
    public const string CheckFailed = "identity.credentialcheck.failed";
    public const string CheckLapsed = "identity.credentialcheck.lapsed";
    public const string CheckNotTestable = "identity.credentialcheck.not_testable";
    public const string CheckAttemptFailed = "identity.credentialcheck.attempt_failed";
    public const string ReviewStarted = "records.accessreview.started";

    public const string LockEntity = "signing_lock";
    public const string CheckEntity = "credential_check";
}

/// <summary>Run 15 R3 (spec Pack D R3 3.3): the notice types of the round (system-seed.json; signature.disabled is the one emergency type).</summary>
public static class CredentialR3Notices
{
    public const string SignatureDisabled = "signature.disabled";
    public const string Recalled = "credential.recalled";
    public const string CheckDue = "credential.check_due";
    public const string CheckLapsed = "credential.check_lapsed";
    public const string ReviewDue = "access_review.due";
}

/// <summary>Run 15 R3 (REC-33, REC-34): the named refusals of the round.</summary>
public static class CredentialR3Codes
{
    public const string SigningDisabled = "signature_disabled_pending_reset";
    public const string SigningDisabledText = "Your signing is disabled after repeated failed attempts. An administrator must apply a signing unlock decided by a second administrator.";
    public const string NoOpenLock = "signing_lock_not_open";
    public const string FactorNotOfTarget = "credential_factor_not_of_target";
    public const string CheckThrottled = "credential_check_throttled";
    public const string NoOpenCheck = "credential_check_not_open";
    public const string ReviewTooLarge = "review_too_large";
    public const string ReviewNotSet = "access_review_not_set";
}

/// <summary>
/// Run 15 R3 (F1649): the credential and access review policy values are protected regulated_records pack settings (platform.security_defaults is
/// platform-only and its organization versions are ignored), drafted by one administrator and approved by another on the F1605 routes.
/// </summary>
public static class CredentialPolicyKeys
{
    public const string Periodic = "regulated_records.credential_review_periodic";
    public const string CheckInterval = "regulated_records.credential_check_interval_days";
    public const string CheckGrace = "regulated_records.credential_check_grace_days";
    public const string ReviewInterval = "regulated_records.access_review_interval_days";
}

/// <summary>GET /signing-locks and /signing-locks/{id} (users.administer): ids, counts and times only.</summary>
public sealed record SigningLockView(Guid Id, Guid UserId, string? UserName, DateTimeOffset LockedAt, int Failures, int WindowMinutes, string RecordType, Guid? RecordId, Guid? SiteId,
    DateTimeOffset? ClearedAt, Guid? ClearedBy, Guid? ClearedByRequestId)
{
    /// <summary>The record of the attempt that crossed the count (record type and title, or the work order number).</summary>
    public string? RecordLabel { get; init; }
}

/// <summary>GET /account/signing-status: the caller's own signing state.</summary>
public sealed record SigningStatusView(bool Disabled, DateTimeOffset? Since, Guid? LockId);

/// <summary>A credential check (never a code or a secret).</summary>
public sealed record CredentialCheckView(Guid? Id, Guid? UserId, string? UserName, string? Kind, DateOnly? DueOn, DateTimeOffset? RequestedAt, DateTimeOffset? CheckedAt, string? Result,
    string? ReasonCode);

/// <summary>POST /account/credential-check: the code of the caller's authenticator app (the open check, or the one named).</summary>
public sealed record CompleteCredentialCheck(Guid? CheckId, string? Code);

/// <summary>GET /access-reviews/due.</summary>
public sealed record AccessReviewDueView(DateOnly? DueOn, string State, DateTimeOffset? LastClosedAt, Guid? OpenReviewId);

/// <summary>POST /access-reviews: the access review record of the due cycle (the same id on a replay or a second administrator's start).</summary>
public sealed record AccessReviewStartedView(Guid Id, DateOnly DueOn, bool Created, int HoldersCount);

/// <summary>Run 15 R3 (REC-35): the access review start, a person-only regulated act (an automation rule or a job is refused 403).</summary>
public sealed record StartAccessReview;
