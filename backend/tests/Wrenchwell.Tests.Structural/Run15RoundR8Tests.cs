using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 15 R8 (QA, red first): structural checks of Pack D Food round R8 (FDA-46..57; Functional Spec PackD R8 sections 3, 4, 9, 10, 11; rc_R8;
/// Addendum PD16, PD24, PD27, PD29, PD32, RC4; Developer forks F1607, F1611, F1612, F1613, F1615). Missing files make a test FAIL with a message,
/// never throw unhandled. QA decisions (each lives here once; the Developer honours them or raises them):
/// V1. Content (F1607, ONE file, version read from the file, above R7's 1.0.4).
/// V2. The record quality bar (spec 3.1.1, T1) is TABLE-DRIVEN from the file (every record_types item and its layout): a work record (every type
///     but the two reference types) carries signature_level simple, a layout with ai_draft false, a closing status and an occurrence block
///     {field, margin_setting food.late_margin_minutes, reason_field, future_tolerance_minutes 5}; a regulated type whose first status is not
///     closing carries blocks_switch_off true (spec 3.7); no layout field is named recorded_at, late_entry or occurred_at_server; the reference
///     types fda_outside_record / fda_imported_record are regulated false, carry a banner and are never in a signature slot rule. A planted
///     non-conforming type is caught (self-test).
/// V3. Data (PD27, F1611): pack_settings food.late_margin_minutes (int, default 60, protected), food.show_initials (bool, false), food.floor_tap_target
///     (int, 3), food.import_max_rows (int, 5000), food.report_age_bands; attribute use_discontinued_on (date, protected); retention_policies slot 1
///     (2 year period and floor, basis regulation, anchor created, cited, labelled unverified) on every work-record type and on calibration_record
///     for the class food.monitoring_instrument; slot 2 on calibration_record anchored asset.retired and asset.disposed through
///     calibration_record.asset; both clock templates regulated (P18).
/// V4. Closed lists (PD29): instrument in PacketSectionRules.Kinds and SafetyKinds; SiteFileSections and SiteFilePackHandler.Sections are EQUAL
///     and both end with the five Food sections; the content site_file block maps each Food section to Food (or calibration_record) types.
/// V5. W6: no "food" / "food." / "food_" and no "fda_" literal in the core modules R8 touches (Inventory, Retention, Work, Reporting, Config,
///     Imports, Scheduling, Assets; comments excluded; food_grade excepted).
/// V6. Seams: FoodFloorService, the food_outside_records IImportTemplate, the three new pack_food_* row sources, FoodProtectedWrites live in the
///     Food module; OpenReviewTaskPackBlocker (Work) registered once in Hosting; PackBlockKinds.OpenReviewTask; RetentionAnchors names
///     calibration_record.asset; PackRecordPrintView declares the facility fields; the lazy frontend route food/floor.
/// V7. Automation limits (FDA-56): the CalibrationService record, edit and flag writers call a person guard before any write; the Food refusal
///     event food.action.refused is defined in the Food module and written through IRefusalAudit.WriteRequiredOrFailAsync; no AI tool names a
///     Food type; every Food layout and template carries ai_draft false.
/// V8. Wording (PD24): no banned word in the R8 content items; no Part 117 section outside citation; the packet cover sentence ships.
/// </summary>
public sealed class Run15RoundR8Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string FoodFile => Run15RoundR5Tests.FoodFile;

    private static readonly string[] ReferenceTypes = ["fda_outside_record", "fda_imported_record"];

    private static readonly string[] FoodSections = ["food_calibration", "food_sanitation", "food_corrective_actions", "food_lubricants", "food_reviews"];

    private static readonly string[] NewSources = ["pack_food_sanitation_vs_due", "pack_food_corrective_actions", "pack_food_review_tasks"];

    private static JsonObject Root()
    {
        Assert.True(File.Exists(FoodFile), $"F1607: the shipped food content file exists: {FoodFile}");
        return (JsonNode.Parse(File.ReadAllText(FoodFile)) as JsonObject)!;
    }

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static JsonObject? Find(JsonObject root, string key, string code, string codeKey = "code") => Items(root, key).FirstOrDefault(i => (string?)i[codeKey] == code);

    private static JsonObject Item(JsonObject root, string key, string code, string codeKey = "code")
    {
        var hit = Find(root, key, code, codeKey);
        Assert.True(hit is not null, $"the food file carries {key} item {code}: {string.Join(", ", Items(root, key).Select(i => (string?)i[codeKey]))}");
        return hit!;
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToJsonString();

    private static string Read(params string[] parts)
    {
        var p = Path.Combine([Src, .. parts]);
        Assert.True(File.Exists(p), "file exists: " + p);
        return File.ReadAllText(p);
    }

    private static string Module(string module)
    {
        var dir = Path.Combine(Src, module);
        Assert.True(Directory.Exists(dir), "module exists: " + module);
        return string.Join("\n", Run14RoundR1Tests.Files(dir, "*.cs").Select(File.ReadAllText));
    }

    private static string FoodCode() => Run14RoundR1Tests.StripComments(Module("Wrenchwell.Modules.Food") + "\n" + Module("Wrenchwell.Modules.Food.Contracts"));

    // ------------------------------------------------------------------------------------------- V1

    [Fact] // F1607 / spec 3.1: R8 bumps the one food file past R7's 1.0.4 (pack and content versions agree)
    public void F1607_R8_GivenFoodFile_ThenVersionAboveR7()
    {
        var root = Root();
        var v = Version.Parse((string?)root["content"]?["version"] ?? "0.0.0");
        Assert.True(v > new Version(1, 0, 4), $"R8 adds keys under a new content version (found {v})");
        Assert.Equal((string?)root["pack"]?["version"], (string?)root["content"]?["version"]);
    }

    // ------------------------------------------------------------------------------------------- V2 the quality bar (T1)

    /// <summary>Every Food record type missing a key of the quality bar (spec 3.1.1), as "type: missing".</summary>
    public static List<string> QualityFindings(JsonObject root)
    {
        var findings = new List<string>();
        var layouts = Items(root, "record_layouts");
        var slotText = string.Join("\n", Items(root, "signature_slot_rules").Select(r => r.ToJsonString()));
        var retention = Items(root, "retention_policies");
        foreach (var t in Items(root, "record_types"))
        {
            var code = (string?)t["code"] ?? "?";
            var layout = layouts.FirstOrDefault(l => (string?)l["record_type_code"] == code);
            if (layout is null)
            {
                findings.Add($"{code}: no layout");
                continue;
            }

            foreach (var f in layout["fields"] is JsonArray fa ? fa.OfType<JsonObject>() : [])
                if ((string?)f["code"] is "recorded_at" or "late_entry" or "occurred_at_server") findings.Add($"{code}: request field {(string?)f["code"]}");
            if (layout["ai_draft"] is not JsonValue ai || !ai.TryGetValue<bool>(out var aiv) || aiv) findings.Add($"{code}: ai_draft false");

            if (ReferenceTypes.Contains(code))
            {
                if ((bool?)t["regulated"] != false) findings.Add($"{code}: regulated false");
                if (!layout.Concat(t).Any(p => p.Key.Contains("banner", StringComparison.OrdinalIgnoreCase))) findings.Add($"{code}: banner");
                if (slotText.Contains("\"" + code + "\"", StringComparison.Ordinal)) findings.Add($"{code}: never a slot");
                continue;
            }

            if ((string?)t["signature_level"] != "simple") findings.Add($"{code}: signature_level simple");
            var statuses = layout["statuses"] is JsonArray sa ? sa.OfType<JsonObject>().ToList() : [];
            if (!statuses.Any(s => (bool?)s["closing"] == true)) findings.Add($"{code}: a closing status");
            var occ = layout["occurrence"] as JsonObject;
            if (occ is null) findings.Add($"{code}: occurrence block");
            else
            {
                if ((string?)occ["margin_setting"] != "food.late_margin_minutes") findings.Add($"{code}: occurrence.margin_setting food.late_margin_minutes");
                if (string.IsNullOrWhiteSpace((string?)occ["reason_field"])) findings.Add($"{code}: occurrence.reason_field");
                if ((int?)occ["future_tolerance_minutes"] != 5) findings.Add($"{code}: occurrence.future_tolerance_minutes 5");
            }

            if ((bool?)t["regulated"] == true && statuses.FirstOrDefault() is { } first && (bool?)first["closing"] != true && (bool?)t["blocks_switch_off"] != true)
                findings.Add($"{code}: blocks_switch_off true");
            if (!retention.Any(r => ((string?)r["record_type"] ?? (string?)r["record_type_code"]) == code)) findings.Add($"{code}: a retention_policies item");
        }

        return findings;
    }

    [Fact] // FDA-46 / FDA-47 / FDA-56 / FDA-57 / spec 3.1.1 (T1): every Food record type of the file meets the quality bar; the test lists every type and missing key
    public void FDA46_T1_GivenEveryFoodType_WhenQualityBarChecked_ThenNoFindings()
    {
        var findings = QualityFindings(Root());
        Assert.True(findings.Count == 0, "the Food record quality bar (spec 3.1.1):\n" + string.Join("\n", findings));
    }

    [Fact] // T1 self-test: a planted work-record type with no occurrence block, no level and an ai draft is caught with each key named
    public void FDA46_T1_GivenPlantedType_WhenChecked_ThenEachMissingKeyNamed()
    {
        var planted = (JsonNode.Parse("""
            {"content": {"record_types": [{"code": "fda_planted", "regulated": true, "status_list": []}],
                         "record_layouts": [{"record_type_code": "fda_planted", "ai_draft": true, "statuses": [{"code": "open", "closing": false}], "fields": [{"code": "recorded_at"}]}]}}
            """) as JsonObject)!;
        var findings = QualityFindings(planted);
        foreach (var key in new[] { "signature_level", "occurrence block", "ai_draft", "a closing status", "blocks_switch_off", "retention_policies", "recorded_at" })
            Assert.Contains(findings, f => f.Contains(key, StringComparison.Ordinal));
    }

    [Fact] // FDA-57 / spec 3.7: the three R7 types block the switch-off
    public void FDA57_GivenR7Types_ThenBlocksSwitchOff()
    {
        var root = Root();
        foreach (var code in new[] { "fda_corrective_action", "fda_correction", "fda_record_review" })
            Assert.True((bool?)Item(root, "record_types", code)["blocks_switch_off"] == true, code + " blocks_switch_off true");
    }

    [Fact] // FDA-53 / spec 3.4: the two reference types: fda_outside_record (statuses listed, retired; create_by_service_account false; fields location, owner, reference, description) and fda_imported_record (status imported only; create_by_service_account true), both pack food and never regulated
    public void FDA53_GivenReferenceTypes_ThenShapePinned()
    {
        var root = Root();
        var outside = Item(root, "record_types", "fda_outside_record");
        Assert.Equal("food", (string?)outside["pack_code"]);
        Assert.False((bool?)outside["regulated"] ?? true, "fda_outside_record regulated false");
        Assert.False((bool?)outside["create_by_service_account"] ?? false, "fda_outside_record create_by_service_account false");
        Assert.Equal(["listed", "retired"], (outside["status_list"] as JsonArray ?? []).OfType<JsonObject>().Select(s => (string)s["code"]!).Order(StringComparer.Ordinal));
        var layout = Item(root, "record_layouts", "fda_outside_record", "record_type_code");
        var fields = (layout["fields"] as JsonArray ?? []).OfType<JsonObject>().Select(f => (string)f["code"]!).ToList();
        foreach (var f in new[] { "location", "owner", "reference", "description" }) Assert.Contains(f, fields);
        var imported = Item(root, "record_types", "fda_imported_record");
        Assert.False((bool?)imported["regulated"] ?? true, "fda_imported_record regulated false");
        Assert.True((bool?)imported["create_by_service_account"] == true, "fda_imported_record create_by_service_account true");
        Assert.Equal(["imported"], (imported["status_list"] as JsonArray ?? []).OfType<JsonObject>().Select(s => (string)s["code"]!));
    }

    // ------------------------------------------------------------------------------------------- V3 data

    [Fact] // FDA-46 / FDA-47 / FDA-53 / FDA-55 / FDA-54 / FDA-50 / spec 3.1, 3.6: the R8 settings and the protected attribute ship as data (one owner of each number)
    public void FDA46_GivenSettingsAndAttribute_ThenDataPinned()
    {
        var root = Root();
        var margin = Item(root, "pack_settings", "food.late_margin_minutes", "key");
        Assert.Equal(60, (int?)margin["default"]);
        Assert.True((bool?)margin["protected"] == true, "the late margin is protected");
        Assert.True((bool?)Item(root, "pack_settings", "food.show_initials", "key")["default"] == false, "food.show_initials defaults to false");
        Assert.Equal(3, (int?)Item(root, "pack_settings", "food.floor_tap_target", "key")["default"]);
        Assert.Equal(5000, (int?)Item(root, "pack_settings", "food.import_max_rows", "key")["default"]);
        Item(root, "pack_settings", "food.report_age_bands", "key");
        var attr = Item(root, "attribute_definitions", "use_discontinued_on");
        Assert.True((bool?)attr["protected"] == true, "use_discontinued_on is protected");
        Assert.Contains("date", attr.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FDA-49 / FDA-50 / PD27 / spec 3.2: slot 1 (2 year period and floor, regulation, anchor created, cited, unverified) on every work-record type and on calibration_record for the Food instrument class; slot 2 on calibration_record anchored asset.retired and asset.disposed through calibration_record.asset
    public void FDA49_GivenRetentionData_ThenSlotsPinned()
    {
        var root = Root();
        var policies = Items(root, "retention_policies").ToList();
        bool Slot1(JsonObject p) => (int?)p["clock_slot"] == 1 && (int?)p["period_value"] == 2 && (string?)p["period_unit"] == "year" && (string?)p["basis"] == "regulation"
            && (int?)p["floor_value"] == 2 && (string?)p["floor_unit"] == "year" && (string?)p["anchor_event"] == "created" && !string.IsNullOrWhiteSpace((string?)p["citation"])
            && p.ToJsonString().Contains("unverified", StringComparison.OrdinalIgnoreCase);
        var types = Items(root, "record_types").Select(t => (string)t["code"]!).Where(c => !ReferenceTypes.Contains(c)).ToList();
        Assert.NotEmpty(types);
        var missing = types.Where(type => !policies.Exists(p => (string?)p["record_type"] == type && Slot1(p))).ToList();
        Assert.True(missing.Count == 0, "slot 1 policy missing on: " + string.Join(", ", missing));
        Assert.Contains(policies, p => (string?)p["record_type"] == "calibration_record" && Slot1(p) && (string?)p["applies_to_class_code"] == "food.monitoring_instrument");
        foreach (var anchor in new[] { "asset.retired", "asset.disposed" })
            Assert.Contains(policies, p => (string?)p["record_type"] == "calibration_record" && (int?)p["clock_slot"] == 2 && (string?)p["anchor_kind"] == "linked_record_event"
                && (string?)p["anchor_event"] == anchor && (string?)p["anchor_link_relation"] == "calibration_record.asset");
    }

    [Fact] // FDA-57 / P18 / spec 3.7: both Food clock templates are regulated (else ClockPackBlocker never counts them)
    public void FDA57_GivenClockTemplates_ThenRegulated()
    {
        var clocks = Items(Root(), "clock_templates");
        Assert.NotEmpty(clocks);
        Assert.All(clocks, c => Assert.True((bool?)c["regulated"] == true, (string?)c["code"] + " regulated true"));
    }

    // ------------------------------------------------------------------------------------------- V4 closed lists

    private static List<string> Codes(string text, string name)
    {
        var block = Regex.Match(text, name + @"\s*=\s*\[(?<k>[^\]]*)\]");
        Assert.True(block.Success, "declares " + name);
        return [.. Regex.Matches(block.Groups["k"].Value, "\"([a-z_]+)\"").Select(m => m.Groups[1].Value)];
    }

    [Fact] // FDA-52 / PD29 / spec 3.5 (T4): instrument is a packet kind and a Safety kind; SiteFileSections and SiteFilePackHandler.Sections are equal and both end with the five Food sections in order
    public void FDA52_GivenClosedLists_ThenInstrumentAndEqualSectionLists()
    {
        var rules = Run14RoundR1Tests.StripComments(Read("Wrenchwell.Modules.Retention.Contracts", "PackR6Rules.cs"));
        Assert.Contains("instrument", Regex.Match(rules, @"\bKinds\s*=\s*\[(?<k>[^\]]*)\]").Groups["k"].Value + Regex.Match(rules, @"Instrument\s*=\s*""(?<v>[a-z_]+)""").Groups["v"].Value,
            StringComparison.Ordinal);
        Assert.Matches(new Regex(@"SafetyKinds\s*=\s*\[[^\]]*(""instrument""|Instrument)[^\]]*\]"), rules);
        var core = Codes(rules, "SiteFileSections");
        var handler = Codes(Run14RoundR1Tests.StripComments(Read("Wrenchwell.Modules.Config", "PackSettingsPackHandler.cs")), "Sections");
        Assert.Equal(core, handler);
        Assert.Equal(FoodSections, core.TakeLast(FoodSections.Length));
    }

    [Fact] // FDA-52 / spec 3.5: the content site_file block maps each of the five Food sections to Food record types (or calibration_record); the instrument class names an instrument_file block and packet_required_items name the subject instrument
    public void FDA52_GivenContent_ThenSiteFileBlockAndInstrumentFile()
    {
        var root = Root();
        var block = root["content"]?["site_file"] as JsonObject;
        Assert.True(block is not null, "the food file carries a site_file block");
        var types = Items(root, "record_types").Select(t => (string)t["code"]!).Append("calibration_record").ToHashSet(StringComparer.Ordinal);
        foreach (var s in FoodSections)
        {
            Assert.True(block![s] is JsonArray { Count: > 0 }, $"site_file maps {s}");
            Assert.All(((JsonArray)block[s]!).Select(x => (string?)x), c => Assert.Contains(c!, types));
        }

        Assert.Contains("instrument_file", Item(root, "asset_classes", "food.monitoring_instrument").ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(Items(root, "packet_required_items"), i => i.ToJsonString().Contains("\"instrument\"", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------- V5 W6

    private static readonly Regex PackLiteral = new(@"""(?:food(?:""|[._](?!grade\b))|fda_)", RegexOptions.IgnoreCase);

    // Run 15 R8 (disclosed amendment, F1707): PD29 requires the closed list of site file section codes in core. The W6 scans (R5, R8) exempt
    // exactly those lines, scoped to the two members that hold the list (PackR6Rules.SiteFileSections, SiteFilePackHandler.Sections in
    // PackSettingsPackHandler.cs), and only when every pack literal on the line is one of the five section codes.
    internal static readonly string[] Pd29SectionCodes = ["food_calibration", "food_sanitation", "food_corrective_actions", "food_lubricants", "food_reviews"];

    private static readonly (string File, string Member)[] Pd29Members = [("PackR6Rules.cs", "SiteFileSections"), ("PackSettingsPackHandler.cs", "Sections")];

    /// <summary>The 0-based line indexes (of the comment-stripped text) inside the PD29 closed-list member initializers of <paramref name="fileName"/>.</summary>
    internal static HashSet<int> Pd29MemberLines(string fileName, string stripped)
    {
        var lines = new HashSet<int>();
        foreach (var (file, member) in Pd29Members)
        {
            if (!string.Equals(fileName, file, StringComparison.Ordinal)) continue;
            foreach (Match m in Regex.Matches(stripped, $@"\b{member}\s*=\s*\["))
            {
                var end = stripped.IndexOf(']', m.Index + m.Length);
                if (end < 0) continue;
                var first = stripped[..m.Index].Count(c => c == '\n');
                var last = stripped[..end].Count(c => c == '\n');
                for (var i = first; i <= last; i++) lines.Add(i);
            }
        }

        return lines;
    }

    /// <summary>True when line <paramref name="i"/> is inside a PD29 member and every "food..." / "fda_..." literal on it is a closed-list section code.</summary>
    internal static bool Pd29Exempt(HashSet<int> memberLines, int i, string line) =>
        memberLines.Contains(i)
        && Regex.Matches(line, @"""((?:food|fda_)[^""]*)""", RegexOptions.IgnoreCase).All(m => Pd29SectionCodes.Contains(m.Groups[1].Value, StringComparer.Ordinal));

    /// <summary>Planted controls of the PD29 exemption: the member's section line passes; another food literal inside the member, a section code outside it, or the member in another file still fail.</summary>
    internal static void AssertPd29Controls(Regex literal)
    {
        const string planted = "public static readonly string[] SiteFileSections =\n[\n    \"plan\", \"retention\",\n    \"food_calibration\", \"food_reviews\",\n    \"food_extra\",\n];\npublic const string X = \"food_calibration\";\n";
        var lines = planted.Split('\n');
        bool Caught(string file, int i) => literal.IsMatch(lines[i]) && !Pd29Exempt(Pd29MemberLines(file, planted), i, lines[i]);

        Assert.False(Caught("PackR6Rules.cs", 3), "control: the closed-list section line inside SiteFileSections is exempt");
        Assert.True(Caught("PackR6Rules.cs", 4), "control: a food literal that is not a section code inside the member still fails");
        Assert.True(Caught("PackR6Rules.cs", 6), "control: a section code literal outside the member still fails");
        Assert.True(Caught("RetentionService.cs", 3), "control: the same member shape in another core file still fails");
    }

    [Fact] // W6 / spec 3.1 / F1625: no "food", "food." / "food_" or "fda_" literal in the core modules R8 touches (comments excluded; the PD29 closed-list section lines exempt, F1707); a planted literal is caught
    public void W6_GivenR8CoreModules_WhenScanned_ThenNoPackLiteral()
    {
        var bad = new List<string>();
        foreach (var module in new[] { "Inventory", "Retention", "Work", "Reporting", "Config", "Imports", "Scheduling", "Assets" })
        {
            var dir = Path.Combine(Src, "Wrenchwell.Modules." + module);
            Assert.True(Directory.Exists(dir), "module exists: " + module);
            foreach (var f in Run14RoundR1Tests.Files(dir, "*.cs"))
            {
                var stripped = Run14RoundR1Tests.StripComments(File.ReadAllText(f));
                var member = Pd29MemberLines(Path.GetFileName(f), stripped); // Run 15 R8 (disclosed amendment, F1707)
                var lines = stripped.Split('\n');
                for (var i = 0; i < lines.Length; i++)
                    if (PackLiteral.IsMatch(lines[i]) && !Pd29Exempt(member, i, lines[i])) bad.Add($"{Path.GetRelativePath(Src, f)}:{i + 1}");
            }
        }

        Assert.True(bad.Count == 0, "a Food literal in core code: " + string.Join(", ", bad));
        Assert.Matches(PackLiteral, "const string E = \"food.action.refused\";");
        AssertPd29Controls(PackLiteral);
    }

    // ------------------------------------------------------------------------------------------- V6 seams

    [Fact] // FDA-54 / F1612 / spec 3.6: every Food report definition carries definition_version and formula_text; the three new pack_food_* sources are defined and implemented in the Food module; the sanitation formula names cancelled and consolidated; no pack_fda_* source exists anywhere
    public void FDA54_GivenReportDefinitions_ThenVersionFormulaAndSources()
    {
        var root = Root();
        var defs = Items(root, "report_definitions");
        Assert.All(defs, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(Str(d["definition_version"])), (string?)d["code"] + " definition_version");
            Assert.False(string.IsNullOrWhiteSpace((string?)d["formula_text"]), (string?)d["code"] + " formula_text");
        });
        var food = FoodCode();
        foreach (var s in NewSources)
        {
            Assert.Contains(defs, d => (string?)d["source"] == s);
            Assert.Matches(new Regex($@"Source\s*=>\s*""{s}"""), food);
        }

        var sanitation = defs.First(d => (string?)d["source"] == NewSources[0]);
        Assert.Contains("cancel", (string?)sanitation["formula_text"] ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("consolidat", (string?)sanitation["formula_text"] ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        var all = string.Join("\n", Run14RoundR1Tests.Files(Src, "*.cs").Select(File.ReadAllText)) + File.ReadAllText(FoodFile);
        Assert.DoesNotContain("pack_fda_", all, StringComparison.Ordinal);
    }

    [Fact] // FDA-55 / spec 4.7, 5: FoodFloorService in the Food module; GET /food/floor mapped in FoodEndpoints; the lazy frontend child route 'floor' under features/food
    public void FDA55_GivenFloor_ThenServiceRouteAndLazyChild()
    {
        Assert.Matches(new Regex(@"class\s+FoodFloorService\b"), FoodCode());
        Assert.Matches(new Regex(@"MapGet\(\s*""/floor"""), Read("Wrenchwell.Api", "Endpoints", "FoodEndpoints.cs"));
        var routes = Path.Combine(Path.GetDirectoryName(RepoPaths.Backend)!, "frontend", "src", "app", "features", "food", "food.routes.ts");
        Assert.True(File.Exists(routes), "the food routes file exists");
        Assert.Matches(new Regex(@"path:\s*'floor'[^}]*loadComponent"), File.ReadAllText(routes));
    }

    [Fact] // FDA-53 / PD29 / spec 3.4: the food_outside_records import template lives in the Food module, names the refusal code, writes only through GetOrCreateAsync and never signs or closes; the import target CHECK is widened by a migration
    public void FDA53_GivenImportTemplate_ThenNonRegulatedWriterOnly()
    {
        var files = Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Modules.Food"), "*.cs").Select(File.ReadAllText).Where(t => t.Contains("IImportTemplate", StringComparison.Ordinal)).ToList();
        var template = files.FirstOrDefault(t => t.Contains("\"food_outside_records\"", StringComparison.Ordinal) || Regex.IsMatch(t, @"TargetKind\s*=>"));
        Assert.True(template is not null, "an IImportTemplate for food_outside_records lives in the Food module");
        var code = Run14RoundR1Tests.StripComments(template!);
        Assert.Contains("regulated_type_not_importable", code + FoodCode(), StringComparison.Ordinal);
        Assert.Contains("GetOrCreateAsync", code, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"\b(Sign\w*Async|Close\w*Async|Approve\w*Async)\s*\("), code);
        Assert.Contains("food.import.row_refused", FoodCode(), StringComparison.Ordinal);
        var sql = string.Join("\n", Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M*.sql")
            .Where(f => Regex.IsMatch(Path.GetFileName(f), @"^M(28[2-9]|29\d|3\d\d)_")).Select(File.ReadAllText));
        Assert.Matches(new Regex(@"target_kind[^;]*'food_outside_records'", RegexOptions.Singleline), sql);
    }

    [Fact] // FDA-57 / spec 4.9: PackBlockKinds.OpenReviewTask = "open_review_task" in All; OpenReviewTaskPackBlocker (Work) is an IPackSwitchBlocker over app.review_task state open by template pack_code, registered exactly once in Hosting
    public void FDA57_GivenBlocker_ThenKindClassAndRegistration()
    {
        var contracts = Read("Wrenchwell.Modules.Config.Contracts", "ConfigR7Contracts.cs");
        Assert.Matches(new Regex(@"const\s+string\s+OpenReviewTask\s*=\s*""open_review_task"""), contracts);
        Assert.Matches(new Regex(@"All\s*=\s*\[[^\]]*OpenReviewTask[^\]]*\]"), contracts);
        var work = Module("Wrenchwell.Modules.Work");
        Assert.Matches(new Regex(@"class\s+OpenReviewTaskPackBlocker\b[^{]*IPackSwitchBlocker"), work);
        Assert.Contains("review_task", work, StringComparison.Ordinal);
        var hosting = Run14RoundR1Tests.StripComments(Module("Wrenchwell.Hosting"));
        Assert.Single(Regex.Matches(hosting, @"IPackSwitchBlocker\s*,\s*OpenReviewTaskPackBlocker\b"));
    }

    [Fact] // F1713: every Food review template opts in with blocks_switch_off true (content data); the blocker reads that content key (no pack literal); BlockedMessage names open review tasks
    public void F1713_GivenFoodReviewTemplates_ThenOptInAndMessage()
    {
        Assert.All(Items(Root(), "review_task_templates"),
            t => Assert.True(t["blocks_switch_off"] is JsonValue v && v.TryGetValue<bool>(out var b) && b, $"{(string?)t["code"]}: blocks_switch_off true"));
        var work = Run14RoundR1Tests.StripComments(Module("Wrenchwell.Modules.Work"));
        Assert.Matches(new Regex(@"BlocksSwitchOffKey\s*=\s*""blocks_switch_off"""), work);
        Assert.DoesNotMatch(new Regex(@"class\s+OpenReviewTaskPackBlocker\b[\s\S]{0,4000}""food"), work);
        Assert.Contains("open review task", Read("Wrenchwell.Modules.Config", "PackSwitchService.cs"), StringComparison.Ordinal);
    }

    [Fact] // FDA-50 / FDA-48 / spec 3.2.1, 3.3: RetentionAnchors registers calibration_record.asset; PackRecordPrintView declares FacilityName, FacilityAddress, OccurredAtSite, RecordedAtSite, PerformerNamePrinted, PerformerInitials
    public void FDA50_GivenAnchorsAndPrintView_ThenRelationAndFacilityFields()
    {
        Assert.Contains("\"calibration_record.asset\"", Read("Wrenchwell.Modules.Retention", "RetentionAnchors.cs"), StringComparison.Ordinal);
        var view = Regex.Match(Read("Wrenchwell.Modules.Retention.Contracts", "FleetR3Contracts.cs"), @"record\s+PackRecordPrintView\b[\s\S]*?\n\}").Value;
        Assert.False(string.IsNullOrEmpty(view), "PackRecordPrintView is found");
        foreach (var f in new[] { "FacilityName", "FacilityAddress", "OccurredAtSite", "RecordedAtSite", "PerformerNamePrinted", "PerformerInitials" })
            Assert.Contains(f, view, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- V7 automation limits

    private static string MethodBody(string text, string name)
    {
        var m = Regex.Match(text, $@"public\s+async\s+Task<\w+>\s+{name}\s*\([\s\S]*?\n    \}}");
        Assert.True(m.Success, name + " is found");
        return m.Value;
    }

    [Fact] // FDA-56 / RC2 / RC6 / spec 4.8: CalibrationService.RecordAsync, EditAsync and SetInstrumentAsync call a person guard before any write (SaveChanges); the Food refusal event food.action.refused is defined in the Food module and the refusal is written through WriteRequiredOrFailAsync (an unwritable row is a 500, PD10)
    public void FDA56_GivenCalibrationWriters_ThenGuardBeforeWrite()
    {
        var svc = Run14RoundR1Tests.StripComments(Read("Wrenchwell.Modules.Inventory", "CalibrationService.cs"));
        var guard = new Regex(@"Guard|EnsurePerson|PersonOnly|ActorGate|IsAllowed");
        foreach (var name in new[] { "RecordAsync", "EditAsync", "SetInstrumentAsync" })
        {
            var body = MethodBody(svc, name);
            var g = guard.Match(body);
            var save = body.IndexOf("SaveChangesAsync", StringComparison.Ordinal);
            Assert.True(g.Success && (save < 0 || g.Index < save), $"{name} calls a person guard before its first write");
        }

        var food = FoodCode();
        Assert.Contains("\"food.action.refused\"", food, StringComparison.Ordinal);
        Assert.Contains("WriteRequiredOrFailAsync", food + svc, StringComparison.Ordinal);
    }

    [Fact] // FDA-56 / spec 3.8 (T2): FoodProtectedWrites lists every protected Food write with its route, guard and refusal code (flag, food_grade, calibration record/edit/approve, tolerance, next due, retention, decision fields, reclassify, sign, close, release-step skip, review signature, use_discontinued_on)
    public void FDA56_GivenProtectedWritesTable_ThenEveryWriteListed()
    {
        var food = FoodCode();
        var table = Regex.Match(food, @"class\s+FoodProtectedWrites\b[\s\S]*?\n\}").Value;
        Assert.False(string.IsNullOrEmpty(table), "FoodProtectedWrites is found in the Food module");
        foreach (var token in new[] { "measuring-instrument", "food_grade", "calibration", "approve", "tolerance", "next", "retention", "reclassify", "sign", "close", "skip", "use_discontinued_on",
                     "regulated_action_person_only", "protected_attribute_person_only" })
            Assert.Contains(token, table, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FDA-56 / PD21 / Q12: every Food layout, review template and checklist template carries ai_draft false; no AI tool registration names a Food type
    public void FDA56_GivenFoodItems_ThenNoAiPath()
    {
        var root = Root();
        foreach (var key in new[] { "record_layouts", "review_task_templates", "checklist_templates" })
            Assert.All(Items(root, key), i => Assert.True(i["ai_draft"] is JsonValue v && v.TryGetValue<bool>(out var b) && !b, $"{key} {(string?)i["code"] ?? (string?)i["record_type_code"]}: ai_draft false"));
        var code = Run14RoundR1Tests.StripComments(string.Join("\n", Run14RoundR1Tests.Files(Src, "*.cs").Select(File.ReadAllText)));
        Assert.DoesNotMatch(new Regex(@"(?i)(IAiTool|AiToolRegistration|AiFeature)\b[\s\S]{0,300}(fda_|""food[._])"), code);
    }

    // ------------------------------------------------------------------------------------------- V8 wording

    private static IEnumerable<JsonObject> R8Items(JsonObject root) =>
    [
        .. Items(root, "record_types").Where(t => ReferenceTypes.Contains((string?)t["code"])),
        .. Items(root, "record_layouts").Where(l => ReferenceTypes.Contains((string?)l["record_type_code"])),
        .. Items(root, "retention_policies"),
        .. Items(root, "pack_settings").Where(s => (string?)s["key"] is "food.late_margin_minutes" or "food.show_initials" or "food.floor_tap_target" or "food.import_max_rows" or "food.report_age_bands"),
        .. Items(root, "report_definitions").Where(d => NewSources.Contains((string?)d["source"])),
        .. Items(root, "packet_required_items"),
    ];

    [Fact] // PD24 / PD27 / F1613 / F1615 (T7): no banned word and no Part 117 section outside citation in the R8 content items; the packet cover states it lists records and does not state that any record or practice meets a requirement
    public void PD24_GivenR8Items_WhenScanned_ThenNoBannedWordNoSectionAndCoverSentence()
    {
        var root = Root();
        var items = R8Items(root).ToList();
        Assert.NotEmpty(items);
        var file = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "Food", "banned-words.json");
        Assert.True(File.Exists(file), "the banned-words data file exists");
        var words = (JsonNode.Parse(File.ReadAllText(file))!["words"] as JsonArray ?? []).Select(w => (string?)w ?? string.Empty).Where(w => w.Length > 0).ToArray();
        var hits = new List<string>();
        foreach (var item in items)
        {
            hits.AddRange(Run15RoundR5Tests.Part117Hits(item));
            foreach (var (k, v) in Flatten(item))
                if (k != "citation") hits.AddRange(Run15RoundR5Tests.BannedHits((string?)item["code"] ?? (string?)item["key"] ?? "item", v, words));
        }

        Assert.True(hits.Count == 0, "R8 wording findings:\n" + string.Join("\n", hits));
        var reporting = Module("Wrenchwell.Modules.Reporting") + FoodCode();
        Assert.Contains("does not state that any record or practice meets a requirement", reporting, StringComparison.Ordinal);
    }

    private static IEnumerable<(string Key, string Text)> Flatten(JsonNode? n, string key = "")
    {
        switch (n)
        {
            case JsonObject o:
                foreach (var p in o)
                    foreach (var s in Flatten(p.Value, p.Key)) yield return s;
                break;
            case JsonArray a:
                foreach (var e in a)
                    foreach (var s in Flatten(e, key)) yield return s;
                break;
            case JsonValue v when v.TryGetValue<string>(out var text):
                yield return (key, text);
                break;
        }
    }

    [Fact] // T6 / PD27: the 2-year figure, the 60-minute margin and the tap target live only in data: no such literal in the Food module code
    public void T6_GivenFoodModule_WhenScanned_ThenNoFigureLiterals()
    {
        var code = Run14RoundR1Tests.StripComments(Module("Wrenchwell.Modules.Food"));
        Assert.DoesNotMatch(new Regex(@"AddYears\(\s*2\s*\)|""2 years?""|\b60\b|\b1440\b"), code);
    }
}
