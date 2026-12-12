using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R1b (QA, red first): the versioned upsert of a pack_default retention floor (S1, S23; spec 2.3.4; SAF-14 AC4; F542): a newer content
/// version may raise the floor, never lower or remove it. Refusal: retention_floor_lowered "A newer version cannot lower the retention floor of a
/// retained record type (36 months)" (the current floor named in its own unit). Months and years compare exactly (1 year = 12 months); days
/// compare with days.
/// </summary>
public sealed class RetentionFloorMonotonicTests
{
    private static readonly RetentionFloor Months36 = new(36, "month");

    private static void Lowered(RetentionFloorVerdict v, string named)
    {
        Assert.False(v.Allowed, "expected retention_floor_lowered");
        Assert.Equal(RetentionFloorRule.Lowered, v.Code);
        Assert.Equal($"A newer version cannot lower the retention floor of a retained record type ({named})", v.Message);
    }

    [Fact] // SAF-14-AC4: 36 months then 24 months: refused retention_floor_lowered naming 36 months
    public void SAF14_AC4_Given36MonthsThen24_WhenChecked_ThenLowered() =>
        Lowered(RetentionFloorRule.Check(Months36, new RetentionFloor(24, "month")), "36 months");

    [Fact] // SAF-14-AC4: 36 months then 48 months: allowed (raised)
    public void SAF14_AC4_Given36MonthsThen48_WhenChecked_ThenAllowed()
    {
        var v = RetentionFloorRule.Check(Months36, new RetentionFloor(48, "month"));
        Assert.True(v.Allowed, v.Message);
        Assert.Null(v.Code);
    }

    [Fact] // boundary: equal floors in another unit (36 months = 3 years) are allowed; 35 months under 3 years is lowered and names "3 years"
    public void Boundary_GivenMonthsAndYears_WhenChecked_ThenExactComparison()
    {
        Assert.True(RetentionFloorRule.Check(Months36, new RetentionFloor(3, "year")).Allowed);
        Assert.True(RetentionFloorRule.Check(Months36, new RetentionFloor(36, "month")).Allowed);
        Lowered(RetentionFloorRule.Check(new RetentionFloor(3, "year"), new RetentionFloor(35, "month")), "3 years");
        Lowered(RetentionFloorRule.Check(Months36, new RetentionFloor(35, "month")), "36 months");
    }

    [Fact] // singular unit in the message: 1 year
    public void Message_GivenOneYear_WhenLowered_ThenSingularUnit() =>
        Lowered(RetentionFloorRule.Check(new RetentionFloor(1, "year"), new RetentionFloor(6, "month")), "1 year");

    [Fact] // days compare with days: 30 days then 29 days is lowered; then 31 days is allowed
    public void Boundary_GivenDays_WhenChecked_ThenCompared()
    {
        Lowered(RetentionFloorRule.Check(new RetentionFloor(30, "day"), new RetentionFloor(29, "day")), "30 days");
        Assert.True(RetentionFloorRule.Check(new RetentionFloor(30, "day"), new RetentionFloor(31, "day")).Allowed);
    }

    [Fact] // removing a floor is lowering it; a type with no floor yet may get one
    public void Removal_GivenFloorThenNone_WhenChecked_ThenLowered_AndNoneThenAnyAllowed()
    {
        Lowered(RetentionFloorRule.Check(Months36, null), "36 months");
        Assert.True(RetentionFloorRule.Check(null, new RetentionFloor(12, "month")).Allowed);
        Assert.True(RetentionFloorRule.Check(null, null).Allowed);
    }
}
