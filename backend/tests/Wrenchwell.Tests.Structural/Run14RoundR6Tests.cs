using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 14 R6 (QA H27, red first): structural checks of Pack C round R6 (REF-59 to REF-66; Functional Spec Refrigerant R6 sections 2, 3, 6,
/// 7, 8, 10 structural row; Addendum RR22 to RR24; F1344 tile refrigerant.cert_warnings; F1350 stamp kind and prefill). Missing files make a
/// test FAIL with a message, never throw. QA decisions (each lives here once):
/// Y1. Migrations: the R6 files are every Sql/M&lt;nnn&gt;_*.sql with nnn &gt;= 246 (H26 writes M246 to M250; the spec's M270 to M274 are
///     superseded), each a Migrations.cs class and a migrations.lock.json line, additive or relaxing only, the history table with SELECT and
///     INSERT grants only, FORCE RLS and the delete and truncate reject triggers.
/// Y2. Content is pack and content version 1.0.5.
/// Y3. New events (spec 7) are three-segment string constants under backend/src and backticked rows of docs/audit/event-catalog.md.
/// Y4. Performer-bearing layouts are the hvac layouts with a user_ref field named technician, performed_by or performer.
/// Y5. Regulated scan allowlist: ald_alert only (RR19).
/// </summary>
public sealed class Run14RoundR6Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static JsonObject Hvac() => (JsonNode.Parse(File.ReadAllText(Run14RoundR1Tests.HvacFile)) as JsonObject)!;

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    // H31 disclosed alignment (Run 14 R7): the R6 files are M246 to M250 (the R6 range); the R7 files (M251 and later) are scanned by Run14RoundR7Tests
    // (X1), so the FX14-5 M252 backfill UPDATE the entry asks for is not read as an R6 data change
    private static List<string> R6SqlFiles() => !Directory.Exists(SqlDir) ? [] :
        [.. Directory.GetFiles(SqlDir, "M*.sql").Where(f => Regex.Match(Path.GetFileName(f), @"^M(\d{3})_").Groups[1].Value is { Length: 3 } n && int.Parse(n, System.Globalization.CultureInfo.InvariantCulture) is >= 246 and <= 250)];

    private static string R6Sql() => string.Join("\n", R6SqlFiles().Select(File.ReadAllText));

    private static string Strip(string code) => Regex.Replace(Regex.Replace(code, @"//[^\n]*", string.Empty), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string Code(params string[] dirs) =>
        string.Join("\n", dirs.Where(d => Directory.Exists(Path.Combine(Src, d))).SelectMany(d => Run14RoundR1Tests.Files(Path.Combine(Src, d), "*.cs"))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).Select(File.ReadAllText));

    private static readonly string[] FiveTypes =
        ["Refrigerant technician Type I", "Refrigerant technician Type II", "Refrigerant technician Type III", "Refrigerant technician Universal", "Apprentice (supervised)"];

    private static readonly string[] LeakTemplates = ["ref_leak_inspection", "ref_initial_test", "ref_followup_test", "ref_leak_repair"];

    private static readonly string[] R6Events = ["identity.qualification.suspended", "identity.qualification.reinstated", "identity.qualification.refused", "records.performerstamp.restamped"];

    private static readonly string[] ApplianceSections =
    [
        "appliance", "revisions", "transactions", "rate_results", "restatements", "clocks", "extensions_submissions", "leaks_tests", "inspections", "plans", "ald_records",
        "certification_stamps", "retirement_disposal", "retention", "holds_and_flags",
    ];

    // ------------------------------------------------------------------------------------------- Y1 migrations

    [Fact] // Y1: the R6 migrations exist from M246; each is a Migrations.cs class and a migrations.lock.json line
    public void Migrations_GivenR6Files_WhenLockAndMigrationsRead_ThenRegistered()
    {
        var files = R6SqlFiles();
        Assert.True(files.Count > 0, "Y1: the R6 SQL migrations (M246 and later) exist");
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        var locked = doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name).ToList();
        foreach (var f in files)
        {
            var group = Path.GetFileName(f)[..4];
            Assert.Matches(new Regex($@"Group\s*=>\s*""{group}"""), migrations);
            Assert.Contains(locked, n => n.StartsWith($"Wrenchwell.Data.Migrations.Sql.{group}_", StringComparison.Ordinal));
        }
    }

    [Fact] // Y1 / RS: additive or relaxing only: no DROP TABLE or COLUMN, no TRUNCATE, no DELETE grant; data changes only in the backfill (INSERT)
    public void Sql_GivenR6Files_WhenScanned_ThenAdditiveOnly()
    {
        var sql = Strip(R6Sql());
        Assert.False(string.IsNullOrWhiteSpace(sql), "Y1: the R6 SQL exists");
        foreach (var bad in new[] { @"\bDROP\s+TABLE\b", @"\bDROP\s+COLUMN\b", @"\bTRUNCATE\s+(TABLE\s+)?app\.", @"GRANT[^;]*\bDELETE\b", @"\bDELETE\s+FROM\b", @"\bUPDATE\s+app\." })
            Assert.DoesNotMatch(new Regex(bad, RegexOptions.IgnoreCase), sql);
    }

    [Fact] // spec 2.2: app.qualification_status_history: composite PK, FORCE RLS, grants SELECT and INSERT only, reject delete and truncate, immutable; the status CHECK admits suspended; person_only on the type
    public void HistoryTable_GivenR6Sql_WhenRead_ThenAppendOnlyTenantTable()
    {
        var sql = R6Sql();
        Assert.Matches(new Regex(@"CREATE\s+TABLE\s+app\.qualification_status_history", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"qualification_status_history\s+FORCE\s+ROW\s+LEVEL\s+SECURITY", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\)", RegexOptions.IgnoreCase), sql);
        var grants = Regex.Matches(sql, @"GRANT\s+([^;]*?)\s+ON\s+(TABLE\s+)?app\.qualification_status_history\s+TO\s+ww_app", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value.ToUpperInvariant()).ToList();
        Assert.True(grants.Count > 0, "spec 2.2: the history table is granted to ww_app");
        Assert.All(grants, g => Assert.DoesNotMatch(new Regex(@"\b(UPDATE|DELETE|TRUNCATE)\b"), g));
        Assert.Matches(new Regex(@"tg_reject_delete[\s\S]*qualification_status_history|qualification_status_history[\s\S]*tg_reject_delete", RegexOptions.IgnoreCase), sql);
        Assert.Contains("'suspended'", sql, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"qualification_type\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?person_only", RegexOptions.IgnoreCase), sql);
    }

    [Fact] // spec 2.2: the record type qualification_status_history is in system-seed.json (module identity, purge false, not regulated)
    public void SystemSeed_GivenHistoryTable_WhenRead_ThenRecordTypeRegistered()
    {
        var seed = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")) ?? string.Empty;
        Assert.Contains("\"qualification_status_history\"", seed, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Y2 content

    [Fact] // Y2: pack and content version 1.0.5
    public void Content_GivenShippedFile_WhenRead_ThenVersion105() => Assert.Equal("1.0.6", (string?)Hvac()["pack"]?["version"]); // Run 14 R7 (H32, disclosed): the cumulative file is 1.0.6 from R7 (RC1)

    [Fact] // REF-59 / spec 8: the five qualification types by name, person_only, no expiry or evidence required, no validity cap
    public void Types_GivenShippedFile_WhenRead_ThenFivePersonOnlyTypes()
    {
        var types = Items(Hvac(), "qualification_requirements").Select(i => i["qualification_type"] as JsonObject).OfType<JsonObject>()
            .GroupBy(t => (string?)t["name"]).ToDictionary(g => g.Key ?? string.Empty, g => g.First());
        foreach (var n in FiveTypes)
        {
            Assert.True(types.TryGetValue(n, out var t), $"spec 8: the type \"{n}\" ships");
            Assert.True((bool?)t!["person_only"] == true && (bool?)t["requires_expiry"] != true && (bool?)t["requires_evidence"] != true && t["max_validity_months"] is null,
                $"{n}: person_only, no expiry or evidence required, no cap: {t.ToJsonString()}");
        }
    }

    [Fact] // REF-61 / spec 8: sixteen requirement rows: each leak template x Types I, II, III, Universal in any_of_group ref_any_certification, check_at assignment, warn; no row blocks at assignment
    public void Requirements_GivenShippedFile_WhenRead_ThenSixteenGroupRows()
    {
        var rows = Items(Hvac(), "qualification_requirements").Where(i => (string?)i["any_of_group"] == "ref_any_certification").ToList();
        Assert.Equal(16, rows.Count);
        foreach (var t in LeakTemplates)
        {
            var mine = rows.Where(r => (string?)r["subject_ref"] == t && (string?)r["subject_kind"] == "work_order_template").ToList();
            Assert.Equal(FiveTypes[..4].Order(), mine.Select(r => (string?)r["qualification_type"]?["name"] ?? string.Empty).Order());
            Assert.All(mine, r => Assert.Equal("[\"assignment\"]", r["check_at"]?.ToJsonString()));
            Assert.All(mine, r => Assert.NotEqual("block", (string?)r["mode"]));
        }
    }

    [Fact] // REF-62 / RR23: the pressure class family is declared and the list is EMPTY: no ref_pressure_ flag, no pressure requirement row, no definition text
    public void Pressure_GivenShippedFile_WhenRead_ThenFamilyDeclaredListEmpty()
    {
        var root = Hvac();
        Assert.DoesNotContain(Items(root, "flag_definitions"), f => ((string?)f["code"] ?? string.Empty).StartsWith("ref_pressure_", StringComparison.Ordinal));
        Assert.DoesNotContain(Items(root, "qualification_requirements"), r => ((string?)r["subject_ref"] ?? string.Empty).StartsWith("ref_pressure_", StringComparison.Ordinal));
        var noCitations = Regex.Replace(root.ToJsonString(), "\"citation\"\\s*:\\s*\"[^\"]*\"", string.Empty);
        Assert.Contains("ref_pressure_class", noCitations, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"psia|saturation pressure|82\.152", RegexOptions.IgnoreCase), noCitations);
    }

    [Fact] // REF-64 / spec 3.2: retention policies: the appliance-level asset policy (class refrigerant_appliance, anchor asset.attribute:source_retire_date), 36 months floor 36 (or 3 years), regulation basis; every record type of the file has a policy
    public void Retention_GivenShippedFile_WhenRead_ThenPoliciesCoverEveryType()
    {
        var root = Hvac();
        var policies = Items(root, "retention_policies");
        Assert.Contains(policies, p => (string?)p["record_type"] == "asset" && p.ToJsonString().Contains("refrigerant_appliance", StringComparison.Ordinal)
            && p.ToJsonString().Contains("asset.attribute:source_retire_date", StringComparison.Ordinal));
        foreach (var p in policies)
        {
            var months = ((int?)p["period_value"] ?? 0) * ((string?)p["period_unit"] == "year" ? 12 : 1);
            var floor = ((int?)p["floor_value"] ?? 0) * ((string?)p["floor_unit"] == "year" ? 12 : 1);
            Assert.True(months == 36 && floor == 36 && (string?)p["basis"] == "regulation", $"36 months, floor 36, regulation: {p.ToJsonString()}");
        }

        foreach (var t in Items(root, "record_types").Select(t => (string?)t["code"]))
            Assert.True(policies.Any(p => (string?)p["record_type"] == t), $"REF-64: record type {t} has a retention policy");
        foreach (var t in new[] { "refrigerant_transaction", "refrigerant_cylinder", "refrigerant_cylinder_event", "work_order", "qualification_status_history" })
            Assert.True(policies.Any(p => (string?)p["record_type"] == t), $"REF-64 / spec 3.2: {t} has a retention policy");
        Assert.True(policies.Count(p => (string?)p["record_type"] is "refrigerant_retrofit" or "appliance_retirement_disposal" && ((int?)p["clock_slot"] ?? 1) == 2) == 2,
            "REF-64: slot 2 for refrigerant_retrofit and appliance_retirement_disposal via the linked appliance");
    }

    // ------------------------------------------------------------------------------------------- REF-65 regulated scan

    [Fact] // REF-65-AC5 / Y5: every record type is regulated with a layout, lock_on_signing and a closing status except ald_alert
    public void RegulatedScan_GivenShippedFile_WhenRead_ThenEveryTypeRegulatedExceptAlert()
    {
        var root = Hvac();
        var layouts = Items(root, "record_layouts");
        foreach (var t in Items(root, "record_types"))
        {
            var code = (string?)t["code"];
            if (code == "ald_alert") continue;
            Assert.True((bool?)t["regulated"] == true, $"REF-65: {code} is regulated");
            var mine = layouts.Where(l => (string?)l["record_type_code"] == code).ToList();
            Assert.True(mine.Count > 0, $"REF-65: {code} has a layout");
            Assert.All(mine, l => Assert.True((bool?)l["lock_on_signing"] == true, $"REF-65: {code} v{l["layout_version"]} declares lock_on_signing"));
            Assert.All(mine, l => Assert.Contains((l["statuses"] as JsonArray ?? []).OfType<JsonObject>(), s => (bool?)s["closing"] == true));
        }
    }

    [Fact] // REF-65 / spec 4.4: the work-order type of every leak template is regulated (ref_repair ships not regulated)
    public void LeakOrderTypes_GivenShippedFile_WhenRead_ThenRegulated()
    {
        var root = Hvac();
        var types = Items(root, "work_order_types").ToDictionary(t => (string?)t["code"] ?? string.Empty);
        foreach (var tp in Items(root, "work_order_templates").Where(t => LeakTemplates.Contains((string?)t["code"])))
        {
            var type = (string?)tp["type_code"] ?? (string?)tp["work_order_type"] ?? string.Empty;
            Assert.True(types.TryGetValue(type, out var t) && (bool?)t["regulated"] == true, $"REF-65: template {tp["code"]} uses a regulated type ({type})");
        }
    }

    [Fact] // REF-65 / PLT-58: the pack ships no rules content and no rule trigger or action names a record type of the pack
    public void Rules_GivenShippedFile_WhenRead_ThenNoRuleContent()
    {
        var root = Hvac();
        Assert.Null(root["content"]?["rules"]);
        Assert.Null(root["content"]?["automation_rules"]);
    }

    // ------------------------------------------------------------------------------------------- REF-60 / 63 stamp fields

    [Fact] // REF-60 / REF-63-AC5 / Y4: every performer-bearing layout declares performer (user_ref), performer_cert (stamp, immutable), supervisor (user_ref, never required) and supervisor_cert (stamp, immutable)
    public void StampFields_GivenPerformerBearingLayouts_WhenRead_ThenFourFields()
    {
        var bearing = Items(Hvac(), "record_layouts").Where(l => (l["fields"] as JsonArray ?? []).OfType<JsonObject>()
            .Any(f => (string?)f["kind"] == "user_ref" && (string?)f["code"] is "technician" or "performed_by" or "performer")).ToList();
        Assert.NotEmpty(bearing);
        foreach (var l in bearing)
        {
            var f = (l["fields"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(x => (string?)x["code"] ?? string.Empty);
            var what = $"{l["record_type_code"]} v{l["layout_version"]}";
            Assert.True(f.TryGetValue("performer", out var p) && (string?)p["kind"] == "user_ref", $"{what}: performer user_ref");
            Assert.True(f.TryGetValue("supervisor", out var s) && (string?)s["kind"] == "user_ref" && (bool?)s["required"] != true && s["required_at"] is null, $"{what}: supervisor optional");
            foreach (var c in new[] { "performer_cert", "supervisor_cert" })
                Assert.True(f.TryGetValue(c, out var x) && (string?)x["kind"] == "stamp" && (bool?)x["immutable"] == true, $"{what}: {c} kind stamp, immutable");
        }
    }

    // ------------------------------------------------------------------------------------------- REF-66 packet content

    [Fact] // REF-66 / spec 8.1: the appliance class carries pack_config.appliance_file with the 15 sections in order, the record types and the cover facts
    public void ApplianceFile_GivenShippedClass_WhenRead_ThenSectionsAndCover()
    {
        var cls = Items(Hvac(), "asset_classes").First(c => (string?)c["code"] == "refrigerant_appliance");
        var file = cls["pack_config"]?["appliance_file"] as JsonObject;
        Assert.True(file is not null, "spec 8.1: appliance_file ships");
        Assert.Equal(ApplianceSections, (file!["sections"] as JsonArray ?? []).Select(x => (string?)x ?? string.Empty).ToArray());
        Assert.Contains("refrigerant_exceedance", file["record_types"]?["leaks_tests"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("source_retire_date", file["cover_facts"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // REF-61 / F1344: the report ref_assignment_warnings on source pack_assignment_warnings and the tile refrigerant.cert_warnings
    public void Dashboard_GivenShippedFile_WhenRead_ThenReportAndTile()
    {
        var root = Hvac();
        Assert.Contains(Items(root, "report_definitions"), r => (string?)r["code"] == "ref_assignment_warnings" && r.ToJsonString().Contains("pack_assignment_warnings", StringComparison.Ordinal));
        Assert.Contains(Items(root, "dashboard_tiles"), t => (string?)t["code"] == "refrigerant.cert_warnings");
    }

    // ------------------------------------------------------------------------------------------- code scans

    [Fact] // Y3 / spec 7: the four new events are three-segment string constants under backend/src and catalog rows
    public void Events_GivenR6_WhenScanned_ThenConstantsAndCatalog()
    {
        var code = Code(".");
        var catalog = ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty;
        foreach (var e in R6Events)
        {
            Assert.Contains($"\"{e}\"", code, StringComparison.Ordinal);
            Assert.Contains($"`{e}`", catalog, StringComparison.Ordinal);
            Assert.Equal(3, e.Split('.').Length);
        }
    }

    [Fact] // REF-59 / spec 11 risk 1: one holding rule: QualificationStatus.Holds exists and no reader tests "not revoked" as held
    public void Holds_GivenSource_WhenScanned_ThenOneHoldingRule()
    {
        var code = Strip(Code("Wrenchwell.Modules.Identity", "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Fleet"));
        Assert.Matches(new Regex(@"public\s+static\s+bool\s+Holds\s*\("), code);
        Assert.DoesNotMatch(new Regex(@"Status\s*!=\s*QualificationStatus\.Revoked"), code);
    }

    [Fact] // spec 6: the suspend and reinstate routes name qualifications.administer and an operation id; the history and as-at reads name qualifications.view
    public void Routes_GivenEndpoints_WhenScanned_ThenRightsAndOperationId()
    {
        var api = Code("Wrenchwell.Api");
        foreach (var r in new[] { "suspend", "reinstate" })
            Assert.Matches(new Regex($@"""/qualifications/\{{id:guid\}}/{r}""[\s\S]{{0,600}}?Actions\.Administer\)[\s\S]{{0,80}}?RequiresOperationId\(\)"), api);
        Assert.Matches(new Regex(@"""/qualifications/\{id:guid\}/status-history""[\s\S]{0,400}?Actions\.View"), api);
        Assert.Matches(new Regex(@"""/users/\{id:guid\}/certification-as-at""[\s\S]{0,400}?Actions\.View"), api);
    }

    [Fact] // REF-59 / REF-60 / F1352: no caller of the suspend or reinstate service or the stamper in the Worker, Imports or Automation code
    public void Callers_GivenWorkerImportsAutomation_WhenScanned_ThenNoStatusOrStampCalls()
    {
        var code = Strip(Code("Wrenchwell.Worker", "Wrenchwell.Modules.Imports", "Wrenchwell.Modules.Automation"));
        Assert.DoesNotMatch(new Regex(@"\b(SuspendAsync|ReinstateAsync)\s*\("), code);
        Assert.DoesNotMatch(new Regex(@"IPerformerQualificationStamper"), code);
    }

    [Fact] // spec 1: no hvac_refrigerant literal in the new generic glue (stamper, anchors, packet, gate)
    public void Glue_GivenGenericFiles_WhenScanned_ThenNoPackLiteral()
    {
        var files = Run14RoundR1Tests.Files(Src, "*.cs").Where(f => Path.GetFileName(f) is var n && (n.StartsWith("PerformerQualificationStamper", StringComparison.Ordinal)
            || n.StartsWith("QualificationStatusHistory", StringComparison.Ordinal) || n == "RetentionAnchors.cs" || n == "QualificationGate.cs" || n == "PackR6Rules.cs")).ToList();
        Assert.Contains(files, f => Path.GetFileName(f).StartsWith("PerformerQualificationStamper", StringComparison.Ordinal));
        foreach (var f in files) Assert.DoesNotContain("hvac_refrigerant", Strip(File.ReadAllText(f)), StringComparison.Ordinal);
    }

    private static readonly Regex RevokedCompare = new(@"\.Status\s*[!=]=\s*(QualificationStatus\.Revoked\b|""revoked""|\w+\.Revoked\b|RevokedQualification\b|Revoked\b)");

    private static readonly string[] GatingModules =
    [
        "Wrenchwell.Modules.Assets", "Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Scheduling", "Wrenchwell.Modules.Planning", "Wrenchwell.Modules.Work",
        "Wrenchwell.Modules.Refrigerant", "Wrenchwell.Modules.Reporting",
    ];

    /// <summary>"path:line: text" of the lines in files that read qualifications and compare a Status to revoked.</summary>
    private static List<string> RevokedHits(IEnumerable<(string Path, string Text)> files) =>
        [.. files.Where(f => f.Text.Contains("Qualification", StringComparison.Ordinal))
            .SelectMany(f => f.Text.Split('\n').Select((l, n) => (f.Path, Line: n + 1, l)).Where(x => RevokedCompare.IsMatch(x.l)))
            .Select(x => $"{x.Path}:{x.Line}: {x.l.Trim()[..Math.Min(120, x.l.Trim().Length)]}")];

    [Fact] // R6-1 (Orchestrator review, red first, QA H27; scoped by the Developer): in the GATING modules outside Identity (Assets, Retention, Scheduling, Planning, Work, Refrigerant, Reporting) no qualification Status is compared to revoked (QualificationStatus.Revoked, a local Revoked constant or the literal "revoked"): a suspended qualification must not count as held by a "not revoked" test; QualificationStatus.Holds decides. Identity's own terminal-state guards stay out of the scan
    public void R6_1_GivenGatingModules_WhenScanned_ThenNoRevokedComparison()
    {
        var files = GatingModules.Where(d => Directory.Exists(Path.Combine(Src, d))).SelectMany(d => Run14RoundR1Tests.Files(Path.Combine(Src, d), "*.cs"))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path: Path.GetRelativePath(Src, f), Text: Strip(File.ReadAllText(f)))).ToList();
        Assert.True(files.Count > 50, $"detector control: the gating modules are read ({files.Count} files)");
        var hits = RevokedHits(files);
        Assert.True(hits.Count == 0, "R6-1: use QualificationStatus.Holds instead of a revoked comparison:\n" + string.Join("\n", hits));
    }

    [Fact] // R6-1 planted control: the detector finds each revoked comparison form in a qualification reader and passes a Holds call
    public void R6_1_GivenPlantedComparisons_WhenScanned_ThenEachFound()
    {
        var planted = new (string, string)[]
        {
            ("a.cs", "var held = db.Set<Qualification>().Where(q => q.Status != \"revoked\");"),
            ("b.cs", "var held = db.Set<Qualification>().Where(q => q.Status != QualificationStatus.Revoked);"),
            ("c.cs", "var held = db.Set<Qualification>().Where(q => q.Status != InspectionR12Values.Revoked);"),
            ("d.cs", "var held = db.Set<Qualification>().Where(q => QualificationStatus.Holds(q.Status, q.EndedOn, q.ExpiresOn, day));"),
        };
        Assert.Equal(["a.cs", "b.cs", "c.cs"], RevokedHits(planted).Select(h => h.Split(':')[0]).ToArray());
    }
}
