// Run 3 R4b (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R4B (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   // rule data (F63): signature.failure_throttle_count, signature.failure_window_minutes, signature.throttle_seconds, signature.failures_notice_count
//   public sealed record SignatureThrottleRules(int ThrottleCount, int WindowMinutes, int ThrottleSeconds, int NoticeCount);
//   public static class SignatureThrottle
//   {
//       // the wait before the person may try to sign again (null = now); failures = the times of their failed signing attempts
//       // (any order, any age); only failures inside the window count; the wait runs from the newest failure; never a lock
//       public static TimeSpan? WaitFor(IReadOnlyList<DateTimeOffset> failures, DateTimeOffset now, SignatureThrottleRules rules);
//       // the signature.failures notice is raised exactly when the failures inside the window reach NoticeCount (once, not again after)
//       public static bool NoticeDue(int failuresInWindow, SignatureThrottleRules rules);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R4b: throttling of failed signing attempts (Checklists spec 10 "Failed attempts", 10.1 SG3; WOM-51-AC3; contract F63):
/// a short wait after repeated failures inside a window, never an account lock; the administrators' notice once at the threshold.
/// </summary>
public sealed class SignatureThrottleTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 3, 3, 0, 0, TimeSpan.Zero); // 3 a.m.: nobody is locked out at 3 a.m.
    private static readonly SignatureThrottleRules Rules = new(ThrottleCount: 3, WindowMinutes: 10, ThrottleSeconds: 60, NoticeCount: 5);

    private static DateTimeOffset[] Ago(params int[] seconds) => [.. seconds.Select(s => Now.AddSeconds(-s))];

    [Theory] // below the count no wait; the count reached inside the window means a wait from the newest failure
    [InlineData(new int[0], null)]
    [InlineData(new[] { 5 }, null)]
    [InlineData(new[] { 30, 5 }, null)]
    [InlineData(new[] { 60, 30, 5 }, 55)]
    [InlineData(new[] { 5, 60, 30 }, 55)] // any order
    [InlineData(new[] { 90, 70, 59 }, 1)]
    public void WOM51_AC3_GivenFailures_WhenAsked_ThenWaitFromNewest(int[] secondsAgo, int? expectedWait)
    {
        var wait = SignatureThrottle.WaitFor(Ago(secondsAgo), Now, Rules);
        Assert.Equal(expectedWait is { } s ? TimeSpan.FromSeconds(s) : null, wait);
    }

    [Fact] // the wait is over exactly at ThrottleSeconds after the newest failure (boundary) and after it
    public void WOM51_GivenThrottleElapsed_WhenAsked_ThenMayTryAgain()
    {
        Assert.Null(SignatureThrottle.WaitFor(Ago(200, 100, 60), Now, Rules));
        Assert.Null(SignatureThrottle.WaitFor(Ago(200, 100, 61), Now, Rules));
    }

    [Fact] // the window: failures older than WindowMinutes do not count (one at 10 min + 1 s does not make three)
    public void WOM51_GivenOldFailuresOutsideWindow_WhenAsked_ThenNotCounted()
    {
        Assert.Null(SignatureThrottle.WaitFor(Ago(601, 20, 5), Now, Rules));
        Assert.NotNull(SignatureThrottle.WaitFor(Ago(599, 20, 5), Now, Rules));
    }

    [Fact] // never a lock: however many failures, the wait never exceeds ThrottleSeconds
    public void WOM51_AC3_GivenManyFailures_WhenAsked_ThenWaitNeverExceedsThrottleSeconds()
    {
        var many = Ago([.. Enumerable.Range(1, 50).Select(i => i * 2)]);
        var wait = SignatureThrottle.WaitFor(many, Now, Rules);
        Assert.NotNull(wait);
        Assert.True(wait <= TimeSpan.FromSeconds(Rules.ThrottleSeconds), $"wait {wait}");
    }

    [Theory] // the rule values drive it, not literals: a count of 5 and a 30-second throttle
    [InlineData(4, null)]
    [InlineData(5, 28)]
    public void WOM51_GivenOtherRuleValues_WhenAsked_ThenRuleDriven(int failures, int? expectedWait)
    {
        var rules = new SignatureThrottleRules(ThrottleCount: 5, WindowMinutes: 10, ThrottleSeconds: 30, NoticeCount: 5);
        var wait = SignatureThrottle.WaitFor(Ago([.. Enumerable.Range(0, failures).Select(i => 2 + (i * 10))]), Now, rules);
        Assert.Equal(expectedWait is { } s ? TimeSpan.FromSeconds(s) : null, wait);
    }

    [Theory] // SF-12 / F63; Gate 4 CSE-8 / F150 (disclosed edit, Developer authorised): the notice at the threshold and above it, never below
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(12, true)]
    public void WOM51_AC3_GivenFailureCount_WhenAsked_ThenNoticeOnlyAtThreshold(int failures, bool due) => Assert.Equal(due, SignatureThrottle.NoticeDue(failures, Rules));
}
