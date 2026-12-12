using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 15 R7 (QA, red first): structural checks of Pack D Food round R7 (FDA-31..36, 39..42; Functional Spec PackD R7 sections 3, 4, 10, 11; rc_R7;
/// Addendum PD26, PD27, PD28, RC4; Developer forks F1607, F1609, F1610, F1613, F1615). Missing files make a test FAIL with a message, never throw
/// unhandled. QA decisions (each lives here once; the Developer honours them or raises them):
/// U1. Content (F1607, ONE file, version read from the file, above R6's 1.0.2): record_types fda_corrective_action, fda_correction, fda_record_review
///     (regulated, pack_code food, retention keep with require_source), one layout each with ai_draft false, lock_on_signing, the spec 3.2-3.4
///     statuses and fields, no default on a decision field, no field named or labelled "minor"; review_task_templates food.review_corrective_action /
///     food.review_correction (create_on_event_code pack_record_created, clock food.review_7wd, complete_by_record true, assignee food_record_reviewer)
///     and food.review_calibration (subject calibration_record, event calibration_approved); clock_templates food.review_7wd (working_days, 7,
///     counting_status unverified, the Part 117 section in citation only); the flag food.supports_preventive_control (protected, return_with_overdue);
///     the attribute control_type (protected, effective-dated, four choices); notification types food_instrument_overdue_used and
///     food_control_equipment_failure (audience food_safety, no SMS); corrective action slot 2 excludes the earlier signer.
/// U2. W6: no "food" / "food." / "food_" and no "fda_" string literal in the core modules R7 touches (Labels, Work, Inventory, Retention, Assets,
///     Notifications; comments excluded; the food_grade attribute excepted).
/// U3. The generic task completion refuses a complete_by_record template (ReviewTaskService.CompleteAsync names CompleteByRecord and the code
///     review_completed_by_record); the PEN07 pair: calibration_approved is a key of BOTH ClockEventCodes.AuditEventOf and PmEventCodes.AuditEventOf
///     mapped to inventory.calibration.approved; ReviewSubjectKinds.All holds calibration_record; IWorkOrderFailureObserver lives in Work.Contracts.
/// U4. No AI path: every R7 layout ai_draft false; no AI tool registration names an fda_ type; the R7 regulated writes go through the regulated
///     actor gate (the Food module's draft-from / reclassify / review-record code names RegulatedActorGate or IRegulatedActorGate).
/// U5. Wording: no banned word (Food/banned-words.json) and no claim that a control failed, that food is safe or that a problem is minor in any R7
///     content string outside citation or in the Food module's string literals; the fixed failure notice text ships (R7-6).
/// U6. Migrations: M279..M281 hold the link kinds calibration_record and work_order_step, the review subject calibration_record,
///     complete_by_record and the certificate date columns.
/// </summary>
public sealed class Run15RoundR7Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string FoodFile => Run15RoundR5Tests.FoodFile;

    private static readonly string[] R7Types = ["fda_corrective_action", "fda_correction", "fda_record_review"];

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

    private static string[] Strs(JsonNode? n) => n is JsonArray a ? [.. a.Select(x => x is JsonObject o ? (string?)o["code"] ?? (string?)o["value"] ?? string.Empty : (string?)x ?? string.Empty)] : [];

    private static JsonObject Layout(JsonObject root, string type)
    {
        var hit = Items(root, "record_layouts").FirstOrDefault(l => (string?)l["record_type_code"] == type);
        Assert.True(hit is not null, $"PD28 / FDA-42 (P-note 4.8): a layout of {type} ships");
        return hit!;
    }

    private static JsonObject[] Fields(JsonObject layout) => layout["fields"] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static string Read(params string[] parts)
    {
        var p = Path.Combine([Src, .. parts]);
        Assert.True(File.Exists(p), "file exists: " + p);
        return File.ReadAllText(p);
    }

    private static string CoreText(string module) => string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, module), "*.cs").Select(File.ReadAllText));

    /// <summary>The R7 items of the file (the three types, their layouts, the review and clock items, the flag, the attribute, the two notices).</summary>
    private static List<JsonObject> R7Items(JsonObject root) =>
    [
        .. Items(root, "record_types").Where(t => R7Types.Contains((string?)t["code"])),
        .. Items(root, "record_layouts").Where(l => R7Types.Contains((string?)l["record_type_code"])),
        .. Items(root, "review_task_templates"),
        .. Items(root, "clock_templates"),
        .. Items(root, "flag_definitions").Where(f => (string?)f["code"] == "food.supports_preventive_control"),
        .. Items(root, "attribute_definitions").Where(a => (string?)a["code"] == "control_type"),
        .. Items(root, "notification_types").Where(n => (string?)n["code"] is "food_instrument_overdue_used" or "food_control_equipment_failure"),
    ];

    // ------------------------------------------------------------------------------------------- U1 content

    [Fact] // F1607 / spec 3.1: R7 bumps the one food file past R6's 1.0.2 (read from the file; pack and content versions agree)
    public void F1607_GivenFoodFile_ThenVersionAboveR6()
    {
        var root = Root();
        var v = Version.Parse((string?)Content(root)["version"] ?? "0.0.0");
        Assert.True(v > new Version(1, 0, 2), $"R7 adds keys under a new content version (found {v})");
        Assert.Equal((string?)root["pack"]?["version"], (string?)Content(root)["version"]);
    }

    [Fact] // FDA-39 / FDA-40 / FDA-36 / PD28 / spec 3.1: the three record types are regulated pack types of food, kept with a required source, cited
    public void PD28_GivenRecordTypes_ThenRegulatedKeptCited()
    {
        var root = Root();
        foreach (var code in R7Types)
        {
            var t = Item(root, "record_types", code);
            Assert.True((bool?)t["regulated"] == true, code + " regulated");
            Assert.Equal("food", (string?)t["pack_code"]);
            Assert.True((bool?)t["retention"]?["keep"] == true && (bool?)t["retention"]?["require_source"] == true, code + " retention keep, require_source");
            Assert.False(string.IsNullOrWhiteSpace((string?)t["citation"]), code + " cited");
        }
    }

    [Fact] // FDA-39 / FDA-42 / spec 3.2: fda_corrective_action layout: statuses draft, open, closed (closing), reclassified (closing, module status); locks to closed on signing; the decision fields required for closed; trigger_kind required and immutable with the seven kinds; no default on a decision field; ai_draft false
    public void FDA39_GivenCorrectiveActionLayout_ThenElementsAndClosingPinned()
    {
        var l = Layout(Root(), "fda_corrective_action");
        Assert.Equal(["closed", "draft", "open", "reclassified"], Strs(l["statuses"]).Order(StringComparer.Ordinal));
        Assert.True((bool?)l["lock_on_signing"] == true && (string?)l["locked_status"] == "closed", "lock_on_signing to closed");
        Assert.Contains("reclassified", Strs(l["module_statuses"]));
        Assert.True(l["ai_draft"] is JsonValue v && v.TryGetValue<bool>(out var ai) && !ai, "ai_draft false");
        var f = Fields(l).ToDictionary(x => (string)x["code"]!, StringComparer.Ordinal);
        foreach (var code in new[] { "steps_identify_correct", "steps_reduce_recurrence", "evaluated_by", "evaluation_conclusion", "prevented_from_commerce", "decided_by" })
        {
            Assert.True(f.ContainsKey(code), "field " + code);
            Assert.Contains("closed", Strs(f[code]["required_for_status"]));
            Assert.True(f[code]["default"] is null, code + " has no default");
        }

        Assert.True((bool?)f["trigger_kind"]["required"] == true && (bool?)f["trigger_kind"]["immutable"] == true, "trigger_kind required and immutable");
        Assert.Equal(["broken_part", "calibration", "failed_step", "inspection", "other", "review_finding", "skipped_release_step"], Strs(f["trigger_kind"]["choices"]).Order(StringComparer.Ordinal));
        Assert.Equal(["no", "no_affected_product", "yes"], Strs(f["prevented_from_commerce"]["choices"]).Order(StringComparer.Ordinal));
        Assert.True(f.ContainsKey("found_at") && (string?)l["occurrence"]?["field"] == "found_at", "found_at is the occurrence field");
    }

    [Fact] // FDA-40 / spec 3.3: fda_correction layout: statuses draft, open, closed, reclassified; slot 1 locks to closed; what_done, performed_by, classed_by required for closed; nothing called minor; ai_draft false
    public void FDA40_GivenCorrectionLayout_ThenPinnedAndNoMinor()
    {
        var l = Layout(Root(), "fda_correction");
        Assert.Equal(["closed", "draft", "open", "reclassified"], Strs(l["statuses"]).Order(StringComparer.Ordinal));
        Assert.True((bool?)l["lock_on_signing"] == true && (string?)l["locked_status"] == "closed", "lock_on_signing to closed");
        Assert.True((bool?)l["ai_draft"] == false, "ai_draft false");
        var f = Fields(l).ToDictionary(x => (string)x["code"]!, StringComparer.Ordinal);
        foreach (var code in new[] { "what_done", "performed_by", "classed_by" }) Assert.Contains("closed", Strs(f[code]["required_for_status"]));
        Assert.DoesNotMatch(new Regex(@"\bminor\b", RegexOptions.IgnoreCase), l.ToJsonString());
    }

    [Fact] // FDA-36 / spec 3.4: fda_record_review layout: open then reviewed (closing, by the signature); result reviewed or finding with no default; reviewed_kind, reviewed_id and review_task_id write-once; ai_draft false
    public void FDA36_GivenReviewLayout_ThenPinned()
    {
        var l = Layout(Root(), "fda_record_review");
        Assert.Equal(["open", "reviewed"], Strs(l["statuses"]).Order(StringComparer.Ordinal));
        Assert.True((bool?)l["lock_on_signing"] == true && (string?)l["locked_status"] == "reviewed", "lock_on_signing to reviewed");
        Assert.True((bool?)l["ai_draft"] == false, "ai_draft false");
        var f = Fields(l).ToDictionary(x => (string)x["code"]!, StringComparer.Ordinal);
        Assert.Equal(["finding", "reviewed"], Strs(f["result"]["choices"]).Order(StringComparer.Ordinal));
        Assert.True(f["result"]["default"] is null, "result has no default");
        foreach (var code in new[] { "reviewed_kind", "reviewed_id", "review_task_id" }) Assert.True((bool?)f[code]["immutable"] == true, code + " write-once");
    }

    [Fact] // FDA-36 / PD27 / RC13 / spec 3.1: the review templates complete by record, start on the record's creation, run on the 7-working-day clock, sit in the food_record_reviewer queue; the calibration template names the calibration subject and event
    public void FDA36_GivenReviewTemplatesAndClocks_ThenPinned()
    {
        var root = Root();
        foreach (var (code, type) in new[] { ("food.review_corrective_action", "fda_corrective_action"), ("food.review_correction", "fda_correction") })
        {
            var t = Item(root, "review_task_templates", code);
            Assert.Equal(type, (string?)t["record_type"]);
            Assert.Equal("pack_record_created", (string?)t["create_on_event_code"]);
            Assert.Equal("food.review_7wd", (string?)t["clock_template_code"]);
            Assert.True((bool?)t["complete_by_record"] == true, code + " complete_by_record");
            Assert.Equal("food_record_reviewer", (string?)t["assignee_role_template"]);
            Assert.Equal(["pack_record"], Strs(t["subject_kinds"]));
        }

        var cal = Item(root, "review_task_templates", "food.review_calibration");
        Assert.Equal(["calibration_record"], Strs(cal["subject_kinds"]));
        Assert.Equal("calibration_approved", (string?)cal["create_on_event_code"]);
        Assert.True((bool?)cal["complete_by_record"] == true, "calibration review completes by record");
        var clock = Item(root, "clock_templates", "food.review_7wd");
        Assert.Equal("working_days", (string?)clock["unit"]);
        Assert.Equal(7, (int?)clock["value"]);
        Assert.Equal("unverified", (string?)clock["counting_status"]);
        Assert.All(Items(root, "review_task_templates"), t => Assert.True((bool?)t["complete_by_record"] == true, (string?)t["code"] + ": every food review completes by its signed record (PD27)"));
        Assert.Contains(Items(root, "role_templates"), r => (string?)r["code"] == "food_record_reviewer");
    }

    [Fact] // FDA-35 / FDA-34 / FDA-33 / spec 3.1: the protected flag with return_with_overdue, the protected effective-dated control_type with four choices, the two notification types (audience food_safety, never SMS)
    public void FDA35_GivenFlagAttributeAndNotices_ThenPinned()
    {
        var root = Root();
        var flag = Item(root, "flag_definitions", "food.supports_preventive_control");
        Assert.True((bool?)flag["protected"] == true, "protected");
        Assert.True(flag["class_config_fallback"]?["return_with_overdue"] is JsonObject, "return_with_overdue fallback");
        var type = Item(root, "attribute_definitions", "control_type");
        Assert.True((bool?)type["protected"] == true && (bool?)type["effective_dated"] == true, "control_type protected and effective-dated");
        Assert.Equal(["allergen", "other", "process", "sanitation"], Strs(type["choices"]).Order(StringComparer.Ordinal));
        Assert.True((bool?)Item(root, "attribute_definitions", "control_ref")["protected"] == true, "control_ref protected");
        foreach (var code in new[] { "food_instrument_overdue_used", "food_control_equipment_failure" })
        {
            var n = Item(root, "notification_types", code);
            Assert.Contains("food_safety", (string?)n["audience_role"] ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("sms", n.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // FDA-39-AC2 / spec 3.1: the corrective action's verification slot excludes the earlier signer and allows no override
    public void FDA39_GivenSlotRules_ThenVerificationExcludesEarlierSigner()
    {
        var rules = Items(Root(), "signature_slot_rules").Where(r => (string?)r["record_type_code"] == "fda_corrective_action" || (string?)r["record_type"] == "fda_corrective_action").ToList();
        Assert.True(rules.Count >= 1, "slot rules of fda_corrective_action ship");
        var text = string.Join("\n", rules.Select(r => r.ToJsonString()));
        Assert.Contains("earlier_signer", text, StringComparison.Ordinal);
        Assert.Contains("\"allow_override\":false", text.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact] // FDA-41 / spec 3.6 / R15g G4: at least one shipped food checklist check step lists on_fail_record_types with both R7 types (max 3, own types only)
    public void FDA41_GivenChecklistSteps_ThenOfferStepShips()
    {
        var root = Root();
        var steps = Items(root, "checklist_templates").SelectMany(t => t["steps"] is JsonArray a ? a.OfType<JsonObject>() : []).Where(s => s["on_fail_record_types"] is JsonArray).ToList();
        Assert.Contains(steps, s => Strs(s["on_fail_record_types"]).Contains("fda_corrective_action") && Strs(s["on_fail_record_types"]).Contains("fda_correction"));
        var types = Items(root, "record_types").Select(t => (string)t["code"]!).ToHashSet(StringComparer.Ordinal);
        Assert.All(steps, s => Assert.True(Strs(s["on_fail_record_types"]).Length <= 3 && Strs(s["on_fail_record_types"]).All(types.Contains), "own types, at most 3: " + s.ToJsonString()));
    }

    // ------------------------------------------------------------------------------------------- U2 W6

    private static readonly Regex PackLiteral = new(@"""(?:food(?:""|[._](?!grade\b))|fda_)", RegexOptions.IgnoreCase);

    [Fact] // W6 / spec 3.1 / F1625: no "food", "food." / "food_" or "fda_" string literal in the core modules R7 touches (comments excluded); a planted literal is caught
    public void W6_GivenR7CoreModules_WhenScanned_ThenNoPackLiteral()
    {
        var bad = new List<string>();
        foreach (var module in new[] { "Wrenchwell.Modules.Labels", "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Inventory", "Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Assets", "Wrenchwell.Modules.Notifications" })
        {
            var dir = Path.Combine(Src, module);
            Assert.True(Directory.Exists(dir), "module exists: " + module);
            foreach (var f in Run14RoundR1Tests.Files(dir, "*.cs"))
            {
                var lines = Run14RoundR1Tests.StripComments(File.ReadAllText(f)).Split('\n');
                for (var i = 0; i < lines.Length; i++)
                    if (PackLiteral.IsMatch(lines[i])) bad.Add($"{Path.GetRelativePath(Src, f)}:{i + 1}");
            }
        }

        Assert.True(bad.Count == 0, "a Food literal in core code: " + string.Join(", ", bad));
        Assert.Matches(PackLiteral, "if (type == \"fda_corrective_action\") Notify();");
        Assert.DoesNotMatch(PackLiteral, "var g = part.FoodGrade; // \"food_grade\" is the Run 9 attribute");
    }

    // ------------------------------------------------------------------------------------------- U3 seams

    [Fact] // PD27 / RC13 / O5: the generic complete refuses a complete_by_record template with 409 review_completed_by_record; the template carries CompleteByRecord
    public void PD27_GivenGenericComplete_ThenRefusesCompleteByRecord()
    {
        var svc = Run14RoundR1Tests.StripComments(Read("Wrenchwell.Modules.Work", "ReviewTaskService.cs"));
        var complete = Regex.Match(svc, @"Task<ReviewTaskView>\s+CompleteAsync\s*\([\s\S]*?\n    \}").Value;
        Assert.False(string.IsNullOrEmpty(complete), "ReviewTaskService.CompleteAsync is found");
        Assert.Contains("CompleteByRecord", complete, StringComparison.Ordinal);
        Assert.Contains("review_completed_by_record", svc + CoreText("Wrenchwell.Modules.Work.Contracts"), StringComparison.Ordinal);
    }

    [Fact] // O4 / RC17 / PEN07: calibration_approved is a key of both ClockEventCodes.AuditEventOf and PmEventCodes.AuditEventOf with the same three-segment action inventory.calibration.approved; ReviewSubjectKinds.All holds calibration_record
    public void O4_GivenCalibrationApprovedCode_WhenBothListsRead_ThenSameAction()
    {
        Assert.True(ClockEventCodes.AuditEventOf.TryGetValue("calibration_approved", out var clock), "ClockEventCodes.AuditEventOf has calibration_approved");
        Assert.True(PmEventCodes.AuditEventOf.TryGetValue("calibration_approved", out var pm), "PmEventCodes.AuditEventOf has calibration_approved");
        Assert.Equal(pm, clock);
        Assert.Equal("inventory.calibration.approved", clock);
        Assert.Contains("calibration_record", ReviewSubjectKinds.All);
    }

    [Fact] // RC8 / spec 4.5: IWorkOrderFailureObserver lives in Work.Contracts and its call points run inside a savepoint (a failing observer never blocks the order, step or inspection)
    public void RC8_GivenFailureObserver_ThenContractAndSavepoint()
    {
        Assert.Matches(new Regex(@"interface\s+IWorkOrderFailureObserver\b"), CoreText("Wrenchwell.Modules.Work.Contracts"));
        var users = Run14RoundR1Tests.Files(Src, "*.cs").Where(f => File.ReadAllText(f).Contains("IWorkOrderFailureObserver", StringComparison.Ordinal) && !f.Contains(".Contracts", StringComparison.Ordinal)).ToList();
        Assert.True(users.Count >= 1, "the observer is called from core");
        Assert.Contains(users, f => Regex.IsMatch(File.ReadAllText(f), @"(?i)savepoint"));
    }

    // ------------------------------------------------------------------------------------------- U4 no AI path

    [Fact] // PD28 / PD21 / HR28: every R7 layout carries ai_draft false; no AI tool registration names an fda_ type; the Food module's R7 writes go through the regulated actor gate
    public void PD28_GivenR7Types_ThenNoAiPath()
    {
        var root = Root();
        foreach (var t in R7Types) Assert.True((bool?)Layout(root, t)["ai_draft"] == false, t + " ai_draft false");
        var code = Run14RoundR1Tests.StripComments(string.Join("\n", Run14RoundR1Tests.Files(Src, "*.cs").Select(File.ReadAllText)));
        Assert.DoesNotMatch(new Regex(@"(?i)(IAiTool|AiToolRegistration|AiFeature)\b[\s\S]{0,300}fda_"), code);
        var food = CoreText("Wrenchwell.Modules.Food");
        Assert.Matches(new Regex(@"\bI?RegulatedActorGate\b"), food);
        Assert.Matches(new Regex(@"\bReclassify\w*Async\b"), food);
    }

    // ------------------------------------------------------------------------------------------- U5 wording

    private static string[] BannedWords()
    {
        var file = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "Food", "banned-words.json");
        Assert.True(File.Exists(file), "the banned-words data file exists: " + file);
        return Strs((JsonNode.Parse(File.ReadAllText(file)) as JsonObject)!["words"]);
    }

    private static readonly Regex Claim = new(@"(?i)\b(control (has )?failed|food is (un)?safe|safe to (ship|release)|minor (issue|problem|deviation)|not (a )?minor)\b");

    private static IEnumerable<(string Path, string Text, string Key)> Strings(JsonNode? n, string path = "", string key = "")
    {
        switch (n)
        {
            case JsonObject o:
                foreach (var p in o)
                    foreach (var s in Strings(p.Value, path + "." + p.Key, p.Key)) yield return s;
                break;
            case JsonArray a:
                var i = 0;
                foreach (var e in a)
                    foreach (var s in Strings(e, $"{path}[{i++}]", key)) yield return s;
                break;
            case JsonValue v when v.TryGetValue<string>(out var text):
                yield return (path, text, key);
                break;
        }
    }

    [Fact] // FDA-35 / R7-6 / PD24 / F1615: no banned word and no claim (a control failed, food is safe, a minor problem) in any R7 content string outside citation or in the Food module's literals; the fixed failure notice text ships; planted claims are caught
    public void R76_GivenR7Strings_WhenScanned_ThenNoClaimAndFixedTextShips()
    {
        var words = BannedWords();
        var hits = new List<string>();
        foreach (var item in R7Items(Root()))
            foreach (var (path, text, key) in Strings(item, (string?)item["code"] ?? (string?)item["record_type_code"] ?? "item"))
                if (key != "citation")
                {
                    hits.AddRange(Run15RoundR5Tests.BannedHits(path, text, words));
                    if (Claim.IsMatch(text)) hits.Add($"{path}: claim \"{text}\"");
                }

        var food = Path.Combine(Src, "Wrenchwell.Modules.Food");
        foreach (var f in Run14RoundR1Tests.Files(food, "*.cs"))
            foreach (Match m in Regex.Matches(Run14RoundR1Tests.StripComments(File.ReadAllText(f)), "\"(?:[^\"\\\\\\n]|\\\\.)*\""))
                if (Claim.IsMatch(m.Value)) hits.Add($"{Path.GetFileName(f)}: claim {m.Value}");
        Assert.True(hits.Count == 0, "R7 wording findings:\n" + string.Join("\n", hits));

        const string fixedText = "A failure was recorded on equipment that supports a control. Review it against your own plan.";
        Assert.True(File.ReadAllText(FoodFile).Contains(fixedText, StringComparison.Ordinal) || CoreText("Wrenchwell.Modules.Food").Contains(fixedText, StringComparison.Ordinal),
            "R7-6: the fixed failure notice text ships in the food file or the Food module");
        Assert.Matches(Claim, "The control failed on line 2");
        Assert.Matches(Claim, "This is a minor issue");
        Assert.DoesNotMatch(Claim, fixedText);
    }

    [Fact] // PD27 / F1613: the R7 items carry no Part 117 section outside citation and the figure 7 appears only as the review clock's value
    public void PD27_GivenR7Items_ThenTripwireAndFigureOnlyInClock()
    {
        var root = Root();
        foreach (var item in R7Items(root)) Assert.Empty(Run15RoundR5Tests.Part117Hits(item));
        var sevens = new List<string>();
        foreach (var item in R7Items(root).Where(i => (string?)i["code"] != "food.review_7wd"))
            foreach (var (path, text, key) in Strings(item))
                if (Regex.IsMatch(text, @"(?i)\b(7|seven)\s+(working\s+)?days?\b")) sevens.Add(path);
        Assert.True(sevens.Count == 0, "the 7-day figure outside the clock item: " + string.Join(", ", sevens));
    }

    // ------------------------------------------------------------------------------------------- U6 migrations

    [Fact] // spec 3.5 / 10 (numbers in build order, F1600: M279..M281): link kinds, the review subject kind, complete_by_record and the certificate columns are in migration SQL
    public void Spec10_GivenMigrations_ThenR7ObjectsExist()
    {
        var sql = string.Join("\n", Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M*.sql")
            .Where(f => Regex.IsMatch(Path.GetFileName(f), @"^M(279|28\d|29\d|3\d\d)_")).Select(File.ReadAllText));
        Assert.Matches(new Regex(@"pack_record_link_link_kind_check[^;]*'calibration_record'[^;]*'work_order_step'|pack_record_link_link_kind_check[^;]*'work_order_step'[^;]*'calibration_record'", RegexOptions.Singleline), sql);
        Assert.Contains("'qualification'", sql, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"review_task_subject_kind_check[^;]*'calibration_record'", RegexOptions.Singleline), sql);
        Assert.Matches(new Regex(@"ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?complete_by_record\s+boolean\s+NOT\s+NULL\s+DEFAULT\s+false", RegexOptions.IgnoreCase), sql);
        foreach (var col in new[] { "certificate_date", "certificate_expiry" })
            Assert.Matches(new Regex($@"app\.calibration_record\b[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{col}\s+date", RegexOptions.IgnoreCase | RegexOptions.Singleline), sql);
    }
}
