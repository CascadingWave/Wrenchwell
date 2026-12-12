namespace Wrenchwell.Modules.Audit.Contracts;

/// <summary>
/// One audit entry (PLT-22). Old and new values are plain objects serialized to JSON; callers never pass secrets
/// (passwords, tokens, keys, PINs) - the writer also strips any property whose name marks it as secret.
/// </summary>
public sealed record AuditEntry(
    string Action,
    string EntityType,
    Guid EntityId,
    object? OldValue = null,
    object? NewValue = null,
    string? Reason = null,
    Guid? SiteId = null,
    string? FieldName = null,
    AuditSignatureFields? Signature = null);

/// <summary>
/// R1+R2 review fix (item 7): the one allow-list of the sources audit.audit_event accepts (audit_event_source_check), shared by every writer that
/// copies an actor into its own unit (the refusal audit, the records and work-order side effects, the calculation refusals); anything else is
/// written as <see cref="Fallback"/>.
/// </summary>
public static class AuditSources
{
    public const string Fallback = "job";

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(["ui", "api", "import_batch", "migration", "job", "public"], StringComparer.Ordinal);

    public static bool IsAllowed(string? source) => source is not null && Allowed.Contains(source);

    /// <summary>The source as written: itself when allowed, else <see cref="Fallback"/>.</summary>
    public static string Of(string? source) => IsAllowed(source) ? source! : Fallback;
}

/// <summary>
/// Run 9 R3 (PEN-19-AC6, spec 4 "AuditEntry gets optional signature fields"): the sig_* columns of a signature event (signer id, meaning, time,
/// record-version hash). Null leaves the columns null, so every earlier row hashes exactly as before.
/// </summary>
public sealed record AuditSignatureFields(Guid SignerId, string Meaning, DateTimeOffset SignedAt, byte[] RecordVersionHash);

/// <summary>
/// The append-only audit service every module writes through. Writes in the caller's tenant transaction: if the audit
/// insert fails, the business change rolls back (PDM section 6).
/// </summary>
public interface IAuditWriter
{
    Task<AuditRef> WriteAsync(AuditEntry entry, CancellationToken ct = default);
}

/// <summary>
/// Run 9 R4 (PEN-30-AC4, PEN-39-AC2, PEN-40-AC4): one audit row written in a unit of its own, for a refusal the caller is about to answer (the
/// caller's own transaction rolls back with the refusal). The actor of the caller is copied; a failure to write it is swallowed, so it never
/// replaces the refusal. Never used for a change that happens: those write through <see cref="IAuditWriter"/> in the caller's transaction.
/// </summary>
public interface IRefusalAudit
{
    Task WriteAsync(AuditEntry entry, CancellationToken ct = default);

    /// <summary>
    /// Run 13 R5 (FLT-54-AC6): the refusal row in its own unit, like <see cref="WriteAsync"/>, but a failed insert fails the caller (the refusal
    /// is never answered without its row).
    /// </summary>
    Task WriteRequiredAsync(AuditEntry entry, CancellationToken ct = default);
}

/// <summary>The written event: id, server time (partition key) and per-organization sequence.</summary>
public sealed record AuditRef(Guid Id, DateTimeOffset OccurredAt, long Seq);

/// <summary>Security event actions reported on the security events screen (PLT-26).</summary>
public static class SecurityActions
{
    public const string SignIn = "security.sign_in";
    public const string SignInFailed = "security.sign_in_failed";
    public const string SignOut = "security.sign_out";
    public const string Lockout = "security.lockout";
    public const string MfaEnrolled = "security.mfa_enrolled";
    public const string MfaFailed = "security.mfa_failed";
    public const string MfaReset = "security.mfa_reset";
    public const string RecoveryCodeUsed = "security.recovery_code_used";
    public const string PasswordChanged = "security.password_changed";
    public const string PasswordResetRequested = "security.password_reset_requested";
    public const string AccessDenied = "security.access_denied";
    public const string SessionRevoked = "security.session_revoked";
    public const string ApiKeyUsed = "security.api_key_used";
    public const string BadgeSignIn = "security.badge_sign_in";

    /// <summary>PLT-23 AC1: a delete request refused by the retention rules (screen, API, import replace, cascade or database guard).</summary>
    public const string DeleteDenied = "security.delete_denied";

    /// <summary>PLT-12 AC4: a sign-in stopped because the password passed the aging limit (Regulated records pack on).</summary>
    public const string PasswordExpired = "security.password_expired";

    public const string Prefix = "security.";
}

/// <summary>Result of a chain verification, quoted on exports (PLT-24 AC4).</summary>
public sealed record ChainCheck(Guid VerificationId, string Result, long? BreakSeq, string? Detail);

/// <summary>Seal and verify the organization's audit chain (PDM section 6).</summary>
public interface IAuditChain
{
    Task<int> SealAsync(CancellationToken ct = default);

    Task<ChainCheck> VerifyAsync(CancellationToken ct = default);
}

/// <summary>Run 15 R2 (PD10, F1620): the required refusal row; a failure is a <see cref="Wrenchwell.SharedKernel.RefusalNotRecordedException"/> (always a 500).</summary>
public static class RefusalAuditExtensions
{
    public static async Task WriteRequiredOrFailAsync(this IRefusalAudit refusals, AuditEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(refusals);
        try
        {
            await refusals.WriteRequiredAsync(entry, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException and not Wrenchwell.SharedKernel.RefusalNotRecordedException)
        {
            throw new Wrenchwell.SharedKernel.RefusalNotRecordedException("The action was refused, but the refusal could not be recorded.", e);
        }
    }
}
