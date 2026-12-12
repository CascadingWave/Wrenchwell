using System.Globalization;

namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>One period of a release window: [From, To) in site-local dates (To exclusive).</summary>
public sealed record ReleasePeriod(DateOnly From, DateOnly To);

/// <summary>
/// Run 14 R5 (spec 3.1 window rule, RR18; pack-neutral): the release window of a schedule that started on a date. Periods i = 0..n-1 are
/// [AddMonths(start, i*m), AddMonths(start, (i+1)*m)) with the month-end clamp counted from the START (never chained); the window is complete
/// when the release date is on or after AddMonths(start, n*m). The numbers n and m come from content (the caller reads them); nothing here is a
/// regulatory number. The decision answers null (allowed) or the first refusal code in the order window, exceeding result, unknown result.
/// </summary>
public static class ReleaseWindowMath
{
    public const string WindowNotMet = "release_window_not_met";
    public const string HasExceedance = "release_has_exceedance";
    public const string ResultsUnknown = "release_results_unknown";

    /// <summary>The result states that refuse a release as an exceeding result.</summary>
    public static readonly string[] ExceedingStates = ["exceeds"];

    /// <summary>The result states that refuse a release as not known.</summary>
    public static readonly string[] UnknownStates = ["unknown", "needs_review"];

    /// <summary>Months added from the start's day with the month-end clamp (31 Jan + 1 = 28/29 Feb; + 2 = 31 Mar).</summary>
    public static DateOnly AddMonths(DateOnly start, int months)
    {
        var first = new DateOnly(start.Year, start.Month, 1).AddMonths(months);
        return new DateOnly(first.Year, first.Month, Math.Min(start.Day, DateTime.DaysInMonth(first.Year, first.Month)));
    }

    public static IReadOnlyList<ReleasePeriod> Periods(DateOnly start, int periods, int periodMonths)
    {
        if (periods < 1 || periodMonths < 1) return [];
        return [.. Enumerable.Range(0, periods).Select(i => new ReleasePeriod(AddMonths(start, i * periodMonths), AddMonths(start, (i + 1) * periodMonths)))];
    }

    public static DateOnly End(DateOnly start, int periods, int periodMonths) => AddMonths(start, periods * periodMonths);

    public static bool IsComplete(DateOnly start, int periods, int periodMonths, DateOnly releaseOn) =>
        periods >= 1 && periodMonths >= 1 && releaseOn >= End(start, periods, periodMonths);

    /// <summary>One result as "yyyy-MM-dd|state"; null when it does not parse.</summary>
    public static (DateOnly On, string State)? Parse(string? result)
    {
        if (string.IsNullOrWhiteSpace(result)) return null;
        var bar = result.IndexOf('|', StringComparison.Ordinal);
        if (bar <= 0) return null;
        return DateOnly.TryParseExact(result[..bar], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? (d, result[(bar + 1)..].Trim()) : null;
    }

    /// <summary>Whether a result on <paramref name="on"/> lies inside [start, end of window).</summary>
    public static bool InWindow(DateOnly start, int periods, int periodMonths, DateOnly on) => on >= start && on < End(start, periods, periodMonths);

    public static string? Decide(DateOnly start, int periods, int periodMonths, DateOnly releaseOn, string[] results, bool openExceedanceInWindow)
    {
        if (!IsComplete(start, periods, periodMonths, releaseOn)) return WindowNotMet;
        var inside = (results ?? []).Select(Parse).Where(r => r is { } x && InWindow(start, periods, periodMonths, x.On)).Select(r => r!.Value.State).ToList();
        if (openExceedanceInWindow || inside.Any(s => ExceedingStates.Contains(s, StringComparer.Ordinal))) return HasExceedance;
        if (inside.Any(s => UnknownStates.Contains(s, StringComparer.Ordinal))) return ResultsUnknown;
        return null;
    }
}
