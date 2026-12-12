using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 round R2a, CO-R7-13 structural part (CSE-R6-30 audit entity type and event catalog agreement; CSE-R6-48 cost key). Comments are
/// stripped before matching (the Run6G4CseTests convention), so a fix explained in a comment but missing in code fails.
/// </summary>
public partial class Run7RoundR2aTests
{
    private static readonly string Co13Src = Path.Combine(RepoPaths.Backend, "src");

    private static string Co13Code(params string[] parts)
    {
        var text = File.ReadAllText(Path.Combine([Co13Src, .. parts]));
        text = Regex.Replace(text, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(text, @"//[^\n]*", string.Empty);
    }

    [Fact] // CO-R7-13-AC4 (structural): WorkEntityTypes declares ClockExtension = "work_order_clock_extension" and ClockCorrection = "work_order_clock_correction"; DeadlineClocks writes no audit row typed WorkEntityTypes.Clock with an extension (e.Id) or correction (correction.Id) id; the event catalog lists both entity types
    public void CO_R7_13_AC4_GivenSources_WhenScanned_ThenExtensionAndCorrectionEntityTypesDeclaredUsedAndCatalogued()
    {
        var types = Co13Code("Wrenchwell.Modules.Work.Contracts", "WorkOrderStateTable.cs");
        Assert.Matches(@"const\s+string\s+ClockExtension\s*=\s*""work_order_clock_extension""", types);
        Assert.Matches(@"const\s+string\s+ClockCorrection\s*=\s*""work_order_clock_correction""", types);

        var clocks = Co13Code("Wrenchwell.Modules.Work", "DeadlineClocks.cs");
        var wrong = Regex.Matches(clocks, @"WorkEntityTypes\.Clock\s*,\s*(e|correction)\.Id\b").Select(m => m.Value).ToList();
        Assert.True(wrong.Count == 0, "extension/correction audit rows typed as the clock: " + string.Join("; ", wrong));
        Assert.True(Regex.Matches(clocks, @"WorkEntityTypes\.ClockExtension\b").Count >= 4, "the four extension audit sites use WorkEntityTypes.ClockExtension");
        Assert.Matches(@"WorkEntityTypes\.ClockCorrection\b", clocks);

        var catalog = File.ReadAllText(Path.Combine(RepoPaths.Backend, "..", "docs", "audit", "event-catalog.md"));
        Assert.Contains("work_order_clock_extension", catalog, StringComparison.Ordinal);
        Assert.Contains("work_order_clock_correction", catalog, StringComparison.Ordinal);
    }
}
