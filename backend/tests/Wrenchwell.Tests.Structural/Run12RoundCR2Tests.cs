using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 Gate 4 self-close review round 2, structural half (QA32, red first; head 832b2ab0): code_review_r2_832b2ab0.json findings 2 (cost half)
/// and 3 under the Developer dispositions CR2-2 and CR2-3. The behaviour halves are integration tests (Run12/CR2ExportListBoundTests E2a-c,
/// Run12/CR2AcknowledgedAtClockTests K3a-c). QA decisions (each lives here once; the Developer honours them or raises them):
/// S2a. (red, CR2-2) ExportService.ListAsync bounds the pages it scans: the paging loop's condition or body names a page/scan cap (a constant or
///      variable whose name contains MaxPages, PageCap, PagesMax, ScanCap, ScanMax, MaxScan or ScanLimit, or a "pages &lt;" / "scanned &lt;"
///      comparison) - red today: "for (var skip = 0; views.Count &lt; ListMax; skip += ListMax)" ends only at 200 visible rows or the table end.
/// S2b. (guard, sibling) the list keeps its 200-row limit (ListMax = 200) and still re-checks visibility (VisibleAsync) for what it lists.
/// S3a. (red, CR2-3) RetentionService stamps no acknowledgment with the host clock: no "AcknowledgedAt = clock.UtcNow" remains (today two:
///      ProposeAsync and AcknowledgeFloorAsync).
/// S3b. (guard, sibling) the lapse cutoff stays on the database clock (LapseStaleAsync reads DbClock, CR1-7).
/// Assumption: the SQL half of CR2-2 (the site/requester predicate) is pinned by behaviour (E2b: Ivy's oldest rows behind 5,000 invisible ones are
/// still listed), not by source text (the predicate's shape is the Developer's choice). Cross-organization: n/a (source checks).
/// </summary>
public sealed class Run12RoundCR2Tests
{
    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoPaths.Backend, "src" }.Concat(parts).ToArray()));

    /// <summary>The member from its signature to the next documented member (expression- or block-bodied).</summary>
    private static string Member(string text, string name)
    {
        var m = Regex.Match(text, @"\b(Task(<[^()=;]*?>)?|void|bool)\s+" + Regex.Escape(name) + @"\s*\(");
        Assert.True(m.Success, $"the method {name} exists");
        var next = text.IndexOf("public async", m.Index + 1, StringComparison.Ordinal);
        var doc = text.IndexOf("/// <summary>", m.Index, StringComparison.Ordinal);
        var end = new[] { next, doc }.Where(i => i > 0).DefaultIfEmpty(text.Length).Min();
        return text[m.Index..end];
    }

    private static string ExportText => Src("Wrenchwell.Modules.Exports", "ExportService.cs");

    private static string ExportList => Member(ExportText, "ListAsync");

    private static string RetentionText => Src("Wrenchwell.Modules.Retention", "RetentionService.cs");

    [Fact] // S2a (red, CR2-2): the export list bounds the pages it scans
    public void CR2_2_GivenExportList_ThenPagesScannedAreCapped()
    {
        var body = ExportList;
        Assert.True(Regex.IsMatch(body, @"MaxPages|PageCap|PagesMax|ScanCap|ScanMax|MaxScan|ScanLimit|\bpages\s*<|\bscanned\s*<", RegexOptions.IgnoreCase),
            "S2a (CR2-2): ExportService.ListAsync pages through every manifest until 200 are visible; cap the pages it scans:\n" + body);
    }

    [Fact] // S2b (guard, sibling): the 200-row limit and the visibility re-check stay
    public void CR2_2_Sibling_GivenExportList_ThenLimitAndVisibilityKept()
    {
        Assert.Matches(@"ListMax\s*=\s*200\s*;", ExportText);
        Assert.Contains("VisibleAsync", ExportList, StringComparison.Ordinal);
    }

    [Fact] // S3a (red, CR2-3): no acknowledgment is stamped with the host clock
    public void CR2_3_GivenAcknowledgmentWrites_ThenNoHostClockStamp() =>
        Assert.False(Regex.IsMatch(RetentionText, @"AcknowledgedAt\s*=\s*clock\.UtcNow"),
            "S3a (CR2-3): RetentionService stamps AcknowledgedAt with the host clock (clock.UtcNow); stamp it on the database clock (DbClock)");

    [Fact] // S3b (guard, sibling): the lapse cutoff stays on the database clock
    public void CR2_3_Sibling_GivenLapse_ThenCutoffStillDatabaseClock() =>
        Assert.Contains("DbClock", Member(RetentionText, "LapseStaleAsync"), StringComparison.Ordinal);
}
