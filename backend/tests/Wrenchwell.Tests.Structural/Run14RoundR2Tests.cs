using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 14 R2 (QA H8, red first): structural checks of Pack C round R2 (REF-11 to 16, 18 to 21; Functional Spec Refrigerant R2 sections 2, 5,
/// 6, 7, 9, 10; Addendum RR5, RR7, RR8, RC1, RC11, RC15, RC16; forks F1318 to F1330, F1346, F1350). Missing files make a test FAIL with a
/// message, never throw unhandled. QA decisions (each lives here once; the Developer honours them or raises them):
/// Z1. Migrations take the next free numbers (RC16, F1300): M227 to M231 (spec 2.9 proposed M232 to M237), each a Migrations.cs class and a
///     migrations.lock.json line; the three new tables have SchemaCatalogExtras rows of a group in M227..M231 (FORCE RLS), a system-seed
///     record type each (regulated, purge false, spec 2.10) and a data dictionary entry.
/// Z2. The three calculation classes are one file each in Wrenchwell.Modules.Calculations (LeakRateAnnualizedV1.cs, LeakRateRollingV1.cs,
///     SeasonalVarianceCheckV1.cs), registered in Hosting/CalculationsRegistration.cs, with no double/float and none of the source numbers
///     15 20 30 50 53 120 125 180 270 365 outside comments and strings (the LeakRateMath helper, when present, is scanned too).
/// Z3. rate_percent_exact is never compared (spec risk 6): the token appears in no C# of Reporting, Work, Scheduling or Notifications.
/// Z4. The two leak-rate calculation names appear as literals only in the Calculations, Refrigerant(.Contracts) and Hosting projects (spec risk 7).
/// Z5. Shipped content is pack and content version 1.0.1 (RC1, F1304), validates clean with the R2 keys declared (calculation_parameter_sets,
///     calculation_test_vectors), and carries the R2 settings (F1318), lists, the disposition notice and the parameter sets (2.7, F1319, F1329).
/// </summary>
public sealed class Run14RoundR2Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string CalcDir => Path.Combine(Src, "Wrenchwell.Modules.Calculations");

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static JsonObject Hvac() => (JsonNode.Parse(File.ReadAllText(Run14RoundR1Tests.HvacFile)) as JsonObject)!;

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static readonly string[] NewTables = ["refrigerant_transaction_addendum", "refrigerant_cylinder", "refrigerant_cylinder_event"];

    private static readonly string[] R2Groups = ["M227", "M228", "M229", "M230", "M231"];

    // ------------------------------------------------------------------------------------------- Z1 migrations and tables

    public static TheoryData<string> R2Migrations() => new(R2Groups);

    [Theory] // spec 2.9 / RC16 / Z1: the R2 migrations M227 to M231 are Migrations.cs classes (Group) with ids after M226, and migrations.lock.json lines
    [MemberData(nameof(R2Migrations))]
    public void Migrations_GivenR2Group_WhenLockAndMigrationsRead_ThenRegistered(string group)
    {
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        Assert.Matches(new Regex($@"Group\s*=>\s*""{group}"""), migrations);
        Assert.Matches(new Regex($@"\[Migration\(""2026\d{{4}}000{group[1..]}_{group}_\w+""\)\]"), migrations);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject(), p => p.Name.StartsWith($"Wrenchwell.Data.Migrations.Sql.{group}_", StringComparison.Ordinal));
    }

    public static TheoryData<string> Tables() => new(NewTables);

    [Theory] // spec 2.3 to 2.5, 2.9, 2.10 / Z1: each new table has a SchemaCatalogExtras row of an R2 group (org_id, FORCE RLS), one regulated purge-false seed record type and a data dictionary entry
    [MemberData(nameof(Tables))]
    public void Tables_GivenR2Table_WhenCatalogSeedAndDictionaryRead_ThenRegistered(string table)
    {
        var extras = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")) ?? string.Empty;
        var m = Regex.Match(extras, $@"new\(\s*""app""\s*,\s*""{table}""\s*,\s*""(M\d{{3}})""\s*,\s*true\s*,\s*true");
        Assert.True(m.Success, $"a SchemaCatalogExtras row for app.{table} (org_id, FORCE RLS)");
        Assert.Contains(m.Groups[1].Value, R2Groups);
        using var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var hit = seed.RootElement.GetProperty("record_types").EnumerateArray().Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == "app." + table).ToList();
        Assert.True(hit.Count == 1, $"one system-seed record type on app.{table}, found {hit.Count}");
        Assert.Equal(table, hit[0].GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.False, hit[0].GetProperty("purge").ValueKind);
        Assert.Equal(JsonValueKind.True, hit[0].GetProperty("regulated").ValueKind);
        Assert.Contains(table, ReadOrNull(Path.Combine(RepoRoot, "docs", "data-dictionary", "app.md")) ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains(table, ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "table-registration.md")) ?? string.Empty, StringComparison.Ordinal);
        Assert.False(Wrenchwell.Modules.Exports.ExportExclusions.Excludes("app." + table), $"app.{table} is part of the tenant export (spec 9)");
    }

    [Fact] // spec 2.2 / 2.9: the R2 SQL adds reason_code, reason_text, service_event_ref, cylinder_id and contractor_company to refrigerant_transaction with ADD COLUMN IF NOT EXISTS, the reason and contractor CHECKs; no frozen migration is rewritten
    public void REF12_GivenR2Sql_WhenRead_ThenAdditiveTransactionColumnsAndChecks()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var sql = string.Join("\n", R2Groups.SelectMany(g => Directory.Exists(dir) ? Directory.GetFiles(dir, g + "_*.sql") : []).Select(File.ReadAllText));
        Assert.False(string.IsNullOrWhiteSpace(sql), "the R2 SQL migration files exist (M227..M231)");
        foreach (var col in new[] { "reason_code", "reason_text", "service_event_ref", "cylinder_id", "contractor_company" })
            Assert.Matches(new Regex($@"ADD\s+COLUMN\s+IF\s+NOT\s+EXISTS\s+{col}\b", RegexOptions.IgnoreCase), sql);
        foreach (var name in new[] { "ck_refrigerant_transaction_reason", "ck_refrigerant_transaction_contractor", "ck_refrigerant_transaction_addendum_doc" })
            Assert.Contains(name, sql, StringComparison.Ordinal);
        foreach (var t in NewTables)
        {
            Assert.Matches(new Regex($@"ALTER\s+TABLE\s+app\.{t}\s+FORCE\s+ROW\s+LEVEL\s+SECURITY", RegexOptions.IgnoreCase), sql);
            Assert.Matches(new Regex($@"PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\)", RegexOptions.IgnoreCase), sql);
        }

        Assert.DoesNotMatch(new Regex(@"GRANT[^;]*\bDELETE\b[^;]*ON\s+app\.refrigerant_", RegexOptions.IgnoreCase), sql);
    }

    // ------------------------------------------------------------------------------------------- Z2 calculation classes

    public static TheoryData<string, string> CalcClasses() => new()
    {
        { "LeakRateAnnualizedV1", "leak_rate_annualized" }, { "LeakRateRollingV1", "leak_rate_rolling" }, { "SeasonalVarianceCheckV1", "seasonal_variance_check" },
    };

    [Theory] // REF-18 / spec 2.6 / Z2: one file per class in Wrenchwell.Modules.Calculations, a sealed ICalculation named by its calculation name, registered in CalculationsRegistration
    [MemberData(nameof(CalcClasses))]
    public void REF18_GivenCalculationClass_WhenRead_ThenOneFileRegistered(string type, string name)
    {
        var file = Path.Combine(CalcDir, type + ".cs");
        Assert.True(File.Exists(file), $"spec 2.6: {type}.cs in Wrenchwell.Modules.Calculations");
        var code = Run14RoundR1Tests.StripComments(File.ReadAllText(file));
        Assert.Matches(new Regex($@"class\s+{type}\s*:\s*ICalculation"), code);
        Assert.Contains($"\"{name}\"", code, StringComparison.Ordinal);
        Assert.DoesNotContain("NotImplementedException", code, StringComparison.Ordinal);
        var reg = Run14RoundR1Tests.StripComments(ReadOrNull(Path.Combine(Src, "Wrenchwell.Hosting", "CalculationsRegistration.cs")) ?? string.Empty);
        Assert.Matches(new Regex($@"AddSingleton<ICalculation,\s*{type}>"), reg);
        var elsewhere = Run14RoundR1Tests.Files(Src, "*.cs").Where(f => !f.StartsWith(CalcDir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(f => Regex.IsMatch(Run14RoundR1Tests.StripComments(File.ReadAllText(f)), $@"class\s+{type}\b")).ToList();
        Assert.Empty(elsewhere);
    }

    private static List<(string Path, string Text)> CalcScope()
    {
        var names = new[] { "LeakRateAnnualizedV1.cs", "LeakRateRollingV1.cs", "SeasonalVarianceCheckV1.cs", "LeakRateMath.cs" };
        return [.. names.Select(n => Path.Combine(CalcDir, n)).Where(File.Exists).Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f)))];
    }

    [Fact] // REF-18-AC5 / RR7 / Z2: no double, float, Double or Single in the three classes (and LeakRateMath); the planted control is the Run 9 PEN08_AC5 control
    public void REF18_AC5_GivenCalculationClasses_WhenScanned_ThenNoFloatingPoint()
    {
        var files = CalcScope();
        Assert.True(files.Count >= 3, $"the three class files are read ({files.Count})"); // detector control
        var hits = Run9RoundR1CalcTests.FloatHits(files);
        Assert.True(hits.Count == 0, "binary floating point in: " + string.Join(", ", hits));
        Assert.Equal(["Planted.cs"], Run9RoundR1CalcTests.FloatHits([("Planted.cs", "class P { double r; }"), ("Clean.cs", "class C { decimal r; } // double")]));
    }

    [Fact] // REF-18-AC7 / RR4 / Z2: none of the source numbers 15 20 30 50 53 120 125 180 270 365 outside comments and strings in the three classes (limits, year length, window are parameters)
    public void REF18_AC7_GivenCalculationClasses_WhenScanned_ThenNoSourceNumbers()
    {
        var files = CalcScope();
        Assert.True(files.Count >= 3, $"the three class files are read ({files.Count})"); // detector control
        var hits = Run14RoundR1Tests.SourceNumberHits(files);
        Assert.True(hits.Count == 0, "source numbers in the calculation classes: " + string.Join(", ", hits));
        Assert.Equal(["P.cs:1 365"], Run14RoundR1Tests.SourceNumberHits([("P.cs", "class P { decimal Y = 365; } // 20 in a comment")]));
    }

    [Fact] // spec risk 6 / REF-18-AC4 / Z3: rate_percent_exact is compared nowhere: the token is absent from Reporting, Work, Scheduling and Notifications C#
    public void REF18_AC4_GivenConsumerModules_WhenScanned_ThenRatePercentExactNeverRead()
    {
        var bad = new List<string>();
        foreach (var project in new[] { "Wrenchwell.Modules.Reporting", "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Scheduling", "Wrenchwell.Modules.Notifications" })
        {
            var dir = Path.Combine(Src, project);
            Assert.True(Directory.Exists(dir), $"{project} exists");
            bad.AddRange(Run14RoundR1Tests.Files(dir, "*.cs").Where(f => Run14RoundR1Tests.StripComments(File.ReadAllText(f)).Contains("rate_percent_exact", StringComparison.Ordinal))
                .Select(f => Path.GetRelativePath(Src, f)));
        }

        Assert.True(bad.Count == 0, "rate_percent_exact read by a consumer: " + string.Join(", ", bad));
    }

    [Fact] // spec risk 7 / REF-21 / Z4: the literals "leak_rate_annualized" and "leak_rate_rolling" appear only in Calculations, Refrigerant(.Contracts) and Hosting C#; the Refrigerant module names both (it is the writer)
    public void REF21_GivenSources_WhenScanned_ThenOnlyTheWriterNamesTheLeakRateCalculations()
    {
        var allowed = new[] { "Wrenchwell.Modules.Calculations", "Wrenchwell.Modules.Refrigerant", "Wrenchwell.Modules.Refrigerant.Contracts", "Wrenchwell.Hosting" };
        var bad = new List<string>();
        var refrigerant = string.Empty;
        foreach (var dir in Directory.GetDirectories(Src))
        {
            var project = Path.GetFileName(dir);
            foreach (var f in Run14RoundR1Tests.Files(dir, "*.cs"))
            {
                var code = Run14RoundR1Tests.StripComments(File.ReadAllText(f));
                var names = code.Contains("\"leak_rate_annualized\"", StringComparison.Ordinal) || code.Contains("\"leak_rate_rolling\"", StringComparison.Ordinal);
                if (!names) continue;
                if (project.StartsWith("Wrenchwell.Modules.Refrigerant", StringComparison.Ordinal)) refrigerant += code;
                if (!allowed.Contains(project)) bad.Add(Path.GetRelativePath(Src, f));
            }
        }

        Assert.True(bad.Count == 0, "the leak-rate calculation names outside the writer: " + string.Join(", ", bad));
        Assert.Contains("\"leak_rate_annualized\"", refrigerant, StringComparison.Ordinal);
        Assert.Contains("\"leak_rate_rolling\"", refrigerant, StringComparison.Ordinal);
    }

    [Fact] // RS calculation integrity / REF-18-AC6: Rules and Automation reference neither the Calculations nor the Refrigerant projects (no path from a rule or a model to a rate)
    public void REF18_AC6_GivenRulesAndAutomation_WhenProjectsRead_ThenNoCalculationOrRefrigerantReference()
    {
        foreach (var project in new[] { "Wrenchwell.Modules.Rules", "Wrenchwell.Modules.Automation", "Wrenchwell.Modules.Rules.Contracts", "Wrenchwell.Modules.Automation.Contracts" })
        {
            var csproj = ReadOrNull(Path.Combine(Src, project, project + ".csproj"));
            Assert.True(csproj is not null, $"{project}.csproj exists");
            foreach (var forbidden in new[] { "Wrenchwell.Modules.Calculations", "Wrenchwell.Modules.Refrigerant" })
                Assert.DoesNotContain(forbidden, csproj!, StringComparison.Ordinal);
        }
    }

    [Fact] // RS identity / spec 4: no caller of the R2 person-only services in the Worker, Imports or Automation projects (the reminder job is the only Worker path and only notifies)
    public void RS4_GivenNonPersonProjects_WhenScanned_ThenNoR2WriteServiceCaller()
    {
        var bad = new List<string>();
        foreach (var project in new[] { "Wrenchwell.Worker", "Wrenchwell.Modules.Imports", "Wrenchwell.Modules.Automation" })
        foreach (var f in Run14RoundR1Tests.Files(Path.Combine(Src, project), "*.cs"))
        {
            var code = Run14RoundR1Tests.StripComments(File.ReadAllText(f));
            foreach (var token in new[] { "RefrigerantReversalService", "CylinderService", "ContractorDocumentationService", "RefrigerantCalculationRefresher", "LeakRateObserver" })
                if (code.Contains(token, StringComparison.Ordinal)) bad.Add($"{Path.GetRelativePath(Src, f)}: {token}");
        }

        Assert.True(bad.Count == 0, "non-person projects call a person-only R2 service: " + string.Join(", ", bad));
    }

    // ------------------------------------------------------------------------------------------- events (spec 6)

    public static readonly string[] Events =
    [
        "refrigerant.transaction.reversed", "refrigerant.transaction.corrected", "refrigerant.transaction.recoded", "refrigerant.transaction.exempted",
        "refrigerant.transaction.season_downgraded", "refrigerant.transaction.documented", "refrigerant.rate.not_run", "refrigerant.rate.refreshed",
        "refrigerant.method.locked", "refrigerant.contractor.reminded", "refrigerant.cylinder.registered", "refrigerant.cylinder.updated", "refrigerant.cylinder.retired",
        "refrigerant.cylinder.event_recorded", "refrigerant.cylinder.event_reversed", "refrigerant.cylinder.variance_found",
    ];

    public static TheoryData<string> EventData() => new(Events);

    [Theory] // spec 6: each of the 16 R2 events has three segments, is a string constant in the refrigerant Contracts (not CalculationEvents.All, pinned to 11) and a backticked row of the event catalog
    [MemberData(nameof(EventData))]
    public void Events_GivenR2Event_WhenScanned_ThenConstantAndCatalogRow(string name)
    {
        Assert.Equal(3, name.Split('.').Length);
        var contracts = string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Modules.Refrigerant.Contracts"), "*.cs").Select(f => Run14RoundR1Tests.StripComments(File.ReadAllText(f))));
        Assert.Matches(new Regex($@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(name)}"""), contracts);
        Assert.Contains($"`{name}`", ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // spec 6: CalculationEvents.All stays the 11 Run 9 names (the R2 events live in RefrigerantEvents)
    public void Events_GivenCalculationEvents_WhenRead_ThenStillEleven() =>
        Assert.Equal(11, Wrenchwell.Modules.Calculations.Contracts.CalculationEvents.All.Length);

    // ------------------------------------------------------------------------------------------- routes (spec 5, F1346)

    private static List<string> Segments(string text)
    {
        var starts = Regex.Matches(text, @"\.Map(Get|Post|Put|Patch|Delete)\(").Select(m => m.Index).ToList();
        return [.. starts.Select((s, i) => text[s..(i + 1 < starts.Count ? starts[i + 1] : text.Length)])];
    }

    public static TheoryData<string, string> R2Routes() => new()
    {
        { "Post", "/transactions/{id:guid}/reverse" }, { "Post", "/transactions/{id:guid}/correct" }, { "Post", "/transactions/{id:guid}/documentation" },
        { "Get", "/transactions/{id:guid}/calculation" }, { "Post", "/appliances/{id:guid}/calculations/refresh" }, { "Get", "/settings" }, { "Put", "/settings/{key}" },
        { "Post", "/settings/{id:guid}/approve" }, { "Post", "/settings/{id:guid}/withdraw" }, { "Post", "/cylinders" }, { "Get", "/cylinders" },
        { "Get", "/cylinders/{id:guid}" }, { "Patch", "/cylinders/{id:guid}" }, { "Post", "/cylinders/{id:guid}/retire" }, { "Post", "/cylinders/{id:guid}/events" },
        { "Get", "/cylinders/{id:guid}/events" }, { "Post", "/cylinders/{id:guid}/events/{eventId:guid}/reverse" }, { "Get", "/cylinders/variances" },
        { "Get", "/transactions/{id:guid}" }, // detector control: an R1 route the matcher must find
    };

    [Theory] // spec 5 / F1346: each R2 refrigerant route is mapped with .Requires; each POST RequiresOperationId and ReplayCreatedAsOk (route constraints may differ; matched on the path words)
    [MemberData(nameof(R2Routes))]
    public void Routes_GivenR2Route_WhenScanned_ThenMappedWithRequires(string verb, string path)
    {
        var api = Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Api"), "*.cs").Select(f => Run14RoundR1Tests.StripComments(File.ReadAllText(f)))
            .Where(t => t.Contains("\"/refrigerant", StringComparison.Ordinal)).SelectMany(Segments).ToList();
        var words = Regex.Replace(path, @"\{(\w+)(:\w+)?\}", "{$1");
        var pattern = "^\\.Map" + verb + @"\(\s*""" + string.Concat(words.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(w => w.StartsWith('{')
            ? @"/\{" + Regex.Escape(w[1..]) + @"(:\w+)?\}" : "/" + Regex.Escape(w))) + @"""";
        var seg = api.FirstOrDefault(s => Regex.IsMatch(s, pattern));
        Assert.True(seg is not null, $"spec 5: {verb.ToUpperInvariant()} /refrigerant{path} is mapped");
        Assert.Contains(".Requires(", seg!, StringComparison.Ordinal);
        if (verb == "Post" && !path.EndsWith("/approve", StringComparison.Ordinal) && !path.EndsWith("/withdraw", StringComparison.Ordinal))
            Assert.Contains("RequiresOperationId(", seg, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Z5 content (spec 2.7, 2.8, 7)

    [Fact] // RC1 / F1304 / Z5: the shipped file is pack and content version 1.0.1 and validates clean with the declared keys, which include calculation_parameter_sets and calculation_test_vectors (F1328)
    public void REF18_AC7_GivenShippedFile_WhenValidated_ThenOnePointZeroPointOneClean()
    {
        Assert.Contains("calculation_parameter_sets", PackManifestKeys.Declared);
        Assert.Contains("calculation_test_vectors", PackManifestKeys.Declared);
        var root = Hvac();
        Assert.Equal("1.0.6", (string?)root["pack"]?["version"]); // Run 14 R7 (H32, disclosed): 1.0.6 from R7 (RC1) // Run 14 R6 (H29, disclosed): 1.0.5 from R6 (RC1) // Run 14 R5 (H25, disclosed): the cumulative file is 1.0.4 from R5 (RC1) // Run 14 R3 (H13, disclosed): the cumulative file is 1.0.2 from R3; Run 14 R4 (H20, disclosed): 1.0.3 from R4 (RC1)
        Assert.Equal("1.0.6", (string?)root["content"]?["version"]);
        // QA H8 after the E2E finding (F1381): the schema is the REAL handled list of the standalone Tools loader (PackLoaderServices), not
        // "every declared key handled", which hid the missing calculation_parameter_sets / calculation_test_vectors handlers
        var sp = Wrenchwell.Hosting.PackContentRegistration.PackLoaderServices(new Wrenchwell.Data.DatabaseOptions()); // no connection is opened to read the schema
        var schema = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IPackContentLoader>(sp).Schema;
        var unhandled = root["content"]!.AsObject().Select(p => p.Key).Where(k => !PackManifestKeys.Metadata.Contains(k) && !schema.HandledKeys.Contains(k)).ToList();
        Assert.True(unhandled.Count == 0, "content keys the Tools loader has no handler for: " + string.Join(", ", unhandled));
        var result = PackManifestValidator.Validate("hvac_refrigerant.pack.json", Encoding.UTF8.GetBytes(root.ToJsonString()), schema, PackSource.Folder);
        Assert.True(result.Problems.Count == 0, "the shipped file validates clean: " + string.Join(" | ", result.Problems.Select(p => $"{p.Path}: {p.Message}")));
    }

    [Fact] // REF-21 / REF-15 / REF-11 / F1318 / RC11 / RC15: the three R2 settings: leak_rate_method choice not_chosen|annualizing|rolling_average default not_chosen with the lock list, cylinder_tolerance_oz int 8, contractor_documentation_days int 14; all protected, verb refrigerant.administer
    public void REF21_GivenShippedSettings_WhenRead_ThenMethodToleranceAndReminder()
    {
        var settings = Items(Hvac(), "pack_settings").ToDictionary(s => (string?)s["key"] ?? string.Empty);
        Assert.True(settings.TryGetValue("refrigerant.leak_rate_method", out var method), "setting refrigerant.leak_rate_method is shipped");
        Assert.Equal("choice", (string?)method!["type"]);
        var choices = (method["choices"] as JsonArray ?? []).Select(c => c is JsonObject o ? (string?)o["code"] ?? (string?)o["value"] : (string?)c).ToList();
        Assert.Equal(["not_chosen", "annualizing", "rolling_average"], choices);
        Assert.Equal("not_chosen", (string?)method["default"]);
        Assert.Equal(["leak_rate_annualized", "leak_rate_rolling"], (method["lock_when_calculation_exists"] as JsonArray ?? []).Select(n => (string?)n).ToList());
        Assert.True(settings.TryGetValue("refrigerant.cylinder_tolerance_oz", out var tol), "setting refrigerant.cylinder_tolerance_oz is shipped (RC11)");
        Assert.Equal("int", (string?)tol!["type"]);
        Assert.Equal(8, (int?)tol["default"]);
        Assert.True(settings.TryGetValue("refrigerant.contractor_documentation_days", out var days), "setting refrigerant.contractor_documentation_days is shipped");
        Assert.Equal("int", (string?)days!["type"]);
        Assert.Equal(14, (int?)days["default"]);
        foreach (var s in new[] { method, tol, days })
        {
            Assert.True((bool?)s["protected"] == true, $"{s["key"]} protected");
            Assert.Equal("refrigerant.administer", (string?)s["verb"]);
        }
    }

    [Fact] // spec 7 / REF-12 / REF-15 / REF-16: the R2 config lists (5 addition reasons, 4 removal reasons, 6 dispositions, certification types, 3 conditions, 2 container classes) with the closed codes
    public void REF12_GivenShippedLists_WhenRead_ThenClosedCodes()
    {
        var lists = Items(Hvac(), "config_lists").ToDictionary(l => (string?)l["code"] ?? string.Empty);
        void Has(string code, params string[] values)
        {
            Assert.True(lists.TryGetValue(code, out var l), $"config list {code} is shipped");
            var got = (l!["values"] as JsonArray ?? []).OfType<JsonObject>().Select(v => (string?)v["code"]).ToList();
            foreach (var v in values) Assert.Contains(v, got);
            Assert.Equal(values.Length, got.Count);
        }

        Has("refrigerant_addition_reason", "leak_service", "new_installation", "post_retrofit", "seasonal_variance", "other");
        Has("refrigerant_removal_reason", "seasonal_removal", "leak_service_removal", "retrofit_removal", "other_removal");
        Has("refrigerant_disposition", "held", "returned_to_supplier", "sent_to_reclaimer", "destroyed", "sold", "other");
        Has("refrigerant_cylinder_condition", "virgin_purchased", "recovered", "reclaimed");
        Has("refrigerant_container_class", "disposable", "refillable");
        Assert.True(lists.ContainsKey("refrigerant_certification_type"), "config list refrigerant_certification_type is shipped");
    }

    [Fact] // REF-16-AC4 / spec 7: the disposition notice: every statement counsel_to_confirm; no compliant, certified or lawful in the notice or core/strings/refrigerant.ts; the section number only in citation
    public void REF16_AC4_GivenNoticeAndStrings_WhenScanned_ThenNoLegalClaim()
    {
        var notice = Items(Hvac(), "notices").FirstOrDefault(n => (string?)n["code"] == "refrigerant_disposition_notice");
        Assert.True(notice is not null, "notice refrigerant_disposition_notice is shipped");
        var statements = (notice!["statements"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        Assert.NotEmpty(statements);
        Assert.All(statements.Where(s => ((string?)s["group"] ?? "statement") == "statement"), s => Assert.True((bool?)s["counsel_to_confirm"] == true, "counsel to confirm: " + s.ToJsonString()));
        var copy = (JsonNode.Parse(notice.ToJsonString()) as JsonObject)!;
        copy.Remove("citation");
        var text = copy.ToJsonString();
        Assert.DoesNotMatch(new Regex(@"\b8[24]\.\d{3}"), text);
        var strings = ReadOrNull(Path.Combine(RepoRoot, "frontend", "src", "app", "core", "strings", "refrigerant.ts")) ?? string.Empty;
        Assert.False(string.IsNullOrEmpty(strings), "core/strings/refrigerant.ts exists");
        foreach (var word in new[] { "compliant", "certified", "lawful" })
        {
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(word, strings, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotMatch(new Regex(@"\b8[24]\.\d{3}"), strings);
        Assert.Contains(Items(Hvac(), "notification_types"), n => (string?)n["code"] == "refrigerant_contractor_documentation_overdue");
    }

    private static Dictionary<string, string> Resolved(Dictionary<string, JsonObject> byCode, JsonObject item)
    {
        var p = item["extends"] is JsonValue e && byCode.TryGetValue((string)e!, out var parent) ? Resolved(byCode, parent) : new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in item["parameters"] as JsonObject ?? []) p[k] = v is JsonValue jv ? jv.ToString() : v?.ToJsonString() ?? string.Empty;
        return p;
    }

    [Fact] // spec 2.7 / F1319 / F1320 / F1329 / REF-18-AC7: 23 non-base parameter sets (2 rules x 5 categories x 2 methods + 2 undetermined + 1 seasonal), one calculation each, citation each; extends resolves; exceeds_floor 0 in every leak-rate set; no window_days; limit only for comfort cooling and commercial refrigeration
    public void REF18_AC7_GivenShippedParameterSets_WhenResolved_ThenTwentyThreeConforming()
    {
        var items = Items(Hvac(), "calculation_parameter_sets");
        var byCode = items.ToDictionary(i => (string?)i["code"] ?? string.Empty);
        // Run 14 R3 (H13, disclosed; F1329): the shadow sets (codes ending _shadow) are R3 items; the 23 official sets are pinned here
        var sets = items.Where(i => (bool?)i["base_only"] != true && !((string?)i["code"] ?? string.Empty).EndsWith("_shadow", StringComparison.Ordinal)
            && !((string?)i["calculation"] ?? string.Empty).StartsWith("chronic_leaker", StringComparison.Ordinal)).ToList(); // Run 14 R5 (H25, disclosed): the chronic sets are R5 items
        var expected = new List<string>();
        foreach (var rule in new[] { "84_106", "82_157" })
        foreach (var cat in new[] { "commercial_refrigeration", "industrial_process_refrigeration", "comfort_cooling", "refrigerated_transport", "other" })
        foreach (var m in new[] { "annualizing", "rolling" })
            expected.Add($"refrigerant.{rule}.{cat}.{m}");
        expected.AddRange(["refrigerant.undetermined.annualizing", "refrigerant.undetermined.rolling", "refrigerant.seasonal"]);
        Assert.Equal(expected.OrderBy(x => x, StringComparer.Ordinal), sets.Select(s => (string?)s["code"] ?? string.Empty).OrderBy(x => x, StringComparer.Ordinal));
        foreach (var s in items)
            Assert.False(string.IsNullOrWhiteSpace((string?)s["citation"]), $"{s["code"]} carries a citation");
        foreach (var s in sets)
        {
            var code = (string)s["code"]!;
            var calc = (string?)s["calculation"];
            var p = Resolved(byCode, s);
            Assert.DoesNotContain("window_days", p.Keys);
            if (code == "refrigerant.seasonal")
            {
                Assert.Equal("seasonal_variance_check", calc);
                Assert.True(p.ContainsKey("window_months"), "refrigerant.seasonal has window_months");
                continue;
            }

            Assert.Equal(code.EndsWith(".annualizing", StringComparison.Ordinal) ? "leak_rate_annualized" : "leak_rate_rolling", calc);
            Assert.Equal(1, (int?)s["calculation_version"]);
            Assert.True(p.TryGetValue("exceeds_floor", out var floor) && floor == "0", $"{code}: exceeds_floor 0");
            var shipsLimit = Regex.IsMatch(code, @"^refrigerant\.(84_106|82_157)\.(comfort_cooling|commercial_refrigeration)\.");
            Assert.True(p.ContainsKey("limit") == shipsLimit, $"{code}: limit shipped only where the F5 file cites one (comfort cooling, commercial refrigeration): {string.Join(",", p.Keys)}");
            if (!code.StartsWith("refrigerant.undetermined", StringComparison.Ordinal)) Assert.Equal(code.Split('.')[1], p.GetValueOrDefault("rule_set"));
        }
    }
}
