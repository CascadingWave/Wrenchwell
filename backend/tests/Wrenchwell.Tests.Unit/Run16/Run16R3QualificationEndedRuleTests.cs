using System.Globalization;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run16;

/// <summary>
/// Run 16 R3, FX16-2 (F1728; ruling RS-R16-2, conservative; spec R3 4.2): one meaning of the qualification ended date. A qualification is NOT
/// held ON its ended date: QualificationEndedRule.IsEndedOn(e, day) = day &gt;= e, IsCurrentOn = !IsEndedOn, CurrentEndedFloor(day) = day + 1
/// (queries: ended_on &gt;= floor), and QualificationHolding.Holds agrees with the rule on the ended date for every status that may be held.
/// Expiry stays inclusive (held ON the expiry date). Fixed calendar dates (2027-03-14..16). Red first: today the rule is inclusive
/// (IsEndedOn(e, e) false, floor = day) while Holds is exclusive, so the ended-date rows disagree.
/// </summary>
public sealed class Run16R3QualificationEndedRuleTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s, CultureInfo.InvariantCulture);

    [Theory] // FX16-2 (rule): ended 2027-03-15: current on 03-14, ended on 03-15 and 03-16; no ended date is always current
    [InlineData("2027-03-15", "2027-03-14", false)]
    [InlineData("2027-03-15", "2027-03-15", true)]
    [InlineData("2027-03-15", "2027-03-16", true)]
    [InlineData(null, "2027-03-15", false)]
    public void FX16_2_GivenEndedDate_WhenAsked_ThenEndedFromTheEndedDate(string? ended, string day, bool isEnded)
    {
        DateOnly? e = ended is null ? null : D(ended);
        Assert.Equal(isEnded, QualificationEndedRule.IsEndedOn(e, D(day)));
        Assert.Equal(!isEnded, QualificationEndedRule.IsCurrentOn(e, D(day)));
    }

    [Fact] // FX16-2 (database floor): the earliest ended_on still current on 03-15 is 03-16 (queries keep "ended_on >= floor", i.e. ended_on > day)
    public void FX16_2_GivenDay_WhenFloorAsked_ThenTheDayAfter()
    {
        Assert.Equal(D("2027-03-16"), QualificationEndedRule.CurrentEndedFloor(D("2027-03-15")));
        Assert.Equal(D("2028-01-01"), QualificationEndedRule.CurrentEndedFloor(D("2027-12-31")));
        Assert.Equal(D("2028-02-29"), QualificationEndedRule.CurrentEndedFloor(D("2028-02-28")));
    }

    [Theory] // FX16-2-AC1 (one answer): for a valid (and an expiring) qualification with no expiry, Holds equals the rule's IsCurrentOn on the day before, on and after the ended date; the floor agrees (ended_on >= floor exactly when current)
    [InlineData(QualificationHolding.Valid)]
    [InlineData(QualificationHolding.Expiring)]
    public void FX16_2_AC1_GivenEndedQualification_WhenHeldTestAsked_ThenHoldsAndRuleAgree(string status)
    {
        var ended = D("2027-03-15");
        foreach (var day in new[] { D("2027-03-14"), D("2027-03-15"), D("2027-03-16") })
        {
            var holds = QualificationHolding.Holds(status, ended, null, day);
            Assert.Equal(holds, QualificationEndedRule.IsCurrentOn(ended, day));
            Assert.Equal(holds, ended >= QualificationEndedRule.CurrentEndedFloor(day));
        }

        Assert.True(QualificationHolding.Holds(status, ended, null, D("2027-03-14")));
        Assert.False(QualificationHolding.Holds(status, ended, null, D("2027-03-15")));
    }

    [Theory] // FX16-2-AC2 (control): expiry stays inclusive: expires 2027-03-15 is held on 03-15 and not on 03-16
    [InlineData("2027-03-14", true)]
    [InlineData("2027-03-15", true)]
    [InlineData("2027-03-16", false)]
    public void FX16_2_AC2_GivenExpiry_WhenHeldTestAsked_ThenInclusive(string day, bool held) =>
        Assert.Equal(held, QualificationHolding.Holds(QualificationHolding.Valid, null, D("2027-03-15"), D(day)));

    [Theory] // FX16-2 (negative): a suspended, revoked or stored-expired qualification is never held, ended date or not
    [InlineData(QualificationHolding.Suspended)]
    [InlineData(QualificationHolding.Revoked)]
    [InlineData(QualificationHolding.Expired)]
    public void FX16_2_GivenWithdrawnStatus_WhenHeldTestAsked_ThenNeverHeld(string status)
    {
        Assert.False(QualificationHolding.Holds(status, null, null, D("2027-03-14")));
        Assert.False(QualificationHolding.Holds(status, D("2027-03-20"), null, D("2027-03-14")));
    }
}
