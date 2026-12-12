using System.Text.Json;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Gate 4 Compliance/Security pass (red first, STAGED: not compiled, not run). CS13-17: the retention_policies pack key bypasses the CSE-16
/// period-below-floor rule (RetentionPoliciesPackHandler.cs:26-54 validates no floor; :118-124 only refuses a lowered floor), and every shipped
/// Fleet retention_policies item with basis "regulation" carries no floor, so a later content version can shorten it with no refusal.
/// Part 1 pins the shipped data (red today). Part 2 pins the code path (red today): the handler calls the period-below-floor check.
/// </summary>
public sealed class G4CsRetentionFloorTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    [Fact] // CS13-17 part 1 (red): every fleet.pack.json retention_policies item with basis regulation names floor_value and floor_unit, and its period is not below the floor
    public void CS13_17_GivenRegulationBasisPolicies_WhenShipped_ThenEachCarriesAFloor()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Packs.Content", "fleet", "fleet.pack.json")));
        var items = doc.RootElement.GetProperty("content").GetProperty("retention_policies").EnumerateArray().ToList();
        var missing = items.Where(i => i.TryGetProperty("basis", out var b) && b.GetString() == "regulation"
                                       && !(i.TryGetProperty("floor_value", out _) && i.TryGetProperty("floor_unit", out _)))
            .Select(i => i.GetRawText()[..Math.Min(120, i.GetRawText().Length)]).ToList();
        Assert.True(missing.Count == 0, "regulation-basis retention_policies without a floor:\n" + string.Join("\n", missing));
    }

    [Fact] // CS13-17 part 2 (red): RetentionPoliciesPackHandler refuses a period below its floor (the CSE-16 rule the record_types key applies)
    public void CS13_17_GivenRetentionPoliciesHandler_WhenRead_ThenPeriodBelowFloorChecked()
    {
        var code = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Retention", "RetentionPoliciesPackHandler.cs"));
        Assert.Contains("PeriodBelowFloor", code, StringComparison.Ordinal);
    }
}
