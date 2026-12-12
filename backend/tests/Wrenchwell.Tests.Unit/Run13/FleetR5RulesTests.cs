using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Scheduling;

namespace Wrenchwell.Tests.Unit.Run13;

/// <summary>
/// Run 13 R5 (QA, red first where R5 adds a rule): the R5 rules pushed down to the unit layer (spec 9 "Unit"). PackRecordVehicle and
/// PackOfflineHoldRule are the contract shells of r5_contract.md "Stubs" (they throw until built: red); ValidityDeriver is built (guard, the
/// FLT-62-AC1 end-of-month case). Dates are scenario-year dates (Y = the next year of the run), never a literal year.
/// </summary>
public sealed class FleetR5RulesTests
{
    private static readonly int Y = DateTime.UtcNow.Year + 1;

    private static DateTimeOffset T(int month, int day, int hour, int minute = 0, int yearOffset = 0) => new(Y + yearOffset, month, day, hour, minute, 0, TimeSpan.FromHours(-6));

    private static readonly Guid Trk14 = Guid.Parse("01900000-0000-7000-8000-000000000014");
    private static readonly Guid Trk41 = Guid.Parse("01900000-0000-7000-8000-000000000041");
    private static readonly Guid Trk77 = Guid.Parse("01900000-0000-7000-8000-000000000077");

    // ------------------------------------------------------------------------------------------- FLT-58 effective vehicle (red: shell)

    [Fact] // FLT-58-AC1 (red until built): no vehicle addendum -> the asset_id column
    public void FLT58_GivenNoAddendum_WhenEffective_ThenColumn() =>
        Assert.Equal(Trk14, PackRecordVehicle.EffectiveAssetId(Trk14, []));

    [Fact] // FLT-58-AC7 (red until built): two vehicle field_change addenda -> the latest by time wins; notes and other fields are ignored
    public void FLT58_GivenTwoCorrections_WhenEffective_ThenLatest()
    {
        var addenda = new[]
        {
            new PackRecordVehicle.Addendum("field_change", "vehicle", Trk41.ToString(), T(3, 3, 9)),
            new PackRecordVehicle.Addendum("note", null, null, T(3, 3, 11)),
            new PackRecordVehicle.Addendum("field_change", "odometer", "120500", T(3, 3, 12)),
            new PackRecordVehicle.Addendum("field_change", "vehicle", Trk77.ToString(), T(3, 3, 10)),
        };
        Assert.Equal(Trk77, PackRecordVehicle.EffectiveAssetId(Trk14, addenda));
    }

    [Fact] // FLT-58 boundary (red until built): a vehicle addendum whose value is not a uuid is ignored (the column stays)
    public void FLT58_GivenMalformedValue_WhenEffective_ThenColumn() =>
        Assert.Equal(Trk14, PackRecordVehicle.EffectiveAssetId(Trk14, [new PackRecordVehicle.Addendum("field_change", "vehicle", "TRK-41", T(3, 3, 9))]));

    // ------------------------------------------------------------------------------------------- FLT-60 staleness (red: shell)

    [Theory] // FLT-60-AC1 / AC6 (red until built): limit 60 minutes; capture 14:10; received 18:40
    [InlineData(7, 0, false, true)]    // as-of 07:00: 430 minutes stale -> unverified
    [InlineData(13, 10, false, false)] // as-of 13:10: exactly 60 minutes -> not stale (the limit is inclusive)
    [InlineData(13, 9, false, true)]   // as-of 13:09: 61 minutes -> unverified
    [InlineData(13, 40, true, true)]   // fresh as-of 13:40 but a hold started at 13:50 -> unverified
    public void FLT60_GivenAsOf_WhenCompared_ThenFlag(int asOfHour, int asOfMinute, bool holdSince, bool expected)
    {
        DateTimeOffset[] holds = holdSince ? [T(3, 2, 13, 50)] : [];
        Assert.Equal(expected, PackOfflineHoldRule.Unverified(T(3, 2, 14, 10), T(3, 2, asOfHour, asOfMinute), 60, T(3, 2, 18, 40), holds));
    }

    [Fact] // FLT-60-AC4 (red until built): a web entry carries no holdCheckAsOf and is never flagged
    public void FLT60_GivenNoAsOf_WhenCompared_ThenNotFlagged() =>
        Assert.False(PackOfflineHoldRule.Unverified(T(3, 2, 17, 45), null, 60, T(3, 3, 9, 15), [T(3, 2, 18, 12)]));

    [Fact] // FLT-60 boundary (red until built): a hold that started before the as-of instant is known to the cache and does not flag a fresh check
    public void FLT60_GivenHoldBeforeAsOf_WhenCompared_ThenNotFlagged() =>
        Assert.False(PackOfflineHoldRule.Unverified(T(3, 2, 14, 10), T(3, 2, 13, 40), 60, T(3, 2, 18, 40), [T(3, 2, 12, 0)]));

    // ------------------------------------------------------------------------------------------- FLT-62 derivation (guard)

    [Fact] // FLT-62-AC1 (guard, PEN-42): end_of_month_plus_months on Y-03-10 plus 12 months is (Y+1)-03-31
    public void FLT62_AC1_GivenMarch10_WhenEndOfMonthPlus12_ThenMarch31NextYear() =>
        Assert.Equal(new DateOnly(Y + 1, 3, 31), ValidityDeriver.Derive("end_of_month_plus_months", new DateOnly(Y, 3, 10), 12));

    [Fact] // FLT-62-AC1 boundary (guard): a February end lands on the leap day when the next year is a leap year, else the 28th
    public void FLT62_GivenFebruary_WhenEndOfMonthPlus12_ThenCalendarEnd()
    {
        var d = ValidityDeriver.Derive("end_of_month_plus_months", new DateOnly(Y, 2, 10), 12);
        Assert.Equal(new DateOnly(Y + 1, 2, DateTime.DaysInMonth(Y + 1, 2)), d);
    }
}
