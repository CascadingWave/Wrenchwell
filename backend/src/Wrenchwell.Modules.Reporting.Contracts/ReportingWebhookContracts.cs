using System.Text.Json.Nodes;

namespace Wrenchwell.Modules.Reporting.Contracts;

// Run 6 round R4a contracts of builder C4 (r4_contract.md section 0 PLT-30; Addendum D17, A9; C-09; digest R4.6): webhook subscriptions,
// the signed event outbox and the pull feed. The product makes NO outbound call (RS6): events are pulled by the subscriber's service
// account; the push path is a disabled seam (IWebhookPushDispatcher, only DisabledWebhookPushDispatcher; docs/security/webhook-push-design.md).

/// <summary>The stable problem codes of the webhook and event feed routes (digest R4.6).</summary>
public static class WebhookErrors
{
    public const string AccountNotEligible = "account_not_eligible";
    public const string AccountLacksSourceAccess = "account_lacks_source_access";
    public const string EventTypeUnknown = "event_type_unknown";
    public const string UrlRefused = "webhook_url_refused";
    public const string SiteNotInScope = "site_not_in_scope";
    public const string LimitReached = "webhook_limit_reached";
    public const string NameTaken = "webhook_name_taken";
    public const string StateInvalid = "webhook_state_invalid";
    public const string SubscriptionRevoked = "webhook_subscription_revoked";
    public const string NoSubscription = "no_subscription";
    public const string SubscriptionRequired = "subscription_required";
    public const string CursorInvalid = "cursor_invalid";
    public const string MachineOnly = "machine_only";
    public const string PersonOnly = "person_only";
    public const string RangeInvalid = "range_invalid";
}

/// <summary>Rule data of the webhook feed (system-seed.json rule set "webhooks"; orchestrator defaults, to confirm).</summary>
public static class WebhookRules
{
    public const string Set = "webhooks";
    public const string PushEnabled = "push_enabled";
    public const string ReplayWindowSeconds = "replay_window_seconds";
    public const string RetryLimit = "retry_limit";
    public const string MaxSubscriptions = "max_subscriptions";
}

/// <summary>An event type a subscription may choose (A9), with the source permission the subscribing account must hold.</summary>
public sealed record WebhookEventTypeView(string Code, string Label, string SourcePermission);

public sealed record WebhookSubscribeBody(
    string? Name, Guid? ServiceAccountId, IReadOnlyList<string>? EventTypes, IReadOnlyList<Guid>? SiteIds, string? TargetUrl, int? RetryLimit,
    int? ReplayWindowSeconds);

public sealed record WebhookEditBody(
    IReadOnlyList<string>? EventTypes, IReadOnlyList<Guid>? SiteIds, string? TargetUrl, int? RetryLimit, int? ReplayWindowSeconds, int? RowVersion);

public sealed record WebhookReasonBody(string? Reason, int? RowVersion);

public sealed record WebhookRotateBody(int? RowVersion);

public sealed record WebhookAckBody(Guid? SubscriptionId, long? UpTo);

/// <summary>A subscription as listed and read: the secret is never part of it (only its last four characters and version).</summary>
public sealed record WebhookSubscriptionView(
    Guid Id, string Name, Guid ServiceAccountId, string ServiceAccountName, IReadOnlyList<string> EventTypes, IReadOnlyList<Guid>? SiteIds, string? TargetUrl,
    string SecretLast4, int SecretVersion, int ReplayWindowSeconds, int RetryLimit, string State, string DerivedState, string? PausedReason,
    DateTimeOffset? RevokedAt, string? RevokeReason, DateTimeOffset? LastPollAt, long LastSeq, long LastAckedSeq, long OpenEvents, bool PushAvailable,
    DateTimeOffset CreatedAt, int RowVersion);

/// <summary>The one answer that carries the signing secret (create and rotate): shown once, never stored in clear.</summary>
public sealed record WebhookSecretShown(Guid Id, string Secret, int SecretVersion, WebhookSubscriptionView Subscription)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(WebhookSecretShown);
}

/// <summary>The signature of a served event: v1 = hex HMAC-SHA256 over "t.payloadSha256.seq", keyed by the UTF-8 bytes of the secret.</summary>
public sealed record WebhookSignature(long T, string V1, int Kv);

public sealed record WebhookFeedItem(
    long Seq, Guid Id, string Type, DateTimeOffset OccurredAt, Guid? SiteId, JsonNode Payload, string PayloadSha256, WebhookSignature Signature, int Attempt,
    bool Dead);

public sealed record WebhookFeedPage(Guid SubscriptionId, IReadOnlyList<WebhookFeedItem> Items, long Next, DateTimeOffset AsOf);

public sealed record WebhookAckResult(Guid SubscriptionId, long Acknowledged, long LastAckedSeq);

public sealed record WebhookDeliveryView(Guid Id, string Outcome, long? EventSeq, long? FromSeq, long? ToSeq, int EventCount, DateTimeOffset At, string? Reason);

/// <summary>What the emit job did for one organization (counts only).</summary>
public sealed record WebhookEmitResult(int Subscriptions, int Emitted, int Suppressed);

/// <summary>
/// The push seam (C-09, P 10.1): a pushed delivery would POST a signed event to the subscription's target URL. This installation makes
/// no outbound call (RS6), so the only implementation is <c>DisabledWebhookPushDispatcher</c>, which refuses every push and reports
/// itself unavailable. Allowing egress is a decision listed for Scott (docs/security/webhook-push-design.md).
/// </summary>
public interface IWebhookPushDispatcher
{
    /// <summary>False: push delivery is not available in this installation.</summary>
    bool Available { get; }

    /// <summary>Would deliver one event; the disabled dispatcher never sends and answers <see cref="WebhookPushOutcome.Unavailable"/>.</summary>
    Task<WebhookPushOutcome> DispatchAsync(Guid subscriptionId, long seq, CancellationToken ct = default);
}

public enum WebhookPushOutcome
{
    Unavailable,
}
