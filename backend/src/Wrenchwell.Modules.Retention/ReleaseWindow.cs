using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Modules.Retention;

/// <summary>Run 14 R5 (spec 3.1, RR18): the release window arithmetic of the sign precondition calc_clear_window (the one copy is <see cref="ReleaseWindowMath"/>).</summary>
public static class ReleaseWindow
{
    public static IReadOnlyList<ReleasePeriod> Periods(DateOnly start, int periods, int periodMonths) => ReleaseWindowMath.Periods(start, periods, periodMonths);

    public static bool IsComplete(DateOnly start, int periods, int periodMonths, DateOnly releaseOn) => ReleaseWindowMath.IsComplete(start, periods, periodMonths, releaseOn);

    public static string? Decide(DateOnly start, int periods, int periodMonths, DateOnly releaseOn, string[] results, bool openExceedanceInWindow) =>
        ReleaseWindowMath.Decide(start, periods, periodMonths, releaseOn, results, openExceedanceInWindow);
}
