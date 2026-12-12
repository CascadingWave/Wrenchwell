using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run4;

/// <summary>
/// Run 4 R1a, PLN-09 (Addendum D4; Clocks spec 7.4 and 14 E1-E6, E23): the one server date class <see cref="SiteDateMath"/>.
/// Written against the contract on disk (backend/src/Wrenchwell.Modules.Tenancy.Contracts/SiteDateMath.cs). Red until it is built.
/// Calendar conventions (REUSE BusinessClock): WorkingPeriod weekday 0 = Sunday .. 6 = Saturday; only exceptions in state "current"
/// apply; "closed" removes a day, "extra_working_day" adds one; RepeatsYearly matches month and day in any year; Affects
/// "capacity_only" never changes date arithmetic (PLN-08).
/// Dates used: 2027-03-01 is a Monday; US DST 2027 starts Sunday 14 March (02:00 local) and ends Sunday 7 November (02:00 local);
/// Pacific/Auckland daylight time ends Sunday 4 April 2027.
/// </summary>
public sealed class SiteDateMathTests
{
    private const string Chicago = "America/Chicago";
    private const string Auckland = "Pacific/Auckland";
    private const string Kolkata = "Asia/Kolkata";
    private const string Chatham = "Pacific/Chatham";
    private const string Phoenix = "America/Phoenix";
    private const string London = "Europe/London";

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private static DateTimeOffset U(int y, int m, int d, int h, int min = 0) => new(y, m, d, h, min, 0, TimeSpan.Zero);

    private static CalendarView Calendar(int[]? weekdays = null, params CalendarExceptionView[] exceptions) =>
        new(Guid.CreateVersion7(), Chicago, Guid.CreateVersion7(), new DateOnly(2020, 1, 1),
            [.. (weekdays ?? [1, 2, 3, 4, 5]).Select(d => new WorkingPeriod(d, "08:00", "17:00"))], exceptions);

    private static CalendarExceptionView Ex(DateOnly date, string kind, bool yearly = false, string state = "current", string? affects = null,
        string? start = null, string? end = null) =>
        new(Guid.CreateVersion7(), date, kind, kind == "extra_working_day" ? start ?? "08:00" : start, kind == "extra_working_day" ? end ?? "12:00" : end,
            yearly, "QA", state, null, DateTimeOffset.UnixEpoch, Affects: affects);

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    // ============================================================================ PLN-09-AC1 month-end anchor

    [Theory] // PLN-09-AC1: monthly anchored on 31 January; every due date is computed FROM THE ANCHOR (not from the previous result)
    [InlineData(1, 2027, 2, 28)]
    [InlineData(2, 2027, 3, 31)]
    [InlineData(3, 2027, 4, 30)]
    [InlineData(4, 2027, 5, 31)]
    public void PLN09_AC1_GivenMonthlyAnchor31Jan_WhenComputedFromAnchor_ThenClampedAndReturnsToAnchorDay(int months, int y, int m, int d)
    {
        Assert.Equal(D(y, m, d), SiteDateMath.AddMonths(D(2027, 1, 31), months));
        Assert.Equal(D(y, m, d), SiteDateMath.AddMonths(D(2027, 1, 31), months, anchorDay: 31));
    }

    [Fact] // PLN-09-AC1: a leap year gives 29 February; the anchor day returns after a clamped month when the anchor is passed
    public void PLN09_AC1_GivenLeapYearAndClampedStart_WhenAddingMonthsWithAnchor_ThenLeapDayAndAnchorDayReturn()
    {
        Assert.Equal(D(2028, 2, 29), SiteDateMath.AddMonths(D(2028, 1, 31), 1));
        // from a clamped result (28 Feb) the stored anchor day 31 brings March back to the 31st (no drift to 28 Mar)
        Assert.Equal(D(2027, 3, 31), SiteDateMath.AddMonths(D(2027, 2, 28), 1, anchorDay: 31));
        // control: without the anchor the day of the date is the anchor (28 Feb + 1 month = 28 Mar)
        Assert.Equal(D(2027, 3, 28), SiteDateMath.AddMonths(D(2027, 2, 28), 1));
        // year end rolls over
        Assert.Equal(D(2028, 1, 31), SiteDateMath.AddMonths(D(2027, 12, 31), 1));
        Assert.Equal(D(2026, 12, 31), SiteDateMath.AddMonths(D(2027, 1, 31), -1));
    }

    [Fact] // PLN-09-AC1: a 29 February 2028 annual anchor gives 28 February 2029 and 29 February 2032
    public void PLN09_AC1_Given29Feb2028AnnualAnchor_WhenAddingYears_Then28Feb2029And29Feb2032()
    {
        Assert.Equal(D(2029, 2, 28), SiteDateMath.AddYears(D(2028, 2, 29), 1));
        Assert.Equal(D(2032, 2, 29), SiteDateMath.AddYears(D(2028, 2, 29), 4));
        Assert.Equal(D(2029, 2, 28), SiteDateMath.AddMonths(D(2028, 2, 29), 12));
    }

    // ============================================================================ PLN-09-AC2 annual = 12 calendar months

    [Fact] // PLN-09-AC2: annual from 1 March 2027 is 1 March 2028 (12 calendar months), not 365 days (which gives 29 Feb 2028)
    public void PLN09_AC2_GivenAnnualFrom1Mar2027_WhenComputed_Then1Mar2028AndNot365Days()
    {
        Assert.Equal(D(2028, 3, 1), SiteDateMath.AddYears(D(2027, 3, 1), 1));
        Assert.Equal(D(2028, 3, 1), SiteDateMath.AddMonths(D(2027, 3, 1), 12));
        Assert.NotEqual(SiteDateMath.AddDays(D(2027, 3, 1), 365), SiteDateMath.AddYears(D(2027, 3, 1), 1));
        Assert.Equal(D(2028, 2, 29), SiteDateMath.AddDays(D(2027, 3, 1), 365)); // the drift the rule avoids
    }

    // ============================================================================ PLN-09-AC3 DST

    [Fact] // PLN-09-AC3: a due date on the spring-forward day is a date: adding days across the change never gives a one-day error
    public void PLN09_AC3_GivenSpringForwardDay_WhenAddingDays_ThenDueDateUnchanged()
    {
        Assert.Equal(D(2027, 3, 14), SiteDateMath.AddDays(D(2027, 3, 13), 1));
        Assert.Equal(D(2027, 3, 15), SiteDateMath.AddDays(D(2027, 3, 14), 1));
        Assert.Equal(D(2027, 11, 8), SiteDateMath.AddDays(D(2027, 11, 6), 2));
        Assert.Equal(D(2027, 3, 15), SiteDateMath.AddDays(D(2027, 3, 8), 7)); // PEN-01 D4: unaffected by the 14 Mar change
    }

    [Theory] // PLN-09-AC3: 08:00 local resolves to the right instant on both sides of the Chicago spring-forward and fall-back
    [InlineData(2027, 3, 13, 14)] // CST, UTC-6
    [InlineData(2027, 3, 14, 13)] // CDT, UTC-5 (the change day itself)
    [InlineData(2027, 3, 15, 13)]
    [InlineData(2027, 11, 6, 13)] // CDT
    [InlineData(2027, 11, 7, 14)] // CST (the fall-back day)
    public void PLN09_AC3_GivenChicago0800_WhenResolved_ThenCorrectInstantAndSameLocalDate(int y, int m, int d, int utcHour)
    {
        var at = SiteDateMath.ResolveLocalTime(D(y, m, d), new TimeOnly(8, 0), Chicago);
        Assert.Equal(U(y, m, d, utcHour), at);
        Assert.Equal(D(y, m, d), SiteDateMath.ToSiteLocalDate(at, Chicago));
    }

    [Fact] // PLN-09-AC3: a Phoenix site (no DST) and a Chicago site each fire at their own 08:00 on the Chicago change day
    public void PLN09_AC3_GivenPhoenixAndChicago_WhenResolving0800OnChangeDay_ThenEachAtItsOwnInstant()
    {
        var phoenix = SiteDateMath.ResolveLocalTime(D(2027, 3, 14), new TimeOnly(8, 0), Phoenix);
        var chicago = SiteDateMath.ResolveLocalTime(D(2027, 3, 14), new TimeOnly(8, 0), Chicago);
        Assert.Equal(U(2027, 3, 14, 15), phoenix); // MST all year, UTC-7
        Assert.Equal(U(2027, 3, 14, 13), chicago);
        Assert.Equal(U(2027, 3, 13, 15), SiteDateMath.ResolveLocalTime(D(2027, 3, 13), new TimeOnly(8, 0), Phoenix)); // unchanged the day before
    }

    [Fact] // Clocks spec 7.4 / E3: a wall time inside the spring-forward gap (02:30 does not exist) resolves to the first valid time after the gap (03:00 CDT)
    public void PLN09_E3_GivenTimeInsideDstGap_WhenResolved_ThenFirstValidMinuteAfterGap()
    {
        Assert.Equal(U(2027, 3, 14, 8), SiteDateMath.ResolveLocalTime(D(2027, 3, 14), new TimeOnly(2, 30), Chicago));
    }

    [Fact] // Clocks spec 7.4 / E3: a wall time inside the fall-back overlap (01:30 occurs twice) resolves to the EARLIER occurrence (CDT)
    public void PLN09_E3_GivenTimeInsideDstOverlap_WhenResolved_ThenEarlierOccurrence()
    {
        Assert.Equal(U(2027, 11, 7, 6, 30), SiteDateMath.ResolveLocalTime(D(2027, 11, 7), new TimeOnly(1, 30), Chicago));
    }

    [Fact] // Clocks spec 7.4: the start of a local day is 00:00 local as an instant (Chicago on the change day; Auckland a day ahead of UTC)
    public void PLN09_GivenLocalDates_WhenStartOfLocalDay_ThenLocalMidnightInstant()
    {
        Assert.Equal(U(2027, 3, 14, 6), SiteDateMath.StartOfLocalDay(D(2027, 3, 14), Chicago));
        Assert.Equal(U(2027, 3, 15, 5), SiteDateMath.StartOfLocalDay(D(2027, 3, 15), Chicago));
        Assert.Equal(U(2026, 12, 31, 11), SiteDateMath.StartOfLocalDay(D(2027, 1, 1), Auckland));
        Assert.Equal(U(2027, 3, 1, 18, 30), SiteDateMath.StartOfLocalDay(D(2027, 3, 2), Kolkata));
    }

    // ============================================================================ zones (D4 test zones; E6 half-hour and 45-minute offsets; E23)

    public static TheoryData<string, int, int, int> Offsets => new()
    {
        // zone, month of a 2027 instant (15th, 12:00 UTC), expected offset hours, expected offset minutes (same sign)
        { Chicago, 1, -6, 0 }, { Chicago, 7, -5, 0 },
        { Auckland, 1, 13, 0 }, { Auckland, 7, 12, 0 },
        { Kolkata, 1, 5, 30 }, { Kolkata, 7, 5, 30 },
        { Chatham, 7, 12, 45 }, { Chatham, 1, 13, 45 },
        { Phoenix, 1, -7, 0 }, { Phoenix, 7, -7, 0 },
        { London, 1, 0, 0 }, { London, 7, 1, 0 },
    };

    [Theory] // PLN-09 / D4: the IANA ids resolve (ICU off: runtime or the IANA to Windows table) with the real offsets
    [MemberData(nameof(Offsets))]
    public void PLN09_GivenIanaZone_WhenResolved_ThenOffsetMatchesOnInstant(string zone, int month, int hours, int minutes)
    {
        var tz = SiteDateMath.ResolveZone(zone);
        Assert.Equal(new TimeSpan(hours, minutes, 0), tz.GetUtcOffset(U(2027, month, 15, 12)));
        Assert.True(SiteDateMath.IsKnownZone(zone));
    }

    [Theory] // PLN-09-AC5 / E23: an unknown, blank or missing zone is refused; the date class never falls back silently to UTC
    [InlineData("Mars/Olympus")]
    [InlineData("Not/A_Zone")]
    public void PLN09_AC5_GivenUnknownZone_WhenResolved_ThenThrowsAndNeverUtc(string zone)
    {
        Assert.Throws<TimeZoneNotFoundException>(() => SiteDateMath.ResolveZone(zone));
        Assert.False(SiteDateMath.IsKnownZone(zone));
        Assert.Throws<TimeZoneNotFoundException>(() => SiteDateMath.ToSiteLocalDate(U(2027, 1, 1, 5, 30), zone));
    }

    [Theory] // PLN-09-AC5: blank and null are not known zones
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PLN09_AC5_GivenBlankZone_WhenChecked_ThenNotKnown(string? zone)
    {
        Assert.False(SiteDateMath.IsKnownZone(zone));
    }

    // ============================================================================ site-local date of an instant (PEN-01 AC8, PMS-21 AC6, PLN-09 AC7)

    [Theory]
    [InlineData("Z1", Chicago, "2027-01-01T05:30:00Z", 2026, 12, 31)] // PEN-01-AC8 Z1 / E1: 23:30 on 31 Dec at UTC-6 counts as 31 Dec
    [InlineData("Z2", Auckland, "2027-03-01T12:30:00Z", 2027, 3, 2)] // PEN-01-AC8 Z2 / E2: UTC+13
    [InlineData("Z3", Kolkata, "2027-03-01T19:00:00Z", 2027, 3, 2)] // PEN-01-AC8 Z3 / E6: UTC+5:30
    [InlineData("PMS21-AC6", Auckland, "2026-12-31T10:30:00Z", 2026, 12, 31)] // PMS-21-AC6: 23:30 local on 31 Dec (UTC also 31 Dec 10:30)
    [InlineData("PLN09-AC7", Auckland, "2027-03-31T11:30:00Z", 2027, 4, 1)] // PLN-09-AC7: 00:30 on 1 Apr NZDT while UTC is still 31 Mar
    [InlineData("Chatham", Chatham, "2027-07-01T11:30:00Z", 2027, 7, 2)] // E6: +12:45
    [InlineData("London", London, "2027-06-30T23:30:00Z", 2027, 7, 1)] // BST
    [InlineData("Phoenix", Phoenix, "2027-03-14T06:30:00Z", 2027, 3, 13)] // MST: still the 13th
    public void PEN01_AC8_GivenStartInstant_WhenToSiteLocalDate_ThenSiteLocalDateNotUtcDate(string row, string zone, string instant, int y, int m, int d)
    {
        var at = DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(D(y, m, d) == SiteDateMath.ToSiteLocalDate(at, zone), $"{row}: local date of {instant} in {zone}");
    }

    [Fact] // PLN-09 D4: "today" is computed per site from the injected clock
    public void PLN09_GivenClock_WhenToday_ThenSiteLocalDate()
    {
        var clock = new FixedClock(U(2027, 3, 1, 12, 30));
        Assert.Equal(D(2027, 3, 2), SiteDateMath.Today(clock, Auckland));
        Assert.Equal(D(2027, 3, 1), SiteDateMath.Today(clock, Chicago));
        Assert.Equal(D(2027, 3, 1), SiteDateMath.Today(new FixedClock(U(2027, 3, 2, 5, 59)), Chicago));
    }

    // ============================================================================ working days

    [Theory] // PK9 / Clocks spec 5: a null calendar means Monday to Friday
    [InlineData(2027, 3, 1, true)] // Mon
    [InlineData(2027, 3, 5, true)] // Fri
    [InlineData(2027, 3, 6, false)] // Sat
    [InlineData(2027, 3, 7, false)] // Sun
    public void PEN01_AC5_GivenNullCalendar_WhenIsWorkingDay_ThenMondayToFriday(int y, int m, int d, bool expected)
    {
        Assert.Equal(expected, SiteDateMath.IsWorkingDay(D(y, m, d), null));
    }

    [Fact] // a calendar pattern Monday to Saturday makes Saturday a working day and Sunday not
    public void PEN01_AC5_GivenMonToSatPattern_WhenIsWorkingDay_ThenSaturdayWorkedSundayNot()
    {
        var cal = Calendar([1, 2, 3, 4, 5, 6]);
        Assert.True(SiteDateMath.IsWorkingDay(D(2027, 3, 6), cal));
        Assert.False(SiteDateMath.IsWorkingDay(D(2027, 3, 7), cal));
        Assert.Equal(D(2027, 3, 6), SiteDateMath.AddBusinessDays(D(2027, 3, 5), 1, cal));
        Assert.Equal(D(2027, 3, 8), SiteDateMath.AddBusinessDays(D(2027, 3, 5), 2, cal));
    }

    [Fact] // PLT-39 / PEN-01 AC5: a current closed exception removes the day; an extra_working_day Saturday adds one
    public void PEN01_AC5_GivenClosedAndExtraWorkingDay_WhenIsWorkingDay_ThenExceptionsApply()
    {
        var cal = Calendar(null, Ex(D(2027, 3, 4), "closed"), Ex(D(2027, 3, 6), "extra_working_day"));
        Assert.False(SiteDateMath.IsWorkingDay(D(2027, 3, 4), cal));
        Assert.True(SiteDateMath.IsWorkingDay(D(2027, 3, 6), cal));
        Assert.True(SiteDateMath.IsWorkingDay(D(2027, 3, 3), cal)); // control
        Assert.False(SiteDateMath.IsWorkingDay(D(2027, 3, 7), cal)); // control: Sunday stays off
    }

    [Fact] // PLT-39: a yearly exception applies in any year; a one-off exception only on its own date
    public void PEN01_GivenYearlyAndOneOffClosedExceptions_WhenIsWorkingDayInLaterYear_ThenOnlyYearlyApplies()
    {
        var yearly = Calendar(null, Ex(D(2020, 7, 5), "closed", yearly: true)); // 2027-07-05 is a Monday
        var oneOff = Calendar(null, Ex(D(2020, 7, 5), "closed"));
        Assert.False(SiteDateMath.IsWorkingDay(D(2027, 7, 5), yearly));
        Assert.True(SiteDateMath.IsWorkingDay(D(2027, 7, 5), oneOff));
    }

    [Fact] // PLN-08 (contract on SiteDateMath): a capacity_only exclusion never changes date arithmetic
    public void PLN08_GivenCapacityOnlyExclusion_WhenDateArithmetic_ThenIgnored()
    {
        var cap = Calendar(null, Ex(D(2027, 3, 4), "closed", affects: "capacity_only"));
        var gen = Calendar(null, Ex(D(2027, 3, 4), "closed", affects: "generation_and_capacity"));
        Assert.True(SiteDateMath.IsWorkingDay(D(2027, 3, 4), cap));
        Assert.Equal(D(2027, 3, 8), SiteDateMath.AddBusinessDays(D(2027, 3, 1), 5, cap));
        Assert.Equal(D(2027, 3, 4), SiteDateMath.RollForward(D(2027, 3, 4), cap));
        // control: the same exclusion affecting generation does change the arithmetic
        Assert.False(SiteDateMath.IsWorkingDay(D(2027, 3, 4), gen));
        Assert.Equal(D(2027, 3, 9), SiteDateMath.AddBusinessDays(D(2027, 3, 1), 5, gen));
    }

    [Theory] // PLT-39-AC3: superseded and withdrawn exceptions do not apply
    [InlineData("superseded")]
    [InlineData("withdrawn")]
    public void PEN01_GivenNonCurrentException_WhenIsWorkingDay_ThenIgnored(string state)
    {
        var cal = Calendar(null, Ex(D(2027, 3, 4), "closed", state: state));
        Assert.True(SiteDateMath.IsWorkingDay(D(2027, 3, 4), cal));
        Assert.Equal(D(2027, 3, 8), SiteDateMath.AddBusinessDays(D(2027, 3, 1), 5, cal));
    }

    [Fact] // contract: a calendar without a pattern means Monday to Friday, still minus its closed exceptions
    public void PEN01_GivenCalendarWithoutPatternButClosedException_WhenIsWorkingDay_ThenMonToFriMinusClosed()
    {
        var cal = new CalendarView(Guid.CreateVersion7(), Chicago, null, null, [], [Ex(D(2027, 3, 4), "closed")]);
        Assert.False(SiteDateMath.IsWorkingDay(D(2027, 3, 4), cal));
        Assert.True(SiteDateMath.IsWorkingDay(D(2027, 3, 3), cal));
        Assert.False(SiteDateMath.IsWorkingDay(D(2027, 3, 6), cal));
    }

    [Theory] // PEN-01 AC5 W1-W6 shapes on SiteDateMath directly (null calendar = Mon-Fri)
    [InlineData(2027, 3, 5, 5, false, 2027, 3, 12)] // W1
    [InlineData(2027, 3, 5, 5, true, 2027, 3, 11)] // W2: start day counts as day 1
    [InlineData(2027, 3, 1, 10, false, 2027, 3, 15)] // W3
    [InlineData(2027, 3, 5, 30, false, 2027, 4, 16)] // W6
    [InlineData(2027, 3, 6, 1, true, 2027, 3, 8)] // a non-working start day is not day 1 even when the start day counts
    [InlineData(2027, 3, 3, 0, false, 2027, 3, 3)] // zero returns the start
    public void PEN01_AC5_GivenNullCalendar_WhenAddBusinessDays_ThenWorkingDaysCounted(int y, int m, int d, int days, bool startCounts, int ey, int em, int ed)
    {
        Assert.Equal(D(ey, em, ed), SiteDateMath.AddBusinessDays(D(y, m, d), days, null, startCounts));
    }

    [Fact] // PEN-01 AC5 W4: a closed day inside the window is skipped
    public void PEN01_AC5_GivenClosedDayInWindow_WhenAddBusinessDays_ThenSkipped()
    {
        Assert.Equal(D(2027, 3, 9), SiteDateMath.AddBusinessDays(D(2027, 3, 1), 5, Calendar(null, Ex(D(2027, 3, 4), "closed"))));
        Assert.Equal(D(2027, 3, 8), SiteDateMath.AddBusinessDays(D(2027, 3, 1), 5, Calendar(null, Ex(D(2027, 3, 10), "closed")))); // W5
    }

    [Fact] // next/previous working day are strict; roll forward/back keep a working day
    public void PEN01_AC6_GivenDates_WhenNextPreviousRoll_ThenWorkingDaysPerRule()
    {
        Assert.Equal(D(2027, 3, 8), SiteDateMath.NextWorkingDay(D(2027, 3, 5), null)); // Fri -> Mon
        Assert.Equal(D(2027, 3, 2), SiteDateMath.NextWorkingDay(D(2027, 3, 1), null)); // strictly after
        Assert.Equal(D(2027, 3, 5), SiteDateMath.PreviousWorkingDay(D(2027, 3, 8), null)); // Mon -> Fri
        Assert.Equal(D(2027, 3, 2), SiteDateMath.PreviousWorkingDay(D(2027, 3, 3), null)); // strictly before
        Assert.Equal(D(2027, 3, 8), SiteDateMath.RollForward(D(2027, 3, 6), null)); // Sat -> Mon
        Assert.Equal(D(2027, 3, 3), SiteDateMath.RollForward(D(2027, 3, 3), null)); // working day unchanged
        Assert.Equal(D(2027, 3, 5), SiteDateMath.RollBack(D(2027, 3, 7), null)); // Sun -> Fri
        Assert.Equal(D(2027, 3, 3), SiteDateMath.RollBack(D(2027, 3, 3), null));
    }

    [Fact] // PEN-01 AC6: a calendar exclusion rolls the same way as a weekend
    public void PEN01_AC6_GivenClosedFriday_WhenRolling_ThenExclusionSkippedLikeWeekend()
    {
        var cal = Calendar(null, Ex(D(2027, 3, 5), "closed"), Ex(D(2027, 3, 8), "closed"));
        Assert.Equal(D(2027, 3, 4), SiteDateMath.RollBack(D(2027, 3, 7), cal));
        Assert.Equal(D(2027, 3, 9), SiteDateMath.RollForward(D(2027, 3, 5), cal));
        Assert.Equal(D(2027, 3, 9), SiteDateMath.NextWorkingDay(D(2027, 3, 4), cal));
        Assert.Equal(D(2027, 3, 4), SiteDateMath.PreviousWorkingDay(D(2027, 3, 9), cal));
    }

    // ============================================================================ week and day counting

    [Theory] // Clocks spec 7.4 StartOfWeek: Monday default, Sunday on request
    [InlineData(2027, 3, 3, DayOfWeek.Monday, 2027, 3, 1)]
    [InlineData(2027, 3, 1, DayOfWeek.Monday, 2027, 3, 1)]
    [InlineData(2027, 3, 7, DayOfWeek.Monday, 2027, 3, 1)]
    [InlineData(2027, 3, 3, DayOfWeek.Sunday, 2027, 2, 28)]
    [InlineData(2027, 3, 7, DayOfWeek.Sunday, 2027, 3, 7)]
    [InlineData(2027, 1, 1, DayOfWeek.Monday, 2026, 12, 28)] // across the year end
    public void PLN09_GivenDate_WhenStartOfWeek_ThenFirstDayOfThatWeek(int y, int m, int d, DayOfWeek first, int ey, int em, int ed)
    {
        Assert.Equal(D(ey, em, ed), SiteDateMath.StartOfWeek(D(y, m, d), first));
    }

    [Fact] // StartOfWeek defaults to Monday
    public void PLN09_GivenNoFirstDay_WhenStartOfWeek_ThenMonday()
    {
        Assert.Equal(D(2027, 3, 1), SiteDateMath.StartOfWeek(D(2027, 3, 4)));
    }

    [Theory] // DaysBetween: calendar days, negative when earlier, leap day counted, DST irrelevant
    [InlineData(2027, 3, 1, 2027, 3, 31, 30)]
    [InlineData(2027, 3, 31, 2027, 3, 1, -30)]
    [InlineData(2028, 2, 28, 2028, 3, 1, 2)]
    [InlineData(2027, 3, 13, 2027, 3, 15, 2)]
    [InlineData(2027, 3, 1, 2027, 3, 1, 0)]
    public void PLN09_GivenTwoDates_WhenDaysBetween_ThenCalendarDays(int y1, int m1, int d1, int y2, int m2, int d2, int expected)
    {
        Assert.Equal(expected, SiteDateMath.DaysBetween(D(y1, m1, d1), D(y2, m2, d2)));
    }
}
