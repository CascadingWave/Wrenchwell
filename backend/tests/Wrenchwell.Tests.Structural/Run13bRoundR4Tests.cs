using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13b R4 (QA, red first): structural checks of Pack B2 Healthcare facilities round R4 (HCF-34, HCF-35, HCF-37 to HCF-42; Functional Spec
/// Healthcare R4 sections 1.1, 2, 3, 7, 8 "Structure"; Addendum HR1, HR22 to HR29; Gate 3 forks F1500, F1501 (SA-3), F1512, F1515, F1516
/// (SA-13), F1523, F1524). Missing files make a test FAIL with a message, never throw unhandled. QA decisions (each lives here once):
/// T1. Migrations sequential from M263 (F1500; M262 is the last used): ONE migration M263_*.sql adding progress jsonb (nullable) to
///     app.background_job_record (F1516), registered as [Migration("20261202000263_M263_...")] and in migrations.lock.json; additive only; no
///     M310/M311 file (SA-13: M310 not needed, F1515 is a code rule).
/// T2. Content 1.0.3 (F1502) with document_kinds hcf_fire_control_plan (controlled, approval_required, regulated, signature_level simple, form
///     attached), record types hcf_plan_check (never hcf_plan_checklist, SA-3), hcf_agency_inspection, hcf_agency_finding (regulated, purge
///     false, retention require_source), the finding's close_preconditions (linked_order_closed_with_closeout on link work_order; note_present on
///     closing_note min 10 max 2000), the plan check banner "Checklist of topics only", the site_file class block naming record type codes per
///     section, packet_required_items for record type site, role template hcf_auditor with view verbs only; no retention_policies item for an
///     hcf type; no pm_definitions; every hcf record type carries require_source.
/// T3. Code seams: PacketSectionRules.Kinds and SafetyKinds hold site_file; a SiteFileSections list in PackR6Rules equals the spec order (code);
///     ISiteFilePacketSections lives in Modules.Reporting.Contracts; CoverSheetBuilder has the fourth status Overdue = "overdue"; the
///     PackRecordItemFinder (R7PackRecordHooks.cs) has a "site" branch; the packet_too_large code and reporting.packet.refused event exist in
///     source; the close_preconditions evaluator names close_precondition_failed and records.packrecord.close_refused; the RetentionService
///     names require_source; GET /external-accounts/{id}/access-log is mapped.
/// T4. Wording and patient data (HR27, HR29) over the R4 items: no verdict word, no clause number outside citation, no patient-data code.
/// </summary>
public sealed class Run13bRoundR4Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string File_ => HealthcarePackStructureOnlyTests.HealthcareFile;

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static string Read(params string[] parts)
    {
        var path = Path.Combine([Src, .. parts]);
        Assert.True(File.Exists(path), $"the source file exists: {path}");
        return File.ReadAllText(path);
    }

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

    private static readonly string[] R4Types = ["hcf_plan_check", "hcf_agency_inspection", "hcf_agency_finding"];

    private static readonly string[] SpecSections =
    [
        "plan", "plan_checklists", "agency_inspections", "agency_findings", "impairments", "life_safety_tests", "door_rounds", "door_exceptions",
        "editions_and_waivers", "outside_party_reports", "retention", "holds_and_flags",
        // Run 15 R8 (disclosed amendment, F1706): PD29 appends the five Food sections to the closed list (additive, in the core order)
        "food_calibration", "food_sanitation", "food_corrective_actions", "food_lubricants", "food_reviews",
        "audit_trail",
    ];

    private static bool RequireSource(JsonObject type) =>
        (bool?)type["retention"]?["require_source"] == true || (bool?)type["retention.require_source"] == true
        || (type["retention"] is JsonValue && (bool?)type["require_source"] == true);

    // ------------------------------------------------------------------------------------------- T1 migrations

    [Fact] // T1 / F1500 / F1516: one M263 file adds progress jsonb (nullable) to app.background_job_record; registered in Migrations.cs and the lock; additive; no M310/M311
    public void Migrations_GivenR4_ThenM263ProgressOnly()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.GetFiles(dir, "M263_*.sql");
        Assert.True(files.Length == 1, $"T1: exactly one M263_*.sql, found {files.Length}");
        var name = Path.GetFileNameWithoutExtension(files[0]);
        var sql = Regex.Replace(File.ReadAllText(files[0]), @"--[^\n]*", string.Empty);
        Assert.Matches(new Regex(@"ALTER\s+TABLE\s+app\.background_job_record\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?progress\s+jsonb", RegexOptions.IgnoreCase), sql);
        Assert.DoesNotMatch(new Regex(@"progress\s+jsonb\s+NOT\s+NULL", RegexOptions.IgnoreCase), sql);
        foreach (var bad in new[] { @"\bDROP\s+TABLE\b", @"\bDROP\s+COLUMN\b", @"\bTRUNCATE\b", @"\bDELETE\s+FROM\b", @"\bUPDATE\s+app\." })
            Assert.DoesNotMatch(new Regex(bad, RegexOptions.IgnoreCase), sql);
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        Assert.Contains($"[Migration(\"20261202000263_{name}\")]", migrations, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject(), p => p.Name.Contains("M263", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(dir, "M31*.sql"));
    }

    // ------------------------------------------------------------------------------------------- T2 content

    [Fact] // T2 / F1502: pack and content version 1.0.3
    public void Content_GivenShippedFile_ThenVersion103()
    {
        var root = Root();
        // Run 13b Gate 4 (disclosed amendment, RC2 / F1502): the file is cumulative and later fixes bump it (1.0.4: CSE-7 no_addendum), so R4 pins
        // version 1.0.3 OR LATER
        Assert.True(Version.Parse((string?)root["pack"]?["version"] ?? "0.0.0") >= new Version(1, 0, 3), "pack version >= 1.0.3");
        Assert.True(Version.Parse((string?)root["content"]?["version"] ?? "0.0.0") >= new Version(1, 0, 3), "content version >= 1.0.3");
    }

    [Fact] // HCF-34 / HR22: the fire control plan kind is controlled, needs approval, is regulated, signs simply and is attached (the customer's file); its header layout has the six fields; ai_draft false
    public void HCF34_GivenDocumentKind_ThenShape()
    {
        var root = Root();
        var kind = Item(root, "document_kinds", "hcf_fire_control_plan");
        Assert.True((bool?)kind["controlled"] == true && (bool?)kind["approval_required"] == true && (bool?)kind["regulated"] == true, "controlled, approval_required, regulated: " + kind.ToJsonString());
        Assert.Equal("simple", (string?)kind["signature_level"]);
        Assert.Equal("attached", (string?)kind["form"]);
        var layout = Items(root, "record_layouts").FirstOrDefault(l => (string?)l["record_type_code"] == "hcf_fire_control_plan");
        Assert.True(layout is not null, "the plan header layout ships");
        var fields = (layout!["fields"] as JsonArray ?? []).OfType<JsonObject>().Select(f => (string?)f["code"]).ToList();
        foreach (var f in new[] { "author", "approver", "effective_date", "reason_for_change", "sites_covered", "review_date" }) Assert.Contains(f, fields);
        Assert.True((bool?)layout["ai_draft"] == false, "HR28: the plan header has ai_draft false");
    }

    [Fact] // HCF-35 / SA-3 / F1501: the plan checklist type is hcf_plan_check (never hcf_plan_checklist); five required elements; the banner; a simple-signature slot
    public void HCF35_GivenPlanCheck_ThenFiveElementsAndBanner()
    {
        var root = Root();
        Assert.DoesNotContain(Items(root, "record_types"), t => (string?)t["code"] == "hcf_plan_checklist");
        Item(root, "record_types", "hcf_plan_check");
        var layout = Items(root, "record_layouts").FirstOrDefault(l => (string?)l["record_type_code"] == "hcf_plan_check");
        Assert.True(layout is not null, "the plan check layout ships");
        var fields = (layout!["fields"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        foreach (var e in new[] { "reporting", "extinguishing", "protection", "evacuation", "cooperation" })
            Assert.Contains(fields, f => (string?)f["code"] == "addressed_in_section_" + e);
        Assert.Contains("Checklist of topics only", layout.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(Items(root, "signature_slot_rules"), s => (string?)s["record_type"] == "hcf_plan_check" && (int?)s["slot_no"] == 1);
    }

    [Fact] // HCF-37 / HCF-38 / HCF-42 / HCF-39: the three R4 types are regulated, purge false and require a typed retention source; no retention_policies item names an hcf type; every hcf record type requires the source (F1524)
    public void HCF39_GivenR4Types_ThenRegulatedAndRequireSource()
    {
        var root = Root();
        foreach (var code in R4Types)
        {
            var t = Item(root, "record_types", code);
            Assert.True((bool?)t["regulated"] == true, code + " is regulated");
            Assert.True((bool?)t["purge"] == false, code + " purge false");
        }

        Assert.All(Items(root, "record_types"), t => Assert.True(RequireSource(t), $"{t["code"]} carries retention require_source (F1524): {t.ToJsonString()}"));
        Assert.DoesNotContain(Items(root, "retention_policies"), p => p.ToJsonString().Contains("hcf_", StringComparison.Ordinal));
        Assert.Null(root["content"]?["pm_definitions"]);
    }

    [Fact] // HCF-38: the finding layout carries close_preconditions with the two kinds (linked order with closeout on link work_order; the note on closing_note 10..2000)
    public void HCF38_GivenFindingLayout_ThenClosePreconditions()
    {
        var layout = Items(Root(), "record_layouts").FirstOrDefault(l => (string?)l["record_type_code"] == "hcf_agency_finding");
        Assert.True(layout is not null, "the finding layout ships");
        var pre = (layout!["close_preconditions"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        Assert.Contains(pre, p => (string?)p["kind"] == "linked_order_closed_with_closeout" && (string?)p["link"] == "work_order");
        Assert.Contains(pre, p => (string?)p["kind"] == "note_present" && (string?)p["field"] == "closing_note" && (int?)p["min"] == 10 && (int?)p["max"] == 2000);
    }

    [Fact] // HCF-40: the site_file class block maps sections to record type codes (data); every named type exists in the file; packet_required_items ship for record type site
    public void HCF40_GivenSiteFileBlock_ThenSectionsAndRequiredItems()
    {
        var root = Root();
        var text = root.ToJsonString();
        Assert.Contains("\"site_file\"", text, StringComparison.Ordinal);
        var types = Items(root, "record_types").Select(t => (string)t["code"]!).ToHashSet(StringComparer.Ordinal);
        foreach (var code in Regex.Matches(text, "\"(hcf_[a-z_]+)\"").Select(m => m.Groups[1].Value).Where(c => c is "hcf_agency_inspection" or "hcf_agency_finding" or "hcf_plan_check"))
            Assert.Contains(code, types);
        Assert.Contains(Items(root, "packet_required_items"), i => (string?)i["record_type"] == "site" || (string?)i["subject"] == "site" || (string?)i["record_type_code"] == "site");
    }

    [Fact] // HCF-41 / F1523: the role template hcf_auditor grants view verbs only
    public void HCF41_GivenAuditorTemplate_ThenViewOnly()
    {
        var t = Item(Root(), "role_templates", "hcf_auditor");
        var verbs = (t["grants"] as JsonArray ?? []).OfType<JsonObject>().Select(g => (string?)g["verb"]).ToList();
        Assert.NotEmpty(verbs);
        Assert.All(verbs, v => Assert.Equal("view", v));
    }

    [Fact] // HCF-34-AC6 / HCF-35-AC6 / HCF-40-AC8 / HR1 / HR27 / HR29: the R4 items carry no verdict word, no 482.x or NFPA number outside citation and no patient-data code
    public void HCF47_GivenR4Items_ThenWordingAndPatientScansClean()
    {
        var root = Root();
        var items = Items(root, "record_types").Concat(Items(root, "record_layouts")).Concat(Items(root, "document_kinds")).Concat(Items(root, "role_templates"))
            .Where(i => i.ToJsonString().Contains("hcf_plan_check", StringComparison.Ordinal) || i.ToJsonString().Contains("hcf_agency_", StringComparison.Ordinal)
                || i.ToJsonString().Contains("hcf_fire_control_plan", StringComparison.Ordinal) || (string?)i["code"] == "hcf_auditor").ToList();
        Assert.NotEmpty(items);
        foreach (var i in items)
        {
            var copy = (JsonNode.Parse(i.ToJsonString()) as JsonObject)!;
            StripCitations(copy);
            var s = copy.ToJsonString();
            foreach (var w in HealthcarePackStructureOnlyTests.Claims) Assert.DoesNotContain(w, s, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(HealthcarePackStructureOnlyTests.Section482(), s);
            Assert.DoesNotMatch(HealthcarePackStructureOnlyTests.Nfpa(), s);
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(File_));
        Assert.Empty(HealthcarePackStructureOnlyTests.Scan(File_, doc.RootElement));
    }

    private static void StripCitations(JsonNode? n)
    {
        if (n is JsonObject o)
        {
            o.Remove("citation");
            foreach (var p in o.ToList()) StripCitations(p.Value);
        }
        else if (n is JsonArray a)
        {
            foreach (var x in a) StripCitations(x);
        }
    }

    // ------------------------------------------------------------------------------------------- T3 code seams

    [Fact] // HCF-40 / spec 2.6: site_file is in PacketSectionRules.Kinds and SafetyKinds; the code section list equals the spec order ending audit_trail
    public void HCF40_GivenPacketRules_ThenSiteFileKindAndSections()
    {
        var rules = Read("Wrenchwell.Modules.Retention.Contracts", "PackR6Rules.cs");
        var kinds = Regex.Match(rules, @"Kinds\s*=\s*\[(?<k>[^\]]*)\]");
        Assert.True(kinds.Success && kinds.Groups["k"].Value.Contains("site_file", StringComparison.Ordinal), "Kinds names site_file");
        var safety = Regex.Match(rules, @"SafetyKinds\s*=\s*\[(?<k>[^\]]*)\]");
        Assert.True(safety.Success && safety.Groups["k"].Value.Contains("site_file", StringComparison.Ordinal), "SafetyKinds names site_file");
        var block = Regex.Match(rules, @"SiteFileSections\s*=\s*\[(?<k>[^\]]*)\]");
        Assert.True(block.Success, "PackR6Rules declares SiteFileSections");
        var codes = Regex.Matches(block.Groups["k"].Value, "\"([a-z_]+)\"").Select(m => m.Groups[1].Value).ToList();
        if (!codes.Contains("audit_trail")) codes.Add("audit_trail"); // the appliance precedent: audit_trail is appended by the engine
        Assert.Equal(SpecSections, codes);
    }

    [Fact] // HCF-40: ISiteFilePacketSections in Reporting.Contracts (record type codes, required permission, GatherAsync(SiteFilePacketRequest))
    public void HCF40_GivenContributorInterface_ThenShape()
    {
        var all = string.Concat(Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Modules.Reporting.Contracts"), "*.cs").Select(File.ReadAllText));
        Assert.Contains("interface ISiteFilePacketSections", all, StringComparison.Ordinal);
        Assert.Contains("SiteFilePacketRequest", all, StringComparison.Ordinal);
        Assert.Contains("RecordTypeCodes", all, StringComparison.Ordinal);
    }

    [Fact] // HCF-40 / RC10: CoverSheetBuilder has the fourth status overdue; PackRecordItemFinder has a "site" branch; packet_too_large and reporting.packet.refused exist
    public void HCF40_GivenCoverAndFinder_ThenOverdueSiteAndSizeCap()
    {
        Assert.Matches(new Regex("Overdue\\s*=\\s*\"overdue\""), Read("Wrenchwell.Modules.Reporting", "CoverSheet.cs"));
        Assert.Contains("\"site\" =>", Read("Wrenchwell.Modules.Retention", "R7PackRecordHooks.cs"), StringComparison.Ordinal);
        var all = string.Concat(Directory.GetFiles(Src, "*.cs", SearchOption.AllDirectories).Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(p => p.Contains("Reporting", StringComparison.Ordinal)).Select(File.ReadAllText));
        Assert.Contains("\"packet_too_large\"", all, StringComparison.Ordinal);
        Assert.Contains("\"reporting.packet.refused\"", all, StringComparison.Ordinal);
    }

    [Fact] // HCF-38 / HCF-39 / HCF-41: the close precondition code and event, the require_source rule and the access-log route exist in source
    public void HCF38_GivenSeams_ThenNamedInSource()
    {
        var retention = string.Concat(Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Modules.Retention"), "*.cs").Select(File.ReadAllText))
            + string.Concat(Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Modules.Retention.Contracts"), "*.cs").Select(File.ReadAllText));
        Assert.Contains("\"close_precondition_failed\"", retention, StringComparison.Ordinal);
        Assert.Contains("\"records.packrecord.close_refused\"", retention, StringComparison.Ordinal);
        Assert.Contains("require_source", Read("Wrenchwell.Modules.Retention", "RetentionService.cs"), StringComparison.Ordinal);
        var api = string.Concat(Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Api", "Endpoints"), "*.cs").Select(File.ReadAllText));
        Assert.Contains("access-log", api, StringComparison.Ordinal);
    }

    [Fact] // HCF-41-AC7 / F1515 (RS-11): SignInService requires an enrolled factor for an external_read account whatever the organization rule (a code rule; no mfa_required column)
    public void HCF41_AC7_GivenSignIn_ThenExternalAccountsAlwaysNeedFactor()
    {
        var text = Regex.Replace(Read("Wrenchwell.Modules.Identity", "SignInService.cs"), @"//[^\n]*", string.Empty);
        var rule = text.IndexOf("mfa.required_for_staff", StringComparison.Ordinal);
        Assert.True(rule >= 0, "the organization rule is read in SignInService");
        var mfa = text.IndexOf("mfa_enrolment_required", rule, StringComparison.Ordinal);
        Assert.True(mfa > rule, "the enrolment status follows the rule read");
        var decision = text[Math.Max(0, rule - 400)..mfa];
        Assert.True(Regex.IsMatch(decision, "ExternalAccount|external_read|IsExternal", RegexOptions.CultureInvariant),
            "F1515: the factor decision itself names the external account (an external_read account needs a factor whatever the rule): " + decision);
        Assert.DoesNotContain("mfa_required", string.Concat(Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M26*.sql").Select(File.ReadAllText)),
            StringComparison.Ordinal);
    }
}
