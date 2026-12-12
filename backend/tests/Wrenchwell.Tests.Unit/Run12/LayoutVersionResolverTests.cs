using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R1b (QA, red first): the as-of rule of layouts and notices (spec 2.3.5; SAF-14 AC1; SAF-12 AC6): the version in force is the one with
/// the latest effective_from not after the SITE's local date of the instant. Fixed calendar dates only; the site zone decides the day.
/// </summary>
public sealed class LayoutVersionResolverTests
{
    private const string Chicago = "America/Chicago";

    private static readonly PackDatedVersion[] Layouts = [new(1, new DateOnly(2027, 1, 1)), new(2, new DateOnly(2027, 3, 1))];

    private static DateTimeOffset Utc(int y, int m, int d, int h, int min = 0) => new(y, m, d, h, min, 0, TimeSpan.Zero);

    [Fact] // SAF-14-AC1: EXC-0001 on 2027-02-10 is made under layout 1; EXC-0002 on 2027-03-05 under layout 2
    public void SAF14_AC1_GivenTwoLayouts_WhenResolvedOnEntryDates_ThenOneThenTwo()
    {
        Assert.Equal(1, LayoutVersionResolver.InForce(Layouts, Utc(2027, 2, 10, 15), Chicago));
        Assert.Equal(2, LayoutVersionResolver.InForce(Layouts, Utc(2027, 3, 5, 15), Chicago));
    }

    [Fact] // boundary: 2027-03-01 05:59Z is still 2027-02-28 in Chicago (layout 1); 06:00Z is 2027-03-01 00:00 CST (layout 2)
    public void AsOf_GivenSiteMidnightBoundary_WhenResolved_ThenSiteLocalDateDecides()
    {
        Assert.Equal(1, LayoutVersionResolver.InForce(Layouts, Utc(2027, 3, 1, 5, 59), Chicago));
        Assert.Equal(2, LayoutVersionResolver.InForce(Layouts, Utc(2027, 3, 1, 6, 0), Chicago));
    }

    [Fact] // boundary in another zone: 2027-02-28 15:00Z is already 2027-03-01 00:00 in Tokyo
    public void AsOf_GivenEastZone_WhenResolved_ThenItsLocalDate()
    {
        Assert.Equal(1, LayoutVersionResolver.InForce(Layouts, Utc(2027, 2, 28, 14, 59), "Asia/Tokyo"));
        Assert.Equal(2, LayoutVersionResolver.InForce(Layouts, Utc(2027, 2, 28, 15, 0), "Asia/Tokyo"));
    }

    [Fact] // before the first effective date nothing is in force
    public void AsOf_GivenDateBeforeAnyVersion_WhenResolved_ThenNull() =>
        Assert.Null(LayoutVersionResolver.InForce(Layouts, Utc(2026, 12, 31, 15), Chicago));

    [Fact] // SAF-12-AC6: the notice version 2 effective 2027-06-01 is in force on 2027-06-02 and not on 2027-05-31; order of the input does not matter
    public void SAF12_AC6_GivenNoticeVersionsUnordered_WhenResolved_ThenLatestEffectiveNotAfterToday()
    {
        PackDatedVersion[] notices = [new(2, new DateOnly(2027, 6, 1)), new(1, new DateOnly(2027, 1, 1))];
        Assert.Equal(1, LayoutVersionResolver.InForce(notices, Utc(2027, 5, 31, 15), Chicago));
        Assert.Equal(2, LayoutVersionResolver.InForce(notices, Utc(2027, 6, 2, 14, 0), Chicago));
    }

    [Fact] // a future version loaded early never wins before its date, even when it is the highest number
    public void AsOf_GivenFutureHigherVersion_WhenResolvedBeforeItsDate_ThenOlderVersion()
    {
        PackDatedVersion[] v = [new(1, new DateOnly(2027, 1, 1)), new(2, new DateOnly(2027, 3, 1)), new(3, new DateOnly(2028, 1, 1))];
        Assert.Equal(2, LayoutVersionResolver.InForce(v, Utc(2027, 12, 31, 15), Chicago));
        Assert.Equal(3, LayoutVersionResolver.InForce(v, Utc(2028, 1, 1, 15), Chicago));
    }

    [Fact] // no versions: nothing in force
    public void AsOf_GivenNoVersions_WhenResolved_ThenNull() => Assert.Null(LayoutVersionResolver.InForce([], Utc(2027, 3, 5, 15), Chicago));
}
