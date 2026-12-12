using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Modules.Scheduling.Contracts;

/// <summary>
/// Where an instance stands for the due-date rules: the date the PM became active for it (<see cref="ActivationDate"/>), the due date
/// of the previous cycle (<see cref="LastDue"/>, null before the first) and the last completion (<see cref="LastCompletion"/>, null when
/// never completed). All site-local dates.
/// </summary>
public sealed record PmAnchorState(DateOnly ActivationDate, DateOnly? LastDue, DateOnly? LastCompletion);

/// <summary>
/// The PM due-date rules (Functional Spec PM v1 section 5.1, 5.4; PMS-02, PMS-03, PMS-07, PMS-15; Addendum D5, D9). Pure: no clock, no
/// database; all arithmetic through SiteDateMath (month-end clamp to the anchor day, 12-month years, no 24 h arithmetic).
/// <list type="bullet">
/// <item>Fixed: the first anchor occurrence (anchor + k x interval, k = 0, 1, ...) strictly after <see cref="PmAnchorState.LastDue"/>, or on or
/// after the activation date for the first cycle. A weekdays pattern takes the first listed weekday on or after that occurrence; an nth-weekday
/// pattern takes the nth (or last, -1) such weekday of that occurrence's month.</item>
/// <item>Floating: last completion + interval, kept inside [completion + WindowMinDays, completion + WindowMaxDays] when given; before any
/// completion: the anchor date when given, else activation + interval.</item>
/// <item>Several triggers (OR): the earliest target wins; <see cref="PmDue.FiredBy"/> lists the 0-based indexes of every trigger due that same day.</item>
/// <item>Season (PMS-15): a target outside the allowed months is deferred to the first day of the next allowed month (wrap over the year end works).</item>
/// <item>Hard maximum (PMS-03): latest allowed = (last completion, else activation date) + the maximum; effective due = the earlier of the
/// (season-adjusted) target and the latest allowed; never moved by the season, exclusions or the board.</item>
/// </list>
/// </summary>
public static class PmCalendar
{
    private const int SearchLimit = 100_000;
    private const int MaxPreview = 60;

    public static PmDue Next(PmDueRule rule, PmAnchorState state)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(state);
        var triggers = rule.Triggers ?? [];
        if (triggers.Count == 0) throw new PmRuleException("triggers", "Add at least one trigger.");
        var dues = triggers.Select(t => TriggerDue(t, state)).ToList();
        var target = dues.Min();
        var fired = dues.Select((d, i) => (d, i)).Where(x => x.d == target).Select(x => x.i).ToList();
        var deferred = false;
        if (rule.SeasonMonths is { Count: > 0 } season && !season.Contains(target.Month))
        {
            target = SeasonStart(target, season);
            deferred = true;
        }

        var latest = LatestAllowed(rule.HardMax, state);
        var hardMaxWon = latest is { } l && l < target;
        return new PmDue(target, latest, hardMaxWon ? latest!.Value : target, fired, hardMaxWon, deferred);
    }

    public static IReadOnlyList<PmDue> Preview(PmDueRule rule, PmAnchorState state, int count)
    {
        var n = Math.Clamp(count, 1, MaxPreview);
        var list = new List<PmDue>(n);
        var s = state;
        for (var i = 0; i < n; i++)
        {
            var d = Next(rule, s);
            list.Add(d);
            s = s with { LastDue = d.EffectiveDue, LastCompletion = d.EffectiveDue };
        }

        return list;
    }

    public static DateOnly? LatestAllowed(HardMaximum? hardMax, PmAnchorState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (hardMax is null) return null;
        return Add(state.LastCompletion ?? state.ActivationDate, hardMax.Value, hardMax.Unit, null);
    }

    public static IReadOnlyDictionary<string, string> Validate(CalendarTrigger trigger, int maxIntervalCount)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        var e = new Dictionary<string, string>(StringComparer.Ordinal);
        if (trigger.IntervalN < 1 || trigger.IntervalN > maxIntervalCount) e["intervalN"] = $"The interval is 1 to {maxIntervalCount}.";
        if (!PmIntervalUnits.All.Contains(trigger.IntervalUnit)) e["intervalUnit"] = "Choose days, weeks, months or years.";
        if (trigger.Mode is not (PmCalendarModes.Fixed or PmCalendarModes.Floating)) e["mode"] = "Choose fixed or floating.";
        if (trigger.Mode == PmCalendarModes.Fixed && trigger.AnchorDate is null) e["anchorDate"] = "A fixed schedule needs its anchor date.";
        if (trigger.AnchorDayOfMonth is { } ad && (ad < 1 || ad > 31)) e["anchorDayOfMonth"] = "The anchor day is 1 to 31.";
        if (trigger.Weekdays is { } wd && (wd.Count == 0 || wd.Any(d => d < 0 || d > 6) || wd.Distinct().Count() != wd.Count)) e["weekdays"] = "Choose weekdays (each once).";
        if (trigger.NthWeekday is { } nth)
        {
            if (nth is not (-1 or 1 or 2 or 3 or 4)) e["nthWeekday"] = "Choose first to fourth, or last.";
            if (trigger.NthWeekdayDay is not (>= 0 and <= 6)) e["nthWeekdayDay"] = "Choose the weekday.";
            if (trigger.IntervalUnit != PmIntervalUnits.Months) e["nthWeekday"] = "The nth weekday pattern needs a monthly interval.";
        }
        else if (trigger.NthWeekdayDay is not null) e["nthWeekday"] = "Choose which weekday of the month.";

        if (trigger.Weekdays is not null && trigger.NthWeekday is not null) e["weekdays"] = "Use either weekdays or the nth weekday, not both.";
        if (trigger.WindowMinDays is < 0) e["windowMinDays"] = "The window cannot be negative.";
        if (trigger.WindowMaxDays is < 0) e["windowMaxDays"] = "The window cannot be negative.";
        if (trigger.WindowMinDays is { } min && trigger.WindowMaxDays is { } max && min > max) e["windowMaxDays"] = "The latest day must not be before the earliest day.";
        return e;
    }

    public static IReadOnlyDictionary<string, string> ValidateHardMax(int? value, string? unit, int maxIntervalCount)
    {
        var e = new Dictionary<string, string>(StringComparer.Ordinal);
        if (value is null || value < 1 || value > maxIntervalCount) e["hardMaxValue"] = $"The hard maximum is 1 to {maxIntervalCount}.";
        if (unit is null || !PmIntervalUnits.All.Contains(unit)) e["hardMaxUnit"] = "Choose days, weeks, months or years.";
        return e;
    }

    public static IReadOnlyDictionary<string, string> ValidateSeason(IReadOnlyList<int>? months)
    {
        var e = new Dictionary<string, string>(StringComparer.Ordinal);
        if (months is null) return e;
        if (months.Count == 0) e["seasonMonths"] = "Choose at least one month, or no season.";
        else if (months.Any(m => m < 1 || m > 12)) e["seasonMonths"] = "Months are 1 to 12.";
        else if (months.Distinct().Count() != months.Count) e["seasonMonths"] = "Choose each month once.";
        return e;
    }

    public static string? SeasonConflict(IReadOnlyList<int>? seasonMonths, HardMaximum? hardMax)
    {
        if (seasonMonths is not { Count: > 0 and < 12 } || hardMax is null) return null;
        var allowed = seasonMonths.ToHashSet();
        // the longest run of excluded months (circular), measured in days of a non-leap year (February 28 days: the shortest gap)
        var longestGap = 0;
        var longestRun = (From: 0, To: 0);
        for (var start = 1; start <= 12; start++)
        {
            var prev = start == 1 ? 12 : start - 1;
            if (allowed.Contains(start) || !allowed.Contains(prev)) continue; // a run starts after an allowed month
            var days = 0;
            var m = start;
            var last = start;
            while (!allowed.Contains(m))
            {
                days += DateTime.DaysInMonth(2027, m);
                last = m;
                m = m == 12 ? 1 : m + 1;
            }

            if (days + 1 > longestGap)
            {
                longestGap = days + 1;
                longestRun = (start, last);
            }
        }

        if (longestGap == 0) return null;
        var maxDays = MinimumDays(hardMax);
        if (maxDays >= longestGap) return null;
        var names = System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat;
        return $"The season leaves {longestGap} days without an allowed date ({names.GetMonthName(longestRun.From)} to {names.GetMonthName(longestRun.To)}), " +
               $"longer than the hard maximum of {hardMax.Value} {hardMax.Unit}. Widen the season so that no gap is longer than the maximum.";
    }

    private static int MinimumDays(HardMaximum hardMax)
    {
        // the fewest days the maximum can span, over every month start of a non-leap year
        var min = int.MaxValue;
        for (var m = 1; m <= 12; m++)
        {
            var d = new DateOnly(2027, m, 28);
            var start = new DateOnly(2027, m, 1);
            min = Math.Min(min, SiteDateMath.DaysBetween(start, Add(start, hardMax.Value, hardMax.Unit, null)));
            min = Math.Min(min, SiteDateMath.DaysBetween(d, Add(d, hardMax.Value, hardMax.Unit, null)));
        }

        return min;
    }

    private static DateOnly TriggerDue(CalendarTrigger t, PmAnchorState state)
    {
        if (t.Mode == PmCalendarModes.Floating)
        {
            if (state.LastCompletion is not { } done) return t.AnchorDate ?? Add(state.ActivationDate, t.IntervalN, t.IntervalUnit, null);
            var raw = Add(done, t.IntervalN, t.IntervalUnit, null);
            if (t.WindowMinDays is { } min && raw < done.AddDays(min)) raw = done.AddDays(min);
            if (t.WindowMaxDays is { } max && raw > done.AddDays(max)) raw = done.AddDays(max);
            return raw;
        }

        var anchor = t.AnchorDate ?? throw new PmRuleException("anchorDate", "A fixed schedule needs its anchor date.");
        var anchorDay = t.AnchorDayOfMonth ?? anchor.Day;
        for (var k = 0; k < SearchLimit; k++)
        {
            var occurrence = Add(anchor, checked(k * t.IntervalN), t.IntervalUnit, anchorDay);
            var due = Pattern(t, occurrence);
            var ok = state.LastDue is { } last ? due > last : due >= state.ActivationDate;
            if (ok) return due;
        }

        throw new PmRuleException("triggers", "No due date could be found for this trigger.");
    }

    private static DateOnly Pattern(CalendarTrigger t, DateOnly occurrence)
    {
        if (t.Weekdays is { Count: > 0 } days)
        {
            var d = occurrence;
            for (var i = 0; i < 7; i++, d = d.AddDays(1))
            {
                if (days.Contains((int)d.DayOfWeek)) return d;
            }
        }

        if (t.NthWeekday is { } nth && t.NthWeekdayDay is { } wd)
        {
            var first = new DateOnly(occurrence.Year, occurrence.Month, 1);
            if (nth > 0)
            {
                var offset = (wd - (int)first.DayOfWeek + 7) % 7;
                return first.AddDays(offset + (7 * (nth - 1)));
            }

            var lastDay = new DateOnly(occurrence.Year, occurrence.Month, DateTime.DaysInMonth(occurrence.Year, occurrence.Month));
            var back = ((int)lastDay.DayOfWeek - wd + 7) % 7;
            return lastDay.AddDays(-back);
        }

        return occurrence;
    }

    private static DateOnly SeasonStart(DateOnly date, IReadOnlyList<int> season)
    {
        var d = new DateOnly(date.Year, date.Month, 1);
        for (var i = 0; i < 12; i++)
        {
            d = d.AddMonths(1);
            if (season.Contains(d.Month)) return d;
        }

        return date;
    }

    /// <summary>A date plus n intervals of a unit (days, weeks, months clamped to the month end, 12-month years).</summary>
    public static DateOnly AddInterval(DateOnly date, int n, string unit) => Add(date, n, unit, null);

    internal static DateOnly Add(DateOnly date, int n, string unit, int? anchorDay) => unit switch
    {
        PmIntervalUnits.Days => date.AddDays(n),
        PmIntervalUnits.Weeks => date.AddDays(checked(n * 7)),
        PmIntervalUnits.Months => SiteDateMath.AddMonths(date, n, anchorDay),
        PmIntervalUnits.Years => SiteDateMath.AddYears(date, n, anchorDay),
        _ => throw new PmRuleException("intervalUnit", "Choose days, weeks, months or years."),
    };
}
