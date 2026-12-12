using System.Globalization;

namespace Wrenchwell.Modules.Tenancy.Contracts;

/// <summary>
/// The business-minutes calculator (Run 3 R1b, WOM-06; WorkOrders spec 6.5 "NET-NEW: the business-minutes calculator";
/// domain rule 8: deterministic code, never a model). Counts the minutes of an instant span that fall inside a site's
/// working time: the weekly pattern (local times in the calendar's IANA time zone, several periods per day allowed) and
/// the current dated exceptions (closed = no working time that date; extra_working_day = its start..end replaces the
/// pattern that date; a yearly exception matches month and day in any year). Superseded and withdrawn exceptions do not
/// apply. Each local date is converted with its own UTC offset, so a daylight-saving change is counted correctly.
/// The calendar's effective-from date is not applied (the pattern in force is used for the whole span).
/// </summary>
public static class BusinessClock
{
    private const string Current = "current";
    private const string Closed = "closed";
    private const string ExtraWorkingDay = "extra_working_day";

    /// <summary>
    /// Minutes of [from, to) inside the calendar's working periods (fractional). 0 when to &lt;= from; null when the calendar
    /// has no pattern (the caller falls back to wall time and says so).
    /// </summary>
    public static decimal? WorkingMinutes(CalendarView calendar, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        if (calendar.Pattern is not { Count: > 0 }) return null;
        if (to <= from) return 0m;

        var zone = Zone(calendar.TimeZone);
        var exceptions = (calendar.Exceptions ?? []).Where(e => e.State == Current).OrderByDescending(e => e.EnteredAt).ToList();
        var pattern = calendar.Pattern.Select(p => (p.Weekday, Start: Parse(p.Start), End: Parse(p.End))).Where(p => p.Start is not null && p.End is not null)
            .Select(p => (p.Weekday, Start: p.Start!.Value, End: p.End!.Value)).ToList();

        // one local day of margin on each side covers any offset
        var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime).AddDays(-1);
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(to, zone).DateTime).AddDays(1);
        long ticks = 0;
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            foreach (var (start, end) in PeriodsOf(day, pattern, exceptions))
            {
                var s = Utc(day, start, zone);
                var e = Utc(day, end, zone);
                var lo = s > from ? s : from;
                var hi = e < to ? e : to;
                if (hi > lo) ticks += (hi - lo).Ticks;
            }
        }

        return (decimal)ticks / TimeSpan.TicksPerMinute;
    }

    private static IEnumerable<(TimeSpan Start, TimeSpan End)> PeriodsOf(DateOnly day, List<(int Weekday, TimeSpan Start, TimeSpan End)> pattern, List<CalendarExceptionView> exceptions)
    {
        var ex = exceptions.FirstOrDefault(e => e.Date == day || (e.RepeatsYearly && e.Date.Month == day.Month && e.Date.Day == day.Day));
        if (ex is not null)
        {
            if (ex.Kind == Closed) return [];
            if (ex.Kind == ExtraWorkingDay)
            {
                var s = Parse(ex.Start);
                var e = Parse(ex.End);
                return s is not null && e is not null && e > s ? [(s.Value, e.Value)] : [];
            }
        }

        var weekday = (int)day.DayOfWeek;
        return pattern.Where(p => p.Weekday == weekday && p.End > p.Start).Select(p => (p.Start, p.End));
    }

    /// <summary>A local wall time of a date as an instant; a time inside a spring-forward gap moves to the end of the gap.</summary>
    private static DateTimeOffset Utc(DateOnly day, TimeSpan local, TimeZoneInfo zone)
    {
        var dt = DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue).Add(local), DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(dt)) dt = dt.AddTicks(TimeSpan.TicksPerMinute);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(dt, zone), TimeSpan.Zero);
    }

    /// <summary>"HH:mm" (or "HH:mm:ss"; "24:00" = end of day) as a time of day; null when unreadable.</summary>
    private static TimeSpan? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Trim().Split(':');
        if (parts.Length < 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m))
        {
            return null;
        }

        var s = 0;
        if (parts.Length > 2 && !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out s)) return null;
        var t = new TimeSpan(h, m, s);
        return t < TimeSpan.Zero || t > TimeSpan.FromDays(1) ? null : t;
    }

    /// <summary>
    /// The calendar's IANA zone. On Linux (the container editions) IANA ids resolve directly. On Windows with invariant
    /// globalization (Directory.Build.props) there is no ICU to map IANA ids, so the common zones are mapped to their
    /// Windows ids here; an unknown zone counts in UTC.
    /// </summary>
    private static TimeZoneInfo Zone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return TimeZoneInfo.Utc;
        if (Find(id) is { } direct) return direct;
        return WindowsIds.TryGetValue(id, out var windows) && Find(windows) is { } mapped ? mapped : TimeZoneInfo.Utc;
    }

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

    /// <summary>IANA to Windows ids of the common zones (CLDR windowsZones), used only where the runtime cannot map IANA ids itself.</summary>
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
        ["Pacific/Auckland"] = "New Zealand Standard Time", ["Africa/Johannesburg"] = "South Africa Standard Time", ["UTC"] = "UTC", ["Etc/UTC"] = "UTC",
    };
}

/// <summary>
/// Run 4 R1a (PLN-09, PEN-01): a site's calendar view (zone, weekly pattern, exceptions with their Run 4 exclusion fields) for
/// <see cref="SiteDateMath"/> and ComputeDue. Read without a sites.view check: the caller has already been authorized for the action
/// (clock templates: clocks.administer on all sites; clocks on an order: the order's site). Null when the site is not in the organization.
/// </summary>
public interface ISiteCalendarReader
{
    Task<CalendarView?> ForSiteAsync(Guid siteId, CancellationToken ct = default);
}

/// <summary>
/// The DI extension point the response clock (job and work order view) uses to count business minutes at a site
/// (R1b contract section 1; implemented in Modules.Tenancy over the site's business calendar, read without a sites.view
/// check because the caller has already been authorized for the record it is timing).
/// </summary>
public interface IBusinessClock
{
    /// <summary>The site's calendar through <see cref="BusinessClock.WorkingMinutes"/>; null when the site has no calendar.</summary>
    Task<decimal?> WorkingMinutesAsync(Guid siteId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);

    /// <summary>
    /// The site's calendar loaded once as a counter of working minutes (for clocks that count several spans); null when the
    /// site has no calendar (no pattern), so the caller falls back to wall time.
    /// </summary>
    Task<Func<DateTimeOffset, DateTimeOffset, decimal>?> CounterAsync(Guid siteId, CancellationToken ct = default);
}
