using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Tests.Unit;

/// <summary>Asset rules at the cheapest layer (round R4): derived downtime (AST-15), tag and serial normalization (AST-05), similar names and naming conventions (AST-06).</summary>
public sealed class AssetRulesTests
{
    private static readonly DateTimeOffset Day = new(2026, 10, 29, 0, 0, 0, TimeSpan.Zero);

    private static (string, string, DateTimeOffset, DateTimeOffset, string?) E(string from, string to, double hour, string? reason = null) =>
        (from, to, Day.AddHours(hour), Day.AddHours(hour).AddMinutes(4), reason);

    [Fact] // AST-15 S2: 08:00 to 14:30 is 6.5 hours, derived from the two events
    public void AST15_S2_GivenOutOfServiceFrom8To1430_WhenDerived_Then6Point5Hours()
    {
        var d = AssetService.DeriveDowntime([E("in_service", "out_of_service", 8, "Seal leak"), E("out_of_service", "in_service", 14.5, "Repaired")]);
        var only = Assert.Single(d);
        Assert.Equal(6.5m, only.Hours);
        Assert.Equal("Seal leak", only.Reason);
    }

    [Fact] // AST-15 S5: a second out-of-service while out changes the reason of the open interval; an open interval has no end and no hours
    public void AST15_S5_GivenSecondOutOfService_WhenDerived_ThenOneOpenIntervalWithNewReason()
    {
        var d = AssetService.DeriveDowntime([E("in_service", "out_of_service", 8, "Breakdown"), E("out_of_service", "out_of_service", 9, "Awaiting parts")]);
        var only = Assert.Single(d);
        Assert.Null(only.End);
        Assert.Null(only.Hours);
        Assert.Equal("Awaiting parts", only.Reason);
    }

    [Fact] // events arrive out of order (a back-dated entry) and through standby: ordered by effective time; standby is not downtime
    public void AST15_GivenOutOfOrderEventsAndStandby_WhenDerived_ThenOrderedByEffectiveTimeAndStandbyExcluded()
    {
        var d = AssetService.DeriveDowntime([
            E("standby", "in_service", 20), E("in_service", "standby", 18), E("out_of_service", "in_service", 10), E("in_service", "out_of_service", 9),
            E("in_service", "out_of_service", 21), E("out_of_service", "retired", 23.25),
        ]);
        Assert.Equal([1m, 2.25m], d.Select(x => x.Hours!.Value).ToArray());
    }

    [Fact] // boundary: zero-length interval and no events at all
    public void AST15_GivenZeroLengthAndEmpty_WhenDerived_ThenZeroHoursAndNoIntervals()
    {
        Assert.Equal(0m, Assert.Single(AssetService.DeriveDowntime([E("in_service", "out_of_service", 8), E("out_of_service", "in_service", 8)])).Hours);
        Assert.Empty(AssetService.DeriveDowntime([]));
    }

    [Theory] // AST-05 S2: tags compare after trimming, collapsing spaces and ignoring case
    [InlineData("P-101", "p-101 ")]
    [InlineData("Pump  101", " pump 101")]
    [InlineData("AB\tC", "ab c")]
    public void AST05_S2_GivenTagVariants_WhenNormalized_ThenEqual(string a, string b) => Assert.Equal(AssetService.NormalizeTag(a), AssetService.NormalizeTag(b));

    [Theory] // AST-05 S5: placeholder serials are not serials (no duplicate warning on "N/A")
    [InlineData("N/A", null)]
    [InlineData("  unknown ", null)]
    [InlineData("0", null)]
    [InlineData(null, null)]
    [InlineData(" SN-9 ", "sn-9")]
    public void AST05_S5_GivenSerial_WhenNormalized_ThenPlaceholdersDropped(string? serial, string? expected) => Assert.Equal(expected, AssetService.NormalizeSerial(serial));

    [Theory] // AST-06 S2: names that differ only by case, spacing or punctuation are similar
    [InlineData("Feed Pump 1", "feed pump 1", true)]
    [InlineData("Feed-Pump 1", "feed pump1", true)]
    [InlineData("Feed Pump 1", "Feed Pump 2", false)]
    public void AST06_S2_GivenNames_WhenKeyed_ThenSimilarityDecided(string a, string b, bool similar) => Assert.Equal(similar, AssetService.NameKey(a) == AssetService.NameKey(b));

    [Fact] // the planned timeline source list names the later sources the screen reports as not yet available (AST-25 S2)
    public void AST25_S2_GivenPlannedSources_ThenWorkOrdersAndInspectionsArePlanned()
    {
        Assert.Contains(TimelineEventTypes.WorkOrder, TimelineEventTypes.Planned);
        Assert.Contains(TimelineEventTypes.Inspection, TimelineEventTypes.Planned);
        Assert.Equal(TimelineEventTypes.Planned.Length, TimelineEventTypes.Planned.Distinct().Count());
    }
}
