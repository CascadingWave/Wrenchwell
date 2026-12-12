using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 6 round R1 structural checks for the reporting foundation (Runs/Run6/work/dev_scratch/r1_contract.md, binding; RPT-05, RPT-06, RPT-07,
/// RPT-08, RPT-13, RPT-14). Written before the code: the Reporting module is reached through source text, JSON, SQL text and reflection BY
/// NAME only, so this file compiles today and fails red until R1 exists. Every scanner carries a control that proves it can fail.
/// 1. The reports area in the four places (Areas/AreaActions, system-seed.json, TenantProvisioning Definitions/AllAreas/UpgradeAreas) and the
///    frontend keys; no permission CHECK migration (existing verbs only).
/// 2. system-seed.json kpi_defaults (50 codes) and the reporting rule sets (contract 10).
/// 3. ReportingEvents (unique, three segments, every name in docs/audit/event-catalog.md, the R1 names written by product code),
///    ReportingErrors (contract 9) and ReportingEntityTypes (contract 1).
/// 4. Endpoints: every /api/v1/reports route carries Requires(reports, verb) (or an explicit public marker; none expected); the R1 routes exist
///    once with their verbs; writes carry the operation-id marker.
/// 5. [RuleGoverned] no-literal scan over the Reporting module; compute and RAG classes are marked.
/// 6. No IMemoryCache / OutputCache / distributed cache in Reporting (RPT-07-AC3, D5).
/// 7. RPT-06: no tier / plan / edition / entitlement / pack switch in Reporting; no reporting LimitKinds member.
/// 8. Operator boundary extended to Reporting (PLT-43, RPT-05-AC7) with a failing control.
/// 9. Run 6 tables covered by an Isolation class with NC1_ and NC2_ (Run5RoundR4Tests pattern); SchemaCatalogExtras, lock file, retention.
/// 10. ModuleReferenceTests still hold with the Reporting projects present.
/// </summary>
public sealed class Run6RoundR1ReportingTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SeedPath => Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json");

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static readonly string[] ReportVerbs = ["view", "create", "edit", "approve", "export", "administer"];

    private static readonly string[] Run6Tables = ["kpi_definition", "kpi_definition_version", "kpi_target", "kpi_snapshot"];

    private static readonly string[] R1Events =
        ["reporting.kpi.version_drafted", "reporting.kpi.version_approved", "reporting.kpi.version_superseded", "reporting.kpi.target_set", "reporting.snapshot.recomputed"];

    private static readonly string[] ErrorCodes =
    [
        "report_source_forbidden", "kpi_parameter_invalid", "kpi_draft_exists", "kpi_effective_date_past", "kpi_effective_date_passed", "kpi_change_reason_required",
        "kpi_no_change", "kpi_self_approval", "kpi_version_not_draft", "kpi_no_direction", "scope_not_supported", "target_value_invalid", "target_effective_date_past",
        "snapshot_period_open", "reason_required",
    ];

    // ------------------------------------------------------------------------------------------- helpers

    private static string StripCsComments(string cs) => Regex.Replace(Regex.Replace(cs, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"//[^\n]*", string.Empty);

    private static string StripSqlComments(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    private static List<string> SourceFiles(string root) =>
        !Directory.Exists(root)
            ? []
            : Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase) || s.Equals("obj", StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>The Reporting module, its contracts, its registration and its endpoints (the files the R1 scans cover).</summary>
    private static List<string> ReportingFiles()
    {
        var files = SourceFiles(Path.Combine(Src, "Wrenchwell.Modules.Reporting")).Concat(SourceFiles(Path.Combine(Src, "Wrenchwell.Modules.Reporting.Contracts"))).ToList();
        foreach (var f in new[] { Path.Combine(Src, "Wrenchwell.Hosting", "ReportingRegistration.cs"), Path.Combine(Src, "Wrenchwell.Api", "Endpoints", "ReportingEndpoints.cs") })
            if (File.Exists(f)) files.Add(f);
        Assert.True(files.Count >= 6, $"the Reporting module, contracts, registration and endpoints exist ({files.Count} files)");
        return files;
    }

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

    private static (string Field, string Value)[] Consts(Type t) =>
        [.. t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
            .Select(f => (f.Name, (string)f.GetRawConstantValue()!))];

    private static int MigrationNo(string file) => int.Parse(Regex.Match(Path.GetFileName(file), @"^M(\d+)_").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

    private static List<string> Run6MigrationFiles() =>
        Directory.GetFiles(SqlDir, "M*.sql").Where(f => Regex.IsMatch(Path.GetFileName(f), @"^M\d+_") && MigrationNo(f) >= 69).OrderBy(f => f, StringComparer.Ordinal).ToList();

    private static string Run6Sql => string.Join("\n", Run6MigrationFiles().Select(f => StripSqlComments(File.ReadAllText(f).Replace("\r\n", "\n", StringComparison.Ordinal))));

    // ============================================================================ 1. four places

    [Fact] // RPT-05-AC1 place 1: Areas.Reports = "reports" and AreaActions.Of("reports") lists exactly view, create, edit, approve, export, administer
    public void RPT05_AC1_GivenAccessContracts_WhenReflected_ThenReportsAreaAndVerbs()
    {
        var field = typeof(Areas).GetField("Reports", BindingFlags.Public | BindingFlags.Static);
        Assert.True(field is not null && (string?)field.GetRawConstantValue() == "reports", "AccessContracts: Areas.Reports = \"reports\"");
        Assert.Equal(ReportVerbs.Order(StringComparer.Ordinal), AreaActions.Of("reports").Order(StringComparer.Ordinal));
    }

    [Fact] // RPT-05-AC1 place 2: system-seed.json permission_areas lists reports, area_actions.reports the six verbs, sensitive_actions covers approve, export and administer
    public void RPT05_AC1_GivenSystemSeed_WhenRead_ThenReportsAreaActionsAndSensitive()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(SeedPath));
        var root = doc.RootElement;
        Assert.Contains("reports", root.GetProperty("permission_areas").EnumerateArray().Select(x => x.GetString()));
        Assert.True(root.GetProperty("area_actions").TryGetProperty("reports", out var verbs), "system-seed.json area_actions.reports");
        Assert.Equal(ReportVerbs.Order(StringComparer.Ordinal), verbs.EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal));
        var sensitive = root.GetProperty("sensitive_actions").EnumerateArray().Select(x => x.GetString()!).ToList();
        foreach (var key in new[] { "reports.approve", "reports.export", "reports.administer" })
            Assert.True(sensitive.Contains(key) || sensitive.Contains(key.Split('.')[1]), $"system-seed.json sensitive_actions covers {key}");
    }

    [Fact] // RPT-05-AC1 places 3 and 4: TenantProvisioning AllAreas and UpgradeAreas name A.Reports; Supervisor, Planner, Auditor, Storeroom and Technician carry an explicit reports grant; Requester and Operator/Driver carry none
    public void RPT05_AC1_GivenTenantProvisioning_WhenRead_ThenReportsInAllAreasUpgradeAreasAndDefinitions()
    {
        var src = StripCsComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Tenancy", "TenantProvisioning.cs")));
        var all = Regex.Match(src, @"IEnumerable<string> AllAreas\(\)\s*=>[^;]+;", RegexOptions.Singleline).Value;
        var upgrade = Regex.Match(src, @"UpgradeAreas\s*=[^;]+;", RegexOptions.Singleline).Value;
        Assert.NotEmpty(all); // detector control
        Assert.NotEmpty(upgrade);
        Assert.Contains("A.Reports", all, StringComparison.Ordinal);
        Assert.Contains("A.Reports", upgrade, StringComparison.Ordinal);

        string Block(string role)
        {
            var m = Regex.Match(src, @"\[BaselineRoles\." + role + @"\]\s*=\s*\((.*?)(?=\n\s*\[BaselineRoles\.|\n\s*\};)", RegexOptions.Singleline);
            Assert.True(m.Success, $"the {role} definition is found"); // detector control
            return m.Groups[1].Value;
        }

        foreach (var role in new[] { "Supervisor", "Planner", "Auditor", "Storeroom", "Technician" })
            Assert.Matches(@"\(A\.Reports,\s*\[", Block(role));
        foreach (var role in new[] { "Requester", "OperatorDriver" })
            Assert.DoesNotContain("A.Reports", Block(role), StringComparison.Ordinal);
    }

    [Fact] // RPT-05-AC1 place 5: the frontend guards reports routes by key (a non-spec source file names 'reports.view')
    public void RPT05_AC1_GivenFrontend_WhenScanned_ThenReportsPermissionKeys()
    {
        var app = Path.Combine(RepoRoot, "frontend", "src", "app");
        var hits = Directory.EnumerateFiles(app, "*.ts", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal) && File.ReadAllText(f).Contains("'reports.view'", StringComparison.Ordinal)).ToList();
        Assert.True(hits.Count >= 1, "a frontend source file guards with 'reports.view'");
    }

    [Fact] // RPT-05-AC1 / D2: no Run 6 migration redefines the permission action CHECK (the reports verbs already exist)
    public void RPT05_AC1_GivenRun6Migrations_WhenRead_ThenNoPermissionCheckWidening()
    {
        Assert.True(Run6MigrationFiles().Count >= 1, "a Run 6 migration (M069 or later) exists");
        // Run 12 (disclosed amendment, F524): the Safety verbs templates and acknowledge_floor are new verb words (S22, S31), so M117 re-adds the
        // CHECK; that one migration is a named allow-list entry, every other M069+ migration still may not redefine the CHECK
        // Run 14 R1 (disclosed amendment, F1356): accept_history is a new verb word (RR26, RC4), so M223 re-adds the CHECK; a second named entry
        // Run 14 R5 (disclosed amendment, F1337): release_schedule is a new verb word (REF-48, RC4), so M245 re-adds the CHECK; a third named entry
        // Run 14 R7 (disclosed amendment, H31, F1465): decide_start and approve_migration are new verb words (REF-73, RR27), so M251 re-adds the CHECK; a fourth named entry
        // Run 15 R5 (disclosed amendment, F1676): M274_FoodReclassifyVerb widens permission_action_check for the food reclassify verb, the same precedent as M251
        string[] allowed = ["M117", "M223", "M245", "M251", "M274"];
        var others = Run6MigrationFiles().Where(f => !allowed.Any(a => Path.GetFileName(f).StartsWith(a + "_", StringComparison.Ordinal)));
        var sql = string.Join("\n", others.Select(f => StripSqlComments(File.ReadAllText(f).Replace("\r\n", "\n", StringComparison.Ordinal))));
        Assert.DoesNotContain("permission_action_check", sql, StringComparison.Ordinal);
    }

    // ============================================================================ 2. seed: KPI defaults and rule sets

    [Fact] // RPT-08-AC1 / contract 5: system-seed.json kpi_defaults holds 50 unique codes of the contract shape, including the R1 KPIs and the four settings owners, each with the contract citation
    public void RPT08_AC1_GivenSystemSeed_WhenKpiDefaultsRead_ThenFiftyCodes()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(SeedPath));
        Assert.True(doc.RootElement.TryGetProperty("kpi_defaults", out var kpis), "system-seed.json kpi_defaults");
        var items = kpis.EnumerateArray().ToList();
        var codes = items.Select(k => k.GetProperty("code").GetString()!).ToList();
        Assert.Equal(51, codes.Count); // Run 6 K302/K308: inv.scrap_cost
        Assert.Equal(codes.Count, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, c => Assert.Matches(@"^[a-z][a-z0-9_.]{2,59}$", c));
        Assert.All(new[] { "wo.backlog_open", "wo.overdue_count", "wo.schedule_compliance", "cost.downtime", "inv.slow_movers", "pm.compliance" }, c => Assert.Contains(c, codes));
        Assert.All(items, k => Assert.Contains("orchestrator default 2026-11-09, to confirm", k.GetRawText(), StringComparison.Ordinal));
    }

    [Theory] // contract 10: the reporting rule sets are seeded with their keys (values are orchestrator defaults, read through RuleLookup)
    [InlineData("reporting.rag", "amber_band_pct")]
    [InlineData("reporting.snapshot", "hour")]
    [InlineData("reporting.snapshot", "catchup_days")]
    [InlineData("reporting.snapshot", "repair_days")]
    [InlineData("reporting.trend", "periods")]
    [InlineData("reporting.export", "max_rows")]
    [InlineData("reporting.export", "queue_rows")]
    [InlineData("reporting.query", "max_rows")]
    [InlineData("reporting.query", "timeout_seconds")]
    [InlineData("reporting.print", "max_rows")]
    public void Contract10_GivenSystemSeed_WhenRuleSetsRead_ThenReportingKeysSeeded(string set, string key)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(SeedPath));
        var sets = doc.RootElement.GetProperty("rule_sets").EnumerateArray().Where(s => s.GetProperty("name").GetString() == set).ToList();
        Assert.True(sets.Count >= 1, $"rule set {set} is seeded");
        var keys = sets.SelectMany(s => s.GetProperty("values").EnumerateArray()).Select(v => v.GetProperty("key").GetString()!).ToList();
        Assert.True(keys.Any(k => k == key || k.EndsWith("." + key, StringComparison.Ordinal)), $"{set} carries {key}: {string.Join(", ", keys)}");
    }

    // ============================================================================ 3. registries

    private static Type ReportingType(string name) =>
        FindType(name, "Wrenchwell.Modules.Reporting.Contracts", "Wrenchwell.Modules.Reporting") ?? throw new Xunit.Sdk.XunitException($"{name} does not exist yet (contract 1)");

    [Fact] // contract 1 / RPT-08 test notes: ReportingEvents holds the R1 names; every constant is reporting.entity.transition (three segments, lower snake), unique, and listed in docs/audit/event-catalog.md
    public void Contract1_GivenReportingEvents_WhenReflected_ThenWellFormedUniqueAndCatalogued()
    {
        var values = Consts(ReportingType("ReportingEvents")).Select(c => c.Value).ToList();
        Assert.All(R1Events, n => Assert.Contains(n, values));
        Assert.All(values, v => Assert.Matches(@"^reporting\.[a-z]+(_[a-z]+)*\.[a-z]+(_[a-z]+)*$", v));
        Assert.Equal(values.Count, values.Distinct(StringComparer.Ordinal).Count());

        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        var missing = values.Where(v => !catalog.Contains(v, StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, "ReportingEvents names missing from docs/audit/event-catalog.md: " + string.Join(", ", missing));
    }

    [Fact] // contract 1 (registry rule): every R1 event is written by product code (ReportingEvents.Field outside the constants class); no R1 literal outside it
    public void Contract1_GivenBackendSource_WhenScanned_ThenEveryR1EventWrittenThroughTheRegistry()
    {
        var t = ReportingType("ReportingEvents");
        var consts = Consts(t).Where(c => R1Events.Contains(c.Value)).ToList();
        var files = SourceFiles(Src).Select(f => (Path: f, Text: File.ReadAllText(f))).Where(f => !Regex.IsMatch(f.Text, @"\bclass\s+ReportingEvents\b")).ToList();

        var unused = consts.Where(c => !files.Any(f => Regex.IsMatch(f.Text, @"\bReportingEvents\." + c.Field + @"\b"))).Select(c => c.Value).ToList();
        Assert.True(unused.Count == 0, "R1 audit names never written by product code: " + string.Join(", ", unused));
        var strays = files.SelectMany(f => R1Events.Where(n => f.Text.Contains('"' + n + '"', StringComparison.Ordinal)).Select(n => $"{Path.GetRelativePath(Src, f.Path)}: {n}")).ToList();
        Assert.True(strays.Count == 0, "R1 audit literals outside ReportingEvents: " + string.Join("; ", strays));
    }

    [Fact] // contract 9 / contract 1: ReportingErrors holds every R1 error code; ReportingEntityTypes the four table entity types
    public void Contract9_GivenReportingErrorsAndEntityTypes_WhenReflected_ThenEveryCodePresent()
    {
        var errors = Consts(ReportingType("ReportingErrors")).Select(c => c.Value).ToList();
        var missing = ErrorCodes.Where(e => !errors.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "ReportingErrors lacks: " + string.Join(", ", missing));
        var types = Consts(ReportingType("ReportingEntityTypes")).Select(c => c.Value).ToList();
        Assert.All(Run6Tables, t => Assert.Contains(t, types));
    }

    // ============================================================================ 4. endpoints

    private static readonly Lazy<string> TestDbName = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name");
        if (string.IsNullOrWhiteSpace(run)) throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh before running the tests.");
        if (run.Trim().EndsWith("_test", StringComparison.Ordinal)) return run.Trim();
        var test = run.Trim() + "_test";
        Environment.SetEnvironmentVariable("WW_Db__Name", test);
        return test;
    });

    private static async Task<List<RouteEndpoint>> EndpointsAsync()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        return factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
    }

    private static string Raw(RouteEndpoint e) => e.RoutePattern.RawText ?? string.Empty;

    private static bool Is(RouteEndpoint e, string method) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) ?? false;

    private static bool HasOperationIdMarker(Endpoint e) =>
        e.Metadata.Any(m => m is not null && (m.GetType().Name.Contains("OperationId", StringComparison.Ordinal) || m.GetType().Name.Contains("ClientOperation", StringComparison.Ordinal)));

    private const string P = @"/\{[A-Za-z]+(:[a-z]+)?\}";

    public static TheoryData<string, string, string?, bool> R1Routes() => new()
    {
        { "GET", "^/api/v1/reports/access$", "view", false },
        { "GET", "^/api/v1/reports/kpis$", "view", false },
        { "GET", "^/api/v1/reports/kpis" + P + "$", "view", false },
        { "POST", "^/api/v1/reports/kpis" + P + "/preview$", "view", false },
        { "POST", "^/api/v1/reports/kpis" + P + "/versions$", "administer", true },
        { "POST", "^/api/v1/reports/kpis" + P + "/versions" + P + "/approve$", "approve", true },
        { "POST", "^/api/v1/reports/kpis" + P + "/versions" + P + "/reject$", "approve", true },
        { "POST", "^/api/v1/reports/kpis" + P + "/versions" + P + "/withdraw$", null, true }, // the drafter or administer: the verb is the service's rule
        { "GET", "^/api/v1/reports/settings$", "view", false },
        { "GET", "^/api/v1/reports/targets$", "view", false },
        { "POST", "^/api/v1/reports/targets$", "edit", true },
        { "GET", "^/api/v1/reports/kpis" + P + "/trend$", "view", false },
        { "GET", "^/api/v1/reports/kpis" + P + "/live$", "view", false },
        { "POST", "^/api/v1/reports/kpis" + P + "/snapshots/recompute$", "administer", true },
    };

    [Theory] // contract 5 / 6 / 7: each R1 route exists once, is not public, carries Requires(reports, verb); a write carries the operation-id marker
    [MemberData(nameof(R1Routes))]
    public async Task Contract5_GivenApiHost_WhenR1RouteEnumerated_ThenExistsOnceWithPermissionAndMarker(string method, string pattern, string? action, bool write)
    {
        var e = (await EndpointsAsync()).Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();

        Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count}: {string.Join(", ", e.Select(Raw))})");
        Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
        var perm = e[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(perm is not null && perm.Area == "reports", $"{method} {pattern} carries Requires(reports, ...)");
        if (action is not null) Assert.Equal(action, perm!.Action);
        if (write) Assert.True(HasOperationIdMarker(e[0]), $"{method} {pattern} carries the operation-id marker");
    }

    [Fact] // RPT-05 / contract 5: every /api/v1/reports route carries Requires(reports, verb) or an explicit public marker (the EndpointMetadataTests rule, narrowed to the area); at least the R1 surface is mapped
    public async Task RPT05_GivenApiHost_WhenReportsRoutesEnumerated_ThenEveryRouteGatedByTheReportsArea()
    {
        var routes = (await EndpointsAsync()).Where(e => Raw(e).StartsWith("/api/v1/reports", StringComparison.Ordinal)).ToList();
        Assert.True(routes.Count >= 14, $"the R1 reports routes are mapped ({routes.Count})");
        var bad = routes.Where(e => !(e.Metadata.GetMetadata<RequirePermissionAttribute>()?.Area == "reports" || e.Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>() is not null))
            .Select(Raw).ToList();
        Assert.True(bad.Count == 0, "reports routes without Requires(reports, ...) or a public marker: " + string.Join(", ", bad));
        Assert.All(routes, r => Assert.True(EndpointMetadataTests.HasAccessMarker(r), Raw(r)));
    }

    // ============================================================================ 5. rule-governed literals

    [Fact] // PLT-37 AC5 / RPT-08 / RPT-14 (contract 5): the Reporting module carries [RuleGoverned] members and no threshold literal in them; every calculator and RAG class is marked (on the class or a member)
    public void RPT08_GivenReportingModule_WhenScanned_ThenRuleGovernedWithoutLiterals()
    {
        var marked = 0;
        var findings = new List<string>();
        var unmarked = new List<string>();
        foreach (var f in ReportingFiles())
        {
            var text = File.ReadAllText(f);
            var (found, members) = RuleGovernedLiteralTests.Scan(text, Path.GetRelativePath(Src, f));
            marked += members;
            findings.AddRange(found.Select(x => $"{x.File}:{x.Line} {x.Member} {x.Literal}"));
            var root = CSharpSyntaxTree.ParseText(text).GetRoot();
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c => Regex.IsMatch(c.Identifier.ValueText, @"(Calculator|Rag)")))
            {
                if (!RuleGovernedLiteralTests.IsRuleGoverned(cls.AttributeLists) && !cls.Members.Any(m => RuleGovernedLiteralTests.IsRuleGoverned(m.AttributeLists)))
                    unmarked.Add(cls.Identifier.ValueText);
            }
        }

        Assert.True(marked >= 2, $"the compute and RAG code is marked [RuleGoverned] ({marked} members)");
        Assert.True(findings.Count == 0, "threshold literals in rule-governed Reporting members: " + string.Join("; ", findings));
        Assert.True(unmarked.Count == 0, "calculator or RAG classes without [RuleGoverned]: " + string.Join(", ", unmarked));
    }

    // ============================================================================ 6. no cache layer

    private static readonly Regex CacheToken = new(@"\b(IMemoryCache|MemoryCache|AddMemoryCache|OutputCache\w*|AddOutputCache|CacheOutput|IDistributedCache|AddDistributedMemoryCache|ResponseCach\w*|HybridCache)\b|MATERIALIZED\s+VIEW", RegexOptions.IgnoreCase);

    public static List<string> CacheFindings(string text, string file) =>
        StripCsComments(text).Split('\n').Select((l, i) => (l, i)).Where(x => CacheToken.IsMatch(x.l)).Select(x => $"{file}:{x.i + 1}: {CacheToken.Match(x.l).Value}").ToList();

    [Fact] // RPT-07-AC3 / D5: no memory, output or distributed cache (and no materialized view) in the Reporting module, its registration or endpoints
    public void RPT07_AC3_GivenReportingSources_WhenScanned_ThenNoCacheLayer()
    {
        var hits = ReportingFiles().SelectMany(f => CacheFindings(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(hits.Count == 0, "cache use in Reporting: " + string.Join("; ", hits));
    }

    [Fact] // control: the cache scan flags an injected IMemoryCache and an output cache policy; a comment naming them does not count
    public void RPT07_AC3_GivenPlantedCache_WhenScanned_ThenFlagged()
    {
        Assert.Equal(2, CacheFindings("public sealed class K(IMemoryCache cache) { }\napp.MapGet(\"/x\", h).CacheOutput();", "probe.cs").Count);
        Assert.Empty(CacheFindings("// no IMemoryCache here (D5)\npublic sealed class K { }", "probe.cs"));
    }

    // ============================================================================ 7. RPT-06 no tier gating

    private static readonly Regex TierWord = new(@"(?i)\b(tiers?|plans?|editions?|entitlements?|switchable_packs|pack_switch|pack_flag|subscription_level|licen[cs]e_tier)\b");

    private static readonly Regex TierIdentifier = new(@"\b\w*(Tier|Edition|Entitlement|SwitchablePacks|PackSwitch|PackFlag|IsPackEnabled|PackEnabled|SubscriptionLevel|PlanCode|PlanLevel|PlanName)\w*\b");

    public static List<string> TierFindings(string text, string file) =>
        StripCsComments(text).Split('\n').Select((l, i) => (l, i))
            .Where(x => TierWord.IsMatch(x.l) || TierIdentifier.IsMatch(x.l))
            .Select(x => $"{file}:{x.i + 1}: {(TierWord.IsMatch(x.l) ? TierWord.Match(x.l).Value : TierIdentifier.Match(x.l).Value)}").ToList();

    [Fact] // RPT-06-AC6 / D2: the Reporting module reads no pack, plan, tier, edition or entitlement switch (the only cap is the export row cap from rule data)
    public void RPT06_AC6_GivenReportingSources_WhenScanned_ThenNoTierGating()
    {
        var hits = ReportingFiles().SelectMany(f => TierFindings(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(hits.Count == 0, "tier gating tokens in Reporting: " + string.Join("; ", hits));
    }

    [Fact] // RPT-06-AC6 control: a planted file that reads switchable_packs and checks a plan tier is flagged with the offending tokens; plain Planner wording is not
    public void RPT06_AC6_GivenPlantedViolation_WhenScanned_ThenFlaggedWithTokens()
    {
        var hits = TierFindings("var packs = seed[\"switchable_packs\"];\nif (org.PlanTier == \"basic\" && savedReports.Count >= 200) throw new X();", "probe.cs");
        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, h => h.Contains("switchable_packs", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("PlanTier", StringComparison.Ordinal));
        Assert.Empty(TierFindings("// no plan or tier gates (RPT-06)\nvar role = BaselineRoles.Planner;", "probe.cs"));
    }

    [Fact] // RPT-06 (packaging): no tenant limit kind names a reporting item (saved reports, dashboards, schedules, targets, KPI versions)
    public void RPT06_GivenTenantLimits_WhenRead_ThenNoReportingLimitKind()
    {
        var text = StripCsComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Operations.Contracts", "OperationsContracts.cs")));
        var block = Regex.Match(text, @"class LimitKinds\s*\{(.*?)\n\}", RegexOptions.Singleline).Groups[1].Value;
        Assert.Contains("RequestsPerPeriod", block, StringComparison.Ordinal); // detector control
        Assert.DoesNotMatch(@"(?i)const string \w*(report|dashboard|schedule|kpi|target|export)\w*\s*=", block);
    }

    // ============================================================================ 8. operator boundary (PLT-43, RPT-05-AC7)

    private static readonly Regex ReportingToken = new(@"\bWrenchwell\.Modules\.Reporting\b|\bReporting[A-Z]\w*|\bI(ReportAccess|KpiLibrary)\b|\bKpi[A-Z]\w*Service\b");

    public static List<string> OperatorReportingFindings(string file, string source) =>
        source.Split('\n').Select((line, i) => (Line: line, No: i + 1))
            .Where(l => ReportingToken.IsMatch(l.Line.Split("//")[0]))
            .Select(l => $"{file}:{l.No}").ToList();

    private static IEnumerable<string> OperatorSourceFiles()
    {
        foreach (var dir in new[] { "Wrenchwell.Modules.Platform", "Wrenchwell.Modules.Platform.Contracts" })
            foreach (var f in SourceFiles(Path.Combine(Src, dir)))
                yield return f;
        yield return Path.Combine(Src, "Wrenchwell.Api", "Endpoints", "OperatorEndpoints.cs");
        yield return Path.Combine(Src, "Wrenchwell.Api", "Infrastructure", "OperatorAuth.cs");
    }

    [Fact] // RPT-05-AC7 / PLT-43: no operator service, endpoint or auth file names the Reporting module (nor AppDbContext: OperatorBoundaryTests); the operator projects do not reference Reporting
    public void RPT05_AC7_GivenOperatorSources_WhenScanned_ThenNoneNamesReporting()
    {
        var files = OperatorSourceFiles().ToList();
        Assert.True(files.Count >= 8, $"the operator module and endpoint files were read ({files.Count})");
        var hits = files.SelectMany(f => OperatorReportingFindings(Path.GetFileName(f), File.ReadAllText(f))
            .Concat(OperatorBoundaryTests.SourceViolations(Path.GetFileName(f), File.ReadAllText(f)))).ToList();
        Assert.True(hits.Count == 0, "operator files naming Reporting or the tenant context: " + string.Join(", ", hits));
        foreach (var proj in new[] { "Wrenchwell.Modules.Platform", "Wrenchwell.Modules.Platform.Contracts" })
            Assert.DoesNotContain("Reporting", File.ReadAllText(Path.Combine(Src, proj, proj + ".csproj")), StringComparison.Ordinal);
    }

    [Fact] // RPT-05-AC7 control: the scan flags a planted use of the Reporting module and ignores a comment
    public void RPT05_AC7_GivenPlantedReportingUse_WhenScanned_ThenFlagged()
    {
        Assert.Single(OperatorReportingFindings("probe.cs", "using Wrenchwell.Modules.Reporting;\npublic sealed class X { }"));
        Assert.Single(OperatorReportingFindings("probe.cs", "public sealed class X(IReportAccess gate) { }"));
        Assert.Empty(OperatorReportingFindings("probe.cs", "// Reporting stays inside the tenant scope (PLT-43)\npublic sealed class X(PlatformDbContext db) { }"));
    }

    // ============================================================================ 9. tables: isolation coverage, catalog, lock file, retention

    [Fact] // RPT-05 section 6 / D22 (Run5RoundR4Tests pattern): every Run 6 table (the four R1 tables and any CREATE TABLE app.* of M069+) is named by a Run 6 integration class with "Isolation" in its name that carries NC1_ and NC2_ controls
    public void RPT05_D22_GivenRun6Tables_WhenIsolationClassesScanned_ThenEveryTableCoveredWithControls()
    {
        var tables = Run6Tables.Concat(Regex.Matches(Run6Sql, @"CREATE TABLE app\.([a-z_]+) \(").Select(m => m.Groups[1].Value)).Distinct(StringComparer.Ordinal).ToList();
        // Run 7 (disclosed amendment): the migration scan reaches the later runs' tables (M080 report_export_request), so their isolation
        // classes in the Run7 folder count too; the rule itself (a class named *Isolation* with NC1_ and NC2_ that names the table) is unchanged
        // Run 8 R1a (deliberate amendment, append-only): the M069+ sweep now also picks up the M2xx mobile tables, whose
        // isolation classes live under Run8 (R8-52: written in the same round as the table). Later run folders count too.
        // Run 9 (disclosed amendment, D28, register K546): the Run9 folder joins the list for the Run 9 tables (M084 calc_parameter_set, calc_run,
        // calc_recompute_request and the later R1 tables); the rule is unchanged
        // Run 12 (disclosed amendment, F524): the Run12 folder joins the list for the Run 12 tables (M113 pack_record_link, pack_record_entry and
        // the later Run 12 tables); the rule is unchanged
        // F1230 (Run 13 R1, disclosed amendment: Run 13 tables are covered by INT/Run13 *Isolation* classes): the Run13 folder joins the list
        // for the Run 13 tables (M212 asset_disposal_decision and the later Run 13 tables); the rule is unchanged
        // Run 14 (F1311): INT/Run14 isolation classes (M226 refrigerant_transaction and the later Run 14 tables); the rule is unchanged
        // Run 15 R1 (disclosed amendment, F1601, pre-approved; F1230/F1311 precedent): INT/Run15 isolation classes (M265
        // signature_verification_run and the later Run 15 tables); the rule is unchanged
        // Run 16 R1 (disclosed amendment, F1823; F1230/F1311/F1601 precedent): INT/Run16 isolation classes (M285 costing_cutover and the later
        // Run 16 tables); the rule is unchanged
        // Run 18 R1 (disclosed amendment, F1975; same precedent): INT/Run18 isolation classes (M294 intake_link_qr_once); the rule is unchanged
        var dirs = new[] { "Run6", "Run7", "Run8", "Run9", "Run12", "Run13", "Run14", "Run15", "Run16", "Run18" }
            .Select(d => Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", d)).Where(Directory.Exists);
        var classes = dirs.SelectMany(d => Directory.GetFiles(d, "*.cs")).Select(File.ReadAllText)
            .Where(t => Regex.IsMatch(t, @"\bclass\s+\w*Isolation\w*\b") && t.Contains("NC1_", StringComparison.Ordinal) && t.Contains("NC2_", StringComparison.Ordinal)).ToList();
        Assert.True(classes.Count >= 1, $"a Run 6 isolation class exists ({classes.Count})");

        var uncovered = tables.Where(t => !classes.Any(c => c.Contains('"' + t + '"', StringComparison.Ordinal))).ToList();
        Assert.True(uncovered.Count == 0, "Run 6 tables without an isolation class: " + string.Join(", ", uncovered));
    }

    [Fact] // D22 control: the coverage check fails for a table no isolation class names
    public void RPT05_D22_GivenUnnamedTable_WhenCoverageChecked_ThenUncovered()
    {
        string[] classes = ["public sealed class ProbeIsolationTests { string[] T = [\"kpi_target\"]; void NC1_x() {} void NC2_y() {} }"];
        var uncovered = new[] { "kpi_target", "kpi_shadow_cache" }.Where(t => !classes.Any(c => c.Contains('"' + t + '"', StringComparison.Ordinal))).ToList();
        Assert.Equal(["kpi_shadow_cache"], uncovered);
    }

    [Theory] // D22: SchemaCatalogExtras lists each R1 table with a Run 6 migration group and a non-null org_id
    [InlineData("kpi_definition")]
    [InlineData("kpi_definition_version")]
    [InlineData("kpi_target")]
    [InlineData("kpi_snapshot")]
    public void RPT05_D22_GivenSchemaCatalogExtras_WhenRead_ThenR1TableListed(string table)
    {
        var fact = SchemaCatalogExtras.Tables.SingleOrDefault(t => t.Schema == "app" && t.Table == table);
        Assert.True(fact is not null, $"SchemaCatalogExtras lists app.{table}");
        Assert.Matches(@"^M(069|07\d)$", fact!.Group);
        Assert.True(fact.HasOrgId && fact.OrgIdNotNull, $"app.{table} carries a non-null org_id");
    }

    [Fact] // contract 4: M069_ReportingCore is registered in Migrations.cs and migrations.lock.json and creates the four tables
    public void Contract4_GivenM069_WhenLockAndMigrationsRead_ThenRegisteredAndTablesCreated()
    {
        var file = Run6MigrationFiles().SingleOrDefault(f => Path.GetFileName(f).StartsWith("M069_", StringComparison.Ordinal));
        Assert.True(file is not null, "Migrations/Sql/M069_*.sql exists");
        Assert.Contains("[Migration(\"20261109000069_M069_ReportingCore\")]", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")), StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(file), doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name));
        var sql = StripSqlComments(File.ReadAllText(file!));
        Assert.All(Run6Tables, t => Assert.Matches(@"CREATE TABLE app\." + t + @" \(", sql));
    }

    [Fact] // RPT-07 / RPT-08 / RPT-14 (D21, RS9): system-seed.json record_types register kpi_definition_version, kpi_snapshot and kpi_target as retained (no purge)
    public void D21_GivenSystemSeed_WhenRecordTypesRead_ThenReportingRecordsRetained()
    {
        using var seed = JsonDocument.Parse(File.ReadAllText(SeedPath));
        var types = seed.RootElement.GetProperty("record_types").EnumerateArray().ToList();
        static string Table(JsonElement e) => (e.TryGetProperty("table", out var t) ? t.GetString() ?? string.Empty : string.Empty).Replace("app.", string.Empty, StringComparison.Ordinal);
        static bool Purge(JsonElement e) => e.TryGetProperty("purge", out var p) && p.ValueKind == JsonValueKind.True;
        foreach (var table in new[] { "kpi_definition_version", "kpi_snapshot", "kpi_target" })
        {
            var hits = types.Where(e => Table(e) == table).ToList();
            Assert.True(hits.Count >= 1, $"record_types registers {table}");
            Assert.DoesNotContain(hits, Purge);
        }
    }

    // ============================================================================ 10. module references

    [Fact] // D1 / O10: the Reporting projects exist and every module project (Reporting included) references only SharedKernel, Data, Packs.Contracts and Contracts projects
    public void D1_GivenReportingProjects_WhenReferencesRead_ThenModuleReferenceRuleHolds()
    {
        var projects = ModuleReferenceTests.ModuleProjects().ToList();
        Assert.Contains(projects, p => p.Project == "Wrenchwell.Modules.Reporting");
        Assert.Contains(projects, p => p.Project == "Wrenchwell.Modules.Reporting.Contracts");
        var problems = projects.SelectMany(p => ModuleReferenceTests.Violations(p.Project, File.ReadAllText(p.Path))).ToList();
        Assert.True(problems.Count == 0, "module reference violations: " + string.Join(", ", problems));
        Assert.DoesNotContain("Wrenchwell.Modules.Scheduling.csproj", File.ReadAllText(projects.Single(p => p.Project == "Wrenchwell.Modules.Reporting").Path), StringComparison.Ordinal);
    }
}
