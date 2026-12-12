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
/// Run 3 round R6a structural checks (R6a contract F90-F102, "Tests": events three segments and present; M041 lock; no literal 7/6/30 for
/// the closeout settings; parts cost never rendered as 0 / "0.00" in cost views; closeout routes lazy; no DELETE route for closeout or
/// failure codes; form keys). Source text, seed JSON, SQL and the built host's endpoint metadata only, so the file compiles before the
/// round exists.
/// 1. Events: every event the contract lists (F94) is a constant of an *Events catalog in Wrenchwell.Modules.Work*, three segments.
/// 2. M041 is in the lock file; its SQL creates app.work_order_closeout and app.failure_code with FORCE RLS, adds work_order.sealed_regulated
///    and the failure columns on work_order_asset additively, redefines the freeze function by CREATE OR REPLACE (M030 untouched), adds
///    implicit_start to the status event, and drops or renames nothing.
/// 3. Rule data: rule set workorders.closeout with reopen_window_days 7, failure_fields_max 6, low_risk_excluded_rank_max 1,
///    verifier_may_be_creator false; the closeout sources hold no literal 7, 6 or 30 outside constants and attributes.
/// 4. Never 0: no "0.00" literal and no "?? 0" fallback on a parts/cost value in the cost and closeout sources; "Not available" and
///    "Parts not included" are in the frontend.
/// 5. Routes: the contract's routes exist once with an access marker, not public; no DELETE on closeout, failure codes, out of service.
/// 6. Frontend: /work/:id/closeout, /work-orders/:id/closeout and /work-orders/:id/verify are lazy (loadComponent); the initial budget is
///    not raised; the round's form keys are constants; the "Remote verification method" list is in the baseline config.
/// Assumptions: the round's backend code lives under Wrenchwell.Modules.* in files whose name contains Closeout, Verif, Cost, Failure
/// or OutOfService; the frontend closeout/verify/cost files under features/work-orders whose name contains closeout, verify or cost.
/// </summary>
public sealed class Run3RoundR6aTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string Frontend => Path.Combine(Path.GetDirectoryName(RepoPaths.Backend)!, "frontend", "src", "app");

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
        "workorders.closeout.recorded", "workorders.closeout.verified", "workorders.closeout.verified_remote", "workorders.closeout.returned",
        "workorders.closeout.superseded", "workorders.closeout.out_of_service", "workorders.closeout.return_pending", "workorders.closeout.returned_to_service",
        "workorders.workorder.completed", "workorders.workorder.closed", "workorders.workorder.sealed", "workorders.workorder.verified",
        "workorders.workorder.verification_refused", "workorders.workorder.failure_recorded", "workorders.workorder.level_overridden",
    ];

    [Fact] // F94: every R6a event is catalogued; every workorders.* constant has three segments
    public void WOM28_GivenEventCatalogs_WhenRead_ThenR6aEventsPresentAndThreeSegments()
    {
        var values = EventCatalogValues();
        var missing = ContractEvents.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing events: " + string.Join(", ", missing));
        Assert.All(values.Where(v => v.StartsWith("workorders.", StringComparison.Ordinal)), v => Assert.Matches(@"^workorders\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    // ============================================================================ 2. migration M041

    [Fact] // contract header "Next migration: M041": registered in the lock file (hashes: MigrationLockTests)
    public void WOM28_GivenLockFile_WhenRead_ThenM041Registered()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name), n => n.Contains(".M041_", StringComparison.Ordinal));
    }

    private static string M041Sql()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.EnumerateFiles(dir, "M041_*.sql").ToList();
        Assert.True(files.Count >= 1, "M041_*.sql exists");
        var text = string.Join("\n", files.Select(File.ReadAllText));
        text = Regex.Replace(text, @"--[^\n]*", string.Empty); // comments describe, they do not change the schema
        return Regex.Replace(text, @"\s+", " ").ToLowerInvariant();
    }

    [Fact] // F96/F97 / H16: work_order_closeout and failure_code with FORCE RLS; the round's columns present; parts_cost never defaults to 0
    public void WOM28_GivenM041_WhenRead_ThenTablesRlsAndColumns()
    {
        var sql = M041Sql();
        foreach (var t in new[] { "work_order_closeout", "failure_code" })
        {
            Assert.Matches($@"create table (if not exists )?app\.{t} \(", sql);
            Assert.Matches($@"alter table app\.{t} force row level security", sql);
        }

        foreach (var c in new[]
                 {
                     "round_no", "finding", "what_was_done", "verification_mode", "verification_reason", "self_cert_reason", "completer_signature_id", "verifier_user_id",
                     "verifier_signature_id", "verified_at", "remote_method", "remote_at", "return_reason", "exception_kind", "labor_cost", "parts_cost", "other_cost",
                     "total_cost", "currency", "incomplete_cost", "cost_frozen_at",
                 })
        {
            Assert.Contains(c, sql, StringComparison.Ordinal);
        }

        foreach (var s in new[] { "'nothing_found'", "'found'", "'none'", "'self_certify'", "'separate_verifier'", "'remote_on_call'", "'awaiting_verification'", "'certified'", "'remote_verified'", "'returned'", "'superseded'" })
        {
            Assert.Contains(s, sql, StringComparison.Ordinal);
        }

        Assert.DoesNotMatch(@"parts_cost numeric[^,]*default 0", sql);
        Assert.DoesNotMatch(@"labor_cost numeric[^,]*default 0", sql);
    }

    [Fact] // F91 / F97 / F99 additive: sealed_regulated, the failure columns and implicit_start are ADD COLUMN; the freeze function is CREATE OR REPLACE; no DROP, RENAME, ALTER COLUMN or DELETE
    public void WOM30_GivenM041_WhenRead_ThenAdditiveWithFreezeRedefined()
    {
        var sql = M041Sql();
        Assert.Matches(@"alter table app\.work_order add column (if not exists )?sealed_regulated boolean", sql);
        foreach (var c in new[] { "observed_failure_id", "cause_id", "mechanism_id", "failed_component_id", "how_detected_id", "remedy_id" })
        {
            Assert.Matches($@"alter table app\.work_order_asset add column (if not exists )?{c} uuid", sql);
        }

        Assert.Matches(@"add column (if not exists )?observed_failure_other_text text", sql);
        Assert.Matches(@"alter table app\.work_order_status_event add column (if not exists )?implicit_start boolean", sql);
        Assert.Matches(@"create or replace function app\.tg_work_order_closed_freeze\(", sql);
        Assert.Contains("sealed_regulated", Regex.Match(sql, @"create or replace function app\.tg_work_order_closed_freeze\(.*?(?=create |$)", RegexOptions.Singleline).Value, StringComparison.Ordinal);
        // R6a (disclosed edit): the one allowed drop is widening ck_asset_status_event_work_order to admit source out_of_service (F101);
        // PostgreSQL cannot widen a CHECK in place, and the re-added constraint (NOT VALID, then VALIDATE) is asserted here
        const string widen = "alter table app.asset_status_event drop constraint ck_asset_status_event_work_order;";
        Assert.Contains(widen, sql, StringComparison.Ordinal);
        Assert.Matches(@"add constraint ck_asset_status_event_work_order check \(\(coalesce\(source, ?''\) in \('work_order', ?'out_of_service'\)\)", sql);
        Assert.DoesNotMatch(@"\bdrop (table|column|constraint|index|function|trigger)\b|\brename\b", sql.Replace(widen, string.Empty, StringComparison.Ordinal));
        Assert.DoesNotMatch(@"alter table app\.[a-z_]+ alter column", sql);
        Assert.DoesNotMatch(@"\bdelete from\b", sql);
    }

    [Fact] // F91: M030 (the original freeze) is not edited: its lock-file hash is guarded by MigrationLockTests; here: M030 still holds the live type lookup it had
    public void WOM30_GivenM030_WhenRead_ThenUntouched()
    {
        var m030 = File.ReadAllText(Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M030_*.sql").Single());
        Assert.Contains("tg_work_order_closed_freeze", m030, StringComparison.Ordinal);
        Assert.DoesNotContain("sealed_regulated", m030, StringComparison.Ordinal);
    }

    // ============================================================================ 3. rule data, no literal 7 / 6 / 30

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    [Fact] // F90 / F92 / F97 / F98: the closeout settings are platform rule data with their defaults
    public void WOM28_GivenSystemSeed_WhenRead_ThenCloseoutRulesSeeded()
    {
        using var doc = Seed();
        var set = doc.RootElement.GetProperty("rule_sets").EnumerateArray().SingleOrDefault(s => s.GetProperty("name").GetString() == "workorders.closeout");
        Assert.True(set.ValueKind == JsonValueKind.Object, "rule set workorders.closeout seeded");
        JsonElement Value(string key)
        {
            var v = set.GetProperty("values").EnumerateArray().SingleOrDefault(e => e.GetProperty("key").GetString() == key);
            Assert.True(v.ValueKind == JsonValueKind.Object, $"key {key}");
            return v;
        }

        Assert.Equal(7m, Value("closeout.reopen_window_days").GetProperty("number").GetDecimal());
        Assert.Equal(6m, Value("closeout.failure_fields_max").GetProperty("number").GetDecimal());
        Assert.Equal(1m, Value("closeout.low_risk_excluded_rank_max").GetProperty("number").GetDecimal());
        var creator = Value("closeout.verifier_may_be_creator");
        Assert.False(creator.TryGetProperty("bool", out var b) ? b.GetBoolean() : creator.GetProperty("value").GetBoolean());
    }

    private static readonly string[] RoundNames = ["Closeout", "Verif", "Cost", "Failure", "OutOfService"];

    private static List<string> RoundFiles(params string[] names) =>
        [.. Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.*").SelectMany(CsFiles)
            .Where(f => (names.Length == 0 ? RoundNames : names).Any(n => Path.GetFileName(f).Contains(n, StringComparison.Ordinal)))
            .Where(f => !Path.GetFileName(f).Contains("CostOfOwnership", StringComparison.Ordinal))];

    [Fact] // contract "no literal 7/6/30 for the settings": the closeout sources read the window, the field cap and the low-risk rank from rule data
    public void WOM28_GivenCloseoutSources_WhenScanned_ThenNoLiteralSettingValues()
    {
        var files = RoundFiles("Closeout", "Verif", "Failure");
        Assert.True(files.Count >= 1, "the closeout sources exist under Wrenchwell.Modules.*");
        var findings = new List<string>();
        foreach (var f in files)
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax)) continue;
                if (lit.Ancestors().OfType<FieldDeclarationSyntax>().Any(fd => fd.Modifiers.Any(m => m.IsKind(SyntaxKind.ConstKeyword)))) continue;
                var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                if (value is 7m or 6m or 30m) findings.Add($"{Path.GetFileName(f)}:{lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {lit.Token.Text}");
            }
        }

        Assert.True(findings.Count == 0, "literal closeout setting: " + string.Join("; ", findings));
    }

    // ============================================================================ 4. never 0 for parts

    private static IEnumerable<string> FrontendFiles(string pattern) =>
        Directory.EnumerateFiles(Frontend, pattern, SearchOption.AllDirectories).Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal));

    [Fact] // F96 / WOM-18-AC3: the frontend says "Not available" for parts and "Parts not included" on the total
    public void WOM18_AC3_GivenFrontendSources_WhenSearched_ThenPartsCopyPresent()
    {
        var all = FrontendFiles("*.ts").Concat(FrontendFiles("*.html")).Select(File.ReadAllText).ToList();
        Assert.Contains(all, t => t.Contains("Parts not included", StringComparison.Ordinal));
        Assert.Contains(all, t => t.Contains("Not available", StringComparison.Ordinal));
    }

    private static readonly Regex ZeroFallback = new(@"(?i)(cost|parts|total|labou?r|amount)\w*\s*(\?\?|\|\|)\s*0(\.0+)?m?\b|['""]0\.00['""]|\$0\.00", RegexOptions.Compiled);

    [Fact] // F96 / WOM-18-AC3/AC5: no "0.00" literal and no "?? 0" / "|| 0" fallback on a parts, cost or total value in the cost and closeout sources (backend and frontend)
    public void WOM18_GivenCostSources_WhenScanned_ThenNoZeroFallback()
    {
        var backend = RoundFiles("Cost", "Closeout").Where(f => !Path.GetFileName(f).Contains("OtherCost", StringComparison.Ordinal)).ToList();
        Assert.True(backend.Count >= 1, "the cost and closeout sources exist under Wrenchwell.Modules.*");
        var front = Directory.EnumerateFiles(Path.Combine(Frontend, "features", "work-orders"), "*.ts", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal) && Regex.IsMatch(Path.GetFileName(f), "(?i)closeout|verify|cost|r6a")).ToList();
        Assert.True(front.Count >= 1, "the closeout/verify/cost frontend sources exist");
        var findings = backend.Concat(front)
            .SelectMany(f => File.ReadAllLines(f).Select((l, i) => (f, l, i)))
            .Where(x => ZeroFallback.IsMatch(x.l))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}").ToList();
        Assert.True(findings.Count == 0, "zero fallback for a missing cost: " + string.Join("; ", findings));
    }

    // ============================================================================ 5. routes

    private static readonly Lazy<string> TestDbName = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name");
        if (string.IsNullOrWhiteSpace(run)) throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh before running the tests.");
        if (run.Trim().EndsWith("_test", StringComparison.Ordinal)) return run.Trim();
        var test = run.Trim() + "_test";
        Environment.SetEnvironmentVariable("WW_Db__Name", test);
        return test;
    });

    [Fact] // contract "API": the round's routes exist once with an access marker and are not public; no DELETE on closeout, failure codes or out of service (no user delete)
    public async Task WOM28_GivenApiHost_WhenRoutesEnumerated_ThenR6aRoutesMarkedAndPrivate()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        static string Raw(RouteEndpoint e) => e.RoutePattern.RawText ?? string.Empty;
        static bool Is(RouteEndpoint e, string method) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) ?? false;
        const string Wo = @"^/api/v1/work-orders/\{id(:guid)?\}";
        const string G = @"\{[a-zA-Z]+(:guid)?\}";

        var expected = new (string Method, string Pattern)[]
        {
            ("POST", $"{Wo}/closeout$"), ("GET", $"{Wo}/closeout$"), ("POST", $"{Wo}/verify$"), ("POST", $"{Wo}/verify-remote$"), ("POST", $"{Wo}/return$"),
            ("POST", $"{Wo}/close$"), ("POST", $"{Wo}/out-of-service$"), ("POST", $"{Wo}/return-to-service$"), ("GET", $"{Wo}/cost$"),
            ("GET", @"^/api/v1/work-orders/failure-codes$"), ("GET", @"^/api/v1/admin/failure-codes$"), ("POST", @"^/api/v1/admin/failure-codes$"),
            ("POST", $@"^/api/v1/admin/failure-codes/{G}/retire$"),
        };
        foreach (var (method, pattern) in expected)
        {
            var e = endpoints.Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();
            Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count})");
            Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
            Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        }

        foreach (var part in new[] { "/closeout", "/failure-codes", "/out-of-service", "/return-to-service", "/cost" })
        {
            Assert.DoesNotContain(endpoints, x => Raw(x).Contains(part, StringComparison.Ordinal) && Is(x, "DELETE"));
        }

        Assert.DoesNotContain(endpoints, x => Regex.IsMatch(Raw(x), @"^/api/v1/work-orders/\{id(:guid)?\}$") && Is(x, "DELETE"));
        Assert.DoesNotContain(endpoints, x => Regex.IsMatch(Raw(x), @"^/api/v1/work-orders/(bulk|batch)") && Regex.IsMatch(Raw(x), "(?i)verify|close|sign")); // WOM-29-AC4: no bulk verify/close/sign
    }

    // ============================================================================ 6. frontend: lazy routes, budget, form keys, config list

    [Fact] // F100: the closeout and verify routes are lazy (loadComponent) at /work/:id/closeout, /work-orders/:id/closeout, /work-orders/:id/verify
    public void WOM28_GivenFrontendRoutes_WhenRead_ThenCloseoutAndVerifyLazy()
    {
        var staff = File.ReadAllText(Path.Combine(Frontend, "features", "work-orders", "work-orders.routes.ts"));
        var tech = File.ReadAllText(Path.Combine(Frontend, "features", "work-orders", "technician.routes.ts"));
        Assert.Matches(@"path: 'work-orders/:id/closeout'[^\n]*loadComponent: \(\) => import\(", staff);
        Assert.Matches(@"path: 'work-orders/:id/verify'[^\n]*loadComponent: \(\) => import\(", staff);
        Assert.Matches(@"path: ':id/closeout'[^\n]*loadComponent: \(\) => import\(", tech);
        var app = Directory.EnumerateFiles(Frontend, "app.routes.ts", SearchOption.TopDirectoryOnly).Select(File.ReadAllText).SingleOrDefault() ?? string.Empty;
        Assert.DoesNotMatch(@"import \{[^}]*\} from '\./features/work-orders/wo-(closeout|verify)", app); // never an eager import
    }

    [Fact] // contract "Frontend": the initial bundle budget is never raised (maximumWarning 600kB for type initial)
    public void WOM28_GivenAngularJson_WhenRead_ThenInitialBudgetUnchanged()
    {
        var json = File.ReadAllText(Path.Combine(Path.GetDirectoryName(RepoPaths.Backend)!, "frontend", "angular.json"));
        Assert.Matches(@"""type"":\s*""initial"",\s*""maximumWarning"":\s*""600kB""", json);
    }

    [Fact] // contract "Frontend": the round's form keys are constants in form-keys.ts (wom-closeout and wom-verify as the mockups draw them)
    public void WOM28_GivenFormKeys_WhenRead_ThenR6aKeysDeclared()
    {
        var keys = File.ReadAllText(Path.Combine(Frontend, "features", "work-orders", "form-keys.ts"));
        foreach (var k in new[] { "wom-closeout", "wom-verify" }) Assert.Contains($"'{k}'", keys, StringComparison.Ordinal);
        Assert.Matches(@"'wom-[a-z-]*(remote)[a-z-]*'", keys);
        Assert.Matches(@"'wom-[a-z-]*(return)[a-z-]*'", keys);
        Assert.Matches(@"'wom-[a-z-]*(out-of-service|oos)[a-z-]*'", keys);
    }

    [Fact] // F95: the "Remote verification method" list is in the baseline config with phone, video, message and in person
    public void WOM28_GivenBaselineConfig_WhenRead_ThenRemoteMethodListSeeded()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Config", "Seed", "baseline-config.json")));
        var lists = new List<JsonElement>();
        void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                if (e.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && n.GetString() == "Remote verification method") lists.Add(e);
                foreach (var p in e.EnumerateObject()) Walk(p.Value);
            }
            else if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (var i in e.EnumerateArray()) Walk(i);
            }
        }

        Walk(doc.RootElement);
        var list = Assert.Single(lists);
        var codes = list.GetProperty("values").EnumerateArray().Select(v => v.GetProperty("code").GetString()).ToList();
        foreach (var c in new[] { "phone", "video", "message", "in_person" }) Assert.Contains(c, codes);
    }
}
