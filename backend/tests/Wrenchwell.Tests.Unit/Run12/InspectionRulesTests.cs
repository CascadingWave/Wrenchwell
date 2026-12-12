using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R3 (QA, red first): the pure rules of periodic inspection, pushed down to the unit layer (Functional Spec Safety R3 sections 3.1, 3.6
/// and 9; SAF-25, SAF-26, SAF-27, SAF-28, SAF-30, SAF-33; Addendum S11, S12, S40; fork F503). The contract skeleton is
/// Wrenchwell.Modules.Retention.Contracts/InspectionR12Rules.cs (every member throws until built). QA readings (each lives here once):
/// U1. Status precedence (3.6): overdue &gt; never_inspected &gt; due_soon &gt; event_triggered &gt; current; "within the first warn lead" means
///     due - today &lt;= 60 days (today on the due date counts as due soon, not overdue: S40).
/// U2. Month math is calendar months clamped to the month's last day (SiteDateMath.AddMonths semantics): 2026-03-31 -&gt; 2027-03-31,
///     2027-02-28 -&gt; 2028-02-28 (not the 29th), 2028-02-29 -&gt; 2029-02-28, 2027-01-31 -&gt; 2028-01-31.
/// U3. S40: the anniversary (due date) is the last allowed day; overdue at the first instant of the next site-local day (America/Chicago:
///     2027-03-31 23:59 CDT = 2027-04-01 04:59Z is not overdue, 2027-04-01 00:00 CDT = 05:00Z is) - the SAF-25-AC2 entry dates.
/// U4. The procedure-user window (S12): inspection date minus 12 calendar months, inclusive, to the inspection date inclusive (SAF-27-AC2: for
///     2027-02-10 the window is 2026-02-10 .. 2027-02-10, a pin of 2026-02-09 is outside; for 2027-02-08 it is inside).
/// U5. required_if (B-11 required_when): method_note when method = other; tag_topic_a..f when uses_tagout = true; full_protection_doc when
///     full_protection_prompt = true. A field required by its condition is required at certify; the first missing code (layout order) is the
///     one the 422 required_fields_missing message names (F503).
/// </summary>
public sealed class InspectionRulesTests
{
    private const string Chicago = "America/Chicago";

    // Run 12 R4 (disclosed amendment, F776): the hard maximum is the clock template's pack data (safety.proc_inspection hard_max_months 12 with
    // its citation), handed in to the rules; the 12 is test data here, never a core literal. Every assertion below is unchanged.
    private const int ShippedHardMaxMonths = 12;

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private static InspectionRegisterFacts F(DateOnly today, DateOnly due, bool certified = true, bool marker = false, bool useTask = false) =>
        new(today, due, certified, marker, useTask);

    // ============================================================================ 3.6 status derivation (five states) and precedence

    [Fact] // SAF-33-AC1 ECP-020: last inspection 2026-12-01, due 2027-12-01, as of 2027-03-10: current
    public void SAF33_GivenDueFarAway_WhenDerived_ThenCurrent() =>
        Assert.Equal(InspectionRegisterStatuses.Current, InspectionRegisterRules.Status(F(D(2027, 3, 10), D(2027, 12, 1))));

    [Fact] // SAF-33-AC1 ECP-014: due 2027-03-31, as of 2027-03-10 (21 days, within the 60-day lead): due soon
    public void SAF33_GivenDueWithinLead_WhenDerived_ThenDueSoon() =>
        Assert.Equal(InspectionRegisterStatuses.DueSoon, InspectionRegisterRules.Status(F(D(2027, 3, 10), D(2027, 3, 31))));

    [Fact] // SAF-33-AC1 ECP-050: due 2027-02-01, as of 2027-03-10: overdue
    public void SAF33_GivenPastDue_WhenDerived_ThenOverdue() =>
        Assert.Equal(InspectionRegisterStatuses.Overdue, InspectionRegisterRules.Status(F(D(2027, 3, 10), D(2027, 2, 1))));

    [Fact] // SAF-33-AC1 ECP-040: approved 2026-08-01, never inspected, first due 2027-08-01, as of 2027-03-10: never inspected
    public void SAF33_GivenNeverInspected_WhenDerived_ThenNeverInspected() =>
        Assert.Equal(InspectionRegisterStatuses.NeverInspected, InspectionRegisterRules.Status(F(D(2027, 3, 10), D(2027, 8, 1), certified: false)));

    [Fact] // SAF-33-AC1 ECP-031 / SAF-26-AC1: marked rarely used, no use task, maximum outside the lead: event triggered
    public void SAF33_GivenActiveMarkerNoUse_WhenDerived_ThenEventTriggered() =>
        Assert.Equal(InspectionRegisterStatuses.EventTriggered, InspectionRegisterRules.Status(F(D(2027, 3, 10), D(2027, 12, 31), marker: true)));

    [Fact] // SAF-26-AC2: a marked procedure with an open use task reads due soon even when the maximum is outside the lead
    public void SAF26_GivenActiveMarkerWithUseTask_WhenDerived_ThenDueSoon() =>
        Assert.Equal(InspectionRegisterStatuses.DueSoon, InspectionRegisterRules.Status(F(D(2026, 11, 3), D(2027, 3, 31), marker: true, useTask: true)));

    [Fact] // precedence: overdue beats never inspected (a first clock past due reads overdue, SAF-25-AC2 rule)
    public void Precedence_GivenNeverInspectedAndPastDue_WhenDerived_ThenOverdue() =>
        Assert.Equal(InspectionRegisterStatuses.Overdue, InspectionRegisterRules.Status(F(D(2027, 3, 10), D(2027, 3, 9), certified: false)));

    [Fact] // precedence: never inspected beats due soon
    public void Precedence_GivenNeverInspectedWithinLead_WhenDerived_ThenNeverInspected() =>
        Assert.Equal(InspectionRegisterStatuses.NeverInspected, InspectionRegisterRules.Status(F(D(2027, 3, 10), D(2027, 3, 20), certified: false)));

    [Fact] // precedence: due soon (within the lead) beats event triggered (SAF-26 Marcus: a use near the maximum shows due soon)
    public void Precedence_GivenMarkerWithinLead_WhenDerived_ThenDueSoon() =>
        Assert.Equal(InspectionRegisterStatuses.DueSoon, InspectionRegisterRules.Status(F(D(2027, 3, 10), D(2027, 3, 31), marker: true)));

    [Fact] // SAF-26-AC2: a marked procedure with no use and no inspection turns overdue after the maximum (the 12-month maximum is kept, S11)
    public void Precedence_GivenMarkerPastMaximum_WhenDerived_ThenOverdue() =>
        Assert.Equal(InspectionRegisterStatuses.Overdue, InspectionRegisterRules.Status(F(D(2027, 4, 1), D(2027, 3, 31), marker: true)));

    [Theory] // U1 boundary: 60 days before due is due soon, 61 is current; the due date itself is due soon (never overdue, S40)
    [InlineData(2027, 1, 30, InspectionRegisterStatuses.DueSoon)]
    [InlineData(2027, 1, 29, InspectionRegisterStatuses.Current)]
    [InlineData(2027, 3, 31, InspectionRegisterStatuses.DueSoon)]
    [InlineData(2027, 4, 1, InspectionRegisterStatuses.Overdue)]
    public void Boundary_GivenLeadEdges_WhenDerived_ThenStatus(int y, int m, int d, string expected) =>
        Assert.Equal(expected, InspectionRegisterRules.Status(F(D(y, m, d), D(2027, 3, 31))));

    [Fact] // SAF-33-AC1 "the overdue row sorts first": the rank follows the precedence
    public void Rank_GivenStatuses_WhenSorted_ThenPrecedenceOrder()
    {
        string[] shuffled = [InspectionRegisterStatuses.Current, InspectionRegisterStatuses.EventTriggered, InspectionRegisterStatuses.Overdue, InspectionRegisterStatuses.DueSoon,
            InspectionRegisterStatuses.NeverInspected];
        Assert.Equal(
            [InspectionRegisterStatuses.Overdue, InspectionRegisterStatuses.NeverInspected, InspectionRegisterStatuses.DueSoon, InspectionRegisterStatuses.EventTriggered,
                InspectionRegisterStatuses.Current],
            shuffled.OrderBy(InspectionRegisterRules.Rank).ToArray());
        Assert.True(InspectionRegisterRules.Rank("no_such_status") > InspectionRegisterRules.Rank(InspectionRegisterStatuses.Current), "an unknown status ranks last");
    }

    // ============================================================================ month math (U2) and the successor due date

    [Theory] // spec 9: 12 calendar months from the anchor, clamped (SAF-25 entry dates and the February clamps)
    [InlineData(2026, 3, 31, 2027, 3, 31)]
    [InlineData(2026, 3, 2, 2027, 3, 2)]
    [InlineData(2027, 2, 28, 2028, 2, 28)]
    [InlineData(2028, 2, 29, 2029, 2, 28)]
    [InlineData(2027, 1, 31, 2028, 1, 31)]
    [InlineData(2027, 2, 10, 2028, 2, 10)]
    public void MonthMath_GivenAnchor_WhenDue_Then12CalendarMonths(int y, int m, int d, int ey, int em, int ed) =>
        Assert.Equal(D(ey, em, ed), InspectionClockRules.DueFrom(D(y, m, d), ShippedHardMaxMonths));

    [Fact] // SAF-32-AC1: inspection 2027-02-10 15:42 Chicago -> successor due 2028-02-10
    public void Successor_GivenInspectionAfternoon_WhenDue_ThenInspectionDatePlus12Months() =>
        Assert.Equal(D(2028, 2, 10), InspectionClockRules.SuccessorDue(new DateTimeOffset(2027, 2, 10, 21, 42, 0, TimeSpan.Zero), Chicago, ShippedHardMaxMonths));

    [Fact] // the successor counts from the SITE-LOCAL date: 2027-03-31 22:30 CDT is 2027-04-01 03:30Z, still the 31st in Chicago
    public void Successor_GivenLateEveningLocal_WhenDue_ThenSiteLocalDateCounts() =>
        Assert.Equal(D(2028, 3, 31), InspectionClockRules.SuccessorDue(new DateTimeOffset(2027, 4, 1, 3, 30, 0, TimeSpan.Zero), Chicago, ShippedHardMaxMonths));

    // ============================================================================ S40 overdue instant (U3)

    [Fact] // SAF-25-AC2 / S40 at the entry's dates: due 2027-03-31; 2027-03-31 23:59 CDT is not overdue, 2027-04-01 00:00 CDT is
    public void S40_GivenDue20270331_WhenAtTheBoundary_ThenOverdueFromTheNextDay()
    {
        var due = D(2027, 3, 31);
        Assert.False(InspectionClockRules.IsOverdue(due, new DateTimeOffset(2027, 4, 1, 4, 59, 0, TimeSpan.Zero), Chicago), "2027-03-31 23:59 CDT is the last allowed minute");
        Assert.True(InspectionClockRules.IsOverdue(due, new DateTimeOffset(2027, 4, 1, 5, 0, 0, TimeSpan.Zero), Chicago), "2027-04-01 00:00 CDT is overdue");
        Assert.False(InspectionClockRules.IsOverdue(due, new DateTimeOffset(2027, 3, 31, 5, 0, 0, TimeSpan.Zero), Chicago), "the anniversary morning is not overdue");
    }

    [Fact] // S40 in winter (CST, UTC-6): due 2027-02-01; 2027-02-02 05:59Z is still 2027-02-01 23:59 CST
    public void S40_GivenWinterDue_WhenAtTheBoundary_ThenCstOffsetUsed()
    {
        Assert.False(InspectionClockRules.IsOverdue(D(2027, 2, 1), new DateTimeOffset(2027, 2, 2, 5, 59, 0, TimeSpan.Zero), Chicago));
        Assert.True(InspectionClockRules.IsOverdue(D(2027, 2, 1), new DateTimeOffset(2027, 2, 2, 6, 0, 0, TimeSpan.Zero), Chicago));
    }

    // ============================================================================ the procedure-user window (U4)

    [Fact] // SAF-27-AC2: inspection 2027-02-10, window starts 2026-02-10 (inclusive)
    public void Window_GivenInspectionDate_WhenStart_Then12MonthsBeforeInclusive() =>
        Assert.Equal(D(2026, 2, 10), ProcedureUserWindow.Start(D(2027, 2, 10), ShippedHardMaxMonths));

    [Theory] // SAF-27-AC2: Carl (pin 2026-09-14) in; Bao (pin 2026-02-09) out for 2027-02-10 and in for 2027-02-08; both edges inclusive; a later use is outside
    [InlineData(2026, 9, 14, 2027, 2, 10, true)]
    [InlineData(2026, 2, 9, 2027, 2, 10, false)]
    [InlineData(2026, 2, 9, 2027, 2, 8, true)]
    [InlineData(2026, 2, 10, 2027, 2, 10, true)]
    [InlineData(2027, 2, 10, 2027, 2, 10, true)]
    [InlineData(2027, 2, 11, 2027, 2, 10, false)]
    public void Window_GivenUseDate_WhenChecked_ThenInsideOrOutside(int uy, int um, int ud, int iy, int im, int id, bool inside) =>
        Assert.Equal(inside, ProcedureUserWindow.Contains(D(uy, um, ud), D(iy, im, id), ShippedHardMaxMonths));

    [Fact] // U4 clamp: an inspection on 2028-02-29 looks back to 2027-02-28
    public void Window_GivenLeapDayInspection_WhenStart_ThenClamped() =>
        Assert.Equal(D(2027, 2, 28), ProcedureUserWindow.Start(D(2028, 2, 29), ShippedHardMaxMonths));

    // ============================================================================ required_if and the first empty field (U5)

    private static readonly PackRequiredWhen Other = new("method", ["other"]);
    private static readonly PackRequiredWhen Tagout = new("uses_tagout", ["true"]);
    private static readonly PackRequiredWhen Prompt = new("full_protection_prompt", ["true"]);

    /// <summary>The lockout_inspection v1 layout as the certify rule reads it (spec 2; SAF-28, SAF-30).</summary>
    private static readonly PackCertifyField[] InspectionLayout =
    [
        new("procedure", "Procedure", "certify"), new("occurred_at", "Date of inspection", "certify"), new("performed_by", "Performed by", "certify"),
        new("method", "Method used", "certify"), new("method_note", "Method note", null, Other), new("deviations_found", "Deviations found", "certify"),
        new("result", "Result", "certify"),
        new("tag_topic_a", "(c)(7)(ii)(A)", null, Tagout), new("tag_topic_b", "(c)(7)(ii)(B)", null, Tagout), new("tag_topic_c", "(c)(7)(ii)(C)", null, Tagout),
        new("tag_topic_d", "(c)(7)(ii)(D)", null, Tagout), new("tag_topic_e", "(c)(7)(ii)(E)", null, Tagout), new("tag_topic_f", "(c)(7)(ii)(F)", null, Tagout),
        new("full_protection_doc", "Full employee protection document", null, Prompt),
    ];

    private static Dictionary<string, string?> Complete(Action<Dictionary<string, string?>>? change = null)
    {
        var v = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["procedure"] = "0195f5a0-0000-7000-8000-0000000000aa", ["occurred_at"] = "2027-02-10T19:30:00Z", ["performed_by"] = "0195f5a0-0000-7000-8000-000000000001",
            ["method"] = "demonstration", ["deviations_found"] = "no", ["result"] = "satisfactory", ["uses_tagout"] = "false", ["full_protection_prompt"] = "false",
        };
        change?.Invoke(v);
        return v;
    }

    [Fact] // SAF-28-AC1 / SAF-30-AC3: a complete no-tagout record misses nothing (topics and the document are not required)
    public void SAF28_GivenCompleteRecord_WhenChecked_ThenNothingMissing() =>
        Assert.Empty(PackConditionalCertifyRules.Missing(InspectionLayout, Complete()));

    [Fact] // SAF-28-AC2: method removed: method is the (first) missing field
    public void SAF28_AC2_GivenMethodEmpty_WhenChecked_ThenMethodFirst()
    {
        var missing = PackConditionalCertifyRules.Missing(InspectionLayout, Complete(v => v.Remove("method")));
        Assert.Equal(["method"], missing);
    }

    [Fact] // SAF-28-AC2: method other with an empty note names method_note; method other with a note is complete
    public void SAF28_AC2_GivenMethodOtherWithoutNote_WhenChecked_ThenMethodNote()
    {
        Assert.Equal(["method_note"], PackConditionalCertifyRules.Missing(InspectionLayout, Complete(v => v["method"] = "other")));
        Assert.Empty(PackConditionalCertifyRules.Missing(InspectionLayout, Complete(v =>
        {
            v["method"] = "other";
            v["method_note"] = "Walk-through with the shift lead";
        })));
    }

    [Fact] // spec 9 "names the first empty field": several gaps come back in layout order, the first is the earliest field
    public void F503_GivenSeveralGaps_WhenChecked_ThenLayoutOrder()
    {
        var missing = PackConditionalCertifyRules.Missing(InspectionLayout, Complete(v =>
        {
            v.Remove("result");
            v.Remove("performed_by");
            v["method"] = "other";
        }));
        Assert.Equal(["performed_by", "method_note", "result"], missing);
    }

    [Fact] // SAF-30-AC1/AC2: a tagout record needs the six topics, and the document when the prompt is set; the document is named last
    public void SAF30_GivenTagoutWithPrompt_WhenTopicsAnsweredAndDocEmpty_ThenDocMissing()
    {
        var v = Complete(x =>
        {
            x["uses_tagout"] = "true";
            x["full_protection_prompt"] = "true";
            foreach (var t in new[] { "a", "b", "c", "d", "e", "f" }) x["tag_topic_" + t] = "covered";
        });
        Assert.Equal(["full_protection_doc"], PackConditionalCertifyRules.Missing(InspectionLayout, v));
        v["full_protection_doc"] = "0195f5a0-0000-7000-8000-000000000881";
        Assert.Empty(PackConditionalCertifyRules.Missing(InspectionLayout, v));
    }

    [Fact] // SAF-30-AC1: uses_tagout true with no topic answered: the six topic codes in order (no document when the prompt is false)
    public void SAF30_GivenTagoutWithoutTopics_WhenChecked_ThenSixTopics() =>
        Assert.Equal(["tag_topic_a", "tag_topic_b", "tag_topic_c", "tag_topic_d", "tag_topic_e", "tag_topic_f"],
            PackConditionalCertifyRules.Missing(InspectionLayout, Complete(x => x["uses_tagout"] = "true")));

    [Theory] // checklist floor: null, empty and whitespace-only values of a conditionally required field are missing
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Boundary_GivenBlankNote_WhenMethodOther_ThenMissing(string? blank) =>
        Assert.Equal(["method_note"], PackConditionalCertifyRules.Missing(InspectionLayout, Complete(v =>
        {
            v["method"] = "other";
            v["method_note"] = blank;
        })));

    [Fact] // required_if compares the controlling value exactly: "Other" (case) and an absent controlling field do not trigger the condition
    public void IsRequired_GivenNonMatchingControl_WhenChecked_ThenNotRequired()
    {
        var note = InspectionLayout.Single(f => f.Code == "method_note");
        Assert.False(PackConditionalCertifyRules.IsRequired(note, Complete(v => v["method"] = "Other")));
        Assert.False(PackConditionalCertifyRules.IsRequired(note, Complete(v => v.Remove("method"))));
        Assert.True(PackConditionalCertifyRules.IsRequired(note, Complete(v => v["method"] = "other")));
        Assert.True(PackConditionalCertifyRules.IsRequired(InspectionLayout.Single(f => f.Code == "result"), Complete()), "required_at certify is always required");
    }
}
