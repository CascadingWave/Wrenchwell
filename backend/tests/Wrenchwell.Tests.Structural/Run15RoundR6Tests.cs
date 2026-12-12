using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 15 R6 (QA, red first): structural checks of Pack D Food round R6 (FDA-13..18, 21, 24..28; Functional Spec PackD R6 sections 3, 4.10, 10, 11;
/// rc_R6; Addendum PD23, PD26; Developer forks F1601, F1607, F1612, F1616, F1625). Missing files make a test FAIL with a message, never throw
/// unhandled. QA decisions (each lives here once; the Developer honours them or raises them):
/// S1. Return gate (F1616): EVERY awaited call of EnsureNoOpenOrderAsync in core source (today five: AssetService.Status.cs x2,
///     AssetService.WorkOrderDowntime.cs, EquipmentR12.cs EnsureWorkOrderReturnAsync, Modules.Work/CloseoutOutOfService.cs) is followed within three
///     lines by a call of EnsureCalibrationPassedAsync; the call-site count is at least five; a planted call site without it is caught.
/// S2. Seams: IReturnCalibrationRule (the rule seam R7 uses), IReleasePendingReader (Work.Contracts), IPmCalibrationCompletion
///     (Scheduling.Contracts), CalibrationProfileReads (Wrenchwell.Data); OutOfServiceSources.Calibration = "calibration"; no "food" string literal
///     in the Inventory, Scheduling, Assets, Calculations or Work core code (W6, spec 3.2; comments excluded; the Run 9 food_grade attribute
///     excepted).
/// S3. Calculation registry: ToleranceCompareV1.cs in Modules.Calculations, registered in Hosting, no binary floating point (RR7 scan).
/// S4. Content (F1607, version read from the file and above R5's 1.0.0): the R6 keys and item codes of spec 3.1 pinned (with F1612 sources
///     pack_food_*; F1625 notify_on_skip carries the notice type); NO pm_definitions; no property naming an interval, a frequency or a hard maximum
///     anywhere; "tolerance" names only inside calibration_profile, calculation_parameter_sets and calculation_test_vectors (calculation field names,
///     never a shipped tolerance value); no unit, min, max or limit on a shipped number step.
/// S5. Migrations: the R6 columns exist in a migration SQL file (calibration_record record_kind / occurred_at / pm_cycle_id / standard_asset_id,
///     calibration_point found_run_id / found_limit / tolerance_mode, asset_status_event reason_key, pm_schedule completes_calibration_kind) and the
///     out-of-service source CHECK names 'calibration'.
/// </summary>
public sealed class Run15RoundR6Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string FoodFile => Run15RoundR5Tests.FoodFile;

    private static JsonObject Root()
    {
        Assert.True(File.Exists(FoodFile), $"F1607: the shipped food content file exists: {FoodFile}");
        return (JsonNode.Parse(File.ReadAllText(FoodFile)) as JsonObject)!;
    }

    private static JsonObject Content(JsonObject root) => (root["content"] as JsonObject)!;

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static JsonObject Item(JsonObject root, string key, string code, string codeKey = "code")
    {
        var hit = Items(root, key).FirstOrDefault(i => (string?)i[codeKey] == code);
        Assert.True(hit is not null, $"the food file carries {key} item {code}: {string.Join(", ", Items(root, key).Select(i => (string?)i[codeKey]))}");
        return hit!;
    }

    private static string[] Strs(JsonNode? n) => n is JsonArray a ? [.. a.Select(x => x is JsonObject o ? (string?)o["code"] ?? (string?)o["value"] ?? (string?)o["label"] ?? string.Empty : (string?)x ?? string.Empty)] : [];

    private static JsonObject[] Steps(JsonObject template) => template["steps"] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static string Read(params string[] parts)
    {
        var p = Path.Combine([Src, .. parts]);
        Assert.True(File.Exists(p), "file exists: " + p);
        return File.ReadAllText(p);
    }

    private static string CoreText(string module) => string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, module), "*.cs").Select(File.ReadAllText));

    // ------------------------------------------------------------------------------------------- S1 return gate (F1616)

    /// <summary>The awaited EnsureNoOpenOrderAsync call sites of <paramref name="files"/> NOT followed within three lines by EnsureCalibrationPassedAsync, and the call-site count.</summary>
    public static (List<string> Missing, int Sites) GateGaps(IEnumerable<(string Path, string Text)> files)
    {
        var missing = new List<string>();
        var sites = 0;
        foreach (var (path, text) in files)
        {
            var lines = Run14RoundR1Tests.StripComments(text).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (!Regex.IsMatch(lines[i], @"\bawait\b[^;]*\bEnsureNoOpenOrderAsync\s*\(")) continue;
                sites++;
                var window = string.Join("\n", lines.Skip(i).Take(4));
                if (!window.Contains("EnsureCalibrationPassedAsync", StringComparison.Ordinal)) missing.Add($"{path}:{i + 1}");
            }
        }

        return (missing, sites);
    }

    [Fact] // FDA-28-AC2 / F1616 / spec 4.10: every return path that asks the open-order stop also asks the calibration gate straight after (five call sites); a planted call site without it is caught
    public void F1616_GivenReturnPaths_WhenScanned_ThenEveryOpenOrderStopIsFollowedByTheCalibrationGate()
    {
        var files = new[] { "Wrenchwell.Modules.Assets", "Wrenchwell.Modules.Work" }
            .SelectMany(m => Run14RoundR1Tests.Files(Path.Combine(Src, m), "*.cs")).Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))).ToList();
        var (missing, sites) = GateGaps(files);
        Assert.True(sites >= 5, $"the five return paths are found (call sites: {sites})");
        Assert.True(missing.Count == 0, "a return path without the calibration gate: " + string.Join(", ", missing));
        var planted = GateGaps([("Planted.cs", "async Task R() {\n  await returnGate.EnsureNoOpenOrderAsync(a, s, ct);\n  await Other();\n  x();\n  y();\n  await returnGate.EnsureCalibrationPassedAsync(a, s, ct);\n}")]);
        Assert.Equal(["Planted.cs:2"], planted.Missing);
        Assert.Empty(GateGaps([("Ok.cs", "await returnGate.EnsureNoOpenOrderAsync(a, s, ct);\nawait returnGate.EnsureCalibrationPassedAsync(a, s, ct);")]).Missing);
        Assert.Contains("EnsureCalibrationPassedAsync", Read("Wrenchwell.Modules.Work", "CloseoutOutOfService.cs"), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- S2 seams and the no-literal rule

    [Fact] // spec 4.1, 4.7, 4.10, 3.2 / RC11: the seams R7 and R8 consume exist under their contract names; the closed out-of-service source list gains calibration
    public void PD26_GivenContracts_ThenSeamsExist()
    {
        Assert.Matches(new Regex(@"interface\s+IReturnCalibrationRule\b"), CoreText("Wrenchwell.Modules.Assets.Contracts") + CoreText("Wrenchwell.Modules.Inventory.Contracts"));
        Assert.Matches(new Regex(@"interface\s+IReleasePendingReader\b"), CoreText("Wrenchwell.Modules.Work.Contracts"));
        Assert.Matches(new Regex(@"interface\s+IPmCalibrationCompletion\b"), CoreText("Wrenchwell.Modules.Scheduling.Contracts"));
        Assert.Matches(new Regex(@"\bReturnFactsAsync\b"), CoreText("Wrenchwell.Modules.Inventory.Contracts"));
        Assert.Matches(new Regex(@"class\s+CalibrationProfileReads\b"), CoreText("Wrenchwell.Data"));
        Assert.Matches(new Regex(@"const\s+string\s+Calibration\s*=\s*""calibration"""), Read("Wrenchwell.Modules.Assets.Contracts", "EquipmentR12Rules.cs"));
    }

    private static readonly Regex FoodLiteral = new(@"""food(?:""|[._](?!grade\b))", RegexOptions.IgnoreCase);

    [Fact] // spec 3.2 / W6 / F1625: no "food", "food." or "food_" string literal in the core code R6 touches (Inventory, Scheduling, Assets, Calculations, Work, Data; comments excluded); controls: the profile key calibration_profile is read in core and a planted literal is caught
    public void W6_GivenTouchedCoreModules_WhenScanned_ThenNoFoodLiteral()
    {
        var bad = new List<string>();
        foreach (var module in new[] { "Wrenchwell.Modules.Inventory", "Wrenchwell.Modules.Scheduling", "Wrenchwell.Modules.Assets", "Wrenchwell.Modules.Calculations", "Wrenchwell.Modules.Work", "Wrenchwell.Data" })
        {
            foreach (var f in Run14RoundR1Tests.Files(Path.Combine(Src, module), "*.cs"))
            {
                var lines = Run14RoundR1Tests.StripComments(File.ReadAllText(f)).Split('\n');
                for (var i = 0; i < lines.Length; i++)
                    if (FoodLiteral.IsMatch(lines[i])) bad.Add($"{Path.GetRelativePath(Src, f)}:{i + 1}");
            }
        }

        Assert.True(bad.Count == 0, "a Food literal in core code: " + string.Join(", ", bad));
        Assert.True(FoodLiteral.IsMatch("ResolveAsync(db, \"food\", site, \"food.release_verification_required\")"), "control: a pack literal is caught");
        Assert.Contains("\"calibration_profile\"", CoreText("Wrenchwell.Data") + CoreText("Wrenchwell.Modules.Inventory"), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- S3 the calculation

    [Fact] // FDA-27 / spec 3.5 / RR7: ToleranceCompareV1 ships in Modules.Calculations, is registered in Hosting, and holds no binary floating point (planted control)
    public void FDA27_GivenToleranceCompare_ThenRegisteredAndDecimalOnly()
    {
        var file = Path.Combine(Src, "Wrenchwell.Modules.Calculations", "ToleranceCompareV1.cs");
        Assert.True(File.Exists(file), "spec 3.5: " + file);
        var text = File.ReadAllText(file);
        Assert.Matches(new Regex(@"class\s+ToleranceCompareV1\s*:\s*ICalculation"), text);
        Assert.Contains("\"tolerance_compare\"", text, StringComparison.Ordinal);
        Assert.Contains("ToleranceCompareV1", Read("Wrenchwell.Hosting", "CalculationsRegistration.cs"), StringComparison.Ordinal);
        Assert.Empty(Run9RoundR1CalcTests.FloatHits([("ToleranceCompareV1.cs", text)]));
        Assert.Equal(["Planted.cs"], Run9RoundR1CalcTests.FloatHits([("Planted.cs", "class P { double limit; }")]));
    }

    // ------------------------------------------------------------------------------------------- S4 content

    [Fact] // F1607: R6 bumps the one food file past R5's 1.0.0 (the version is read from the file; pack and content versions agree)
    public void F1607_GivenFoodFile_ThenVersionAboveR5()
    {
        var root = Root();
        var v = Version.Parse((string?)Content(root)["version"] ?? "0.0.0");
        Assert.True(v > new Version(1, 0, 0), $"R6 adds keys under a new content version (found {v})");
        Assert.Equal((string?)root["pack"]?["version"], (string?)Content(root)["version"]);
    }

    [Fact] // FDA-13 / FDA-14 / spec 3.1 / F1625: food.clean_release: a starter checklist shell, release_gate true, attached by food.food_contact_surface only, four required skippable prompt steps each noticing the food safety role on skip (notify_on_skip = the shipped notice type), no signature step, cited
    public void FDA13_GivenReleaseTemplate_ThenGateShellPinned()
    {
        var root = Root();
        var t = Item(root, "checklist_templates", "food.clean_release");
        Assert.Equal("checklist", (string?)t["kind"]);
        Assert.True((bool?)t["release_gate"] == true && (bool?)t["starter"] == true && (bool?)t["empty_allowed"] == true, "release_gate, starter, empty_allowed");
        Assert.Equal(["food.food_contact_surface"], Strs(t["attach_flags"]));
        var steps = Steps(t);
        Assert.Equal(4, steps.Length);
        var notices = Items(root, "notification_types").Select(n => (string)n["code"]!).ToHashSet(StringComparer.Ordinal);
        foreach (var s in steps)
        {
            Assert.True((bool?)s["required"] == true && (bool?)s["skippable"] == true, "required and skippable: " + s.ToJsonString());
            Assert.Equal("food_step_skipped", (string?)s["notify_on_skip"]);
            Assert.Contains((string)s["notify_on_skip"]!, notices);
            Assert.Equal(["food_safety"], Strs(s["notify_roles"]));
            Assert.NotEqual("signature", (string?)s["step_type"]);
        }

        Assert.False(string.IsNullOrWhiteSpace((string?)t["citation"]), "cited");
        Assert.Equal(1, Items(root, "checklist_templates").Count(x => (bool?)x["release_gate"] == true));
    }

    [Fact] // FDA-17 / FDA-18 / FDA-21 / spec 3.1: food.sanitation_record (kind inspection, starter, a pick_list with no choices), work order types food_sanitation and food_facility_repair (routine, not regulated), custom field food.safety_relevance (work order, choice of 4, never required)
    public void FDA18_GivenSanitationShellTypesAndField_ThenPinned()
    {
        var root = Root();
        var s = Item(root, "checklist_templates", "food.sanitation_record");
        Assert.Equal("inspection", (string?)s["kind"]);
        Assert.True((bool?)s["starter"] == true && (bool?)s["empty_allowed"] == true, "a starter shell");
        Assert.Contains(Steps(s), x => (string?)x["step_type"] == "pick_list" && (x["choices"] as JsonArray ?? []).Count == 0);
        foreach (var code in new[] { "food_sanitation", "food_facility_repair" })
        {
            var t = Item(root, "work_order_types", code);
            Assert.Equal("routine", (string?)t["closeout_level"]);
            Assert.True((bool?)t["regulated"] != true, code + " not regulated");
        }

        var f = Item(root, "custom_fields", "food.safety_relevance");
        Assert.Equal("work_order", (string?)f["applies_to"]);
        Assert.Equal(4, (f["choices"] as JsonArray ?? []).Count);
        Assert.True(f["required_at"] is null || (string?)f["required_at"] is "none" or "", "never required");
    }

    [Fact] // FDA-15 / FDA-16 / PD23 / RC13: the food-contact flag item carries class_config_fallback return_confirmation_template food.clean_release, return_with_overdue (warn with a reason) and release_verification {setting_key} naming a PROTECTED pack setting whose default is false
    public void FDA15_GivenFlagFallbackAndSettings_ThenDefaultOffAndProtected()
    {
        var root = Root();
        var flag = Item(root, "flag_definitions", "food.food_contact_surface");
        var fb = flag["class_config_fallback"] as JsonObject;
        Assert.True(fb is not null, "the contact flag carries class_config_fallback");
        Assert.Equal("food.clean_release", (string?)fb!["return_confirmation_template"]);
        Assert.True(fb["return_with_overdue"] is JsonObject, "return_with_overdue block");
        var key = (string?)fb["release_verification"]?["setting_key"];
        Assert.Equal("food.release_verification_required", key);
        var setting = Item(root, "pack_settings", key!, "key");
        Assert.True((bool?)setting["protected"] == true, "the release verification setting is protected");
        Assert.True(setting["default"] is JsonValue d && d.TryGetValue<bool>(out var b) && !b, "default false (PD23)");
        Assert.Contains(Items(root, "pack_settings"), x => (string?)x["key"] == "food.calibration_environment_required" && (bool?)x["protected"] == true);
    }

    [Fact] // FDA-24..28 / spec 3.2: calibration_profile food.instrument_calibration: both kinds, required_fields from the closed list, three tolerance modes, the parameter set and notice type resolve inside the file, out of tolerance sets out of service, return requires a pass
    public void FDA26_GivenCalibrationProfile_ThenShapePinned()
    {
        var root = Root();
        var p = Content(root)["calibration_profile"] as JsonObject;
        Assert.True(p is not null, "the food file carries calibration_profile");
        Assert.Equal("food.instrument_calibration", (string?)p!["code"]);
        Assert.Equal(["accuracy_check", "calibration"], Strs(p["kinds"]).Order(StringComparer.Ordinal));
        string[] closed = ["occurred_at", "procedure", "reference_standard", "adjustment_choice", "as_left", "environment"];
        var req = (p["required_fields"] as JsonObject)!;
        Assert.All(req, kv => Assert.All(Strs(kv.Value), f => Assert.Contains(f, closed)));
        Assert.Contains("as_left", Strs(req["calibration"]));
        Assert.Equal(["absolute", "percent_of_reading", "percent_of_span"], Strs(p["tolerance_modes"]).Order(StringComparer.Ordinal));
        Assert.Equal((string?)p["tolerance_parameter_set"], (string?)Item(root, "calculation_parameter_sets", (string)p["tolerance_parameter_set"]!)["code"]);
        Assert.True((bool?)p["out_of_tolerance"]?["set_out_of_service"] == true, "out of tolerance sets out of service");
        var notice = Item(root, "notification_types", (string)p["out_of_tolerance"]!["notice_type"]!);
        Assert.Equal("food_calibration_out_of_tolerance", (string?)notice["code"]);
        Assert.Contains("food_safety", (string?)notice["audience_role"] ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("sms", notice.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.True((bool?)p["return_requires_pass"] == true, "return requires a pass");
        Assert.False(string.IsNullOrWhiteSpace((string?)p["citation"]), "cited");
    }

    [Fact] // FDA-14 / FDA-21 / FDA-24 / F1612: the three R6 report definitions on pack_food_* sources with formula text; the sources are served (PackReportSources.Served)
    public void F1612_GivenR6Reports_ThenPackFoodSourcesServed()
    {
        var root = Root();
        var expected = new Dictionary<string, string>
        {
            ["food.skipped_release_steps"] = "pack_food_release_skips", ["food.facility_repairs"] = "pack_food_facility_repairs", ["food.instruments_no_schedule"] = "pack_food_instruments_no_schedule",
        };
        var served = Read("Wrenchwell.Modules.Reporting", "PackReportingHandlers.cs");
        foreach (var (code, source) in expected)
        {
            var r = Item(root, "report_definitions", code);
            Assert.Equal(source, (string?)r["source"]);
            Assert.False(string.IsNullOrWhiteSpace((string?)r["formula_text"] ?? (string?)r["formula"]), code + " states its formula text");
            Assert.Contains("\"" + source + "\"", served, StringComparison.Ordinal);
        }
    }

    private static readonly Regex NumberKey = new(@"interval|frequenc|hard_max|hard_min|max_days|period_days|every_", RegexOptions.IgnoreCase);

    private static readonly string[] CalculationKeys = ["calibration_profile", "calculation_parameter_sets", "calculation_test_vectors"];

    /// <summary>Property paths naming an interval, a frequency or a hard maximum anywhere, or a tolerance outside the calculation keys.</summary>
    public static List<string> NumberKeys(JsonObject root)
    {
        var hits = new List<string>();
        void Walk(JsonNode? n, string path, bool calc)
        {
            if (n is JsonObject o)
            {
                foreach (var p in o)
                {
                    var inCalc = calc || CalculationKeys.Contains(p.Key);
                    if (NumberKey.IsMatch(p.Key) || (!inCalc && p.Key.Contains("tolerance", StringComparison.OrdinalIgnoreCase))) hits.Add(path + "." + p.Key);
                    Walk(p.Value, path + "." + p.Key, inCalc);
                }
            }
            else if (n is JsonArray a)
            {
                var i = 0;
                foreach (var e in a) Walk(e, $"{path}[{i++}]", calc);
            }
        }

        Walk(root, string.Empty, false);
        return hits;
    }

    [Fact] // FDA-17-AC1 / FD1 / spec 3.1: no pm_definitions; no property naming an interval, frequency or hard maximum; "tolerance" only as a calculation field name; no unit, min, max or limit on a shipped number step; planted controls are caught
    public void FDA17_GivenFoodFile_ThenNoFrequencyIntervalOrToleranceValue()
    {
        var root = Root();
        Assert.Empty(Items(root, "pm_definitions"));
        // Run 15 R7 (disclosed amendment, F1697): clock_templates are exempt: hard_max_months is a loader-required structure key of a regulated
        // clock (the R7 review clock ships its figure as data labelled unverified, PD27), not a regulation frequency or interval
        var scanned = (root.DeepClone() as JsonObject)!;
        Content(scanned).Remove("clock_templates");
        // Run 15 R8 (disclosed amendment, F1706): the record_layouts[*].occurrence blocks are exempt (future_tolerance_minutes is a loader key of
        // the occurrence rule, not a shipped tolerance value), as F1697 did for clock_templates
        foreach (var layout in Items(scanned, "record_layouts")) layout.Remove("occurrence");
        var hits = NumberKeys(scanned);
        Assert.True(hits.Count == 0, "frequency, interval or tolerance keys: " + string.Join(", ", hits));
        var numberSteps = Items(root, "checklist_templates").SelectMany(Steps).Where(s => (string?)s["step_type"] == "number").ToList();
        Assert.All(numberSteps, s => Assert.True(s["unit"] is null && s["min"] is null && s["max"] is null && s["limit_key"] is null, "a number step ships no unit or limit: " + s.ToJsonString()));

        var planted = (root.DeepClone() as JsonObject)!;
        Items(planted, "checklist_templates")[0]["tolerance_value"] = "0.5";
        Content(planted)["qa_planted"] = new JsonObject { ["interval_days"] = 7 };
        var found = NumberKeys(planted);
        Assert.Contains(found, h => h.EndsWith(".tolerance_value", StringComparison.Ordinal));
        Assert.Contains(found, h => h.EndsWith(".interval_days", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------- S5 migrations

    [Fact] // spec 3.3, 3.4, 3.6, 10 (numbers taken in build order, F1600 / SA27): the R6 columns exist in a migration and the out-of-service source CHECK names calibration
    public void PD26_GivenMigrations_ThenR6ColumnsExist()
    {
        var sql = string.Join("\n", Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M*.sql").Where(f => Regex.IsMatch(Path.GetFileName(f), @"^M(2[6-9]\d|3\d\d)_"))
            .Select(File.ReadAllText));
        var expected = new (string Table, string Column)[]
        {
            ("calibration_record", "record_kind"), ("calibration_record", "occurred_at"), ("calibration_record", "pm_cycle_id"), ("calibration_record", "standard_asset_id"),
            ("calibration_record", "late_entry"), ("calibration_record", "adjustment_made"), ("calibration_record", "correction_reason"),
            ("calibration_point", "found_run_id"), ("calibration_point", "found_limit"), ("calibration_point", "tolerance_mode"),
            ("asset_status_event", "reason_key"), ("pm_schedule", "completes_calibration_kind"),
        };
        var missing = expected.Where(e => !Regex.IsMatch(sql, $@"app\.{e.Table}\b[^;]*\bADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{e.Column}\b", RegexOptions.IgnoreCase)).Select(e => e.Table + "." + e.Column).ToList();
        Assert.True(missing.Count == 0, "R6 columns with no migration: " + string.Join(", ", missing));
        Assert.Matches(new Regex(@"ADD\s+CONSTRAINT\s+asset_status_event_source_check[^;]*'calibration'", RegexOptions.IgnoreCase | RegexOptions.Singleline), sql);
    }
}
