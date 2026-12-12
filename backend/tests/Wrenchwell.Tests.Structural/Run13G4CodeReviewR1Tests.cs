using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13 Gate 4, Developer self-review round 1 (red first). CR1-4: PackRecordVehicles.CorrectedToAsync read every vehicle-correction addendum of
/// the organization into memory and parsed each one (no vehicle filter in SQL), once per vehicle on the gates, the board, the tiles and the cover
/// finders. The method must filter on the stored value in SQL (lower-cased jsonb text against the vehicle id text) and must not parse the
/// addenda in memory. The behaviour (an upper-case stored uuid still counts) is G4Cr1Tests.CR1_4 in the integration suite.
/// </summary>
public sealed class Run13G4CodeReviewR1Tests
{
    private static string Body()
    {
        var code = File.ReadAllText(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Data", "PackRecordVehicles.cs"));
        var start = code.IndexOf("Task<List<Guid>> CorrectedToAsync(", StringComparison.Ordinal);
        Assert.True(start >= 0, "CorrectedToAsync is in PackRecordVehicles.cs");
        var end = code.IndexOf("public static", start + 10, StringComparison.Ordinal);
        return code[start..(end < 0 ? code.Length : end)];
    }

    [Fact] // CR1-4 (red): CorrectedToAsync compares the stored value in SQL (lower(...) against the vehicle id text), not after loading every correction
    public void CR1_4_GivenCorrectedToAsync_WhenRead_ThenVehicleFilteredInSql()
    {
        var body = Body();
        Assert.Matches(new Regex(@"lower\s*\(", RegexOptions.IgnoreCase), body);
        Assert.DoesNotContain("Guid.TryParse(", body, StringComparison.Ordinal); // no in-memory parse of each loaded correction
    }
}
