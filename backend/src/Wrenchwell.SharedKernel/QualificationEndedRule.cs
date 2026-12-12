namespace Wrenchwell.SharedKernel;

/// <summary>
/// The one meaning of "ended" shared by every path that reads a QUALIFICATION's ended date. Run 16 R3 (FX16-2, F1728, RS-R16-2, conservative):
/// a qualification is NOT held on its ended date (the QualificationHolding.Holds meaning): it is current up to the day before and ended from
/// the ended date itself (exclusive). This reverses the Run 13 R4 FL6 / FLT-47-AC3 inclusive reading (its tests amended and disclosed, F1845).
/// Asset COUPLING end dates do NOT use this rule (F1812): a coupling keeps its own inclusive comparison (SignPreconditions).
/// </summary>
public static class QualificationEndedRule
{
    /// <summary>True when the ended date is set and <paramref name="day"/> is on or after it.</summary>
    public static bool IsEndedOn(DateOnly? endedOn, DateOnly day) => endedOn is { } e && day >= e;

    /// <summary>True when there is no ended date or <paramref name="day"/> is before it.</summary>
    public static bool IsCurrentOn(DateOnly? endedOn, DateOnly day) => !IsEndedOn(endedOn, day);

    /// <summary>The earliest ended date that is still current on <paramref name="day"/> (the day after), for database queries: ended_on &gt;= this.</summary>
    public static DateOnly CurrentEndedFloor(DateOnly day) => day.AddDays(1);
}
