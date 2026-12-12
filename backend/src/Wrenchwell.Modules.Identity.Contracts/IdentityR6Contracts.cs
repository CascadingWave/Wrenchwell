namespace Wrenchwell.Modules.Identity.Contracts;

/// <summary>Run 14 R6 (REF-59 to REF-63; Functional Spec Refrigerant R6 section 7): the three-segment events of the certification chain.</summary>
public static class IdentityR6Events
{
    /// <summary>A qualification suspended (old and new status, effective_on, reason, history_id), same transaction as its history row.</summary>
    public const string QualificationSuspended = "identity.qualification.suspended";

    /// <summary>A suspended qualification reinstated (same payload shape).</summary>
    public const string QualificationReinstated = "identity.qualification.reinstated";

    /// <summary>A non-person actor (rule, import, sync, API key, AI) refused on a person-only qualification act, in its own unit.</summary>
    public const string QualificationRefused = "identity.qualification.refused";
}

/// <summary>
/// Run 14 R6 (spec 2.5, risk 1; review R6-1): THE holding rule for every module that reads app.qualification (Identity's QualificationStatus
/// delegates here). A database query filters on <see cref="NotWithdrawn"/> (never "not revoked"), so a suspended qualification is never held.
/// </summary>
public static class QualificationHolding
{
    public const string Valid = "valid";
    public const string Expiring = "expiring";
    public const string Expired = "expired";
    public const string Revoked = "revoked";
    public const string Suspended = "suspended";

    /// <summary>The stored statuses that may still be held (the dates decide).</summary>
    public static readonly string[] NotWithdrawn = [Valid, Expired];

    /// <summary>The stored statuses a qualification can still leave (every one but the terminal revoked).</summary>
    public static readonly string[] NotTerminal = [Valid, Expired, Suspended];

    /// <summary>Held only when valid (or expiring, computed), not ended by <paramref name="onDate"/> and not expired before it.</summary>
    public static bool Holds(string status, DateOnly? endedOn, DateOnly? expiresOn, DateOnly onDate) =>
        status is Valid or Expiring && Wrenchwell.SharedKernel.QualificationEndedRule.IsCurrentOn(endedOn, onDate) && (expiresOn is null || expiresOn >= onDate); // Run 16 R3 (FX16-2): the one rule
}

/// <summary>Run 14 R6: refusal codes of the certification chain.</summary>
public static class IdentityR6Codes
{
    /// <summary>409: suspend of a qualification that is not valid, reinstate of one that is not suspended (M246 transitions).</summary>
    public const string StatusConflict = "qualification_status_conflict";

    /// <summary>422 (K4): ended_on outside [issued_on, today in the holder's site zone plus one day].</summary>
    public const string EndedOutOfRange = "ended_on_out_of_range";

    /// <summary>422 (F1452): an effective date after the holder's site-local today.</summary>
    public const string EffectiveInFuture = "effective_on_in_future";

    /// <summary>422: an effective date before the latest status history row of the qualification.</summary>
    public const string EffectiveBeforeHistory = "effective_on_before_history";

    /// <summary>422: a status change reason outside 10 to 500 characters.</summary>
    public const string ReasonInvalid = "qualification_reason_invalid";
}

/// <summary>Run 14 R6 (spec 6): the body of POST /qualifications/{id}/suspend and /reinstate (effectiveOn defaults to the holder's site-local today).</summary>
public sealed record QualificationStatusChange(DateOnly? EffectiveOn, string? Reason);

/// <summary>
/// Run 14 R6 (spec 2.2, 6): a row of GET /qualifications/{id}/status-history, oldest first. <see cref="EnteredLater"/> marks a row recorded
/// after its effective day (back-dated); <see cref="Reconstructed"/> marks a backfilled row (M249: history before R6 is reconstructed, Q-R6-3).
/// </summary>
public sealed record QualificationStatusHistoryView(Guid Id, string ChangeKind, string Status, string? CertificateNumber, string? Issuer, DateOnly? IssuedOn,
    DateOnly? ExpiresOn, DateOnly EffectiveOn, DateTimeOffset RecordedAt, Guid? RecordedBy, string? RecordedByName, string? Reason, bool EnteredLater, bool Reconstructed);

/// <summary>
/// Run 14 R6 (REF-61, REF-62; spec 5): an any-of requirement group: satisfied when any member type is held on the day; otherwise one warning
/// with status group_suspended, group_expired, group_revoked or group_missing (that precedence; the work order code is qualification_ + status).
/// </summary>
public sealed record RequirementGroup(string Code, IReadOnlyList<Guid> MemberTypeIds, IReadOnlyList<string> MemberNames, string Enforcement = "warn");

/// <summary>Run 14 R6: the group warning statuses (the assignment warning code is "qualification_" + status).</summary>
public static class RequirementGroupStatuses
{
    public const string Suspended = "group_suspended";
    public const string Expired = "group_expired";
    public const string Revoked = "group_revoked";
    public const string Missing = "group_missing";
}

/// <summary>
/// Run 14 R6 (REF-60, REF-62, REF-63; spec 2.6): THE one certification stamper of every record kind (pack records through the prefill source,
/// pack-own tables through their posting services). Never blocks and never throws for a qualification state: a person unknown to the
/// organization is the unknown 404 (NotFoundException "User"); any other failure answers basis unavailable with flag stamp_unavailable.
/// </summary>
public interface ICertificationStamper
{
    Task<CertificationStamp> StampAsync(CertificationStampRequest request, CancellationToken ct = default);
}

/// <summary>
/// The stamp request. <see cref="PerformerUserId"/> null = an external performer (contractor). The as-at date is <see cref="AsOfDate"/> when
/// given (a record's date field), else the site-local date of <see cref="OccurredAt"/> at <see cref="SiteId"/>. <see cref="AssetId"/> feeds the
/// type match (its live pack flags' asset_flag requirement rows).
/// </summary>
public sealed record CertificationStampRequest(Guid? PerformerUserId, Guid? SupervisorUserId, DateTimeOffset OccurredAt, Guid SiteId, string RecordKind,
    string? RecordTypeCode = null, Guid? AssetId = null, DateOnly? AsOfDate = null, string? PackCode = null); // R6 fix-delta: a module that owns its pack names it (a cylinder event has no record type or appliance)

/// <summary>
/// The stamp. <see cref="Json"/> is the canonical stamp (fixed key order: v, as_of, basis, role, performer, supervisor, flags, stamped_at);
/// <see cref="SupervisorJson"/> is the stamp's supervisor object alone (null when none was named); <see cref="Flags"/> the closed flag list;
/// <see cref="Warnings"/> the same facts as user text for a save answer (stampWarnings).
/// </summary>
public sealed record CertificationStamp(int Version, DateOnly AsOfDate, string Basis, string Role, Guid? PerformerUserId, string? PerformerName, Guid? SupervisorUserId,
    IReadOnlyList<string> Flags, IReadOnlyList<CertificationStampWarning> Warnings, string Json, string? SupervisorJson);

public sealed record CertificationStampWarning(string Code, string Message, Guid? UserId);

/// <summary>
/// Run 14 R6 (REF-59-AC3, spec 6 and 9): the person-picker badge, read live (today): state certified, apprentice, suspended, expired, revoked or
/// none (the same rules as the stamp), the names of the types held today; never a certificate number.
/// </summary>
public sealed record PersonCertification(string State, IReadOnlyList<string> Types, DateOnly AsOf);

/// <summary>Run 14 R6: the badge states.</summary>
public static class PersonCertificationStates
{
    public const string Certified = "certified";
    public const string Apprentice = "apprentice";
    public const string Suspended = "suspended";
    public const string Expired = "expired";
    public const string Revoked = "revoked";
    public const string None = "none";
}

/// <summary>Run 14 R6: the badge of each person (absent: not a person of the organization).</summary>
public interface IPersonCertificationReader
{
    Task<IReadOnlyDictionary<Guid, PersonCertification>> ForUsersAsync(IReadOnlyCollection<Guid> userIds, Guid? siteId, CancellationToken ct = default);
}

/// <summary>Run 14 R6 (spec 2.6): the closed lists of the stamp.</summary>
public static class CertificationStampValues
{
    public const int Version = 1;

    public const string BasisHistory = "history";
    public const string BasisCurrent = "current";
    public const string BasisUnavailable = "unavailable";

    public const string RoleCertified = "certified";
    public const string RoleApprentice = "apprentice";
    public const string RoleNone = "none";
    public const string RoleExternal = "external";

    public const string FlagNoCertification = "no_certification";
    public const string FlagSuspended = "certification_suspended";
    public const string FlagRevoked = "certification_revoked";
    public const string FlagExpired = "certification_expired";
    public const string FlagTypeMismatch = "type_mismatch";
    public const string FlagApprenticeNoSupervisor = "apprentice_no_supervisor";
    public const string FlagSupervisorNotCertified = "supervisor_not_certified";
    public const string FlagSupervisorIsPerformer = "supervisor_is_performer";
    public const string FlagExternal = "performer_external";
    public const string FlagUnavailable = "stamp_unavailable";
    public const string FlagBasisCurrent = "stamp_basis_current";

    /// <summary>Review R6-2 (conservative): the record's pack names no certification requirement, so no type is taken as certified.</summary>
    public const string FlagScopeUnknown = "certification_scope_unknown";

    public static readonly string[] Flags =
    [
        FlagNoCertification, FlagSuspended, FlagRevoked, FlagExpired, FlagTypeMismatch, FlagApprenticeNoSupervisor, FlagSupervisorNotCertified, FlagSupervisorIsPerformer,
        FlagExternal, FlagUnavailable, FlagBasisCurrent, FlagScopeUnknown,
    ];

    /// <summary>Cert statuses in a stamp.</summary>
    public const string CertActive = "active";
    public const string CertSuspended = "suspended";
    public const string CertRevoked = "revoked";
    public const string CertExpired = "expired";

    /// <summary>
    /// The pack content key on a qualification_requirements item's qualification_type that names its role in a stamp: "apprentice" (held
    /// alone, the performer is an apprentice and needs a supervisor). Pack data, never a type name in code.
    /// </summary>
    public const string StampRoleKey = "stamp_role";
}
