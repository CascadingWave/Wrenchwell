using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 4 round R6b structural checks (planning: backlog, readiness, My day, print CSV, crafts, digests; Functional Spec Planning v1 sections
/// 2.9, 5, 8, 9, 10, 11; forks K118-K126).
/// 1. Every R6b route of the forks exists once, is not public and carries its permission: scheduling.view (backlog, readiness, my-day),
///    scheduling.edit (force ready, spec 8 "readiness force-ready = edit"), scheduling.export (print.csv); no DELETE under them.
/// 2. No new audit event names (spec 10 gap G-2; K119): SchedulingEvents.All is exactly the R6a list; nothing named for readiness.
/// 3. Rule data (K119, spec 5): no numeric literal for aging_buckets_days (7, 14, 30), regulated_pin_days_before_max (30),
///    lookahead_days_pm (14), overdue_lookback_days (30), csv_max_rows (10000), csv_stream_over_rows (1000), digest_max_items (50) next to their
///    words in Modules.Scheduling, and no "06:00" (digest send time) or "08:00" (default drop time) string there (scanner with detector
///    controls); system-seed.json carries the K119 rule set versions (scheduling.board v2, scheduling.capacity v2, scheduling.backlog,
///    scheduling.myday, scheduling.export, scheduling.digest, scheduling.readiness v1, "to confirm" citations) and the notification type
///    schedule_not_ready.
/// 4. K118 bundle: frontend/src/app/shell/menu.ts's Scheduling group has exactly the R6a items plus the three inline literal items Backlog
///    (/scheduling/backlog), Print (/scheduling/print) and My day (/work/my); menu.ts imports nothing from features; scheduling.routes.ts
///    declares the backlog and print routes lazily (loadComponent).
/// Red until the round exists.
/// </summary>
public sealed class Run4RoundR6bTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SchedulingModule => Path.Combine(Src, "Wrenchwell.Modules.Scheduling");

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

    private const string S = "^/api/v1/scheduling";
    private const string Param = @"/\{[A-Za-z]+(:[a-z]+)?\}";
    private const string Wo = S + "/work-orders" + Param;

    private static List<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase) || s.Equals("obj", StringComparison.OrdinalIgnoreCase))).ToList();

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    public sealed record Finding(string File, int Line, string What);

    // ============================================================================ 1. routes and permissions

    public static TheoryData<string, string, string, string> Routes => new()
    {
        { "GET", S + "/backlog$", Areas.Scheduling, Actions.View },
        { "GET", Wo + "/readiness$", Areas.Scheduling, Actions.View },
        { "POST", Wo + "/readiness/force$", Areas.Scheduling, Actions.Edit },
        { "GET", S + "/my-day$", Areas.Scheduling, Actions.View },
        { "GET", S + "/print\\.csv$", Areas.Scheduling, Actions.Export },
    };

    [Theory] // K120-K123 route contract (spec 8, 9): each R6b route exists once, is not public and carries its permission
    [MemberData(nameof(Routes))]
    public async Task R6b_GivenApiHost_WhenRouteEnumerated_ThenExistsOnceWithContractPermission(string method, string pattern, string area, string action)
    {
        var endpoints = await EndpointsAsync();

        var e = endpoints.Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();

        Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count}: {string.Join(", ", e.Select(Raw))})");
        Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
        Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        var perm = e[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(perm is not null, $"{method} {pattern} carries Requires({area}, {action})");
        Assert.Equal(area, perm!.Area);
        Assert.Equal(action, perm.Action);
    }

    [Fact] // spec 2.3: no DELETE route under the R6b paths (backlog, readiness, my-day, print)
    public async Task R6b_GivenApiHost_WhenR6bRoutesEnumerated_ThenNoDelete()
    {
        var endpoints = (await EndpointsAsync()).Where(x => Regex.IsMatch(Raw(x), S + "/(backlog|my-day|print|work-orders" + Param + "/readiness)")).ToList();

        Assert.NotEmpty(endpoints); // detector control
        Assert.DoesNotContain(endpoints, x => Is(x, "DELETE"));
    }

    // ============================================================================ 2. audit names

    private static readonly string[] R6aAll =
    [
        "scheduling.pmschedule.created", "scheduling.pmschedule.edited", "scheduling.pmschedule.activated", "scheduling.pmschedule.suspended",
        "scheduling.pmschedule.resumed", "scheduling.pmschedule.retired", "scheduling.pmschedule.version_proposed", "scheduling.pmschedule.version_approved",
        "scheduling.pmschedule.version_rejected", "scheduling.pmtrigger.added", "scheduling.pmtrigger.edited", "scheduling.pmtrigger.removed",
        "scheduling.pminstance.created", "scheduling.pminstance.rebased", "scheduling.pminstance.skipped", "scheduling.pminstance.completed",
        "scheduling.pminstance.missed", "scheduling.pmcycle.generated", "scheduling.pmcycle.consolidated", "scheduling.pmcycle.suppressed",
        "scheduling.pmcycle.missed", "scheduling.reminder.sent", "scheduling.export.created",
        "scheduling.inspection.due", "scheduling.inspection.scheduled", "scheduling.inspection.performed", "scheduling.inspection.passed",
        "scheduling.inspection.failed", "scheduling.inspection.sealed", "scheduling.inspection.reminded", "scheduling.inspection.expired",
        "scheduling.schedulechange.moved", "scheduling.schedulechange.refused", "scheduling.schedulefreeze.frozen", "scheduling.schedulefreeze.thawed",
        "scheduling.schedulefreeze.breakin", "scheduling.availability.created", "scheduling.availability.edited", "scheduling.availability.removed",
        "scheduling.pminstance.retire_converted", "scheduling.pminstance.skip_requested", "scheduling.pminstance.skip_rejected", "scheduling.schedulefreeze.elapsed", // CO-R7-16 (disclosed edit): RC/CR-3 dedicated names, A15 elapsed week
    ];

    [Fact] // spec 10 G-2 / K119 / K121: no new audit event names in R6b: SchedulingEvents.All is exactly the R6a list (readiness transitions ride the move/order payload; exports use scheduling.export.created)
    public void K119_GivenSchedulingEvents_WhenRead_ThenUnchangedFromR6a()
    {
        Assert.Equal(R6aAll.Order(StringComparer.Ordinal), SchedulingEvents.All.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(SchedulingEvents.All, n => n.Contains("readiness", StringComparison.OrdinalIgnoreCase) || n.Contains("backlog", StringComparison.OrdinalIgnoreCase)
            || n.Contains("myday", StringComparison.OrdinalIgnoreCase) || n.Contains("digest", StringComparison.OrdinalIgnoreCase));
    }

    // ============================================================================ 3. rule data

    private static readonly (double Value, Regex Context)[] RuleLiterals =
    [
        (7, new Regex(@"aging|bucket", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (14, new Regex(@"aging|bucket|lookahead_?days_?pm|lookahead_?pm|pm_?lookahead|my_?day", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (30, new Regex(@"aging|bucket|regulated_?pin|pin_?days|pinned_?days|days_?before_?max|overdue_?lookback|lookback", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (10000, new Regex(@"csv_?max|max_?csv|export_?max|max_?export|export_?rows", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (1000, new Regex(@"stream_?over|csv_?stream|stream_?rows|stream_?threshold", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (50, new Regex(@"digest_?max|max_?items|maxitems|digest_?items|digest_?limit", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    ];

    private static readonly string[] TimeLiterals = ["06:00", "08:00"];

    /// <summary>
    /// Numeric literals with a K119 value whose expression, assigned name, call, returning member or holding statement mentions that value's rule
    /// words (the R6a scanner's method), and every "06:00" or "08:00" string literal.
    /// </summary>
    public static List<Finding> ScanR6bRuleLiterals(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var findings = new List<Finding>();
        foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>())
        {
            var line = lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            if (lit.IsKind(SyntaxKind.StringLiteralExpression))
            {
                if (TimeLiterals.Contains(lit.Token.ValueText)) findings.Add(new Finding(file, line, $"\"{lit.Token.ValueText}\""));
                continue;
            }

            if (!lit.IsKind(SyntaxKind.NumericLiteralExpression)) continue;
            var value = Convert.ToDouble(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
            var rules = RuleLiterals.Where(r => r.Value == value).Select(r => r.Context).ToList();
            if (rules.Count == 0) continue;
            ExpressionSyntax top = lit;
            while (top.Parent is ExpressionSyntax up) top = up;
            var text = top.ToString();
            var member = lit.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault() switch
            {
                MethodDeclarationSyntax m => m.Identifier.ValueText,
                PropertyDeclarationSyntax pr => pr.Identifier.ValueText,
                _ => string.Empty,
            };
            text += top.Parent switch
            {
                EqualsValueClauseSyntax eq => " " + eq.Parent switch
                {
                    VariableDeclaratorSyntax v => v.Identifier.ValueText,
                    PropertyDeclarationSyntax pr => pr.Identifier.ValueText,
                    ParameterSyntax pa => pa.Identifier.ValueText,
                    _ => string.Empty,
                },
                ArgumentSyntax arg => " " + (arg.NameColon?.ToString() ?? string.Empty) + " " + (arg.Parent?.Parent?.ToString() ?? string.Empty),
                ArrowExpressionClauseSyntax or ReturnStatementSyntax => " " + member,
                _ => string.Empty,
            };
            var holder = lit.Ancestors().FirstOrDefault(a => a is StatementSyntax or MemberDeclarationSyntax);
            if (holder is LocalDeclarationStatementSyntax or ExpressionStatementSyntax or FieldDeclarationSyntax) text += " " + holder.ToString();
            if (rules.Any(r => r.IsMatch(text))) findings.Add(new Finding(file, line, $"{lit.Token.Text} in '{(text.Length > 120 ? text[..120] : text)}'"));
        }

        return findings;
    }

    [Fact] // spec 5 / K119 / RuleGovernedLiteralTests family: no backlog, My day, export or digest rule value, and no digest send time or default drop time, written in Modules.Scheduling
    public void K119_GivenSchedulingModule_WhenScanned_ThenNoR6bRuleDataLiterals()
    {
        var files = SourceFiles(SchedulingModule);

        Assert.NotEmpty(files); // detector control
        var findings = files.SelectMany(f => ScanR6bRuleLiterals(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(findings.Count == 0, "R6b rule-data literals in code: " + string.Join("; ", findings.Select(f => $"{f.File}:{f.Line} {f.What}")));
    }

    [Theory] // detector control: the scanner flags the K119 values written in code and ignores unrelated numbers and rule reads
    [InlineData("class C { static readonly int[] AgingBuckets = [7, 14, 30]; }", 3)]
    [InlineData("class C { const int RegulatedPinDays = 30; }", 1)]
    [InlineData("class C { bool InWindow(int days) { var lookaheadDaysPm = 14; return days <= lookaheadDaysPm; } }", 1)]
    [InlineData("class C { const int OverdueLookbackDays = 30; const int CsvMaxRows = 10000; const int CsvStreamOverRows = 1000; const int DigestMaxItems = 50; }", 4)]
    [InlineData("class C { TimeOnly Send() => TimeOnly.Parse(\"06:00\"); TimeOnly Drop() => TimeOnly.Parse(\"08:00\"); }", 2)]
    [InlineData("class C { const int ReasonMax = 1000; void M(DateOnly d) { var x = d.AddDays(30); var n = 50 + 7; } }", 0)]
    [InlineData("class C { async Task M() { var max = await rules.IntAsync(\"scheduling.export\", \"csv_max_rows\"); var pin = await rules.IntAsync(\"scheduling.backlog\", \"regulated_pin_days_before_max\"); } }", 0)]
    public void K119_GivenProbeSource_WhenScannedForR6bRuleLiterals_ThenFlagged(string source, int expected)
    {
        Assert.Equal(expected, ScanR6bRuleLiterals(source, "probe.cs").Count);
    }

    private static Dictionary<string, JsonElement> RuleSet(JsonDocument doc, string name, int version)
    {
        var sets = doc.RootElement.GetProperty("rule_sets").EnumerateArray().Where(s => s.GetProperty("name").GetString() == name && s.GetProperty("version").GetInt32() == version).ToList();
        Assert.True(sets.Count == 1, $"system-seed.json carries {name} version {version} once ({sets.Count})");
        Assert.Contains("to confirm", sets[0].GetProperty("citation").GetString(), StringComparison.Ordinal);
        return sets[0].GetProperty("values").EnumerateArray().ToDictionary(x => x.GetProperty("key").GetString()!, x => x, StringComparer.Ordinal);
    }

    private static int Number(Dictionary<string, JsonElement> set, string key)
    {
        Assert.True(set.ContainsKey(key), $"the rule set carries {key}");
        return set[key].GetProperty("number").GetInt32();
    }

    private static string RawOf(Dictionary<string, JsonElement> set, string key)
    {
        Assert.True(set.ContainsKey(key), $"the rule set carries {key}");
        return set[key].GetRawText();
    }

    [Fact] // spec 5 / K119: scheduling.board v2 = v1 values + default_drop_local_time 08:00; scheduling.capacity v2 = v1 values + multi_day_spread even_working_days (citation "orchestrator default 2026-11-06, to confirm (Planning spec 4.3)"); v1 of both stays
    public void K119_GivenSystemSeed_WhenBoardAndCapacityRead_ThenVersion2Values()
    {
        using var doc = Seed();

        var board = RuleSet(doc, "scheduling.board", 2);
        Assert.Equal(1, Number(board, "default_block_hours_no_estimate"));
        Assert.Equal(50, Number(board, "max_rows"));
        Assert.Contains("monday", RawOf(board, "week_start_day"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("08:00", RawOf(board, "default_drop_local_time"), StringComparison.Ordinal);

        var capacity = RuleSet(doc, "scheduling.capacity", 2);
        Assert.Equal(100, Number(capacity, "warn_threshold_percent"));
        Assert.Equal(0, Number(capacity, "unestimated_counts_as_hours"));
        Assert.Contains("even_working_days", RawOf(capacity, "multi_day_spread"), StringComparison.Ordinal);
        var citation = doc.RootElement.GetProperty("rule_sets").EnumerateArray()
            .Single(s => s.GetProperty("name").GetString() == "scheduling.capacity" && s.GetProperty("version").GetInt32() == 2).GetProperty("citation").GetString();
        Assert.Contains("orchestrator default 2026-11-06, to confirm", citation, StringComparison.Ordinal);

        RuleSet(doc, "scheduling.board", 1);
        RuleSet(doc, "scheduling.capacity", 1);
    }

    [Fact] // spec 5 / K119: scheduling.backlog v1 (aging_buckets_days [7,14,30], regulated_pin_days_before_max 30), scheduling.myday v1 (14, 30), scheduling.export v1 (10000, 1000), scheduling.digest v1 (06:00, 50, true), scheduling.readiness v1 (components)
    public void K119_GivenSystemSeed_WhenNewPlanningSetsRead_ThenVersion1Values()
    {
        using var doc = Seed();

        var backlog = RuleSet(doc, "scheduling.backlog", 1);
        Assert.Equal(new[] { 7, 14, 30 }, backlog["aging_buckets_days"].GetProperty("json").EnumerateArray().Select(x => x.GetInt32()).ToArray());
        Assert.Equal(30, Number(backlog, "regulated_pin_days_before_max"));

        var myday = RuleSet(doc, "scheduling.myday", 1);
        Assert.Equal(14, Number(myday, "lookahead_days_pm"));
        Assert.Equal(30, Number(myday, "overdue_lookback_days"));

        var export = RuleSet(doc, "scheduling.export", 1);
        Assert.Equal(10000, Number(export, "csv_max_rows"));
        Assert.Equal(1000, Number(export, "csv_stream_over_rows"));

        var digest = RuleSet(doc, "scheduling.digest", 1);
        Assert.Contains("06:00", RawOf(digest, "digest_send_local_time"), StringComparison.Ordinal);
        Assert.Equal(50, Number(digest, "digest_max_items"));
        Assert.True(digest["immediate_overdue_regulated"].GetProperty("bool").GetBoolean());

        var readiness = RuleSet(doc, "scheduling.readiness", 1);
        var components = RawOf(readiness, "components");
        foreach (var k in new[] { "asset", "qualification", "permit", "checklist", "access", "parts" }) Assert.Contains(k, components, StringComparison.Ordinal);
    }

    [Fact] // spec 11 / K119: the notification type schedule_not_ready is seeded (module scheduling) beside the R6a planning types
    public void K119_GivenSystemSeed_WhenNoticesRead_ThenScheduleNotReady()
    {
        using var doc = Seed();
        var notices = doc.RootElement.GetProperty("notification_types").EnumerateArray().ToDictionary(n => n.GetProperty("code").GetString()!, n => n, StringComparer.Ordinal);

        Assert.True(notices.ContainsKey("schedule_not_ready"), "notification type schedule_not_ready is seeded");
        Assert.Equal("scheduling", notices["schedule_not_ready"].GetProperty("module").GetString());
        foreach (var code in new[] { "schedule_digest_planner", "schedule_digest_technician" }) Assert.True(notices.ContainsKey(code), $"{code} stays seeded");
    }

    // ============================================================================ 4. K118 menu and lazy routes (frontend text)

    private static string Frontend(params string[] parts) => Path.Combine(new[] { RepoRoot, "frontend", "src", "app" }.Concat(parts).ToArray());

    /// <summary>The text of the Scheduling group (from "id: 'scheduling'" to the next group's "id: '").</summary>
    private static string SchedulingGroup(string menu)
    {
        var start = menu.IndexOf("id: 'scheduling'", StringComparison.Ordinal);
        Assert.True(start >= 0, "menu.ts declares the Scheduling group");
        var next = menu.IndexOf("id: '", start + 5, StringComparison.Ordinal);
        return next < 0 ? menu[start..] : menu[start..next];
    }

    private static readonly Regex MenuItem = new(@"\{\s*label:\s*'(?<label>[^']+)',\s*route:\s*'(?<route>[^']+)'", RegexOptions.Compiled);

    private static readonly (string Label, string Route)[] R6aSchedulingItems =
    [
        ("PM schedules", "/scheduling/pm"), ("PM changes", "/scheduling/pm/changes"), ("Look-ahead", "/scheduling/pm/lookahead"),
        ("Compliance", "/scheduling/pm/compliance"), ("Inspections", "/scheduling/inspections"), ("Calendar exceptions", "/planning/calendar-exclusions"),
        ("Site time zone", "/scheduling/time-zone"), ("Schedule board", "/scheduling/board"), ("Availability", "/scheduling/availability"),
        ("Frozen week", "/scheduling/freeze"),
    ];

    [Fact] // K118 / spec 2.9 / 9: the Scheduling group (tile t4) gains exactly three inline literal items - Backlog /scheduling/backlog, Print /scheduling/print, My day /work/my - and keeps the R6a items; menu.ts imports nothing from features (no eager feature code)
    public void K118_GivenMenu_WhenSchedulingGroupRead_ThenExactlyThreeNewInlineItems()
    {
        var path = Frontend("shell", "menu.ts");
        Assert.True(File.Exists(path), $"menu.ts found at {path}");
        var menu = File.ReadAllText(path);
        var group = SchedulingGroup(menu);

        var items = MenuItem.Matches(group).Select(m => (m.Groups["label"].Value, m.Groups["route"].Value)).ToList();

        Assert.NotEmpty(items); // detector control
        (string, string)[] expected = [.. R6aSchedulingItems, ("Backlog", "/scheduling/backlog"), ("Print", "/scheduling/print"), ("My day", "/scheduling/my-day")]; // Developer edit (K130): own menu route, lazy redirect to /work/my
        Assert.Equal(expected.Order(), items.Order());
        Assert.Contains("tile: 't4'", group, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"^\s*import[^;]*from\s+'[^']*features/", RegexOptions.Multiline), menu);
    }

    [Fact] // K118: the backlog and print screens are lazy routes of the existing scheduling route table (loadComponent), not eager imports
    public void K118_GivenSchedulingRoutes_WhenRead_ThenBacklogAndPrintAreLazy()
    {
        var path = Frontend("features", "scheduling", "scheduling.routes.ts");
        Assert.True(File.Exists(path), $"scheduling.routes.ts found at {path}");
        var routes = File.ReadAllText(path);

        foreach (var p in new[] { "backlog", "print" })
            Assert.Matches(new Regex($@"path:\s*'{p}'[^}}]*loadComponent:\s*\(\)\s*=>\s*import\(", RegexOptions.None), routes);
    }
}
