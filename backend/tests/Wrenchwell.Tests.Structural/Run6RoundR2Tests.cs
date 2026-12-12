using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Wrenchwell.Data;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 6 round R2 structural checks (Runs/Run6/work/dev_scratch/r2_contract.md, binding; RPT-09, 10, 11, 12, 27, 18, 15, CO-R6-5). Reached
/// through source text, JSON, SQL text and reflection BY NAME, so this file compiles today and fails red until R2 exists:
/// 1. DataQualityKinds.All equals the data_quality_item_kind_check list (ten kinds with meter_outlier; RPT-18).
/// 2. Every non-deferred seeded KPI code has exactly one IKpiCalculator (found by reflection) and KpiComputeRegistry.IsComputed says so; the
///    change-set section 6 deferred codes stay definition-only (no calculator, IsComputed false); every calculator class is [RuleGoverned].
/// 3. M070 is registered in Migrations.cs and migrations.lock.json; app.report_budget is created there, listed in SchemaCatalogExtras (M070,
///    non-null org_id) and named by a Run 6 Isolation class with NC1_ and NC2_.
/// 4. reporting.budget.set / reporting.budget.retired are in ReportingEvents, in docs/audit/event-catalog.md and written by product code; the
///    R2 error codes are in ReportingErrors.
/// 5. Every compliance ReportDefinition declares a source area and verb (contract 4).
/// Each scanner carries a control that proves it can fail.
/// </summary>
public sealed class Run6RoundR2Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static readonly string[] Deferred =
    [
        "wo.backlog_weeks", "wo.cycle_time", "wo.response_met", "wo.request_volume", "wo.labor_utilization",
        "asset.out_of_service_hours", "pm.effectiveness", "pm.coverage_critical",
        "inv.parts_available_at_start", "inv.stock_pct_of_rav", "inv.count_accuracy", "po.cycle_time", "vendor.lead_time_performance",
    ];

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

    private static Assembly Reporting()
    {
        _ = typeof(Program);
        return Assembly.Load("Wrenchwell.Modules.Reporting");
    }

    private static string StripCs(string cs) => Regex.Replace(Regex.Replace(cs, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"//[^\n]*", string.Empty);

    private static string StripSql(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    private static List<string> SeededCodes()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        return doc.RootElement.GetProperty("kpi_defaults").EnumerateArray().Select(k => k.GetProperty("code").GetString()!).ToList();
    }

    // ============================================================================ 1. data-quality kinds

    /// <summary>The kinds of the LAST migration that (re)defines data_quality_item_kind_check.</summary>
    public static List<string> CheckKinds(IEnumerable<(string File, string Sql)> migrations)
    {
        var last = migrations.OrderBy(m => m.File, StringComparer.Ordinal)
            .Select(m => Regex.Match(StripSql(m.Sql), @"data_quality_item_kind_check\s+CHECK\s*\(\s*kind\s+IN\s*\((.*?)\)\s*\)", RegexOptions.Singleline))
            .LastOrDefault(x => x.Success);
        return last is null ? [] : Regex.Matches(last.Groups[1].Value, "'([a-z_]+)'").Select(x => x.Groups[1].Value).ToList();
    }

    [Fact] // RPT-18 spec-accuracy / contract 3: DataQualityKinds.All equals the CHECK list of data_quality_item (ten kinds, meter_outlier included)
    public void RPT18_GivenDataQualityKinds_WhenComparedWithTheCheck_ThenEqual()
    {
        var check = CheckKinds(Directory.GetFiles(SqlDir, "M*.sql").Select(f => (Path.GetFileName(f), File.ReadAllText(f))));
        Assert.Contains("meter_outlier", check); // detector control: the M051 re-add is found
        var type = FindType("DataQualityKinds", "Wrenchwell.Modules.Assets") ?? throw new Xunit.Sdk.XunitException("DataQualityKinds");
        var all = ((IEnumerable)(type.GetField("All")?.GetValue(null) ?? type.GetProperty("All")?.GetValue(null)!)).Cast<string>().ToList();
        Assert.Equal(check.Order(StringComparer.Ordinal), all.Order(StringComparer.Ordinal));
        Assert.Equal(10, all.Count);
    }

    [Fact] // control: the CHECK parser reads the latest definition, not an earlier one
    public void RPT18_GivenTwoCheckDefinitions_WhenParsed_ThenLatestWins()
    {
        var kinds = CheckKinds([
            ("M008_a.sql", "ALTER TABLE x ADD CONSTRAINT data_quality_item_kind_check CHECK (kind IN ('a','b'));"),
            ("M051_b.sql", "ALTER TABLE x ADD CONSTRAINT data_quality_item_kind_check CHECK (kind IN ('a','b','c'));"),
        ]);
        Assert.Equal(["a", "b", "c"], kinds);
    }

    // ============================================================================ 2. calculators

    /// <summary>Every calculator class of the Reporting module (implements an interface named IKpiCalculator) with its Code.</summary>
    private static List<(Type Type, string Code)> Calculators()
    {
        var types = Reporting().GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && t.GetInterfaces().Any(i => i.Name == "IKpiCalculator")).ToList();
        return types.Select(t => (t, (string)t.GetProperty("Code")!.GetValue(RuntimeHelpers.GetUninitializedObject(t))!)).ToList();
    }

    private static bool IsComputed(string code)
    {
        var registry = Reporting().GetTypes().Single(t => t.Name == "KpiComputeRegistry");
        return (bool)registry.GetMethod("IsComputed", BindingFlags.Public | BindingFlags.Static, [typeof(string)])!.Invoke(null, [code])!;
    }

    [Fact] // contract 1: every seeded KPI code outside the change-set section 6 deferred list has exactly one calculator and IsComputed is true; no calculator names an unknown code
    public void Contract1_GivenSeededCodes_WhenCalculatorsScanned_ThenEveryNonDeferredCodeComputed()
    {
        var seeded = SeededCodes();
        Assert.Equal(51, seeded.Count); // detector control (Run 6 K302/K308: inv.scrap_cost)
        Assert.All(Deferred, d => Assert.Contains(d, seeded));
        var calcs = Calculators();
        Assert.True(calcs.Count >= 2, "the calculators are found by reflection (R1 has two)"); // detector control

        var missing = seeded.Except(Deferred).Where(c => calcs.Count(x => x.Code == c) != 1).ToList();
        Assert.True(missing.Count == 0, "non-deferred codes without exactly one calculator: " + string.Join(", ", missing));
        var unknown = calcs.Where(x => !seeded.Contains(x.Code)).Select(x => x.Type.Name + ":" + x.Code).ToList();
        Assert.True(unknown.Count == 0, "calculators of unknown codes: " + string.Join(", ", unknown));
        var notComputed = seeded.Except(Deferred).Where(c => !IsComputed(c)).ToList();
        Assert.True(notComputed.Count == 0, "KpiComputeRegistry.IsComputed false for: " + string.Join(", ", notComputed));
    }

    [Fact] // contract 1 / change set 6: the deferred codes stay "Definition only, not yet computed": no calculator and IsComputed false
    public void Contract1_GivenDeferredCodes_WhenScanned_ThenDefinitionOnly()
    {
        var calcs = Calculators();
        var computed = Deferred.Where(d => calcs.Any(x => x.Code == d) || IsComputed(d)).ToList();
        Assert.True(computed.Count == 0, "deferred codes with a calculator: " + string.Join(", ", computed));
    }

    [Fact] // contract 1 / R 2.12: every calculator class is [RuleGoverned] (on the class or its compute method)
    public void Contract1_GivenCalculators_WhenReflected_ThenEveryClassRuleGoverned()
    {
        static bool Marked(MemberInfo m) => m.GetCustomAttributes(false).Any(a => a.GetType().Name == "RuleGovernedAttribute");
        var unmarked = Calculators().Where(x => !Marked(x.Type) && !x.Type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly).Any(Marked))
            .Select(x => x.Type.Name).ToList();
        Assert.True(unmarked.Count == 0, "calculators without [RuleGoverned]: " + string.Join(", ", unmarked));
    }

    // ============================================================================ 3. M070 and report_budget

    private static string? M070File() => Directory.GetFiles(SqlDir, "M070_*.sql").SingleOrDefault();

    [Fact] // contract 0 / 2: M070 exists, is registered in Migrations.cs and locked in migrations.lock.json, creates app.report_budget and adds kpi_snapshot.failure_count (additive only: no DROP, no RENAME)
    public void Contract2_GivenM070_WhenRead_ThenRegisteredLockedAndAdditive()
    {
        var file = M070File();
        Assert.True(file is not null, "Migrations/Sql/M070_*.sql exists");
        Assert.Matches(@"\[Migration\(""\d{11}070_M070_\w+""\)\]", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(file), doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name));
        var sql = StripSql(File.ReadAllText(file!));
        Assert.Matches(@"CREATE TABLE app\.report_budget \(", sql);
        Assert.Matches(@"(?is)ALTER TABLE app\.kpi_snapshot\s+ADD COLUMN (IF NOT EXISTS )?failure_count", sql);
        Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN)\b|\bRENAME\s+(COLUMN|TO)\b", sql);
    }

    [Fact] // D22: SchemaCatalogExtras lists app.report_budget in group M070 with a non-null org_id
    public void Contract2_GivenSchemaCatalogExtras_WhenRead_ThenReportBudgetListed()
    {
        var fact = SchemaCatalogExtras.Tables.SingleOrDefault(t => t.Schema == "app" && t.Table == "report_budget");
        Assert.True(fact is not null, "SchemaCatalogExtras lists app.report_budget");
        Assert.Equal("M070", fact!.Group);
        Assert.True(fact.HasOrgId && fact.OrgIdNotNull);
    }

    [Fact] // D22 / RPT-27-AC7: a Run 6 integration class with "Isolation" in its name names "report_budget" and carries NC1_ and NC2_
    public void Contract2_GivenRun6IsolationClasses_WhenScanned_ThenReportBudgetCovered()
    {
        var dir = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Run6");
        var covered = Directory.GetFiles(dir, "*.cs").Select(File.ReadAllText)
            .Any(t => Regex.IsMatch(t, @"\bclass\s+\w*Isolation\w*\b") && t.Contains("NC1_", StringComparison.Ordinal) && t.Contains("NC2_", StringComparison.Ordinal)
                      && t.Contains("\"report_budget\"", StringComparison.Ordinal));
        Assert.True(covered, "a Run 6 Isolation class covers report_budget");
    }

    [Fact] // RPT-27 / D21: system-seed.json record_types registers report_budget as retained (no purge)
    public void Contract2_GivenSystemSeed_WhenRecordTypesRead_ThenReportBudgetRetained()
    {
        using var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var hits = seed.RootElement.GetProperty("record_types").EnumerateArray()
            .Where(e => (e.TryGetProperty("table", out var t) ? t.GetString() ?? string.Empty : string.Empty).Replace("app.", string.Empty, StringComparison.Ordinal) == "report_budget").ToList();
        Assert.NotEmpty(hits);
        Assert.DoesNotContain(hits, e => e.TryGetProperty("purge", out var p) && p.ValueKind == JsonValueKind.True);
    }

    // ============================================================================ 4. events and errors

    private static List<string> Consts(string typeName) =>
        (FindType(typeName, "Wrenchwell.Modules.Reporting.Contracts") ?? throw new Xunit.Sdk.XunitException(typeName))
        .GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToList();

    [Fact] // RPT-27 / A2: reporting.budget.set and reporting.budget.retired are registered, catalogued and written by product code through ReportingEvents
    public void RPT27_GivenBudgetEvents_WhenScanned_ThenRegisteredCataloguedAndWritten()
    {
        var events = Consts("ReportingEvents");
        Assert.Contains("reporting.budget.set", events);
        Assert.Contains("reporting.budget.retired", events);
        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        Assert.Contains("reporting.budget.set", catalog, StringComparison.Ordinal);
        Assert.Contains("reporting.budget.retired", catalog, StringComparison.Ordinal);
        var code = string.Join("\n", Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Modules.Reporting"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).Select(f => StripCs(File.ReadAllText(f))));
        Assert.Matches(@"ReportingEvents\.BudgetSet\b", code);
        Assert.Matches(@"ReportingEvents\.BudgetRetired\b", code);
    }

    [Fact] // contract 6: ReportingErrors holds the R2 codes
    public void Contract6_GivenReportingErrors_WhenReflected_ThenR2CodesPresent()
    {
        var errors = Consts("ReportingErrors");
        var missing = new[] { "budget_amount_invalid", "budget_period_invalid", "budget_category_invalid", "report_not_available" }.Where(e => !errors.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "ReportingErrors lacks: " + string.Join(", ", missing));
    }

    // ============================================================================ 5. compliance report definitions

    /// <summary>Every ReportDefinition instance reachable from a static field or property of the Reporting assemblies (single or a sequence).</summary>
    private static List<object> Definitions()
    {
        var defType = FindType("ReportDefinition", "Wrenchwell.Modules.Reporting.Contracts", "Wrenchwell.Modules.Reporting")
                      ?? throw new Xunit.Sdk.XunitException("ReportDefinition does not exist yet (contract 4)");
        var found = new List<object>();
        foreach (var asm in new[] { defType.Assembly, Reporting() }.Distinct())
        {
            foreach (var t in asm.GetTypes().Where(t => !t.ContainsGenericParameters))
            {
                var members = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Select(f => (Type: f.FieldType, Get: (Func<object?>)(() => f.GetValue(null))))
                    .Concat(t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Where(p => p.GetIndexParameters().Length == 0)
                        .Select(p => (Type: p.PropertyType, Get: (Func<object?>)(() => p.GetValue(null)))));
                foreach (var (type, get) in members)
                {
                    if (defType.IsAssignableFrom(type) && get() is { } one) found.Add(one);
                    else if (typeof(IEnumerable).IsAssignableFrom(type) && type != typeof(string) && type.IsGenericType && type.GetGenericArguments().Any(defType.IsAssignableFrom)
                             && get() is IEnumerable many)
                        found.AddRange(many.Cast<object>());
                }
            }
        }

        return found.Distinct().ToList();
    }

    private static string? Prop(object o, string name) => o.GetType().GetProperty(name)?.GetValue(o) is { } v ? v.ToString() : null;

    private static string? Verb(object def)
    {
        if (Prop(def, "SourceVerb") is { Length: > 0 } v) return v;
        var source = def.GetType().GetProperty("Source")?.GetValue(def);
        return source is null ? null : Prop(source, "Verb");
    }

    [Fact] // contract 4 / RPT-15: at least seven compliance report definitions exist and each declares a source area and verb (an unbuilt source still names the verb its tile needs)
    public void Contract4_GivenComplianceDefinitions_WhenReflected_ThenEachDeclaresASourceVerb()
    {
        var compliance = Definitions().Where(d => string.Equals(Prop(d, "Family"), "compliance", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(compliance.Count >= 7, $"compliance report definitions ({compliance.Count})");
        var bad = compliance.Where(d => string.IsNullOrWhiteSpace(Verb(d))).Select(d => Prop(d, "Code")).ToList();
        Assert.True(bad.Count == 0, "compliance definitions without a source verb: " + string.Join(", ", bad));
    }
}
