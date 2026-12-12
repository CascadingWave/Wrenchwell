namespace Wrenchwell.Modules.Identity.Contracts;

// ---------- PLT-20 service accounts and API keys ----------

public sealed record ServiceAccountListItem(Guid Id, string Name, Guid OwnerUserId, string OwnerName, bool OwnerActive, string Status, IReadOnlyList<string> Scopes, int ActiveKeys);

public sealed record ApiKeyView(Guid Id, string Label, string KeyPrefix, IReadOnlyList<string> Scopes, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt,
    DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt, string? RevokeReason, string Status);

public sealed record ServiceAccountDetail(Guid Id, string Name, string? Purpose, Guid OwnerUserId, string OwnerName, bool OwnerActive, string Status,
    IReadOnlyList<string> Scopes, int RowVersion, IReadOnlyList<ApiKeyView> Keys, IReadOnlyList<string> AvailableScopes, int MaxKeyLifetimeDays);

public sealed record SaveServiceAccount(string? Name, string? Purpose, Guid? OwnerUserId, IReadOnlyList<string>? Scopes, int? RowVersion);

public sealed record CreateApiKey(string? Label, IReadOnlyList<string>? Scopes, DateOnly? ExpiresOn);

/// <summary>The only time the key value leaves the server (PLT-20 AC4): the response to its creation.</summary>
public sealed record ApiKeyCreated(Guid Id, string Key, string KeyPrefix, IReadOnlyList<string> Scopes, DateTimeOffset ExpiresAt);

public sealed record ReasonRequest(string? Reason);

/// <summary>A validated API key: the organization, the service account acting and the permission keys it may use.</summary>
public sealed record ApiKeyPrincipal(Guid OrgId, Guid ServiceAccountId, string Name, Guid KeyId, IReadOnlyList<string> Scopes);

/// <summary>Why a key was refused (the response stays a generic 401; the reason is audited, never the key).</summary>
public sealed record ApiKeyCheck(ApiKeyPrincipal? Principal, string? RefusedReason);

public interface IApiKeyValidator
{
    /// <summary>Validates the key value from the request header and audits the use (or the refusal) in its own unit of work.</summary>
    Task<ApiKeyCheck> ValidateAsync(string key, string method, string route, System.Net.IPAddress? source, CancellationToken ct = default);
}

public static class ApiKeyHeader
{
    /// <summary>PLT-20 AC5 / PLT-21 AC4: keys travel only in this header; a key-like query parameter is refused.</summary>
    public const string Name = "X-Api-Key";

    public const string Prefix = "wwk_";

    /// <summary>
    /// Run 6 R4a (PLT-32 rule 6, D19): keys issued in a sandbox organization carry this prefix (the digest's wws_; the entry's wwt_ is the
    /// same rule under another name); production keeps <see cref="Prefix"/>. A key whose prefix kind differs from its organization's
    /// org_kind is refused 401 (audited key_kind_mismatch).
    /// </summary>
    public const string SandboxPrefix = "wws_";

    public static readonly IReadOnlyList<string> Prefixes = [Prefix, SandboxPrefix];

    /// <summary>The prefix of an organization kind (production or sandbox).</summary>
    public static string PrefixOf(string orgKind) => orgKind == "sandbox" ? SandboxPrefix : Prefix;

    /// <summary>The organization kind a key prefix claims (null when it is not a key prefix).</summary>
    public static string? KindOf(string keyPart) =>
        keyPart.StartsWith(Prefix, StringComparison.Ordinal) ? "production" : keyPart.StartsWith(SandboxPrefix, StringComparison.Ordinal) ? "sandbox" : null;
}

// ---------- PLT-18 qualifications and teams ----------

/// <summary>Run 12 R4b (F808): <see cref="MaxValidityMonths"/> and <see cref="MaxValidityCitation"/> are the type's evaluation cap and its source (pack data; null when uncapped).</summary>
public sealed record QualificationTypeView(Guid Id, string Name, string? IssuerGuidance, bool RequiresExpiry, bool RequiresEvidence, string Status, int InUse, int RowVersion,
    int? MaxValidityMonths = null, string? MaxValidityCitation = null);

public sealed record SaveQualificationType(string? Name, string? IssuerGuidance, bool RequiresExpiry, bool RequiresEvidence, int? RowVersion);

/// <summary>Computed status (PLT-18 AC2): valid, expiring (within the window), expired, revoked. Never stored as expiring.</summary>
public sealed record QualificationView(Guid Id, Guid UserId, Guid QualificationTypeId, string TypeName, string? CertificateNumber, string? Issuer,
    DateOnly? IssuedOn, DateOnly? ExpiresOn, string? VerifiedByName, DateOnly? VerifiedOn, string Status, int? DaysToExpiry, int RowVersion,
    EvidenceFileView? EvidenceFile = null, string? ScopeKind = null, Guid? ScopeRefId = null, int? ScopeRevision = null, string? RoleCode = null,
    System.Text.Json.JsonElement? Basis = null, System.Text.Json.JsonElement? Attestations = null, Guid? AssessorUserId = null, string? AssessorName = null, DateOnly? EndedOn = null,
    int? RetrainingForRevision = null, string? ScopeRefName = null,
    DateOnly? EvaluatedOn = null); // Run 12 R4b (F808): the stored evaluation date (the form prefills it)

/// <summary>C-03 (PLT-18): the evidence file linked to a qualification (never its content). Files are not scanned for malware.</summary>
public sealed record EvidenceFileView(Guid Id, string Name, long SizeBytes, DateTimeOffset UploadedAt);

/// <summary>C-03: remove the evidence link (the stored file stays).</summary>
public sealed record EvidenceRemoveRequest(int? RowVersion);

/// <summary>Run 9 R4 (PEN-29, D13): the optional scope, role, basis, attestations, assessor and ended date (all null keeps a type-level qualification).</summary>
public sealed record SaveQualification(Guid? QualificationTypeId, string? CertificateNumber, string? Issuer, DateOnly? IssuedOn, DateOnly? ExpiresOn, bool Verified, int? RowVersion,
    string? ScopeKind = null, Guid? ScopeRefId = null, int? ScopeRevision = null, string? RoleCode = null, System.Text.Json.JsonElement? Basis = null,
    IReadOnlyList<AttestationTick>? Attestations = null, Guid? AssessorUserId = null, DateOnly? EndedOn = null)
{
    // Run 12 R4 (SAF-36): the evaluation date the type's cap counts from.
    // Run 12 R4b (F808): an init property, not a constructor parameter, so an edit that leaves the evaluatedOn key OUT is told apart from one that
    // sends null (System.Text.Json calls the init accessor only for a key present in the body): absent keeps the stored date; an explicit null under
    // a capped type is 422 evaluated_on_required. The presence flag is never serialized.
    private readonly DateOnly? evaluatedOn;

    public DateOnly? EvaluatedOn
    {
        get => evaluatedOn;
        init
        {
            evaluatedOn = value;
            EvaluatedOnSent = true;
        }
    }

    /// <summary>Run 12 R4b (F808): true when the body carried the evaluatedOn key (null included).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool EvaluatedOnSent { get; private init; }
}

public sealed record QualificationHistoryRow(DateTimeOffset At, string Action, string ActorName, string? OldValue, string? NewValue, string? Reason);

/// <summary>The assignment hook result (PLT-18 AC3): warnings only, never a block.</summary>
public sealed record QualificationWarning(Guid UserId, Guid? QualificationId, string TypeName, string Status, DateOnly? ExpiresOn, string Message);

/// <summary>
/// The assignment hook (D6, PLT-18 AC3) that work assignment (WOM-11, S2) calls: it returns warnings for expired or
/// expiring qualifications and never blocks; an override of a warning is logged with its reason.
/// </summary>
public interface IQualificationCheck
{
    Task<IReadOnlyList<QualificationWarning>> CheckAssignmentAsync(Guid userId, IReadOnlyCollection<Guid>? requiredTypeIds = null, CancellationToken ct = default);

    Task RecordOverrideAsync(Guid userId, string subjectType, Guid subjectId, IReadOnlyList<QualificationWarning> warnings, string reason, CancellationToken ct = default);

    /// <summary>Run 14 R6 (REF-61, REF-62): one warning per unsatisfied any-of group (status group_suspended, group_expired, group_revoked or group_missing), never a block.</summary>
    Task<IReadOnlyList<QualificationWarning>> CheckGroupsAsync(Guid userId, IReadOnlyList<RequirementGroup> groups, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<QualificationWarning>>([]);
}

public sealed record TeamListItem(Guid Id, string Name, string? Description, Guid? SiteId, string? SiteName, string Status, int Members, int Roles, int IpRanges);

public sealed record TeamMemberView(Guid Id, Guid UserId, string FullName, DateOnly JoinedOn, DateOnly? LeftOn);

public sealed record TeamRoleView(Guid Id, Guid RoleId, string RoleName, bool AllSites, IReadOnlyList<Guid> SiteIds, DateTimeOffset EffectiveFrom, DateTimeOffset? EffectiveTo, string GrantReason);

public sealed record IpRangeView(Guid Id, string AppliesTo, Guid? UserId, Guid? TeamId, string Range, string? Description, bool Active, string AddedByName, DateTimeOffset AddedAt);

public sealed record TeamDetail(Guid Id, string Name, string? Description, Guid? SiteId, string Status, int RowVersion, IReadOnlyList<TeamMemberView> Members,
    IReadOnlyList<TeamRoleView> Roles, IReadOnlyList<IpRangeView> IpRanges);

public sealed record SaveTeam(string? Name, string? Description, Guid? SiteId, int? RowVersion);

public sealed record AddTeamMember(Guid? UserId);

public sealed record AssignTeamRole(Guid? RoleId, bool AllSites, IReadOnlyList<Guid>? SiteIds, string? Reason);

/// <summary>
/// An address range for a person or a team (PLT-19 AC3/AC4). ConfirmOwnLockout acknowledges the warning that the range
/// would refuse the saving administrator's own current address (AC6).
/// </summary>
public sealed record AddIpRange(string? Range, string? Description, bool ConfirmOwnLockout = false);

// ---------- PLT-17 delegation ----------

/// <summary>Scope of a delegation: the approval areas and the sites it covers (never wider than the delegator's own rights).</summary>
public sealed record DelegationScope(IReadOnlyList<string> Areas, bool AllSites, IReadOnlyList<Guid> SiteIds);

public sealed record DelegationView(Guid Id, Guid DelegatorId, string DelegatorName, Guid DelegateId, string DelegateName, DateOnly StartsOn, DateOnly EndsOn,
    DelegationScope Scope, string? Reason, DateTimeOffset? RevokedAt, string Status, DateTimeOffset CreatedAt);

public sealed record CreateDelegation(Guid? DelegatorId, Guid? DelegateId, DateOnly? StartsOn, DateOnly? EndsOn, IReadOnlyList<string>? Areas, bool AllSites, IReadOnlyList<Guid>? SiteIds, string? Reason);

public sealed record DelegationOptions(IReadOnlyList<string> ApprovalAreas, IReadOnlyList<DelegationPerson> People, bool CanDelegateForOthers);

public sealed record DelegationPerson(Guid Id, string FullName);

// ---------- PLT-21 password reset by email ----------

public sealed record PasswordResetRequestBody(string? Organization, string? Email);

public sealed record PasswordResetCompleteBody(string? Password)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(PasswordResetCompleteBody);
}

public sealed record PasswordResetPeek(string OrganizationName, DateTimeOffset ExpiresAt, int PasswordMinLength);
