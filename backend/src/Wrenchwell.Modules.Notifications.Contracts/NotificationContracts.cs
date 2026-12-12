namespace Wrenchwell.Modules.Notifications.Contracts;

/// <summary>
/// A request to tell people something (PLT-27, fn-ntf-event-dispatch). Recipients are user ids of the caller's
/// organization; Data fills the template placeholders ({{name}}). The subject record, when given, is a link target:
/// opening it applies the recipient's normal permissions.
/// </summary>
public sealed record NotifyRequest(
    string TypeCode,
    IReadOnlyList<Guid> RecipientUserIds,
    IReadOnlyDictionary<string, string>? Data = null,
    string? SubjectRecordType = null,
    Guid? SubjectRecordId = null,
    string? DedupeKey = null,
    // data keys whose values are secrets (for example a one-time invitation link): the stored body is encrypted and
    // only the email delivery decrypts it; the inbox never shows it (D44)
    IReadOnlyCollection<string>? SecretKeys = null);

/// <summary>What the service did per recipient: the in-app notification id and whether email was queued or deferred.</summary>
public sealed record NotifyResult(IReadOnlyList<NotifiedRecipient> Recipients);

public sealed record NotifiedRecipient(Guid UserId, Guid NotificationId, bool InAppDeferred, string EmailOutcome);

/// <summary>
/// The notification service every module calls (PLT-27). Writes app.notification (in-app) and app.outbox_message
/// (email, and in-app deferred by quiet hours) in the caller's tenant transaction, so a rolled-back business change
/// never leaves a notification behind. Mail leaves only through the organization's own mail server (PLT-28).
/// </summary>
public interface INotifier
{
    Task<NotifyResult> NotifyAsync(NotifyRequest request, CancellationToken ct = default);

    /// <summary>Sends to every active user holding notifications.administer (the organization's administrators).</summary>
    Task<NotifyResult> NotifyAdministratorsAsync(string typeCode, IReadOnlyDictionary<string, string>? data, string? subjectRecordType, Guid? subjectRecordId,
        string? dedupePrefix, CancellationToken ct = default);

    /// <summary>
    /// Run 16 R5 (FX16-40, R3 note): sends to the holders of the organization's security contact role only (not the administrators);
    /// <paramref name="exclude"/> (the person the notice is about, who has their own) receives no copy. No contact role: nobody.
    /// </summary>
    Task<NotifyResult> NotifySecurityContactsAsync(string typeCode, IReadOnlyDictionary<string, string>? data, string? subjectRecordType, Guid? subjectRecordId,
        string? dedupePrefix, CancellationToken ct = default, IReadOnlyCollection<Guid>? exclude = null);

    /// <summary>True when the organization has a mail server configured (host, port, security, sender).</summary>
    Task<bool> MailConfiguredAsync(CancellationToken ct = default);
}

/// <summary>Notification type codes of this release (platform.notification_type, seeded from system-seed.json).</summary>
public static class NotificationTypes
{
    public const string Invitation = "invitation";
    public const string PasswordReset = "password_reset";
    public const string AccountLocked = "account_locked";

    /// <summary>Run 9 R3 (PEN-23-AC4): repeated denials of a sensitive action (to the administrators and the security contact).</summary>
    public const string SecurityUnauthorizedUse = "security.unauthorized_use";

    /// <summary>The R4b signature failures notice (also SafetyNoticeTypes.SignatureFailures in Work.Contracts); Run 9 R3 adds the security contact.</summary>
    public const string SignatureFailures = "signature.failures";
    public const string MfaReset = "mfa_reset";
    public const string AuditChainBreak = "audit_chain_break";
    public const string JobFailed = "job_failed";
    public const string DeliveryDead = "delivery_dead";
    public const string TransferRequested = "transfer_requested";
    public const string TransferDecided = "transfer_decided";
    public const string WarrantyExpiring = "warranty_expiring";
    public const string ImportFinished = "import_finished";
    public const string QualificationExpiring = "qualification_expiring";

    /// <summary>Run 9 R4 (PEN-29-AC2): a new revision of a scoped document or procedure; the person and their supervisors plan retraining.</summary>
    public const string QualificationRetrainingNeeded = "qualification_retraining_needed";
    public const string WorkOrderClockBreached = "work_order.clock_breached"; // Run 3 R1b WOM-06-AC3: a response target passed

    /// <summary>
    /// R6j C2 (D90): types whose notification carries a single-use secret (sent with SecretKeys: the invitation and
    /// password reset links). Such a notification is meant for its recipient only: no escalation rule may be added for it,
    /// and an escalated copy never carries its body.
    /// </summary>
    public static readonly IReadOnlySet<string> CarriesSecret = new HashSet<string>(StringComparer.Ordinal) { Invitation, PasswordReset };

    /// <summary>R6j C2 (D90): the placeholders that carry the secret of a secret-carrying type (never allowed in a subject).</summary>
    public static readonly IReadOnlySet<string> SecretPlaceholders = new HashSet<string>(StringComparer.Ordinal) { "link" };
}

/// <summary>
/// The delivery channels. Push joined in Run 8 R4 (PLT-27-R8, K8-44); SMS is not built (PLT-28 AC6, WOM-33-R8-AC3).
/// </summary>
public static class Channels
{
    public const string InApp = "in_app";
    public const string Email = "email";
    public const string Push = "push";

    public static readonly string[] All = [InApp, Email, Push];

    /// <summary>
    /// The channels that carry the rendered template text (in-app and email). A push carries only the fixed generic line
    /// (D17, R8-45, K8-57), so a template override is never written for push.
    /// </summary>
    public static readonly string[] Text = [InApp, Email];
}

// ---------- API shapes ----------

public sealed record InboxItem(
    Guid Id, string TypeCode, string TypeName, string Subject, string Body, string? SubjectRecordType, Guid? SubjectRecordId,
    DateTimeOffset CreatedAt, DateTimeOffset? ReadAt, DateTimeOffset? AcknowledgedAt, string? AcknowledgedByName, bool Emergency, bool RequiresAcknowledgement);

public sealed record InboxPage(IReadOnlyList<InboxItem> Items, int Total, int PageNumber, int PageSize, int Unread);

public sealed record PreferenceRow(string TypeCode, string TypeName, bool Emergency, bool InApp, bool Email, bool Push, IReadOnlyList<string> DefaultChannels);

/// <summary>Quiet hours: one window per user (start and end in the user's time zone; days 0 = Sunday ... 6 = Saturday).</summary>
public sealed record QuietHoursView(string? Start, string? End, IReadOnlyList<int> Days);

public sealed record PreferencesView(IReadOnlyList<PreferenceRow> Types, QuietHoursView QuietHours, string Digest, string TimeZone, int Version, bool Locked, string PushNote,
    bool PushEnabled = false); // Run 8 R4b (K8-62(7), additive): the organization has push enabled - the client reads this, never the PushNote sentence

/// <summary>Push (Run 8 WOM-33-R8): null keeps the person's current push choice for the type (a 1a client never sends it).</summary>
public sealed record PreferenceInput(string TypeCode, bool InApp, bool Email, bool? Push = null);

public sealed record SavePreferencesRequest(IReadOnlyList<PreferenceInput> Types, string? QuietStart, string? QuietEnd, IReadOnlyList<int>? QuietDays, string? Digest, int Version);

public sealed record DeliveryRow(
    Guid Id, DateTimeOffset AttemptedAt, string Channel, string RecipientAddress, string? TypeCode, string? TypeName, string Outcome, string? FailureReason,
    int Attempts, Guid? OutboxMessageId, string? MessageStatus, bool IsTestSend, bool CanRetry);

public sealed record DeliveryPage(IReadOnlyList<DeliveryRow> Items, int Total, int PageNumber, int PageSize, bool MailConfigured);

public sealed record DeliveryDetail(DeliveryRow Entry, DateTimeOffset? NextAttemptAt, string? LastError, IReadOnlyList<DeliveryRow> Attempts);

public sealed record MailSettingsView(string? Host, int? Port, string? Security, string? SenderName, string? SenderAddress, string? AccountName, bool SecretSet, bool Configured, int RowVersion);

/// <summary>Secret: null keeps the stored secret, a value replaces it; ClearSecret removes it. The secret is never returned.</summary>
public sealed record SaveMailSettingsRequest(string? Host, int? Port, string? Security, string? SenderName, string? SenderAddress, string? AccountName, string? Secret, bool ClearSecret, int RowVersion)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(SaveMailSettingsRequest);
}

public sealed record TestSendRequest(string To);

public sealed record TestSendResult(string Outcome, string? Reason, Guid DeliveryLogEntryId);

public sealed record TemplateView(string TypeCode, string TypeName, bool Emergency, IReadOnlyList<string> DefaultChannels, string Channel, string Subject, string Body,
    bool Overridden, int Version, IReadOnlyList<string> Placeholders);

public sealed record SaveTemplateRequest(string Subject, string Body, string? Note);

public sealed record TemplatePreview(string Subject, string Body);

public sealed record EscalationRuleView(Guid Id, string TypeCode, string TypeName, int WaitMinutes, string TargetKind, Guid TargetId, string TargetName, int RepeatLimit, bool Active, int RowVersion);

public sealed record SaveEscalationRuleRequest(string TypeCode, int WaitMinutes, string TargetKind, Guid TargetId, int RepeatLimit);

/// <summary>
/// Run 13 R2 (F1220, F1223; FLT-26 AC4, FLT-29 AC4): the role-holder resolver of a pack notice. The type's audience_role (platform
/// notification_type, M214; one or more role template codes or baseline role names separated by commas) names who receives it at a site: the
/// active holders of an instance of the template at that site, else the active holders of the role of that name at that site. The notice goes
/// through <see cref="INotifier"/> in the caller's transaction; the people in <c>exclude</c> are left out. The number of recipients is answered.
/// </summary>
public interface IAudienceNotifier
{
    /// <summary>Raises the notice to its audience (fallback: the site's Administrators) and writes its records.packnotice.sent row; the count sent.</summary>
    Task<int> NotifyAudienceAsync(string typeCode, Guid siteId, IReadOnlyDictionary<string, string>? data, string? subjectRecordType, Guid? subjectRecordId, string? dedupeKey,
        IReadOnlyCollection<Guid>? exclude = null, CancellationToken ct = default);

    /// <summary>Run 13 R5 (FLT-59): raises the notice like <see cref="NotifyAudienceAsync"/> without its audit row (the caller logs several notices of one event once).</summary>
    Task<AudienceSent> SendAsync(string typeCode, Guid siteId, IReadOnlyDictionary<string, string>? data, string? subjectRecordType, Guid? subjectRecordId, string? dedupeKey,
        IReadOnlyCollection<Guid>? exclude = null, CancellationToken ct = default);

    /// <summary>Run 13 R5 (FLT-59): the one records.packnotice.sent row of the notices one event raised (nothing when none was sent).</summary>
    Task LogSentAsync(IReadOnlyCollection<AudienceSent> sent, Guid siteId, string? subjectRecordType, Guid? subjectRecordId, CancellationToken ct = default);
}

/// <summary>Run 13 R5 (FLT-59): one notice raised: its type, how many people it reached and whether it fell to the site's Administrators.</summary>
public sealed record AudienceSent(string TypeCode, int Count, bool Fallback);
