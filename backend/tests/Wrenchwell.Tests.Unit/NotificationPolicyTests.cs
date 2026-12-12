using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Operations;

namespace Wrenchwell.Tests.Unit;

/// <summary>PLT-27 quiet hours, retry backoff and template safety; PLT-49 limit decision (boundaries at the cheapest layer).</summary>
public sealed class NotificationPolicyTests
{
    private static readonly TimeOnly T22 = new(22, 0);
    private static readonly TimeOnly T06 = new(6, 0);

    [Theory] // PLT-27 AC2: a window across midnight belongs to the day it starts; the end is exclusive
    [InlineData("2026-10-30T23:30", "2026-10-31T06:00")] // Friday night inside
    [InlineData("2026-10-31T05:59", "2026-10-31T06:00")] // Saturday morning, window started Friday
    [InlineData("2026-10-30T22:00", "2026-10-31T06:00")] // start boundary is quiet
    [InlineData("2026-10-31T06:00", null)] // end boundary is not quiet
    [InlineData("2026-10-30T21:59", null)]
    [InlineData("2026-10-30T12:00", null)]
    public void PLT27_AC2_GivenOvernightWindowEveryDay_WhenChecked_ThenQuietUntilEnd(string now, string? expected)
    {
        var until = QuietHours.QuietUntil(DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture), T22, T06, []);
        Assert.Equal(expected is null ? null : DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), until);
    }

    [Fact] // PLT-27 AC2: days limit the window to the day it starts (Mon-Fri), including the morning after Friday
    public void PLT27_AC2_GivenWeekdayWindow_WhenWeekend_ThenOnlyFridayNightCounts()
    {
        int[] weekdays = [1, 2, 3, 4, 5];
        Assert.NotNull(QuietHours.QuietUntil(new DateTime(2026, 10, 31, 5, 0, 0), T22, T06, weekdays)); // Saturday 05:00: Friday's window
        Assert.Null(QuietHours.QuietUntil(new DateTime(2026, 10, 31, 23, 0, 0), T22, T06, weekdays)); // Saturday night: no window
        Assert.Null(QuietHours.QuietUntil(new DateTime(2026, 11, 2, 5, 0, 0), T22, T06, weekdays)); // Monday 05:00: Sunday has no window
        Assert.Null(QuietHours.QuietUntil(new DateTime(2026, 10, 30, 12, 0, 0), T22, T22, [])); // empty window
        var sameDay = QuietHours.QuietUntil(new DateTime(2026, 10, 30, 13, 0, 0), new TimeOnly(12, 0), new TimeOnly(14, 0), []);
        Assert.Equal(new DateTime(2026, 10, 30, 14, 0, 0), sameDay);
    }

    [Fact] // PLT-27 AC4: the delay grows, is capped, and the message is dead at the limit
    public void PLT27_AC4_GivenRetrySettings_WhenAttemptsFail_ThenDelayGrowsCappedThenDead()
    {
        var s = new RetrySettings(MaxAttempts: 5, BaseSeconds: 60, Factor: 2, MaxDelaySeconds: 300);
        Assert.Equal((false, TimeSpan.FromSeconds(60)), RetryPolicy.AfterFailure(1, s));
        Assert.Equal((false, TimeSpan.FromSeconds(120)), RetryPolicy.AfterFailure(2, s));
        Assert.Equal((false, TimeSpan.FromSeconds(240)), RetryPolicy.AfterFailure(3, s));
        Assert.Equal((false, TimeSpan.FromSeconds(300)), RetryPolicy.AfterFailure(4, s)); // capped
        Assert.True(RetryPolicy.AfterFailure(5, s).Dead);
        Assert.True(RetryPolicy.AfterFailure(6, s).Dead);
        Assert.True(RetryPolicy.AfterFailure(1, s with { MaxAttempts = 1 }).Dead);
    }

    [Theory] // PLT-27 AC7: remote content and secrets are refused; known placeholders are accepted
    [InlineData("Heads up {{asset}}", true)]
    [InlineData("See http://example.test", false)]
    [InlineData("See www.example.test", false)]
    [InlineData("<img src=x>", false)]
    [InlineData("<a href=\"x\">x</a>", false)]
    [InlineData("background: url(x)", false)]
    [InlineData("Your token {{token}}", false)]
    [InlineData("api_key: abc123", false)]
    [InlineData("AKIAIOSFODNN7EXAMPLEAKIAIOSFODNN7EXAMPLE", false)]
    [InlineData("{{unknown}}", false)]
    [InlineData("   ", false)]
    public void PLT27_AC7_GivenTemplateBody_WhenChecked_ThenSafeOnly(string body, bool ok)
    {
        var errors = TemplateSafety.Check("Subject {{asset}}", body, ["asset", "date"]);
        Assert.Equal(ok, !errors.ContainsKey("body"));
    }

    [Fact] // PLT-27 AC7 (boundary): max length and max length + 1
    public void PLT27_AC7_GivenLengthBoundaries_WhenChecked_ThenMaxPlusOneRefused()
    {
        var subject = string.Concat(Enumerable.Repeat("s ", 150));
        var body = string.Concat(Enumerable.Repeat("b ", 4000));
        Assert.Empty(TemplateSafety.Check(subject, body, []));
        Assert.True(TemplateSafety.Check(subject + "s", "short body", []).ContainsKey("subject"));
        Assert.True(TemplateSafety.Check(subject, body + "b", []).ContainsKey("body"));
        Assert.Equal("Hello Ada, see AST-1.", TemplateSafety.Render("Hello {{name}}, see {{ asset }}.{{missing}}", new Dictionary<string, string> { ["name"] = "Ada", ["asset"] = "AST-1" }));
    }

    [Theory] // PLT-49: the limit is reached when current plus the request exceeds it (equal is allowed)
    [InlineData(0, 1, 1, false)]
    [InlineData(1, 1, 1, true)]
    [InlineData(0, 1, 0, true)]
    [InlineData(4, 1, 5, false)]
    [InlineData(5, 0, 5, false)]
    public void PLT49_GivenUsageAndLimit_WhenDeciding_ThenExceedsOnlyAbove(long current, long amount, int limit, bool exceeds) =>
        Assert.Equal(exceeds, LimitDecision.Exceeds(current, amount, limit));
}
