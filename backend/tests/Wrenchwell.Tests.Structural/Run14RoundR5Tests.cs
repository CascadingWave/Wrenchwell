using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 14 R5 (QA H23, red first): structural checks of Pack C round R5 (REF-48 to REF-58; Functional Spec Refrigerant R5 sections 2, 4, 5, 7,
/// 8, 9 structural row; Addendum RR18 to RR22). Missing files make a test FAIL with a message, never throw. QA decisions (each lives here
/// once; the Developer honours them or raises them):
/// Y1. Migrations: the R5 files are every Sql/M&lt;nnn&gt;_*.sql with nnn &gt;= 243 (H22 writes them in parallel from M243; the spec's proposed M260 is
///     superseded), each a Migrations.cs class and a migrations.lock.json line, relaxing or additive only (no DROP TABLE/COLUMN, no DELETE
///     grant), together relaxing app.asset_disposal_decision to blocker_kind pm_cycle and decision kept_open (M212 stays frozen).
/// Y2. Content is pack and content version 1.0.4 (R4 shipped 1.0.3; the spec's 1.0.5 is superseded) and carries the spec 2.3 items.
/// Y3. New events (spec 7) are three-segment string constants somewhere under backend/src and backticked rows of docs/audit/event-catalog.md.
/// Y4. The R5 generic glue files are the files under backend/src whose names start with PackRecordEffect, SignPrecondition, PackWarningRule,
///     RetireGuard, RegulatedPmCycleGuard, InspectionSchedule, ReleaseWindow, InspectionBand, ChronicLeaker, AldAlert, EligibleSigner,
///     DataPackage or SigningTemplate (spec 4 names); the generic ones (PackRecordEffect, SignPrecondition, PackWarningRule, RetireGuard,
///     RegulatedPmCycleGuard, SigningTemplate, DataPackage) carry no pack word (spec 1 "nothing in core code branches on the pack id").
/// </summary>
public sealed class Run14RoundR5Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static JsonObject Hvac() => (JsonNode.Parse(File.ReadAllText(Run14RoundR1Tests.HvacFile)) as JsonObject)!;

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static JsonObject? Item(JsonObject root, string key, string code) =>
        Items(root, key).FirstOrDefault(i => (string?)i["code"] == code || (string?)i["record_type_code"] == code || (string?)i["name"] == code);

    private static List<string> R5SqlFiles() => !Directory.Exists(SqlDir) ? [] :
        [.. Directory.GetFiles(SqlDir, "M*.sql").Where(f => Regex.Match(Path.GetFileName(f), @"^M(\d{3})_").Groups[1].Value is { Length: 3 } n && int.Parse(n, System.Globalization.CultureInfo.InvariantCulture) is >= 243 and <= 245)]; // Run 14 R6 (H26, disclosed amendment): R5 shipped M243 to M245; R6 starts at M246 and has its own scan

    private static string R5Sql() => string.Join("\n", R5SqlFiles().Select(File.ReadAllText));

    public static readonly string[] R5Types =
    [
        "inspection_schedule_start", "inspection_schedule_release", "leak_inspection", "ald_audit_record", "ald_calibration_record", "ald_alert", "retrofit_retirement_plan",
        "plan_relief_request", "schedule_extension_request", "chronic_leaker_report_statement", "epa_submission", "appliance_retirement_disposal",
    ];

    private static readonly string[] R5Events =
    [
        "records.inspectionschedule.started", "records.inspectionschedule.released", "records.packeffect.applied", "records.aldalert.resolved", "records.epasubmission.recorded",
        "calculations.chronicleaker.batch_run", "assets.retire.blocked",
    ];

    private static readonly string[] R5Prefixes =
    [
        "PackRecordEffect", "SignPrecondition", "PackWarningRule", "RetireGuard", "RegulatedPmCycleGuard", "InspectionSchedule", "ReleaseWindow", "InspectionBand", "ChronicLeaker", "AldAlert",
        "EligibleSigner", "DataPackage", "SigningTemplate",
    ];

    private static readonly string[] GenericPrefixes = ["PackRecordEffect", "SignPrecondition", "PackWarningRule", "RetireGuard", "RegulatedPmCycleGuard", "SigningTemplate", "DataPackage"];

    private static List<(string Path, string Text)> CodeStarting(params string[] prefixes) =>
        [.. Run14RoundR1Tests.Files(Src, "*.cs").Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && prefixes.Any(x => Path.GetFileName(f).StartsWith(x, StringComparison.Ordinal)))
            .Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f)))];

    private static string Strip(string code) => Regex.Replace(Regex.Replace(code, @"//[^\n]*", string.Empty), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    // ------------------------------------------------------------------------------------------- Y1 migrations

    [Fact] // spec 2.2 / Y1: at least one R5 migration exists from M243; each is a Migrations.cs class (Group) and a migrations.lock.json line
    public void Migrations_GivenR5Files_WhenLockAndMigrationsRead_ThenRegistered()
    {
        var files = R5SqlFiles();
        Assert.True(files.Count > 0, "Y1: the R5 SQL migrations (M243 and later) exist");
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

    [Fact] // spec 2.2 (M260 of the spec) / REF-58: the R5 SQL relaxes asset_disposal_decision: blocker_kind admits pm_cycle (keeping clock, out_of_service, out_of_service_order) and decision admits kept_open (keeping closed_with_reason, ended_by_owner_change)
    public void DecisionChecks_GivenR5Sql_WhenRead_ThenRelaxedKeepingOldValues()
    {
        var sql = R5Sql();
        Assert.Contains("asset_disposal_decision", sql, StringComparison.Ordinal);
        foreach (var v in new[] { "'pm_cycle'", "'clock'", "'out_of_service'", "'out_of_service_order'", "'kept_open'", "'closed_with_reason'", "'ended_by_owner_change'" })
            Assert.Contains(v, sql, StringComparison.Ordinal);
    }

    [Fact] // spec 2.2 / RS: the R5 SQL is additive or relaxing only: no DROP TABLE, DROP COLUMN, TRUNCATE or DELETE grant; no data change (UPDATE or DELETE FROM)
    public void Sql_GivenR5Files_WhenScanned_ThenAdditiveOrRelaxingOnly()
    {
        var sql = Strip(R5Sql());
        Assert.False(string.IsNullOrWhiteSpace(sql), "Y1: the R5 SQL exists");
        foreach (var bad in new[] { @"\bDROP\s+TABLE\b", @"\bDROP\s+COLUMN\b", @"\bTRUNCATE\b", @"GRANT[^;]*\bDELETE\b", @"\bDELETE\s+FROM\b", @"\bUPDATE\s+app\." })
            Assert.DoesNotMatch(new Regex(bad, RegexOptions.IgnoreCase), sql);
    }

    // ------------------------------------------------------------------------------------------- Y2 content

    [Fact] // Y2 / spec 2.3: pack and content version 1.0.4 (one bump for R5 after R4's 1.0.3)
    public void Content_GivenShippedFile_WhenRead_ThenVersion104()
    {
        var root = Hvac();
        Assert.Equal("1.0.6", (string?)root["pack"]?["version"] ?? (string?)root["pack"]?["content_version"]); // Run 14 R7 (H32, disclosed): 1.0.6 from R7 (RC1) // Run 14 R6 (H29, disclosed): the cumulative file is 1.0.5 from R6 (RC1)
    }

    [Fact] // spec 2.3: the twelve R5 record types ship with a layout each; ald_alert is the ONLY non-regulated R5 type (RR19); every other R5 type is regulated
    public void RecordTypes_GivenShippedFile_WhenRead_ThenTwelveWithLayoutsAndOneUnregulated()
    {
        var root = Hvac();
        foreach (var t in R5Types)
        {
            var type = Item(root, "record_types", t);
            Assert.True(type is not null, $"spec 2.3: record type {t} ships");
            Assert.True(Items(root, "record_layouts").Any(l => (string?)l["record_type_code"] == t), $"spec 2.4: a layout of {t} ships");
            var regulated = type!["regulated"] is JsonValue v && v.GetValue<bool>();
            Assert.True(regulated == (t != "ald_alert"), $"RR19: {t} regulated={regulated}");
        }
    }

    [Fact] // REF-57-AC7 / spec 8 RS signatures: every regulated layout of the REF pack declares slot_signers, restrict_signing_to_templates, or signing_open with a reason
    public void Layouts_GivenRegulatedRefTypes_WhenScanned_ThenSignerDeclared()
    {
        var root = Hvac();
        var regulated = Items(root, "record_types").Where(t => t["regulated"] is JsonValue v && v.GetValue<bool>()).Select(t => (string?)t["code"]).ToHashSet();
        var missing = new List<string>();
        foreach (var l in Items(root, "record_layouts").Where(l => regulated.Contains((string?)l["record_type_code"])))
        {
            var ok = l["slot_signers"] is not null || l["restrict_signing_to_templates"] is JsonArray { Count: > 0 }
                || (l["signing_open"] is JsonObject o && ((string?)o["reason"])?.Trim().Length >= 10) || (l["signing_open"] is JsonValue && ((string?)l["signing_open_reason"])?.Trim().Length >= 10);
            if (!ok) missing.Add((string?)l["record_type_code"] ?? "?");
        }

        Assert.True(missing.Count == 0, "REF-57-AC7: regulated REF layouts without a declared signer: " + string.Join(", ", missing));
    }

    [Fact] // REF-53 / REF-54 / REF-55 / REF-57 / RR20: the plan, the two requests and the chronic statement restrict signing to authorized_company_official; the template grants pack_records.sign (the signing-path check reads it)
    public void Official_GivenPlanLayouts_WhenRead_ThenRestrictedToTheTemplate()
    {
        var root = Hvac();
        foreach (var t in new[] { "retrofit_retirement_plan", "plan_relief_request", "schedule_extension_request", "chronic_leaker_report_statement" })
        {
            var l = Items(root, "record_layouts").FirstOrDefault(x => (string?)x["record_type_code"] == t);
            Assert.True(l is not null, $"spec 2.4: layout of {t}");
            Assert.Contains("authorized_company_official", (l!["restrict_signing_to_templates"] as JsonArray ?? []).Select(x => (string?)x));
        }

        var template = Item(root, "role_templates", "authorized_company_official");
        Assert.True(template is not null, "spec 2.3: role template authorized_company_official ships");
        Assert.Contains(template!["grants"] as JsonArray ?? [], g => (string?)g?["area"] == "pack_records" && (string?)g?["verb"] == "sign");
    }

    [Fact] // REF-48 / REF-50 / spec 2.3: four regulated PM definitions (inspection quarterly 3 months, annual 12 months with target flags and reset_from_completion; ALD audit and calibration 12 months with activation_date_source), completion sources naming the R5 records, citations
    public void PmDefinitions_GivenShippedFile_WhenRead_ThenFourRegulated()
    {
        var root = Hvac();
        foreach (var (code, months, source, flag) in new[]
                 {
                     ("ref_inspection_quarterly", 3, "leak_inspection", "ref_inspect_quarterly"), ("ref_inspection_annual", 12, "leak_inspection", "ref_inspect_annual"),
                     ("ref_ald_audit", 12, "ald_audit_record", (string?)null), ("ref_ald_calibration", 12, "ald_calibration_record", null),
                 })
        {
            var pm = Item(root, "pm_definitions", code);
            Assert.True(pm is not null, $"spec 2.3: pm_definitions {code}");
            Assert.True(pm!["regulated"] is JsonValue r && r.GetValue<bool>(), $"{code} regulated");
            Assert.True(pm["regulatory"] is JsonValue g && g.GetValue<bool>(), $"{code} regulatory (the tracker lists it)");
            Assert.Equal(months, (int?)pm["hard_max_value"]);
            Assert.Equal(months, (int?)pm["interval_value"]);
            Assert.Equal("months", (string?)pm["hard_max_unit"]);
            Assert.Contains(source, pm["completion_sources"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace((string?)pm["citation"]), $"{code} citation");
            if (flag is not null)
            {
                Assert.Equal(flag, (string?)pm["target_flag"]);
                Assert.Equal("reset_from_completion", (string?)pm["early_completion_rule"]);
            }
            else
            {
                Assert.Contains("ald_install_date", pm["activation_date_source"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
            }
        }
    }

    [Fact] // spec 2.3: the two protected flag definitions, the ALD class with retire guards, the appliance class retire guards and verb, and the five attributes (source_retire_date protected)
    public void FlagsClassesAttributes_GivenShippedFile_WhenRead_ThenSpecItems()
    {
        var root = Hvac();
        foreach (var f in new[] { "ref_inspect_quarterly", "ref_inspect_annual" })
        {
            var item = Item(root, "flag_definitions", f);
            Assert.True(item is not null, $"spec 2.3: flag {f}");
            Assert.True(item!["protected"] is JsonValue p && p.GetValue<bool>(), $"{f} protected");
        }

        foreach (var cls in new[] { "refrigerant_ald", "refrigerant_appliance" })
        {
            var c = Item(root, "asset_classes", cls);
            Assert.True(c is not null, $"spec 2.3: asset class {cls}");
            var guards = c!["pack_config"]?["retire_guards"]?.ToJsonString() ?? string.Empty;
            Assert.Contains("open_regulated_clock", guards, StringComparison.Ordinal);
            Assert.Contains("open_regulated_pm_cycle", guards, StringComparison.Ordinal);
            Assert.NotNull(c["pack_config"]?["action_verbs"]?["retire"]);
        }

        foreach (var a in new[] { "ald_type", "ald_install_date", "ald_installer", "ald_instructions_ref", "source_retire_date" })
            Assert.True(Item(root, "attribute_definitions", a) is not null, $"spec 2.3: attribute {a}");
        Assert.True(Item(root, "attribute_definitions", "source_retire_date")!["protected"] is JsonValue sp && sp.GetValue<bool>(), "source_retire_date protected (RR22)");
    }

    [Fact] // spec 2.3: the nine config lists, the parts categories include covered_by_ald, the R5 rule tables, the two new 82 clock templates (ref82.plan_completion capped in months) and their review-task templates, the four notification types
    public void ListsRulesClocksNotices_GivenShippedFile_WhenRead_ThenSpecItems()
    {
        var root = Hvac();
        foreach (var l in new[]
                 {
                     "ref_inspection_methods", "ref_parts_not_inspected_categories", "ref_ald_types", "ref_ald_coupling_kinds", "ref_alert_close_reasons", "ref_plan_trigger_kinds",
                     "ref_epa_notice_kinds", "ref_submission_channels", "ref_retire_reasons",
                 })
            Assert.True(Item(root, "config_lists", l) is not null, $"spec 2.3: config list {l}");
        Assert.Contains("covered_by_ald", Item(root, "config_lists", "ref_parts_not_inspected_categories")!.ToJsonString(), StringComparison.Ordinal);
        foreach (var rs in new[] { "refrigerant.rule.84_106.inspection_bands", "refrigerant.rule.82_157.inspection_bands", "refrigerant.rule.84_106.release_window", "refrigerant.rule.84_106.ald" })
            Assert.True(Item(root, "ruleSets", rs) is not null, $"spec 2.3: ruleSet {rs}");
        var plan82 = Item(root, "clock_templates", "ref82.plan_completion");
        Assert.True(plan82 is not null, "spec 2.3: clock template ref82.plan_completion");
        Assert.Equal("capped", (string?)plan82!["kind"]);
        Assert.Equal(13, (int?)plan82["cap_months"]);
        Assert.True(Item(root, "clock_templates", "ref82.chronic_report") is not null, "spec 2.3: clock template ref82.chronic_report");
        foreach (var r in new[] { "ref82.plan_completion_review", "ref82.chronic_report_review" })
            Assert.True(Item(root, "review_task_templates", r) is not null, $"spec 2.3: review task template {r}");
        foreach (var n in new[] { "ref_followup_passed_start_schedule", "ref_inspection_due", "ref_ald_overdue", "ref_chronic_run_due" })
            Assert.True(Item(root, "notification_types", n) is not null, $"spec 2.3: notification type {n}");
        foreach (var s in new[] { "refrigerant.84_106.chronic_leaker", "refrigerant.82_157.chronic_leaker" })
            Assert.True(Item(root, "calculation_parameter_sets", s) is not null, $"spec 2.3: parameter set {s}");
        Assert.True(Item(root, "report_definitions", "ref_ald_advisory") is not null && Item(root, "report_definitions", "ref_chronic_leakers") is not null, "spec 2.3: report definitions");
        Assert.True(Item(root, "dashboard_tiles", "refrigerant.chronic_due") is not null, "spec 2.3: tile refrigerant.chronic_due");
        Assert.Contains(Items(root, "retention_policies"), p => p.ToJsonString().Contains("appliance_retirement_disposal", StringComparison.Ordinal)
                                                                && p.ToJsonString().Contains("circuit_unusable_date", StringComparison.Ordinal));
    }

    [Fact] // REF-50-AC7 / RR4: the sensor checklist is a starter whose figures are text items each carrying a citation; no Calculations, Retention or Scheduling code compares a reading with ppm figures
    public void SensorChecklist_GivenContentAndCode_WhenScanned_ThenTextOnlyNeverEvaluated()
    {
        var root = Hvac();
        var cl = Item(root, "checklist_templates", "ref_ald_sensor_checklist");
        Assert.True(cl is not null, "spec 2.3: checklist ref_ald_sensor_checklist ships");
        Assert.True(cl!["starter"] is JsonValue s && s.GetValue<bool>(), "the checklist is marked starter");
        var items = (cl["items"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        Assert.NotEmpty(items);
        Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace((string?)i["citation"]), $"each sensor item carries a citation: {i.ToJsonString()}"));
        foreach (var project in new[] { "Wrenchwell.Modules.Calculations", "Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Scheduling" })
        {
            foreach (var f in Run14RoundR1Tests.Files(Path.Combine(Src, project), "*.cs"))
                Assert.DoesNotMatch(new Regex(@"\bppm\b", RegexOptions.IgnoreCase), Strip(File.ReadAllText(f)));
        }
    }

    [Fact] // RR4 tripwire / spec 2.3: the structure-only pattern \b8[24]\.\d{3} appears only inside citation properties of the shipped file
    public void Tripwire_GivenShippedFile_WhenScanned_ThenSectionNumbersOnlyInCitations()
    {
        var hits = new List<string>();
        void Walk(JsonNode? n, string at)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var (k, v) in o)
                    {
                        if (k is "citation" or "unverifiedReason" or "summary") continue;
                        Walk(v, at + "." + k);
                    }

                    break;
                case JsonArray a:
                    for (var i = 0; i < a.Count; i++) Walk(a[i], $"{at}[{i}]");
                    break;
                case JsonValue v when v.TryGetValue<string>(out var s) && Regex.IsMatch(s, @"\b8[24]\.\d{3}"):
                    hits.Add($"{at}: {s}");
                    break;
            }
        }

        Walk(Hvac()["content"], "content");
        Assert.True(hits.Count == 0, "RR4: section numbers outside citation: " + string.Join(" | ", hits.Take(10)));
    }

    [Fact] // spec 8 RS wording / REF-56 / REF-54: no R5 content string or refrigerant UI string claims compliance, certification by the product, EPA approval or filing
    public void Wording_GivenContentAndStrings_WhenScanned_ThenNoClaim()
    {
        var root = Hvac();
        var r5 = string.Join("\n", Items(root, "record_layouts").Where(l => R5Types.Contains((string?)l["record_type_code"])).Select(l => l.ToJsonString())
            .Concat(Items(root, "notification_types").Where(n => ((string?)n["code"] ?? string.Empty) is "ref_followup_passed_start_schedule" or "ref_inspection_due" or "ref_ald_overdue" or "ref_chronic_run_due")
                .Select(n => n.ToJsonString())));
        Assert.False(string.IsNullOrWhiteSpace(r5), "the R5 layouts ship");
        var strings = ReadOrNull(Path.Combine(RepoRoot, "frontend", "src", "app", "core", "strings", "refrigerant.ts")) ?? string.Empty;
        foreach (var bad in new[] { @"\bcompliant\b", @"approved by (the )?EPA", @"\bfiled (with|by)\b", @"\bEPA[- ]approved\b", @"\bcertified compliant\b", @"\bnon-compliant\b" })
        {
            Assert.DoesNotMatch(new Regex(bad, RegexOptions.IgnoreCase), r5);
            Assert.DoesNotMatch(new Regex(bad, RegexOptions.IgnoreCase), strings);
        }

        Assert.Contains("not a filing", root.ToJsonString(), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Y3 events

    [Fact] // spec 7 / Y3: the seven R5 events are string constants under backend/src and backticked rows of the event catalog
    public void Events_GivenR5_WhenConstantsAndCatalogRead_ThenAllSeven()
    {
        var code = string.Join("\n", Run14RoundR1Tests.Files(Src, "*.cs").Where(f => f.Contains("Contracts", StringComparison.Ordinal) || f.Contains("Events", StringComparison.Ordinal))
            .Select(File.ReadAllText));
        var catalog = ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty;
        foreach (var e in R5Events)
        {
            Assert.Contains($"\"{e}\"", code, StringComparison.Ordinal);
            Assert.Contains($"`{e}`", catalog, StringComparison.Ordinal);
        }
    }

    // ------------------------------------------------------------------------------------------- routes

    [Fact] // spec 5: the six new routes map with .Requires on the same statement and appear in openapi.v1.json; the changelog has an additive R5 entry
    public void Routes_GivenEndpoints_WhenScanned_ThenRequiresAndOpenApi()
    {
        var endpoints = string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Api", "Endpoints"), "*.cs").Select(File.ReadAllText));
        var statements = endpoints.Split(';');
        var openapi = ReadOrNull(Path.Combine(RepoRoot, "docs", "api", "openapi.v1.json")) ?? string.Empty;
        foreach (var (route, api) in new[]
                 {
                     ("inspection-schedule", "/api/v1/assets/{id}/inspection-schedule"), ("/ald-alerts/", "/api/v1/ald-alerts/{recordId}/resolve") /* H25 disclosed: "/resolve" also matches the Run 13 sync-conflicts route */, ("chronic-leakers", "/api/v1/refrigerant/chronic-leakers"),
                     ("chronic-leakers/runs", "/api/v1/refrigerant/chronic-leakers/runs"), ("eligible-signers", "/api/v1/pack-record-types/{code}/eligible-signers"),
                     ("retire-blockers", "/api/v1/assets/{id}/retire-blockers"),
                 })
        {
            var mapped = statements.Where(s => s.Contains(route, StringComparison.Ordinal) && Regex.IsMatch(s, @"\.Map(Get|Post)\(")).ToList();
            Assert.True(mapped.Count > 0, $"spec 5: a route containing {route} is mapped");
            Assert.All(mapped, s => Assert.Contains(".Requires", s, StringComparison.Ordinal));
            Assert.Matches(new Regex("\"" + Regex.Replace(Regex.Escape(api), @"\\\{[^}]+\}", @"\{[^}]+\}") + "\""), openapi);
        }

        var changelog = ReadOrNull(Path.Combine(RepoRoot, "docs", "api", "CHANGELOG.md")) ?? string.Empty;
        Assert.Contains("inspection-schedule", changelog, StringComparison.Ordinal);
    }

    [Fact] // spec 5 / RR27: the verb release_schedule is added to the refrigerant area (Actions and AreaActions) by R5
    public void Verb_GivenAccessContracts_WhenRead_ThenReleaseSchedule()
    {
        var access = string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Modules.Access.Contracts"), "*.cs").Select(File.ReadAllText));
        Assert.Contains("release_schedule", access, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Y4 code

    [Fact] // spec 4 / Y4: the R5 code files exist (record effects, sign preconditions, the chronic calculation, the retire guard)
    public void Code_GivenR5_WhenListed_ThenSpecPiecesExist()
    {
        var files = CodeStarting(R5Prefixes).Select(f => Path.GetFileName(f.Path)).ToList();
        foreach (var p in new[] { "PackRecordEffect", "SignPrecondition", "ChronicLeaker", "RegulatedPmCycleGuard" })
            Assert.True(files.Any(f => f.StartsWith(p, StringComparison.Ordinal)), $"Y4: a file starting with {p} exists (spec 4): {string.Join(", ", files)}");
    }

    [Fact] // spec 4 / 9 structural: no float or double in the chronic-leaker calculation files (exact decimal; the float scan is extended to them)
    public void Chronic_GivenCalculationFiles_WhenScanned_ThenNoFloatOrDouble()
    {
        var files = CodeStarting("ChronicLeaker");
        Assert.True(files.Count > 0, "spec 4: ChronicLeaker* files exist");
        foreach (var (path, text) in files)
            Assert.DoesNotMatch(new Regex(@"\b(float|double|Single|Double)\b|\bMath\.(Round|Floor|Ceiling)\("), Strip(text));
    }

    [Fact] // spec 1 / Y4: the generic glue carries no pack word (no refrigerant, hvac, ref84, ref82, ald, epa literal): opt-in by layout or class data only
    public void Glue_GivenGenericFiles_WhenScanned_ThenNoPackWord()
    {
        var files = CodeStarting(GenericPrefixes);
        Assert.True(files.Count > 0, "Y4: the generic R5 glue files exist");
        foreach (var (path, text) in files)
            Assert.DoesNotMatch(new Regex(@"""[^""]*(refrigerant|hvac|ref8[24]|\bald_|epa_|leak_inspection)[^""]*""", RegexOptions.IgnoreCase), Strip(text));
    }

    [Fact] // spec 9 structural / F1352: no Worker, Imports, Automation, Rules or AI code references the record-effect or chronic batch services (jobs open tasks, never write a regulated record)
    public void Callers_GivenNonPersonProjects_WhenScanned_ThenNoEffectOrChronicCaller()
    {
        var roots = Directory.GetDirectories(Src).Where(d => Regex.IsMatch(Path.GetFileName(d), @"Worker|Import|Automation|Rules|\.Ai\b|Ai$")).ToList();
        foreach (var f in roots.SelectMany(r => Run14RoundR1Tests.Files(r, "*.cs")))
            Assert.DoesNotMatch(new Regex(@"\b(PackRecordEffects?|ChronicLeakerBatchService|SignPreconditions?)\b"), File.ReadAllText(f));
    }

    [Fact] // spec 8 RS no egress / REF-56-AC7: the R5 files make no network call and produce no PDF (the data package is HTML in ZIP plus JSON and CSV)
    public void Egress_GivenR5Files_WhenScanned_ThenNoHttpNoPdf()
    {
        var files = CodeStarting(R5Prefixes);
        var packet = Run14RoundR1Tests.Files(Src, "*.cs").Where(f => File.ReadAllText(f).Contains("data_package", StringComparison.Ordinal)).Select(f => (f, File.ReadAllText(f))).ToList();
        Assert.True(packet.Count > 0, "spec 4: the packet kind data_package is registered in code");
        foreach (var (path, text) in files.Concat(packet))
        {
            Assert.DoesNotMatch(new Regex(@"\b(HttpClient|WebRequest|IHttpClientFactory|SmtpClient)\b"), Strip(text));
            if (text.Contains("data_package", StringComparison.Ordinal)) Assert.DoesNotMatch(new Regex(@"""[^""]*\.pdf""", RegexOptions.IgnoreCase), Strip(text));
        }
    }

    // ------------------------------------------------------------------------------------------- frontend

    [Fact] // spec 6: the lazy refrigerant routes gain the R5 screens (inspections, ALD, plans, chronic leakers, EPA, retirement) each behind needs('refrigerant.*')
    public void Routes_GivenFrontend_WhenRead_ThenR5Screens()
    {
        var routes = ReadOrNull(Path.Combine(RepoRoot, "frontend", "src", "app", "features", "refrigerant", "refrigerant.routes.ts")) ?? string.Empty;
        foreach (var p in new[] { "inspections", "ald", "plans", "chronic-leakers", "epa", "retirement" })
            Assert.Contains($"'{(p is "inspections" or "retirement" ? "appliances/:id/" + p : p)}", routes, StringComparison.Ordinal);
        Assert.Contains("needs('refrigerant.", routes, StringComparison.Ordinal);
    }
}
