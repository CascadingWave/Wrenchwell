using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Calendar arithmetic of the snapshot periods (R 6.1; site-local dates, R 2.5): a day, a week from Monday to Sunday, a calendar month. A
/// period is closed when its last day is before today in the zone that owns it. No threshold here: only the calendar.
/// </summary>
public static class KpiPeriods
{
    private const int DaysPerWeek = 7;

    public static bool IsKind(string? kind) => kind is Run6ReportingValues.PeriodDay or Run6ReportingValues.PeriodWeek or Run6ReportingValues.PeriodMonth;

    public static DateOnly StartOf(string kind, DateOnly date) => kind switch
    {
        Run6ReportingValues.PeriodWeek => SiteDateMath.StartOfWeek(date),
        Run6ReportingValues.PeriodMonth => new DateOnly(date.Year, date.Month, 1),
        _ => date,
    };

    public static DateOnly EndOf(string kind, DateOnly start) => kind switch
    {
        Run6ReportingValues.PeriodWeek => start.AddDays(DaysPerWeek - 1),
        Run6ReportingValues.PeriodMonth => start.AddMonths(1).AddDays(-1),
        _ => start,
    };

    public static DateOnly Previous(string kind, DateOnly start) => kind switch
    {
        Run6ReportingValues.PeriodWeek => start.AddDays(-DaysPerWeek),
        Run6ReportingValues.PeriodMonth => start.AddMonths(-1),
        _ => start.AddDays(-1),
    };

    /// <summary>The start of the most recent closed period of <paramref name="kind"/> on <paramref name="today"/>.</summary>
    public static DateOnly LastClosed(string kind, DateOnly today) => Previous(kind, StartOf(kind, today));

    public static bool IsAligned(string kind, DateOnly start) => StartOf(kind, start) == start;

    /// <summary>The instant a site-local date ends (the start of the next local day).</summary>
    public static DateTimeOffset EndInstant(DateOnly date, string zone) => SiteDateMath.StartOfLocalDay(date.AddDays(1), zone);

    /// <summary>The <paramref name="count"/> most recent closed periods, oldest first.</summary>
    public static List<DateOnly> Window(string kind, DateOnly today, int count)
    {
        var starts = new List<DateOnly>();
        var s = LastClosed(kind, today);
        for (var i = 0; i < count; i++)
        {
            starts.Add(s);
            s = Previous(kind, s);
        }

        starts.Reverse();
        return starts;
    }
}
