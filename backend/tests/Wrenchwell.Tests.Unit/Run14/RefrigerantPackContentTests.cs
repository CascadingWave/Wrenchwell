using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run14;

/// <summary>
/// Run 14 R1 (QA, red first; spec 5.2, 5.3, 2.6, 9.1) against EXISTING public APIs only, so the class compiles on the pre-round code:
/// PackManifestValidator.Validate (the Parts 82 and 84 tripwire, the notice statement group and the item-level turns_on list) and
/// ClassPackConfigRules.Validate / ClassPackConfig.Parse (action_verbs.create, action_verbs.edit_protected, positive_attributes; an unknown
/// action-verb key refused; Fleet's shipped class config unchanged). Members the round adds are read by reflection.
/// </summary>
public sealed class RefrigerantPackContentTests
{
    private static readonly string From = (DateTime.UtcNow.Year + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "-01-15";

    private static PackManifestSchema Schema() =>
        new(new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal), new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal));

    /// <summary>An hvac-shaped file: header, one notice with two statements (one in group not_read) and a turns_on list, one rule set with a number.</summary>
    private static JsonObject Hvac() => new()
    {
        ["pack"] = new JsonObject { ["code"] = "qa_hvac_unit", ["name"] = "QA hvac unit fixture", ["version"] = "1.0.0" },
        ["content"] = new JsonObject
        {
            ["version"] = "1.0.0", ["citation"] = "40 CFR 82.157; 40 CFR 84.106; counsel to confirm", ["effectiveFrom"] = From, ["releasedOn"] = From,
            ["summary"] = "QA unit fixture: refrigerant structure only", ["contentStatus"] = "unverified", ["unverifiedReason"] = "release gates open",
            ["notices"] = new JsonArray
            {
                new JsonObject
                {
                    ["code"] = "qa_hvac_applicability", ["family_pack_code"] = "qa_hvac_unit", ["version"] = 1, ["effective_from"] = From, ["citation"] = "40 CFR 84.106; 82.157",
                    ["text_status"] = "placeholder", ["body"] = "Notice text supplied by the licensee or counsel.",
                    ["statements"] = new JsonArray
                    {
                        new JsonObject { ["code"] = "rule_set_is_customers_choice", ["text"] = "Which rule set covers an appliance is your choice with your counsel.", ["counsel_to_confirm"] = true, ["group"] = "statement" },
                        new JsonObject { ["code"] = "not_read_leak_rate", ["text"] = "The leak-rate paragraphs were not read for this starter.", ["counsel_to_confirm"] = true, ["group"] = "not_read" },
                    },
                    ["turns_on"] = new JsonArray { new JsonObject { ["code"] = "appliance_record", ["label"] = "Appliance record and class" } },
                },
            },
            ["ruleSets"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "qa_hvac_unit.rule.applicability", ["version"] = 1, ["citation"] = "40 CFR 84.106(c); counsel to confirm", ["effectiveFrom"] = From,
                    ["values"] = new JsonArray { new JsonObject { ["key"] = "weight_threshold_lb", ["kind"] = "number", ["value"] = 15, ["citation"] = "40 CFR 84.106(c)" } },
                },
            },
        },
    };

    private static JsonObject Content(JsonObject f) => (f["content"] as JsonObject)!;

    private static JsonObject Notice(JsonObject f) => ((Content(f)["notices"] as JsonArray)![0] as JsonObject)!;

    private static JsonObject Statement(JsonObject f, int i) => ((Notice(f)["statements"] as JsonArray)![i] as JsonObject)!;

    private static PackManifestResult Run(JsonObject f) => PackManifestValidator.Validate("qa_hvac_unit.pack.json", Encoding.UTF8.GetBytes(f.ToJsonString()), Schema(), PackSource.Folder);

    private static string Show(PackManifestResult r) => string.Join(" | ", r.Problems.Select(p => $"{p.Path}: {p.Message}"));

    private static bool At(PackProblem p, string path) => p.Path == path || p.Path == "content." + path || p.Path.EndsWith("." + path, StringComparison.Ordinal);

    private const string Tripwire = "carries a Part 82 or 84 section reference outside a citation";

    [Fact] // detector control: the hvac-shaped fixture (section numbers only in citations, a JSON number, a not_read group, a turns_on list) validates clean
    public void Fixture_GivenHvacShapedFile_WhenValidated_ThenClean()
    {
        var r = Run(Hvac());
        Assert.True(r.Problems.Count == 0, "the fixture is clean: " + Show(r));
    }

    [Fact] // REF-02-AC3: "84.106" in a statement is refused at its path with the tripwire message; the same text in citation is not
    public void REF02_AC3_Given84InStatement_WhenValidated_ThenRefusedOutsideCitationOnly()
    {
        var f = Hvac();
        Statement(f, 0)["text"] = "Repair within 30 days under 84.106(d)";
        var r = Run(f);
        Assert.True(r.Problems.Any(p => At(p, "notices[0].statements[0].text") && p.Message.Contains(Tripwire, StringComparison.Ordinal)), "refused: " + Show(r));
        var g = Hvac();
        Notice(g)["citation"] = "Repair within 30 days under 84.106(d)";
        Assert.DoesNotContain(Run(g).Problems, p => p.Message.Contains(Tripwire, StringComparison.Ordinal));
    }

    [Fact] // REF-02-AC3: a numeric STRING "82.157" in a value is refused (write it as a JSON number); the JSON number 84.106 is allowed
    public void REF02_AC3_GivenNumericStringOrNumber_WhenValidated_ThenStringRefusedNumberAllowed()
    {
        var f = Hvac();
        var value = (((Content(f)["ruleSets"] as JsonArray)![0] as JsonObject)!["values"] as JsonArray)![0] as JsonObject;
        value!["kind"] = "text";
        value["value"] = "82.157";
        Assert.Contains(Run(f).Problems, p => p.Message.Contains(Tripwire, StringComparison.Ordinal));
        var g = Hvac();
        var number = (((Content(g)["ruleSets"] as JsonArray)![0] as JsonObject)!["values"] as JsonArray)![0] as JsonObject;
        number!["value"] = 84.106m;
        Assert.DoesNotContain(Run(g).Problems, p => p.Message.Contains(Tripwire, StringComparison.Ordinal));
    }

    [Fact] // REF-02-AC3: the tripwire also reads the header (summary) outside citation
    public void REF02_AC3_GivenSectionInSummary_WhenValidated_ThenRefused()
    {
        var f = Hvac();
        Content(f)["summary"] = "Starter structure for 82.156 appliances";
        Assert.Contains(Run(f).Problems, p => p.Message.Contains(Tripwire, StringComparison.Ordinal));
    }

    [Fact] // spec 5.2 (F1306): a statement group outside the closed list statement|not_read is refused at its path
    public void REF01_GivenUnknownStatementGroup_WhenValidated_ThenRefused()
    {
        var f = Hvac();
        Statement(f, 0)["group"] = "marketing";
        var r = Run(f);
        Assert.True(r.Problems.Any(p => At(p, "notices[0].statements[0].group")), "an unknown group is refused: " + Show(r));
    }

    [Theory] // spec 5.2 (F1306): turns_on must be a list of {code, label}: a missing label, a missing code or a non-list is refused
    [InlineData("missing_label")]
    [InlineData("missing_code")]
    [InlineData("not_a_list")]
    public void REF01_GivenBadTurnsOn_WhenValidated_ThenRefused(string kind)
    {
        var f = Hvac();
        Notice(f)["turns_on"] = kind switch
        {
            "missing_label" => new JsonArray { new JsonObject { ["code"] = "appliance_record" } },
            "missing_code" => new JsonArray { new JsonObject { ["label"] = "Appliance record" } },
            _ => JsonValue.Create("appliance_record"),
        };
        var r = Run(f);
        Assert.True(r.Problems.Any(p => p.Path.Contains("turns_on", StringComparison.Ordinal)), $"{kind} is refused: " + Show(r));
    }

    // ================================================================================================ class pack_config (spec 2.6, F1303)

    private static List<(string Path, string Message)> Validate(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return [.. ClassPackConfigRules.Validate(doc.RootElement.Clone())];
    }

    private const string Appliance = """
        { "record_noun": "refrigerant appliance", "required_fields": [],
          "protected_fields": ["class", "attribute:ref_rule_set", "attribute:ref_full_charge"],
          "identification_fields": ["manufacturer", "model", "serial_number"],
          "action_verbs": { "create": "refrigerant.create", "edit_identification": "refrigerant.edit", "edit_protected": "refrigerant.administer" },
          "positive_attributes": ["ref_full_charge", "ref_charge_range_low", "ref_charge_range_high"],
          "asset_record_types": ["refrigerant_retrofit"] }
        """;

    private static object? Member(object o, string name) => o.GetType().GetProperty(name)?.GetValue(o);

    [Fact] // REF-04-AC4 / F1303: action_verbs.create, action_verbs.edit_protected and positive_attributes are accepted and parsed
    public void REF04_GivenApplianceConfig_WhenValidatedAndParsed_ThenNewKeysAccepted()
    {
        var problems = Validate(Appliance);
        Assert.True(problems.Count == 0, "accepted: " + string.Join(" | ", problems.Select(p => $"{p.Path}: {p.Message}")));
        var cfg = ClassPackConfig.Parse(Appliance)!;
        Assert.True(cfg.GetType().GetProperty("CreateVerb") is not null, "ClassPackConfig.CreateVerb exists");
        Assert.Equal("refrigerant.create", Member(cfg, "CreateVerb"));
        Assert.Equal("refrigerant.administer", Member(cfg, "EditProtectedVerb"));
        Assert.Equal(["ref_full_charge", "ref_charge_range_low", "ref_charge_range_high"], (Member(cfg, "PositiveAttributes") as IEnumerable<string>)?.ToArray() ?? []);
        Assert.Equal("refrigerant.edit", cfg.EditIdentificationVerb);
    }

    [Theory] // F1303: an unknown action-verb key is still refused with its path; a verb that is not area.verb is refused; positive_attributes must be a list
    [InlineData("""{ "action_verbs": { "delete": "refrigerant.administer" } }""", ".action_verbs.delete")]
    [InlineData("""{ "action_verbs": { "edit_protected": "administer" } }""", ".action_verbs.edit_protected")]
    [InlineData("""{ "positive_attributes": "ref_full_charge" }""", ".positive_attributes")]
    // Run 14 R5 (H24, disclosed amendment; spec 2.3 asset_classes, RR22): R5 adds retire_guards as a class pack_config key, so a list of known
    // guards is now valid; the refusal this row pinned is kept for a malformed value (a string, not a list)
    [InlineData("""{ "retire_guards": "open_regulated_clock" }""", ".retire_guards")]
    public void REF04_GivenBadConfig_WhenValidated_ThenRefusedAtPath(string json, string path)
    {
        var problems = Validate(json);
        Assert.True(problems.Any(p => p.Path == path), $"refused at {path}: " + string.Join(" | ", problems.Select(p => $"{p.Path}: {p.Message}")));
    }

    private static string FleetFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Wrenchwell.sln"))) return Path.Combine(dir.FullName, "src", "Wrenchwell.Packs.Content", "fleet", "fleet.pack.json");
        throw new InvalidOperationException("Could not find backend/Wrenchwell.sln above the test output directory.");
    }

    [Fact] // REF-04-AC4 (Fleet pinned): the shipped Fleet vehicle class config still validates clean and has none of the three new members (create, edit_protected, positive_attributes): its create and edit paths behave as before
    public void REF04_AC4_GivenFleetVehicleClass_WhenParsed_ThenUnchanged()
    {
        var root = JsonNode.Parse(File.ReadAllText(FleetFile()))!;
        var vehicle = (root["content"]!["asset_classes"] as JsonArray)!.OfType<JsonObject>().First(c => (string?)c["code"] == "vehicle");
        var json = vehicle["pack_config"]!.ToJsonString();
        Assert.Empty(Validate(json));
        var cfg = ClassPackConfig.Parse(json)!;
        Assert.True(cfg.GetType().GetProperty("CreateVerb") is not null, "ClassPackConfig.CreateVerb exists (the round adds it)");
        Assert.Null(Member(cfg, "CreateVerb"));
        Assert.Null(Member(cfg, "EditProtectedVerb"));
        Assert.Empty((Member(cfg, "PositiveAttributes") as IEnumerable<string>) ?? []);
        Assert.Equal("fleet.edit", cfg.EditIdentificationVerb);
        Assert.NotEmpty(cfg.RequiredFields);
    }
}
