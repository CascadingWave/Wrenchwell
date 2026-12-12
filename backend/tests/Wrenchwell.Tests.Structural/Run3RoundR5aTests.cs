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
/// Run 3 round R5a structural checks (R5a contract F68-F75, "Tests": events three segments; M039 lock; asset_status_event additive
/// columns only; no literal 12 h; "Not tracked" / "Stock is not tracked yet" copy present; no "0.00" fallback for a missing cost in the
/// part and time views). Source text, seed JSON, SQL and the built host's endpoint metadata only, so the file compiles before the
/// round exists.
/// 1. Events: every event the contract lists is a constant of an *Events catalog in Wrenchwell.Modules.Work*, three segments.
/// 2. M039 is in the lock file; its SQL creates app.time_entry, app.time_entry_correction, app.labor_rate, app.work_order_part_line and
///    app.work_order_other_cost with FORCE ROW LEVEL SECURITY, a partial unique index for the one running timer, a trigger freezing a
///    stopped entry; it is additive only and touches app.asset_status_event only by ADD COLUMN source / work_order_id and NOT VALID
///    constraints that are then VALIDATEd (no ALTER COLUMN, no DROP, no UPDATE of existing rows).
/// 3. Rule data: workorders.time timer_max_hours 12 seeded; the round's time sources hold no literal 12 (or 720 minutes, 43200 s).
/// 4. Copy: the D15 notice and "Not tracked" are in the frontend; no "0.00" literal or "?? 0" cost/rate fallback in the part and time
///    sources (backend and frontend).
/// 5. Routes: the contract's routes exist once with an access marker, not public; no DELETE on asset lines, time, part lines or
///    attachments.
/// 6. Config: the "Other cost category" list is in the baseline config; the frontend form keys of the round are constants.
/// Assumptions: the round's backend code lives under Wrenchwell.Modules.* in files whose name contains TimeEntr, Downtime, PartLine,
/// OtherCost, AssetHistory, AssetLine, AssetOutcome or WorkOrderFile; frontend files under features/work-orders whose name contains
/// time, downtime, part, photo, file, history, outcome or execute.
/// </summary>
public sealed class Run3RoundR5aTests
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
        "workorders.timeentry.started", "workorders.timeentry.stopped", "workorders.timeentry.added", "workorders.timeentry.correction_requested",
        "workorders.timeentry.corrected", "workorders.downtime.recorded", "workorders.partline.added", "workorders.partline.updated",
        "workorders.othercost.added", "workorders.attachment.added", "workorders.workorderasset.outcome_recorded", "workorders.workorderasset.added",
        "workorders.workorderasset.removed", "workorders.workorder.safety_unflagged",
    ];

    [Fact] // contract "Events (three segments)": every R5a event is catalogued; every workorders.* constant has three segments
    public void WOM17_GivenEventCatalogs_WhenRead_ThenR5aEventsPresentAndThreeSegments()
    {
        var values = EventCatalogValues();
        var missing = ContractEvents.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing events: " + string.Join(", ", missing));
        Assert.All(values.Where(v => v.StartsWith("workorders.", StringComparison.Ordinal)), v => Assert.Matches(@"^workorders\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    // ============================================================================ 2. migration M039

    [Fact] // contract header "Next migration: M039": registered in the lock file (hashes: MigrationLockTests)
    public void WOM17_GivenLockFile_WhenRead_ThenM039Registered()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name), n => n.Contains(".M039_", StringComparison.Ordinal));
    }

    private static string M039Sql()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.EnumerateFiles(dir, "M039_*.sql").ToList();
        Assert.True(files.Count >= 1, "M039_*.sql exists");
        var text = string.Join("\n", files.Select(File.ReadAllText));
        text = Regex.Replace(text, @"--[^\n]*", string.Empty); // comments describe, they do not change the schema
        return Regex.Replace(text, @"\s+", " ").ToLowerInvariant();
    }

    private static readonly string[] F68Tables = ["time_entry", "time_entry_correction", "labor_rate", "work_order_part_line", "work_order_other_cost"];

    [Fact] // F68/F70: the five tables with FORCE RLS; one running timer per person (partial unique index on state running); a stopped entry is frozen by a trigger; no stock column on the part line
    public void WOM17_GivenM039_WhenRead_ThenTablesRlsRunningIndexAndFrozenEntry()
    {
        var sql = M039Sql();
        foreach (var t in F68Tables)
        {
            Assert.Matches($@"create table (if not exists )?app\.{t} \(", sql);
            Assert.Matches($@"alter table app\.{t} force row level security", sql);
        }

        Assert.Matches(@"create unique index [a-z_]+ on app\.time_entry \([^)]*user_id[^)]*\) where state = 'running'", sql);
        Assert.Matches(@"create trigger [a-z_]+ before update on app\.time_entry\b", sql);
        foreach (var c in new[] { "rate_snapshot_usd", "occurred_at", "recorded_at", "late_entry", "late_reason", "role_id", "non_catalogue", "review_flag", "unit_cost_usd" })
        {
            Assert.Contains(c, sql, StringComparison.Ordinal);
        }

        var partTable = Regex.Match(sql, @"create table (if not exists )?app\.work_order_part_line \((.*?)\);").Groups[2].Value;
        Assert.DoesNotMatch(@"\b(stock|on_hand|available|reserved|reservation)\w*\b", partTable);
        Assert.Contains("rate_snapshot_usd numeric", sql, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"rate_snapshot_usd numeric[^,]*default 0", sql); // never 0 by default
        Assert.DoesNotMatch(@"unit_cost_usd numeric[^,]*default 0", sql);
    }

    [Fact] // F69 / D14 additive: asset_status_event gains source and work_order_id only (ADD COLUMN, NOT VALID then VALIDATE); no ALTER COLUMN, DROP, RENAME, DELETE or UPDATE of existing rows; no downtime table
    public void WOM19_GivenM039_WhenRead_ThenAssetStatusEventAdditiveOnly()
    {
        var sql = M039Sql();
        Assert.Matches(@"alter table app\.asset_status_event add column source text", sql);
        Assert.Matches(@"alter table app\.asset_status_event add column work_order_id uuid", sql);
        foreach (var s in new[] { "'manual'", "'work_order'", "'out_of_service'", "'import'" }) Assert.Contains(s, sql, StringComparison.Ordinal);
        Assert.Matches(@"alter table app\.asset_status_event add constraint [a-z_]+ foreign key \(org_id, work_order_id[^)]*\) references app\.work_order[^;]* not valid", sql);
        Assert.Matches(@"alter table app\.asset_status_event validate constraint", sql);
        Assert.DoesNotMatch(@"alter table app\.asset_status_event (alter|drop|rename)", sql);
        Assert.DoesNotMatch(@"\bupdate app\.asset_status_event\b", sql);
        Assert.DoesNotMatch(@"\bdrop (table|column|constraint|index)\b|\brename\b", sql);
        Assert.DoesNotMatch(@"\bdelete from\b", sql);
        Assert.DoesNotMatch(@"create table (if not exists )?app\.[a-z_]*downtime", sql);
    }

    // ============================================================================ 3. rule data, no literal 12 h

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    [Fact] // F68: the timer limit is platform rule data (rule set workorders.time, a key ending timer_max_hours, 12 hours)
    public void WOM17_GivenSystemSeed_WhenRead_ThenTimerLimitRuleSeeded()
    {
        using var doc = Seed();
        var set = doc.RootElement.GetProperty("rule_sets").EnumerateArray().SingleOrDefault(s => s.GetProperty("name").GetString() == "workorders.time");
        Assert.True(set.ValueKind == JsonValueKind.Object, "rule set workorders.time seeded");
        var value = set.GetProperty("values").EnumerateArray().SingleOrDefault(v => v.GetProperty("key").GetString()!.EndsWith("timer_max_hours", StringComparison.Ordinal));
        Assert.True(value.ValueKind == JsonValueKind.Object, "a timer_max_hours key");
        Assert.Equal(12m, value.GetProperty("number").GetDecimal());
    }

    private static readonly string[] RoundNames = ["TimeEntr", "Downtime", "PartLine", "OtherCost", "AssetHistory", "AssetLine", "AssetOutcome", "WorkOrderFile"];

    private static List<string> RoundFiles(params string[] names) =>
        [.. Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.*").SelectMany(CsFiles)
            .Where(f => (names.Length == 0 ? RoundNames : names).Any(n => Path.GetFileName(f).Contains(n, StringComparison.Ordinal)))];

    [Fact] // contract "no literal 12 h": the time sources read the limit from rule data (no 12, 720 or 43200 literal outside a const and attributes)
    public void WOM17_GivenTimeSources_WhenScanned_ThenNoLiteralTimerLimit()
    {
        var files = RoundFiles("TimeEntr");
        Assert.True(files.Count >= 1, "the time entry sources exist under Wrenchwell.Modules.*");
        var findings = new List<string>();
        foreach (var f in files)
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax)) continue;
                if (lit.Ancestors().OfType<FieldDeclarationSyntax>().Any(fd => fd.Modifiers.Any(m => m.IsKind(SyntaxKind.ConstKeyword)))) continue;
                var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                if (value is 12m or 720m or 43200m) findings.Add($"{Path.GetFileName(f)}:{lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {lit.Token.Text}");
            }
        }

        Assert.True(findings.Count == 0, "literal timer limit: " + string.Join("; ", findings));
    }

    // ============================================================================ 4. copy and the never-0 rule

    private static IEnumerable<string> FrontendFiles(string pattern) =>
        Directory.EnumerateFiles(Frontend, pattern, SearchOption.AllDirectories).Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal));

    [Fact] // D15 / F70 / WOM-16-AC2: the frontend carries the notice "Parts are listed here for the record. Stock is not tracked yet." and the availability text "Not tracked"
    public void WOM21_GivenFrontendSources_WhenSearched_ThenStockNoticeAndNotTracked()
    {
        var all = FrontendFiles("*.ts").Concat(FrontendFiles("*.html")).Select(File.ReadAllText).ToList();
        Assert.Contains(all, t => t.Contains("Parts are listed here for the record. Stock is not tracked yet.", StringComparison.Ordinal));
        Assert.Contains(all, t => t.Contains("Not tracked", StringComparison.Ordinal));
        Assert.Contains(all, t => t.Contains("Not available", StringComparison.Ordinal));
    }

    private static readonly Regex ZeroFallback = new(@"(?i)(cost|rate|price|amount)\w*\s*(\?\?|\|\|)\s*0(\.0+)?m?\b|['""]0\.00['""]", RegexOptions.Compiled);

    [Fact] // F68/F70 / spec 7.5 "never 0": no "0.00" literal and no "?? 0" / "|| 0" fallback on a cost, rate or price in the part and time sources (backend and frontend)
    public void WOM21_AC3_GivenPartAndTimeSources_WhenScanned_ThenNoZeroCostFallback()
    {
        var backend = RoundFiles("TimeEntr", "PartLine", "OtherCost");
        Assert.True(backend.Count >= 1, "the part and time sources exist under Wrenchwell.Modules.*");
        var front = Directory.EnumerateFiles(Path.Combine(Frontend, "features", "work-orders"), "*.ts", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal) && Regex.IsMatch(Path.GetFileName(f), "(?i)time|part|cost|execute|detail|r5a")).ToList();
        var findings = backend.Concat(front)
            .SelectMany(f => File.ReadAllLines(f).Select((l, i) => (f, l, i)))
            .Where(x => ZeroFallback.IsMatch(x.l))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}").ToList();
        Assert.True(findings.Count == 0, "zero fallback for a missing cost or rate: " + string.Join("; ", findings));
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

    [Fact] // contract "API summary": the round's routes exist once with an access marker and are not public; no DELETE on asset lines, time, part lines or attachments (removal is a recorded action)
    public async Task WOM12_GivenApiHost_WhenRoutesEnumerated_ThenR5aRoutesMarkedAndPrivate()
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
            ("POST", $"{Wo}/time/start$"), ("POST", $"{Wo}/time/{G}/stop$"), ("POST", $"{Wo}/time$"), ("GET", $"{Wo}/time$"),
            ("POST", $"{Wo}/time/{G}/ask-fix$"), ("POST", $"{Wo}/time/{G}/correct$"),
            ("POST", $"{Wo}/downtime$"), ("GET", $"{Wo}/downtime$"),
            ("GET", $"{Wo}/part-lines$"), ("POST", $"{Wo}/part-lines$"), ("PUT", $"{Wo}/part-lines/{G}$"), ("GET", $"{Wo}/part-lines/suggest$"),
            ("GET", $"{Wo}/other-costs$"), ("POST", $"{Wo}/other-costs$"),
            ("POST", $"{Wo}/attachments$"), ("GET", $"{Wo}/attachments$"), ("GET", $"{Wo}/attachments/{G}/content$"),
            ("PUT", $"{Wo}/assets/{G}/outcome$"), ("POST", $"{Wo}/assets$"), ("POST", $"{Wo}/assets/{G}/remove$"),
            ("GET", $"{Wo}/asset-history$"),
        };
        foreach (var (method, pattern) in expected)
        {
            var e = endpoints.Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();
            Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count})");
            Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
            Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        }

        foreach (var part in new[] { "/assets", "/time", "/part-lines", "/attachments", "/other-costs", "/downtime" })
        {
            Assert.DoesNotContain(endpoints, x => Raw(x).StartsWith("/api/v1/work-orders/", StringComparison.Ordinal) && Raw(x).Contains(part, StringComparison.Ordinal) && Is(x, "DELETE"));
        }
    }

    // ============================================================================ 6. config list and form keys

    [Fact] // F70: the "Other cost category" list is in the baseline config (work_orders area) with at least one value
    public void WOM21_GivenBaselineConfig_WhenRead_ThenOtherCostCategorySeeded()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Config", "Seed", "baseline-config.json")));
        var lists = new List<JsonElement>();
        void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                if (e.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && n.GetString() == "Other cost category") lists.Add(e);
                foreach (var p in e.EnumerateObject()) Walk(p.Value);
            }
            else if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (var i in e.EnumerateArray()) Walk(i);
            }
        }

        Walk(doc.RootElement);
        var list = Assert.Single(lists);
        Assert.True(list.GetProperty("values").GetArrayLength() >= 1, "Other cost category has values");
    }

    [Fact] // contract "Frontend": the round's dialog form keys are constants in form-keys.ts (one place) and listed in WOM_FORM_KEYS
    public void WOM17_GivenFormKeys_WhenRead_ThenR5aKeysDeclared()
    {
        var keys = File.ReadAllText(Path.Combine(Frontend, "features", "work-orders", "form-keys.ts"));
        foreach (var k in new[] { "wom-time-add", "wom-time-correct", "wom-time-ask-fix", "wom-part-line", "wom-other-cost", "wom-downtime", "wom-asset-outcome", "wom-asset-remove" })
        {
            Assert.Contains($"'{k}'", keys, StringComparison.Ordinal);
        }
    }
}
