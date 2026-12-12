using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13b R1 review fix items (QA, red first; orchestrator review of 07d172fe), structural part:
/// FX1. HealthcareReads.RecordsAsync and LifeSafetyUnflaggedRows.RowsAsync bound their read with Take(MaxRecords); the site set must filter
///      the query BEFORE the bound (a site-restricted caller never gets an empty or truncated list from other sites' rows filling the bound).
///      Asserted on the source text: inside each method a Contains over the site set appears before the first ".Take(".
/// FX2. A source that hits the bound says so: the four Healthcare row sources implement IPackRowSourceTruncation (Reporting then answers
///      truncated true, never a silent drop).
/// FX4. The "a failed outside-party test needs its asset" refusal (422 assetId) runs in PrepareCreateAsync (before anything is written), not in
///      CreatedAsync (after the insert work). Added beyond the brief because the integration test of the item is a pin (the request
///      transaction already rolls back), so this is the red half of the item.
/// Missing files make a test FAIL with a message, never throw unhandled.
/// </summary>
public sealed class Run13bFixR1Tests
{
    private static string HealthcareSrc => Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Modules.Healthcare");

    private static string ReportRowsFile => Path.Combine(HealthcareSrc, "HealthcareReportRows.cs");

    private static string HookFile => Path.Combine(HealthcareSrc, "HealthcareRecordHook.cs");

    private static string Read(string path)
    {
        Assert.True(File.Exists(path), $"the source file exists: {path}");
        return File.ReadAllText(path);
    }

    /// <summary>The text of the member starting at <paramref name="signature"/> (searched from <paramref name="from"/>) up to its closing brace (brace matched).</summary>
    private static string Body(string text, string signature, int from = 0)
    {
        var start = text.IndexOf(signature, from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"the source carries \"{signature}\"");
        var open = text.IndexOf('{', start);
        Assert.True(open > 0, $"\"{signature}\" has a body");
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[start..(i + 1)];
        }

        Assert.Fail($"\"{signature}\": unbalanced braces");
        return string.Empty;
    }

    // a Contains over a site collection (sites.Contains(...), siteList.Contains(...), allowedSites.Contains(...))
    private static readonly Regex SiteContains = new(@"\b\w*[sS]ites?\w*\s*!?\.\s*Contains\s*\(", RegexOptions.CultureInvariant);

    private static void SiteFilterBeforeTake(string body, string what)
    {
        var take = body.IndexOf(".Take(", StringComparison.Ordinal);
        Assert.True(take >= 0, $"{what}: the read is bounded by .Take( (the bound stays; only its order with the site filter changes)");
        var site = SiteContains.Match(body);
        Assert.True(site.Success && site.Index < take,
            $"{what}: the site set filters the query before .Take( (a Where on the site with sites.Contains before the bound); first site Contains at "
            + (site.Success ? site.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none") + $", first .Take( at {take}");
    }

    [Fact] // FX1: HealthcareReads.RecordsAsync filters the site set in the query before Take(MaxRecords)
    public void FX1_GivenRecordsAsync_WhenRead_ThenSiteFilterBeforeTake()
    {
        var text = Read(ReportRowsFile);
        SiteFilterBeforeTake(Body(text, "RecordsAsync(string typeCode"), "HealthcareReads.RecordsAsync");
    }

    [Fact] // FX1: LifeSafetyUnflaggedRows.RowsAsync filters the site set in the query before Take(MaxRecords)
    public void FX1_GivenLifeSafetyUnflaggedRows_WhenRead_ThenSiteFilterBeforeTake()
    {
        var text = Read(ReportRowsFile);
        var cls = text.IndexOf("class LifeSafetyUnflaggedRows", StringComparison.Ordinal);
        Assert.True(cls >= 0, "the source carries class LifeSafetyUnflaggedRows");
        SiteFilterBeforeTake(Body(text, "RowsAsync(IReadOnlySet<Guid>? sites", cls), "LifeSafetyUnflaggedRows.RowsAsync");
    }

    [Theory] // FX2: each of the four Healthcare row sources reports a hit of its bound (IPackRowSourceTruncation)
    [InlineData("CodeEditionRows")]
    [InlineData("WaiverRows")]
    [InlineData("EmergencySupplyRows")]
    [InlineData("LifeSafetyUnflaggedRows")]
    public void FX2_GivenHealthcareRowSource_WhenDeclared_ThenImplementsTruncation(string className)
    {
        var text = Read(ReportRowsFile);
        var decl = new Regex(@"class\s+" + className + @"\b[^{]*\{", RegexOptions.CultureInvariant).Match(text);
        Assert.True(decl.Success, $"the source declares class {className}");
        Assert.True(decl.Value.Contains("IPackRowSourceTruncation", StringComparison.Ordinal),
            $"{className} implements IPackRowSourceTruncation (a source that hits HealthcareReads.MaxRecords answers truncated, never a silent drop): {decl.Value.Trim()}");
    }

    [Fact] // FX4: the asset check of a failed outside-party test is in PrepareCreateAsync, and CreatedAsync no longer refuses it after the insert
    public void FX4_GivenFailedOutsideTestWithoutAsset_WhenChecked_ThenInPrepareCreateNotCreated()
    {
        var text = Read(HookFile);
        var prepare = Body(text, "Task<string?> PrepareCreateAsync(");
        var created = Body(text, "Task CreatedAsync(");
        Assert.True(prepare.Contains("\"assetId\"", StringComparison.Ordinal),
            "PrepareCreateAsync refuses a failed hcf_outside_party_test with no asset (422 naming assetId) before anything is written");
        Assert.False(Regex.IsMatch(created, @"ValidationException\s*\(\s*""assetId""", RegexOptions.CultureInvariant),
            "CreatedAsync (after the insert work) no longer carries the assetId refusal: it moved to PrepareCreateAsync");
    }
}
