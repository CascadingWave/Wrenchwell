using Wrenchwell.Modules.Meters.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Meters;

/// <summary>A current (counted) reading next to a new one, inside the same epoch.</summary>
public sealed record Neighbour(Guid Id, decimal Value, DateTimeOffset ObservedAt);

public enum ReadingClass
{
    Normal,
    Decrease,
    Rollover,
    Conflict,
}

/// <summary>What the rules decided for a new reading; <see cref="Delta"/> is the usage since the predecessor when known.</summary>
public sealed record ReadingVerdict(ReadingClass Class, decimal? Delta, string? Explanation)
{
    public IReadOnlyList<string> Flags => Class switch
    {
        ReadingClass.Decrease => [ReadingFlags.Decrease],
        ReadingClass.Conflict => [ReadingFlags.Conflict],
        _ => [],
    };
}

/// <summary>
/// The deterministic reading rules (AST-22, PLT-34; calculations are code, never a model, DI4). Pure: the caller finds
/// the neighbours (the counted readings just before and just after the observed time, and one at the same time) inside
/// the epoch the reading falls in.
/// <list type="bullet">
/// <item>A gauge goes up and down: every reading is normal.</item>
/// <item>A cumulative reading below its predecessor is a rollover when the meter has a rollover value, the reading is the
/// latest, and the wrapped usage (rollover value - predecessor + reading) is under half the register: an odometer
/// at 999,990 reading 15 has wrapped, one at 400,000 reading 15 has not (that would be 600,015 miles since the last reading). Otherwise it is a decrease.</item>
/// <item>A cumulative reading above its successor (an out-of-order reading that does not fit), or one at the same observed
/// time with a different value, is a conflict.</item>
/// </list>
/// Flagged readings are stored but do not count until a reason supersedes them.
/// </summary>
public static class ReadingRules
{
    /// <summary>A wrap is believed only when the usage it implies is under this share of the register.</summary>
    public const decimal RolloverWindowShare = 0.5m;

    public static ReadingVerdict Classify(string kind, decimal value, decimal? rolloverValue, Neighbour? predecessor, Neighbour? successor, Neighbour? sameTime)
    {
        if (kind != MeterKinds.Cumulative) return new ReadingVerdict(ReadingClass.Normal, null, null);
        if (sameTime is not null && sameTime.Value != value)
        {
            return new ReadingVerdict(ReadingClass.Conflict, null, $"Another reading at the same time says {Format(sameTime.Value)}.");
        }

        if (predecessor is not null && value < predecessor.Value)
        {
            if (successor is null && rolloverValue is { } r && IsWrap(predecessor.Value, value, r))
            {
                return new ReadingVerdict(ReadingClass.Rollover, r - predecessor.Value + value, $"Rolled over past {Format(r)}.");
            }

            return new ReadingVerdict(ReadingClass.Decrease, null, $"Lower than the previous reading of {Format(predecessor.Value)}.");
        }

        if (successor is not null && value > successor.Value)
        {
            return new ReadingVerdict(ReadingClass.Conflict, null, $"Higher than the later reading of {Format(successor.Value)}.");
        }

        return new ReadingVerdict(ReadingClass.Normal, predecessor is null ? null : value - predecessor.Value, null);
    }

    /// <summary>
    /// PMS-20 AC5 (fork K75, M050): is a normal cumulative reading an outlier? <paramref name="previousNewestFirst"/> are the
    /// counted readings of the epoch observed before it, newest first (at most <paramref name="minReadings"/> are used). With
    /// fewer than <paramref name="minReadings"/> previous readings (or fewer than two, so no rise can be averaged) nothing is
    /// flagged; a meter whose previous readings did not rise has no average to compare with and is not flagged either. Otherwise
    /// the reading is an outlier when its rise from the newest previous reading is more than <paramref name="factor"/> times the
    /// average rise between those previous readings. Both numbers are rule data (meters.readings), never literals here.
    /// Returns null when not an outlier, else the plain-words reason stored in flag_reason.
    /// </summary>
    [RuleGoverned]
    public static string? OutlierReason(decimal value, IReadOnlyList<Neighbour> previousNewestFirst, decimal factor, int minReadings)
    {
        var window = previousNewestFirst.Take(minReadings).ToList();
        if (window.Count < minReadings || window.Count <= 1) return null;
        var newest = window[0];
        var oldest = window[^1];
        var average = (newest.Value - oldest.Value) / (window.Count - 1);
        if (average <= decimal.Zero) return null;
        var rise = value - newest.Value;
        if (rise <= factor * average) return null;
        return $"Possible outlier: the rise of {Format(rise)} since the previous reading of {Format(newest.Value)} is more than {Format(factor)} times "
               + $"the average rise of {Format(average)} over the previous {window.Count} readings. Confirm or correct it before it counts.";
    }

    public static bool IsWrap(decimal previous, decimal value, decimal rolloverValue) =>
        previous <= rolloverValue && value < previous && rolloverValue - previous + value < rolloverValue * RolloverWindowShare;

    /// <summary>
    /// The starting offset of the epoch that follows a rollover or a replacement, so total life continues:
    /// lifetime = offset + register value. A rollover adds the register size (or, when unknown, the last value: no
    /// usage is counted across an unknown wrap); a replacement keeps lifetime flat at the swap.
    /// </summary>
    public static decimal NextOffset(string reason, decimal currentOffset, decimal lastValue, decimal firstValueOfNewEpoch, decimal? rolloverValue) => reason switch
    {
        ResolveReasons.Rollover => currentOffset + (rolloverValue ?? lastValue),
        _ => currentOffset + lastValue - firstValueOfNewEpoch,
    };

    public static string Format(decimal v) => v.ToString("#,0.######", System.Globalization.CultureInfo.InvariantCulture);
}
