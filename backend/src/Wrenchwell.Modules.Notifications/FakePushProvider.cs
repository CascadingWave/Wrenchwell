using Wrenchwell.Modules.Notifications.Contracts;

namespace Wrenchwell.Modules.Notifications;

/// <summary>What the fake provider recorded for one call: the payload and the answer, never the token.</summary>
public sealed record FakePushRecord(Guid MessageId, string Provider, string Platform, IReadOnlyDictionary<string, string> Payload, PushOutcome Outcome, DateTimeOffset At);

/// <summary>
/// The in-process push provider (K8-53, PH-1): the only IPushProvider shipped. It makes no network call and holds no HTTP
/// client (no egress, PLT-04); it records every call in memory and answers by the token's prefix so the delivery paths can be
/// exercised: "invalid-" InvalidToken, "retry-" RetryLater, "reject-" Rejected, anything else Accepted. Registered once per
/// container (singleton), so what it recorded is visible to the composition that sent it.
/// Run 8 W6-F (K8-109 B1/B2, ruling K8-110): it is the sender for the "fake" provider ONLY (<see cref="IPushSenders"/>), and its
/// record is a bounded ring of the newest <see cref="Capacity"/> messages (the newest always kept), never every payload for the
/// life of the process.
/// </summary>
public sealed class FakePushProvider : IPushProvider, IPushSenders
{
    /// <summary>How many of the newest messages the record keeps.</summary>
    public const int Capacity = 1000;

    private readonly Queue<FakePushRecord> _sent = new();
    private readonly Lock _gate = new();

    /// <summary>Only the fake provider has a sender here; expo, fcm_apns and cw_relay have none in this build.</summary>
    public bool HasSender(string provider) => string.Equals(provider, PushProviders.Fake, StringComparison.Ordinal);

    /// <summary>A snapshot of the newest messages (at most <see cref="Capacity"/>) this instance was asked to send, oldest first.</summary>
    public IReadOnlyList<FakePushRecord> Sent
    {
        get
        {
            lock (_gate) return [.. _sent];
        }
    }

    public Task<PushSendResult> SendAsync(PushMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var token = message.Token ?? string.Empty;
        var outcome = token.StartsWith("invalid-", StringComparison.Ordinal) ? PushOutcome.InvalidToken
            : token.StartsWith("retry-", StringComparison.Ordinal) ? PushOutcome.RetryLater
            : token.StartsWith("reject-", StringComparison.Ordinal) ? PushOutcome.Rejected
            : PushOutcome.Accepted;
        lock (_gate)
        {
            _sent.Enqueue(new FakePushRecord(message.MessageId, message.Provider, message.Platform, message.Payload, outcome, DateTimeOffset.UtcNow));
            while (_sent.Count > Capacity) _sent.Dequeue();
        }

        var reason = outcome switch
        {
            PushOutcome.InvalidToken => "The push provider reported the device token as no longer valid.",
            PushOutcome.RetryLater => "The push provider asked to try again later.",
            PushOutcome.Rejected => "The push provider rejected the message.",
            _ => null,
        };
        return Task.FromResult(new PushSendResult(outcome, reason));
    }
}
