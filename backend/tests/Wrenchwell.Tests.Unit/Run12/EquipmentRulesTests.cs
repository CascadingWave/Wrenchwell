using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R4 (QA17, red first): the pure equipment rules pushed down to the unit layer (Functional Spec Safety R4 sections 3, 4 and 9; SAF-57,
/// SAF-60, SAF-61, SAF-05; Addendum S19, S38; forks F528, F529). Contract skeleton: Wrenchwell.Modules.Assets.Contracts/EquipmentR12Rules.cs
/// (every member throws until built). QA readings (each lives here once):
/// U1. Months idle are whole calendar months by SiteDateMath.AddMonths (anchor = the idle day, clamped to the month end): n months are reached
///     when idleSince + n months &lt;= the return date. 2026-08-31 + 6 = 2027-02-28, so a return on 2027-02-28 is 6 months idle.
/// U2. The bands are DATA (rule set assets.idle_inspection): the test rule mirrors the shipped one (at least 1 and below 6 months: frequent;
///     6 or more: frequent and periodic; below 1: nothing). Exactly 6 months is "complete" (S38). The numbers live in this test file only.
/// U3. Gate order: required tiers (sealed, passed, completed on or after the idle date) -&gt; confirmations (a skipped item is not passed) -&gt;
///     designated-person signers; the first failing check answers with all of its missing items.
/// </summary>
public sealed class EquipmentRulesTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    /// <summary>The shipped band shape (U2): the literals 1 and 6 are test data here, never core code.</summary>
    private static readonly IdleInspectionRule Shipped = new(
    [
        new IdleTierBand(1, 6, [ChecklistInspectionTiers.Frequent]),
        new IdleTierBand(6, null, [ChecklistInspectionTiers.Frequent, ChecklistInspectionTiers.Periodic]),
    ]);

    // ============================================================================ U1 months idle (SiteDateMath.AddMonths semantics)

    [Theory] // SAF-60 / S38: whole months, the month end clamped
    [InlineData("2027-01-15", "2027-03-12", 1)] // SAF-60-AC1: idle 2027-01-15, return 2027-03-12
    [InlineData("2027-01-15", "2027-02-14", 0)] // one day short of one month
    [InlineData("2027-01-15", "2027-02-15", 1)] // exactly one month
    [InlineData("2026-06-01", "2027-03-05", 9)] // SAF-60-AC3
    [InlineData("2026-09-12", "2027-03-11", 5)] // one day short of six months
    [InlineData("2026-09-12", "2027-03-12", 6)] // exactly six months
    [InlineData("2026-08-31", "2027-02-28", 6)] // month end clamp: 31 Aug + 6 = 28 Feb
    [InlineData("2026-08-31", "2027-02-27", 5)]
    [InlineData("2027-01-31", "2027-02-28", 1)] // 31 Jan + 1 = 28 Feb
    [InlineData("2027-08-29", "2028-02-29", 6)] // leap day reached
    [InlineData("2027-08-30", "2028-02-29", 6)] // 30 Aug + 6 clamps to 29 Feb in a leap year
    [InlineData("2027-03-10", "2027-03-10", 0)] // returned the same day
    public void SAF60_GivenIdleAndReturnDates_WhenMonthsIdle_ThenWholeCalendarMonths(string idle, string back, int months) =>
        Assert.Equal(months, IdleInspectionRules.MonthsIdle(DateOnly.Parse(idle), DateOnly.Parse(back)));

    // ============================================================================ U2 required tiers from the rule data

    [Fact] // SAF-60-AC1: 1 to 6 months -> frequent
    public void SAF60_AC1_GivenIdleOneToSixMonths_WhenRequiredTiers_ThenFrequent() =>
        Assert.Equal([ChecklistInspectionTiers.Frequent], IdleInspectionRules.RequiredTiers(Shipped, D(2027, 1, 15), D(2027, 3, 12)));

    [Fact] // SAF-60-AC3: over 6 months -> frequent and periodic
    public void SAF60_AC3_GivenIdleOverSixMonths_WhenRequiredTiers_ThenFrequentAndPeriodic() =>
        Assert.Equal([ChecklistInspectionTiers.Frequent, ChecklistInspectionTiers.Periodic], IdleInspectionRules.RequiredTiers(Shipped, D(2026, 6, 1), D(2027, 3, 5)));

    [Theory] // S38: EXACTLY 6 months counts as complete (frequent and periodic), also across a month-end clamp; one day earlier is frequent only
    [InlineData("2026-09-12", "2027-03-12", true)]
    [InlineData("2026-09-12", "2027-03-11", false)]
    [InlineData("2026-08-31", "2027-02-28", true)]
    [InlineData("2026-08-31", "2027-02-27", false)]
    public void S38_GivenExactlySixMonths_WhenRequiredTiers_ThenComplete(string idle, string back, bool complete)
    {
        var tiers = IdleInspectionRules.RequiredTiers(Shipped, DateOnly.Parse(idle), DateOnly.Parse(back));
        Assert.Equal(complete ? [ChecklistInspectionTiers.Frequent, ChecklistInspectionTiers.Periodic] : new[] { ChecklistInspectionTiers.Frequent }, tiers);
    }

    [Theory] // SAF-60: under one month nothing is required (no band holds 0)
    [InlineData("2027-03-01", "2027-03-31")]
    [InlineData("2027-03-10", "2027-03-10")]
    public void SAF60_GivenIdleUnderOneMonth_WhenRequiredTiers_ThenNone(string idle, string back) =>
        Assert.Empty(IdleInspectionRules.RequiredTiers(Shipped, DateOnly.Parse(idle), DateOnly.Parse(back)));

    [Fact] // S38 / no literal in code: the bands come from the rule data (a licensee rule of 2 and 4 months moves the answer)
    public void S38_GivenOtherBands_WhenRequiredTiers_ThenTheDataDecides()
    {
        var other = new IdleInspectionRule([new IdleTierBand(2, 4, [ChecklistInspectionTiers.Frequent]), new IdleTierBand(4, null, [ChecklistInspectionTiers.Periodic])]);
        Assert.Empty(IdleInspectionRules.RequiredTiers(other, D(2027, 1, 15), D(2027, 3, 12)));
        Assert.Equal([ChecklistInspectionTiers.Frequent], IdleInspectionRules.RequiredTiers(other, D(2027, 1, 15), D(2027, 3, 15)));
        Assert.Equal([ChecklistInspectionTiers.Periodic], IdleInspectionRules.RequiredTiers(other, D(2027, 1, 15), D(2027, 5, 15)));
    }

    // ============================================================================ U3 gate decisions (IReturnToServiceGate)

    private static GateInspection I(string tier, DateOnly on, bool passed = true, bool sealedRecord = true) => new(tier, on, passed, sealedRecord);

    private static ReturnGateFacts F(string[] tiers, DateOnly? idle, GateInspection[] inspections, GateConfirmation[]? confirmations = null, string[]? unqualified = null) =>
        new(tiers, idle, inspections, confirmations, unqualified ?? []);

    [Fact] // SAF-60-AC1: frequent 2027-03-10 after idle 2027-01-15 -> passes
    public void SAF60_AC1_GivenFrequentAfterIdle_WhenDecided_ThenPassed()
    {
        var d = ReturnToServiceGateRules.Decide(F([ChecklistInspectionTiers.Frequent], D(2027, 1, 15), [I(ChecklistInspectionTiers.Frequent, D(2027, 3, 10))]));
        Assert.True(d.Passed && d.Code is null && d.Missing.Count == 0, $"passed: {d}");
    }

    [Fact] // SAF-60-AC2: no inspection after the idle date -> 409 return_to_service_inspection_required naming frequent; one before the idle date does not count
    public void SAF60_AC2_GivenNoInspectionAfterIdle_WhenDecided_ThenInspectionRequired()
    {
        var d = ReturnToServiceGateRules.Decide(F([ChecklistInspectionTiers.Frequent], D(2027, 1, 15), [I(ChecklistInspectionTiers.Frequent, D(2027, 1, 14))]));
        Assert.False(d.Passed);
        Assert.Equal(EquipmentR12Codes.ReturnInspectionRequired, d.Code);
        Assert.Equal([ChecklistInspectionTiers.Frequent], d.Missing);
    }

    [Fact] // SAF-60: an inspection ON the idle date counts ("on or after")
    public void SAF60_GivenInspectionOnIdleDate_WhenDecided_ThenCounts() =>
        Assert.True(ReturnToServiceGateRules.Decide(F([ChecklistInspectionTiers.Frequent], D(2027, 1, 15), [I(ChecklistInspectionTiers.Frequent, D(2027, 1, 15))])).Passed);

    [Theory] // SAF-60: an inspection that failed, is not sealed, or is of another tier does not count
    [InlineData(false, true, "frequent")]
    [InlineData(true, false, "frequent")]
    [InlineData(true, true, "initial")]
    public void SAF60_GivenUnusableInspection_WhenDecided_ThenRefused(bool passed, bool sealedRecord, string tier)
    {
        var d = ReturnToServiceGateRules.Decide(F([ChecklistInspectionTiers.Frequent], D(2027, 1, 15), [I(tier, D(2027, 3, 10), passed, sealedRecord)]));
        Assert.Equal(EquipmentR12Codes.ReturnInspectionRequired, d.Code);
    }

    [Fact] // SAF-60-AC3: idle over 6 months with frequent only -> refused naming periodic; with periodic 2027-03-04 -> passes
    public void SAF60_AC3_GivenFrequentOnly_WhenBothRequired_ThenPeriodicMissingThenPasses()
    {
        string[] both = [ChecklistInspectionTiers.Frequent, ChecklistInspectionTiers.Periodic];
        var refused = ReturnToServiceGateRules.Decide(F(both, D(2026, 6, 1), [I(ChecklistInspectionTiers.Frequent, D(2027, 3, 1))]));
        Assert.Equal(EquipmentR12Codes.ReturnInspectionRequired, refused.Code);
        Assert.Equal([ChecklistInspectionTiers.Periodic], refused.Missing);
        var ok = ReturnToServiceGateRules.Decide(F(both, D(2026, 6, 1), [I(ChecklistInspectionTiers.Frequent, D(2027, 3, 1)), I(ChecklistInspectionTiers.Periodic, D(2027, 3, 4))]));
        Assert.True(ok.Passed, $"passed: {ok}");
    }

    [Fact] // SAF-61-AC3: a confirmation not passed -> 409 return_confirmation_incomplete naming it (template order)
    public void SAF61_AC3_GivenConfirmationNotPassed_WhenDecided_ThenIncompleteNamed()
    {
        GateConfirmation[] c = [new("Guards reinstalled", true), new("Safety devices reactivated", false), new("Maintenance equipment removed", true)];
        var d = ReturnToServiceGateRules.Decide(F([], null, [], c));
        Assert.Equal(EquipmentR12Codes.ReturnConfirmationIncomplete, d.Code);
        Assert.Equal(["Safety devices reactivated"], d.Missing);
    }

    [Fact] // SAF-61-AC3: all three passed and no unqualified signer -> passed
    public void SAF61_AC3_GivenAllConfirmations_WhenDecided_ThenPassed()
    {
        GateConfirmation[] c = [new("Guards reinstalled", true), new("Safety devices reactivated", true), new("Maintenance equipment removed", true)];
        Assert.True(ReturnToServiceGateRules.Decide(F([], null, [], c)).Passed);
    }

    [Fact] // SAF-61-AC2: an unqualified repair signer -> 409 qualification_required naming the signer
    public void SAF61_AC2_GivenUnqualifiedRepairSigner_WhenDecided_ThenQualificationRequired()
    {
        var d = ReturnToServiceGateRules.Decide(F([], null, [], null, ["Mireille Landreneau"]));
        Assert.Equal(EquipmentR12Codes.QualificationRequired, d.Code);
        Assert.Equal(["Mireille Landreneau"], d.Missing);
    }

    [Fact] // U3: order - a missing tier answers before a missing confirmation, a missing confirmation before the qualification
    public void F529_GivenEverythingMissing_WhenDecided_ThenTierFirstThenConfirmationThenQualification()
    {
        GateConfirmation[] c = [new("Guards reinstalled", false)];
        Assert.Equal(EquipmentR12Codes.ReturnInspectionRequired, ReturnToServiceGateRules.Decide(F([ChecklistInspectionTiers.Frequent], D(2027, 1, 15), [], c, ["Mireille"])).Code);
        Assert.Equal(EquipmentR12Codes.ReturnConfirmationIncomplete, ReturnToServiceGateRules.Decide(F([], null, [], c, ["Mireille"])).Code);
    }

    [Fact] // F529: no requirement at all (not idle, no confirmation template, everyone qualified) -> passed
    public void F529_GivenNothingRequired_WhenDecided_ThenPassed() => Assert.True(ReturnToServiceGateRules.Decide(F([], null, [])).Passed);

    // ============================================================================ reason texts (SAF-57-AC1, SAF-61-AC1, SAF-05-AC3)

    [Fact]
    public void SAF57_AC1_GivenFailedItem_WhenReason_ThenFailedPreUse() => Assert.Equal("Failed pre-use: Overheating", OutOfServiceReasons.PreUse("Overheating"));

    [Fact]
    public void SAF61_AC1_GivenFailedItem_WhenReason_ThenFailedInspection() => Assert.Equal("Failed inspection: Hoist brake", OutOfServiceReasons.Inspection("Hoist brake"));

    [Theory]
    [InlineData("5.1", "mm", "0", "4.5", "Reading 5.1 mm outside 0 to 4.5 mm")] // SAF-05-AC3
    [InlineData("5.10", "mm", "0.0", "4.50", "Reading 5.1 mm outside 0 to 4.5 mm")] // trailing zeros dropped
    [InlineData("-1", null, "0", "10", "Reading -1 outside 0 to 10")] // no unit
    public void SAF05_AC3_GivenOutOfRangeReading_WhenReason_ThenNamesValueAndBounds(string value, string? unit, string min, string max, string expected) =>
        Assert.Equal(expected, OutOfServiceReasons.StepLimit(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), unit,
            decimal.Parse(min, System.Globalization.CultureInfo.InvariantCulture), decimal.Parse(max, System.Globalization.CultureInfo.InvariantCulture)));
}
