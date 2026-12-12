using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 round R2a, CO-R7-11 part (CSE-R6-39): source reads of the record packet. Comments are stripped before matching (the Run7RoundR1Tests
/// convention), so a fix explained in a comment but missing in code fails.
/// </summary>
public partial class Run7RoundR2aTests
{
    private static string CoR711PacketSource()
    {
        var text = File.ReadAllText(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Modules.Reporting", "RecordPacketService.cs"));
        text = Regex.Replace(text, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(text, @"//[^\n]*", string.Empty);
    }

    [Fact] // CO-R7-11-AC7 (structural half): the packet's held-file filter uses FileScan.IsHeld and no line that reads scan_status tests the non-existent states "pending" or "failed" (main aa4bbb2: RecordPacketService.cs:214 `is "pending" or "infected" or "failed"`)
    public void CO_R7_11_AC7_GivenPacketSource_WhenScanned_ThenHeldFilterUsesFileScanAndNoInventedScanStates()
    {
        var src = CoR711PacketSource();
        var scanLines = src.Split('\n').Where(l => l.Contains("scan_status", StringComparison.Ordinal)).ToList();
        var bad = scanLines.Where(l => l.Contains("\"pending\"", StringComparison.Ordinal) || l.Contains("\"failed\"", StringComparison.Ordinal)).Select(l => l.Trim()).ToList();
        Assert.True(bad.Count == 0, "no scan_status test of \"pending\" or \"failed\" (not scan states; FileScan.IsHeld is the rule): " + string.Join(" | ", bad));
        Assert.Matches(@"FileScan\.IsHeld\(", src);
        Assert.Matches(@"FileScan\.HeldReason\(", src);
        Assert.Contains("files_withheld", src, StringComparison.Ordinal);
    }
}
