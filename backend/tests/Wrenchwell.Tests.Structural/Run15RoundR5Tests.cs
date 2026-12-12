using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 15 R5 (QA, red first): structural checks of Pack D Food round R5 (FDA-01 to FDA-11; Functional Spec PackD R5 sections 3, 4.9, 7, 11; rc_R5;
/// Addendum PD22, PD24, PD25; Developer forks F1601, F1607, F1609, F1610, F1612, F1613, F1615, F1625). Missing files make a test FAIL with a
/// message, never throw unhandled. QA decisions (each lives here once; the Developer honours them or raises them):
/// T1. Content (F1607): ONE file Wrenchwell.Packs.Content/food/food.pack.json, pack code food, version read from the file (1.0.0 at R5); the
///     content keys and item codes of spec 3.1 and 3.5 are pinned; no pm_definitions, no dashboard tiles, no property naming an interval, a hard
///     maximum, a frequency or a tolerance; every string at most 400 characters; every list item cited; the starter label on starter objects;
///     attach_flags, notify_roles, audience roles and part_checks codes resolve inside the file.
/// T2. Wording (FDA-04, PD24, F1615): ONE data file Food/banned-words.json owned by counsel review (this project folder); whole words,
///     case-insensitive, no negation exception; scope: the food file outside citation (report titles, column labels, notification texts, notice
///     statements, every string), frontend features/food (*.ts, *.html; specs excluded), core/strings/food.ts and the string literals of
///     Wrenchwell.Modules.Food*. Planted controls prove the scan bites.
/// T3. Part 117 tripwire (F1613): (?&lt;![\d.$])117\.\d+ outside a property named citation; the shipped food file passes, the other packs' files never
///     match (inside citation or not); planted controls.
/// T4. Seams: no "food" / "food." / "food_" string literal in core Wrenchwell.Modules.* C# (Modules.Food excepted; the Run 9 part attribute
///     food_grade and the Areas.Food constant excepted; F1625: the skip notice type is pack data); AppliedKeys gains checklist_templates and
///     flag_definitions (PD25); Areas.Food = "food" with the seed verbs view, create, reclassify (F1609); the three pack_food_* sources are
///     registered (F1612); IAssetFlagObserver lives in Assets.Contracts; the M300/M301 columns exist in a migration.
/// T5. Frontend (spec 4.9): the Food menu literal (route '/food', packCode 'food') and the lazy route group features/food.
/// </summary>
public sealed class Run15RoundR5Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Frontend => Path.Combine(RepoRoot, "frontend");

    private static string ContentRoot => Path.Combine(Src, "Wrenchwell.Packs.Content");

    public static string FoodFile => Path.Combine(ContentRoot, "food", "food.pack.json");

    private static string BannedWordsFile => Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "Food", "banned-words.json");

    private static string FeatureDir => Path.Combine(Frontend, "src", "app", "features", "food");

    private static string StringsFile => Path.Combine(Frontend, "src", "app", "core", "strings", "food.ts");

    private static JsonObject Root()
    {
        Assert.True(File.Exists(FoodFile), $"FDA-02 (F1607): the shipped food content file exists: {FoodFile}");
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

    private static string[] Strs(JsonNode? n) => n is JsonArray a ? [.. a.Select(x => (string?)x ?? string.Empty)] : [];

    private static JsonObject[] Steps(JsonObject template) => template["steps"] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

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

    private static string StripTsComments(string ts) => Regex.Replace(ts, @"//[^\n]*|/\*[\s\S]*?\*/", string.Empty);

    // ------------------------------------------------------------------------------------------- T1 content

    [Fact] // FDA-02-AC1 / spec 3.1 (F1607): the header: pack code food, the content version read from the file, the citation, effectiveFrom, contentStatus unverified with a reason, strictCitations true, the food starter label
    public void FDA02_AC1_GivenShippedFile_ThenHeaderPinned()
    {
        var root = Root();
        Assert.Equal("food", (string?)root["pack"]?["code"]);
        var content = Content(root);
        Assert.Matches(new Regex(@"^1\.0\.\d+$"), (string?)content["version"] ?? string.Empty);
        Assert.Equal((string?)root["pack"]?["version"], (string?)content["version"]);
        Assert.Contains("21 CFR 117", (string?)content["citation"] ?? string.Empty, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace((string?)content["effectiveFrom"]), "effectiveFrom");
        Assert.Equal("unverified", (string?)content["contentStatus"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)content["unverifiedReason"]), "unverifiedReason (the sections not read)");
        Assert.True((bool?)content["strictCitations"] == true, "strictCitations true");
        Assert.Equal("starter, review by your food safety person", (string?)content["starterLabel"]);
    }

    [Fact] // FDA-05 / FDA-06 / spec 3.1 (PD22): three asset flags in ONE exclusive group food_contact_class, each protected, family food, reason_required true, cited; no fourth value
    public void FDA05_GivenFlags_ThenThreeExclusiveProtectedWithReason()
    {
        var root = Root();
        Assert.Contains(Items(root, "flag_exclusive_groups"), g => (string?)g["code"] == "food_contact_class");
        var codes = new[] { "food.food_contact_surface", "food.food_area_no_contact", "food.not_food_area" };
        // Run 15 R7 (disclosed amendment, F1700): R7 adds a fourth food flag food.supports_preventive_control (spec 3.1); it is protected,
        // reason-required and family food but outside the exclusive group, so the three food-contact flags stay the only exclusive values
        var allCodes = codes.Append("food.supports_preventive_control").ToArray();
        Assert.Equal(allCodes.Order(StringComparer.Ordinal), Items(root, "flag_definitions").Select(f => (string)f["code"]!).Order(StringComparer.Ordinal));
        Assert.Equal(codes.Order(StringComparer.Ordinal), Items(root, "flag_definitions").Where(f => (string?)f["exclusive_group"] == "food_contact_class").Select(f => (string)f["code"]!).Order(StringComparer.Ordinal));
        var spc = Item(root, "flag_definitions", "food.supports_preventive_control");
        Assert.Equal("asset", (string?)spc["applies_to"]);
        Assert.True((bool?)spc["protected"] == true, "food.supports_preventive_control protected");
        Assert.True((bool?)spc["reason_required"] == true, "food.supports_preventive_control reason_required");
        Assert.Equal("food", (string?)spc["family"]);
        Assert.Null(spc["exclusive_group"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)spc["citation"]), "food.supports_preventive_control cited");
        foreach (var code in codes)
        {
            var f = Item(root, "flag_definitions", code);
            Assert.Equal("asset", (string?)f["applies_to"]);
            Assert.True((bool?)f["protected"] == true, code + " protected");
            Assert.True((bool?)f["reason_required"] == true, code + " reason_required");
            Assert.Equal("food", (string?)f["family"]);
            Assert.Equal("food_contact_class", (string?)f["exclusive_group"]);
            Assert.False(string.IsNullOrWhiteSpace((string?)f["citation"]), code + " cited");
            Assert.False(string.IsNullOrWhiteSpace((string?)f["label"]), code + " labelled in words");
        }
    }

    [Fact] // FDA-06 / FDA-07 / FDA-10 / FDA-11 / F1610: role templates food_safety and food_record_reviewer grant no permission; the four notification types name the audience food_safety and no SMS channel
    public void FDA06_GivenRoleTemplatesAndNotificationTypes_ThenFoodSafetyAudience()
    {
        var root = Root();
        foreach (var code in new[] { "food_safety", "food_record_reviewer" }) Item(root, "role_templates", code);
        Assert.Empty(Item(root, "role_templates", "food_safety")["grants"] as JsonArray ?? []);
        foreach (var code in new[] { "food_flag_changed_open_work", "food_step_skipped", "food_part_warning", "food_broken_part" })
        {
            var t = Item(root, "notification_types", code);
            Assert.Contains("food_safety", (string?)t["audience_role"] ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("sms", t.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // FDA-07 / FDA-09 / FDA-11 / spec 3.5: the two starter shells: the hygiene review (no auto attach, five steps, 1 to 4 skippable with notify_on_skip and notify_roles food_safety); the lubricant and removed parts list (attach_flags of the two contact flags; step 1 pick_list required, not skippable, "None used" first of three choices; step 4 ONE signature step "accounted for", skippable, notify_on_skip)
    public void FDA07_GivenChecklistShells_ThenStepsAsSpecified()
    {
        var root = Root();
        var hygiene = Item(root, "checklist_templates", "food.hygiene_design_review");
        Assert.True((bool?)hygiene["starter"] == true && (bool?)hygiene["empty_allowed"] == true, "the hygiene review is an empty_allowed starter");
        Assert.Null(hygiene["attach_flags"]);
        Assert.True((bool?)hygiene["auto_attach"] != true, "no attach rule shipped (Q3)");
        var hs = Steps(hygiene);
        Assert.Equal(5, hs.Length);
        Assert.Equal("Can the equipment be cleaned and maintained?", (string?)hs[0]["label"]);
        foreach (var s in hs.Take(4))
        {
            Assert.True((bool?)s["skippable"] != false, "hygiene steps 1 to 4 are skippable");
            Assert.True(s["notify_on_skip"] is not null && s["notify_on_skip"]!.ToJsonString() != "false", "notify_on_skip on hygiene steps 1 to 4 (F1625: a bool or the notice type)");
            Assert.Contains("food_safety", Strs(s["notify_roles"]));
        }

        var lube = Item(root, "checklist_templates", "food.lubricant_and_removed_parts");
        Assert.Equal(new[] { "food.food_area_no_contact", "food.food_contact_surface" }, Strs(lube["attach_flags"]).Order(StringComparer.Ordinal).ToArray());
        var ls = Steps(lube);
        Assert.Equal(4, ls.Length);
        Assert.Equal("Lubricant, grease, fluid, adhesive or sealant used", (string?)ls[0]["label"]);
        Assert.Equal("pick_list", (string?)ls[0]["step_type"]);
        Assert.True((bool?)ls[0]["required"] != false, "step 1 required");
        Assert.False((bool?)ls[0]["skippable"], "step 1 skippable false");
        var choices = Strs(ls[0]["choices"]);
        Assert.Equal(3, choices.Length);
        Assert.Equal("None used", choices[0]);
        Assert.Equal("Tools, fasteners and removed parts accounted for", (string?)ls[3]["label"]);
        Assert.Equal("signature", (string?)ls[3]["step_type"]);
        Assert.Equal("accounted for", (string?)ls[3]["meaning"]);
        Assert.True((bool?)ls[3]["skippable"] == true, "step 4 skippable");
        Assert.True(ls[3]["notify_on_skip"] is not null && ls[3]["notify_on_skip"]!.ToJsonString() != "false", "step 4 notify_on_skip");
        Assert.Single(ls, s => (string?)s["step_type"] == "signature");
    }

    [Fact] // FDA-11 / spec 3.6 (D5): food_broken_part is a regulated pack record type of the food pack with the statuses open and closed, the fields part, kind (broken, missing), work_order_ref, note, no signature slot and no field saying food was affected
    public void FDA11_GivenRecordType_ThenRegulatedOpenClosedNoSlot()
    {
        var root = Root();
        var t = Item(root, "record_types", "food_broken_part");
        Assert.Equal("food", (string?)t["pack_code"]);
        Assert.True((bool?)t["regulated"] == true, "regulated (D5, RS)");
        var layout = Item(root, "record_layouts", "food_broken_part", "record_type_code");
        var fields = (layout["fields"] as JsonArray ?? []).OfType<JsonObject>().Select(f => (string)f["code"]!).ToList();
        foreach (var f in new[] { "part", "kind", "note" }) Assert.Contains(f, fields);
        Assert.DoesNotContain(fields, f => Regex.IsMatch(f, "contaminat|affected|adulterat", RegexOptions.IgnoreCase));
        var statuses = (layout["statuses"] as JsonArray ?? t["status_list"] as JsonArray ?? []).OfType<JsonObject>().Select(s => (string)s["code"]!).ToList();
        Assert.Equal(new[] { "closed", "open" }, statuses.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(Items(root, "signature_slot_rules"), r => (string?)r["record_type"] == "food_broken_part");
    }

    [Fact] // FDA-10 / spec 3.7: ONE part check food.non_food_grade_on_contact: food_grade must be true on food.food_contact_surface assets at issue, notice food_part_warning, cited
    public void FDA10_GivenPartChecks_ThenOneCheckOnContactSurface()
    {
        var root = Root();
        var c = Assert.Single(Items(root, "part_checks"));
        Assert.Equal("food.non_food_grade_on_contact", (string?)c["code"]);
        Assert.Equal("food_grade", (string?)c["part_attribute"]);
        Assert.True((bool?)c["required_value"] == true, "required_value true");
        Assert.Equal("food.food_contact_surface", (string?)c["target_flag"]);
        Assert.Equal("asset", (string?)c["applies_to"]);
        Assert.Equal(new[] { "issue" }, Strs(c["on_events"]));
        Assert.Equal("food_part_warning", (string?)c["notice_type"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)c["citation"]), "cited");
    }

    [Fact] // FDA-05 / FDA-08 / FDA-10 / F1612 / RC2: the three report definitions on the pack_food_* sources, each with its formula text; no dashboard tile and no pm_definitions in R5
    public void FDA05_GivenReportDefinitions_ThenThreePackFoodSourcesWithFormula()
    {
        var root = Root();
        var expected = new Dictionary<string, string>
        {
            ["food.unclassified_assets"] = "pack_food_unclassified", ["food.part_warnings"] = "pack_food_part_warnings", ["food.part_approvals"] = "pack_food_part_approvals",
        };
        foreach (var (code, source) in expected)
        {
            var r = Item(root, "report_definitions", code);
            Assert.Equal(source, (string?)r["source"]);
            var formula = (string?)r["formula"] ?? (string?)r["formula_text"] ?? (string?)r["definition"] ?? (string?)r["description"];
            Assert.False(string.IsNullOrWhiteSpace(formula), code + " states its formula text (DG2)");
        }

        Assert.All(Items(root, "report_definitions"), r => Assert.StartsWith("pack_food_", (string?)r["source"] ?? string.Empty, StringComparison.Ordinal));
        Assert.Empty(Items(root, "dashboard_tiles"));
        Assert.Empty(Items(root, "pm_definitions"));
    }

    private static readonly Regex NumberKey = new(@"interval|frequenc|hard_max|hard_min|tolerance|max_days|period_days|every_", RegexOptions.IgnoreCase);

    /// <summary>The property paths of <paramref name="root"/> whose name names an interval, a frequency, a hard maximum or a tolerance.</summary>
    public static List<string> NumberKeys(JsonNode? root)
    {
        var hits = new List<string>();
        void Walk(JsonNode? n, string path)
        {
            if (n is JsonObject o)
            {
                foreach (var p in o)
                {
                    if (NumberKey.IsMatch(p.Key)) hits.Add(path + "." + p.Key);
                    Walk(p.Value, path + "." + p.Key);
                }
            }
            else if (n is JsonArray a)
            {
                var i = 0;
                foreach (var e in a) Walk(e, $"{path}[{i++}]");
            }
        }

        Walk(root, string.Empty);
        return hits;
    }

    [Fact] // FDA-02-AC2: no shipped property names an interval, a hard maximum, a frequency or a tolerance; planted hard_max_value and interval_days keys are found with their paths (the scan bites)
    public void FDA02_AC2_GivenShippedFile_ThenNoFrequencyOrToleranceKey()
    {
        var root = Root();
        // Run 15 R6 (disclosed amendment, F1686): the R6 content names "tolerance" only as calculation field names inside calibration_profile,
        // calculation_parameter_sets and calculation_test_vectors (never a shipped tolerance value); the same number-key exemption as
        // Run15RoundR6Tests.NumberKeys applies; every interval, frequency and hard-maximum key is still refused anywhere
        // Run 15 R7 (disclosed amendment, F1700): clock_templates are exempt (hard_max_months / hard_max_action are loader-required structure keys
        // of a regulated clock, not a shipped regulation frequency), the same exemption F1697 gave Run15RoundR6Tests.FDA17
        var scanned = (root.DeepClone() as JsonObject)!;
        Content(scanned).Remove("clock_templates");
        // Run 15 R8 (disclosed amendment, F1706): the record_layouts[*].occurrence blocks are exempt (future_tolerance_minutes is a loader key of
        // the occurrence rule: the minutes a recorded time may lie ahead of the server clock, not a shipped tolerance value), as F1697 did for clock_templates
        foreach (var layout in Items(scanned, "record_layouts")) layout.Remove("occurrence");
        var hits = Run15RoundR6Tests.NumberKeys(scanned);
        Assert.True(hits.Count == 0, "number keys in the food file: " + string.Join(", ", hits));
        var planted = (root.DeepClone() as JsonObject)!;
        Items(planted, "flag_definitions")[0]["hard_max_value"] = 3;
        Items(planted, "checklist_templates")[0]["interval_days"] = 30;
        var found = Run15RoundR6Tests.NumberKeys(planted);
        Assert.Contains(found, h => h.EndsWith(".hard_max_value", StringComparison.Ordinal));
        Assert.Contains(found, h => h.EndsWith(".interval_days", StringComparison.Ordinal));
    }

    [Fact] // FDA-02-AC1 / spec 11: every item of every list key carries citation (or "none stated"); every string is at most 400 characters; every starter object carries the food starter label
    public void FDA02_AC1_GivenShippedFile_ThenCitedShortAndStarterLabelled()
    {
        var root = Root();
        var uncited = new List<string>();
        foreach (var p in Content(root))
        {
            if (p.Value is not JsonArray a) continue;
            var i = 0;
            foreach (var item in a.OfType<JsonObject>())
            {
                if (string.IsNullOrWhiteSpace((string?)item["citation"])) uncited.Add($"{p.Key}[{i}]");
                i++;
            }
        }

        Assert.True(uncited.Count == 0, "items without a citation: " + string.Join(", ", uncited));
        var tooLong = Strings(root).Where(s => s.Text.Length > 400).Select(s => s.Path).ToList();
        Assert.True(tooLong.Count == 0, "strings over 400 characters: " + string.Join(", ", tooLong));
        var starters = new List<string>();
        void Walk(JsonNode? n, string path)
        {
            if (n is JsonObject o)
            {
                if ((bool?)o["starter"] == true && (string?)o["starter_label"] != "starter, review by your food safety person") starters.Add(path);
                foreach (var p in o) Walk(p.Value, path + "." + p.Key);
            }
            else if (n is JsonArray a)
            {
                var i = 0;
                foreach (var e in a) Walk(e, $"{path}[{i++}]");
            }
        }

        Walk(root, string.Empty);
        Assert.True(starters.Count == 0, "starter objects without the food starter label: " + string.Join(", ", starters));
    }

    [Fact] // FDA-07 / FDA-10 / spec 3.3, 3.7: attach_flags name flags of THIS file; notify_roles and notification audience roles name role templates of this file; the part check's target flag and notice type are this file's
    public void FDA02_GivenCrossReferences_ThenResolveInsideTheFile()
    {
        var root = Root();
        var flags = Items(root, "flag_definitions").Select(f => (string)f["code"]!).ToHashSet(StringComparer.Ordinal);
        var roles = Items(root, "role_templates").Select(r => (string)r["code"]!).ToHashSet(StringComparer.Ordinal);
        var notices = Items(root, "notification_types").Select(t => (string)t["code"]!).ToHashSet(StringComparer.Ordinal);
        foreach (var t in Items(root, "checklist_templates"))
        {
            Assert.All(Strs(t["attach_flags"]), f => Assert.Contains(f, flags));
            foreach (var s in Steps(t)) Assert.All(Strs(s["notify_roles"]), r => Assert.Contains(r, roles));
        }

        foreach (var t in Items(root, "notification_types"))
            Assert.All(((string?)t["audience_role"] ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), r => Assert.Contains(r, roles));
        foreach (var c in Items(root, "part_checks"))
        {
            Assert.Contains((string)c["target_flag"]!, flags);
            Assert.Contains((string)c["notice_type"]!, notices);
        }
    }

    // ------------------------------------------------------------------------------------------- T3 Part 117 tripwire

    private static readonly Regex Part117 = new(@"(?<![\d.$])117\.\d+", RegexOptions.CultureInvariant);

    /// <summary>The paths of strings outside a property named citation that carry a Part 117 section.</summary>
    public static List<string> Part117Hits(JsonNode? root) => [.. Strings(root).Where(s => s.Property != "citation" && Part117.IsMatch(s.Text)).Select(s => s.Path)];

    [Fact] // FDA-04-AC3 / F1613: the shipped food file carries no Part 117 section outside citation; a planted label "see 117.40(f)" is found at its path, the same text in citation passes, "$117.50" and "1.117.2" never match
    public void FDA04_AC3_GivenFoodFile_ThenNoPart117OutsideCitation()
    {
        var root = Root();
        var hits = Part117Hits(root);
        Assert.True(hits.Count == 0, "Part 117 sections outside citation: " + string.Join(", ", hits));
        Assert.Contains(Strings(root), s => s.Property == "citation" && s.Text.Contains("117", StringComparison.Ordinal));
        var planted = (root.DeepClone() as JsonObject)!;
        Items(planted, "flag_definitions")[0]["label"] = "see 117.40(f)";
        Assert.Contains(Part117Hits(planted), p => p.EndsWith(".label", StringComparison.Ordinal));
        Items(planted, "flag_definitions")[0]["label"] = "Spare kit $117.50, firmware 1.117.2";
        Assert.Empty(Part117Hits(planted));
    }

    [Fact] // FDA-04-AC3 (control): the Safety, Fleet, HVAC, Healthcare and regulated records files never carry a 117.x section, inside citation or not (the new pattern bites no other pack)
    public void FDA04_AC3_GivenOtherPacksFiles_ThenNoPart117Match()
    {
        var files = Directory.GetFiles(ContentRoot, "*.pack.json", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) != "food.pack.json").ToList();
        Assert.True(files.Count >= 8, "the other packs' shipped files: " + files.Count);
        var bad = files.Where(f => Part117.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName).ToList();
        Assert.True(bad.Count == 0, "other packs' files matching 117.x: " + string.Join(", ", bad));
    }

    // ------------------------------------------------------------------------------------------- T2 banned words

    private static string[] BannedWords()
    {
        Assert.True(File.Exists(BannedWordsFile), $"FDA-04 (PD24): the banned-words data file exists: {BannedWordsFile}");
        var o = (JsonNode.Parse(File.ReadAllText(BannedWordsFile)) as JsonObject)!;
        Assert.Equal("counsel review", (string?)o["owner"]);
        return Strs(o["words"]);
    }

    /// <summary>The banned-word findings of one text (whole words, case-insensitive, no negation exception).</summary>
    public static List<string> BannedHits(string where, string text, string[] words) =>
        [.. words.Where(word => Regex.IsMatch(text, $@"\b{Regex.Escape(word)}\b", RegexOptions.IgnoreCase)).Select(word => $"{where}: \"{word}\"")];

    [Fact] // FDA-04-AC2 / F1615: the list is read from Food/banned-words.json (owner counsel review), never from code, and holds the PD24 and R4 words
    public void FDA04_AC2_GivenBannedWordsFile_ThenListIsDataWithTheClosedWords()
    {
        var words = BannedWords();
        foreach (var w in new[] { "audit ready", "audit-ready", "compliant", "complies", "meets part 117", "meets part 11", "certified", "fda approved" })
            Assert.Contains(w, words, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("certify", words, StringComparer.OrdinalIgnoreCase);
    }

    [Fact] // FDA-04-AC1: no banned word in any food string outside citation, the features/food tree, core/strings/food.ts or the Food module's string literals
    public void FDA04_AC1_GivenShippedSurfaces_WhenScanned_ThenNoBannedWord()
    {
        var words = BannedWords();
        var hits = new List<string>();
        foreach (var (path, text, property) in Strings(Root())) if (property != "citation") hits.AddRange(BannedHits("food.pack.json" + path, text, words));
        Assert.True(Directory.Exists(FeatureDir), "features/food exists (spec 4.9)");
        foreach (var f in Directory.GetFiles(FeatureDir, "*.*", SearchOption.AllDirectories).Where(f => (f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".html", StringComparison.Ordinal)) && !f.EndsWith(".spec.ts", StringComparison.Ordinal)))
            hits.AddRange(BannedHits(Path.GetFileName(f), StripTsComments(File.ReadAllText(f)), words));
        Assert.True(File.Exists(StringsFile), "core/strings/food.ts exists (spec 4.9)");
        hits.AddRange(BannedHits("food.ts", StripTsComments(File.ReadAllText(StringsFile)), words));
        var module = Path.Combine(Src, "Wrenchwell.Modules.Food");
        Assert.True(Directory.Exists(module), "Wrenchwell.Modules.Food exists (spec R5 intro)");
        foreach (var dir in new[] { module, module + ".Contracts" }.Where(Directory.Exists))
        {
            foreach (var f in Run14RoundR1Tests.Files(dir, "*.cs"))
                foreach (Match m in Regex.Matches(Run14RoundR1Tests.StripComments(File.ReadAllText(f)), "\"(?:[^\"\\\\\\n]|\\\\.)*\""))
                    hits.AddRange(BannedHits(Path.GetFileName(f), m.Value, words));
        }

        Assert.True(hits.Count == 0, "FDA-04: banned words found:\n" + string.Join("\n", hits));
    }

    /// <summary>The banned-word findings of a food-shaped tree outside citation (the scan the shipped file passes).</summary>
    private static List<string> TreeHits(JsonObject root, string[] words) =>
        [.. Strings(root).Where(s => s.Property != "citation").SelectMany(s => BannedHits("food.pack.json" + s.Path, s.Text, words))];

    [Fact] // FDA-04-AC1 / AC4 (the scan bites): planted copies with "audit ready" in a report title, "compliant" in a tile label, "certified" in a notification text, "Audit-ready flag" as a report column label and "Meets Part 117" in a notification text each fail naming the path and the word; the same words inside citation pass; "meets Part 117" in a module string literal fails
    public void FDA04_AC1_GivenPlantedClaims_WhenScanned_ThenEachFailsAndCitationPasses()
    {
        var words = BannedWords();
        var root = Root();
        Assert.Empty(TreeHits(root, words));

        void Planted(Action<JsonObject> plant, string word)
        {
            var copy = (root.DeepClone() as JsonObject)!;
            plant(copy);
            var hits = TreeHits(copy, words);
            Assert.True(hits.Any(h => h.Contains(word, StringComparison.OrdinalIgnoreCase)), $"the planted \"{word}\" is found: {string.Join(" | ", hits)}");
        }

        Planted(r => Items(r, "report_definitions")[0]["name"] = "Audit ready parts list", "audit ready");
        Planted(r =>
        {
            var tiles = new JsonArray();
            Content(r)["dashboard_tiles"] = tiles;
            tiles.Add(new JsonObject { ["code"] = "food.qa_tile", ["label"] = "Line compliant", ["citation"] = "none stated" });
        }, "compliant");
        Planted(r => Items(r, "notification_types")[0]["label"] = "Part certified for the line", "certified");
        Planted(r => Items(r, "report_definitions")[0]["columns"] = new JsonArray(new JsonObject { ["key"] = "flag", ["label"] = "Audit-ready flag" }), "audit-ready");
        Planted(r => Items(r, "notification_types")[0]["label"] = "Meets Part 117", "meets part 117");
        var cited = (root.DeepClone() as JsonObject)!;
        Items(cited, "report_definitions")[0]["citation"] = "counsel to say whether a plant is compliant or audit ready; meets Part 117 is never claimed";
        Assert.Empty(TreeHits(cited, words));
        Assert.NotEmpty(BannedHits("FoodStrings.cs", "\"The filler meets Part 117\"", words));
    }

    [Fact] // FDA-04-AC2 (no negation exception): a planted notice statement "The pack is not compliant with anything" fails; "The pack records and does not certify" passes (certify is not on the list)
    public void FDA04_AC2_GivenNegatedClaim_WhenScanned_ThenStillFails()
    {
        var words = BannedWords();
        var root = Root();
        var notice = Items(root, "notices")[0];
        var statements = (notice["statements"] as JsonArray)!;
        var copy = (root.DeepClone() as JsonObject)!;
        ((Items(copy, "notices")[0]["statements"] as JsonArray)![0] as JsonObject)!["text"] = "The pack is not compliant with anything";
        Assert.Contains(TreeHits(copy, words), h => h.Contains("compliant", StringComparison.Ordinal));
        ((Items(copy, "notices")[0]["statements"] as JsonArray)![0] as JsonObject)!["text"] = "The pack records and does not certify";
        Assert.Empty(TreeHits(copy, words));
        Assert.True(statements.Count >= 4, "the shipped notice carries its statements");
    }

    // ------------------------------------------------------------------------------------------- T4 seams

    private static readonly Regex FoodLiteral = new(@"""food(?:""|[._](?!grade\b))", RegexOptions.IgnoreCase);

    [Fact] // spec 7 / F1625 (Run 13b W6 style): no "food", "food." or "food_" string literal in core Wrenchwell.Modules.* C# (comments excluded; Modules.Food, the Run 9 attribute food_grade and the Areas.Food constant excepted); positive controls: IAssetFlagObserver in Assets.Contracts and notify_on_skip read in Modules.Work
    public void W6_GivenCoreModules_WhenScanned_ThenNoFoodLiteral()
    {
        var bad = new List<string>();
        foreach (var dir in Directory.GetDirectories(Src, "Wrenchwell.Modules.*").Where(d => !Path.GetFileName(d).StartsWith("Wrenchwell.Modules.Food", StringComparison.Ordinal)))
        {
            foreach (var f in Run14RoundR1Tests.Files(dir, "*.cs"))
            {
                var stripped = Run14RoundR1Tests.StripComments(File.ReadAllText(f));
                var member = Run15RoundR8Tests.Pd29MemberLines(Path.GetFileName(f), stripped); // Run 15 R8 (disclosed amendment, F1707): PD29 closed list
                var lines = stripped.Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (!FoodLiteral.IsMatch(lines[i])) continue;
                    if (Run15RoundR8Tests.Pd29Exempt(member, i, lines[i])) continue;
                    if (Path.GetFileName(f) == "AccessContracts.cs" && Regex.IsMatch(lines[i], @"const\s+string\s+Food\s*=\s*""food""")) continue;
                    bad.Add($"{Path.GetRelativePath(Src, f)}:{i + 1}");
                }
            }
        }

        Assert.True(bad.Count == 0, "a Food literal in core code: " + string.Join(", ", bad));
        Assert.True(FoodLiteral.IsMatch("SendAsync(\"food_step_skipped\", site)"), "control: a core literal of the skip notice type is caught");
        Assert.False(FoodLiteral.IsMatch("Attributes = [\"food_grade\"]"), "control: the Run 9 part attribute is not a pack literal");
        Run15RoundR8Tests.AssertPd29Controls(FoodLiteral); // Run 15 R8 (disclosed amendment, F1707)
        var assets = string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Modules.Assets.Contracts"), "*.cs").Select(File.ReadAllText));
        Assert.Matches(new Regex(@"interface\s+IAssetFlagObserver\b"), assets);
        var work = string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Modules.Work"), "*.cs").Select(File.ReadAllText));
        Assert.Contains("notify_on_skip", work, StringComparison.Ordinal);
    }

    [Fact] // FDA-02 / FDA-03 / PD25: PackContentAdoptService.AppliedKeys names checklist_templates and flag_definitions
    public void PD25_GivenAdoptService_ThenAppliedKeysWidened()
    {
        var path = Path.Combine(Src, "Wrenchwell.Modules.Config", "PackContentAdoptService.cs");
        Assert.True(File.Exists(path), path);
        var m = Regex.Match(File.ReadAllText(path), @"AppliedKeys\s*=\s*\[(?<list>[^\]]*)\]", RegexOptions.Singleline);
        Assert.True(m.Success, "the AppliedKeys list literal");
        Assert.Contains("\"checklist_templates\"", m.Groups["list"].Value, StringComparison.Ordinal);
        Assert.Contains("\"flag_definitions\"", m.Groups["list"].Value, StringComparison.Ordinal);
    }

    [Fact] // F1609 (SA23): R5 adds the permission area food (Areas.Food) with the verbs view, create and reclassify in the system seed
    public void F1609_GivenAccessAndSeed_ThenFoodAreaWithThreeVerbs()
    {
        var access = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Access.Contracts", "AccessContracts.cs"));
        Assert.Matches(new Regex(@"const\s+string\s+Food\s*=\s*""food"""), access);
        var seed = (JsonNode.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json"))) as JsonObject)!;
        JsonArray? Find(JsonNode? n)
        {
            if (n is JsonObject o)
            {
                if (o["food"] is JsonArray a && a.All(x => x is JsonValue)) return a;
                foreach (var p in o)
                    if (Find(p.Value) is { } hit) return hit;
            }

            return null;
        }

        var verbs = Find(seed);
        Assert.True(verbs is not null, "system-seed.json lists the area food with its verbs");
        Assert.Equal(new[] { "create", "reclassify", "view" }, Strs(verbs).Order(StringComparer.Ordinal));
    }

    [Fact] // F1612 / spec 4.8: the three row sources pack_food_unclassified, pack_food_part_warnings and pack_food_part_approvals are served (PackReportSources.Served) and implemented in the Food module (IPackRowSource), registered like Healthcare
    public void F1612_GivenRowSources_ThenServedAndImplementedInFoodModule()
    {
        string[] sources = ["pack_food_unclassified", "pack_food_part_warnings", "pack_food_part_approvals"];
        foreach (var source in sources) Assert.Contains(source, Wrenchwell.Modules.Reporting.PackReportSources.Served);
        var food = string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Modules.Food"), "*.cs").Select(File.ReadAllText));
        Assert.True(Regex.Matches(food, @":\s*[^{]*\bIPackRowSource\b").Count >= 3, "three IPackRowSource classes in Wrenchwell.Modules.Food (spec 1 item 12)");
    }

    [Fact] // spec 3.8 (M300, M301; numbered densely by F1600): notify_on_skip on checklist_template_step and work_order_step; notice_type_code and pack_item_code on part_flag_check with a partial unique index
    public void M300_M301_GivenMigrations_ThenColumnsAdded()
    {
        var sql = string.Join("\n", Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M2*.sql")
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"^M2[6-9]\d")).Select(File.ReadAllText)); // Run 15 R5 (Developer F1676): .NET search patterns have no [ ] class; filter M26x..M29x (incl. the R5 M272, M273) by regex
        Assert.Matches(new Regex(@"app\.checklist_template_step[\s\S]{0,200}?ADD COLUMN (IF NOT EXISTS )?notify_on_skip", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"app\.work_order_step[\s\S]{0,200}?ADD COLUMN (IF NOT EXISTS )?notify_on_skip", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"app\.part_flag_check[\s\S]{0,400}?notice_type_code", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"app\.part_flag_check[\s\S]{0,600}?pack_item_code", RegexOptions.IgnoreCase), sql);
    }

    // ------------------------------------------------------------------------------------------- T5 frontend

    [Fact] // FDA-01 / spec 4.9: the one Food menu literal (route '/food', packCode 'food') and the lazy route group features/food
    public void FDA01_GivenFrontend_ThenMenuLiteralAndLazyRoute()
    {
        var menu = File.ReadAllText(Path.Combine(Frontend, "src", "app", "shell", "menu.ts"));
        Assert.Single(Regex.Matches(menu, @"\{\s*label:\s*'Food',\s*route:\s*'/food',[^}]*packCode:\s*'food'"));
        var routes = File.ReadAllText(Path.Combine(Frontend, "src", "app", "app.routes.ts"));
        Assert.Matches(new Regex(@"path:\s*'food',\s*loadChildren:\s*\(\)\s*=>\s*import\('./features/food/"), routes);
    }
}
