using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R6 (QA26, red first): structural checks of PPE, SDS, incidents, retention, the audit packet, the dashboard and no automation (SAF-07,
/// 62, 64, 11, 65 to 71; Functional Spec Safety R6 sections 2, 5 to 9 "Structural"; Addendum S20 to S27, S33, S41, S42; forks F501, F502,
/// F514, F530, F538, F541, F542, F544, F548, F552; brief_r6). QA decisions (each lives here once; the Developer honours them or raises them):
/// Z1. Shipped content is read from EVERY Wrenchwell.Packs.Content/safety/*.pack.json (file names are the builder's choice); codes may carry
///     the "safety." prefix where the shipped convention uses it (tiles, review templates, notification types).
/// Z2. PPE types (SAF-07, 62; F501): ppe_hazard_assessment and ppe_training are regulated with a non-closing draft status, their newest
///     layout locks on signing, slot 1 is single and required. Field shapes as the entries' Design: assessed_on date required_at certify,
///     assessed_through date, workplace_note text max 200, attached_document document_ref, title_default "Certification of hazard assessment";
///     employee user_ref required_at certify, trained_on date required, four texts max 500, understanding_demonstrated bool must_be_true.
/// Z3. safety_incident (SAF-11, 65, 66): regulated, statuses open and investigating (not closing) and closed (closing); does NOT lock on
///     signing; closing needs the approval signature as a layout close_requires slots_signed item naming slot 1 (Run 12 R6, Developer ruling
///     F909; no status_clearance_rules item); audit_reads true on the record type or its newest layout; slot 1 meaning approved; fields
///     incident_type and severity of kind list naming a shipped config list ("list" or "list_code"), occurred_at datetime required, the four
///     free texts detail_only with caps 2000 / 1000 / 500 / 4000, investigator user_ref; no field code containing medical, diagnosis or
///     injury_detail in ANY layout version.
/// Z4. config_lists: the type list carries the seven F1 starter codes, the severity list minor, moderate, serious.
/// Z5. visibility_rules (F538): a rule for safety_incident names safety_coordinator and only shipped role templates or baseline roles, never
///     Administrator; follow_ups (F544, SAF-66 AC3) are layout data: one item on unauthorized_permit_space_entry with a permit link to the
///     program review, one on near_miss / property_damage / injury_or_illness with the powered_industrial_truck class to the
///     truck_operator_refresher review task (matched on the item's JSON text, shape free); review templates ppe_reassessment and
///     ppe_retraining; notification types safety_incident_reported and safety_incident_assigned.
/// Z6. Tiles (SAF-70, F541): the eight entry codes are shipped and every tile shipped before R6 stays shipped (eleven or more on the page);
///     report definitions cmp_lockout_inspections (RPT-16) and cmp_permit_register stay (guard); safety_coordinator carries default_page
///     safety_compliance.
/// Z7. Retention M1 (SAF-68 AC1): every shipped record type has a retention line (an object with a non-empty citation, or a string starting
///     "none stated"); the three R6 types say "none stated in the sections read". Counts of types and lines equal; the failure names the type.
/// Z8. No automation (SAF-71 M4, S27): Automation, Imports and Mobile (and their Contracts) name none of the R6 regulated write seams; the rule
///     action kinds stay the four; the AIF-14 Q&amp;A limit is recorded in the SAF-71 entry with nothing to enforce (NoAiPathToRegulatedWritesTests
///     keeps the code scan).
/// Z9. Events (spec 7): the eight new events are backticked catalog rows and string constants of their owning Contracts project (records.* any
///     Contracts, inventory.* Inventory.Contracts, requests.* Work.Contracts, reporting.* Reporting.Contracts).
/// Z10. Routes (F514, F727, F536): the lazy safety tree carries incidents and dashboard; a route of an area whose pack ships a notice carries
///     data.noticeCode; Run 12 R6 (Developer ruling F922) PPE and incidents ship no notice and their routes carry no noticeCode; app.routes and the shell import nothing of features/safety eagerly; the menu gains no incident, PPE, SDS or dashboard
///     literal and keeps exactly one Safety literal.
/// Z11. Data dictionary: app.part_attachment revision_label, received_on; app.part sds_use_area_ids; app.work_request converted_pack_record_id;
///     rules.record_type audit_reads; Run 12 R6 (Developer ruling F907) app.visibility_rule owner_visible and role_template_code; (F908) app.config_list code.
/// Z12. Release notes: docs/release/ReleaseNotes_1.0_core.md gets a "Safety pack" heading section naming structure only, the owed human checks
///     and the open questions for counsel.
/// Guards (green before the build and must stay green): Z6 report definitions, Z8 scans, the anonymous-intake guard, the eager-import and menu
/// guards, the boundary csproj guard; everything else is red until R6 lands.
/// </summary>
public sealed class Run12RoundR6Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] Excluded = ["bin", "obj"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> Files(string root, string pattern) =>
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    // ------------------------------------------------------------------------------------------- shipped content helpers (Z1)

    private static string SafetyFolder => Path.Combine(Src, "Wrenchwell.Packs.Content", "safety");

    private static List<JsonElement> Shipped(string key)
    {
        var items = new List<JsonElement>();
        foreach (var f in Directory.EnumerateFiles(SafetyFolder, "*.pack.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(f));
            if (doc.RootElement.TryGetProperty("content", out var c) && c.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array)
                items.AddRange(a.EnumerateArray().Select(x => x.Clone()));
        }

        return items;
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool True(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static JsonElement[] Arr(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray()] : [];

    private static string[] Strings(JsonElement e, string name) => [.. Arr(e, name).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)];

    private static bool CodeIs(JsonElement e, string code, string prop = "code") => Str(e, prop) == code || Str(e, prop) == "safety." + code;

    private static JsonElement Type(string code)
    {
        var t = Shipped("record_types").SingleOrDefault(x => Str(x, "code") == code);
        Assert.True(t.ValueKind == JsonValueKind.Object, $"record type {code} is shipped");
        return t;
    }

    private static List<JsonElement> Layouts(string type) =>
        [.. Shipped("record_layouts").Where(l => Str(l, "record_type_code") == type).OrderBy(l => Int(l, "layout_version") ?? 0)];

    private static JsonElement Layout(string type)
    {
        var all = Layouts(type);
        Assert.True(all.Count >= 1, $"a record layout for {type} is shipped");
        return all[^1];
    }

    private static JsonElement Field(JsonElement layout, string code)
    {
        var f = Arr(layout, "fields").SingleOrDefault(x => Str(x, "code") == code);
        Assert.True(f.ValueKind == JsonValueKind.Object, $"layout field {code} is shipped");
        return f;
    }

    private static (bool Exists, bool Closing) Status(JsonElement type, string code)
    {
        var s = Arr(type, "status_list").SingleOrDefault(x => Str(x, "code") == code);
        return (s.ValueKind == JsonValueKind.Object, s.ValueKind == JsonValueKind.Object && True(s, "closing"));
    }

    private static JsonElement Slot(string type, int n)
    {
        var r = Shipped("signature_slot_rules").SingleOrDefault(x => Str(x, "record_type") == type && Int(x, "slot_no") == n);
        Assert.True(r.ValueKind == JsonValueKind.Object, $"slot {n} of {type} is shipped");
        return r;
    }

    // ------------------------------------------------------------------------------------------- Z2 PPE

    [Theory] // SAF-07 / SAF-62 / F501: regulated, non-closing draft, locks on signing, slot 1 single and required
    [InlineData("ppe_hazard_assessment")]
    [InlineData("ppe_training")]
    public void Z2_GivenPpeType_WhenRead_ThenRegulatedLockedOnSigning(string code)
    {
        var t = Type(code);
        Assert.True(True(t, "regulated"), $"{code} is regulated");
        var draft = Status(t, "draft");
        Assert.True(draft.Exists && !draft.Closing, $"{code} has a non-closing draft status");
        Assert.True(True(Layout(code), "lock_on_signing"), $"{code} locks on signing (S5f, F501)");
        var slot = Slot(code, 1);
        Assert.Equal("single", Str(slot, "signer_mode"));
        Assert.True(True(slot, "required"), $"{code} slot 1 is required");
    }

    [Fact] // SAF-07 design: the hazard assessment fields and the title default
    public void Z2_GivenPpeAssessmentLayout_WhenRead_ThenFields()
    {
        var l = Layout("ppe_hazard_assessment");
        var on = Field(l, "assessed_on");
        Assert.Equal("date", Str(on, "kind"));
        Assert.Equal("certify", Str(on, "required_at"));
        Assert.Equal("date", Str(Field(l, "assessed_through"), "kind"));
        var note = Field(l, "workplace_note");
        Assert.Equal("text", Str(note, "kind"));
        Assert.Equal(200, Int(note, "max_length"));
        Assert.Equal("document_ref", Str(Field(l, "attached_document"), "kind"));
        Assert.Equal("Certification of hazard assessment", Str(l, "title_default") ?? Str(Type("ppe_hazard_assessment"), "title_default"));
    }

    [Fact] // SAF-62 design: the training fields; understanding_demonstrated must be true at certify
    public void Z2_GivenPpeTrainingLayout_WhenRead_ThenFields()
    {
        var l = Layout("ppe_training");
        var employee = Field(l, "employee");
        Assert.Equal("user_ref", Str(employee, "kind"));
        Assert.Equal("certify", Str(employee, "required_at"));
        var on = Field(l, "trained_on");
        Assert.Equal("date", Str(on, "kind"));
        Assert.True(True(on, "required") || Str(on, "required_at") is not null, "trained_on is required");
        foreach (var t in new[] { "ppe_required", "when_required", "wear_and_care", "limitations" })
        {
            Assert.Equal("text", Str(Field(l, t), "kind"));
            Assert.Equal(500, Int(Field(l, t), "max_length"));
        }

        var u = Field(l, "understanding_demonstrated");
        Assert.Equal("bool", Str(u, "kind"));
        Assert.True(True(u, "must_be_true"), "understanding_demonstrated carries must_be_true");
    }

    // ------------------------------------------------------------------------------------------- Z3 incident

    [Fact] // SAF-11 / SAF-66 / F501: statuses, no lock on signing, approval clearance on closed, approval slot, audit_reads
    public void Z3_GivenIncidentType_WhenRead_ThenStatusesClearanceAndReadAudit()
    {
        var t = Type("safety_incident");
        Assert.True(True(t, "regulated"), "safety_incident is regulated");
        foreach (var s in new[] { "open", "investigating" }) Assert.True(Status(t, s) is (true, false), $"status {s} listed, not closing");
        Assert.True(Status(t, "closed") is (true, true), "status closed listed and closing");
        var l = Layout("safety_incident");
        Assert.False(True(l, "lock_on_signing"), "the incident does not lock on its approval signature (it closes, then takes addenda)");
        // Run 12 R6 (Developer ruling F909): the approval gate is the R5 data-driven close_requires (slots_signed naming slot 1), not a status_clearance_rules item
        Assert.True(Arr(l, "close_requires").Any(r => Str(r, "kind") == "slots_signed" && r.ToString().Contains('1')),
            "closing safety_incident needs the approval signature: a close_requires slots_signed item naming slot 1 (F909)");
        Assert.DoesNotContain(Shipped("status_clearance_rules"), r => (Str(r, "record_type") ?? Str(r, "record_type_code")) == "safety_incident");
        Assert.Equal("approved", Str(Slot("safety_incident", 1), "meaning"));
        Assert.True(True(t, "audit_reads") || True(l, "audit_reads"), "audit_reads true for safety_incident (SAF-65)");
    }

    [Fact] // SAF-11 design / SAF-65: list fields, occurred_at, detail_only free texts with caps, investigator
    public void Z3_GivenIncidentLayout_WhenRead_ThenFields()
    {
        var l = Layout("safety_incident");
        var lists = Shipped("config_lists").Select(x => Str(x, "code")).ToHashSet();
        foreach (var f in new[] { "incident_type", "severity" })
        {
            var fe = Field(l, f);
            Assert.Equal("list", Str(fe, "kind"));
            var list = Str(fe, "list") ?? Str(fe, "list_code");
            Assert.True(list is not null && lists.Contains(list), $"{f} names a shipped config list ({list})");
        }

        var occurred = Field(l, "occurred_at");
        Assert.Equal("datetime", Str(occurred, "kind"));
        Assert.True(True(occurred, "required"), "occurred_at is required");
        foreach (var (code, max) in new[] { ("what_happened", 2000), ("immediate_action", 1000), ("people_involved", 500), ("findings", 4000) })
        {
            var f = Field(l, code);
            Assert.Equal("text", Str(f, "kind"));
            Assert.Equal(max, Int(f, "max_length"));
            Assert.True(True(f, "detail_only"), $"{code} is detail_only (SAF-65)");
        }

        Assert.Equal("user_ref", Str(Field(l, "investigator"), "kind"));
    }

    [Fact] // SAF-11-AC6 (guard on every layout version): no field code contains medical, diagnosis or injury_detail
    public void SAF11_AC6_GivenIncidentLayouts_WhenListed_ThenNoMedicalField()
    {
        var layouts = Layouts("safety_incident");
        Assert.NotEmpty(layouts);
        var codes = layouts.SelectMany(l => Arr(l, "fields")).Select(f => Str(f, "code") ?? string.Empty).ToList();
        var bad = codes.Where(c => new[] { "medical", "diagnosis", "injury_detail" }.Any(b => c.Contains(b, StringComparison.OrdinalIgnoreCase))).ToList();
        Assert.True(bad.Count == 0, "medical-detail fields in the incident layout: " + string.Join(", ", bad));
    }

    // ------------------------------------------------------------------------------------------- Z4 config lists

    private static string[] ListValues(JsonElement list) =>
        [.. Arr(list, "values").Select(v => v.ValueKind == JsonValueKind.String ? v.GetString()! : Str(v, "code") ?? string.Empty)];

    private static JsonElement ListOf(string field)
    {
        var name = Str(Field(Layout("safety_incident"), field), "list") ?? Str(Field(Layout("safety_incident"), field), "list_code");
        var list = Shipped("config_lists").SingleOrDefault(x => Str(x, "code") == name);
        Assert.True(list.ValueKind == JsonValueKind.Object, $"config list {name} of {field} is shipped");
        return list;
    }

    [Fact] // SAF-11 design / S33: the incident type list carries the seven F1 starter values
    public void Z4_GivenIncidentTypeList_WhenRead_ThenStarterValues() =>
        Assert.Equal(["injury_or_illness", "near_miss", "other", "property_damage", "unauthorized_permit_space_entry", "unexpected_energization", "unsafe_condition"],
            ListValues(ListOf("incident_type")).Order(StringComparer.Ordinal));

    [Fact] // SAF-11 design: the severity list minor, moderate, serious
    public void Z4_GivenSeverityList_WhenRead_ThenThreeValues() =>
        Assert.Equal(["minor", "moderate", "serious"], ListValues(ListOf("severity")).Order(StringComparer.Ordinal));

    // ------------------------------------------------------------------------------------------- Z5 visibility, follow-ups, templates, notifications

    private static readonly string[] BaselineRoles =
        ["Planner/Scheduler", "Supervisor/Approver", "Technician", "Read-only/Auditor", "Operator and Driver", "Storeroom", "Requester"];

    [Fact] // SAF-65 / F538: the incident visibility rule names safety_coordinator, only known templates or baseline roles, never Administrator
    public void Z5_GivenVisibilityRules_WhenRead_ThenIncidentRuleNamesTemplates()
    {
        var rules = Shipped("visibility_rules").Where(r => (Str(r, "record_type") ?? Str(r, "subject_code") ?? Str(r, "record_type_code")) == "safety_incident").ToList();
        Assert.True(rules.Count >= 1, "a visibility rule for safety_incident is shipped");
        var templates = Shipped("role_templates").Select(t => Str(t, "code")!).ToHashSet();
        var named = rules.SelectMany(r => Strings(r, "role_templates").Concat(Strings(r, "roles"))).Concat(rules.Select(r => Str(r, "role_template") ?? Str(r, "role")).OfType<string>()).ToList();
        Assert.Contains("safety_coordinator", named);
        Assert.DoesNotContain(named, n => n.Contains("Administrator", StringComparison.OrdinalIgnoreCase));
        var unknown = named.Where(n => !templates.Contains(n) && !BaselineRoles.Contains(n)).ToList();
        Assert.True(unknown.Count == 0, "visibility rule names unknown roles: " + string.Join(", ", unknown));
    }

    [Fact] // SAF-66 AC3 / F544: the follow-ups are layout data on safety_incident
    public void Z5_GivenIncidentLayout_WhenRead_ThenFollowUps()
    {
        var items = Arr(Layout("safety_incident"), "follow_ups").Select(x => x.GetRawText()).ToList();
        Assert.Contains(items, t => t.Contains("unauthorized_permit_space_entry", StringComparison.Ordinal) && t.Contains("permit", StringComparison.Ordinal)
                                    && t.Contains("program_review", StringComparison.Ordinal));
        Assert.Contains(items, t => t.Contains("near_miss", StringComparison.Ordinal) && t.Contains("powered_industrial_truck", StringComparison.Ordinal)
                                    && t.Contains("truck_operator_refresher", StringComparison.Ordinal));
        Assert.DoesNotContain(items, t => t.Contains("unexpected_energization", StringComparison.Ordinal));
    }

    [Theory] // SAF-07 AC3 / SAF-62 AC3: the reassessment (customer policy) and retraining review templates
    [InlineData("ppe_reassessment")]
    [InlineData("ppe_retraining")]
    public void Z5_GivenReviewTemplates_WhenRead_ThenPpeTemplate(string code)
    {
        var t = Shipped("review_task_templates").SingleOrDefault(x => CodeIs(x, code));
        Assert.True(t.ValueKind == JsonValueKind.Object, $"review task template {code} is shipped");
        Assert.Contains("pack_record", Strings(t, "subject_kinds"));
    }

    [Fact] // SAF-07 design: the reassessment follow-up rides the ppe_hazard_assessment layout (no number shipped: the interval is the rule value)
    public void Z5_GivenAssessmentLayout_WhenRead_ThenReassessmentFollowUpWithoutNumber()
    {
        var items = Arr(Layout("ppe_hazard_assessment"), "follow_ups").Select(x => x.GetRawText()).ToList();
        Assert.Contains(items, t => t.Contains("ppe_reassessment", StringComparison.Ordinal) && t.Contains("ppe_reassess_months", StringComparison.Ordinal));
    }

    [Theory] // SAF-11 / SAF-66 / S26: the incident notification types (no free text: template keys only)
    [InlineData("safety_incident_reported")]
    [InlineData("safety_incident_assigned")]
    public void Z5_GivenNotificationTypes_WhenRead_ThenIncidentType(string code) =>
        Assert.Contains(Shipped("notification_types"), t => CodeIs(t, code));

    // ------------------------------------------------------------------------------------------- Z6 tiles, reports, role page

    public static readonly string[] Saf70Tiles =
    [
        "procedures_inspection_due", "procedures_gaps", "permits_open_expired", "open_lockouts", "trucks_cranes_out_of_service", "crane_certifications_overdue",
        "certs_training_expiring", "incidents_open",
    ];

    public static readonly string[] PreR6Tiles = ["safety.inspections_overdue", "safety.inspections_due_soon", "safety.open_deviations", "safety.reviews_pending", "permit_board"];

    [Fact] // SAF-70 AC1 / F541: the eight default tiles are shipped (once each)
    public void Z6_GivenTiles_WhenRead_ThenEightDefaults()
    {
        var tiles = Shipped("dashboard_tiles");
        var missing = Saf70Tiles.Where(c => tiles.Count(t => CodeIs(t, c)) != 1).ToList();
        Assert.True(missing.Count == 0, "SAF-70 tiles not shipped exactly once: " + string.Join(", ", missing));
        Assert.Contains(tiles, t => CodeIs(t, "incidents_open") && Str(t, "replaces") == "safety_flagged_open");
    }

    [Fact] // F541 (guard): the tiles registered before R6 stay registered; codes are unique
    public void Z6_GivenTiles_WhenRead_ThenEarlierTilesKeptAndUnique()
    {
        var codes = Shipped("dashboard_tiles").Select(t => Str(t, "code")!).ToList();
        Assert.All(PreR6Tiles, c => Assert.Contains(c, codes));
        Assert.Equal(codes.Count, codes.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory] // SAF-70 AC6 / S25 (guard): RPT-16 lockout inspection certificates and the permit register are manifest report definitions
    [InlineData("cmp_lockout_inspections")]
    [InlineData("cmp_permit_register")]
    public void Z6_GivenReportDefinitions_WhenRead_ThenPresent(string code) =>
        Assert.Contains(Shipped("report_definitions"), r => Str(r, "code") == code);

    [Fact] // SAF-70 AC4 / S22: the Safety Coordinator template carries the default page safety_compliance (baseline roles unchanged)
    public void Z6_GivenSafetyCoordinatorTemplate_WhenRead_ThenDefaultPage()
    {
        var t = Shipped("role_templates").Single(x => Str(x, "code") == "safety_coordinator");
        Assert.Equal("safety_compliance", Str(t, "default_page"));
    }

    // ------------------------------------------------------------------------------------------- Z7 retention M1

    private const string NoneStated = "none stated in the sections read";

    private static bool HasRetentionLine(JsonElement t) =>
        t.TryGetProperty("retention", out var r) && (r.ValueKind == JsonValueKind.String && r.GetString()!.StartsWith("none stated", StringComparison.Ordinal)
                                                     || r.ValueKind == JsonValueKind.Object && !string.IsNullOrWhiteSpace(Str(r, "citation")));

    [Fact] // SAF-68-AC1 M1: every shipped Safety record type has a retention line; counts equal; the failure names the type
    public void SAF68_AC1_GivenShippedTypes_WhenListed_ThenEachHasRetentionLine()
    {
        var types = Shipped("record_types");
        var lines = types.Count(HasRetentionLine);
        var missing = types.Where(t => !HasRetentionLine(t)).Select(t => Str(t, "code")).ToList();
        Assert.True(missing.Count == 0 && lines == types.Count, $"types {types.Count}, retention lines {lines}; missing: " + string.Join(", ", missing));
    }

    [Theory] // SAF-68 design table / SAF-07, 62, 11 designs: the three R6 types keep by default with "none stated in the sections read"
    [InlineData("ppe_hazard_assessment")]
    [InlineData("ppe_training")]
    [InlineData("safety_incident")]
    public void SAF68_AC1_GivenR6Type_WhenRead_ThenNoneStatedKeep(string code)
    {
        var t = Type(code);
        Assert.True(t.TryGetProperty("retention", out var r), $"{code} has a retention line");
        var text = r.ValueKind == JsonValueKind.String ? r.GetString() : Str(r, "citation");
        Assert.True(text is not null && text.StartsWith(NoneStated, StringComparison.Ordinal), $"{code} retention says \"{NoneStated}\": {r.GetRawText()}");
        Assert.False(r.ValueKind == JsonValueKind.Object && Int(r, "period_value") is not null, $"{code} ships no period (keep by default)");
    }

    // ------------------------------------------------------------------------------------------- Z8 no automation

    public static readonly string[] R6RegulatedWriteNames =
    [
        "IIncidentIntake", "IncidentIntake", "ConvertToIncident", "ICorrectiveWorkOrders", "PackFollowUpService", "AcknowledgeFloor", "RecordSigning",
        "PermitService", "LockoutRecordService", "CertificationService", "PackRecordService",
    ];

    [Theory] // SAF71-M4 / S27 (guard): no rule, import or sync module names an R6 regulated write seam
    [InlineData("Automation")]
    [InlineData("Imports")]
    [InlineData("Mobile")]
    public void SAF71_M4_GivenMachineModules_WhenScanned_ThenNoRegulatedWriteSeam(string module)
    {
        var dirs = Directory.GetDirectories(Src).Where(d => Regex.IsMatch(Path.GetFileName(d), $@"^Wrenchwell\.Modules\.{module}(\.Contracts)?$")).ToList();
        Assert.True(dirs.Count >= 1, $"detector control: {module} is scanned");
        var found = dirs.SelectMany(d => Files(d, "*.cs")).SelectMany(f =>
        {
            var t = StripComments(File.ReadAllText(f));
            return R6RegulatedWriteNames.Where(n => Regex.IsMatch(t, $@"\b{n}\b")).Select(n => $"{Path.GetRelativePath(Src, f)} names {n}");
        }).ToList();
        Assert.True(found.Count == 0, string.Join("; ", found));
    }

    [Fact] // SAF-71 AC5 / S27 (guard): the rule action kinds stay notify, assign, set_field, create_work_order
    public void SAF71_AC5_GivenRuleActionKinds_WhenRead_ThenFourKinds()
    {
        var code = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "Run4Automation.cs")));
        Assert.Matches(new Regex(@"ActionKinds\s*=\s*\[\s*ActionNotify\s*,\s*ActionAssign\s*,\s*ActionSetField\s*,\s*ActionCreateWorkOrder\s*\]"), code);
    }

    [Fact] // SAF-71 AC7 / F548 (guard): AIF-14 is not built (no Q&A project) and the limit is recorded as "limit recorded, nothing to enforce yet"
    public void SAF71_AC7_GivenRepository_WhenScanned_ThenQaLimitRecordedNothingToEnforce()
    {
        var qa = new Regex(@"(?i)^Wrenchwell\.Modules\.(Ai|Assistant|Qa)(\.|$)");
        Assert.DoesNotContain(Directory.GetDirectories(Src).Select(Path.GetFileName), d => qa.IsMatch(d!));
        var entry = File.ReadAllText(Path.Combine(RepoRoot, "docs", "requirements", "entries", "SAF-71.md"));
        Assert.Contains("limit recorded, nothing to enforce yet", entry, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- SAF-67 anonymous

    [Fact] // SAF-67 AC3 / S21 (guard): the public intake form has no anonymous toggle; the server still requires name and email
    public void SAF67_AC3_GivenPublicIntake_WhenScanned_ThenNoAnonymousToggle()
    {
        var form = File.ReadAllText(Path.Combine(RepoRoot, "frontend", "src", "app", "features", "requests", "public.ts"));
        var code = Regex.Replace(form, @"/\*.*?\*/|(?<!:)//[^\n]*", string.Empty, RegexOptions.Singleline);
        Assert.DoesNotMatch(new Regex(@"(name|id)=""[^""]*anonym", RegexOptions.IgnoreCase), code);
        Assert.DoesNotMatch(new Regex(@"\banonymous\s*:", RegexOptions.IgnoreCase), code);
        Assert.Contains("contactName", code, StringComparison.Ordinal);
        Assert.Contains("contactEmail", code, StringComparison.Ordinal);
        var server = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Work", "PublicIntakeService.cs")));
        Assert.Contains("RequestCodes.ContactEmailRequired", server, StringComparison.Ordinal);
        Assert.Contains("Enter your name.", server, StringComparison.Ordinal);
        var contracts = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Work.Contracts", "RequestContracts.cs")));
        Assert.DoesNotMatch(new Regex(@"\bbool\??\s+Anonymous\b"), contracts);
    }

    // ------------------------------------------------------------------------------------------- Z9 events

    public static TheoryData<string, string> NewEvents() => new()
    {
        { "records.packrecord.viewed", "Retention" }, { "records.packfollowup.created", "Retention" },
        { "inventory.sds.opened", "Inventory" }, { "inventory.sds.list_printed", "Inventory" }, { "inventory.sds.updated", "Inventory" },
        { "requests.request.converted_to_incident", "Work" },
        { "reporting.dashboardtile.registered", "Reporting" }, { "reporting.reportdefinition.registered", "Reporting" },
    };

    [Theory] // spec 7: each new event has three segments, is a backticked catalog row and a string constant of its owning Contracts project
    [MemberData(nameof(NewEvents))]
    public void Z9_GivenNewEvent_WhenScanned_ThenCatalogedAndContractConstant(string name, string module)
    {
        Assert.Equal(3, name.Split('.').Length);
        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        Assert.Contains($"`{name}`", catalog, StringComparison.Ordinal);
        var dir = Path.Combine(Src, $"Wrenchwell.Modules.{module}.Contracts");
        Assert.Contains(Files(dir, "*.cs").Select(f => StripComments(File.ReadAllText(f))),
            t => Regex.IsMatch(t, $@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(name)}"""));
    }

    // ------------------------------------------------------------------------------------------- Z10 routes and menu

    private static string App => Path.Combine(RepoRoot, "frontend", "src", "app");

    private static string SafetyRoutes => File.ReadAllText(Path.Combine(App, "features", "safety", "safety.routes.ts"));

    /// <summary>The route objects of safety.routes.ts: (path, text up to the next route object).</summary>
    private static List<(string Path, string Text)> RouteObjects()
    {
        var text = SafetyRoutes;
        var ms = Regex.Matches(text, @"\{\s*path\s*:\s*'([^']*)'").ToList();
        return [.. ms.Select((m, i) => (m.Groups[1].Value, text[m.Index..(i + 1 < ms.Count ? ms[i + 1].Index : text.Length)]))];
    }

    [Theory] // F514 / brief: the R6 screens live in the lazy safety tree (incidents, dashboard)
    [InlineData("incidents")]
    [InlineData("dashboard")]
    public void Z10_GivenSafetyRoutes_WhenScanned_ThenR6Route(string path) =>
        Assert.Contains(RouteObjects(), r => r.Path == path);

    [Fact] // F514 / F727: a route of an R6 area whose pack ships a notice carries data.noticeCode with that notice
    public void Z10_GivenAreaWithNotice_WhenScanned_ThenRoutesCarryNoticeCode()
    {
        var areas = new Dictionary<string, string> { ["incidents"] = "safety_incidents", ["ppe"] = "safety_ppe", ["sds"] = "safety_hazcom" };
        var notices = Shipped("notices");
        var missing = new List<string>();
        foreach (var (area, pack) in areas)
        {
            var notice = notices.FirstOrDefault(n => Str(n, "family_pack_code") == pack);
            if (notice.ValueKind != JsonValueKind.Object) continue;
            var code = Str(notice, "code")!;
            missing.AddRange(RouteObjects().Where(r => r.Path == area || r.Path.StartsWith(area + "/", StringComparison.Ordinal))
                .Where(r => !r.Text.Contains("noticeCode", StringComparison.Ordinal)).Select(r => $"{r.Path} (notice {code})"));
        }

        Assert.True(missing.Count == 0, "routes without data.noticeCode: " + string.Join(", ", missing));
    }

    [Fact] // Run 12 R6 (Developer ruling F922): PPE and incidents ship no notice, so neither the shipped safety_ppe / safety_incidents files carry a notice nor do the safety/incidents and safety/ppe routes carry data.noticeCode (red until the incidents route exists; then a guard)
    public void F922_GivenPpeAndIncidentAreas_WhenScanned_ThenNoNoticeAndNoNoticeCode()
    {
        Assert.DoesNotContain(Shipped("notices"), n => Str(n, "family_pack_code") is "safety_ppe" or "safety_incidents");
        var routes = RouteObjects();
        Assert.Contains(routes, r => r.Path == "incidents");
        var withCode = routes.Where(r => r.Path is "incidents" or "ppe" || r.Path.StartsWith("incidents/", StringComparison.Ordinal) || r.Path.StartsWith("ppe/", StringComparison.Ordinal))
            .Where(r => r.Text.Contains("noticeCode", StringComparison.Ordinal)).Select(r => r.Path).ToList();
        Assert.True(withCode.Count == 0, "PPE / incident routes must carry no data.noticeCode (F922): " + string.Join(", ", withCode));
    }

    [Fact] // F536 (guard): app.routes and the shell import features/safety only lazily
    public void Z10_GivenAppRoutesAndShell_WhenScanned_ThenSafetyOnlyLazy()
    {
        var files = new[] { Path.Combine(App, "app.routes.ts") }.Concat(Directory.EnumerateFiles(Path.Combine(App, "shell"), "*.ts").Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal)));
        foreach (var f in files)
            Assert.DoesNotMatch(new Regex(@"^\s*import\s[^;]*from\s+'[^']*features/safety/", RegexOptions.Multiline), File.ReadAllText(f));
    }

    [Fact] // F514 / F536 (guard): no new shell menu item for incidents, PPE, SDS or the safety dashboard; one Safety literal
    public void Z10_GivenMenu_WhenScanned_ThenNoNewSafetyItem()
    {
        var menu = File.ReadAllText(Path.Combine(App, "shell", "menu.ts"));
        Assert.Single(Regex.Matches(menu, @"label\s*:\s*'Safety'"));
        Assert.DoesNotMatch(new Regex(@"label\s*:\s*'[^']*(incident|PPE|safety data sheet|\bSDS\b|Safety and compliance)[^']*'", RegexOptions.IgnoreCase), menu);
        Assert.DoesNotContain("safety/incidents", menu, StringComparison.Ordinal);
        Assert.DoesNotContain("safety/dashboard", menu, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Z11 data dictionary

    [Theory] // spec 2: the new columns are in the regenerated data dictionary under their table
    [InlineData("app.md", "app.part_attachment", "revision_label")]
    [InlineData("app.md", "app.part_attachment", "received_on")]
    [InlineData("app.md", "app.part", "sds_use_area_ids")]
    [InlineData("app.md", "app.work_request", "converted_pack_record_id")]
    [InlineData("rules.md", "rules.record_type", "audit_reads")]
    [InlineData("app.md", "app.visibility_rule", "owner_visible")] // Run 12 R6 (Developer ruling F907)
    [InlineData("app.md", "app.visibility_rule", "role_template_code")] // Run 12 R6 (Developer ruling F907)
    [InlineData("app.md", "app.config_list", "code")] // Run 12 R6 (Developer ruling F908)
    public void Z11_GivenDataDictionary_WhenRead_ThenNewColumn(string file, string table, string column)
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot, "docs", "data-dictionary", file));
        var at = text.IndexOf($"\n## {table}\n", StringComparison.Ordinal);
        Assert.True(at >= 0, $"{table} section exists in {file}");
        var next = text.IndexOf("\n## ", at + 5, StringComparison.Ordinal);
        var section = text[at..(next > at ? next : text.Length)];
        Assert.Contains($"| {column} |", section, StringComparison.Ordinal);
    }

    [Fact] // SAF-67 design: the request status CHECK widening is in a migration after M112 (converted_to_incident)
    public void Z11_GivenMigrations_WhenScanned_ThenConvertedToIncidentAdded()
    {
        var sql = Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M1*.sql")
            .Where(f => int.TryParse(Regex.Match(Path.GetFileName(f), @"^M(\d+)_").Groups[1].Value, out var n) && n > 112 && n < 200)
            .Select(File.ReadAllText).ToList();
        Assert.Contains(sql, s => s.Contains("converted_to_incident", StringComparison.Ordinal) && s.Contains("ck_work_request_converted_incident", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------- boundary

    [Fact] // spec 4 / ModuleReferenceTests: Work reaches the incident create only through Retention.Contracts (IIncidentIntake)
    public void Boundary_GivenWorkModule_WhenScanned_ThenIncidentIntakeThroughContracts()
    {
        var contracts = Files(Path.Combine(Src, "Wrenchwell.Modules.Retention.Contracts"), "*.cs").Select(f => StripComments(File.ReadAllText(f)));
        Assert.Contains(contracts, t => Regex.IsMatch(t, @"\binterface\s+IIncidentIntake\b"));
        var work = Files(Path.Combine(Src, "Wrenchwell.Modules.Work"), "*.cs").Select(f => StripComments(File.ReadAllText(f)));
        Assert.Contains(work, t => Regex.IsMatch(t, @"\bIIncidentIntake\b"));
    }

    [Fact] // spec 4 (guard): the Work project references Retention.Contracts, never the Retention module
    public void Boundary_GivenWorkProject_WhenRead_ThenNoRetentionModuleReference()
    {
        var csproj = File.ReadAllText(Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Modules.Work"), "*.csproj").Single());
        Assert.DoesNotMatch(new Regex(@"Wrenchwell\.Modules\.Retention\.csproj"), csproj);
    }

    // ------------------------------------------------------------------------------------------- Z12 release notes

    [Fact] // brief_r6 PROCESS: docs/release has the Safety pack section: contents (structure only), owed human checks, open questions for counsel
    public void Z12_GivenReleaseNotes_WhenRead_ThenSafetyPackSection()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot, "docs", "release", "ReleaseNotes_1.0_core.md"));
        var m = Regex.Match(text, @"^(#{2,3}) [^\n]*Safety pack[^\n]*$", RegexOptions.Multiline);
        Assert.True(m.Success, "a heading naming the Safety pack exists (expected \"## Safety pack (Run 12, Pack A)\")");
        var level = m.Groups[1].Value;
        var rest = text[(m.Index + m.Length)..];
        var end = Regex.Match(rest, $@"^#{{1,{level.Length}}} ", RegexOptions.Multiline);
        var section = end.Success ? rest[..end.Index] : rest;
        foreach (var p in new[] { "structure only", "counsel", "practitioner", "notice wording", "real device", "tap", "(60 seconds|one minute)", "open question" })
            Assert.True(Regex.IsMatch(section, p, RegexOptions.IgnoreCase), $"the Safety pack section mentions /{p}/");
    }
}
