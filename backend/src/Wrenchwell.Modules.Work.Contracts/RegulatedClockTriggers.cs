namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>
/// Run 14 R7 (REF-70-AC1 positive control; ruling F1466; PLT-58): the automation trigger code of an overdue regulated review-task clock (a pack
/// record's clock, today the refrigerant clocks: the code REF-70 names). The automation engine synthesises it once per overdue clock and
/// site-local day, about the clock (a subject the evaluator treats as a regulated record). A rule on it may only NOTIFY: any other action is
/// refused 422 when saved, and a stored one is denied_regulated at evaluation. It never creates, moves, extends or closes a clock, signs or
/// changes a record. Declared here (the clock owner's contracts) because the Automation projects reference no Refrigerant project (REF-18-AC6).
/// </summary>
public static class RegulatedClockTriggers
{
    public const string Overdue = "refrigerant.clock.overdue";
}
