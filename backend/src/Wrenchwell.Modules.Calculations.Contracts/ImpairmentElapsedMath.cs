namespace Wrenchwell.Modules.Calculations;

// Run 13b R2 (HR8): the arithmetic lives in the Calculations contracts assembly so the calculation (Wrenchwell.Modules.Calculations) and a pack
// module's reads share ONE implementation (a module references contracts only); the namespace is the calculations namespace on purpose.

/// <summary>
/// Run 13b R2 (HR8, RC5, HCF-25; DI4): the elapsed time of an interval between two stored instants, in whole seconds (UTC instant subtraction,
/// so a daylight-saving change never adds or removes an hour), whole minutes truncated for display, and whether it is MORE than a limit of whole
/// hours (strictly: exactly the limit is not over, one second more is). Integers only; no float, no model, no clock of its own.
/// </summary>
public static class ImpairmentElapsedMath
{
    private const long SecondsPerMinute = 60; // arithmetic units, not a regulatory figure
    private const long SecondsPerHour = 3600;

    public sealed record Elapsed(long ElapsedSeconds, long ElapsedMinutes, bool OverLimit);

    /// <summary>The interval from <paramref name="startAt"/> to <paramref name="endAt"/> (an open interval runs to <paramref name="now"/>).</summary>
    public static Elapsed Compute(DateTimeOffset startAt, DateTimeOffset? endAt, DateTimeOffset now, int limitHours)
    {
        if (limitHours <= 0) throw new ArgumentOutOfRangeException(nameof(limitHours), "The limit is a whole number of hours greater than 0.");
        if (endAt is { } given && given < startAt) throw new ArgumentException("The end must not be before the start.", nameof(endAt));
        var end = endAt ?? now;
        var seconds = Math.Max(0L, (end.UtcTicks - startAt.UtcTicks) / TimeSpan.TicksPerSecond); // an open interval read before its start is 0
        return new Elapsed(seconds, seconds / SecondsPerMinute, seconds > limitHours * SecondsPerHour);
    }
}
