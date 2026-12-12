using System.Text.Json;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R4c fix slice (QA, red first): structural twins of the R4 runtime-validation defects D-1 and O-3 (dev_scratch\r4\runtime_validation_r4.md),
/// read on the SHIPPED Safety content (backend/src/Wrenchwell.Packs.Content/safety). Integration twins: Run12/R4cFixTests (C3, C5).
/// W1 (D-1). A pack file is switched on on its own (per site, no order between files), so every signature meaning a file's signature_slot_rules
///     name is declared in that same file's signature_meanings (code). Today safety_equipment slot 1 of crane_component_certification names
///     "certified", declared only by safety_energy_control.
/// W2 (O-3). The shipped asset class powered_industrial_truck carries portable true (custody check-out needs a portable class); the fixed crane
///     class overhead_crane is not portable (sibling).
/// </summary>
public sealed class Run12RoundR4cTests
{
    private static string Folder => Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Packs.Content", "safety");

    private static List<(string File, JsonElement Root)> Files()
    {
        var files = Directory.EnumerateFiles(Folder, "*.pack.json").Select(f => (Path.GetFileName(f), JsonDocument.Parse(File.ReadAllBytes(f)).RootElement.Clone())).ToList();
        Assert.True(files.Count >= 2, $"the shipped Safety content has its pack files in {Folder}");
        return files;
    }

    private static JsonElement[] Items(JsonElement root, string key) =>
        root.TryGetProperty("content", out var c) && c.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array ? [.. a.EnumerateArray()] : [];

    private static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [Fact] // D-1 / W1: each shipped pack file declares every signature meaning its own slot rules use
    public void W1_GivenShippedPackFile_WhenSlotRulesRead_ThenEveryMeaningDeclaredInTheSameFile()
    {
        var problems = new List<string>();
        var checkedRules = 0;
        foreach (var (file, root) in Files())
        {
            var declared = Items(root, "signature_meanings").Select(m => m.ValueKind == JsonValueKind.String ? m.GetString() : Str(m, "code")).Where(x => x is not null).ToHashSet();
            foreach (var rule in Items(root, "signature_slot_rules"))
            {
                checkedRules++;
                var meaning = Str(rule, "meaning");
                if (meaning is null || !declared.Contains(meaning))
                    problems.Add($"{file}: slot {rule.GetProperty("slot_no")} of {Str(rule, "record_type")} names meaning '{meaning}', not declared in this file's signature_meanings");
            }
        }

        Assert.True(checkedRules >= 2, "the scan reads the shipped slot rules (energy control and equipment)");
        Assert.True(problems.Count == 0, "each pack file is self-contained for its signature meanings:\n" + string.Join("\n", problems));
    }

    [Fact] // D-1 / W1 control: the energy control file (the one that works today) passes the same check on its own
    public void W1_Control_GivenEnergyControlFile_WhenChecked_ThenSelfContained()
    {
        var (_, root) = Files().Single(f => Str(f.Root.GetProperty("pack"), "code") == "safety_energy_control");
        var declared = Items(root, "signature_meanings").Select(m => Str(m, "code")).ToHashSet();
        Assert.All(Items(root, "signature_slot_rules"), r => Assert.Contains(Str(r, "meaning"), declared));
    }

    [Fact] // O-3 / W2: the shipped truck class is portable; the crane class is not
    public void W2_GivenShippedAssetClasses_WhenRead_ThenTruckPortableCraneNot()
    {
        var classes = Files().SelectMany(f => Items(f.Root, "asset_classes")).ToList();
        var truck = classes.Single(c => Str(c, "code") == "powered_industrial_truck");
        Assert.True(truck.TryGetProperty("portable", out var p) && p.ValueKind == JsonValueKind.True,
            "powered_industrial_truck carries portable true (a site checks a truck out without editing the class)");
        var crane = classes.Single(c => Str(c, "code") == "overhead_crane");
        Assert.False(crane.TryGetProperty("portable", out var q) && q.ValueKind == JsonValueKind.True, "overhead_crane is not portable");
    }
}
