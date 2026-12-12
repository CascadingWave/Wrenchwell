using Wrenchwell.Modules.Meters;
using Wrenchwell.Modules.Meters.Contracts;

namespace Wrenchwell.Tests.Unit;

/// <summary>The meter reading rules at the cheapest layer (round R5, AST-22, PLT-34): decrease, rollover, conflict and the epoch offsets that keep total life continuous.</summary>
public sealed class MeterRulesTests
{
    private static readonly DateTimeOffset T = new(2026, 10, 30, 8, 0, 0, TimeSpan.Zero);

    private static Neighbour N(decimal v, double hours = 0) => new(Guid.NewGuid(), v, T.AddHours(hours));

    [Fact] // AST-22 S2 / PLT-34 AC3: a cumulative meter at 1200 h reading 1100 h is a decrease, flagged
    public void AST22_S2_GivenCumulativeAt1200_When1100Arrives_ThenDecreaseFlagged()
    {
        var v = ReadingRules.Classify(MeterKinds.Cumulative, 1100m, null, N(1200m, -1), null, null);
        Assert.Equal(ReadingClass.Decrease, v.Class);
        Assert.Equal([ReadingFlags.Decrease], v.Flags);
        Assert.Null(v.Delta);
    }

    [Fact] // a gauge goes up and down: never a decrease
    public void AST22_GivenGauge_WhenLowerValueArrives_ThenNormal()
    {
        var v = ReadingRules.Classify(MeterKinds.Gauge, 5m, null, N(30m, -1), N(1m, 1), null);
        Assert.Equal(ReadingClass.Normal, v.Class);
        Assert.Empty(v.Flags);
    }

    [Fact] // rollover: an odometer of 1,000,000 at 999,990 reading 15 has wrapped; usage 25
    public void AST22_Rollover_GivenRegisterNearTop_WhenSmallValueArrives_ThenRolloverWithWrappedDelta()
    {
        var v = ReadingRules.Classify(MeterKinds.Cumulative, 15m, 1_000_000m, N(999_990m, -1), null, null);
        Assert.Equal(ReadingClass.Rollover, v.Class);
        Assert.Equal(25m, v.Delta);
        Assert.Empty(v.Flags);
    }

    [Theory] // not a wrap: the implied usage is half the register or more, or the meter has no rollover value, or a later reading exists
    [InlineData(400_000, 15, 1_000_000)]
    [InlineData(500_015, 15, 1_000_000)]
    [InlineData(999_990, 15, null)]
    public void AST22_Rollover_GivenImplausibleWrap_WhenLowerValueArrives_ThenDecrease(int previous, int value, int? rollover)
    {
        var v = ReadingRules.Classify(MeterKinds.Cumulative, value, rollover, N(previous, -1), null, null);
        Assert.Equal(ReadingClass.Decrease, v.Class);
    }

    [Fact] // a lower out-of-order reading with a later reading present is a decrease, never a wrap
    public void AST22_Rollover_GivenSuccessor_WhenLowerValueArrives_ThenDecrease()
    {
        var v = ReadingRules.Classify(MeterKinds.Cumulative, 15m, 1_000_000m, N(999_990m, -1), N(999_995m, 1), null);
        Assert.Equal(ReadingClass.Decrease, v.Class);
    }

    [Fact] // AST-22 S4: 08:00 = 100 and 10:00 = 120; 09:00 = 110 arriving last fits between: normal, delta 10
    public void AST22_S4_GivenReadingsAt8And10_When9FitsBetween_ThenNormal()
    {
        var v = ReadingRules.Classify(MeterKinds.Cumulative, 110m, null, N(100m, 0), N(120m, 2), null);
        Assert.Equal(ReadingClass.Normal, v.Class);
        Assert.Equal(10m, v.Delta);
    }

    [Fact] // an out-of-order reading higher than its successor does not fit: conflict
    public void AST22_S4_GivenReadingsAt8And10_When9IsAboveTheLater_ThenConflict()
    {
        var v = ReadingRules.Classify(MeterKinds.Cumulative, 130m, null, N(100m, 0), N(120m, 2), null);
        Assert.Equal(ReadingClass.Conflict, v.Class);
        Assert.Equal([ReadingFlags.Conflict], v.Flags);
    }

    [Fact] // the same observed time with a different value is a conflict; the same value is normal
    public void AST22_GivenSameObservedTime_WhenValueDiffers_ThenConflict()
    {
        Assert.Equal(ReadingClass.Conflict, ReadingRules.Classify(MeterKinds.Cumulative, 101m, null, null, null, N(100m)).Class);
        Assert.Equal(ReadingClass.Normal, ReadingRules.Classify(MeterKinds.Cumulative, 100m, null, null, null, N(100m)).Class);
    }

    [Fact] // the first reading of a meter: normal, no delta; zero is a valid cumulative reading (boundary)
    public void AST22_GivenNoNeighbours_WhenFirstReading_ThenNormalWithoutDelta()
    {
        var v = ReadingRules.Classify(MeterKinds.Cumulative, 0m, null, null, null, null);
        Assert.Equal(ReadingClass.Normal, v.Class);
        Assert.Null(v.Delta);
    }

    [Fact] // AST-22 S6: replacement keeps total life flat at the swap; old epoch offset 0 at 4120, new meter starts at 0, then reads 5
    public void AST22_S6_GivenReplacement_WhenNextOffsetComputed_ThenTotalLifeContinues()
    {
        var offset = ReadingRules.NextOffset(ResolveReasons.Replaced, 0m, 4120m, 0m, null);
        Assert.Equal(4120m, offset);
        Assert.Equal(4125m, offset + 5m);
        // a replacement whose first reading is not zero: lifetime at the swap still equals the old lifetime
        Assert.Equal(4120m, ReadingRules.NextOffset(ResolveReasons.Replaced, 0m, 4120m, 30m, null) + 30m);
    }

    [Fact] // a rollover adds the register size; with an unknown register no usage is counted across the wrap
    public void AST22_Rollover_GivenEpochOffsets_WhenRolledOver_ThenOffsetAddsRegister()
    {
        Assert.Equal(1_000_000m, ReadingRules.NextOffset(ResolveReasons.Rollover, 0m, 999_990m, 15m, 1_000_000m));
        Assert.Equal(999_990m, ReadingRules.NextOffset(ResolveReasons.Rollover, 0m, 999_990m, 15m, null));
    }

    [Theory] // the wrap window boundary: exactly half the register is not a wrap
    [InlineData(999_000, 499_000, false)]
    [InlineData(999_000, 498_999, true)]
    [InlineData(1_000_001, 5, false)]
    public void AST22_Rollover_GivenWindowBoundary_WhenChecked_ThenHalfRegisterExcluded(int previous, int value, bool wrap) =>
        Assert.Equal(wrap, ReadingRules.IsWrap(previous, value, 1_000_000m));
}
