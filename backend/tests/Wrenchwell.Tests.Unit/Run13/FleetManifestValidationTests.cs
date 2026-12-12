using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Work;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run13;

/// <summary>
/// Run 13 R1 (QA, red first): the Fleet pack content checks pushed down to the unit layer, against the EXISTING public validators only:
/// PackManifestValidator.Validate (tripwire FL14 / contract 18, starter label as pack data FLT-10-AC4, strictCitations FLT-09-AC1, contentStatus
/// and gateRecord FLT-09-AC4, the closed prefill_from list FLT-16-AC3, meter_code FLT-15-AC4) and ChecklistTemplatesPackHandler.Validate
/// (empty_allowed FLT-10-AC2). The file is a fleet-shaped manifest built here (camelCase metadata, snake_case items, contract 1). The
/// required-fields evaluator, the snapshot resolver and the disposal guard aggregation have no public API yet (spec 9 lists them for the unit
/// layer): their cases are covered by the Run13 integration classes until the Developer exposes a pure rule type.
/// </summary>
public sealed class FleetManifestValidationTests
{
    private const string FleetLabel = "starter, review by your fleet manager";

    private static readonly string From = (DateTime.UtcNow.Year + 1).ToString(CultureInfo.InvariantCulture) + "-01-15";

    private static PackManifestSchema Schema() =>
        new(new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal), new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal));

    /// <summary>A fleet-shaped file: header with strictCitations and the Fleet starter label, one notice, one starter checklist template, one layout.</summary>
    private static JsonObject Fleet(bool strict = true, string? starterLabel = FleetLabel) => new()
    {
        ["pack"] = new JsonObject { ["code"] = "qa_fleet_unit", ["name"] = "QA fleet unit fixture", ["version"] = "1.0.1" },
        ["content"] = new JsonObject
        {
            ["version"] = "1.0.1", ["citation"] = "49 CFR 396.1(c), (d); 396.3(b); 396.11(a); 396.15(a); counsel to confirm", ["effectiveFrom"] = From, ["releasedOn"] = From,
            ["summary"] = "QA unit fixture: fleet structure only", ["contentStatus"] = "unverified", ["unverifiedReason"] = "release gates 1 to 3 open",
            ["strictCitations"] = strict, ["starterLabel"] = starterLabel,
            ["notices"] = new JsonArray
            {
                new JsonObject
                {
                    ["code"] = "fleet_applicability", ["family_pack_code"] = "qa_fleet_unit", ["version"] = 1, ["effective_from"] = From, ["citation"] = "396.1(c), (d); 396.3(b)",
                    ["text_status"] = "placeholder", ["body"] = "Notice text supplied by the licensee or counsel.",
                    ["statements"] = new JsonArray
                    {
                        new JsonObject { ["code"] = "excl_farm_pipeline", ["text"] = "Covered farm vehicles and pipeline welding trucks are outside the rules", ["counsel_to_confirm"] = true },
                        new JsonObject { ["code"] = "records_not_decide", ["text"] = "Wrenchwell records information and does not decide applicability.", ["counsel_to_confirm"] = true },
                    },
                },
            },
            ["checklist_templates"] = new JsonArray
            {
                new JsonObject
                {
                    ["code"] = "fleet_dvir_starter", ["name"] = "DVIR starter list", ["kind"] = "checklist", ["starter"] = true, ["starter_label"] = FleetLabel, ["citation"] = "396.11(a)(1)",
                    ["steps"] = new JsonArray { new JsonObject { ["label"] = "Service brakes including trailer brake connections", ["step_type"] = "check" } },
                },
            },
            ["record_types"] = new JsonArray
            {
                new JsonObject
                {
                    ["code"] = "qa_fleet_unit_note", ["name"] = "Vehicle note (QA)", ["module"] = "records", ["table"] = "app.pack_record", ["event"] = "closed", ["purge"] = false,
                    ["regulated"] = false, ["signature_level"] = "simple", ["citation"] = "none stated",
                    ["status_list"] = new JsonArray { new JsonObject { ["code"] = "open", ["label"] = "Open", ["closing"] = false }, new JsonObject { ["code"] = "closed", ["label"] = "Closed", ["closing"] = true } },
                    ["retention"] = "none stated",
                },
            },
            ["record_layouts"] = new JsonArray
            {
                new JsonObject
                {
                    ["record_type_code"] = "qa_fleet_unit_note", ["layout_version"] = 1, ["citation"] = "none stated",
                    ["fields"] = new JsonArray
                    {
                        new JsonObject { ["code"] = "summary", ["label"] = "Summary", ["kind"] = "text" },
                        new JsonObject { ["code"] = "occurred_at", ["label"] = "Occurred at", ["kind"] = "datetime" },
                        new JsonObject { ["code"] = "asset_tag", ["label"] = "Unit tag", ["kind"] = "text", ["prefill_from"] = "asset.tag" },
                        new JsonObject { ["code"] = "owner_name", ["label"] = "Owner", ["kind"] = "text", ["prefill_from"] = "attribute:fleet_owner_name" },
                        new JsonObject { ["code"] = "odometer", ["label"] = "Odometer", ["kind"] = "decimal", ["scale"] = 0, ["meter_code"] = "odometer" },
                    },
                    ["statuses"] = new JsonArray { new JsonObject { ["code"] = "open", ["label"] = "Open", ["closing"] = false }, new JsonObject { ["code"] = "closed", ["label"] = "Closed", ["closing"] = true } },
                },
            },
        },
    };

    private static JsonObject Content(JsonObject f) => (f["content"] as JsonObject)!;

    private static JsonObject Statement(JsonObject f, int i) => ((((Content(f)["notices"] as JsonArray)![0] as JsonObject)!["statements"] as JsonArray)![i] as JsonObject)!;

    private static JsonObject Template(JsonObject f) => ((Content(f)["checklist_templates"] as JsonArray)![0] as JsonObject)!;

    private static JsonArray Fields(JsonObject f) => ((((Content(f)["record_layouts"] as JsonArray)![0] as JsonObject)!["fields"]) as JsonArray)!;

    private static PackManifestResult Run(JsonObject f) => PackManifestValidator.Validate("qa_fleet_unit.pack.json", Encoding.UTF8.GetBytes(f.ToJsonString()), Schema(), PackSource.Folder);

    private static bool At(PackProblem p, string path) => p.Path == path || p.Path == "content." + path;

    private static string Show(PackManifestResult r) => string.Join(" | ", r.Problems.Select(p => $"{p.Path}: {p.Message}"));

    private static void Has(PackManifestResult r, string path, string text) =>
        Assert.True(r.Problems.Any(p => At(p, path) && p.Message.Contains(text, StringComparison.Ordinal)), $"expected \"{text}\" at {path}; got: {Show(r)}");

    private static void HasNone(PackManifestResult r, string path) =>
        Assert.False(r.Problems.Any(p => At(p, path) || p.Path.StartsWith(path + ".", StringComparison.Ordinal) || p.Path.StartsWith("content." + path + ".", StringComparison.Ordinal)),
            $"expected no problem at {path}; got: {Show(r)}");

    [Fact] // detector control: the fleet-shaped fixture itself carries none of the problems the cases below plant
    public void Fixture_GivenFleetShapedFile_WhenValidated_ThenNoPlantedProblem()
    {
        var r = Run(Fleet());
        foreach (var path in new[] { "notices[0].statements[0].text", "notices[0].citation", "checklist_templates[0].starter_label", "checklist_templates[0].citation",
                     "content.gateRecord", "record_layouts[0].fields[2].prefill_from", "record_layouts[0].fields[3].prefill_from", "record_layouts[0].fields[4].meter_code" })
            HasNone(r, path);
    }

    [Fact] // FLT-10-AC3 / contract 18: "396.11(a)(1)(iii)" in a statement is refused with its path; the same text inside citation is not
    public void FLT10_AC3_Given396InStatementOrCitation_WhenValidated_ThenRefusedOutsideCitationOnly()
    {
        var f = Fleet();
        Statement(f, 0)["text"] = "see 396.11(a)(1)(iii) for the list";
        Has(Run(f), "notices[0].statements[0].text", "standards");
        var g = Fleet();
        ((Content(g)["notices"] as JsonArray)![0] as JsonObject)!["citation"] = "see 396.11(a)(1)(iii) for the list";
        HasNone(Run(g), "notices[0].citation");
    }

    [Fact] // FLT-10-AC3 / contract 18: "Appendix A: brake lining measurement table" (any case) outside citation is refused
    public void FLT10_AC3_GivenAppendixA_WhenValidated_ThenRefused()
    {
        var f = Fleet();
        Statement(f, 0)["text"] = "Appendix A: brake lining measurement table";
        Has(Run(f), "notices[0].statements[0].text", "standards");
        var g = Fleet();
        Statement(g, 0)["text"] = "see appendix a of the manual";
        Has(Run(g), "notices[0].statements[0].text", "standards");
    }

    [Fact] // FLT-10-AC3 / contract 18 boundary: free text of 400 characters passes, 401 and 450 are refused "is longer than 400 characters" (the limit on disk, PackManifestValidation.MaxText)
    public void FLT10_AC3_GivenLongFreeText_WhenValidated_ThenRefusedOver400()
    {
        foreach (var (n, refused) in new[] { (400, false), (401, true), (450, true) })
        {
            var f = Fleet();
            Statement(f, 0)["text"] = new string('x', n);
            var r = Run(f);
            if (refused) Has(r, "notices[0].statements[0].text", "is longer than 400 characters");
            else HasNone(r, "notices[0].statements[0].text");
        }
    }

    [Fact] // FLT-10-AC4: with the header starterLabel of the Fleet file a starter object carrying the Safety label is refused starter label must read "starter, review by your fleet manager"; the Fleet label passes
    public void FLT10_AC4_GivenFleetHeaderLabel_WhenStarterCarriesSafetyLabel_ThenRefused()
    {
        var f = Fleet();
        Template(f)["starter_label"] = PackManifestValidator.StarterLabel;
        Has(Run(f), "checklist_templates[0].starter_label", $"starter label must read \"{FleetLabel}\"");
        HasNone(Run(Fleet()), "checklist_templates[0].starter_label");
    }

    [Fact] // FLT-10-AC4 negative control: a file without a starterLabel keeps the Safety label (Safety files unchanged); the Fleet label is then refused
    public void FLT10_AC4_GivenNoHeaderLabel_WhenSafetyOrFleetLabel_ThenSafetyRuleKept()
    {
        var f = Fleet();
        Content(f).Remove("starterLabel");
        Template(f)["starter_label"] = PackManifestValidator.StarterLabel;
        HasNone(Run(f), "checklist_templates[0].starter_label");
        var g = Fleet();
        Content(g).Remove("starterLabel");
        // Developer F1235: a file without its own label keeps the Safety rule AND its wording (SAF-15-AC3 pins "starter_label must read: <label>")
        Has(Run(g), "checklist_templates[0].starter_label", "starter_label must read: " + PackManifestValidator.StarterLabel);
    }

    [Fact] // FLT-09-AC1: with strictCitations a checklist template without a citation is refused "checklist_templates[0].citation is required"; without strictCitations the Safety rule (cited keys only) is kept
    public void FLT09_AC1_GivenStrictCitations_WhenTemplateHasNoCitation_ThenRequired()
    {
        var f = Fleet();
        Template(f).Remove("citation");
        Has(Run(f), "checklist_templates[0].citation", "is required");
        var g = Fleet(strict: false);
        Template(g).Remove("citation");
        HasNone(Run(g), "checklist_templates[0].citation");
    }

    [Fact] // FLT-09-AC4: contentStatus verified without gateRecord is refused; with gateRecord it passes; an unknown status is refused
    public void FLT09_AC4_GivenVerifiedStatus_WhenGateRecordMissingOrPresent_ThenRefusedOrPassed()
    {
        var f = Fleet();
        Content(f)["contentStatus"] = "verified";
        Has(Run(f), "content.gateRecord", "is required");
        Content(f)["gateRecord"] = "OHC-F4-1 closed by counsel review";
        HasNone(Run(f), "content.gateRecord");
        var g = Fleet();
        Content(g)["contentStatus"] = "checked";
        Assert.Contains(Run(g).Problems, p => At(p, "content.contentStatus"));
    }

    [Fact] // FLT-16-AC3: a layout field with prefill_from "asset.colour" is refused at its path "source asset.colour is not allowed"; asset.tag, asset.serial_number, asset.manufacturer, asset.model and attribute:<code> are allowed
    public void FLT16_AC3_GivenPrefillSources_WhenValidated_ThenClosedList()
    {
        var f = Fleet();
        (Fields(f)[3] as JsonObject)!["prefill_from"] = "asset.colour";
        Has(Run(f), "record_layouts[0].fields[3].prefill_from", "source asset.colour is not allowed");
        foreach (var ok in new[] { "asset.tag", "asset.serial_number", "asset.manufacturer", "asset.model", "attribute:fleet_company_number" })
        {
            var g = Fleet();
            (Fields(g)[3] as JsonObject)!["prefill_from"] = ok;
            HasNone(Run(g), "record_layouts[0].fields[3].prefill_from");
        }

        var h = Fleet();
        (Fields(h)[3] as JsonObject)!["prefill_from"] = "attribute:Fleet Owner";
        Has(Run(h), "record_layouts[0].fields[3].prefill_from", "is not allowed");
    }

    [Fact] // FLT-15-AC4: a layout field's meter_code is a lower-case code
    public void FLT15_AC4_GivenMeterCode_WhenNotACode_ThenRefused()
    {
        var f = Fleet();
        (Fields(f)[4] as JsonObject)!["meter_code"] = "Odometer!";
        Assert.Contains(Run(f).Problems, p => At(p, "record_layouts[0].fields[4].meter_code"));
    }

    private static List<PackProblem> Templates(JsonObject template)
    {
        using var doc = JsonDocument.Parse(new JsonArray { template.DeepClone() }.ToJsonString());
        return [.. new ChecklistTemplatesPackHandler().Validate("qa.pack.json", "checklist_templates", doc.RootElement)];
    }

    [Fact] // FLT-10-AC2: an empty template without empty_allowed is refused "template fleet_test_empty must list at least one step"; with empty_allowed true it passes; empty_allowed must be a boolean
    public void FLT10_AC2_GivenEmptyTemplate_WhenFlaggedOrNot_ThenOnlyFlaggedPasses()
    {
        var t = new JsonObject
        {
            ["code"] = "fleet_test_empty", ["name"] = "QA empty template", ["kind"] = "inspection", ["starter"] = true, ["starter_label"] = FleetLabel, ["citation"] = "none stated",
            ["steps"] = new JsonArray(),
        };
        Assert.Contains(Templates(t), p => p.Message.Contains("template fleet_test_empty must list at least one step", StringComparison.Ordinal));
        t["empty_allowed"] = true;
        Assert.DoesNotContain(Templates(t), p => p.Path.EndsWith(".steps", StringComparison.Ordinal));
        t["empty_allowed"] = "yes";
        Assert.Contains(Templates(t), p => p.Path.EndsWith(".empty_allowed", StringComparison.Ordinal));
    }
}
