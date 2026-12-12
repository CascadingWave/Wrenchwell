// Run 3 R3a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R3A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work; pure, no database; Developer rules at Gate 3):
//   public static class ContactMailBackoff
//   {
//       // after a failed attempt number attemptsSoFar (1-based, counting the one that just failed): the next attempt time,
//       // or null when attemptsSoFar >= maxAttempts (the row is failed). backoffMinutes and maxAttempts are rule data
//       // (requests.contact_mail_backoff_minutes 5, requests.contact_mail_max_attempts 5).
//       public static DateTimeOffset? NextAttempt(int attemptsSoFar, DateTimeOffset now, int maxAttempts, int backoffMinutes);
//       // a status notice beyond the daily cap of a request (intake.notices_per_request_per_day) goes to the digest row instead
//       public static bool CollapseToDigest(int noticesQueuedToday, int dailyCap);
//   }
using Wrenchwell.Modules.Work;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>Run 3 R3a contact mail retry, backoff and daily cap (contract F40; spec 10; WRQ-08 decision "collapse, never drop").</summary>
public sealed class ContactMailBackoffTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);

    [Fact] // the first retry waits at least the backoff
    public void F40_GivenFirstFailure_WhenNextComputed_ThenAtLeastBackoffAhead()
    {
        var next = ContactMailBackoff.NextAttempt(1, Now, 5, 5);
        Assert.NotNull(next);
        Assert.True(next >= Now.AddMinutes(5), $"{next}");
    }

    [Fact] // the delays never shrink from one attempt to the next (linear or growing backoff), and stay bounded (under a day for the defaults)
    public void F40_GivenSuccessiveFailures_WhenNextComputed_ThenDelaysNonDecreasingAndBounded()
    {
        var delays = Enumerable.Range(1, 4).Select(a => ContactMailBackoff.NextAttempt(a, Now, 5, 5)!.Value - Now).ToList();
        Assert.True(delays.Zip(delays.Skip(1)).All(p => p.Second >= p.First), string.Join(", ", delays));
        Assert.True(delays[^1] < TimeSpan.FromDays(1), $"{delays[^1]}");
    }

    [Theory] // at or past the max attempts: no further attempt (the row is failed)
    [InlineData(5, 5)]
    [InlineData(6, 5)]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    public void F40_GivenMaxAttemptsReached_WhenNextComputed_ThenNull(int attempts, int max) =>
        Assert.Null(ContactMailBackoff.NextAttempt(attempts, Now, max, 5));

    [Fact] // the parameters are honoured (rule data, not literals): a 10 minute backoff waits at least 10 minutes; max 7 allows attempt 6 a retry
    public void F40_GivenOtherRuleValues_WhenNextComputed_ThenHonoured()
    {
        Assert.True(ContactMailBackoff.NextAttempt(1, Now, 5, 10) >= Now.AddMinutes(10));
        Assert.NotNull(ContactMailBackoff.NextAttempt(6, Now, 7, 5));
        Assert.Null(ContactMailBackoff.NextAttempt(7, Now, 7, 5));
    }

    [Fact] // deterministic: no jitter (same inputs, same answer)
    public void F40_GivenSameInputs_WhenComputedTwice_ThenSame() =>
        Assert.Equal(ContactMailBackoff.NextAttempt(2, Now, 5, 5), ContactMailBackoff.NextAttempt(2, Now, 5, 5));

    [Theory] // the daily cap: below the cap a notice is queued on its own; at or above it collapses into the digest (never dropped)
    [InlineData(0, 5, false)]
    [InlineData(4, 5, false)]
    [InlineData(5, 5, true)]
    [InlineData(9, 5, true)]
    [InlineData(0, 1, false)]
    [InlineData(1, 1, true)]
    public void F40_GivenNoticesToday_WhenCapChecked_ThenCollapseAtCap(int queued, int cap, bool digest) =>
        Assert.Equal(digest, ContactMailBackoff.CollapseToDigest(queued, cap));
}
