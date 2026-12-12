using System.Globalization;
using Wrenchwell.Modules.Scheduling.Contracts;

namespace Wrenchwell.Tests.Unit.Run4;

/// <summary>
/// Run 4 R3, the pure parts of generation and completion that <see cref="PmCalendar"/> already answers (no clock, no database): the catch-up
/// walk of missed cycles (PMS-10 AC2, D10: each cycle strictly after the previous due, so the walk from a stale next due lists every missed
/// cycle once), month-end and leap-year anchors across successive cycles (O7, E2, E3), next due after completion by mode (PMS-12 AC1-AC3,
/// D11), the hard maximum after an early regulated completion and a floating PM that would pass it (E14), and a due on the DST day (E1).
/// The site-local lateness and grace arithmetic (PMS-11 AC1) has no pure helper in the R3 contracts; it is tested through the cycle facts in
/// the integration suite (PmCompletionTests). Expected values are written out by hand (no engine call computes an expectation).
/// </summary>
public sealed class PmGenerationRulesTests
{
    private static DateOnly D(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static PmDueRule Rule(CalendarTrigger t, HardMaximum? max = null) => new([t], max, null);

    private static CalendarTrigger Fixed(int n, string unit, string anchor, int? anchorDay = null) =>
        new(n, unit, PmCalendarModes.Fixed, D(anchor), anchorDay);

    // ============================================================================ PMS-10 AC2 catch-up walk

    [Fact] // PMS-10-AC2 / D10: weekly fixed anchored 2 Jun 2026, worker down until 25 Jun: walking Next from the stale next due lists 2, 9, 16 and 23 Jun once each; the latest on or before today (23 Jun) is the one order, the three earlier are missed; the next (30 Jun) is future
    public void PMS10_AC2_GivenWeeklyAndStaleNextDue_WhenWalkedToToday_ThenEachMissedCycleOnceAndLatestIsTheOrder()
    {
        var rule = Rule(Fixed(1, PmIntervalUnits.Weeks, "2026-06-02"));
        var activation = D("2026-06-02");
        var today = D("2026-06-25");
        var dues = new List<DateOnly>();
        DateOnly? last = null;
        for (var guard = 0; guard < 10; guard++)
        {
            var next = PmCalendar.Next(rule, new PmAnchorState(activation, last, null)).EffectiveDue;
            if (next > today) break;
            dues.Add(next);
            last = next;
        }

        Assert.Equal(new[] { D("2026-06-02"), D("2026-06-09"), D("2026-06-16"), D("2026-06-23") }, dues);
        Assert.Equal(D("2026-06-30"), PmCalendar.Next(rule, new PmAnchorState(activation, dues[^1], null)).EffectiveDue);
    }

    [Theory] // PMS-10-AC2 / spec 5.1 "strictly after the previous due": the cycle after a given due, whatever the unit
    [InlineData("days", 10, "2026-06-01", "2026-06-11", "2026-06-21")]
    [InlineData("weeks", 2, "2026-06-01", "2026-06-15", "2026-06-29")]
    [InlineData("months", 3, "2026-01-15", "2026-04-15", "2026-07-15")]
    [InlineData("years", 1, "2025-06-01", "2026-06-01", "2027-06-01")]
    public void PMS10_AC2_GivenPreviousDue_WhenNext_ThenStrictlyTheFollowingAnchorOccurrence(string unit, int n, string anchor, string lastDue, string expected)
    {
        var due = PmCalendar.Next(Rule(Fixed(n, unit, anchor)), new PmAnchorState(D(anchor), D(lastDue), null));

        Assert.Equal(D(expected), due.EffectiveDue);
    }

    // ============================================================================ O7 / E2 / E3 month end across successive cycles

    [Theory] // O7 / E2 / E3: anchored on the 31st of January, successive cycles fall on the last day of February (28 or 29) and return to 31 March, never 28 March
    [InlineData("2027-01-31", "2027-02-28", "2027-03-31")]
    [InlineData("2028-01-31", "2028-02-29", "2028-03-31")]
    public void PMS10_O7_GivenAnchorOn31st_WhenSuccessiveCycles_ThenClampThenReturnToAnchorDay(string jan, string feb, string mar)
    {
        var rule = Rule(Fixed(1, PmIntervalUnits.Months, jan, 31));
        var activation = D(jan);

        var second = PmCalendar.Next(rule, new PmAnchorState(activation, D(jan), null)).EffectiveDue;
        var third = PmCalendar.Next(rule, new PmAnchorState(activation, second, null)).EffectiveDue;

        Assert.Equal(D(feb), second);
        Assert.Equal(D(mar), third);
    }

    // ============================================================================ PMS-12 AC1-AC3 next due after completion

    [Theory] // PMS-12-AC1 / D11: fixed monthly due 15 Apr completed early (10 Apr), on time (15 Apr) or late (20 Apr): next due is 15 May every time (the calendar owns the date)
    [InlineData("2026-04-10")]
    [InlineData("2026-04-15")]
    [InlineData("2026-04-20")]
    public void PMS12_AC1_GivenFixedMonthly_WhenCompletedEarlyOnTimeOrLate_ThenNextDueStaysOnTheAnchor(string completed)
    {
        var due = PmCalendar.Next(Rule(Fixed(1, PmIntervalUnits.Months, "2026-01-15")), new PmAnchorState(D("2026-01-15"), D("2026-04-15"), D(completed)));

        Assert.Equal(D("2026-05-15"), due.EffectiveDue);
    }

    [Theory] // PMS-12-AC2: floating 30 days with a 25-35 window: next due = completion + 30, however early or late the completion was against the previous due
    [InlineData("2026-04-20", "2026-05-20")]
    [InlineData("2026-05-02", "2026-06-01")]
    public void PMS12_AC2_GivenFloating_WhenCompleted_ThenNextDueFromCompletion(string completed, string expected)
    {
        var trigger = new CalendarTrigger(30, PmIntervalUnits.Days, PmCalendarModes.Floating, D("2026-03-01"), WindowMinDays: 25, WindowMaxDays: 35);

        var due = PmCalendar.Next(Rule(trigger), new PmAnchorState(D("2026-03-01"), D("2026-04-01"), D(completed)));

        Assert.Equal(D(expected), due.EffectiveDue);
    }

    [Fact] // PMS-12-AC3 / D11 (RS): regulated yearly, previous due 1 Jun 2026, completed early on 1 May 2026, hard max 13 months: next due counts from the previous due (1 Jun 2027); the latest allowed date after the early completion is never later than after an on-time one
    public void PMS12_AC3_GivenRegulatedEarlyCompletion_WhenNext_ThenFromPreviousDueAndLatestAllowedNotExtended()
    {
        var max = new HardMaximum(13, PmIntervalUnits.Months);
        var rule = Rule(Fixed(1, PmIntervalUnits.Years, "2025-06-01"), max);
        var activation = D("2025-06-01");

        var early = PmCalendar.Next(rule, new PmAnchorState(activation, D("2026-06-01"), D("2026-05-01")));
        var onTime = PmCalendar.LatestAllowed(max, new PmAnchorState(activation, D("2026-06-01"), D("2026-06-01")));

        Assert.Equal(D("2027-06-01"), early.TargetDue);
        Assert.Equal(D("2027-06-01"), early.LatestAllowed);
        Assert.True(early.LatestAllowed <= onTime);
        Assert.True(early.EffectiveDue <= early.LatestAllowed);
    }

    [Fact] // E14 / PMS-03: a floating PM whose next target (completion + 60 days) would pass the hard maximum (completion + 1 month): effective due = the hard maximum, flagged HardMaxWon
    public void PMS03_E14_GivenFloatingBeyondHardMax_WhenNext_ThenEffectiveDueIsTheHardMaximum()
    {
        var trigger = new CalendarTrigger(60, PmIntervalUnits.Days, PmCalendarModes.Floating, null);

        var due = PmCalendar.Next(Rule(trigger, new HardMaximum(1, PmIntervalUnits.Months)), new PmAnchorState(D("2026-01-01"), D("2026-04-01"), D("2026-04-20")));

        Assert.Equal(D("2026-06-19"), due.TargetDue);
        Assert.Equal(D("2026-05-20"), due.EffectiveDue);
        Assert.True(due.HardMaxWon);
    }

    // ============================================================================ E1 DST day

    [Fact] // E1 / O7: weekly anchored 7 Mar 2027: the cycle after it is 14 Mar 2027 (US spring-forward Sunday) as a local date, unshifted
    public void PMS10_E1_GivenWeeklyAcrossSpringForward_WhenNext_ThenLocalDateUnshifted()
    {
        var due = PmCalendar.Next(Rule(Fixed(1, PmIntervalUnits.Weeks, "2027-03-07")), new PmAnchorState(D("2027-03-07"), D("2027-03-07"), null));

        Assert.Equal(D("2027-03-14"), due.EffectiveDue);
    }
}
