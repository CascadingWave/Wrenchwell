using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13b R1 (QA, red first): structural checks of Pack B2 Healthcare facilities round R1 (HCF-06 to HCF-18; Functional Spec Healthcare R1
/// sections 2, 5; Addendum HR1 to HR30; the round's build contract). Missing files make a test FAIL with a message, never throw unhandled.
/// QA decisions (each lives here once; the Developer honours them or raises them):
/// Z1. The shipped healthcare.pack.json validates clean through PackManifestValidator (folder source, declared keys); pack and content version
///     1.0.0, unverified with a reason, strictCitations, the starter label "starter, review by your life-safety officer".
/// Z2. The two new loader tripwires (\b482\.\d+ and NFPA\s*\d+, case-insensitive) refuse a string outside a property named citation with a
///     message naming citation; RS-17 (disclosed deviation, stricter than HCF-08-AC3): the bare edition naming is refused too; inside citation
///     each is accepted.
/// Z3. The asset_classes handler refuses a parent naming no class of the same file and a parent cycle (path ends ".parent"); ClassPackConfigRules
///     accepts the closed key expected_flags (a list of flag codes) and refuses a malformed code.
/// Z4. Content shape per the contract: the notice, the flag, the parent and six children, one empty inspection template per child, no
///     pm_definitions, one warn-mode qualification requirement, four record types (supply not regulated), four report definitions with their
///     sources, the non-regulated review clock hcf.waiver_review.
/// </summary>
public sealed class Run13bRoundR1Tests
{
    private static string File_ => HealthcarePackStructureOnlyTests.HealthcareFile;

    private static readonly string From = (DateTime.UtcNow.Year + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "-01-15";

    private static PackManifestSchema Schema() =>
        new(new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal), new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal));

    private static JsonObject Root()
    {
        Assert.True(File.Exists(File_), $"HCF-07: the shipped healthcare content file exists: {File_}");
        return (JsonNode.Parse(File.ReadAllText(File_)) as JsonObject)!;
    }

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static JsonObject Item(JsonObject root, string key, string code)
    {
        var hit = Items(root, key).FirstOrDefault(i => (string?)i["code"] == code);
        Assert.True(hit is not null, $"the shipped healthcare file carries {key} item {code}: {string.Join(", ", Items(root, key).Select(i => (string?)i["code"]))}");
        return hit!;
    }

    private static string Show(PackManifestResult r) => string.Join(" | ", r.Problems.Select(p => $"{p.Path}: {p.Message}"));

    private static readonly (string Code, string Name)[] Children =
    [
        ("hcf_emergency_power_source", "Emergency power source"), ("hcf_emergency_lighting", "Emergency lighting"), ("hcf_battery_lamp", "Battery lamp"),
        ("hcf_emergency_gas_supply", "Emergency gas supply"), ("hcf_emergency_water_supply", "Emergency water supply"), ("hcf_sprinkler_system", "Sprinkler system"),
    ];

    // ------------------------------------------------------------------------------------------- Z1

    [Fact] // HCF-07 / Z1: the shipped file validates clean; pack healthcare 1.0.0 = content 1.0.0; unverified with a reason; strictCitations; the healthcare starter label
    public void HCF07_GivenShippedFile_WhenValidated_ThenCleanAndUnverified()
    {
        var root = Root();
        var result = PackManifestValidator.Validate("healthcare.pack.json", Encoding.UTF8.GetBytes(root.ToJsonString()), Schema(), PackSource.Folder);
        Assert.True(result.Problems.Count == 0, "the shipped file validates clean: " + Show(result));
        Assert.Equal("healthcare", (string?)root["pack"]?["code"]);
        // Developer alignment (R2, disclosed, F1374 precedent): cumulative file, one version per round from 1.0.0 (RC2); pack and content versions equal
        Assert.True(Version.Parse((string?)root["pack"]?["version"] ?? "0.0") >= new Version(1, 0, 0), "pack version from 1.0.0");
        Assert.Equal((string?)root["pack"]?["version"], (string?)root["content"]?["version"]);
        Assert.Equal("unverified", (string?)root["content"]?["contentStatus"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)root["content"]?["unverifiedReason"]), "the unverified reason is stated");
        Assert.True((bool?)root["content"]?["strictCitations"] == true, "strictCitations");
        Assert.Equal("starter, review by your life-safety officer", (string?)root["content"]?["starterLabel"]);
    }

    // ------------------------------------------------------------------------------------------- Z2 (HCF-08-AC2, AC3, AC5)

    private static JsonObject Fixture(string statement, string? citation = null) => new()
    {
        ["pack"] = new JsonObject { ["code"] = "qa_hcf_struct", ["name"] = "QA healthcare structure fixture", ["version"] = "1.0.0" },
        ["content"] = new JsonObject
        {
            ["version"] = "1.0.0", ["citation"] = "42 CFR 482.41; counsel to confirm", ["effectiveFrom"] = From, ["releasedOn"] = From, ["summary"] = "QA fixture: structure only",
            ["contentStatus"] = "unverified", ["unverifiedReason"] = "release gates open",
            ["notices"] = new JsonArray
            {
                new JsonObject
                {
                    ["code"] = "qa_hcf_applicability", ["family_pack_code"] = "qa_hcf_struct", ["version"] = 1, ["effective_from"] = From, ["citation"] = citation ?? "42 CFR 482.41",
                    ["text_status"] = "placeholder", ["body"] = "Notice text supplied by the licensee or counsel.",
                    ["statements"] = new JsonArray
                    {
                        new JsonObject { ["code"] = "built_from", ["text"] = statement, ["counsel_to_confirm"] = true, ["group"] = "statement" },
                        new JsonObject { ["code"] = "facility_types", ["text"] = "Which facility types do you run?", ["counsel_to_confirm"] = true, ["group"] = "not_read" },
                    },
                    ["turns_on"] = new JsonArray { new JsonObject { ["code"] = "life_safety_assets", ["label"] = "Life-safety asset classes" } },
                },
            },
        },
    };

    private static PackManifestResult Run(JsonObject f) => PackManifestValidator.Validate("qa_hcf_struct.pack.json", Encoding.UTF8.GetBytes(f.ToJsonString()), Schema(), PackSource.Folder);

    [Fact] // detector control: the healthcare-shaped fixture (section numbers only in citations) validates clean
    public void Fixture_GivenCleanFile_WhenValidated_ThenClean()
    {
        var r = Run(Fixture("The pack is built from the hospital physical-environment condition."));
        Assert.True(r.Problems.Count == 0, "clean: " + Show(r));
    }

    public static TheoryData<string> Tripwires() => new()
    {
        "see 482.41(b)(8) for the limit",
        "NFPA 101 section 19.7.3",
        "nfpa 99 chapter 6", // case-insensitive
        "NFPA 99 and NFPA 101, 2012 editions, as named in the retrieved copy; confirm current", // HCF-08-AC3 under RS-17: refused (disclosed deviation)
    };

    [Theory] // HCF-08-AC2 / AC3 (RS-17) / Z2: each text in a statement is refused at its path with a message naming citation; the same text in a citation is accepted
    [MemberData(nameof(Tripwires))]
    public void HCF08_AC2_GivenTripwireText_WhenValidated_ThenRefusedOutsideCitationOnly(string text)
    {
        var refused = Run(Fixture(text));
        Assert.Contains(refused.Problems, p => p.Path.EndsWith("statements[0].text", StringComparison.Ordinal) && p.Message.Contains("citation", StringComparison.OrdinalIgnoreCase));
        var accepted = Run(Fixture("The pack is built from the hospital physical-environment condition.", citation: text));
        Assert.True(accepted.Problems.Count == 0, "inside citation the text is accepted: " + Show(accepted));
    }

    public static TheoryData<string> ShippedOthers() => new()
    {
        "fleet/fleet.pack.json", "hvac_refrigerant/hvac_refrigerant.pack.json",
    };

    [Theory] // HCF-08-AC5 / Z2: the Fleet and HVAC files keep validating clean with the two new tripwires (Safety files: HealthcarePackStructureOnlyTests pattern scan)
    [MemberData(nameof(ShippedOthers))]
    public void HCF08_AC5_GivenOtherPackFile_WhenValidated_ThenNoNewTripwireProblem(string relative)
    {
        var path = Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Packs.Content", relative.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), path);
        var r = PackManifestValidator.Validate(Path.GetFileName(path), File.ReadAllBytes(path), Schema(), PackSource.Folder);
        Assert.DoesNotContain(r.Problems, p => p.Message.Contains("482", StringComparison.Ordinal) || p.Message.Contains("NFPA", StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------------------------------- Z3 (HCF-11 loader keys)

    private static List<PackProblem> Classes(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return [.. new AssetClassesPackHandler().Validate("qa.pack.json", "asset_classes", doc.RootElement.Clone())];
    }

    private const string Config = """{"required_fields": [], "protected_fields": ["class", "flag:healthcare.life_safety"], "expected_flags": ["healthcare.life_safety"]}""";

    [Fact] // HCF-11 / Z3 control: a parent naming the group of the same file and the expected_flags key validate clean
    public void HCF11_GivenParentAndExpectedFlags_WhenValidated_ThenClean()
    {
        var problems = Classes($$"""[{"code": "qa_group", "name": "Life-safety equipment"}, {"code": "qa_child", "name": "Sprinkler system", "parent": "qa_group", "pack_config": {{Config}}}]""");
        Assert.True(problems.Count == 0, "clean: " + string.Join(" | ", problems.Select(p => $"{p.Path}: {p.Message}")));
    }

    [Fact] // HCF-11 / Z3: a parent naming no class of the same file is refused at .parent
    public void HCF11_GivenUnknownParent_WhenValidated_ThenRefusedAtParent()
    {
        var problems = Classes("""[{"code": "qa_child", "name": "Sprinkler system", "parent": "qa_no_such_group"}]""");
        Assert.Contains(problems, p => p.Path.EndsWith(".parent", StringComparison.Ordinal));
    }

    [Fact] // HCF-11 / Z3: two classes naming each other as parent are refused (cycle)
    public void HCF11_GivenParentCycle_WhenValidated_ThenRefused()
    {
        var problems = Classes("""[{"code": "qa_a", "name": "Group A", "parent": "qa_b"}, {"code": "qa_b", "name": "Group B", "parent": "qa_a"}]""");
        Assert.Contains(problems, p => p.Path.EndsWith(".parent", StringComparison.Ordinal));
    }

    [Fact] // HCF-11 / Z3: expected_flags is a closed pack_config key; a malformed flag code is refused at its path
    public void HCF11_GivenExpectedFlags_WhenRulesValidate_ThenKeyKnownAndCodesChecked()
    {
        using var ok = JsonDocument.Parse(Config);
        Assert.Empty(ClassPackConfigRules.Validate(ok.RootElement).ToList());
        Assert.Contains("expected_flags", ClassPackConfigRules.Keys);
        using var bad = JsonDocument.Parse("""{"expected_flags": ["Not A Code!"]}""");
        Assert.Contains(ClassPackConfigRules.Validate(bad.RootElement).ToList(), p => p.Path.StartsWith(".expected_flags", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------- Z4 (content shape)

    [Fact] // HCF-06-AC2 / Z4: notice healthcare_applicability v1: six statements all counsel_to_confirm, exactly one not_read, a non-empty turns_on, no claim word
    public void HCF06_GivenNotice_WhenRead_ThenSixCounselStatements()
    {
        var n = Item(Root(), "notices", "healthcare_applicability");
        Assert.Equal(1, (int?)n["version"]);
        Assert.Equal("healthcare", (string?)n["family_pack_code"]);
        var statements = (n["statements"] as JsonArray)!.OfType<JsonObject>().ToList();
        Assert.Equal(6, statements.Count);
        Assert.All(statements, s => Assert.True((bool?)s["counsel_to_confirm"] == true, s.ToJsonString()));
        Assert.Single(statements, s => (string?)s["group"] == "not_read");
        Assert.True(n["turns_on"] is JsonArray { Count: > 0 }, "turns_on");
        foreach (var w in HealthcarePackStructureOnlyTests.Claims)
            Assert.DoesNotContain(statements, s => ((string?)s["text"] ?? string.Empty).Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // HCF-11 / HCF-13 / HCF-17 / Z4: flag healthcare.life_safety (asset, protected); parent without pack_config; six children with parent and the three pack_config keys; no fire alarm or generator class
    public void HCF11_GivenClassesAndFlag_WhenRead_ThenContractShape()
    {
        var root = Root();
        var flag = Item(root, "flag_definitions", "healthcare.life_safety");
        Assert.Equal("asset", (string?)flag["applies_to"]);
        Assert.True((bool?)flag["protected"] == true, "the flag is protected");
        var parent = Item(root, "asset_classes", "hcf_life_safety_equipment");
        Assert.Equal("Life-safety equipment", (string?)parent["name"]);
        Assert.Null(parent["pack_config"]);
        foreach (var (code, name) in Children)
        {
            var c = Item(root, "asset_classes", code);
            Assert.Equal(name, (string?)c["name"]);
            Assert.Equal("hcf_life_safety_equipment", (string?)c["parent"]);
            var cfg = (c["pack_config"] as JsonObject)!;
            Assert.Empty(cfg["required_fields"]!.AsArray());
            Assert.Equal(new string?[] { "class", "flag:healthcare.life_safety" }, cfg["protected_fields"]!.AsArray().Select(x => (string?)x).ToArray());
            Assert.Equal(new string?[] { "healthcare.life_safety" }, cfg["expected_flags"]!.AsArray().Select(x => (string?)x).ToArray());
        }

        // QA alignment (R3, disclosed): hcf_door (HCF-30) is not in the life-safety group; the group is the parent and its six children
        Assert.Equal(7, Items(root, "asset_classes").Count(c => (string?)c["code"] == "hcf_life_safety_equipment" || (string?)c["parent"] == "hcf_life_safety_equipment"));
        Assert.DoesNotContain(Items(root, "asset_classes"), c => ((string?)c["name"] ?? string.Empty).Contains("alarm", StringComparison.OrdinalIgnoreCase)
            || ((string?)c["name"] ?? string.Empty).Contains("generator", StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // HCF-13-AC1 / HCF-14 / Z4: one empty starter inspection template per child (hcf_<class>_test), no pm_definitions, one warn-mode qualification requirement
    public void HCF14_GivenTemplates_WhenRead_ThenEmptyStartersAndNoPm()
    {
        var root = Root();
        foreach (var (code, _) in Children)
        {
            var t = Item(root, "checklist_templates", "hcf_" + code["hcf_".Length..] + "_test");
            Assert.Equal("inspection", (string?)t["kind"]);
            Assert.True((bool?)t["empty_allowed"] == true, "empty_allowed");
            Assert.True((bool?)t["starter"] == true, "starter");
            Assert.Equal("starter, review by your life-safety officer", (string?)t["starter_label"]);
            Assert.Empty(t["steps"]!.AsArray());
        }

        Assert.Null(root["content"]!["pm_definitions"]);
        var q = Assert.Single(Items(root, "qualification_requirements"));
        Assert.Equal("warn", (string?)q["mode"]);
    }

    [Fact] // HCF-09 / HCF-10 / HCF-12 / HCF-18 / Z4: four record types (supply not regulated, the other three regulated), four report definitions with their sources, the non-regulated review clock
    public void HCF09_GivenRecordTypesReportsClock_WhenRead_ThenContractShape()
    {
        var root = Root();
        foreach (var (code, regulated) in new[] { ("hcf_code_edition", true), ("hcf_waiver", true), ("hcf_emergency_supply", false), ("hcf_outside_party_test", true) })
            Assert.Equal(regulated, (bool?)Item(root, "record_types", code)["regulated"] == true);
        foreach (var (code, source) in new[]
                 {
                     ("hcf_code_editions", "pack_code_editions"), ("hcf_waivers", "pack_waivers"), ("hcf_emergency_supply", "pack_emergency_supply"),
                     ("hcf_life_safety_unflagged", "pack_life_safety_unflagged"),
                 })
            Assert.Contains(source, Item(root, "report_definitions", code).ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("per the customer's own marking", Item(root, "report_definitions", "hcf_emergency_supply").ToJsonString().Replace("\\u0027", "'", StringComparison.Ordinal),
            StringComparison.OrdinalIgnoreCase);
        var clock = Item(root, "clock_templates", "hcf.waiver_review");
        Assert.NotEqual(true, (bool?)clock["regulated"]);
    }
}
