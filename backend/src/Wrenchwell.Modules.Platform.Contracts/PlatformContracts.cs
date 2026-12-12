namespace Wrenchwell.Modules.Platform.Contracts;

// Operator console contracts (PLT-43, PLT-44, PLT-46, PLT-47; A3, A19). The console works on the platform registry only:
// registry fields, lifecycle ledger, counters and limits. No type here carries tenant business content.

/// <summary>Operator roles of platform.operator.operator_role.</summary>
public static class OperatorRoles
{
    public const string ConsoleAdministrator = "console_administrator";
    public const string Support = "support";

    public static readonly string[] All = [ConsoleAdministrator, Support];
}

/// <summary>Organization lifecycle statuses (platform.organization.status).</summary>
public static class TenantStatuses
{
    public const string Provisioning = "provisioning";
    public const string Active = "active";
    public const string Suspended = "suspended";
    public const string Offboarding = "offboarding";
    public const string Offboarded = "offboarded";
}

/// <summary>Endpoint metadata: an operator-console route (operator realm, ww-operator scheme). Role null means any operator.</summary>
public sealed record RequireOperatorAttribute(string? Role = null);

/// <summary>Endpoint metadata: a public operator-console route (sign-in steps). Counted as public by the structural test.</summary>
public sealed record OperatorPublicAttribute;

/// <summary>The acting operator as passed to tenant-side work (the operator's id is kept in the platform action log).</summary>
public sealed record OperatorActor(Guid Id, string Name, Guid RequestId, System.Net.IPAddress? SourceAddress);

// ------------------------------------------------------------------ sign-in

public sealed record OperatorSignInRequest(string? Email, string? Password)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(OperatorSignInRequest);
}

/// <summary>Status: mfa_required, mfa_enrolment_required, signed_in, failed, locked. A session is issued only after a second factor.</summary>
public sealed record OperatorSignInResult(string Status, string? Ticket = null, DateTimeOffset? LockedUntil = null, OperatorSessionIssued? Session = null);

public sealed record OperatorSessionIssued(Guid OperatorId, Guid SessionId, string CookieValue, DateTimeOffset IdleExpiresAt, DateTimeOffset AbsoluteExpiresAt);

public sealed record OperatorMfaVerifyRequest(string? Ticket, string? Code, string? RecoveryCode) { public override string ToString() => "OperatorMfaVerifyRequest { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }

public sealed record OperatorEnrolStartRequest(string? Ticket);

public sealed record OperatorEnrolStart(string EnrolmentId, string ManualKey, string OtpAuthUri, string QrSvg);

public sealed record OperatorEnrolConfirmRequest(string? Ticket, string? EnrolmentId, string? Code);

public sealed record OperatorEnrolResult(IReadOnlyList<string> RecoveryCodes, OperatorSessionIssued Session);

public sealed record OperatorPasswordSetupRequest(string? Password)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(OperatorPasswordSetupRequest);
}

public sealed record OperatorPrincipal(Guid OperatorId, Guid SessionId, string Name, string Email, string Role, DateTimeOffset IdleExpiresAt, DateTimeOffset AbsoluteExpiresAt);

// ------------------------------------------------------------------ operator accounts

public sealed record OperatorListItem(Guid Id, string Name, string Email, string Role, string Status, bool MfaEnrolled, bool PasswordSet);

public sealed record OperatorDetail(Guid Id, string Name, string Email, string Role, string Status, bool MfaEnrolled, bool PasswordSet, bool Bootstrap, int RowVersion);

public sealed record SaveOperatorRequest(string? Name, string? Email, string? Role, int? RowVersion);

/// <summary>The one-time setup path is returned once, at creation (D27: email may not be configured yet).</summary>
public sealed record OperatorCreated(Guid Id, string SetupPath, DateTimeOffset SetupExpiresAt);

public sealed record OperatorReasonRequest(string? Reason);

// ------------------------------------------------------------------ tenants

public sealed record TenantListItem(Guid Id, string Name, string Code, string Status, long? Users, long? Sites, long? StorageBytes, DateTimeOffset? CountsMeasuredAt);

public sealed record TenantDetail(
    Guid Id, string Name, string Code, string Status, string DefaultTimeZone, string DeploymentMode, string? TemplateName, int? TemplateVersion,
    DateTimeOffset CreatedAt, int RowVersion, OffboardingState? Offboarding);

/// <summary>Where an offboarding stands (PLT-47): derived from the lifecycle ledger and the operator action log.</summary>
public sealed record OffboardingState(
    DateTimeOffset StartedAt, Guid? ExportManifestId, string? ExportStatus, DateTimeOffset? ExportCompletedAt, DateTimeOffset? ExportDeliveredAt,
    string? Decision, DateTimeOffset? DecidedAt, bool CanChooseKeepOrPurge, bool CanMarkOffboarded);

public sealed record TenantUsage(IReadOnlyList<UsageCounterView> Counters);

public sealed record UsageCounterView(string Metric, long Value, DateTimeOffset MeasuredAt);

public sealed record TenantLimitView(string LimitKind, decimal? LimitValue, string? Unit, decimal? WarningThreshold, DateOnly? EffectiveFrom, long? CurrentUse, bool? Breached, int? RowVersion);

public sealed record SetTenantLimitRequest(string? LimitKind, decimal? LimitValue, string? Unit, decimal? WarningThreshold);

public sealed record LifecycleEventView(Guid Id, string EventKind, DateTimeOffset OccurredAt, string OperatorName, string? Reason, Guid? ExportManifestId, Guid? PurgeRecordId);

public sealed record SupportGrantView(Guid Id, string OperatorName, DateTimeOffset StartsAt, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt, string Reason, string Status);

public sealed record TenantActionRequest(string? Reason, int? RowVersion);

public sealed record ProvisionTenantRequest(Guid? TemplateId, string? Name, string? Code, string? DefaultTimeZone, string? FirstAdminEmail, string? FirstAdminName);

/// <summary>The first administrator's one-time accept path is shown once (D27); it is never stored in clear.</summary>
public sealed record ProvisionTenantResult(Guid OrganizationId, string Status, string? FirstAdminAcceptPath, DateTimeOffset? FirstAdminInvitationExpiresAt);

public sealed record RecordExportDeliveryRequest(Guid? ExportManifestId, string? DeliveredTo, int? RowVersion);

public sealed record KeepOrPurgeRequest(string? Decision, string? Reason, int? RowVersion);

public sealed record KeepOrPurgeResult(string Decision, IReadOnlyList<TenantPurgeOutcome> Purges);

// ------------------------------------------------------------------ templates

public sealed record TemplateListItem(Guid Id, string Name, int Version, bool Active, DateTimeOffset UpdatedAt, string Kind = "production"); // Run 6 K329: production | sandbox (the sandbox picker shows sandbox templates only)

public sealed record TemplateDetail(
    Guid Id, string Name, int Version, bool Active, string DefaultConfig, string? DefaultPackSwitches, string DefaultRoles, string? FirstAdminInvitation,
    int RowVersion, bool IsLatest, string Kind = "production");

public sealed record SaveTemplateRequest(string? Name, string? DefaultConfig, string? DefaultPackSwitches, string? DefaultRoles, string? FirstAdminInvitation, int? RowVersion, string? Kind = null);

/// <summary>The validated template content handed to tenant-side provisioning (known keys only).</summary>
public sealed record TemplateContent(
    string TemplateName, int TemplateVersion, IReadOnlyDictionary<string, object?> Config, IReadOnlyDictionary<string, string> PackSwitches,
    IReadOnlyList<string> Roles, string? InvitationSubject, string? InvitationMessage, string Kind = "production");

// ------------------------------------------------------------------ operations register

public sealed record OpsRegisterItem(
    Guid Id, string Kind, string Scope, string? OrganizationName, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Outcome,
    string PerformedBy, string? Note, string? Checksum);

public sealed record OpsRegisterPage(IReadOnlyList<OpsRegisterItem> Items, DateTimeOffset? LastPassedRestoreTest);

// ------------------------------------------------------------------ tenant-side effects

public sealed record TenantProvisionOutcome(string? FirstAdminAcceptPath, DateTimeOffset? FirstAdminInvitationExpiresAt, bool InvitationAlreadyIssued);

/// <summary>Status of a complete organization export: metadata only, never contents (PLT-46 hook, PLT-47 AC1).</summary>
public sealed record TenantExportStatus(Guid ManifestId, string JobStatus, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt, int? FileCount, string? DeliveredTo);

/// <summary>One purge run under the organization's context: the purge record reference and numbers, no business content.</summary>
public sealed record TenantPurgeOutcome(Guid PurgeRecordId, string RecordType, long RecordsPurged, int RuleVersion, string ManifestHash, DateTimeOffset ExecutedAt);

/// <summary>
/// Work the operator console causes inside an organization. Implemented by the composition root with the application
/// role (ww_app) under that organization's tenant scope (IUnitOfWork); the operator console itself never holds a
/// connection that can read tenant tables (PDM Decision 2). Returns numbers, statuses and references only.
/// </summary>
public interface ITenantSideEffects
{
    /// <summary>Baseline (roles, configuration, chain head), template configuration and pack switches, first administrator invitation. Idempotent.</summary>
    Task<TenantProvisionOutcome> ProvisionAsync(Guid orgId, string organizationName, string firstAdminEmail, string firstAdminName, TemplateContent template, OperatorActor by, CancellationToken ct = default);

    /// <summary>Writes the organization-side audit event for a lifecycle change; ends open sessions when asked.</summary>
    Task RecordLifecycleAsync(Guid orgId, string action, string? reason, bool endSessions, OperatorActor by, CancellationToken ct = default);

    /// <summary>Recounts users, sites, assets and stored file bytes into platform.tenant_usage_counter.</summary>
    Task RefreshUsageAsync(Guid orgId, CancellationToken ct = default);

    /// <summary>Requests the complete organization export (ExportService tenant_full) and runs the queued job now.</summary>
    Task<TenantExportStatus> RequestExportAsync(Guid orgId, OperatorActor by, CancellationToken ct = default);

    Task<TenantExportStatus?> ExportStatusAsync(Guid orgId, Guid manifestId, CancellationToken ct = default);

    /// <summary>Records delivered_to on the organization's export manifest and audits it.</summary>
    Task<TenantExportStatus> RecordExportDeliveryAsync(Guid orgId, Guid manifestId, string deliveredTo, OperatorActor by, CancellationToken ct = default);

    /// <summary>Runs the organization's approved purge policies (retention engine: held and in-retention records are refused).</summary>
    Task<IReadOnlyList<TenantPurgeOutcome>> PurgeAsync(Guid orgId, OperatorActor by, CancellationToken ct = default);

    /// <summary>
    /// Run 6 R4a (PLT-32 rule 2): writes the fixed synthetic set of a new sandbox through product services in its own scope (reads nothing
    /// from any other organization) and audits <paramref name="action"/> (reporting.sandbox.created or .reset) in the sandbox's chain.
    /// </summary>
    Task<SandboxSeedOutcome> SeedSandboxAsync(Guid orgId, string action, string? reason, Guid? replacesOrgId, OperatorActor by, CancellationToken ct = default);
}
