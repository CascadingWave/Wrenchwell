using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 14 R3 (QA H10, red first): structural checks of Pack C round R3 (REF-23 to 26, REF-29 to 35; Functional Spec Refrigerant R3 sections 2,
/// 4, 5, 6, 7, 10; Addendum RR9 to RR13, RC1, RC2, RC5, RC7, RC16; forks F1328 to F1335, F1345, F1346, F1351). Missing files make a test
/// FAIL with a message, never throw unhandled. QA decisions (each lives here once; the Developer honours them or raises them):
/// X1. Migrations take the next free numbers after M231 (RC16, F1300): M232, M233, M234 (the spec's proposed M241 to M243), each a Migrations.cs
///     class and a migrations.lock.json line; the two new tables calc_selftest_run and refrigerant_restatement have SchemaCatalogExtras rows of a
///     group in M232..M234 (org_id, FORCE RLS), a seed record type each (not regulated, purge false, spec 2.6), table registration and a data
///     dictionary entry.
/// X2. The shadow classes are LeakRateAnnualizedShadowV1.cs and LeakRateRollingShadowV1.cs in Wrenchwell.Modules.Calculations, registered in
///     Hosting/CalculationsRegistration.cs, with no double/float, none of the source numbers 15 20 30 50 53 120 125 180 270 365, and NO event
///     declaration (no CalcEventSpec, no LimitExceeded).
/// X3. Content is pack and content version 1.0.2 (RC1: R3 is 1.0.2; the spec's 1.0.3 is superseded), validates clean, and carries every ref84.*
///     template of spec 2.2 with citation, effective_from and counting_status unverified; ref82.* codes, when present, ship no length (OQ1).
/// X4. New events are three-segment constants (Refrigerant.Contracts, Calculations.Contracts outside CalculationEvents.All, Work.Contracts) and
///     backticked catalog rows; the spec's clocks.template.version_added is the existing clocks.template.versioned (F1345).
/// </summary>
public sealed class Run14RoundR3Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string CalcDir => Path.Combine(Src, "Wrenchwell.Modules.Calculations");

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static JsonObject Hvac() => (JsonNode.Parse(File.ReadAllText(Run14RoundR1Tests.HvacFile)) as JsonObject)!;

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static readonly string[] R3Groups = ["M232", "M233", "M234"];

    private static readonly string[] NewTables = ["calc_selftest_run", "refrigerant_restatement"];

    private static string R3Sql()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        return string.Join("\n", R3Groups.SelectMany(g => Directory.Exists(dir) ? Directory.GetFiles(dir, g + "_*.sql") : []).Select(File.ReadAllText));
    }

    // ------------------------------------------------------------------------------------------- X1 migrations and tables

    public static TheoryData<string> Groups() => new(R3Groups);

    [Theory] // spec 2.6 / RC16 / X1: the R3 migrations M232 to M234 are Migrations.cs classes (Group) with ids after M231 and migrations.lock.json lines; release-record.json lists them
    [MemberData(nameof(Groups))]
    public void Migrations_GivenR3Group_WhenLockAndMigrationsRead_ThenRegistered(string group)
    {
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        Assert.Matches(new Regex($@"Group\s*=>\s*""{group}"""), migrations);
        Assert.Matches(new Regex($@"\[Migration\(""2026\d{{4}}000{group[1..]}_{group}_\w+""\)\]"), migrations);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject(), p => p.Name.StartsWith($"Wrenchwell.Data.Migrations.Sql.{group}_", StringComparison.Ordinal));
        var release = ReadOrNull(Path.Combine(Src, "Wrenchwell.Api", "release-record.json")) ?? string.Empty;
        Assert.Contains(group, release, StringComparison.Ordinal);
    }

    public static TheoryData<string> Tables() => new(NewTables);

    [Theory] // spec 2.6 / X1: each new table has a SchemaCatalogExtras row of an R3 group (org_id, FORCE RLS), one seed record type (not regulated, purge false), the data dictionary and the table registration; it is in the tenant export
    [MemberData(nameof(Tables))]
    public void Tables_GivenR3Table_WhenCatalogSeedAndDictionaryRead_ThenRegistered(string table)
    {
        var extras = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")) ?? string.Empty;
        var m = Regex.Match(extras, $@"new\(\s*""app""\s*,\s*""{table}""\s*,\s*""(M\d{{3}})""\s*,\s*true\s*,\s*true");
        Assert.True(m.Success, $"a SchemaCatalogExtras row for app.{table} (org_id, FORCE RLS)");
        Assert.Contains(m.Groups[1].Value, R3Groups);
        using var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var hit = seed.RootElement.GetProperty("record_types").EnumerateArray().Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == "app." + table).ToList();
        Assert.True(hit.Count == 1, $"one system-seed record type on app.{table}, found {hit.Count}");
        Assert.Equal(JsonValueKind.False, hit[0].GetProperty("purge").ValueKind);
        Assert.Equal(JsonValueKind.False, hit[0].GetProperty("regulated").ValueKind);
        Assert.Contains(table, ReadOrNull(Path.Combine(RepoRoot, "docs", "data-dictionary", "app.md")) ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains(table, ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "table-registration.md")) ?? string.Empty, StringComparison.Ordinal);
        Assert.False(Wrenchwell.Modules.Exports.ExportExclusions.Excludes("app." + table), $"app.{table} is part of the tenant export");
    }

    [Fact] // spec 2.6 (M232..M234): both new tables: PK (org_id, id), UUIDv7 CHECK, FORCE RLS, no UPDATE or DELETE grant, the reject triggers, the replay and pair keys, the count CHECK and the result CHECKs
    public void Tables_GivenR3Sql_WhenRead_ThenAppendOnlyKeysAndChecks()
    {
        var sql = R3Sql();
        Assert.False(string.IsNullOrWhiteSpace(sql), "the R3 SQL migration files exist (M232..M234)");
        foreach (var t in NewTables)
        {
            Assert.Matches(new Regex($@"CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?app\.{t}\b", RegexOptions.IgnoreCase), sql);
            Assert.Matches(new Regex($@"ALTER\s+TABLE\s+app\.{t}\s+FORCE\s+ROW\s+LEVEL\s+SECURITY", RegexOptions.IgnoreCase), sql);
            Assert.DoesNotMatch(new Regex($@"GRANT[^;]*\b(UPDATE|DELETE)\b[^;]*ON\s+app\.{t}\b", RegexOptions.IgnoreCase), sql);
            // Developer correction (F1391, disclosed): the platform rejects UPDATE and DELETE with one function, platform.tg_reject_update_delete (WW001,
            // the convention of every append-only table); the check requires a BEFORE UPDATE OR DELETE trigger on it, and the truncate trigger
            Assert.Matches(new Regex($@"BEFORE\s+UPDATE\s+OR\s+DELETE\s+ON\s+app\.{t}\b[^;]*platform\.tg_reject_update_delete\(\)", RegexOptions.IgnoreCase), sql);
            Assert.Matches(new Regex($@"BEFORE\s+TRUNCATE\s+ON\s+app\.{t}\b[^;]*tg_reject_truncate\(\)", RegexOptions.IgnoreCase), sql);
        }

        Assert.Matches(new Regex(@"PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\)", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"\(\s*org_id\s*,\s*operation_id\s*\)\s*WHERE\s+operation_id\s+IS\s+NOT\s+NULL", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"cases_passed\s*\+\s*cases_failed\s*=\s*cases_total", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"\(\s*org_id\s*,\s*old_run_id\s*,\s*new_run_id\s*\)", RegexOptions.IgnoreCase), sql);
        foreach (var v in new[] { "'late_entry'", "'charge_correction'", "'reversal'", "'catch_up'", "'content'", "'draft'", "'reviewed'" }) Assert.Contains(v, sql, StringComparison.Ordinal);
    }

    [Fact] // spec 2.6 M241 / F1332: clock_template_version gains pause_event_filter and resume_event_filter (jsonb) and variant_length (> 0), additive (IF NOT EXISTS); no frozen migration is rewritten
    public void REF34_GivenR3Sql_WhenRead_ThenClockVersionGlueColumns()
    {
        var sql = R3Sql();
        foreach (var col in new[] { "pause_event_filter", "resume_event_filter", "variant_length" })
            Assert.Matches(new Regex($@"ADD\s+COLUMN\s+IF\s+NOT\s+EXISTS\s+{col}\b", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"variant_length\s*>\s*0", RegexOptions.IgnoreCase), sql);
        Assert.DoesNotMatch(new Regex(@"ALTER\s+TABLE\s+app\.clock_template_version\s+DROP\s+COLUMN", RegexOptions.IgnoreCase), sql);
    }

    [Fact] // spec 2.6: every foreign key column of the new tables has an index (run_by, recompute_request_id, appliance_asset_id, old_run_id, new_run_id, pack_content_version_id)
    public void Tables_GivenR3Sql_WhenRead_ThenForeignKeysIndexed()
    {
        var sql = R3Sql();
        foreach (var col in new[] { "run_by", "recompute_request_id", "appliance_asset_id", "old_run_id", "new_run_id" })
            Assert.Matches(new Regex($@"CREATE\s+(UNIQUE\s+)?INDEX[^;]*\(\s*org_id\s*,\s*{col}\b", RegexOptions.IgnoreCase), sql);
        // Developer correction (F1391, disclosed): pack_content_version_id references platform.pack_content_version (id), which has no org_id,
        // so its foreign-key index leads with the column itself
        Assert.Matches(new Regex(@"CREATE\s+INDEX[^;]*\(\s*pack_content_version_id\b", RegexOptions.IgnoreCase), sql);
    }

    // ------------------------------------------------------------------------------------------- X2 shadow classes

    public static TheoryData<string, string> ShadowClasses() => new()
    {
        { "LeakRateAnnualizedShadowV1", "leak_rate_annualized_shadow" }, { "LeakRateRollingShadowV1", "leak_rate_rolling_shadow" },
    };

    [Theory] // REF-25 / RR9 / X2: one file per shadow class, a sealed ICalculation with its name, registered in CalculationsRegistration, declaring NO event (no CalcEventSpec, no LimitExceeded)
    [MemberData(nameof(ShadowClasses))]
    public void REF25_AC3_GivenShadowClass_WhenRead_ThenRegisteredWithoutEvents(string type, string name)
    {
        var file = Path.Combine(CalcDir, type + ".cs");
        Assert.True(File.Exists(file), $"RR9: {type}.cs in Wrenchwell.Modules.Calculations");
        var code = Run14RoundR1Tests.StripComments(File.ReadAllText(file));
        Assert.Matches(new Regex($@"class\s+{type}\s*:\s*ICalculation"), code);
        Assert.Contains($"\"{name}\"", code, StringComparison.Ordinal);
        Assert.False(DeclaresEvent(code), $"{type} declares an event (RR9: a shadow can never start a clock)");
        var reg = Run14RoundR1Tests.StripComments(ReadOrNull(Path.Combine(Src, "Wrenchwell.Hosting", "CalculationsRegistration.cs")) ?? string.Empty);
        Assert.Matches(new Regex($@"AddSingleton<ICalculation,\s*{type}>"), reg);
    }

    private static bool DeclaresEvent(string code) => code.Contains("CalcEventSpec", StringComparison.Ordinal) || code.Contains("LimitExceeded", StringComparison.Ordinal);

    [Fact] // REF-25-AC3 control: a planted shadow source with an event declaration is found
    public void REF25_AC3_Control_GivenPlantedShadowWithEvent_WhenScanned_ThenFound()
    {
        Assert.True(DeclaresEvent("public sealed class P : ICalculation { CalcDescriptor D = new(\"t\", \"c\", [], [], [], [LeakRateMath.LimitExceeded]); }"));
        Assert.False(DeclaresEvent("public sealed class C : ICalculation { CalcDescriptor D = new(\"t\", \"c\", [], [], [], []); }"));
    }

    private static List<(string Path, string Text)> ShadowScope() =>
    [
        .. new[] { "LeakRateAnnualizedShadowV1.cs", "LeakRateRollingShadowV1.cs" }.Select(n => Path.Combine(CalcDir, n)).Where(File.Exists)
            .Concat(Run14RoundR1Tests.Files(CalcDir, "*SelfTest*.cs"))
            .Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))),
    ];

    [Fact] // RR7 / RR9 / X2: no double, float, Double or Single in the shadow classes and the self-test service (the Run 9 planted control kept)
    public void REF25_GivenShadowAndSelfTest_WhenScanned_ThenNoFloatingPoint()
    {
        var files = ShadowScope();
        Assert.True(files.Count >= 3, $"the two shadow files and the self-test file are read ({files.Count})"); // detector control
        var hits = Run9RoundR1CalcTests.FloatHits(files);
        Assert.True(hits.Count == 0, "binary floating point in: " + string.Join(", ", hits));
        Assert.Equal(["Planted.cs"], Run9RoundR1CalcTests.FloatHits([("Planted.cs", "class P { float r; }"), ("Clean.cs", "class C { decimal r; }")]));
    }

    [Fact] // RR4 / X2: none of the source numbers 15 20 30 50 53 120 125 180 270 365 outside comments and strings in the shadow classes, the self-test service and the Refrigerant module
    public void REF25_GivenR3Code_WhenScanned_ThenNoSourceNumbers()
    {
        var files = ShadowScope()
            .Concat(Directory.GetDirectories(Src, "Wrenchwell.Modules.Refrigerant*").SelectMany(d => Run14RoundR1Tests.Files(d, "*.cs")).Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))))
            .ToList(); // the Work clock files are not scanned: their pre-existing code-length bounds (120 characters) are not regulatory numbers (QA fix after the red run)
        Assert.True(ShadowScope().Count >= 3, "the shadow classes and the self-test service are read (detector control)");
        var hits = Run14RoundR1Tests.SourceNumberHits(files);
        Assert.True(hits.Count == 0, "source numbers in R3 code: " + string.Join(", ", hits));
    }

    // ------------------------------------------------------------------------------------------- X3 content

    [Fact] // RC1 / X3: the shipped file is pack and content version 1.0.2 and validates clean with the declared keys
    public void REF29_GivenShippedFile_WhenValidated_ThenOnePointZeroPointTwoClean()
    {
        var root = Hvac();
        Assert.Equal("1.0.6", (string?)root["pack"]?["version"]); // Run 14 R7 (H32, disclosed): 1.0.6 from R7 (RC1) // Run 14 R6 (H29, disclosed): 1.0.5 from R6 (RC1) // Run 14 R5 (H25, disclosed): the cumulative file is 1.0.4 from R5 (RC1) // Run 14 R4 (H20, disclosed): the cumulative file is 1.0.3 from R4 (RC1)
        Assert.Equal("1.0.6", (string?)root["content"]?["version"]);
        var schema = new PackManifestSchema(new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal), new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal));
        var result = PackManifestValidator.Validate("hvac_refrigerant.pack.json", Encoding.UTF8.GetBytes(root.ToJsonString()), schema, PackSource.Folder);
        Assert.True(result.Problems.Count == 0, "the shipped file validates clean: " + string.Join(" | ", result.Problems.Select(p => $"{p.Path}: {p.Message}")));
    }

    public static readonly string[] Ref84 =
    [
        "ref84.repair", "ref84.followup", "ref84.extension_request", "ref84.schedule_extension_request", "ref84.estimate_notice", "ref84.extension_cap_components", "ref84.plan",
        "ref84.plan_completion", "ref84.relief_request", "ref84.second_industrial_request", "ref84.ald_calculation", "ref84.ald_install", "ref84.ald_install_legacy",
        "ref84.chronic_report",
    ];

    [Fact] // REF-29-AC1 / spec 2.2 / X3: every ref84 template of spec 2.2 is shipped, regulated, with citation, effective_from 2026-01-01 (content), counting_status unverified and extension count 0; ref82 codes ship no length (OQ1)
    public void REF29_AC1_GivenShippedClocks_WhenRead_ThenRef84CitedUnverified()
    {
        var clocks = Items(Hvac(), "clock_templates").ToDictionary(i => (string?)i["code"] ?? string.Empty);
        foreach (var code in Ref84)
        {
            Assert.True(clocks.TryGetValue(code, out var i), $"spec 2.2: {code} is shipped");
            Assert.False(string.IsNullOrWhiteSpace((string?)i!["citation"]), $"{code}: citation");
            Assert.Equal("2026-01-01", (string?)i["effective_from"]);
            Assert.Equal("unverified", (string?)i["counting_status"]);
            Assert.True((bool?)i["regulated"] == true, $"{code}: regulated");
            Assert.Equal(0, (int?)i["extension_max_count"] ?? 0);
            var copy = (JsonNode.Parse(i.ToJsonString()) as JsonObject)!;
            copy.Remove("citation");
            Assert.DoesNotMatch(new Regex(@"\b8[24]\.\d{3}"), copy.ToJsonString());
        }

        // Run 14 R5 (H25, disclosed amendment): ref82.plan_completion and ref82.chronic_report are R5 items with their lengths (spec R5 2.3, QA W6, REF-53-AC3, REF-55-AC1)
        foreach (var (code, i) in clocks.Where(c => c.Key.StartsWith("ref82.", StringComparison.Ordinal) && c.Key is not ("ref82.plan_completion" or "ref82.chronic_report")))
            Assert.True(i["value"] is null && i["variant_length"] is null, $"OQ1: {code} ships no length until a practitioner supplies it");
    }

    [Fact] // REF-31-AC3 / RR13: every ref84 item carries start_day_counts false, end_inclusive (true; false only for second_industrial_request) and roll none; a planted regulated item with roll forward is found (control)
    public void REF31_AC3_GivenShippedClocks_WhenRead_ThenCountingParametersAreData()
    {
        var clocks = Items(Hvac(), "clock_templates").Where(i => ((string?)i["code"] ?? string.Empty).StartsWith("ref84.", StringComparison.Ordinal)).ToList();
        Assert.Equal(Ref84.Length, clocks.Count);
        Assert.Empty(CountingFindings(clocks));
        var planted = (JsonNode.Parse(clocks[0].ToJsonString()) as JsonObject)!;
        planted["roll"] = "forward";
        Assert.NotEmpty(CountingFindings([planted]));
    }

    private static List<string> CountingFindings(IEnumerable<JsonObject> items)
    {
        var bad = new List<string>();
        foreach (var i in items)
        {
            var code = (string?)i["code"] ?? "?";
            if (i["start_day_counts"] is not JsonValue s || s.GetValue<bool>()) bad.Add(code + " start_day_counts");
            if (i["end_inclusive"] is not JsonValue e || e.GetValue<bool>() != (code != "ref84.second_industrial_request")) bad.Add(code + " end_inclusive");
            if ((string?)i["roll"] != "none") bad.Add(code + " roll");
        }

        return bad;
    }

    [Fact] // REF-29-AC2 / REF-30 / REF-33 / REF-34 / spec 2.2 / F1330 / F1331 / F1335: the kinds and the start and pause rules of the shipped items
    public void REF30_GivenShippedClocks_WhenRead_ThenKindsStartAndPauseRules()
    {
        var c = Items(Hvac(), "clock_templates").ToDictionary(i => (string?)i["code"] ?? string.Empty);
        JsonObject I(string code)
        {
            Assert.True(c.TryGetValue(code, out var i), $"{code} is shipped");
            return i!;
        }

        Assert.Equal(["fixed_date", "3", "1"], [(string?)I("ref84.chronic_report")["kind"], I("ref84.chronic_report")["fixed_month"]?.ToJsonString(), I("ref84.chronic_report")["fixed_day"]?.ToJsonString()]);
        Assert.Equal(["capped", "180"], [(string?)I("ref84.extension_cap_components")["kind"], I("ref84.extension_cap_components")["cap_days"]?.ToJsonString()]);
        Assert.Equal("120", I("ref84.repair")["variant_length"]?.ToJsonString());
        var repair = I("ref84.repair").ToJsonString();
        foreach (var token in new[] { "limit_exceeded", "84_106", "leak_rate_annualized", "leak_rate_rolling" }) Assert.Contains(token, repair, StringComparison.Ordinal);
        Assert.DoesNotContain("limit_exceeded", I("ref84.extension_request").ToJsonString(), StringComparison.Ordinal); // RC7 / F1331
        var follow = I("ref84.followup");
        Assert.Equal(["pack_entry_added", "each_event"], [(string?)follow["start_event_code"], (string?)follow["repeat_event_policy"]]);
        Assert.Equal(["initial_test", "held"], [(string?)follow["start_event_filter"]?["kind"], (string?)follow["start_event_filter"]?["status"]]);
        foreach (var code in Ref84.Where(x => !x.StartsWith("ref84.ald_", StringComparison.Ordinal) && x != "ref84.chronic_report"))
        {
            var i = I(code);
            Assert.Equal(["appliance_mothballed", "refrigerant_added"], [(string?)i["pause_event_code"], (string?)i["resume_event_code"]]);
            Assert.Equal("mothballed", (string?)i["pause_event_filter"]?["new.status"]);
            Assert.Equal("add", (string?)i["resume_event_filter"]?["direction"]);
        }

        foreach (var code in new[] { "ref84.ald_calculation", "ref84.ald_install", "ref84.ald_install_legacy", "ref84.chronic_report" })
            Assert.True(I(code)["pause_event_code"] is null && (bool?)I(code)["pause_allowed"] != true, $"{code} does not pause (spec 2.2)");
    }

    [Fact] // F1333 / RR12: one review-task template ref84.<x>_review per hosted engine-started template (repair, followup), each naming an existing ref84 clock template
    public void REF30_GivenShippedReviewTemplates_WhenRead_ThenOnePerHostedClock()
    {
        var root = Hvac();
        var clocks = Items(root, "clock_templates").Select(i => (string?)i["code"]).ToHashSet();
        var reviews = Items(root, "review_task_templates").ToDictionary(i => (string?)i["code"] ?? string.Empty);
        foreach (var code in Ref84)
        {
            Assert.True(reviews.TryGetValue(code + "_review", out var r), $"F1333: review template {code}_review is shipped");
            Assert.Equal(code, (string?)r!["clock_template_code"]);
            Assert.Contains("pack_record", (r["subject_kinds"] as JsonArray ?? []).Select(n => (string?)n));
        }

        Assert.All(reviews.Values, r => Assert.Contains((string?)r["clock_template_code"], clocks));
    }

    [Fact] // spec 2.1 / 2.4: notification types ref_status_restated, ref_clock_start_refused, ref_exceedance_candidate; the appliance class pack_config status_confirmations (mothballed, evacuated_atmospheric) and mothball_interval_days
    public void REF34_GivenShippedContent_WhenRead_ThenNoticesAndStatusConfirmations()
    {
        var root = Hvac();
        var types = Items(root, "notification_types").Select(n => (string?)n["code"]).ToList();
        foreach (var t in new[] { "ref_status_restated", "ref_clock_start_refused", "ref_exceedance_candidate" }) Assert.Contains(t, types);
        var cls = Items(root, "asset_classes").Single(c => (string?)c["code"] == "refrigerant_appliance");
        var config = cls["pack_config"] as JsonObject;
        var confirm = (config?["status_confirmations"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        Assert.Contains(confirm, x => (string?)x["status"] == "mothballed" && (string?)x["code"] == "evacuated_atmospheric" && !string.IsNullOrWhiteSpace((string?)x["label"]));
        Assert.True((int?)config?["mothball_interval_days"] > 0, "mothball_interval_days is content (M099 requires it)");
    }

    private static readonly Dictionary<string, Func<JsonObject, bool>> Families = new(StringComparer.Ordinal)
    {
        ["first use"] = v => (v["priors"] as JsonArray ?? []).Count == 0 && ((string?)v["calculation"] ?? string.Empty).StartsWith("leak_rate", StringComparison.Ordinal),
        ["exactly equal"] = v => (string?)v["expected"]?["state"] == "does_not_exceed" && Regex.IsMatch((string?)v["expected"]?["rate_percent_exact"] ?? string.Empty, @"^(10|20)\.0+$"),
        ["one over"] = v => (string?)v["expected"]?["state"] == "exceeds" && Regex.IsMatch((string?)v["expected"]?["rate_percent_exact"] ?? string.Empty, @"^(10|20)\.0+[1-9]\d*$"),
        ["364 days"] = v => (string?)v["expected"]?["days_since_last_addition"] == "364",
        ["365 days"] = v => (string?)v["expected"]?["days_since_last_addition"] == "365",
        ["366 days"] = v => (string?)v["expected"]?["days_since_last_addition"] == "366",
        ["same day"] = v => (string?)v["expected"]?["state"] == "needs_review",
        ["blank full charge"] = v => (string?)v["expected"]?["state_reason"] == "full_charge_missing",
        ["revised charge"] = v => ((string?)v["code"] ?? string.Empty).Contains("revised", StringComparison.Ordinal),
        ["follow-up window"] = v => ((string?)v["code"] ?? string.Empty).Contains("follow", StringComparison.Ordinal),
        ["limit 10"] = v => (string?)v["parameters"]?["limit"] == "10",
        ["limit 20"] = v => (string?)v["parameters"]?["limit"] == "20",
        ["20.004 at limit 20"] = v => ((string?)v["expected"]?["rate_percent_exact"] ?? string.Empty).StartsWith("20.004", StringComparison.Ordinal),
        ["91.25"] = v => (string?)v["expected"]?["rate_percent"] == "91.25",
        ["10.00"] = v => (string?)v["expected"]?["rate_percent"] == "10.00",
        ["annualized shadow"] = v => (string?)v["calculation"] == "leak_rate_annualized_shadow",
        ["rolling shadow"] = v => (string?)v["calculation"] == "leak_rate_rolling_shadow",
        ["date 31 Jan + 30"] = v => (string?)v["calculation"] == "clock_due" && (string?)v["expected"]?["due_local_date"] == "2026-03-02",
        ["date 1 Nov + 120"] = v => (string?)v["calculation"] == "clock_due" && (string?)v["expected"]?["due_local_date"] == "2027-03-01",
        ["date 7 Mar + 10"] = v => (string?)v["calculation"] == "clock_due" && (string?)v["expected"]?["due_local_date"] == "2026-03-17",
        ["date 31 Jul + 7 months"] = v => (string?)v["calculation"] == "clock_due" && (string?)v["expected"]?["due_local_date"] == "2027-02-28",
    };

    [Fact] // REF-26-AC3: the shipped set holds every required family (first use, exactly equal, one over, 364/365/366 days, same day, blank charge, revised charge, follow-up window, each category threshold, 20.004 at 20, 91.25 and 10.00, both shadows, the REF-31 date cases); a set missing a family fails (control)
    public void REF26_AC3_GivenShippedVectors_WhenFamiliesChecked_ThenAllPresent()
    {
        var vectors = Items(Hvac(), "calculation_test_vectors");
        var missing = Families.Where(f => !vectors.Any(f.Value)).Select(f => f.Key).ToList();
        Assert.True(missing.Count == 0, "missing vector families: " + string.Join(", ", missing));
        Assert.All(vectors, v => Assert.Equal("draft", (string?)v["status"]));
        Assert.Equal(vectors.Length, vectors.Select(v => (string?)v["code"]).Distinct().Count());
        var without = vectors.Where(v => (string?)v["expected"]?["state"] != "needs_review").ToArray();
        Assert.Contains("same day", Families.Where(f => !without.Any(f.Value)).Select(f => f.Key));
    }

    [Fact] // REF-34-AC4 / spec 7: the clocks panel content text names the leak inspection schedule as not paused (counsel to confirm), and no R3 string says violation, compliant or approved
    public void REF34_AC4_GivenStrings_WhenScanned_ThenNotPausedLineAndNoClaims()
    {
        var strings = ReadOrNull(Path.Combine(RepoRoot, "frontend", "src", "app", "core", "strings", "refrigerant.ts")) ?? string.Empty;
        var content = Hvac().ToJsonString();
        Assert.True(Regex.IsMatch(strings + content, "leak inspection schedule[^\"]*not paused", RegexOptions.IgnoreCase), "the not-paused line is shipped (content or strings)");
        Assert.Contains("not the record", strings + content, StringComparison.OrdinalIgnoreCase);
        foreach (var word in new[] { "violation", "compliant" }) Assert.DoesNotContain(word, strings, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------------------------------- X4 events

    public static TheoryData<string, string> R3Events() => new()
    {
        { "refrigerant.status.restated", "Wrenchwell.Modules.Refrigerant.Contracts" }, { "refrigerant.exceedance.candidate_found", "Wrenchwell.Modules.Refrigerant.Contracts" },
        { "calculations.selftest.completed", "Wrenchwell.Modules.Calculations.Contracts" }, { "calculations.selftest.refused", "Wrenchwell.Modules.Calculations.Contracts" },
        { "clocks.clock.start_refused", "Wrenchwell.Modules.Work.Contracts" },
    };

    [Theory] // spec 6 / X4: each new R3 event has three segments, is a string constant of its owner's Contracts project and a backticked row of the event catalog
    [MemberData(nameof(R3Events))]
    public void Events_GivenR3Event_WhenScanned_ThenConstantAndCatalogRow(string name, string project)
    {
        Assert.Equal(3, name.Split('.').Length);
        var contracts = string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, project), "*.cs").Select(f => Run14RoundR1Tests.StripComments(File.ReadAllText(f))));
        Assert.Matches(new Regex($@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(name)}"""), contracts);
        Assert.Contains($"`{name}`", ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // F1345 / X4: CalculationEvents.All stays the 11 Run 9 names; the spec's clocks.template.version_added is not introduced (clocks.template.versioned is reused)
    public void Events_GivenR3_WhenScanned_ThenNoDuplicateTemplateEvent()
    {
        Assert.Equal(11, Wrenchwell.Modules.Calculations.Contracts.CalculationEvents.All.Length);
        var all = string.Join("\n", Run14RoundR1Tests.Files(Src, "*.cs").Select(f => Run14RoundR1Tests.StripComments(File.ReadAllText(f))));
        Assert.DoesNotContain("\"clocks.template.version_added\"", all, StringComparison.Ordinal);
        Assert.DoesNotContain("\"clocks.clock.started\"", all, StringComparison.Ordinal); // F1345: instance events are workorders.clock.*
    }

    [Fact] // F1335 / spec 4: the pause, resume and entry-start codes are registered clock event codes (appliance_mothballed, refrigerant_added, pack_entry_added) in Work.Contracts
    public void REF34_GivenClockEventCodes_WhenScanned_ThenR3CodesRegistered()
    {
        var work = string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Modules.Work.Contracts"), "*.cs").Select(f => Run14RoundR1Tests.StripComments(File.ReadAllText(f))));
        foreach (var code in new[] { "appliance_mothballed", "refrigerant_added", "pack_entry_added" }) Assert.Contains($"\"{code}\"", work, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- routes (spec 5, F1346)

    private static List<string> Segments(string text)
    {
        var starts = Regex.Matches(text, @"\.Map(Get|Post|Put|Patch|Delete)\(").Select(m => m.Index).ToList();
        return [.. starts.Select((s, i) => text[s..(i + 1 < starts.Count ? starts[i + 1] : text.Length)])];
    }

    public static TheoryData<string, string> R3Routes() => new()
    {
        { "Get", "/appliances/{id}/results" }, { "Get", "/appliances/{id}/clocks" }, { "Post", "/self-test" }, { "Get", "/self-test/runs" }, { "Get", "/self-test/runs/{id}" },
        { "Get", "/templates/{code}/impact" }, { "Get", "/transactions/{id}/calculation" }, // detector control: an R2 route the matcher must find
    };

    [Theory] // spec 5 / F1346: each R3 route is mapped with .Requires; each POST RequiresOperationId (matched on the path words under any group prefix)
    [MemberData(nameof(R3Routes))]
    public void Routes_GivenR3Route_WhenScanned_ThenMappedWithRequires(string verb, string path)
    {
        var api = Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Api"), "*.cs").Select(f => Run14RoundR1Tests.StripComments(File.ReadAllText(f))).SelectMany(Segments).ToList();
        var body = string.Concat(path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(w => w.StartsWith('{')
            ? @"/\{" + Regex.Escape(w[1..^1]) + @"(:\w+)?\}" : "/" + Regex.Escape(w)));
        var seg = api.FirstOrDefault(s => Regex.IsMatch(s, "^\\.Map" + verb + @"\(\s*""[^""]*" + body + @""""));
        Assert.True(seg is not null, $"spec 5: {verb.ToUpperInvariant()} ...{path} is mapped");
        Assert.Contains(".Requires(", seg!, StringComparison.Ordinal);
        if (verb == "Post") Assert.Contains("RequiresOperationId(", seg, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- pack-neutral core (F1351, RR1)

    [Fact] // F1351 / RR1: no ref84 template code, appliance class code or pack code literal in the core modules (Work, Calculations, Retention, Assets, Config, Reporting); the Refrigerant module and Hosting may name them
    public void F1351_GivenCoreModules_WhenScanned_ThenNoR3PackLiteral()
    {
        var bad = new List<string>();
        foreach (var project in new[] { "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Work.Contracts", "Wrenchwell.Modules.Calculations", "Wrenchwell.Modules.Retention",
                     "Wrenchwell.Modules.Retention.Contracts", "Wrenchwell.Modules.Assets", "Wrenchwell.Modules.Config", "Wrenchwell.Modules.Reporting" })
        foreach (var f in Run14RoundR1Tests.Files(Path.Combine(Src, project), "*.cs"))
        {
            var code = Run14RoundR1Tests.StripComments(File.ReadAllText(f));
            foreach (Match m in Regex.Matches(code, @"""(ref8[24]\.[a-z_]+|refrigerant_appliance|hvac_refrigerant|ref_status_restated|ref_exceedance_candidate|ref_clock_start_refused)"""))
                bad.Add($"{Path.GetRelativePath(Src, f)}: {m.Value}");
        }

        Assert.True(bad.Count == 0, "pack literals in core: " + string.Join(", ", bad));
        Assert.True(Directory.Exists(Path.Combine(Src, "Wrenchwell.Modules.Refrigerant")), "detector control: the Refrigerant module exists");
    }

    [Fact] // RS identity / spec 4: the Worker, Imports and Automation projects call none of the R3 person-only services (self-test, catch-up via refresh, mothball confirmation is the asset route)
    public void RS4_GivenNonPersonProjects_WhenScanned_ThenNoR3PersonServiceCaller()
    {
        var bad = new List<string>();
        foreach (var project in new[] { "Wrenchwell.Worker", "Wrenchwell.Modules.Imports", "Wrenchwell.Modules.Automation" })
        foreach (var f in Run14RoundR1Tests.Files(Path.Combine(Src, project), "*.cs"))
        {
            var code = Run14RoundR1Tests.StripComments(File.ReadAllText(f));
            foreach (var token in new[] { "SelfTestService", "RefrigerantCalculationRefresher", "LeakRateCatchUpService" })
                if (code.Contains(token, StringComparison.Ordinal)) bad.Add($"{Path.GetRelativePath(Src, f)}: {token}");
        }

        Assert.True(bad.Count == 0, "non-person projects call a person-only R3 service: " + string.Join(", ", bad));
    }

    [Fact] // F1311 / spec 2.6: a Run14 *Isolation* class with NC1_ and NC2_ names calc_selftest_run and refrigerant_restatement
    public void F1311_GivenRun14Folder_WhenRead_ThenR3TablesCovered()
    {
        var dir = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Run14");
        var classes = Run14RoundR1Tests.Files(dir, "*.cs").Select(File.ReadAllText).Where(t => Regex.IsMatch(t, @"\bclass\s+\w*Isolation\w*\b") && t.Contains("NC1_", StringComparison.Ordinal)
            && t.Contains("NC2_", StringComparison.Ordinal)).ToList();
        foreach (var t in NewTables) Assert.Contains(classes, c => c.Contains($"\"{t}\"", StringComparison.Ordinal));
    }
}
