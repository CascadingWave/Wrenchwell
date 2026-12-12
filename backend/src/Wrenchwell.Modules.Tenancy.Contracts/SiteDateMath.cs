using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Tenancy.Contracts;

/// <summary>
/// Run 4 R1a (PLN-09, Addendum D4; Clocks spec 7.4): the ONE server date class. Every Run 4 caller (PM generation, clocks,
/// KPI dates, the board) does its date arithmetic here; the browser only formats. Dates are site-local calendar dates
/// (<see cref="DateOnly"/>); instants are UTC. No 24 hour arithmetic is used for dates. Pure: no clock, no database (the
/// "today" helper takes the clock as an argument).
/// <para>A day is a working day when the site calendar gives it working time (weekly pattern, <c>closed</c> and
/// <c>extra_working_day</c> exceptions, yearly repeat). A null calendar, or one without a pattern, means Monday to Friday
/// (Clocks spec 5, PK9), still minus <c>closed</c> exceptions when a calendar with exceptions is given. Exceptions whose
/// <see cref="CalendarExceptionView.Affects"/> is <c>capacity_only</c> never change date arithmetic (PLN-08).</para>
/// </summary>
public static class SiteDateMath
{
    private const string Current = "current";
    private const string Closed = "closed";
    private const string ExtraWorkingDay = "extra_working_day";
    private const string CapacityOnly = "capacity_only";

    /// <summary>Upper bound of a working-day search (a calendar with no working day at all would otherwise loop forever).</summary>
    private const int SearchLimitDays = 3660;

    /// <summary>The zone of an IANA id (ICU is off: invariant globalization), through the runtime or the IANA to Windows map; an unknown id throws <see cref="TimeZoneNotFoundException"/> (never a silent UTC).</summary>
    public static TimeZoneInfo ResolveZone(string ianaId)
    {
        if (string.IsNullOrWhiteSpace(ianaId)) throw new TimeZoneNotFoundException("The time zone is missing.");
        var id = ianaId.Trim();
        if (Find(id) is { } direct) return direct;
        if (WindowsIds.TryGetValue(id, out var windows) && Find(windows) is { } mapped) return mapped;
        throw new TimeZoneNotFoundException($"The time zone '{id}' is not known.");
    }

    /// <summary>True when <paramref name="ianaId"/> resolves (used to validate a site zone). Only IANA-shaped ids (Area/City, UTC) are accepted.</summary>
    public static bool IsKnownZone(string? ianaId)
    {
        if (string.IsNullOrWhiteSpace(ianaId)) return false;
        var id = ianaId.Trim();
        if (!(id.Contains('/') || id is "UTC")) return false;
        try
        {
            ResolveZone(id);
            return true;
        }
        catch (TimeZoneNotFoundException)
        {
            return false;
        }
    }

    /// <summary>The site-local calendar date of an instant.</summary>
    public static DateOnly ToSiteLocalDate(DateTimeOffset instant, string zoneId) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, ResolveZone(zoneId)).DateTime);

    /// <summary>Run 15 R8 (FDA-48, spec 3.3): an instant as site-local text with the zone named ("2027-03-02 14:00 (America/Chicago)"), for prints and exports.</summary>
    public static string ToSiteLocalText(DateTimeOffset instant, string zoneId) =>
        TimeZoneInfo.ConvertTime(instant, ResolveZone(zoneId)).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " (" + zoneId.Trim() + ")";

    /// <summary>The site-local date of "now".</summary>
    public static DateOnly Today(IClock clock, string zoneId)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return ToSiteLocalDate(clock.UtcNow, zoneId);
    }

    /// <summary>The instant at which the local date begins (00:00 local, or the first valid minute after a DST gap at midnight).</summary>
    public static DateTimeOffset StartOfLocalDay(DateOnly date, string zoneId) => ResolveLocalTime(date, TimeOnly.MinValue, zoneId);

    /// <summary>A local wall time as an instant: inside a DST gap the first valid time after the gap; inside an overlap the EARLIER occurrence.</summary>
    public static DateTimeOffset ResolveLocalTime(DateOnly date, TimeOnly time, string zoneId)
    {
        var zone = ResolveZone(zoneId);
        var local = DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            // the first valid minute after the gap
            var probe = local;
            var guard = 0;
            while (zone.IsInvalidTime(probe) && guard++ < 24 * 60) probe = probe.AddMinutes(1);
            local = probe;
        }

        if (zone.IsAmbiguousTime(local))
        {
            // the earlier occurrence has the larger offset (daylight time before the clocks go back)
            var offset = zone.GetAmbiguousTimeOffsets(local).Max();
            return new DateTimeOffset(local, offset).ToUniversalTime();
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    public static DateOnly AddDays(DateOnly date, int days) => date.AddDays(days);

    /// <summary>Months added from an anchor day: the day is clamped to the month end and returns to the anchor day in longer months (31 Jan + 1 = 28/29 Feb; + 2 = 31 Mar). <paramref name="anchorDay"/> defaults to the day of <paramref name="date"/>.</summary>
    public static DateOnly AddMonths(DateOnly date, int months, int? anchorDay = null)
    {
        var anchor = anchorDay ?? date.Day;
        if (anchor is < 1 or > 31) throw new ArgumentOutOfRangeException(nameof(anchorDay), "The anchor day is 1 to 31.");
        var first = new DateOnly(date.Year, date.Month, 1).AddMonths(months);
        var day = Math.Min(anchor, DateTime.DaysInMonth(first.Year, first.Month));
        return new DateOnly(first.Year, first.Month, day);
    }

    /// <summary>Years as 12 calendar months (29 Feb + 1 year = 28 Feb; + 4 years = 29 Feb).</summary>
    public static DateOnly AddYears(DateOnly date, int years, int? anchorDay = null) => AddMonths(date, checked(years * 12), anchorDay);

    public static bool IsWorkingDay(DateOnly date, CalendarView? calendar)
    {
        var ex = ExceptionOn(date, calendar);
        if (ex is not null)
        {
            if (ex.Kind == Closed) return false;
            if (ex.Kind == ExtraWorkingDay) return true;
        }

        if (calendar?.Pattern is { Count: > 0 } pattern)
        {
            var weekday = (int)date.DayOfWeek;
            return pattern.Any(p => p.Weekday == weekday && HasTime(p.Start, p.End));
        }

        return date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
    }

    /// <summary>True when the calendar has no weekly pattern (Monday to Friday is assumed; the explanation says so).</summary>
    public static bool AssumesMondayToFriday(CalendarView? calendar) => calendar?.Pattern is not { Count: > 0 };

    /// <summary>Moves forward <paramref name="days"/> working days. The start day is excluded unless <paramref name="startDayCounts"/>, then it is day 1 when it is a working day. Zero returns the start.</summary>
    public static DateOnly AddBusinessDays(DateOnly start, int days, CalendarView? calendar, bool startDayCounts = false)
    {
        if (days < 0) throw new ArgumentOutOfRangeException(nameof(days), "Working days are counted forward only.");
        if (days == 0) return start;
        var remaining = days;
        var d = start;
        if (startDayCounts && IsWorkingDay(start, calendar))
        {
            remaining--;
            if (remaining == 0) return start;
        }

        var guard = 0;
        while (remaining > 0)
        {
            d = d.AddDays(1);
            if (++guard > SearchLimitDays + days) throw new InvalidOperationException("The site calendar has no working day in range.");
            if (IsWorkingDay(d, calendar)) remaining--;
        }

        return d;
    }

    /// <summary>The first working day strictly after <paramref name="date"/>.</summary>
    public static DateOnly NextWorkingDay(DateOnly date, CalendarView? calendar) => Step(date, 1, calendar);

    /// <summary>The last working day strictly before <paramref name="date"/>.</summary>
    public static DateOnly PreviousWorkingDay(DateOnly date, CalendarView? calendar) => Step(date, -1, calendar);

    /// <summary><paramref name="date"/> when it is a working day, else the next working day.</summary>
    public static DateOnly RollForward(DateOnly date, CalendarView? calendar) => IsWorkingDay(date, calendar) ? date : NextWorkingDay(date, calendar);

    /// <summary><paramref name="date"/> when it is a working day, else the previous working day.</summary>
    public static DateOnly RollBack(DateOnly date, CalendarView? calendar) => IsWorkingDay(date, calendar) ? date : PreviousWorkingDay(date, calendar);

    /// <summary>The first day of the week containing <paramref name="date"/>.</summary>
    public static DateOnly StartOfWeek(DateOnly date, DayOfWeek firstDay = DayOfWeek.Monday)
    {
        var diff = ((int)date.DayOfWeek - (int)firstDay + 7) % 7;
        return date.AddDays(-diff);
    }

    /// <summary>The number of calendar days from <paramref name="from"/> to <paramref name="to"/> (negative when earlier).</summary>
    public static int DaysBetween(DateOnly from, DateOnly to) => to.DayNumber - from.DayNumber;

    private static DateOnly Step(DateOnly date, int direction, CalendarView? calendar)
    {
        var d = date;
        for (var i = 0; i < SearchLimitDays; i++)
        {
            d = d.AddDays(direction);
            if (IsWorkingDay(d, calendar)) return d;
        }

        throw new InvalidOperationException("The site calendar has no working day in range.");
    }

    private static CalendarExceptionView? ExceptionOn(DateOnly date, CalendarView? calendar) =>
        calendar?.Exceptions?
            .Where(e => e.State == Current && e.Affects != CapacityOnly)
            .Where(e => e.Date == date || (e.RepeatsYearly && e.Date.Month == date.Month && e.Date.Day == date.Day))
            .OrderByDescending(e => e.EnteredAt)
            .FirstOrDefault();

    private static bool HasTime(string? start, string? end) =>
        TimeSpan.TryParse(start, System.Globalization.CultureInfo.InvariantCulture, out var s)
        && (end == "24:00" ? TimeSpan.FromDays(1) : TimeSpan.TryParse(end, System.Globalization.CultureInfo.InvariantCulture, out var e) ? e : TimeSpan.Zero) > s;

    private static TimeZoneInfo? Find(string id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
        }
    }

    /// <summary>IANA to Windows ids (CLDR windowsZones) for the runtime without ICU (invariant globalization on Windows).</summary>
    private static readonly Dictionary<string, string> WindowsIds = new(StringComparer.Ordinal)
    {
        ["America/New_York"] = "Eastern Standard Time", ["America/Detroit"] = "Eastern Standard Time", ["America/Toronto"] = "Eastern Standard Time",
        ["America/Indiana/Indianapolis"] = "US Eastern Standard Time", ["America/Chicago"] = "Central Standard Time", ["America/Winnipeg"] = "Central Standard Time",
        ["America/Denver"] = "Mountain Standard Time", ["America/Edmonton"] = "Mountain Standard Time", ["America/Phoenix"] = "US Mountain Standard Time",
        ["America/Los_Angeles"] = "Pacific Standard Time", ["America/Vancouver"] = "Pacific Standard Time", ["America/Anchorage"] = "Alaskan Standard Time",
        ["Pacific/Honolulu"] = "Hawaiian Standard Time", ["America/Halifax"] = "Atlantic Standard Time", ["America/St_Johns"] = "Newfoundland Standard Time",
        ["America/Regina"] = "Canada Central Standard Time", ["America/Mexico_City"] = "Central Standard Time (Mexico)", ["America/Puerto_Rico"] = "SA Western Standard Time",
        ["America/Sao_Paulo"] = "E. South America Standard Time", ["Europe/London"] = "GMT Standard Time", ["Europe/Dublin"] = "GMT Standard Time",
        ["Europe/Paris"] = "Romance Standard Time", ["Europe/Berlin"] = "W. Europe Standard Time", ["Europe/Amsterdam"] = "W. Europe Standard Time",
        ["Europe/Madrid"] = "Romance Standard Time", ["Europe/Rome"] = "W. Europe Standard Time", ["Europe/Warsaw"] = "Central European Standard Time",
        ["Europe/Athens"] = "GTB Standard Time", ["Europe/Helsinki"] = "FLE Standard Time", ["Asia/Kolkata"] = "India Standard Time",
        ["Asia/Shanghai"] = "China Standard Time", ["Asia/Tokyo"] = "Tokyo Standard Time", ["Asia/Singapore"] = "Singapore Standard Time",
        ["Asia/Dubai"] = "Arabian Standard Time", ["Australia/Sydney"] = "AUS Eastern Standard Time", ["Australia/Perth"] = "W. Australia Standard Time",
        ["Australia/Adelaide"] = "Cen. Australia Standard Time", ["Asia/Kathmandu"] = "Nepal Standard Time",
        ["Pacific/Auckland"] = "New Zealand Standard Time", ["Pacific/Chatham"] = "Chatham Islands Standard Time", ["Pacific/Kiritimati"] = "Line Islands Standard Time",
        ["Africa/Johannesburg"] = "South Africa Standard Time", ["UTC"] = "UTC", ["Etc/UTC"] = "UTC",
    };
}
