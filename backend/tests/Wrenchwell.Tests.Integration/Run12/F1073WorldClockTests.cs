namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 (Developer ruling F1073; the F964 set-up flake found by QA30 writer B): a database-clock world (R12Prc.WorldStartAsync, used by
/// the F964 / R12Prc / RFI6 worlds) never starts on a later UTC audit day than the database clock it is built at, so its API rows and its
/// system-clock fixture rows never interleave across a seal day. Proven on forced database instants (no wall clock): 23:45 UTC (the failing
/// window 23:30 to 24:00), 23:58:30 UTC (the midnight guard) and noon (the ordinary margin). Pure: no database.
/// </summary>
public sealed class F1073WorldClockTests
{
    private static DateTimeOffset Utc(int h, int m, int s = 0) => new(2026, 11, 20, h, m, s, TimeSpan.Zero);

    [Fact] // F1073 (forced 23:45): the start stays inside the database clock's UTC day and ahead of it (role assignments of the build are in effect); no wait
    public void F1073_GivenDatabaseClockAt2345_WhenWorldStarts_ThenSameAuditDayAndAhead()
    {
        var db = Utc(23, 45);
        var (start, wait) = R12Prc.WorldStart(db);
        Assert.Equal(TimeSpan.Zero, wait);
        Assert.Equal(db.UtcDateTime.Date, start.UtcDateTime.Date);
        Assert.True(start > db.AddMinutes(10), $"the start {start:O} is ahead of the database clock {db:O}");
    }

    [Fact] // F1073 (forced 23:58:30, the midnight guard): the build waits for the database clock to pass midnight, then starts on the new day with the margin
    public void F1073_GivenDatabaseClockAt235830_WhenWorldStarts_ThenWaitsPastMidnight()
    {
        var db = Utc(23, 58, 30);
        var (start, wait) = R12Prc.WorldStart(db);
        Assert.True(db + wait > Utc(23, 59, 59).AddSeconds(1), $"the wait {wait} passes midnight");
        Assert.True(wait <= TimeSpan.FromMinutes(R12Prc.MidnightGuardMinutes) + TimeSpan.FromSeconds(5), $"the wait {wait} is bounded");
        Assert.Equal(db.UtcDateTime.Date.AddDays(1), start.UtcDateTime.Date);
    }

    [Fact] // F1073 (sibling, noon): the ordinary start is the database clock plus the margin
    public void F1073_GivenDatabaseClockAtNoon_WhenWorldStarts_ThenMarginAhead()
    {
        var db = Utc(12, 0);
        Assert.Equal((db.AddMinutes(R12Prc.ClockMarginMinutes), TimeSpan.Zero), R12Prc.WorldStart(db));
    }
}
