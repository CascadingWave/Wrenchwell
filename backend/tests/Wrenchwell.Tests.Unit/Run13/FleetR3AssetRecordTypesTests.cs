using System.Text.Json;
using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Tests.Unit.Run13;

/// <summary>
/// Run 13 R3 close, Developer decision F1281 (R3-Q2, red first): a class's pack_config names the pack record types a person starts from an
/// asset of the class (asset_record_types, pack data; the asset page offers "New &lt;type&gt;" for each, linking to the new-record form with
/// ?assetId=). The key is a list of record type codes; anything else is refused at load with the path.
/// </summary>
public sealed class FleetR3AssetRecordTypesTests
{
    private static List<(string Path, string Message)> Problems(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return [.. ClassPackConfigRules.Validate(doc.RootElement.Clone())];
    }

    [Fact] // F1281: asset_record_types listing record type codes is a class pack_config key (red before F1281: "key asset_record_types is not a class pack_config key")
    public void F1281_GivenAssetRecordTypes_WhenValidated_ThenNoProblem() =>
        Assert.Empty(Problems("""{"record_noun":"fleet vehicle","asset_record_types":["periodic_inspection_report"]}"""));

    [Theory] // F1281 (negative): not a list, a non-text item, an empty item and an item that is not a lower-case code are each refused naming asset_record_types
    [InlineData("""{"asset_record_types":"periodic_inspection_report"}""")]
    [InlineData("""{"asset_record_types":[12]}""")]
    [InlineData("""{"asset_record_types":[""]}""")]
    [InlineData("""{"asset_record_types":["Periodic Inspection"]}""")]
    public void F1281_GivenBadAssetRecordTypes_WhenValidated_ThenRefusedWithPath(string json)
    {
        var problems = Problems(json);
        Assert.Contains(problems, p => p.Path.StartsWith(".asset_record_types", StringComparison.Ordinal) && !p.Message.Contains("is not a class pack_config key", StringComparison.Ordinal));
    }

    [Fact] // F1281: the shipped Fleet vehicle class names periodic_inspection_report (and only record types the same file ships)
    public void F1281_GivenShippedFleet_WhenRead_ThenVehicleStartsThePeriodicReport()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Wrenchwell.Packs.Content"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var file = Path.Combine(dir!.FullName, "src", "Wrenchwell.Packs.Content", "fleet", "fleet.pack.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var content = doc.RootElement.GetProperty("content");
        var vehicle = content.GetProperty("asset_classes").EnumerateArray().Single(c => c.GetProperty("code").GetString() == "vehicle");
        var listed = vehicle.GetProperty("pack_config").TryGetProperty("asset_record_types", out var a) ? a.EnumerateArray().Select(x => x.GetString()).ToList() : [];
        Assert.Equal(["periodic_inspection_report"], listed);
        var shipped = content.GetProperty("record_types").EnumerateArray().Select(t => t.GetProperty("code").GetString()).ToHashSet();
        Assert.All(listed, code => Assert.Contains(code, shipped));
    }
}
