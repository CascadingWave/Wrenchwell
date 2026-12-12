using Wrenchwell.Modules.Calculations;

namespace Wrenchwell.Tests.Unit.Healthcare;

/// <summary>
/// Run 13b R2 (HCF-20, HCF-25; Functional Spec Healthcare R2 section 3.5; Addendum HR8, RC5), red first: ImpairmentElapsedMath.Compute(startAt,
/// endAt?, now, limitHours) is whole-second UTC subtraction; ElapsedMinutes is seconds / 60 truncated; OverLimit is ElapsedSeconds strictly
/// more than limitHours * 3600 (10h00m00s not over, 10h00m01s over). An open record (no end) is measured to <c>now</c>. Golden vectors of
/// the spec: exactly 10 hours, 10h00m01s, 10h01m, the America/Chicago fall-back night 2027-11-07 00:30 CDT to 09:30 CST (36000 s) and the
/// spring-forward night 2027-03-14 00:30 CST to 10:30 CDT (32400 s). The limit (10) is passed in by the caller, as the record snapshots it
/// from the clock template; these vectors pass it as a test input (pure arithmetic, no pack content read).
/// </summary>
public sealed class ImpairmentElapsedMathTests
{
    private const int Limit = 10;
    private static readonly TimeSpan Cdt = TimeSpan.FromHours(-5);
    private static readonly TimeSpan Cst = TimeSpan.FromHours(-6);
    private static readonly DateTimeOffset June8 = new(2027, 6, 15, 8, 0, 0, Cdt);
    private static readonly DateTimeOffset Later = new(2027, 6, 20, 0, 0, 0, TimeSpan.Zero);

    [Fact] // HCF-25-AC2 / HCF-20-AC1: 08:00 to 18:00:00 is 36000 s, 600 minutes, not over
    public void ExactlyTenHours_IsNotOver()
    {
        var r = ImpairmentElapsedMath.Compute(June8, June8.AddHours(10), Later, Limit);
        Assert.Equal(36000L, r.ElapsedSeconds);
        Assert.Equal(600L, r.ElapsedMinutes);
        Assert.False(r.OverLimit);
    }

    [Fact] // HCF-25-AC2 / RC5: 18:00:01 is 36001 s, 600 minutes (truncated), over
    public void TenHoursOneSecond_IsOverAndDisplaysSixHundredMinutes()
    {
        var r = ImpairmentElapsedMath.Compute(June8, June8.AddHours(10).AddSeconds(1), Later, Limit);
        Assert.Equal(36001L, r.ElapsedSeconds);
        Assert.Equal(600L, r.ElapsedMinutes);
        Assert.True(r.OverLimit);
    }

    [Fact] // HCF-25-AC2 / HCF-20-AC1: 18:01:00 is 36060 s, 601 minutes, over
    public void TenHoursOneMinute_IsOver()
    {
        var r = ImpairmentElapsedMath.Compute(June8, June8.AddHours(10).AddMinutes(1), Later, Limit);
        Assert.Equal(36060L, r.ElapsedSeconds);
        Assert.Equal(601L, r.ElapsedMinutes);
        Assert.True(r.OverLimit);
    }

    [Fact] // spec 13 D5: 10h00m30s is over by the literal "more than" while the display still reads 600 minutes
    public void TenHoursThirtySeconds_IsOverWhileDisplayTruncates()
    {
        var r = ImpairmentElapsedMath.Compute(June8, June8.AddSeconds(36030), Later, Limit);
        Assert.Equal(600L, r.ElapsedMinutes);
        Assert.True(r.OverLimit);
    }

    [Fact] // HCF-25-AC1: fall-back night 2027-11-07 00:30 CDT (05:30Z) to 09:30 CST (15:30Z) is 36000 s = 10 hours, not 9, not over
    public void FallBackNight_IsTenHoursNotOver()
    {
        var start = new DateTimeOffset(2027, 11, 7, 0, 30, 0, Cdt);
        var end = new DateTimeOffset(2027, 11, 7, 9, 30, 0, Cst);
        Assert.Equal(new DateTimeOffset(2027, 11, 7, 5, 30, 0, TimeSpan.Zero), start.ToUniversalTime());
        Assert.Equal(new DateTimeOffset(2027, 11, 7, 15, 30, 0, TimeSpan.Zero), end.ToUniversalTime());
        var r = ImpairmentElapsedMath.Compute(start, end, Later, Limit);
        Assert.Equal(36000L, r.ElapsedSeconds);
        Assert.Equal(600L, r.ElapsedMinutes);
        Assert.False(r.OverLimit);
    }

    [Fact] // HCF-25-AC2: spring-forward night 2027-03-14 00:30 CST to 10:30 CDT is 32400 s = 9 hours, not over
    public void SpringForwardNight_IsNineHoursNotOver()
    {
        var r = ImpairmentElapsedMath.Compute(new DateTimeOffset(2027, 3, 14, 0, 30, 0, Cst), new DateTimeOffset(2027, 3, 14, 10, 30, 0, Cdt), Later, Limit);
        Assert.Equal(32400L, r.ElapsedSeconds);
        Assert.Equal(540L, r.ElapsedMinutes);
        Assert.False(r.OverLimit);
    }

    [Fact] // HCF-25-AC3: an open record (no end) is measured to now: 08:00 to 12:30 is 270 minutes, 12:31 is 271
    public void OpenRecord_IsMeasuredToNow()
    {
        Assert.Equal(270L, ImpairmentElapsedMath.Compute(June8, null, June8.AddMinutes(270), Limit).ElapsedMinutes);
        Assert.Equal(271L, ImpairmentElapsedMath.Compute(June8, null, June8.AddMinutes(271).AddSeconds(59), Limit).ElapsedMinutes);
        Assert.False(ImpairmentElapsedMath.Compute(June8, null, June8.AddHours(10), Limit).OverLimit);
        Assert.True(ImpairmentElapsedMath.Compute(June8, null, June8.AddHours(10).AddSeconds(1), Limit).OverLimit);
    }

    [Fact] // HCF-25: the end wins over now for a restored record (a late sync never moves the elapsed time; HCF-29-AC3: 08:00 to 17:50 is 590 minutes even read at 19:30)
    public void RestoredRecord_IgnoresNow()
    {
        var r = ImpairmentElapsedMath.Compute(June8, June8.AddMinutes(590), June8.AddMinutes(690), Limit);
        Assert.Equal(590L, r.ElapsedMinutes);
        Assert.False(r.OverLimit);
    }

    [Fact] // the offset of the inputs does not matter: the same instants written in UTC and in site time give the same result
    public void Offsets_DoNotChangeTheResult()
    {
        var a = ImpairmentElapsedMath.Compute(June8, June8.AddHours(10), Later, Limit);
        var b = ImpairmentElapsedMath.Compute(June8.ToUniversalTime(), June8.AddHours(10).ToOffset(Cst), Later, Limit);
        Assert.Equal(a.ElapsedSeconds, b.ElapsedSeconds);
        Assert.Equal(a.OverLimit, b.OverLimit);
    }

    [Fact] // boundary: sub-second parts are dropped (whole seconds): 36000.9 s is 36000 s and not over
    public void SubSecond_IsTruncatedToWholeSeconds()
    {
        var r = ImpairmentElapsedMath.Compute(June8, June8.AddHours(10).AddMilliseconds(900), Later, Limit);
        Assert.Equal(36000L, r.ElapsedSeconds);
        Assert.False(r.OverLimit);
    }

    [Fact] // boundary: zero elapsed (restored at the start instant) is 0 s, not over
    public void ZeroElapsed_IsZero()
    {
        var r = ImpairmentElapsedMath.Compute(June8, June8, Later, Limit);
        Assert.Equal(0L, r.ElapsedSeconds);
        Assert.Equal(0L, r.ElapsedMinutes);
        Assert.False(r.OverLimit);
    }

    [Fact] // negative: an end before the start is refused (the service answers 422 before it ever reaches the arithmetic; the helper never returns a negative duration)
    public void EndBeforeStart_IsRefused()
    {
        var ex = Record.Exception(() => ImpairmentElapsedMath.Compute(June8, June8.AddSeconds(-1), Later, Limit));
        Assert.True(ex is ArgumentException or InvalidOperationException, $"an end before the start is refused: {ex?.GetType().Name}");
    }

    [Fact] // negative: a limit of zero or less is refused (the limit comes from the clock template and is always positive)
    public void NonPositiveLimit_IsRefused()
    {
        Assert.True(Record.Exception(() => ImpairmentElapsedMath.Compute(June8, June8.AddHours(1), Later, 0)) is ArgumentException or InvalidOperationException);
        Assert.True(Record.Exception(() => ImpairmentElapsedMath.Compute(June8, June8.AddHours(1), Later, -1)) is ArgumentException or InvalidOperationException);
    }

    [Fact] // a long impairment (31 days) stays exact in whole seconds (no float drift)
    public void LongDuration_IsExact()
    {
        var r = ImpairmentElapsedMath.Compute(June8, June8.AddDays(31).AddSeconds(7), Later.AddDays(60), Limit);
        Assert.Equal(31L * 86400 + 7, r.ElapsedSeconds);
        Assert.Equal((31L * 86400 + 7) / 60, r.ElapsedMinutes);
        Assert.True(r.OverLimit);
    }
}
