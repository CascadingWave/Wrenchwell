using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Wrenchwell.Data;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 6 round R3a structural checks (Runs/Run6/work/dev_scratch/r3_contract.md, section 0 binding; RPT-01, 02, 19, 22, 04, 23, PLT-31,
/// CO-R6-6). Reached through source text, JSON, SQL text and reflection BY NAME, so this file compiles today and fails red until R3 exists:
/// 1. The report catalog (every ReportDefinition whose code starts "RW-") equals the Reporting spec section 13 table codes, read from the
///    spec file (orchestrator ruling: never a literal count); every definition declares a source area and verb and an export verb.
/// 2. CsvStreamWriter exists in SharedKernel; no migrated export calls CsvText.Write (the whole-file buffer); no CSV export route answers
///    Results.File(byte[]) or writes a finished array; LowStockAsync is gone (CSE-R5-48 dead code).
/// 3. DeleteGuard governs the saved-report and dashboard collections (record-specific 405).
/// 4. M071 is registered, locked and additive and creates the seven R3 tables; each is in SchemaCatalogExtras (M071) and named by a Run 6
///    Isolation class with NC1_ and NC2_; the import target_kind CHECK is widened with kpi_targets.
/// 5. The R3 audit events are registered in ReportingEvents, catalogued and written by product code.
/// Each scanner carries a control that proves it can fail.
/// </summary>
public sealed class Run6RoundR3Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static readonly string[] R3Tables = ["saved_report", "report_share", "dashboard", "dashboard_tile", "kpi_alert_rule", "kpi_alert_recipient", "kpi_alert_firing"];

    private static string StripCs(string cs) => Regex.Replace(Regex.Replace(cs, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"//[^\n]*", string.Empty);

    private static string StripSql(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    private static Type? FindType(string name, params string[] assemblies)
    {
        _ = typeof(Program);
        foreach (var asm in assemblies)
        {
            try
            {
                var t = Assembly.Load(asm).GetTypes().FirstOrDefault(x => x.Name == name);
                if (t is not null) return t;
            }
            catch (FileNotFoundException)
            {
            }
            catch (ReflectionTypeLoadException)
            {
            }
        }

        return null;
    }

    // ============================================================================ 1. the catalog equals spec section 13

    /// <summary>The report codes of the spec section 13 table (first cell of each row), read from the file.</summary>
    public static List<string> SpecCodes(string spec)
    {
        var a = spec.IndexOf("## 13.", StringComparison.Ordinal);
        var b = spec.IndexOf("## 14.", a + 1, StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a, "spec section 13 found");
        return [.. Regex.Matches(spec[a..b], @"^\|\s*(RW-[A-Z]{2}-\d{2})\s*\|", RegexOptions.Multiline).Select(m => m.Groups[1].Value)];
    }

    private static string Spec() => File.ReadAllText(Path.Combine(RepoRoot, "docs", "prebuild", "FunctionalSpec_Wrenchwell_Reporting_v1.md"));

    [Fact] // control: the spec parser reads table rows only (a code in prose is not a row) and finds every row
    public void Control_GivenSpecText_WhenParsed_ThenOnlyTableRows()
    {
        var text = "## 13. x\nRW-XX-99 in prose\n| RW-WO-01 | a |\n| RW-PM-02 | b |\n## 14. y\n| RW-ZZ-01 | c |";
        Assert.Equal(new[] { "RW-WO-01", "RW-PM-02" }, SpecCodes(text));
        Assert.True(SpecCodes(Spec()).Count >= 24, "the real spec table parses");
    }

    /// <summary>Every report definition instance reachable from a static field or property of the Reporting assemblies (single or a sequence).</summary>
    private static List<object> Definitions()
    {
        var defType = FindType("ReportDefinition", "Wrenchwell.Modules.Reporting.Contracts", "Wrenchwell.Modules.Reporting")
                      ?? throw new Xunit.Sdk.XunitException("ReportDefinition does not exist");
        var found = new List<object>();
        foreach (var asm in new[] { defType.Assembly, Assembly.Load("Wrenchwell.Modules.Reporting") }.Distinct())
        {
            foreach (var t in asm.GetTypes().Where(t => !t.ContainsGenericParameters))
            {
                var members = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Select(f => (Type: f.FieldType, Get: (Func<object?>)(() => f.GetValue(null))))
                    .Concat(t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Where(p => p.GetIndexParameters().Length == 0)
                        .Select(p => (Type: p.PropertyType, Get: (Func<object?>)(() => p.GetValue(null)))));
                foreach (var (type, get) in members)
                {
                    object? value;
                    try
                    {
                        if (!(defType.IsAssignableFrom(type) || (typeof(IEnumerable).IsAssignableFrom(type) && type != typeof(string) && type.IsGenericType
                                                                    && type.GetGenericArguments().Any(defType.IsAssignableFrom)))) continue;
                        value = get();
                    }
                    catch (TargetInvocationException)
                    {
                        continue;
                    }

                    if (value is null) continue;
                    if (defType.IsInstanceOfType(value)) found.Add(value);
                    else if (value is IEnumerable many) found.AddRange(many.Cast<object>().Where(defType.IsInstanceOfType));
                }
            }
        }

        return found.Distinct().ToList();
    }

    private static string? Prop(object o, string name) => o.GetType().GetProperty(name)?.GetValue(o) is { } v ? v.ToString() : null;

    private static string? Verb(object def, string direct, string nested)
    {
        if (Prop(def, direct) is { Length: > 0 } v) return v;
        var source = def.GetType().GetProperty(nested)?.GetValue(def);
        return source is null || source is string ? source as string : Prop(source, "Verb");
    }

    private static List<object> Catalog() => [.. Definitions().Where(d => Prop(d, "Code") is { } c && c.StartsWith("RW-", StringComparison.Ordinal))];

    [Fact] // orchestrator R3 ruling / RPT-01 / spec 13: the catalog's RW- codes equal the spec section 13 table, no more, no fewer, no duplicates
    public void RPT01_GivenReportDefinitions_WhenComparedWithSpecSection13_ThenEqual()
    {
        var spec = SpecCodes(Spec()).Order(StringComparer.Ordinal).ToList();
        var codes = Catalog().Select(d => Prop(d, "Code")!).ToList();

        Assert.True(codes.Count == codes.Distinct().Count(), "duplicate catalog codes: " + string.Join(", ", codes.GroupBy(c => c).Where(g => g.Count() > 1).Select(g => g.Key)));
        Assert.Equal(spec, codes.Distinct().Order(StringComparer.Ordinal).ToList());
    }

    [Fact] // contract 2 / RS5 C-29: every catalog definition declares its dataset source area and verb and its export verb (source export verb, else view)
    public void RPT01_GivenCatalogDefinitions_WhenReflected_ThenEachDeclaresSourceAndExportVerb()
    {
        var defs = Catalog();
        Assert.NotEmpty(defs);
        var noSource = defs.Where(d => string.IsNullOrWhiteSpace(Verb(d, "SourceVerb", "Source")) || string.IsNullOrWhiteSpace(Prop(d, "SourceArea") ?? Prop(d.GetType().GetProperty("Source")?.GetValue(d) ?? d, "Area")))
            .Select(d => Prop(d, "Code")).ToList();
        var noExport = defs.Where(d => Verb(d, "ExportVerb", "Export") is not { Length: > 0 } v || v is not ("export" or "view")).Select(d => Prop(d, "Code")).ToList();
        Assert.True(noSource.Count == 0, "without a source area and verb: " + string.Join(", ", noSource));
        Assert.True(noExport.Count == 0, "without an export verb (export | view): " + string.Join(", ", noExport));
    }

    // ============================================================================ 2. one streaming writer, every export migrated

    private static readonly string[] ExportSources =
    [
        "Wrenchwell.Modules.Inventory/InventoryExports.cs", "Wrenchwell.Modules.Inventory/CountService.cs", "Wrenchwell.Modules.Inventory/CalibrationService.cs",
        "Wrenchwell.Modules.Inventory/StockService.cs", "Wrenchwell.Modules.Purchasing/PurchasingExports.cs", "Wrenchwell.Modules.Purchasing/PurchaseOrderDocuments.cs",
        "Wrenchwell.Modules.Work/WorkExports.cs", "Wrenchwell.Modules.Scheduling/InspectionService.cs", "Wrenchwell.Modules.Scheduling/PlanningFreeze.cs",
        "Wrenchwell.Modules.Scheduling/PlanningPrint.cs", "Wrenchwell.Modules.Scheduling/PmScheduleImport.cs", "Wrenchwell.Modules.Automation/AutomationRunLog.cs",
    ];

    [Fact] // CO-R6-6 required behaviour 1: CsvStreamWriter exists in SharedKernel with WriteAsync(Stream, ..., IAsyncEnumerable<...>, CancellationToken)
    public void CO_R6_6_GivenSharedKernel_WhenReflected_ThenCsvStreamWriterExists()
    {
        var t = typeof(Wrenchwell.SharedKernel.CsvText).Assembly.GetTypes().FirstOrDefault(x => x.Name == "CsvStreamWriter");
        Assert.True(t is not null, "Wrenchwell.SharedKernel.CsvStreamWriter exists");
        Assert.Contains(t!.GetMethods(), m => m.Name == "WriteAsync" && m.GetParameters().Any(p => p.ParameterType.IsGenericType
            && p.ParameterType.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>)));
    }

    [Fact] // CO-R6-6 required behaviour 2 / PLT-31-AC4: no migrated export builds the whole file with CsvText.Write (the single-sourced cell code stays)
    public void CO_R6_6_GivenExportSources_WhenScanned_ThenNoWholeFileCsvTextWrite()
    {
        var offenders = ExportSources.Where(f => Regex.IsMatch(StripCs(File.ReadAllText(Path.Combine(Src, f))), @"\bCsvText\.Write\s*\(")).ToList();
        Assert.True(offenders.Count == 0, "still buffering the whole file with CsvText.Write: " + string.Join(", ", offenders));
        Assert.Matches(@"\bCsvText\.Write\s*\(", "var b = CsvText.Write(h, rows);"); // control
    }

    /// <summary>The handler text of each CSV export route (from its Map call to the next Map call) in <paramref name="file"/>.</summary>
    public static IEnumerable<(string Route, string Body)> CsvRoutes(string text)
    {
        var maps = Regex.Matches(text, @"\.Map(Get|Post)\(""(?<r>[^""]+)""");
        for (var i = 0; i < maps.Count; i++)
        {
            var route = maps[i].Groups["r"].Value;
            if (!Regex.IsMatch(route, @"(\.csv$|/export$|/csv$)") || route.Contains("template", StringComparison.Ordinal)) continue;
            var end = i + 1 < maps.Count ? maps[i + 1].Index : text.Length;
            yield return (route, text[maps[i].Index..end]);
        }
    }

    [Fact] // CO-R6-6 test notes / PLT-31-AC4 / spec R 15.1: no CSV export route answers Results.File(byte[]) or writes a finished array into Results.Stream
    public void CO_R6_6_GivenEndpoints_WhenScanned_ThenNoBufferedCsvRoute()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Api", "Endpoints");
        var routes = Directory.GetFiles(dir, "*.cs").Where(f => !Path.GetFileName(f).StartsWith("Records", StringComparison.Ordinal))
            .SelectMany(f => CsvRoutes(StripCs(File.ReadAllText(f))).Select(r => (File: Path.GetFileName(f), r.Route, r.Body))).ToList();
        Assert.True(routes.Count >= 15, $"the scanner finds the CSV export routes ({routes.Count})");
        var buffered = routes.Where(r => r.Body.Contains("Results.File(", StringComparison.Ordinal) || Regex.IsMatch(r.Body, @"WriteAsync\(\s*\w+\.Content\b"))
            .Select(r => $"{r.File} {r.Route}").ToList();
        Assert.True(buffered.Count == 0, "buffered CSV routes: " + string.Join("; ", buffered));
        // control: a buffered route is caught
        Assert.Single(CsvRoutes("api.MapGet(\"/x/export.csv\", async () => { return Results.File(f.Content, \"text/csv\", n); });"),
            r => r.Body.Contains("Results.File(", StringComparison.Ordinal));
    }

    [Fact] // CO-R6-6-AC9 / CSE-R5-48: the dead PurchasingNotices.LowStockAsync is deleted
    public void CO_R6_6_AC9_GivenPurchasingNotices_WhenScanned_ThenLowStockAsyncAbsent()
    {
        var path = Path.Combine(Src, "Wrenchwell.Modules.Purchasing", "PurchasingNotices.cs");
        var text = File.Exists(path) ? StripCs(File.ReadAllText(path)) : string.Empty;
        Assert.DoesNotMatch(@"\bLowStockAsync\b", text);
    }

    // ============================================================================ 3. delete guard

    [Fact] // contract 0 / RPT-02-AC7 / RPT-19-AC7: DeleteGuard's Governed table holds the saved-report and dashboard collections (a DELETE is refused record-specifically)
    public void Contract0_GivenDeleteGuard_WhenRead_ThenSavedReportsAndDashboardsGoverned()
    {
        var text = StripCs(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Api", "Infrastructure", "DeleteGuard.cs")));
        Assert.Matches(@"\[""(saved|saved-reports)""\]\s*=\s*\(""saved_report"",\s*""app\.saved_report""", text);
        Assert.Matches(@"\[""dashboards""\]\s*=\s*\(""dashboard"",\s*""app\.dashboard""", text);
    }

    // ============================================================================ 4. M071

    private static string? M071File() => Directory.GetFiles(SqlDir, "M071_*.sql").SingleOrDefault();

    [Fact] // contract 7: M071 exists, is registered and locked, creates the seven R3 tables, and is additive (no DROP, no RENAME)
    public void Contract7_GivenM071_WhenRead_ThenRegisteredLockedAdditiveAndCreatesTheTables()
    {
        var file = M071File();
        Assert.True(file is not null, "Migrations/Sql/M071_*.sql exists");
        Assert.Matches(@"\[Migration\(""\d{11}071_M071_\w+""\)\]", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(file), doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name));
        var sql = StripSql(File.ReadAllText(file!));
        var missing = R3Tables.Where(t => !Regex.IsMatch(sql, $@"CREATE TABLE app\.{t} \(")).ToList();
        Assert.True(missing.Count == 0, "M071 does not create: " + string.Join(", ", missing));
        Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN)\b|\bRENAME\s+(COLUMN|TO)\b", sql);
    }

    [Fact] // contract 7 / D22: SchemaCatalogExtras lists each R3 table in group M071 with a non-null org_id
    public void Contract7_GivenSchemaCatalogExtras_WhenRead_ThenR3TablesListed()
    {
        var missing = R3Tables.Where(t => SchemaCatalogExtras.Tables.SingleOrDefault(x => x.Schema == "app" && x.Table == t) is not { Group: "M071", HasOrgId: true, OrgIdNotNull: true })
            .ToList();
        Assert.True(missing.Count == 0, "not listed (M071, org_id not null): " + string.Join(", ", missing));
    }

    [Fact] // contract 7 / D22: a Run 6 integration class with "Isolation" in its name names each R3 table and carries NC1_ and NC2_
    public void Contract7_GivenRun6IsolationClasses_WhenScanned_ThenEveryR3TableCovered()
    {
        var dir = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Run6");
        var classes = Directory.GetFiles(dir, "*.cs").Select(File.ReadAllText)
            .Where(t => Regex.IsMatch(t, @"\bclass\s+\w*Isolation\w*\b") && t.Contains("NC1_", StringComparison.Ordinal) && t.Contains("NC2_", StringComparison.Ordinal)).ToList();
        var missing = R3Tables.Where(table => !classes.Any(c => c.Contains($"\"{table}\"", StringComparison.Ordinal))).ToList();
        Assert.True(missing.Count == 0, "no Isolation class covers: " + string.Join(", ", missing));
    }

    [Fact] // contract 6 / PLT-31-AC9: the LAST migration defining the import template target_kind CHECK lists kpi_targets (widened, not replaced)
    public void Contract6_GivenImportTargetKindCheck_WhenLatestRead_ThenKpiTargetsListed()
    {
        var last = Directory.GetFiles(SqlDir, "*.sql").OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal)
            .Select(f => StripSql(File.ReadAllText(f))).Where(s => Regex.IsMatch(s, @"(?is)import_template.{0,400}target_kind\s+IN\s*\(")).LastOrDefault();
        Assert.True(last is not null, "a migration defines the import target_kind CHECK");
        var list = Regex.Matches(last!, @"(?is)target_kind\s+IN\s*\(([^)]*)\)").Last().Groups[1].Value;
        Assert.Contains("'kpi_targets'", list, StringComparison.Ordinal);
        Assert.Contains("'parts'", list, StringComparison.Ordinal);
    }

    // ============================================================================ builder timeout and error codes (structural proof, R3BuilderTests note)

    [Fact] // contract 0 / 3: the builder sets statement_timeout for its query from rule reporting.query timeout_seconds and answers query_timeout; the orchestrator's codes are in ReportingErrors
    public void Contract3_GivenReportingSource_WhenScanned_ThenStatementTimeoutFromRuleAndCodesPresent()
    {
        var code = string.Join("\n", Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Modules.Reporting"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).Select(f => StripCs(File.ReadAllText(f))));
        Assert.Matches(@"(?i)statement_timeout", code);
        Assert.Matches(@"timeout_seconds|TimeoutSeconds", code);
        var errors = (FindType("ReportingErrors", "Wrenchwell.Modules.Reporting.Contracts") ?? throw new Xunit.Sdk.XunitException("ReportingErrors"))
            .GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();
        var missing = new[] { "column_unknown", "column_cost_forbidden", "operator_invalid", "query_timeout" }.Where(e => !errors.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "ReportingErrors lacks: " + string.Join(", ", missing));
    }

    // ============================================================================ 5. events

    [Fact] // A2 / C-03: the R3 events are registered in ReportingEvents, catalogued in docs/audit/event-catalog.md and written by product code
    public void Contract_GivenR3Events_WhenScanned_ThenRegisteredCataloguedAndWritten()
    {
        var events = (FindType("ReportingEvents", "Wrenchwell.Modules.Reporting.Contracts") ?? throw new Xunit.Sdk.XunitException("ReportingEvents"))
            .GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).ToDictionary(f => (string)f.GetRawConstantValue()!, f => f.Name);
        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        var code = string.Join("\n", Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Modules.Reporting"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).Select(f => StripCs(File.ReadAllText(f))));
        var problems = new List<string>();
        foreach (var name in new[]
                 {
                     "reporting.export.created", "reporting.report.saved", "reporting.report.shared", "reporting.report.retired", "reporting.dashboard.saved",
                     "reporting.dashboard.retired", "reporting.alert.saved", "reporting.alert.retired", "reporting.alert.fired",
                 })
        {
            if (!events.TryGetValue(name, out var field)) problems.Add($"{name}: not in ReportingEvents");
            else if (!Regex.IsMatch(code, $@"ReportingEvents\.{field}\b")) problems.Add($"{name}: not written by product code");
            if (!catalog.Contains(name, StringComparison.Ordinal)) problems.Add($"{name}: not in event-catalog.md");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }
}
