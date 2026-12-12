using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13b R2 review fix items (QA, red first; the orchestrator's review of the R2 head), structural part (the integration part is
/// Tests.Integration/Run13b/HealthcareFixR2Tests):
/// FX2-E. The impairment board, history and prompt-dismissal reads push the caller's site set into the query BEFORE the 5000 bound (inside
///        ImpairmentRows.RowsAsync and PromptDismissalRows.RowsAsync a Contains over the site set appears before the first ".Take("), and the
///        three sources implement IPackRowSourceTruncation (the R1 FX1/FX2 rule for the R1 sources).
/// FX2-nit. HealthcareReads.Truncated ACCUMULATES across the reads of one run (a source reading several record types keeps true once any
///        read hit the bound): the assignment is "Truncated |= ..." or "Truncated = Truncated || ...", never a plain overwrite. Asserted on
///        the source text because an integration test needs more than 5000 rows.
/// Missing files make a test FAIL with a message, never throw unhandled.
/// </summary>
public sealed class Run13bFixR2Tests
{
    private static string HealthcareSrc => Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Modules.Healthcare");

    private static string BoardFile => Path.Combine(HealthcareSrc, "ImpairmentBoard.cs");

    private static string ReportRowsFile => Path.Combine(HealthcareSrc, "HealthcareReportRows.cs");

    private static string Read(string path)
    {
        Assert.True(File.Exists(path), $"the source file exists: {path}");
        return Regex.Replace(File.ReadAllText(path), @"//[^\n]*", string.Empty);
    }

    private static string Body(string text, string signature, int from = 0)
    {
        var start = text.IndexOf(signature, from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"the source carries \"{signature}\"");
        var open = text.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[start..(i + 1)];
        }

        Assert.Fail($"\"{signature}\": unbalanced braces");
        return string.Empty;
    }

    private static readonly Regex SiteContains = new(@"\b\w*[sS]ites?\w*\s*!?\.\s*Contains\s*\(", RegexOptions.CultureInvariant);

    private static void SiteFilterBeforeTake(string body, string what)
    {
        var take = body.IndexOf(".Take(", StringComparison.Ordinal);
        Assert.True(take >= 0, $"{what}: the read is bounded by .Take(");
        var site = SiteContains.Match(body);
        Assert.True(site.Success && site.Index < take, $"{what}: the site set filters the query before .Take( (first site Contains at "
            + (site.Success ? site.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none") + $", first .Take( at {take})");
    }

    [Fact] // FX2-E: ImpairmentRows.RowsAsync (board and history) filters the site set in the query before Take(MaxRecords)
    public void FX2E_GivenImpairmentRows_WhenRead_ThenSiteFilterBeforeTake()
    {
        var text = Read(BoardFile);
        var cls = text.IndexOf("class ImpairmentRows", StringComparison.Ordinal);
        Assert.True(cls >= 0, "ImpairmentRows is declared");
        SiteFilterBeforeTake(Body(text, "RowsAsync(", cls), "ImpairmentRows.RowsAsync");
    }

    [Fact] // FX2-E: PromptDismissalRows.RowsAsync filters the site set in the query before Take(MaxRecords)
    public void FX2E_GivenPromptDismissalRows_WhenRead_ThenSiteFilterBeforeTake()
    {
        var text = Read(BoardFile);
        var cls = text.IndexOf("class PromptDismissalRows", StringComparison.Ordinal);
        Assert.True(cls >= 0, "PromptDismissalRows is declared");
        SiteFilterBeforeTake(Body(text, "RowsAsync(", cls), "PromptDismissalRows.RowsAsync");
    }

    [Theory] // FX2-E: the board, history and dismissal sources report a hit of their bound (IPackRowSourceTruncation)
    [InlineData("ImpairmentBoardRows")]
    [InlineData("ImpairmentHistoryRows")]
    [InlineData("PromptDismissalRows")]
    public void FX2E_GivenR2RowSource_WhenDeclared_ThenImplementsTruncation(string className)
    {
        var decl = new Regex(@"class\s+" + className + @"\b[^{]*\{", RegexOptions.CultureInvariant).Match(Read(BoardFile));
        Assert.True(decl.Success, $"the source declares class {className}");
        Assert.True(decl.Value.Contains("IPackRowSourceTruncation", StringComparison.Ordinal), $"{className} implements IPackRowSourceTruncation: {decl.Value.Trim()}");
    }

    [Fact] // FX2-nit: HealthcareReads.Truncated accumulates across the reads of one run (|= or = Truncated ||), never a plain overwrite
    public void FX2Nit_GivenHealthcareReads_WhenRead_ThenTruncatedAccumulates()
    {
        var text = Read(ReportRowsFile);
        var cls = text.IndexOf("class HealthcareReads", StringComparison.Ordinal);
        Assert.True(cls >= 0, "HealthcareReads is declared");
        var body = Body(text, "RecordsAsync(", cls);
        var assignments = Regex.Matches(body, @"\bTruncated\s*(\|?=)\s*([^;]*);").ToList();
        Assert.NotEmpty(assignments);
        Assert.All(assignments, m => Assert.True(m.Groups[1].Value == "|=" || Regex.IsMatch(m.Groups[2].Value, @"^\s*Truncated\s*\|\|"),
            "Truncated keeps an earlier hit of the same run: " + m.Value));
    }
}
