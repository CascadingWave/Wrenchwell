using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 Gate 4 self-close review round 1, structural half (QA31, red first; head 280d968f): code_review_r1_280d968f.json findings 5 (cost
/// half) and 7 under the Developer dispositions CR1-5 and CR1-7. The behaviour halves are integration tests (Run12/CR1PackContentTests H5a-d,
/// Run12/CR1RetentionLapseTests R7a-b); the cost of a full catalog scan and a host/database clock skew in the "host behind" direction are not
/// drivable from the integration host, hence source checks. QA decisions (each lives here once; the Developer honours them or raises them):
/// S5a. (red, CR1-5 cost) PackRecordService.IsProcedureHeaderTypeAsync no longer scans platform.pack_content_version unbounded: its body names the
///      pin (pack_switch / content_version_id / PackContentPins / Pin) - red today: one lateral jsonb scan of every version of every pack.
/// S5b. (guard, sibling) the lookup still reads document_kinds header_record_type (the CSE-9 rule is kept).
/// S7a. (red, CR1-7) RetentionService.LapseStaleAsync takes its cutoff from the database clock: its body has no clock.UtcNow and reads DbClock -
///      red today: "clock.UtcNow.AddDays(-AcknowledgmentLapseDays)".
/// S7b. (guard, sibling) the 30-day rule is kept (AcknowledgmentLapseDays = 30).
/// Assumption: the per-request cache of the header lookup (CR1-5 second half) is not pinned (an implementation choice; no observable answer).
/// Cross-organization: n/a (source checks).
/// </summary>
public sealed class Run12RoundCR1Tests
{
    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoPaths.Backend, "src" }.Concat(parts).ToArray()));

    /// <summary>The member from its signature to the next documented member (expression- or block-bodied).</summary>
    private static string Member(string text, string name)
    {
        var m = Regex.Match(text, @"\b(Task|Task<[^>]+>|void|bool)\s+" + Regex.Escape(name) + @"\s*\(");
        Assert.True(m.Success, $"the method {name} exists");
        var next = text.IndexOf("/// <summary>", m.Index, StringComparison.Ordinal);
        return next < 0 ? text[m.Index..] : text[m.Index..next];
    }

    private static string HeaderLookup => Member(Src("Wrenchwell.Modules.Retention", "PackRecordService.cs"), "IsProcedureHeaderTypeAsync");

    private static string RetentionText => Src("Wrenchwell.Modules.Retention", "RetentionService.cs");

    [Fact] // S5a (red, CR1-5 cost): the header-type lookup is bounded by the pinned/current content version, not every version of every pack
    public void CR1_5_GivenHeaderTypeLookup_ThenBoundedByThePin()
    {
        var body = HeaderLookup;
        Assert.True(Regex.IsMatch(body, "pack_switch|content_version_id|PackContentPins|Pin", RegexOptions.None),
            "S5a (CR1-5): IsProcedureHeaderTypeAsync scans every platform.pack_content_version row; restrict it to the pinned or current version:\n" + body);
    }

    [Fact] // S5b (guard, sibling): the lookup still reads the document kinds' header_record_type
    public void CR1_5_Sibling_GivenHeaderTypeLookup_ThenStillReadsHeaderRecordType() =>
        Assert.Contains("header_record_type", HeaderLookup, StringComparison.Ordinal);

    [Fact] // S7a (red, CR1-7): the lapse cutoff reads the database clock, not the host clock
    public void CR1_7_GivenLapseOfAcknowledgments_ThenCutoffFromDatabaseClock()
    {
        var body = Member(RetentionText, "LapseStaleAsync");
        Assert.False(body.Contains("clock.UtcNow", StringComparison.Ordinal), "S7a (CR1-7): LapseStaleAsync takes its cutoff from the host clock (clock.UtcNow):\n" + body);
        Assert.True(body.Contains("DbClock", StringComparison.Ordinal), "S7a (CR1-7): LapseStaleAsync reads the database clock (DbClock):\n" + body);
    }

    [Fact] // S7b (guard, sibling): the 30-day lapse rule is kept
    public void CR1_7_Sibling_GivenLapseRule_Then30DaysKept() =>
        Assert.Matches(@"AcknowledgmentLapseDays\s*=\s*30\s*;", RetentionText);
}
