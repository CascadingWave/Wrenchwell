using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.DependencyInjection;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 3 round R7a structural checks (R7a contract F121-F131, "Tests": events three segments; M043 lock; additive only; new routes lazy;
/// bundle budget unchanged; no literal 100 for the bulk cap; export endpoints neutralise through the shared writer; requests.export in four
/// places). Source text, seed JSON, SQL and the built host's endpoint metadata only, so the file compiles before the round exists.
/// 1. Events: every event the contract names is a constant of an *Events catalog in Wrenchwell.Modules.Work*, three segments.
/// 2. M043 is in the lock file; its SQL widens the part line state with not_used, adds the broke-in override columns, the legacy_number
///    key (partial unique index per organization), widens the import template target kind with work_orders; drops, renames or deletes
///    nothing (a CHECK is widened by DROP CONSTRAINT + ADD CONSTRAINT of the same name, the one allowed drop).
/// 3. No literal 100 (the bulk cap) in the round's bulk sources outside constants and attributes; the cap is rule data
///    workorders.bulk_max_selection.
/// 4. One CSV writer: SharedKernel holds Neutralise; the import module's Csv.Neutralise delegates to it; no other Neutralise
///    implementation; the export sources use the shared writer.
/// 5. requests.export in all four places (AreaActions, system-seed area_actions, TenantProvisioning grants for Administrator,
///    Supervisor/Approver and Auditor only, and an upgrade path for existing organizations).
/// 6. Routes: the round's routes exist once with an access marker, not public; still no DELETE under /api/v1/work-orders.
/// 7. Frontend: /w/:code, the bulk page and the import wizard are lazy routes; the initial budget is not raised; the words of the round are
///    in the frontend; every frontend dependency has a licence register row.
/// Assumptions: the round's bulk code lives in Wrenchwell.Modules.Work* files whose name contains "Bulk"; the shared writer is a class in
/// Wrenchwell.SharedKernel declaring a static Neutralise(string); the routes are /w/:code, /work-orders/bulk and /work-orders/import.
/// </summary>
public sealed class Run3RoundR7aTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string Repo => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Frontend => Path.Combine(Repo, "frontend", "src", "app");

    private static IEnumerable<string> CsFiles(string dir) =>
        Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    private static HashSet<string> EventCatalogValues()
    {
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").SelectMany(CsFiles))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c => c.Identifier.ValueText.EndsWith("Events", StringComparison.Ordinal)))
            {
                foreach (var v in cls.Members.OfType<FieldDeclarationSyntax>().SelectMany(m => m.Declaration.Variables))
                {
                    if (v.Initializer?.Value is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)) values.Add(lit.Token.ValueText);
                }
            }
        }

        return values;
    }

    // ============================================================================ 1. events

    private static readonly string[] ContractEvents =
    [
        "workorders.workorder.exported", "workorders.workorder.printed", "workorders.workorder.access_refused", "workorders.clock.retargeted",
        "workorders.workorder.broke_in_overridden", "workorders.partline.released", "workorders.import.completed", "requests.request.exported",
    ];

    [Fact] // F124-F130: every R7a event is catalogued; every workorders.* and requests.* constant has three segments
    public void WOM37_GivenEventCatalogs_WhenRead_ThenR7aEventsPresentAndThreeSegments()
    {
        var values = EventCatalogValues();
        var missing = ContractEvents.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing events: " + string.Join(", ", missing));
        Assert.All(values.Where(v => v.StartsWith("workorders.", StringComparison.Ordinal) || v.StartsWith("requests.", StringComparison.Ordinal)),
            v => Assert.Matches(@"^(workorders|requests)\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    // ============================================================================ 2. migration M043

    [Fact] // contract header "Next migration: M043": registered in the lock file (hashes: MigrationLockTests)
    public void WOM37_GivenLockFile_WhenRead_ThenM043Registered()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name), n => n.Contains(".M043_", StringComparison.Ordinal));
    }

    private static string Sql(string prefix)
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.EnumerateFiles(dir, prefix + "_*.sql").ToList();
        Assert.True(files.Count >= 1, $"{prefix}_*.sql exists");
        var text = string.Join("\n", files.Select(File.ReadAllText));
        text = Regex.Replace(text, @"--[^\n]*", string.Empty);
        return Regex.Replace(text, @"\s+", " ").ToLowerInvariant();
    }

    [Fact] // F128 / F129 / F130: M043 widens the part line state, adds the broke-in override columns and the legacy number with its partial unique key, widens the import target kind
    public void WOM21_WOM07_WOM44_GivenM043_WhenRead_ThenTheRoundsColumnsAndChecks()
    {
        var sql = Sql("M043");
        Assert.Matches(@"alter table app\.work_order_part_line [^;]*check \([^;]*'not_used'", sql);
        Assert.Matches(@"'planned'[^;]*'used'[^;]*'not_used'|'not_used'[^;]*'planned'[^;]*'used'|'planned'[^;]*'not_used'[^;]*'used'", sql); // widened, nothing removed
        Assert.Matches(@"alter table app\.work_order add column (if not exists )?broke_in_override_reason text", sql);
        Assert.Matches(@"alter table app\.work_order add column (if not exists )?broke_in_overridden_by uuid", sql);
        Assert.Matches(@"alter table app\.work_order add column (if not exists )?legacy_number text", sql);
        Assert.Matches(@"create unique index [a-z_]+ on app\.work_order (using btree )?\(org_id, ?legacy_number\) where \(?legacy_number is not null\)?", sql);
        Assert.Matches(@"import_template[^;]*'work_orders'", sql);
    }

    [Fact] // contract "M043 additive only": nothing dropped (other than a CHECK constraint re-added under its name), renamed, deleted or retyped
    public void WOM37_GivenM043_WhenRead_ThenAdditiveOnly()
    {
        var sql = Sql("M043");
        foreach (Match m in Regex.Matches(sql, @"alter table ([a-z_.]+) drop constraint (if exists )?([a-z_]+)"))
        {
            var (table, name) = (m.Groups[1].Value, m.Groups[3].Value);
            Assert.Matches($@"alter table {Regex.Escape(table)} add constraint {Regex.Escape(name)} check", sql);
        }

        var rest = Regex.Replace(sql, @"alter table [a-z_.]+ drop constraint (if exists )?[a-z_]+", string.Empty);
        Assert.DoesNotMatch(@"\bdrop (table|column|function|trigger|index|policy)\b|\brename\b", rest);
        Assert.DoesNotMatch(@"\bdelete from\b|\btruncate\b", sql);
        Assert.DoesNotMatch(@"alter column [a-z_]+ (set data )?type\b", sql);
    }

    // ============================================================================ 3. no literal 100

    [Fact] // F123 "no literal 100 for the bulk cap": the bulk sources read workorders.bulk_max_selection
    public void WOM37_GivenBulkSources_WhenScanned_ThenNoLiteralCap()
    {
        var files = Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").SelectMany(CsFiles)
            .Where(f => Path.GetFileName(f).Contains("Bulk", StringComparison.Ordinal)).ToList();
        Assert.True(files.Count >= 1, "the bulk sources exist under Wrenchwell.Modules.Work* (a file named *Bulk*)");
        var findings = new List<string>();
        foreach (var f in files)
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax)) continue;
                if (lit.Ancestors().OfType<FieldDeclarationSyntax>().Any(fd => fd.Modifiers.Any(m => m.IsKind(SyntaxKind.ConstKeyword)))) continue;
                if (Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture) == 100m)
                {
                    findings.Add($"{Path.GetFileName(f)}:{lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");
                }
            }
        }

        Assert.True(findings.Count == 0, "literal bulk cap: " + string.Join("; ", findings));
        Assert.Contains(files.Select(File.ReadAllText), t => t.Contains("bulk_max_selection", StringComparison.Ordinal) || t.Contains("BulkMaxSelection", StringComparison.Ordinal));
    }

    // ============================================================================ 4. one CSV writer

    private static IEnumerable<(string File, MethodDeclarationSyntax Method)> NeutraliseDeclarations() =>
        CsFiles(Src).SelectMany(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(m => m.Identifier.ValueText == "Neutralise").Select(m => (f, m)));

    [Fact] // F124 "one server-side CSV writer in SharedKernel; Imports delegates to it": the only Neutralise logic is SharedKernel's
    public void WOM38_GivenSources_WhenScanned_ThenOneNeutraliseImplementation()
    {
        var decls = NeutraliseDeclarations().ToList();
        var shared = decls.Where(d => d.File.Contains("Wrenchwell.SharedKernel", StringComparison.Ordinal)).ToList();
        Assert.True(shared.Count == 1, $"one Neutralise in SharedKernel ({shared.Count})");
        var sharedClass = shared[0].Method.Ancestors().OfType<ClassDeclarationSyntax>().First().Identifier.ValueText;
        foreach (var (file, method) in decls.Except(shared))
        {
            var body = method.ExpressionBody?.ToString() ?? method.Body?.ToString() ?? string.Empty;
            Assert.True(body.Contains(sharedClass + ".Neutralise", StringComparison.Ordinal), $"{Path.GetFileName(file)} Neutralise delegates to {sharedClass}.Neutralise: {body}");
        }
    }

    [Fact] // F124: the work order and request export sources write through the shared writer (grep), and the export routes use text/csv
    public void WOM38_WRQ12_GivenExportSources_WhenScanned_ThenSharedWriterUsed()
    {
        var shared = NeutraliseDeclarations().Single(d => d.File.Contains("Wrenchwell.SharedKernel", StringComparison.Ordinal));
        var cls = shared.Method.Ancestors().OfType<ClassDeclarationSyntax>().First().Identifier.ValueText;
        var users = Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").SelectMany(CsFiles)
            .Concat(CsFiles(Path.Combine(Src, "Wrenchwell.Api")))
            // Run 6 K318: exports stream through CsvStreamWriter (CO-R6-6), amended on purpose: CsvStreamWriter is the same SharedKernel
            // neutralisation code (it writes every cell through CsvText.Cell), so either name proves the shared writer is used
            .Where(f => File.ReadAllText(f).Contains(cls + ".", StringComparison.Ordinal) || File.ReadAllText(f).Contains("CsvStreamWriter.", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToList();
        Assert.True(users.Count >= 1, $"the export code uses {cls}");
        var endpoints = string.Join("\n", CsFiles(Path.Combine(Src, "Wrenchwell.Api")).Select(File.ReadAllText));
        Assert.True(Regex.Matches(endpoints, @"""/export\.csv""").Count >= 2, "GET /work-orders/export.csv and GET /requests/export.csv are mapped");
    }

    // ============================================================================ 5. requests.export in four places

    private static Type Provisioning => typeof(Wrenchwell.Modules.Tenancy.TenantProvisioning);

    private static Dictionary<string, Dictionary<string, HashSet<string>>> Definitions()
    {
        var field = Provisioning.GetField("Definitions", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("TenantProvisioning.Definitions not found");
        var result = new Dictionary<string, Dictionary<string, HashSet<string>>>(StringComparer.Ordinal);
        foreach (DictionaryEntry e in (IDictionary)field.GetValue(null)!)
        {
            var def = (ITuple)e.Value!;
            var areas = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var g in (IEnumerable)def[1]!)
            {
                var grant = (ITuple)g!;
                var area = (string)grant[0]!;
                if (!areas.TryGetValue(area, out var set)) areas[area] = set = new HashSet<string>(StringComparer.Ordinal);
                foreach (var a in (IEnumerable<string>)grant[1]!) set.Add(a);
            }

            result[(string)e.Key] = areas;
        }

        return result;
    }

    [Fact] // F124 / Requests spec 13 (four places, 1 and 2): the requests area offers export in AreaActions and in system-seed area_actions
    public void WRQ12_FourPlaces_GivenAreaActionsAndSeed_WhenRead_ThenRequestsExport()
    {
        Assert.Contains("export", Wrenchwell.Modules.Access.Contracts.AreaActions.Of("requests"));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        Assert.Contains("export", doc.RootElement.GetProperty("area_actions").GetProperty("requests").EnumerateArray().Select(e => e.GetString()));
    }

    [Theory] // F124 RS (four places, 3): Administrator, Supervisor/Approver and Read-only/Auditor hold requests.export; nobody else
    [InlineData("Administrator", true)]
    [InlineData("Supervisor/Approver", true)]
    [InlineData("Read-only/Auditor", true)]
    [InlineData("Planner/Scheduler", false)]
    [InlineData("Technician", false)]
    [InlineData("Requester", false)]
    [InlineData("Operator and Driver", false)]
    [InlineData("Storeroom", false)]
    public void WRQ12_FourPlaces_GivenBaselineDefinitions_WhenRead_ThenRequestsExportOnlyForTheThree(string role, bool holds)
    {
        var defs = Definitions();
        Assert.True(defs.TryGetValue(role, out var areas), $"baseline role {role}");
        var has = areas!.TryGetValue("requests", out var verbs) && verbs.Contains("export");
        Assert.True(has == holds, $"{role} requests.export: expected {holds}");
    }

    [Fact] // F124 (four places, 4): organizations that already exist get requests.export too - an upgrade path (a TenantProvisioning upgrade member or M043 SQL) names it
    public void WRQ12_FourPlaces_GivenUpgradePath_WhenRead_ThenRequestsExportBackfilled()
    {
        var provisioning = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Tenancy", "TenantProvisioning.cs"));
        var root = CSharpSyntaxTree.ParseText(provisioning).GetRoot();
        var upgradeMembers = root.DescendantNodes().OfType<MemberDeclarationSyntax>()
            .Where(m => m is FieldDeclarationSyntax or MethodDeclarationSyntax or PropertyDeclarationSyntax)
            .Where(m => Regex.IsMatch(m switch
            {
                FieldDeclarationSyntax f => string.Join(",", f.Declaration.Variables.Select(v => v.Identifier.ValueText)),
                MethodDeclarationSyntax me => me.Identifier.ValueText,
                PropertyDeclarationSyntax p => p.Identifier.ValueText,
                _ => string.Empty,
            }, "Upgrade", RegexOptions.IgnoreCase))
            .Select(m => m.ToString()).ToList();
        var inCode = upgradeMembers.Any(t => Regex.IsMatch(t, @"(requests\.export|""requests"",\s*""export""|A\.Requests\s*,\s*\[?\s*Export|Requests[^;\n]{0,80}Export)"));
        var inSql = Regex.IsMatch(Sql("M043"), @"'requests'[^;]*'export'|'requests\.export'");
        Assert.True(inCode || inSql, "an upgrade path grants requests.export to the existing baseline roles (UpgradeAreas only backfills areas never held)");
    }

    // ============================================================================ 6. routes

    private static readonly Lazy<string> TestDbName = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name");
        if (string.IsNullOrWhiteSpace(run)) throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh before running the tests.");
        if (run.Trim().EndsWith("_test", StringComparison.Ordinal)) return run.Trim();
        var test = run.Trim() + "_test";
        Environment.SetEnvironmentVariable("WW_Db__Name", test);
        return test;
    });

    [Fact] // contract "API": the round's routes exist once with an access marker, not public; still no DELETE under /api/v1/work-orders (WOM-49)
    public async Task WOM37_GivenApiHost_WhenRoutesEnumerated_ThenR7aRoutesMarkedAndNoDelete()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        static string Raw(RouteEndpoint e) => e.RoutePattern.RawText ?? string.Empty;
        static bool Is(RouteEndpoint e, string method) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) ?? false;
        const string Wo = @"^/api/v1/work-orders";

        var expected = new (string Method, string Pattern)[]
        {
            ("GET", $@"{Wo}/export\.csv$"), ("GET", @"^/api/v1/requests/export\.csv$"), ("POST", $"{Wo}/bulk$"),
            ("POST", $@"{Wo}/\{{id(:guid)?\}}/printed$"), ("GET", $@"{Wo}/by-code/\{{[a-zA-Z]+\}}$"), ("POST", $@"{Wo}/\{{id(:guid)?\}}/broke-in$"),
        };
        foreach (var (method, pattern) in expected)
        {
            var e = endpoints.Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();
            Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count})");
            Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
            Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        }

        var deletes = endpoints.Where(x => Is(x, "DELETE") && Regex.IsMatch(Raw(x), @"^/api/v1/work-orders(/|$)")).Select(Raw).ToList();
        Assert.True(deletes.Count == 0, "DELETE routes for work order records: " + string.Join(", ", deletes));
    }

    // ============================================================================ 7. frontend

    private static IEnumerable<string> FrontendTexts() =>
        Directory.EnumerateFiles(Frontend, "*.ts", SearchOption.AllDirectories).Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal)).Select(File.ReadAllText);

    private static string AllRoutes() =>
        string.Join("\n", Directory.EnumerateFiles(Frontend, "*.routes.ts", SearchOption.AllDirectories).Append(Path.Combine(Frontend, "app.routes.ts")).Select(File.ReadAllText));

    [Fact] // contract "Frontend" (initial 598.96/600 kB): /w/:code, the bulk page and the import wizard are lazy routes
    public void WOM39_GivenFrontendRoutes_WhenRead_ThenNewPagesLazy()
    {
        var routes = AllRoutes();
        Assert.Matches(@"path: 'w/:code'[\s\S]{0,400}?loadComponent: \(\) => import\(", routes);
        Assert.Matches(@"path: 'work-orders/bulk'[^\n]*loadComponent: \(\) => import\(", routes);
        Assert.Matches(@"path: 'work-orders/import'[^\n]*loadComponent: \(\) => import\(", routes);
        var app = File.ReadAllText(Path.Combine(Frontend, "app.routes.ts"));
        Assert.DoesNotMatch(@"import \{[^}]*\} from '\./features/work-orders/wo-(bulk|import|landing|qr)", app);
    }

    [Fact] // contract "never raise the budget": maximumWarning 600kB for type initial
    public void WOM37_GivenAngularJson_WhenRead_ThenInitialBudgetUnchanged()
    {
        var json = File.ReadAllText(Path.Combine(Repo, "frontend", "angular.json"));
        Assert.Matches(@"""type"":\s*""initial"",\s*""maximumWarning"":\s*""600kB""", json);
    }

    [Fact] // WOM-07-AC3, F125, F128, WOM-44-AC2: the round's words are in the frontend
    public void WOM07_GivenFrontendSources_WhenSearched_ThenRoundWordsPresent()
    {
        var all = FrontendTexts().ToList();
        foreach (var words in new[] { "Not evaluated", "Not closed - working copy", "Generated", "Planned or unplanned" })
        {
            Assert.Contains(all, t => t.Contains(words, StringComparison.Ordinal));
        }

        Assert.Contains(all, t => Regex.IsMatch(t, @"Imported[ ,-]+unsigned"));
    }

    [Fact] // F127 "licence recorded in the licence register": every frontend dependency has a row (a QR encoder added for R7a included)
    public void WOM39_GivenFrontendDependencies_WhenCompared_ThenEachHasALicenceRow()
    {
        using var pkg = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repo, "frontend", "package.json")));
        var register = File.ReadAllText(Path.Combine(Repo, "docs", "licence-register.md"));
        var missing = pkg.RootElement.GetProperty("dependencies").EnumerateObject().Select(p => p.Name)
            .Where(n => !register.Contains($"| {n} |", StringComparison.Ordinal) && !register.Contains($"| {n} (", StringComparison.Ordinal) && !register.Contains($"`{n}`", StringComparison.Ordinal))
            .Where(n => !n.StartsWith("@angular/", StringComparison.Ordinal) && n is not ("rxjs" or "tslib" or "zone.js"))
            .ToList();
        Assert.True(missing.Count == 0, "frontend dependencies without a licence row: " + string.Join(", ", missing));
    }
}
