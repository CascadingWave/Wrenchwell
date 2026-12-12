using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run13;

/// <summary>
/// Run 13 R2 (QA, red first): the DVIR pack content checks pushed down to the unit layer, against the EXISTING public validator only
/// (PackManifestKeys, PackManifestValidator.Validate): the new manifest keys pack_settings and request_intake_targets are declared (contract 1,
/// 3, 9), the layout occurrence block (F1215: field, late_margin_minutes, future_tolerance_minutes, reason_field) is checked at load, a pack
/// setting's default matches its type, and the starter label and the standards tripwire reach the new DVIR data. The late and future rules,
/// the settings resolution order, the certification policy decisions and the PIN rules have no public API yet (spec 9 lists them for the unit
/// layer): they are covered by the Run13 FleetR2 integration classes until the Developer exposes pure rule types.
/// </summary>
public sealed class FleetR2ManifestTests
{
    private const string FleetLabel = "starter, review by your fleet manager";

    private static readonly string From = (DateTime.UtcNow.Year + 1).ToString(CultureInfo.InvariantCulture) + "-01-15";

    private static PackManifestSchema Schema() =>
        new(new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal), new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal));

    private static JsonObject Setting(string key, string type, JsonNode? def) => new()
    {
        ["key"] = key, ["label"] = "Setting " + key, ["type"] = type, ["default"] = def, ["protected"] = true, ["citation"] = "none stated",
    };

    /// <summary>A DVIR-shaped fleet file: record type dvir, its layout with the occurrence block, slot rules with allow_pin, pack settings, an intake target and the dvir group list.</summary>
    private static JsonObject Dvir() => new()
    {
        ["pack"] = new JsonObject { ["code"] = "qa_fleet_r2_unit", ["name"] = "QA fleet R2 unit fixture", ["version"] = "1.0.2" },
        ["content"] = new JsonObject
        {
            ["version"] = "1.0.2", ["citation"] = "49 CFR 396.11, 396.13; counsel to confirm", ["effectiveFrom"] = From, ["releasedOn"] = From,
            ["summary"] = "QA unit fixture: DVIR structure only", ["contentStatus"] = "unverified", ["unverifiedReason"] = "release gates open", ["strictCitations"] = true,
            ["starterLabel"] = FleetLabel,
            ["signature_meanings"] = new JsonArray { new JsonObject { ["code"] = "driver_report", ["label"] = "Driver report" }, new JsonObject { ["code"] = "driver_review", ["label"] = "Driver review" } },
            ["record_types"] = new JsonArray
            {
                new JsonObject
                {
                    ["code"] = "dvir", ["name"] = "Driver vehicle inspection report (QA)", ["module"] = "records", ["table"] = "app.pack_record", ["event"] = "closed", ["purge"] = false,
                    ["regulated"] = true, ["pack_code"] = "qa_fleet_r2_unit", ["signature_level"] = "simple", ["citation"] = "none stated",
                    ["status_list"] = new JsonArray
                    {
                        new JsonObject { ["code"] = "signed", ["label"] = "Signed", ["closing"] = true }, new JsonObject { ["code"] = "reported", ["label"] = "Reported", ["closing"] = true },
                    },
                    ["retention"] = "none stated",
                },
            },
            ["record_layouts"] = new JsonArray
            {
                new JsonObject
                {
                    ["record_type_code"] = "dvir", ["layout_version"] = 1, ["citation"] = "none stated", ["refuse_when_hold"] = true,
                    ["occurrence"] = new JsonObject { ["field"] = "occurred_at", ["late_margin_minutes"] = 60, ["future_tolerance_minutes"] = 2, ["reason_field"] = "late_reason" },
                    ["fields"] = new JsonArray
                    {
                        new JsonObject { ["code"] = "vehicle", ["label"] = "Vehicle", ["kind"] = "asset_ref", ["required"] = true, ["immutable"] = true },
                        new JsonObject { ["code"] = "occurred_at", ["label"] = "Occurred at", ["kind"] = "datetime", ["required"] = true },
                        new JsonObject { ["code"] = "late_reason", ["label"] = "Why late", ["kind"] = "text", ["max_length"] = 500 },
                        new JsonObject { ["code"] = "meter_reading", ["label"] = "Odometer", ["kind"] = "decimal", ["scale"] = 0, ["meter_code"] = "odometer" },
                        new JsonObject { ["code"] = "company_number", ["label"] = "Company number", ["kind"] = "text", ["prefill_from"] = "attribute:fleet_company_number" },
                    },
                    ["statuses"] = new JsonArray
                    {
                        new JsonObject { ["code"] = "signed", ["label"] = "Signed", ["closing"] = true }, new JsonObject { ["code"] = "reported", ["label"] = "Reported", ["closing"] = true },
                    },
                    ["lock_on_signing"] = true,
                },
            },
            ["signature_slot_rules"] = new JsonArray
            {
                new JsonObject
                {
                    ["record_type"] = "dvir", ["slot_no"] = 1, ["label"] = "Driver", ["meaning"] = "driver_report", ["signer_role"] = "completer", ["required"] = true,
                    ["signer_mode"] = "single", ["excluded_sets"] = new JsonArray(), ["allow_pin"] = true,
                },
            },
            ["pack_settings"] = new JsonArray
            {
                Setting("fleet.dvir.no_defect_check", "bool", true), Setting("fleet.dvir.late_margin_minutes", "int", 60), Setting("fleet.dvir.work_order_mode", "choice", "per_report"),
            },
            ["request_intake_targets"] = new JsonArray
            {
                new JsonObject { ["code"] = "dvir", ["record_type"] = "dvir", ["layout"] = 1, ["applies_to_class"] = "vehicle", ["source"] = "reported_by", ["status_label"] = "Reported" },
            },
            ["config_lists"] = new JsonArray
            {
                new JsonObject
                {
                    ["code"] = "dvir_group", ["name"] = "DVIR group", ["kind"] = "type", ["owning_area"] = "records", ["citation"] = "none stated",
                    ["values"] = new JsonArray
                    {
                        new JsonObject { ["code"] = "tires", ["label"] = "Tires", ["review_first"] = true, ["starter"] = true, ["starter_label"] = FleetLabel },
                        new JsonObject { ["code"] = "horn", ["label"] = "Horn", ["review_first"] = false, ["starter"] = true, ["starter_label"] = FleetLabel },
                    },
                },
            },
        },
    };

    private static JsonObject Content(JsonObject f) => (f["content"] as JsonObject)!;

    private static JsonObject Layout(JsonObject f) => ((Content(f)["record_layouts"] as JsonArray)![0] as JsonObject)!;

    private static JsonObject Occurrence(JsonObject f) => (Layout(f)["occurrence"] as JsonObject)!;

    private static JsonObject SettingAt(JsonObject f, int i) => ((Content(f)["pack_settings"] as JsonArray)![i] as JsonObject)!;

    private static PackManifestResult Run(JsonObject f) => PackManifestValidator.Validate("qa_fleet_r2_unit.pack.json", Encoding.UTF8.GetBytes(f.ToJsonString()), Schema(), PackSource.Folder);

    private static bool At(PackProblem p, string path) => p.Path == path || p.Path == "content." + path;

    private static bool Under(PackProblem p, string path) => At(p, path) || p.Path.StartsWith(path + ".", StringComparison.Ordinal) || p.Path.StartsWith(path + "[", StringComparison.Ordinal)
        || p.Path.StartsWith("content." + path + ".", StringComparison.Ordinal) || p.Path.StartsWith("content." + path + "[", StringComparison.Ordinal);

    private static string Show(PackManifestResult r) => string.Join(" | ", r.Problems.Select(p => $"{p.Path}: {p.Message}"));

    private static void HasUnder(PackManifestResult r, string path) => Assert.True(r.Problems.Any(p => Under(p, path)), $"expected a problem at {path}; got: {Show(r)}");

    private static void HasNoneUnder(PackManifestResult r, string path) => Assert.False(r.Problems.Any(p => Under(p, path)), $"expected no problem at {path}; got: {Show(r)}");

    [Fact] // contract 1, 3, 9 (red): the manifest keys pack_settings and request_intake_targets are declared by the build
    public void FLT25_FLT34_GivenManifestKeys_WhenRead_ThenNewKeysDeclared()
    {
        Assert.Contains("pack_settings", PackManifestKeys.Declared);
        Assert.Contains("request_intake_targets", PackManifestKeys.Declared);
    }

    [Fact] // FLT-23 / contract 1 (red): the DVIR-shaped file validates with no problem at the new keys, the occurrence block, allow_pin or the dvir group list
    public void FLT23_GivenDvirShapedFile_WhenValidated_ThenNoProblemAtTheDvirData()
    {
        var r = Run(Dvir());
        foreach (var path in new[] { "pack_settings", "request_intake_targets", "record_layouts[0].occurrence", "record_layouts[0].refuse_when_hold", "signature_slot_rules[0].allow_pin", "config_lists[0]" })
            HasNoneUnder(r, path);
        Assert.DoesNotContain(r.Problems, p => p.Message.Contains("is not a manifest key", StringComparison.Ordinal));
    }

    [Theory] // FLT-26 / F1215 (red): occurrence.late_margin_minutes and future_tolerance_minutes must be whole minutes of 0 or more (negative, fraction and text refused at their path)
    [InlineData("late_margin_minutes", -1)]
    [InlineData("future_tolerance_minutes", -5)]
    public void FLT26_GivenNegativeMinutes_WhenValidated_ThenRefusedAtPath(string key, int minutes)
    {
        var f = Dvir();
        Occurrence(f)[key] = minutes;
        HasUnder(Run(f), "record_layouts[0].occurrence." + key);
        var g = Dvir();
        Occurrence(g)[key] = "sixty";
        HasUnder(Run(g), "record_layouts[0].occurrence." + key);
        var h = Dvir();
        Occurrence(h)[key] = 1.5;
        HasUnder(Run(h), "record_layouts[0].occurrence." + key);
    }

    [Fact] // FLT-26 / F1215 boundary: a margin of 0 is allowed (no lateness tolerance), and 60 is the starter value
    public void FLT26_GivenZeroAndSixty_WhenValidated_ThenAllowed()
    {
        foreach (var n in new[] { 0, 60 })
        {
            var f = Dvir();
            Occurrence(f)["late_margin_minutes"] = n;
            HasNoneUnder(Run(f), "record_layouts[0].occurrence");
        }
    }

    [Fact] // FLT-26 / F1215 (red): occurrence.field must name a datetime field of the layout and reason_field a text field; another name is refused at its path
    public void FLT26_GivenOccurrenceNamingMissingOrWrongField_WhenValidated_ThenRefused()
    {
        var f = Dvir();
        Occurrence(f)["field"] = "happened_at";
        HasUnder(Run(f), "record_layouts[0].occurrence.field");
        var g = Dvir();
        Occurrence(g)["field"] = "late_reason"; // a text field, not a datetime
        HasUnder(Run(g), "record_layouts[0].occurrence.field");
        var h = Dvir();
        Occurrence(h)["reason_field"] = "occurred_at"; // a datetime field, not a text
        HasUnder(Run(h), "record_layouts[0].occurrence.reason_field");
    }

    [Fact] // FLT-25 / spec 2 (red): a pack setting's default must match its type (a bool key with "yes", an int key with "sixty"); an unknown type is refused
    public void FLT25_GivenSettingDefaultOfWrongType_WhenValidated_ThenRefused()
    {
        var f = Dvir();
        SettingAt(f, 0)["default"] = "yes";
        HasUnder(Run(f), "pack_settings[0].default");
        var g = Dvir();
        SettingAt(g, 1)["default"] = "sixty";
        HasUnder(Run(g), "pack_settings[1].default");
        var h = Dvir();
        SettingAt(h, 0)["type"] = "colour";
        HasUnder(Run(h), "pack_settings[0].type");
    }

    [Fact] // FLT-24 / contract 8 (red): allow_pin on a slot rule must be a boolean
    public void FLT24_GivenAllowPinNotBoolean_WhenValidated_ThenRefused()
    {
        var f = Dvir();
        ((Content(f)["signature_slot_rules"] as JsonArray)![0] as JsonObject)!["allow_pin"] = "yes";
        HasUnder(Run(f), "signature_slot_rules[0].allow_pin");
    }

    [Fact] // FLT-23-AC2 / FL14 (guard): a dvir group value marked starter with the Safety label is refused (the Fleet label is pack data); the standards tripwire reaches a pack setting label
    public void FLT23_AC2_GivenStarterLabelAndStandardsText_WhenValidated_ThenRefused()
    {
        var f = Dvir();
        ((((Content(f)["config_lists"] as JsonArray)![0] as JsonObject)!["values"] as JsonArray)![0] as JsonObject)!["starter_label"] = PackManifestValidator.StarterLabel;
        HasUnder(Run(f), "config_lists[0].values[0].starter_label");
        var g = Dvir();
        SettingAt(g, 0)["label"] = "No-defect report allowed under 396.11(a)(2)";
        HasUnder(Run(g), "pack_settings[0].label");
    }
}
