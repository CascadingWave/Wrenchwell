namespace Wrenchwell.Modules.Notifications.Contracts;

/// <summary>
/// What a push provider answered (Run 8 Architecture Addendum, IPushProvider; K8-56 maps each answer onto the existing
/// outbox and delivery-log values): Accepted -> sent; InvalidToken -> the registration is invalidated, the message dead;
/// RetryLater -> retrying with the notification retry rules; Rejected -> dead.
/// </summary>
public enum PushOutcome
{
    Accepted,
    InvalidToken,
    RetryLater,
    Rejected,
}

/// <summary>
/// One push to one registered device. Payload is the minimised body of PLT-27-R8-AC2 (keys text, notificationId, type and,
/// in payload mode wo_number, number). The token is the provider token in plain text for the provider call only: it is
/// never logged, audited or returned (ToString leaves it out).
/// </summary>
public sealed record PushMessage(Guid MessageId, string Provider, string Platform, string Token, IReadOnlyDictionary<string, string> Payload)
{
    public override string ToString() => $"PushMessage {{ MessageId = {MessageId}, Provider = {Provider}, Platform = {Platform} }}";
}

/// <summary>The provider's answer; Reason is a short provider-neutral text for the delivery log (never a token or credential).</summary>
public sealed record PushSendResult(PushOutcome Outcome, string? Reason = null);

/// <summary>
/// The push provider seam (PLT-27-R8, D16; Run 8 Architecture Addendum). The only working implementation shipped is the
/// in-process FakePushProvider (K8-53: no HttpClient, no egress); a live provider is licensee configuration (MOB-29).
/// </summary>
public interface IPushProvider
{
    Task<PushSendResult> SendAsync(PushMessage message, CancellationToken ct = default);
}

/// <summary>
/// Run 8 W6-F (K8-109 B1, ruling K8-110): which push providers have a REAL sender wired in this process. A provider without one
/// cannot be enabled (422 on provider) and a push for it is never sent or logged "sent" (fail closed). Today only the in-process
/// fake is wired, so only <see cref="PushProviders.Fake"/> has a sender; a live provider is licensee configuration (MOB-29).
/// </summary>
public interface IPushSenders
{
    bool HasSender(string provider);
}

/// <summary>
/// Invalidates every live push registration of a device (PH-3: a revoked or wiped phone gets no push). Called by the device
/// registry in the caller's tenant transaction.
/// </summary>
public interface IPushRegistrationInvalidator
{
    Task<int> InvalidateForDeviceAsync(Guid deviceId, string reason, CancellationToken ct = default);

    /// <summary>
    /// K8-61 (7, S3, S4): invalidates the live registrations of a device for ONE user (<paramref name="onlyUserId"/>: their
    /// sign-out, or their refresh family revoked on reuse) or for every user EXCEPT one (<paramref name="exceptUserId"/>: a
    /// different person's session was issued on a shared device). Exactly one of the two is given.
    /// </summary>
    Task<int> InvalidateForDeviceUsersAsync(Guid deviceId, string reason, Guid? onlyUserId, Guid? exceptUserId, CancellationToken ct = default);
}

/// <summary>
/// K8-61 (6)+S5 (D17, WOM-33-R8): push is offered in preferences and queued by the notifier ONLY for these five work order
/// notice types. A push carries a work order number only when the notice's subject record is a work order.
/// </summary>
public static class PushTypes
{
    public const string WorkOrderAssigned = "work_order_assigned";
    public const string WorkOrderStatusChanged = "work_order_status_changed";
    public const string WorkOrderApprovalNeeded = "work_order_approval_needed";
    public const string WorkOrderOverdue = "work_order_overdue";
    public const string WorkOrderEmergency = "work_order_emergency";

    /// <summary>The subject record type of a work order (Work.Contracts WorkEntityTypes.WorkOrder; this module does not reference Work).</summary>
    public const string WorkOrderSubject = "work_order";

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        WorkOrderAssigned, WorkOrderStatusChanged, WorkOrderApprovalNeeded, WorkOrderOverdue, WorkOrderEmergency,
    };

    public static bool Offered(string typeCode) => Allowed.Contains(typeCode);
}

/// <summary>Push provider names (M203 CHECK) and payload modes (D17).</summary>
public static class PushProviders
{
    public const string Fake = "fake";
    public const string Expo = "expo";
    public const string FcmApns = "fcm_apns";
    public const string CwRelay = "cw_relay";

    public static readonly string[] All = [Fake, Expo, FcmApns, CwRelay];
    public static readonly string[] Platforms = ["ios", "android", "web"];

    public const string PayloadMinimal = "minimal";
    public const string PayloadWoNumber = "wo_number";
    public static readonly string[] PayloadModes = [PayloadMinimal, PayloadWoNumber];
}

// ---------- API shapes (MR8-20; contract P1..P3) ----------

/// <summary>POST /mobile/push/registrations. ToString leaves the token out.</summary>
public sealed record RegisterPushRequest(Guid? DeviceId, string? Provider, string? Token, string? Platform)
{
    public override string ToString() => $"RegisterPushRequest {{ DeviceId = {DeviceId}, Provider = {Provider}, Platform = {Platform} }}";
}

public sealed record PushRegistrationCreated(Guid Id);

/// <summary>A pending proposal (enabling push, or changing provider or payload while enabled) awaiting a second administrator.</summary>
public sealed record PushSettingsProposal(Guid ProposalId, int Version, string Provider, string PayloadMode, bool Enabled, bool CredentialSet,
    Guid ProposedBy, string? ProposedByName, DateTimeOffset ProposedAt);

/// <summary>
/// GET /devices/push-settings: the version in force (or the disabled default when none). Credential is "Set" or null; the
/// value itself is never returned. Quiet hours are always respected; the app icon badge count is off (R8-45).
/// </summary>
public sealed record PushSettingsView(string Provider, string PayloadMode, bool Enabled, string? Credential, DateTimeOffset? HostedExceptionAcknowledgedAt,
    Guid? HostedExceptionAcknowledgedBy, bool QuietHoursRespected, bool BadgeCountEnabled, int Version, PushSettingsProposal? Pending)
{ // K8-77 (Run 7 CO-R7-15-AC9 on the merge): own ToString so the secret member is never printed
    public override string ToString() => nameof(PushSettingsView);
}

/// <summary>PUT /devices/push-settings. Credential null keeps the stored one for the same provider. ToString leaves the credential out.</summary>
public sealed record SavePushSettingsRequest(string? Provider, string? PayloadMode, bool Enabled, string? Credential = null, bool? HostedExceptionAcknowledged = null)
{
    public override string ToString() =>
        $"SavePushSettingsRequest {{ Provider = {Provider}, PayloadMode = {PayloadMode}, Enabled = {Enabled}, Credential = {(Credential is null ? "null" : "***")}, HostedExceptionAcknowledged = {HostedExceptionAcknowledged} }}";
}

/// <summary>Status pending_approval (a second administrator must approve) or applied (a disabling change applies at once).</summary>
public sealed record PushSettingsSaveResult(string Status, Guid ProposalId);
