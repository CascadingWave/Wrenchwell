using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13b R3 (QA, red first): structural checks of Pack B2 Healthcare facilities round R3 (HCF-30 to HCF-33, HCF-43, HCF-44, HCF-46 to
/// HCF-51; Functional Spec Healthcare R3 sections 2, 4.7 to 4.10, 9; Addendum HR1, HR16 to HR21, HR27 to HR30; Gate 3 forks F1500, F1503,
/// F1517 to F1519, SA-10). Missing files make a test FAIL with a message, never throw unhandled. QA decisions (each lives here once; the
/// Developer honours them or raises them):
/// S1. Migrations, sequential from M261 (F1500; M260 was taken by R2): M261_ChecklistStepNoteRequiredOnRange (checklist_template_step
///     note_required_on_range boolean NOT NULL DEFAULT false; SA-10) and M262_RequestCategoryLifeSafety (request_category sets_safety_flag
///     boolean NOT NULL DEFAULT false, urgency_floor text NULL, pack_item_code text NULL, a partial unique index on (org_id, pack_item_code)
///     WHERE pack_item_code IS NOT NULL); ids 20261202000261 and 20261202000262; additive only; no M29x or M3xx file (Run8RoundR1aTests:197),
///     no M292/M293 (record-type and flag-definition content is manifest jsonb).
/// S2. Content 1.0.2 (F1502) with the R3 items of HR3 K1, K4, K6, K7, K8, K9 (integration support).
/// S3. Wording (HCF-47, HR27, RC9): closed list compliant, complies, compliance status, passed survey, accredited, surveyor ready (whole
///     words, case-insensitive, no negation exception); no %, score or rating in a report or tile label; scope: every healthcare pack string
///     outside citation, frontend/src/app/features/healthcare/** (*.ts, *.html; specs excluded), core/strings/healthcare.ts (comments
///     excluded), string literals of Modules.Healthcare. Title convention: every report name and tile label contains HEALTHCARE_NOTICE_TAG of
///     core/strings/healthcare.ts, exactly "(see applicability notice)". Planted controls prove the scans bite.
/// S4. Patient data (HR29): codes (field codes, layout keys, list and value codes, record type codes) never contain patient, mrn,
///     medical_record, dob, birth, ssn, diagnos, insurance; prose labels and the demo data are scanned for identifier words only (mrn, dob,
///     ssn, medical record number).
/// S5. AI and rules (HCF-48, HCF-49, HR28): every regulated Healthcare layout ai_draft false; no AI registration names healthcare; the
///     features/healthcare tree has no AI draft control; NeverSettable lists the Healthcare names; settable_fields stays ["priority"]; the rule
///     ActionKinds are exactly notify, assign, set_field, create_work_order.
/// S6. Seams (HCF-30, HCF-50, HCF-51): ClassPackConfigRules.Keys holds value_checks; PackBlockKinds holds OpenRegulatedRecord =
///     "open_regulated_record" in All and BlockedMessage names it; OpenRegulatedRecordPackBlocker lives in Modules.Retention and is registered
///     ONCE in Hosting; no healthcare or hcf literal in core Modules.* (Modules.Healthcare and the Areas constant excepted).
/// </summary>
public sealed class Run13bRoundR3Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Frontend => Path.Combine(RepoRoot, "frontend");

    private static string File_ => HealthcarePackStructureOnlyTests.HealthcareFile;

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static JsonObject Root()
    {
        Assert.True(File.Exists(File_), $"the shipped healthcare content file exists: {File_}");
        return (JsonNode.Parse(File.ReadAllText(File_)) as JsonObject)!;
    }

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static JsonObject Item(JsonObject root, string key, string code, string codeKey = "code")
    {
        var hit = Items(root, key).FirstOrDefault(i => (string?)i[codeKey] == code);
        Assert.True(hit is not null, $"the healthcare file carries {key} item {code}: {string.Join(", ", Items(root, key).Select(i => (string?)i[codeKey]))}");
        return hit!;
    }

    private static string[] Strs(JsonNode? n) => n is JsonArray a ? [.. a.Select(x => (string?)x ?? string.Empty)] : [];

    private static string Sql(string name) => ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql", name + ".sql")) ?? string.Empty;

    private static string Strip(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    private static readonly (string Number, string Name)[] R3Migrations =
        [("261", "M261_ChecklistStepNoteRequiredOnRange"), ("262", "M262_RequestCategoryLifeSafety")];

    // ------------------------------------------------------------------------------------------- S1 migrations

    [Fact] // S1 / F1500 / HR30: M261 and M262 exist, each a [Migration("20261202000<n>_<name>")] class in Migrations.cs and a migrations.lock.json line
    public void Migrations_GivenR3Files_WhenLockAndMigrationsRead_ThenRegistered()
    {
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        var locked = doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name).ToList();
        foreach (var (n, name) in R3Migrations)
        {
            Assert.False(string.IsNullOrWhiteSpace(Sql(name)), $"S1: {name}.sql exists");
            Assert.Contains($"[Migration(\"20261202000{n}_{name}\")]", migrations, StringComparison.Ordinal);
            Assert.Matches(new Regex($@"class\s+{name}\s*:\s*SqlGroupMigration\s*\{{\s*protected\s+override\s+string\s+Group\s*=>\s*""M{n}"""), migrations);
            Assert.Contains($"Wrenchwell.Data.Migrations.Sql.{name}.sql", locked);
        }
    }

    [Fact] // S1 / HR30: additive only (no DROP TABLE or COLUMN, no TRUNCATE, no DELETE, no data UPDATE); no M29x/M3xx file and no M292/M293
    public void Sql_GivenR3Files_WhenScanned_ThenAdditiveOnlyAndNumbered()
    {
        var sql = Strip(string.Concat(R3Migrations.Select(m => Sql(m.Name))));
        Assert.False(string.IsNullOrWhiteSpace(sql), "S1: the R3 SQL exists");
        foreach (var bad in new[] { @"\bDROP\s+TABLE\b", @"\bDROP\s+COLUMN\b", @"\bTRUNCATE\b", @"GRANT[^;]*\bDELETE\b", @"\bDELETE\s+FROM\b", @"\bUPDATE\s+app\." })
            Assert.DoesNotMatch(new Regex(bad, RegexOptions.IgnoreCase), sql);
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        // Disclosed amendment (Run 16 Gate 4, F1877): the original pin banned any M29x/M3xx file (no later migration existed then); later runs add them
        // legitimately (Run 16 M290-M292), so the numbering rule is kept as: every later file is registered in Migrations.cs under its own number
        var registry = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs"));
        var unregistered = Directory.GetFiles(dir, "M29*.sql").Concat(Directory.GetFiles(dir, "M3*.sql")).Select(Path.GetFileNameWithoutExtension)
            .Where(n => !registry.Contains("_" + n + "\")]", StringComparison.Ordinal)).ToList();
        Assert.Empty(unregistered);
    }

    [Fact] // HCF-44 / SA-10 / M261: checklist_template_step.note_required_on_range boolean NOT NULL DEFAULT false
    public void M261_GivenSql_WhenRead_ThenNoteRequiredColumn()
    {
        var sql = Strip(Sql("M261_ChecklistStepNoteRequiredOnRange"));
        Assert.Matches(new Regex(@"checklist_template_step\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?note_required_on_range\s+boolean[^;]*(DEFAULT\s+false[^;]*NOT\s+NULL|NOT\s+NULL[^;]*DEFAULT\s+false)", RegexOptions.IgnoreCase), sql);
    }

    [Fact] // HCF-46 / M262: request_category gains sets_safety_flag (NOT NULL DEFAULT false), urgency_floor and pack_item_code (nullable) and a partial unique index on (org_id, pack_item_code)
    public void M262_GivenSql_WhenRead_ThenCategoryColumnsAndPartialIndex()
    {
        var sql = Strip(Sql("M262_RequestCategoryLifeSafety"));
        Assert.Matches(new Regex(@"ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?sets_safety_flag\s+boolean[^,;]*(DEFAULT\s+false[^,;]*NOT\s+NULL|NOT\s+NULL[^,;]*DEFAULT\s+false)", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?urgency_floor\s+text", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?pack_item_code\s+text", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"CREATE\s+UNIQUE\s+INDEX[^;]*request_category[^;]*\(\s*org_id\s*,\s*pack_item_code\s*\)[^;]*WHERE\s+pack_item_code\s+IS\s+NOT\s+NULL", RegexOptions.IgnoreCase), sql);
        Assert.Contains("request_category", sql, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- S2 content

    [Fact] // S2 / RC2 / F1502: pack and content version 1.0.2
    public void Content_GivenShippedFile_ThenVersion102()
    {
        var root = Root();
        // Run 13b R4 (disclosed amendment, RC2 / F1502): the file is cumulative and later rounds bump it, so R3 pins version 1.0.2 OR LATER
        Assert.True(Version.Parse((string?)root["pack"]?["version"] ?? "0.0.0") >= new Version(1, 0, 2), "pack version >= 1.0.2");
        Assert.True(Version.Parse((string?)root["content"]?["version"] ?? "0.0.0") >= new Version(1, 0, 2), "content version >= 1.0.2");
    }

    [Fact] // HCF-30 / HR18: class hcf_door with no required field, both flags protected, one value_checks item exactly as the contract; the two flag definitions are protected asset flags with a citation
    public void HCF30_GivenDoorClass_ThenProtectedFlagsAndValueCheck()
    {
        var root = Root();
        var cls = Item(root, "asset_classes", "hcf_door");
        var cfg = cls["pack_config"] as JsonObject;
        Assert.True(cfg is not null, "hcf_door has a pack_config");
        Assert.Empty(Strs(cfg!["required_fields"])); // a class with required fields refuses quick create (G4)
        Assert.Equal(new[] { "flag:hcf_door_corridor", "flag:hcf_door_flammable_room" }, Strs(cfg["protected_fields"]).Where(f => f.StartsWith("flag:", StringComparison.Ordinal)).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        var check = Assert.Single((cfg["value_checks"] as JsonArray ?? []).OfType<JsonObject>());
        Assert.Equal("prohibited_hardware", (string?)check["code"]);
        Assert.Equal("door_hardware_type", (string?)check["attribute"]);
        Assert.Equal("hcf.door.prohibited_hardware", (string?)check["rule_set"]);
        Assert.Equal(new[] { "hcf_door_corridor", "hcf_door_flammable_room" }, Strs(check["when_flags_any"]).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.Equal("Prohibited hardware recorded", (string?)check["finding_label"]);
        Assert.Equal("create_work_order", (string?)check["offer"]);
        foreach (var flag in new[] { "hcf_door_corridor", "hcf_door_flammable_room" })
        {
            var f = Item(root, "flag_definitions", flag);
            Assert.Equal("asset", (string?)f["applies_to"]);
            Assert.True((bool?)f["protected"] == true, flag + " is protected");
            Assert.False(string.IsNullOrWhiteSpace((string?)f["citation"]), flag + " carries a citation property");
        }
    }

    [Fact] // HCF-30 / HR18 / D2: the hardware list ships exactly roller_latch; the attribute is plain text and NOT protected (imports may set it); the prohibited rule set ships ["roller_latch"] with the CFR clause only in citation
    public void HCF30_GivenHardwareListAttributeAndRuleSet_ThenShapes()
    {
        var root = Root();
        var list = Item(root, "config_lists", "door_hardware_type");
        Assert.Equal("Door hardware type", (string?)list["name"]);
        var values = (list["values"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        Assert.Equal("roller_latch", (string?)Assert.Single(values)["code"]);
        Assert.Equal("Roller latch", (string?)values[0]["label"]);
        var attr = Item(root, "attribute_definitions", "door_hardware_type");
        Assert.True((bool?)attr["protected"] != true, "the hardware type is not protected (D2)");
        var set = Item(root, "ruleSets", "hcf.door.prohibited_hardware", "name");
        var value = (set["values"] as JsonArray ?? []).OfType<JsonObject>().SingleOrDefault(v => (string?)v["key"] == "values");
        Assert.True(value is not null, "the rule set has the key values: " + set.ToJsonString());
        Assert.Equal("[\"roller_latch\"]", value!["value"]?.ToJsonString());
        Assert.Contains("482.41(b)(1)(ii)", (string?)set["citation"] ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // HCF-31 / HR19: hcf.door_round (inspection) has the five steps by code, the two checks required with on_fail follow_up, the definition text step empty; no PM, route or interval ships
    public void HCF31_GivenDoorRound_ThenStepsAndNoFrequency()
    {
        var root = Root();
        var t = Item(root, "checklist_templates", "hcf.door_round");
        Assert.Equal("inspection", (string?)t["kind"]);
        var steps = (t["steps"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        Assert.Equal(new[] { "positive_latching_hardware_present", "no_roller_latch", "photo", "note", "licensee_definition" }, steps.Select(s => (string?)s["code"]).ToArray());
        Assert.Equal(new[] { "check", "check", "photo", "text", "text" }, steps.Select(s => (string?)s["step_type"] ?? "check").ToArray());
        Assert.All(steps.Take(2), s => Assert.True((bool?)s["required"] != false && (string?)s["on_fail"] == "follow_up", "a door item is required with on_fail follow_up: " + s.ToJsonString()));
        Assert.All(steps.Skip(2), s => Assert.True((bool?)s["required"] == false, "photo, note and definition are optional: " + s.ToJsonString()));
        Assert.Contains("Your definition of positive latching", (string?)steps[4]["label"] ?? string.Empty, StringComparison.Ordinal);
        Assert.True(steps[4]["help_text"] is null && steps[4]["default"] is null, "the definition is never pre-filled");
        Assert.Null(root["content"]?["pm_definitions"]);
        Assert.DoesNotMatch(new Regex(@"""(interval|frequency|route|stops)\w*""\s*:", RegexOptions.IgnoreCase), t.ToJsonString());
    }

    [Fact] // HCF-31-AC3 (negative control): a planted pm_definitions item with an interval in a healthcare-shaped tree fails the structure scan
    public void HCF31_AC3_GivenPlantedPm_WhenScanned_ThenFails()
    {
        using var planted = JsonDocument.Parse("""
            { "pack": { "code": "qa_door" }, "content": { "starterLabel": "starter, review by your life-safety officer",
              "pm_definitions": [ { "code": "qa_door_round", "interval_value": 3, "interval_unit": "month" } ] } }
            """);
        var hits = HealthcarePackStructureOnlyTests.Scan("planted.pack.json", planted.RootElement);
        Assert.Contains(hits, h => h.Contains("pm_definitions is shipped", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("names a frequency", StringComparison.Ordinal));
    }

    [Fact] // HCF-43 / HCF-44 / HR20 / HCF-43-AC3: the environment round ships one number step with the limit key, the action and the note flag; NO min, max, unit or limit value ships anywhere in the file; the location flag applies to locations
    public void HCF43_GivenEnvironmentRound_ThenKeysAndNothingNumeric()
    {
        var root = Root();
        var t = Item(root, "checklist_templates", "hcf.controlled_environment_round");
        var step = Assert.Single((t["steps"] as JsonArray ?? []).OfType<JsonObject>());
        Assert.Equal("number", (string?)step["step_type"]);
        Assert.Equal("hcf_environment_reading", (string?)step["limit_key"]);
        Assert.Equal("follow_up_and_notify", (string?)step["on_out_of_range"]);
        Assert.True((bool?)step["note_required_on_range"] == true);
        foreach (var k in new[] { "min", "max", "min_value", "max_value", "unit", "unit_code" }) Assert.Null(step[k]);
        var text = File.ReadAllText(File_);
        Assert.DoesNotMatch(new Regex(@"""(min_value|max_value|minValue|maxValue)""\s*:\s*-?\d"), text);
        Assert.Empty(Items(root, "limit_sets"));
        Assert.Equal("location", (string?)Item(root, "flag_definitions", "hcf_controlled_environment")["applies_to"]);
    }

    [Fact] // HCF-32 / HCF-47: the door exceptions report (source pack_door_exceptions) and its tile exist; the interval setting is protected with no default
    public void HCF32_GivenReportTileAndSetting_ThenShapes()
    {
        var root = Root();
        Assert.Equal("pack_door_exceptions", (string?)Item(root, "report_definitions", "hcf.door_exceptions")["source"]);
        Assert.NotNull(Item(root, "dashboard_tiles", "hcf.door_exceptions_count"));
        var s = Item(root, "pack_settings", "hcf.door.check_interval_days", "key");
        Assert.True((bool?)s["protected"] == true, "the interval is protected (second administrator)");
        Assert.True(s["default"] is null || s["default"]!.ToJsonString() is "null" or "\"\"", "no interval number ships: " + s["default"]?.ToJsonString());
    }

    [Fact] // HCF-46 / HR21: request_categories ships hcf.life_safety_concern with the safety flag, the urgent floor and no fields; the named-role setting ships with no default
    public void HCF46_GivenRequestCategory_ThenShapes()
    {
        var root = Root();
        var c = Item(root, "request_categories", "hcf.life_safety_concern");
        Assert.Equal("Life-safety concern", (string?)c["name"]);
        Assert.True((bool?)c["sets_safety_flag"] == true);
        Assert.Equal("urgent", (string?)c["urgency_floor"]);
        Assert.Empty((c["fields"] as JsonArray ?? []));
        var s = Item(root, "pack_settings", "hcf.life_safety_request.notify_roles", "key");
        Assert.True(s["default"] is null || s["default"]!.ToJsonString() is "null" or "[]" or "\"\"", "no role is named by the pack: " + s["default"]?.ToJsonString());
        Assert.DoesNotContain("sms", root["content"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // HCF-50 / HR17 / RC7: every life-safety class (children of the group) carries retire_guards and return_with_overdue (no block flags, reason 10..1000); the life-safety flag's class_config_fallback carries the same two blocks
    public void HCF50_GivenLifeSafetyClassesAndFallback_ThenGuards()
    {
        var root = Root();
        static void Guards(JsonObject cfg, string what)
        {
            Assert.Equal(new[] { "open_out_of_service", "open_regulated_clock", "open_regulated_pm_cycle" }, Strs(cfg["retire_guards"]).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            var r = cfg["return_with_overdue"] as JsonObject;
            Assert.True(r is not null, what + " carries return_with_overdue");
            Assert.Empty(Strs(r!["block_flags"]));
            Assert.Equal(10, (int?)r["reason_min"]);
            Assert.Equal(1000, (int?)r["reason_max"]);
            Assert.False(string.IsNullOrWhiteSpace((string?)r["notice"]), what + " names its notice");
        }

        var children = Items(root, "asset_classes").Where(c => (string?)c["parent"] == "hcf_life_safety_equipment").ToList();
        Assert.True(children.Count >= 6, "the six life-safety children");
        foreach (var c in children) Guards((c["pack_config"] as JsonObject)!, (string)c["code"]!);
        var fallback = Item(root, "flag_definitions", "healthcare.life_safety")["class_config_fallback"] as JsonObject;
        Assert.True(fallback is not null, "the life-safety flag carries class_config_fallback");
        Guards(fallback!, "the life-safety flag fallback");
    }

    [Fact] // HCF-50-AC4 / spec 4.9 (d): no healthcare clock template names a pause event (an impairment or fire watch clock never pauses on an asset event)
    public void HCF50_GivenClockTemplates_ThenNoPauseEvent()
    {
        var root = Root();
        Assert.NotEmpty(Items(root, "clock_templates"));
        foreach (var c in Items(root, "clock_templates"))
            Assert.DoesNotMatch(new Regex(@"""pause_(event_code|on|event)""", RegexOptions.IgnoreCase), c.ToJsonString());
    }

    [Fact] // HCF-51 / HR16 / F1519: hcf_impairment is marked blocks_switch_off true; a non-regulated type is not; the impairment clock template is regulated (the clock blocker covers it)
    public void HCF51_GivenRecordTypes_ThenBlocksSwitchOff()
    {
        var root = Root();
        Assert.True((bool?)Item(root, "record_types", "hcf_impairment")["blocks_switch_off"] == true, "hcf_impairment blocks switch-off");
        Assert.True((bool?)Item(root, "record_types", "hcf_impairment_prompt_dismissal")["blocks_switch_off"] != true, "the dismissal does not block");
        Assert.True((bool?)Item(root, "clock_templates", "healthcare.impairment_limit")["regulated"] == true);
    }

    // ------------------------------------------------------------------------------------------- S3 wording (HCF-47)

    private static readonly string[] Verdicts = ["compliant", "complies", "compliance status", "passed survey", "accredited", "surveyor ready"];

    private static readonly Regex LabelScore = new(@"%|\bscore\b|\brating\b", RegexOptions.IgnoreCase);

    /// <summary>The verdict findings of one text (whole words, case-insensitive, no negation exception).</summary>
    public static List<string> VerdictHits(string where, string text) =>
        [.. Verdicts.Where(v => Regex.IsMatch(text, $@"\b{Regex.Escape(v)}\b", RegexOptions.IgnoreCase)).Select(v => $"{where}: \"{v}\"")];

    private static IEnumerable<(string Path, string Text, string? Property)> Strings(JsonNode? n, string path = "", string? property = null)
    {
        switch (n)
        {
            case JsonObject o:
                foreach (var p in o) foreach (var x in Strings(p.Value, path + "." + p.Key, p.Key)) yield return x;
                break;
            case JsonArray a:
                var i = 0;
                foreach (var e in a) foreach (var x in Strings(e, $"{path}[{i++}]", property)) yield return x;
                break;
            case JsonValue v when v.TryGetValue<string>(out var s):
                yield return (path, s, property);
                break;
        }
    }

    private static string StringsFile => Path.Combine(Frontend, "src", "app", "core", "strings", "healthcare.ts");

    private static string StripTsComments(string ts) => Regex.Replace(ts, @"//[^\n]*|/\*[\s\S]*?\*/", string.Empty);

    [Fact] // HCF-47-AC1: no verdict word in any healthcare pack string outside citation, the features/healthcare tree, the strings file or the Healthcare module's string literals
    public void HCF47_AC1_GivenShippedSurfaces_WhenScanned_ThenNoVerdictWord()
    {
        var hits = new List<string>();
        foreach (var (path, text, property) in Strings(Root())) if (property != "citation") hits.AddRange(VerdictHits("healthcare.pack.json" + path, text));
        var feature = Path.Combine(Frontend, "src", "app", "features", "healthcare");
        Assert.True(Directory.Exists(feature), "features/healthcare exists");
        foreach (var f in Directory.GetFiles(feature, "*.*", SearchOption.AllDirectories).Where(f => (f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".html", StringComparison.Ordinal)) && !f.EndsWith(".spec.ts", StringComparison.Ordinal)))
            hits.AddRange(VerdictHits(Path.GetFileName(f), StripTsComments(File.ReadAllText(f))));
        Assert.True(File.Exists(StringsFile), "core/strings/healthcare.ts exists");
        hits.AddRange(VerdictHits("healthcare.ts", StripTsComments(File.ReadAllText(StringsFile))));
        foreach (var dir in new[] { "Wrenchwell.Modules.Healthcare", "Wrenchwell.Modules.Healthcare.Contracts" }.Select(d => Path.Combine(Src, d)).Where(Directory.Exists))
        {
            foreach (var f in Run14RoundR1Tests.Files(dir, "*.cs"))
                foreach (Match m in Regex.Matches(Run14RoundR1Tests.StripComments(File.ReadAllText(f)), "\"(?:[^\"\\\\\\n]|\\\\.)*\""))
                    hits.AddRange(VerdictHits(Path.GetFileName(f), m.Value));
        }

        Assert.True(hits.Count == 0, "HCF-47: verdict words found:\n" + string.Join("\n", hits));
    }

    [Fact] // HCF-47-AC2 (the scan bites): "All doors compliant" and "Compliance status: 92%" planted in a report label and a tile label both fail the scans
    public void HCF47_AC2_GivenPlantedControls_WhenScanned_ThenBothFail()
    {
        Assert.NotEmpty(VerdictHits("planted", "All doors compliant"));
        Assert.NotEmpty(VerdictHits("planted", "Compliance status: 92%"));
        Assert.Matches(LabelScore, "Compliance status: 92%");
        Assert.NotEmpty(VerdictHits("planted", "The east wing is SURVEYOR READY"));
        Assert.NotEmpty(VerdictHits("planted", "Not compliant yet")); // no negation exception (HR27)
        Assert.Empty(VerdictHits("planted", "Records on file, overdue items and limits passed"));
    }

    [Fact] // HCF-47 / HR27: no report column label or tile label carries %, score or rating
    public void HCF47_GivenReportAndTileLabels_ThenNoScore()
    {
        var root = Root();
        var labels = Items(root, "report_definitions").SelectMany(r => new[] { (string?)r["name"] }.Concat((r["columns"] as JsonArray ?? []).OfType<JsonObject>().Select(c => (string?)c["label"])))
            .Concat(Items(root, "dashboard_tiles").Select(t => (string?)t["label"])).OfType<string>().ToList();
        Assert.NotEmpty(labels);
        Assert.All(labels, l => Assert.DoesNotMatch(LabelScore, l));
    }

    [Fact] // HCF-47-AC3: every report name and tile label of the Healthcare pack contains the tag of core/strings/healthcare.ts (HEALTHCARE_NOTICE_TAG = "(see applicability notice)"); a definition without it fails (control)
    public void HCF47_AC3_GivenTitles_ThenCarryTheSharedTag()
    {
        var ts = File.Exists(StringsFile) ? File.ReadAllText(StringsFile) : string.Empty;
        var m = Regex.Match(ts, @"export\s+const\s+HEALTHCARE_NOTICE_TAG\s*=\s*'([^']+)'");
        Assert.True(m.Success, "core/strings/healthcare.ts exports HEALTHCARE_NOTICE_TAG");
        var tag = m.Groups[1].Value;
        Assert.Equal("(see applicability notice)", tag);
        var root = Root();
        var titles = Items(root, "report_definitions").Select(r => ((string?)r["code"], (string?)r["name"])).Concat(Items(root, "dashboard_tiles").Select(t => ((string?)t["code"], (string?)t["label"]))).ToList();
        Assert.True(titles.Count >= 8, "the report definitions and tiles of the file");
        var missing = titles.Where(t => !(t.Item2 ?? string.Empty).Contains(tag, StringComparison.Ordinal)).Select(t => t.Item1).ToList();
        Assert.True(missing.Count == 0, "titles without the notice tag: " + string.Join(", ", missing));
        Assert.DoesNotContain(tag, "Door exceptions", StringComparison.Ordinal); // control: a name without the tag is caught by the same test
    }

    // ------------------------------------------------------------------------------------------- S4 patient data (HR29)

    private static readonly Regex PatientCode = new(@"patient|mrn|medical_record|(^|[_.])dob([_.]|$)|birth|(^|[_.])ssn([_.]|$)|diagnos|insurance", RegexOptions.IgnoreCase);

    private static readonly Regex IdentifierWord = new(@"\bmrn\b|\bdob\b|\bssn\b|medical record number|date of birth|social security", RegexOptions.IgnoreCase);

    private static readonly string[] CodeKeys = ["code", "record_type_code", "key", "field", "attribute", "limit_key", "name"];

    /// <summary>The patient-data findings of a healthcare-shaped tree: codes (and property names) with a patient key, prose with an identifier word.</summary>
    public static List<string> PatientHits(string file, JsonNode? root)
    {
        var hits = new List<string>();
        void Walk(JsonNode? n, string path)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var p in o)
                    {
                        if (PatientCode.IsMatch(p.Key)) hits.Add($"{file}{path}.{p.Key} is a patient-data key");
                        if (p.Value is JsonValue v && v.TryGetValue<string>(out var s))
                        {
                            var isCode = CodeKeys.Contains(p.Key) && !s.Contains(' ', StringComparison.Ordinal);
                            if (isCode && PatientCode.IsMatch(s)) hits.Add($"{file}{path}.{p.Key} = {s} is a patient-data code");
                            if (p.Key != "citation" && IdentifierWord.IsMatch(s)) hits.Add($"{file}{path}.{p.Key} names a patient identifier: {s}");
                        }
                        else Walk(p.Value, $"{path}.{p.Key}");
                    }

                    break;
                case JsonArray a:
                    var i = 0;
                    foreach (var e in a) Walk(e, $"{path}[{i++}]");
                    break;
            }
        }

        Walk(root, string.Empty);
        return hits;
    }

    [Fact] // HCF-47-AC4: the real content passes the patient-data scan; the strings file, the feature tree and the demo data carry no patient identifier word; the planted field patient_mrn fails
    public void HCF47_AC4_GivenContentAndPlanted_WhenScanned_ThenRealPassesPlantedFails()
    {
        var real = PatientHits("healthcare.pack.json", Root());
        Assert.True(real.Count == 0, "patient data in the healthcare content:\n" + string.Join("\n", real));
        var prose = new List<string>();
        var feature = Path.Combine(Frontend, "src", "app", "features", "healthcare");
        var files = (Directory.Exists(feature) ? Directory.GetFiles(feature, "*.*", SearchOption.AllDirectories) : Array.Empty<string>()).Append(StringsFile)
            .Concat(new[] { Path.Combine(Frontend, "e2e", "run13b-walkthrough.spec.ts"), Path.Combine(RepoRoot, "docs", "demo", "healthcare-demo-ledger.json") }).Where(File.Exists);
        foreach (var f in files) if (IdentifierWord.IsMatch(StripTsComments(File.ReadAllText(f)))) prose.Add(Path.GetFileName(f));
        Assert.True(prose.Count == 0, "a patient identifier word in: " + string.Join(", ", prose));

        var planted = JsonNode.Parse("""{ "content": { "record_layouts": [ { "record_type_code": "qa_note", "fields": [ { "code": "patient_mrn", "label": "Patient MRN" } ] } ] } }""");
        var hits = PatientHits("planted.pack.json", planted);
        Assert.Contains(hits, h => h.Contains("patient_mrn is a patient-data code", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("names a patient identifier", StringComparison.Ordinal));
        Assert.Empty(PatientHits("planted.pack.json", JsonNode.Parse("""{ "content": { "notices": [ { "topic": "Protection of patients", "citation": "42 CFR 482.41" } ] } }""")));
    }

    // ------------------------------------------------------------------------------------------- S5 AI and rules (HCF-48, HCF-49)

    [Fact] // HCF-48-AC2: every regulated Healthcare record type has a layout and every one of its layouts carries ai_draft false
    public void HCF48_AC2_GivenRegulatedTypes_ThenAiDraftFalse()
    {
        var root = Root();
        var regulated = Items(root, "record_types").Where(t => (bool?)t["regulated"] == true).Select(t => (string)t["code"]!).ToList();
        Assert.True(regulated.Count >= 4, "the regulated Healthcare types");
        foreach (var type in regulated)
        {
            var layouts = Items(root, "record_layouts").Where(l => (string?)l["record_type_code"] == type).ToList();
            Assert.True(layouts.Count > 0, $"a layout of {type} ships");
            Assert.All(layouts, l => Assert.True(l["ai_draft"] is JsonValue v && v.TryGetValue<bool>(out var b) && !b, $"HCF-48-AC2: {type} carries ai_draft false"));
        }
    }

    [Fact] // HCF-48-AC2 (negative): the features/healthcare tree has no AI draft or suggest control; no AI registration names healthcare or an hcf code
    public void HCF48_AC2_GivenFrontendAndCode_ThenNoAiDraft()
    {
        var dir = Path.Combine(Frontend, "src", "app", "features", "healthcare");
        Assert.True(Directory.Exists(dir), "features/healthcare exists");
        var hits = Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"(?i)(ai[-_ ]?draft(?!\s*:\s*false)|draft with ai|ai[-_ ]?suggest|closeout assistant)").Select(m => $"{Path.GetFileName(f)}: {m.Value}"))
            .ToList();
        Assert.Empty(hits);
        var code = Run14RoundR1Tests.StripComments(string.Join("\n", Run14RoundR1Tests.Files(Src, "*.cs").Select(File.ReadAllText)));
        Assert.DoesNotMatch(new Regex(@"(?i)(IAiTool|AiToolRegistration|AiFeature)\b[\s\S]{0,300}(healthcare|hcf_)"), code);
    }

    [Fact] // HCF-48 design (3) / spec 4.8: NeverSettable names the Healthcare flags, the impairment values and the limit fields; every protected field of a Healthcare class and every derived field of a regulated layout is never settable or absent from the settable_fields allow-list
    public void HCF48_GivenNeverSettable_ThenHealthcareNamesAndAllowListPriorityOnly()
    {
        var model = ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Automation", "AutomationModel.cs")) ?? string.Empty;
        var block = Regex.Match(model, @"NeverSettable\s*=\s*new[\s\S]*?\};").Value;
        Assert.False(string.IsNullOrEmpty(block), "the NeverSettable list is found");
        string[] names = ["healthcare.life_safety", "hcf_door_corridor", "hcf_door_flammable_room", "start_at", "restored_at", "elapsed_seconds", "over_limit", "limit_hours_applied",
            "internal_limit_hours", "response_value"];
        var missing = names.Where(n => !block.Contains($"\"{n}\"", StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, "NeverSettable lacks: " + string.Join(", ", missing));

        var seed = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")) ?? string.Empty;
        var settable = Regex.Matches(seed, "\"settable_fields\"\\s*,\\s*\"json\"\\s*:\\s*\\[([^\\]]*)\\]").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(settable);
        var allowed = settable.SelectMany(s => Regex.Matches(s, "\"([^\"]+)\"").Select(m => m.Groups[1].Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var root = Root();
        var protectedFields = Items(root, "asset_classes").SelectMany(c => Strs(c["pack_config"]?["protected_fields"])).Select(f => f.Contains(':', StringComparison.Ordinal) ? f[(f.IndexOf(':') + 1)..] : f);
        var regulatedLayouts = Items(root, "record_layouts").Where(l => Items(root, "record_types").Any(t => (string?)t["code"] == (string?)l["record_type_code"] && (bool?)t["regulated"] == true));
        var layoutFields = regulatedLayouts.SelectMany(l => (l["fields"] as JsonArray ?? []).OfType<JsonObject>().Select(f => (string?)f["code"] ?? string.Empty));
        var bad = protectedFields.Concat(layoutFields).Where(f => allowed.Contains(f) && !block.Contains($"\"{f}\"", StringComparison.Ordinal)).Distinct().ToList();
        Assert.True(bad.Count == 0, "a Healthcare regulated field is rule-settable: " + string.Join(", ", bad));
        Assert.Equal(new[] { "priority" }, allowed.ToArray());
    }

    [Fact] // HCF-49-AC3: the rule action kinds are exactly notify, assign, set_field, create_work_order (a fifth kind fails this pin)
    public void HCF49_AC3_GivenActionKinds_ThenClosedFour()
    {
        var text = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "Run4Automation.cs")) ?? string.Empty;
        var m = Regex.Match(text, @"ActionKinds\s*=\s*\[([^\]]*)\]");
        Assert.True(m.Success, "ActionKinds is found");
        Assert.Equal(new[] { "ActionNotify", "ActionAssign", "ActionSetField", "ActionCreateWorkOrder" }, m.Groups[1].Value.Split(',').Select(s => s.Trim()).ToArray());
        foreach (var (name, value) in new[] { ("ActionNotify", "notify"), ("ActionAssign", "assign"), ("ActionSetField", "set_field"), ("ActionCreateWorkOrder", "create_work_order") })
            Assert.Matches(new Regex($@"const\s+string\s+{name}\s*=\s*""{value}"""), text);
    }

    // ------------------------------------------------------------------------------------------- S6 seams (HCF-30, HCF-50, HCF-51)

    [Fact] // HCF-30 / spec 2.3: ClassPackConfigRules.Keys holds value_checks (the loader validates attribute, rule set, flags of the same pack and offer)
    public void HCF30_GivenAllowedKeys_ThenValueChecks()
    {
        var text = ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Assets.Contracts", "ClassPackConfigContracts.cs")) ?? string.Empty;
        var keys = Regex.Match(text, @"public\s+static\s+readonly\s+string\[\]\s+Keys\s*=\s*\[([\s\S]*?)\];").Groups[1].Value;
        Assert.Contains("\"value_checks\"", keys, StringComparison.Ordinal);
    }

    [Fact] // HCF-51 / F1519: PackBlockKinds.OpenRegulatedRecord = "open_regulated_record" is in All; BlockedMessage names open regulated records
    public void HCF51_GivenBlockKinds_ThenOpenRegulatedRecord()
    {
        var contracts = ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Config.Contracts", "ConfigR7Contracts.cs")) ?? string.Empty;
        Assert.Matches(new Regex(@"const\s+string\s+OpenRegulatedRecord\s*=\s*""open_regulated_record"""), contracts);
        Assert.Matches(new Regex(@"All\s*=\s*\[[^\]]*OpenRegulatedRecord[^\]]*\]"), contracts);
        var svc = ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Config", "PackSwitchService.cs")) ?? string.Empty;
        Assert.Contains("open regulated record", svc, StringComparison.Ordinal);
    }

    [Fact] // HCF-51-AC4 / spec 4.10: OpenRegulatedRecordPackBlocker is an IPackSwitchBlocker in Modules.Retention, registered exactly once in Hosting, reading the content key blocks_switch_off (no pack literal)
    public void HCF51_GivenBlocker_ThenInRetentionRegisteredOnce()
    {
        var retention = string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Modules.Retention"), "*.cs").Select(File.ReadAllText));
        Assert.Matches(new Regex(@"class\s+OpenRegulatedRecordPackBlocker\b[^{]*IPackSwitchBlocker"), retention);
        Assert.Contains("blocks_switch_off", retention, StringComparison.Ordinal);
        var hosting = Run14RoundR1Tests.StripComments(string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Hosting"), "*.cs").Select(File.ReadAllText)));
        Assert.Single(Regex.Matches(hosting, @"AddScoped<IPackSwitchBlocker,\s*[\w.]*OpenRegulatedRecordPackBlocker>"));
    }

    [Fact] // HCF-30 / HCF-50 / spec 9 (Run 13 W6 analog): no "healthcare", "hcf_" or "hcf." string literal in core backend/src/Wrenchwell.Modules.* C# (comments excluded; Modules.Healthcare and the Areas constant excepted)
    public void W6_GivenCoreModules_WhenScanned_ThenNoHealthcareLiteral()
    {
        var bad = new List<string>();
        foreach (var dir in Directory.GetDirectories(Src, "Wrenchwell.Modules.*").Where(d => !Path.GetFileName(d).StartsWith("Wrenchwell.Modules.Healthcare", StringComparison.Ordinal)))
        {
            foreach (var f in Run14RoundR1Tests.Files(dir, "*.cs"))
            {
                var code = Run14RoundR1Tests.StripComments(File.ReadAllText(f));
                // QA alignment (R3, disclosed, coordinator ruling; the Run 14 R7 precedent): the NeverSettable block of AutomationModel.cs must name the
                // Healthcare fields literally (the HCF-48 NeverSettable test), so its lines are excepted like the Areas constant
                var never = Path.GetFileName(f) == "AutomationModel.cs" ? Regex.Match(code, @"NeverSettable\s*=\s*new[\s\S]*?\};") : Match.Empty;
                var nStart = never.Success ? code[..never.Index].Count(ch => ch == '\n') : -1;
                var nEnd = never.Success ? code[..(never.Index + never.Length)].Count(ch => ch == '\n') : -1;
                var lines = code.Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    var l = lines[i];
                    if (i >= nStart && i <= nEnd) continue;
                    if (!Regex.IsMatch(l, @"""(healthcare|hcf[_.])", RegexOptions.IgnoreCase)) continue;
                    if (Regex.IsMatch(l, @"const\s+string\s+Healthcare\s*=\s*""healthcare""") && Path.GetFileName(f) == "AccessContracts.cs") continue;
                    bad.Add($"{Path.GetRelativePath(Src, f)}:{i + 1}");
                }
            }
        }

        Assert.True(bad.Count == 0, "a Healthcare literal in core code: " + string.Join(", ", bad));
        // positive control: the seams R3 adds exist in core code (red until built)
        var assets = string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Modules.Assets"), "*.cs").Select(File.ReadAllText));
        Assert.Contains("value_checks", assets, StringComparison.Ordinal);
        Assert.Contains("class_config_fallback", assets, StringComparison.Ordinal);
    }

    [Fact] // HCF-50 / spec 4.9 (c): the overdue regulated reader has the list_open option read from the record type's clock governance
    public void HCF50_GivenOverdueReader_ThenListOpenOption()
    {
        var text = ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Scheduling", "OverdueRegulatedReader.cs")) ?? string.Empty;
        Assert.Contains("list_open", text, StringComparison.Ordinal);
    }
}
