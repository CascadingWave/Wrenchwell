using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R1b, WOM-06 business-hours counting (WorkOrders spec 6.5: "NET-NEW: the business-minutes calculator"; R1b contract
/// section 1: IBusinessClock in Modules.Tenancy over the ISiteCalendar pattern and exceptions, minutes inside working hours
/// only, site time zone, deterministic). Guarded by RUN3_R1B so the unit project compiles before the types exist.
///
/// CONTRACT these tests are written against (QA Engineer statement):
/// <code>
/// namespace Wrenchwell.Modules.Tenancy.Contracts;
///
/// public static class BusinessClock
/// {
///     // Minutes of [from, to) that fall inside the calendar's working periods, evaluated in calendar.TimeZone (IANA id).
///     // Pattern: WorkingPeriod(Weekday 0 = Sunday .. 6 = Saturday, "HH:mm", "HH:mm"); several periods per day allowed.
///     // Exceptions: only State "current" applies; Kind "closed" = no working time that date; Kind "extra_working_day" =
///     // Start..End is the working time that date (replacing the pattern). RepeatsYearly matches month and day in any year.
///     // Returns 0 when to &lt;= from; returns null when the calendar has no pattern (no calendar: the caller falls back to wall).
///     public static decimal? WorkingMinutes(CalendarView calendar, DateTimeOffset from, DateTimeOffset to);
/// }
///
/// public interface IBusinessClock   // the DI extension point the clock job and the work order view use
/// {
///     // The site's calendar (ISiteCalendar.GetAsync) through BusinessClock.WorkingMinutes; null when the site has no calendar.
///     Task&lt;decimal?&gt; WorkingMinutesAsync(Guid siteId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
/// }
/// </code>
/// Dates: 2026-11-03 is a Tuesday (after the 2026-11-01 end of US daylight saving, so America/Chicago is UTC-6).
/// </summary>
public sealed class BusinessClockTests
{
    private static DateTimeOffset U(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    private static CalendarView Calendar(string zone = "UTC", IReadOnlyList<WorkingPeriod>? pattern = null, CalendarExceptionView[]? exceptions = null) =>
        new(Guid.CreateVersion7(), zone, Guid.CreateVersion7(), new DateOnly(2026, 1, 1),
            pattern ?? [.. Enumerable.Range(1, 5).Select(d => new WorkingPeriod(d, "08:00", "17:00"))], exceptions ?? []);

    private static CalendarExceptionView Ex(DateOnly date, string kind, string? start = null, string? end = null, bool yearly = false, string state = "current") =>
        new(Guid.CreateVersion7(), date, kind, start, end, yearly, "QA", state, null, DateTimeOffset.UnixEpoch);

    [Theory] // WOM-06 business basis: table of spans on a Monday-Friday 08:00-17:00 calendar (UTC site)
    [InlineData(11, 3, 9, 0, 11, 3, 10, 30, 90)] // inside one working day
    [InlineData(11, 3, 6, 0, 11, 3, 8, 30, 30)] // before opening to after opening
    [InlineData(11, 3, 16, 0, 11, 4, 9, 0, 120)] // overnight: 60 + 60
    [InlineData(11, 6, 16, 30, 11, 9, 8, 15, 45)] // Friday to Monday across the weekend: 30 + 15
    [InlineData(11, 7, 10, 0, 11, 8, 18, 0, 0)] // inside the weekend
    [InlineData(11, 3, 17, 0, 11, 4, 8, 0, 0)] // closing to opening exactly
    [InlineData(11, 3, 8, 0, 11, 3, 17, 0, 540)] // one full day
    [InlineData(11, 2, 8, 0, 11, 9, 8, 0, 2700)] // one full week (5 x 540)
    public void WOM06_GivenWeekdayCalendar_WhenCounting_ThenOnlyWorkingMinutes(int m1, int d1, int h1, int mi1, int m2, int d2, int h2, int mi2, int expected)
    {
        Assert.Equal((decimal)expected, BusinessClock.WorkingMinutes(Calendar(), U(m1, d1, h1, mi1), U(m2, d2, h2, mi2)));
    }

    [Fact] // boundary: an empty or reversed span counts zero
    public void WOM06_GivenEmptyOrReversedSpan_WhenCounting_ThenZero()
    {
        Assert.Equal(0m, BusinessClock.WorkingMinutes(Calendar(), U(11, 3, 10), U(11, 3, 10)));
        Assert.Equal(0m, BusinessClock.WorkingMinutes(Calendar(), U(11, 3, 12), U(11, 3, 10)));
    }

    [Fact] // fractional minutes inside working time are kept
    public void WOM06_GivenSecondsInsideWorkingTime_WhenCounting_ThenFractionalMinutes()
    {
        Assert.Equal(1.5m, BusinessClock.WorkingMinutes(Calendar(), U(11, 3, 9), U(11, 3, 9).AddSeconds(90)));
    }

    [Fact] // spec 6.5: no calendar (no pattern) -> null, so the clock falls back to wall time and the screen says so
    public void WOM06_GivenNoPattern_WhenCounting_ThenNullForWallFallback()
    {
        var none = new CalendarView(Guid.CreateVersion7(), "UTC", null, null, [], []);
        Assert.Null(BusinessClock.WorkingMinutes(none, U(11, 3, 9), U(11, 3, 10)));
    }

    [Fact] // PLT-39 exceptions: a current "closed" date has no working time
    public void WOM06_GivenClosedException_WhenCounting_ThenThatDayCountsNothing()
    {
        var cal = Calendar(exceptions: [Ex(new DateOnly(2026, 11, 4), "closed")]);
        Assert.Equal(120m, BusinessClock.WorkingMinutes(cal, U(11, 3, 16), U(11, 5, 9))); // Tue 60 + Wed closed + Thu 60
    }

    [Fact] // PLT-39 exceptions: an extra working day on a Saturday adds its hours
    public void WOM06_GivenExtraWorkingSaturday_WhenCounting_ThenItsHoursCount()
    {
        var cal = Calendar(exceptions: [Ex(new DateOnly(2026, 11, 7), "extra_working_day", "09:00", "12:00")]);
        Assert.Equal(300m, BusinessClock.WorkingMinutes(cal, U(11, 6, 16), U(11, 9, 9))); // Fri 60 + Sat 180 + Mon 60
    }

    [Fact] // an extra working day on a pattern day uses the exception's hours, not the pattern's
    public void WOM06_GivenExtraWorkingDayOnWeekday_WhenCounting_ThenExceptionHoursReplaceThePattern()
    {
        var cal = Calendar(exceptions: [Ex(new DateOnly(2026, 11, 3), "extra_working_day", "06:00", "10:00")]);
        Assert.Equal(240m, BusinessClock.WorkingMinutes(cal, U(11, 3, 0), U(11, 3, 23, 59)));
    }

    [Theory] // PLT-39 AC3: superseded and withdrawn exceptions no longer apply
    [InlineData("superseded")]
    [InlineData("withdrawn")]
    public void WOM06_GivenNoLongerCurrentException_WhenCounting_ThenIgnored(string state)
    {
        var cal = Calendar(exceptions: [Ex(new DateOnly(2026, 11, 4), "closed", state: state)]);
        Assert.Equal(660m, BusinessClock.WorkingMinutes(cal, U(11, 3, 16), U(11, 5, 9))); // 60 + 540 + 60
    }

    [Fact] // a yearly closed date (entered for 2025) applies in 2026: Christmas Day is a Friday in 2026
    public void WOM06_GivenYearlyClosedDate_WhenCountingInALaterYear_ThenClosed()
    {
        var cal = Calendar(exceptions: [Ex(new DateOnly(2025, 12, 25), "closed", yearly: true)]);
        Assert.Equal(120m, BusinessClock.WorkingMinutes(cal, U(12, 24, 16), U(12, 28, 9))); // Thu 60 + Fri closed + weekend + Mon 60
        // control: a non-yearly 2025 entry does not close 2026
        var once = Calendar(exceptions: [Ex(new DateOnly(2025, 12, 25), "closed")]);
        Assert.Equal(660m, BusinessClock.WorkingMinutes(once, U(12, 24, 16), U(12, 28, 9)));
    }

    [Fact] // split shifts: two periods on the same weekday, the lunch break is not counted
    public void WOM06_GivenSplitShift_WhenCountingAcrossLunch_ThenBreakNotCounted()
    {
        IReadOnlyList<WorkingPeriod> split = [.. Enumerable.Range(1, 5).SelectMany(d => new[] { new WorkingPeriod(d, "08:00", "12:00"), new WorkingPeriod(d, "13:00", "17:00") })];
        Assert.Equal(120m, BusinessClock.WorkingMinutes(Calendar(pattern: split), U(11, 3, 11), U(11, 3, 14)));
    }

    [Fact] // site time zone: 08:00-17:00 America/Chicago is 14:00-23:00 UTC on 2026-11-03 (CST, UTC-6)
    public void WOM06_GivenChicagoSite_WhenCounting_ThenWorkingHoursAreLocal()
    {
        var cal = Calendar("America/Chicago");
        Assert.Equal(60m, BusinessClock.WorkingMinutes(cal, U(11, 3, 14), U(11, 3, 15))); // 08:00-09:00 local
        Assert.Equal(30m, BusinessClock.WorkingMinutes(cal, U(11, 3, 13), U(11, 3, 14, 30))); // 07:00-08:30 local
        Assert.Equal(0m, BusinessClock.WorkingMinutes(cal, U(11, 3, 9), U(11, 3, 13))); // 03:00-07:00 local
    }

    [Fact] // site time zone across the daylight-saving change: Monday 2026-11-02 08:00 local is 14:00 UTC (CST), Friday 2026-10-30 08:00 local is 13:00 UTC (CDT)
    public void WOM06_GivenChicagoSiteAcrossDstEnd_WhenCounting_ThenEachDayUsesItsOwnOffset()
    {
        var cal = Calendar("America/Chicago");
        Assert.Equal(60m, BusinessClock.WorkingMinutes(cal, U(10, 30, 13), U(10, 30, 14))); // Fri 08:00-09:00 CDT
        Assert.Equal(0m, BusinessClock.WorkingMinutes(cal, U(11, 2, 13), U(11, 2, 14))); // Mon 07:00-08:00 CST
    }

    [Fact] // the DI extension point exists in Tenancy.Contracts with the stated signature
    public void WOM06_GivenTenancyContracts_WhenReflected_ThenIBusinessClockHasWorkingMinutesAsync()
    {
        var m = typeof(IBusinessClock).GetMethod(nameof(IBusinessClock.WorkingMinutesAsync));
        Assert.NotNull(m);
        Assert.Equal(typeof(Task<decimal?>), m!.ReturnType);
        Assert.Equal([typeof(Guid), typeof(DateTimeOffset), typeof(DateTimeOffset), typeof(CancellationToken)], m.GetParameters().Select(p => p.ParameterType).ToArray());
    }
}
