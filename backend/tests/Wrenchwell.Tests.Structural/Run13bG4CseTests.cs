using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13b Gate 4 Compliance/Security findings (QA, red first), structural part (the integration tests are in
/// Tests.Integration/Run13b/HealthcareG4CseTests).
/// CONTRACT CSE-13: the impairment late margin is DATA (the pack setting healthcare.late_margin_minutes, its default in the pack); the
///   Healthcare module carries no code literal fallback "?? 60" for it (an unresolved setting fails closed). Asserted on source text because
///   the shipped setting always resolves in an integration world.
/// </summary>
public sealed class Run13bG4CseTests
{
    private static string Read(string path)
    {
        Assert.True(File.Exists(path), $"the source file exists: {path}");
        return Regex.Replace(File.ReadAllText(path), @"//[^\n]*", string.Empty);
    }

    [Fact] // G4-CSE-13: ImpairmentService has no "?? 60" literal fallback for the late margin
    public void G4_CSE13_GivenImpairmentService_ThenNoLiteralLateMargin()
    {
        var text = Read(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Modules.Healthcare", "ImpairmentService.cs"));
        Assert.DoesNotMatch(new Regex(@"\?\?\s*60\b"), text);
    }

    private static readonly Regex DownloadRefusal = new(
        @"job\.RelatedType\s*==\s*PacketSectionRules\.SiteFile\s*\?\s*""(?<site>[^""]*)""[^\n]*\n\s*:\s*""(?<other>[^""]*)""", RegexOptions.CultureInvariant);

    [Fact] // G4-R4-4 (retargeted to the download, disclosed): the download refusal for a site_file job names the records export permission and not reports.export; the other kinds' message is unchanged
    public void G4_R4_4_GivenDownloadRefusal_ThenSiteFileNamesRecordsExportOnly()
    {
        var text = File.ReadAllText(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Modules.Reporting", "RecordPacketService.cs"));
        var m = DownloadRefusal.Match(text);
        Assert.True(m.Success, "RecordPacketService has the site_file branch of the download refusal (job.RelatedType == PacketSectionRules.SiteFile ? ... : ...)");
        Assert.Contains("records export", m.Groups["site"].Value, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex("reports[ .]export", RegexOptions.IgnoreCase), m.Groups["site"].Value);
        Assert.Equal("Downloading this audit packet needs the records export permission at the record's site and reports.export.", m.Groups["other"].Value);
    }

    [Fact] // G4-CSE-13 negative control: the pattern catches the R2 shape
    public void G4_CSE13_GivenR2Shape_ThenPatternBites() =>
        Assert.Matches(new Regex(@"\?\?\s*60\b"), "(await PackSettingReads.ResolveAsync(db, code, site, key, day, ct)).Int ?? 60;");
}
