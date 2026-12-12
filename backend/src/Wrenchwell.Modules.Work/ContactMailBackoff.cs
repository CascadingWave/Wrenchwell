namespace Wrenchwell.Modules.Work;

/// <summary>
/// Retry, backoff and daily cap of the requester email outbox (contract F40; Functional Spec Requests v1 section 10:
/// "collapse into a digest, never dropped"). Linear backoff without jitter (deterministic): attempt n waits n times the
/// backoff. The numbers are rule data (requests.contact_mail_max_attempts, requests.contact_mail_backoff_minutes,
/// intake.notices_per_request_per_day), passed in.
/// </summary>
public static class ContactMailBackoff
{
    /// <summary>The next attempt after the failed attempt <paramref name="attemptsSoFar"/> (1-based), or null when the row is failed.</summary>
    public static DateTimeOffset? NextAttempt(int attemptsSoFar, DateTimeOffset now, int maxAttempts, int backoffMinutes)
    {
        if (attemptsSoFar >= maxAttempts) return null;
        var wait = Math.Max(backoffMinutes, 1) * (long)Math.Max(attemptsSoFar, 1);
        return now.AddMinutes(wait);
    }

    /// <summary>True when a status notice beyond the daily cap of a request goes to the digest row instead.</summary>
    public static bool CollapseToDigest(int noticesQueuedToday, int dailyCap) => noticesQueuedToday >= dailyCap;
}
