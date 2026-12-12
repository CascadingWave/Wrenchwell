using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 9 R6-FIX step (QA, red first): structural scans of the R7 delta items. R7-4: the dead OnPairs helper of PackRecordService is removed (no
/// declaration and no caller anywhere in the source). R7-2: FakeTimeSourceProvider is registered only behind the Clock:Fake:Enabled flag (the
/// registration line sits under a branch that names the flag). Each scanner has a planted control.
/// </summary>
public sealed class Run9FixScanTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    public static List<string> OnPairsFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => Regex.IsMatch(StripComments(f.Text), @"\bOnPairs\s*\(")).Select(f => f.File)];

    [Fact] // R7-4: no source declares or calls OnPairs (the dead helper at PackRecordService.cs:471 is deleted)
    public void R7_4_GivenSources_WhenScanned_ThenNoOnPairsHelper()
    {
        var bad = OnPairsFindings(SourceFiles().Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))));
        Assert.True(bad.Count == 0, "OnPairs still present in: " + string.Join(", ", bad));
    }

    [Fact] // R7-4 control: a planted declaration is named; a comment mention is not
    public void R7_4_Control_GivenPlanted_WhenScanned_ThenNamed()
    {
        Assert.Equal(["p.cs"], OnPairsFindings([("p.cs", "private static Expression<Func<PackRecord, bool>> OnPairs(IReadOnlyList<(Guid, Guid)> on) => null!;")]));
        Assert.Empty(OnPairsFindings([("p.cs", "// OnPairs(...) was removed (R7-4)")]));
    }

    public static bool FakeGated(string registration)
    {
        var code = StripComments(registration);
        var line = Regex.Match(code, @"Add\w*<\s*ITimeSourceProvider\s*,\s*FakeTimeSourceProvider\s*>");
        if (!line.Success) return true; // not registered here at all
        var before = code[..line.Index];
        var lastIf = before.LastIndexOf("if", StringComparison.Ordinal);
        return lastIf >= 0 && before[lastIf..].Contains("Clock:Fake:Enabled", StringComparison.Ordinal);
    }

    [Fact] // R7-2: the FakeTimeSourceProvider registration in Hosting sits under a branch that reads Clock:Fake:Enabled
    public void R7_2_GivenHostingRegistration_WhenScanned_ThenFakeProviderGated()
    {
        var hosting = Path.Combine(Src, "Wrenchwell.Hosting");
        var files = Directory.EnumerateFiles(hosting, "*.cs", SearchOption.AllDirectories).Where(f => File.ReadAllText(f).Contains("FakeTimeSourceProvider", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(files);
        foreach (var f in files) Assert.True(FakeGated(File.ReadAllText(f)), $"{Path.GetFileName(f)} registers FakeTimeSourceProvider without the Clock:Fake:Enabled gate");
    }

    [Fact] // R7-2 control
    public void R7_2_Control_GivenPlantedRegistrations_WhenScanned_ThenGateDetected()
    {
        Assert.False(FakeGated("services.AddScoped<ITimeSourceProvider, FakeTimeSourceProvider>();"));
        Assert.True(FakeGated("if (cfg[\"Clock:Fake:Enabled\"] == \"true\") services.AddScoped<ITimeSourceProvider, FakeTimeSourceProvider>();"));
    }
}
