using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 9 round R1b (clocks, event starter, review tasks, PM hooks: PEN-01-AC15, PEN-02 to PEN-05, PEN-07, PEN-10 to PEN-12, AM-01, AM-02)
/// structural checks, red first (QA). Every scanner has a planted control proving it can fail. QA decisions (each lives here once):
/// T1. PEN-01 hours ban (K500/D31): a NEW detector over clock code (files whose path, or types whose name, mentions Clock or Deadline; Generated,
///     Seed, bin, obj excluded): AddHours / FromHours with a numeric literal other than 0, and literals assigned, initialised or passed by name
///     into WarnLeadHours, EscalationHours, MinWaitLength, MaxLengthHours, HourCheckMinutes, EarlyCloseReasonMinLength, LateEntryMinutes. The
///     Run 4 PEN01_AC11 scanner is not edited.
/// T2. AM-02 writers of paused: a write is "DeadlineStatus = ...Paused|"paused"" (not ==), SetProperty(x => x.DeadlineStatus, ...Paused) or SQL
///     "deadline_status = 'paused'"; allowed only in files named DeadlineClocks*.cs or *ClockEventStarter*.cs; PmGenerator*.cs and
///     PmScheduleService*.cs mention no clock status at all.
/// T3. ClockEventCodes (Work.Contracts, PEN-07) exposes a public static IReadOnlyDictionary&lt;string,string&gt; AuditEventOf like PmEventCodes;
///     found by name so the project compiles before it exists.
/// T4. Migrations (K-brief build order): M085 clock engine (columns, pause and version-change tables, event cursor), M086 review tables,
///     M087 checklist calculated step, pm keep_running, reminder_log item types.
/// T5. Route verbs (K506/K509, PEN-04, PEN-05, PEN-10 brief); the review extension decision route is QA's reading
///     POST /reviews/tasks/{id}/extensions/{extId}/decide (reviews.administer), mirroring the clock extension decide route.
/// </summary>
public sealed class Run9RoundR1ClockTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string StripSql(string sql) => Regex.Replace(sql.Replace("\r\n", "\n", StringComparison.Ordinal), @"--[^\n]*", string.Empty);

    private static readonly string[] Excluded = ["Generated", "Seed", "bin", "obj"];

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    // ============================================================================ T1: PEN-01 literal ban extended to hours (PEN-01-AC15, PEN-02)

    public sealed record Finding(string File, int Line, string Literal, string Context);

    private static readonly HashSet<string> HourArithmetic = new(StringComparer.Ordinal) { "AddHours", "FromHours" };

    private static readonly HashSet<string> HourMembers = new(StringComparer.Ordinal)
    {
        "WarnLeadHours", "EscalationHours", "MinWaitLength", "MaxLengthHours", "HourCheckMinutes", "EarlyCloseReasonMinLength", "LateEntryMinutes",
    };

    private static bool IsClockName(string name) =>
        name.Contains("Clock", StringComparison.OrdinalIgnoreCase) || name.Contains("Deadline", StringComparison.OrdinalIgnoreCase);

    /// <summary>T1: numeric literals other than 0 used as hour lengths, leads, escalations, waits or engine rule values in clock code.</summary>
    public static List<Finding> ScanHourLiterals(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var scopes = IsClockName(file)
            ? new List<SyntaxNode> { root }
            : root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Where(t => IsClockName(t.Identifier.ValueText)).Cast<SyntaxNode>().ToList();
        var findings = new List<Finding>();
        var seen = new HashSet<Microsoft.CodeAnalysis.Text.TextSpan>();

        void Flag(SyntaxNode value, string context)
        {
            foreach (var lit in value.DescendantNodesAndSelf().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax) || !seen.Add(lit.Span)) continue;
                if (Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture) == 0m) continue;
                findings.Add(new Finding(file, lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1, lit.Token.Text, context));
            }
        }

        foreach (var scope in scopes)
        {
            foreach (var inv in scope.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            {
                var name = inv.Expression switch
                {
                    MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                    IdentifierNameSyntax i => i.Identifier.ValueText,
                    _ => string.Empty,
                };
                if (HourArithmetic.Contains(name)) Flag(inv.ArgumentList, name);
            }

            foreach (var asg in scope.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>())
            {
                var target = asg.Left switch
                {
                    IdentifierNameSyntax i => i.Identifier.ValueText,
                    MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                    _ => string.Empty,
                };
                if (HourMembers.Contains(target)) Flag(asg.Right, target);
            }

            foreach (var arg in scope.DescendantNodesAndSelf().OfType<ArgumentSyntax>().Where(a => a.NameColon is not null))
            {
                var target = arg.NameColon!.Name.Identifier.ValueText;
                if (HourMembers.Contains(target) || HourMembers.Contains(char.ToUpperInvariant(target[0]) + target[1..])) Flag(arg.Expression, target);
            }

            foreach (var prop in scope.DescendantNodesAndSelf().OfType<PropertyDeclarationSyntax>().Where(p => HourMembers.Contains(p.Identifier.ValueText)))
            {
                if (prop.Initializer is not null) Flag(prop.Initializer.Value, prop.Identifier.ValueText);
                if (prop.ExpressionBody is not null) Flag(prop.ExpressionBody.Expression, prop.Identifier.ValueText);
            }
        }

        return findings;
    }

    [Fact] // PEN-01-AC15 / PEN-02 (T1): no literal hour length, lead, escalation, wait or engine value in the clock code of backend/src (green by design until violated; the control proves it can fail)
    public void PEN01_AC15_GivenSourceTree_WhenScanningClockCodeForHours_ThenNoLiteralHourLengths()
    {
        var files = SourceFiles().ToList();
        Assert.True(files.Count >= 40, $"expected the backend source tree, found {files.Count} files");
        Assert.Contains(files, f => Path.GetFileName(f) == "ClockRun9Contracts.cs"); // control: the scan reaches the Run 9 clock contracts
        Assert.Contains(files, f => Path.GetFileName(f) == "DeadlineClocks.cs");
        var findings = files.SelectMany(f => ScanHourLiterals(File.ReadAllText(f), Path.GetRelativePath(RepoPaths.Backend, f))).ToList();
        Assert.True(findings.Count == 0, "Literal hour values in clock code (move them to template data or the clocks.engine rule data): " +
            string.Join("; ", findings.Select(x => $"{x.File}:{x.Line} {x.Context}({x.Literal})")));
    }

    [Fact] // PEN-01-AC15 detector control (T1): planted hour literals in clock code are reported; 0, attributes and non-clock code are not
    public void PEN01_AC15_Control_GivenPlantedHourLiterals_WhenScanned_ThenReported()
    {
        const string planted = """
            public sealed class HourClockProbe
            {
                public int EscalationHours { get; set; } = 2;
                public System.DateTimeOffset Due(System.DateTimeOffset start)
                {
                    var v = new Version { WarnLeadHours = 4 };
                    var x = Make(minWaitLength: 1);
                    var none = start.AddHours(0);
                    return start.AddHours(10) + System.TimeSpan.FromHours(24);
                }
            }

            public sealed class ReportProbe
            {
                public System.DateTimeOffset Later(System.DateTimeOffset d) => d.AddHours(10); // not clock code
            }
            """;
        var found = ScanHourLiterals(planted, "Fixtures/Probe.cs").Select(f => $"{f.Context}:{f.Literal}").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["AddHours:10", "EscalationHours:2", "FromHours:24", "WarnLeadHours:4", "minWaitLength:1"], found);
        Assert.Single(ScanHourLiterals("public sealed class ReportProbe { System.DateTimeOffset L(System.DateTimeOffset d) => d.AddHours(10); }", "Work/HourClockJobs.cs")); // path rule
    }

    // ============================================================================ T2: AM-02 writers of paused

    public static List<string> PausedWrites(string source)
    {
        var s = StripComments(source);
        var hits = new List<string>();
        foreach (Match m in Regex.Matches(s, @"\bDeadlineStatus\s*=(?!=)\s*([^;,\n}]*)"))
            if (Regex.IsMatch(m.Groups[1].Value, @"Paused\b|""paused""")) hits.Add(m.Value.Trim());
        foreach (Match m in Regex.Matches(s, @"\.DeadlineStatus\s*,\s*([^)\n]*)"))
            if (Regex.IsMatch(m.Groups[1].Value, @"Paused\b|""paused""")) hits.Add(m.Value.Trim());
        foreach (Match m in Regex.Matches(s, @"(?i)deadline_status\s*=\s*'paused'")) hits.Add(m.Value.Trim());
        return hits;
    }

    private static bool PauseWriterAllowed(string file)
    {
        var name = Path.GetFileName(file);
        return name.StartsWith("DeadlineClocks", StringComparison.Ordinal) || name.Contains("ClockEventStarter", StringComparison.Ordinal);
    }

    public static List<string> PmClockStatusMentions(string source) =>
        [.. Regex.Matches(StripComments(source), @"\bDeadlineStatus\b|\bdeadline_status\b|\bwork_order_clock\b|\bClockPauseStatus\b").Select(m => m.Value)];

    [Fact] // AM-02-AC2 (SAF-K1-34): the only writers of deadline_status paused are DeadlineClocks (PauseAsync) and the ClockEventStarter pause path; at least one such write exists (red until PEN-04)
    public void AM02_AC2_GivenSourceTree_WhenScanningPausedWrites_ThenOnlyDeadlineClocksAndStarter()
    {
        var writes = SourceFiles().SelectMany(f => PausedWrites(File.ReadAllText(f)).Select(w => (File: Path.GetRelativePath(Src, f), Write: w))).ToList();
        var stray = writes.Where(w => !PauseWriterAllowed(w.File)).ToList();
        Assert.True(stray.Count == 0, "paused written outside DeadlineClocks / ClockEventStarter: " + string.Join("; ", stray.Select(w => $"{w.File}: {w.Write}")));
        Assert.True(writes.Any(w => Path.GetFileName(w.File).StartsWith("DeadlineClocks", StringComparison.Ordinal)), "DeadlineClocks writes the paused status (PEN-04 PauseAsync)");
    }

    [Fact] // AM-02-AC2: PmGenerator and PmScheduleService contain no write (no mention) of a clock status, so no automatic suspend of clocks can appear unnoticed
    public void AM02_AC2_GivenPmGeneratorAndScheduleService_WhenScanned_ThenNoClockStatus()
    {
        var files = SourceFiles().Where(f => Path.GetFileName(f) is var n && (n.StartsWith("PmGenerator", StringComparison.Ordinal) || n.StartsWith("PmScheduleService", StringComparison.Ordinal))).ToList();
        Assert.Contains(files, f => Path.GetFileName(f) == "PmGenerator.cs"); // control: the scan reaches the PM generator
        var hits = files.SelectMany(f => PmClockStatusMentions(File.ReadAllText(f)).Select(h => $"{Path.GetFileName(f)}: {h}")).ToList();
        Assert.True(hits.Count == 0, "PM code touching a clock status: " + string.Join("; ", hits));
    }

    [Fact] // AM-02 detector control: a planted PM sweep writing paused is a stray writer; a DeadlineClocks write is allowed; a comparison is not a write
    public void AM02_Control_GivenPlantedWrites_WhenScanned_ThenClassified()
    {
        const string pm = """
            public sealed class PmGenerator { void Sweep(WorkOrderClock c) { c.DeadlineStatus = ClockPauseStatus.Paused; } }
            """;
        const string sql = """var q = "UPDATE app.work_order_clock SET deadline_status = 'paused' WHERE id = @id";""";
        const string read = "if (c.DeadlineStatus == ClockPauseStatus.Paused) return; // c.DeadlineStatus = \"paused\" in a comment";
        Assert.Single(PausedWrites(pm));
        Assert.False(PauseWriterAllowed("Wrenchwell.Modules.Scheduling/PmGenerator.cs"));
        Assert.True(PauseWriterAllowed("Wrenchwell.Modules.Work/DeadlineClocks.cs"));
        Assert.True(PauseWriterAllowed("Wrenchwell.Hosting/ClockEventStarterJob.cs"));
        Assert.Single(PausedWrites(sql));
        Assert.Empty(PausedWrites(read));
        Assert.Equal(2, PmClockStatusMentions(pm).Count);
    }

    // ============================================================================ T3: PEN-07 / PEN-11 / AM-03 allow-lists agree

    private static IReadOnlyDictionary<string, string>? ClockEventCodesMap()
    {
        var t = typeof(ClockRule).Assembly.GetType("Wrenchwell.Modules.Work.Contracts.ClockEventCodes");
        var member = (object?)t?.GetField("AuditEventOf", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? t?.GetProperty("AuditEventOf", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        return member as IReadOnlyDictionary<string, string>;
    }

    /// <summary>Disagreements between two allow-lists on the codes both hold, and codes missing from either list.</summary>
    public static List<string> AllowListFindings(IReadOnlyDictionary<string, string> pm, IReadOnlyDictionary<string, string> clock, IEnumerable<string> required)
    {
        var f = new List<string>();
        foreach (var code in pm.Keys.Intersect(clock.Keys, StringComparer.Ordinal))
            if (!string.Equals(pm[code], clock[code], StringComparison.Ordinal)) f.Add($"{code}: PM {pm[code]} vs clock {clock[code]}");
        foreach (var code in required)
        {
            if (!pm.ContainsKey(code)) f.Add($"PM list lacks {code}");
            if (!clock.ContainsKey(code)) f.Add($"clock list lacks {code}");
        }

        return f;
    }

    private static readonly string[] SharedCodes =
        [PmEventCodes.AssetStatusChanged, PmEventCodes.WorkOrderCompleted, PmEventCodes.ChecklistStepFailed, PmEventCodes.RequestConverted, PmEventCodes.InspectionFailed, "asset_checked_out", "calculation_event"];

    [Fact] // PEN-07 Design / PEN-11 / AM-03 (T3): ClockEventCodes exists with the five PM codes plus asset_checked_out and calculation_event, and every code both lists hold maps to the same audit action (one owner per fact)
    public void PEN07_GivenClockAndPmAllowLists_WhenCompared_ThenSharedCodesAgree()
    {
        var clock = ClockEventCodesMap();
        Assert.True(clock is not null, "Wrenchwell.Modules.Work.Contracts.ClockEventCodes.AuditEventOf (IReadOnlyDictionary<string,string>) exists (PEN-07)");
        var f = AllowListFindings(PmEventCodes.AuditEventOf, clock!, SharedCodes);
        Assert.True(f.Count == 0, "allow-lists disagree: " + string.Join("; ", f));
        Assert.Equal("assets.custody.checked_out", clock!["asset_checked_out"]);
        Assert.Equal("calculations.event.emitted", clock["calculation_event"]);
    }

    [Fact] // T3 detector control: two planted lists that disagree on a shared code, and one missing a required code, are reported
    public void PEN07_Control_GivenDisagreeingLists_WhenCompared_ThenReported()
    {
        var pm = new Dictionary<string, string> { ["asset_checked_out"] = "assets.custody.checked_out", ["calculation_event"] = "calculations.event.emitted" };
        var clock = new Dictionary<string, string> { ["asset_checked_out"] = "assets.custody.borrowed" };
        var f = AllowListFindings(pm, clock, ["asset_checked_out", "calculation_event"]);
        Assert.Contains("asset_checked_out: PM assets.custody.checked_out vs clock assets.custody.borrowed", f);
        Assert.Contains("clock list lacks calculation_event", f);
        Assert.Empty(AllowListFindings(pm, pm, ["asset_checked_out"]));
    }

    // ============================================================================ events: constants and catalog (spec 7, RS audit)

    private static string Catalog => File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));

    private static List<string> Consts(Type t) =>
        [.. t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!)];

    public static TheoryData<string> NewEvents()
    {
        var d = new TheoryData<string>();
        foreach (var e in ClockLifecycleEvents.All.Concat(ReviewEvents.All)) d.Add(e);
        return d;
    }

    [Theory] // spec 7 / RS audit (K500, K509): every ClockLifecycleEvents and ReviewEvents name is a three-segment constant and is backticked in docs/audit/event-catalog.md
    [MemberData(nameof(NewEvents))]
    public void PEN05_PEN07_PEN10_Events_GivenNewEvent_WhenScanned_ThenConstantAndCatalogued(string name)
    {
        Assert.Matches(@"^(clocks|reviews)\.[a-z]+(_[a-z]+)*\.[a-z]+(_[a-z]+)*$", name);
        Assert.True(Consts(typeof(ClockLifecycleEvents)).Contains(name) || Consts(typeof(ReviewEvents)).Contains(name), $"{name} is a constant");
        Assert.True(Catalog.Contains($"`{name}`", StringComparison.Ordinal), $"{name}: listed (backticked) in docs/audit/event-catalog.md");
    }

    [Fact] // control: the registries hold exactly their constants (no stray, no duplicate); the Run 4 ClockEvents stay three names; the catalog scan rejects an invented name
    public void Events_Control_GivenRegistries_WhenCompared_ThenExactAndScanCanFail()
    {
        Assert.Equal(Consts(typeof(ClockLifecycleEvents)).Order(StringComparer.Ordinal), ClockLifecycleEvents.All.Order(StringComparer.Ordinal));
        Assert.Equal(Consts(typeof(ReviewEvents)).Order(StringComparer.Ordinal), ReviewEvents.All.Order(StringComparer.Ordinal));
        Assert.Equal(7, ReviewEvents.All.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(3, ClockEvents.All.Length); // K500: the Run 4 registry test pins ClockEvents; the new names live apart
        Assert.DoesNotContain("`reviews.qa.no_such_event`", Catalog, StringComparison.Ordinal);
        Assert.Contains("`workorders.clock.paused`", Catalog, StringComparison.Ordinal);
    }

    // ============================================================================ T5: every new route .Requires (area, verb)

    private static readonly Lazy<bool> TestDb = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name") ?? throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env first.");
        if (!run.EndsWith("_test", StringComparison.Ordinal)) Environment.SetEnvironmentVariable("WW_Db__Name", run.Trim() + "_test");
        return true;
    });

    private static async Task<List<RouteEndpoint>> EndpointsAsync()
    {
        _ = TestDb.Value;
        await using var factory = new WebApplicationFactory<Program>();
        return [.. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()];
    }

    private static string Norm(string route) => Regex.Replace(route.TrimEnd('/'), @"\{[^}]+\}", "{}");

    private static IEnumerable<string> Methods(Endpoint e) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [];

    private const string Reviews = "reviews";

    public static TheoryData<string, string, string, string> NewRoutes() => new()
    {
        { "POST", "/api/v1/work-orders/{}/clocks/{}/pause", Areas.WorkOrders, Actions.Approve },
        { "POST", "/api/v1/work-orders/{}/clocks/{}/resume", Areas.WorkOrders, Actions.Approve },
        { "POST", "/api/v1/clocks/instances/{}/pause", Areas.Clocks, Actions.Administer },
        { "POST", "/api/v1/clocks/instances/{}/resume", Areas.Clocks, Actions.Administer },
        { "GET", "/api/v1/clocks/instances", Areas.Clocks, Actions.View },
        { "GET", "/api/v1/clocks/instances/{}", Areas.Clocks, Actions.View },
        { "POST", "/api/v1/clocks/instances/{}/version-changes", Areas.Clocks, Actions.Administer },
        { "POST", "/api/v1/clocks/version-changes/{}/approve", Areas.Clocks, Actions.Administer },
        { "POST", "/api/v1/clocks/version-changes/{}/reject", Areas.Clocks, Actions.Administer },
        { "GET", "/api/v1/clocks/version-changes", Areas.Clocks, Actions.View },
        { "POST", "/api/v1/reviews/tasks", Reviews, Actions.Create },
        { "GET", "/api/v1/reviews/tasks", Reviews, Actions.View },
        { "GET", "/api/v1/reviews/tasks/{}", Reviews, Actions.View },
        { "POST", "/api/v1/reviews/tasks/{}/claim", Reviews, Actions.Approve },
        { "POST", "/api/v1/reviews/tasks/{}/complete", Reviews, Actions.Approve },
        { "POST", "/api/v1/reviews/tasks/{}/cancel", Reviews, Actions.Administer },
        { "POST", "/api/v1/reviews/tasks/{}/extensions", Reviews, Actions.Approve },
        { "POST", "/api/v1/reviews/tasks/{}/extensions/{}/decide", Reviews, Actions.Administer },
        { "GET", "/api/v1/reviews/templates", Reviews, Actions.View },
        { "POST", "/api/v1/reviews/templates", Reviews, Actions.Administer },
        { "POST", "/api/v1/reviews/templates/{}/retire", Reviews, Actions.Administer },
    };

    [Theory] // spec 5 / K506 / K509 / T5: each new R1b route exists once and carries .Requires(area, verb)
    [MemberData(nameof(NewRoutes))]
    public async Task PEN04_PEN05_PEN10_GivenNewRoute_WhenEnumerated_ThenRequiresAreaAndVerb(string method, string route, string area, string verb)
    {
        var hit = (await EndpointsAsync()).Where(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && Methods(e).Contains(method, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.True(hit.Count == 1, $"{method} {route}: exactly one endpoint, found {hit.Count}");
        var p = hit[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(p is not null, $"{method} {route}: carries .Requires(area, verb)");
        Assert.Equal(area, p!.Area);
        Assert.Equal(verb, p.Action);
    }

    [Theory] // PEN-04 Design: the four pause and resume routes require X-Client-Operation-Id (idempotent retries)
    [InlineData("/api/v1/work-orders/{}/clocks/{}/pause")]
    [InlineData("/api/v1/work-orders/{}/clocks/{}/resume")]
    [InlineData("/api/v1/clocks/instances/{}/pause")]
    [InlineData("/api/v1/clocks/instances/{}/resume")]
    public async Task PEN04_GivenPauseRoute_WhenEnumerated_ThenRequiresOperationId(string route)
    {
        var hit = (await EndpointsAsync()).SingleOrDefault(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && Methods(e).Contains("POST"));
        Assert.True(hit is not null, $"POST {route} exists");
        Assert.True(hit!.Metadata.Any(m => m.GetType().Name == "RequiresOperationIdAttribute"), $"POST {route} carries .RequiresOperationId()");
    }

    [Fact] // PEN-10 / spec 5: every route under /api/v1/reviews requires the reviews area; the existing clock routes keep their verbs (Try it is clocks.administer, K506)
    public async Task PEN10_GivenAllReviewRoutes_WhenEnumerated_ThenAllInReviewsArea()
    {
        var endpoints = await EndpointsAsync();
        Assert.True(endpoints.Count > 100, "the API endpoints are enumerated"); // detector control
        var rv = endpoints.Where(e => (e.RoutePattern.RawText ?? string.Empty).StartsWith("/api/v1/reviews", StringComparison.Ordinal)).ToList();
        Assert.True(rv.Count >= 11, $"the reviews routes exist ({rv.Count})");
        var wrong = rv.Where(e => e.Metadata.GetMetadata<RequirePermissionAttribute>()?.Area != Reviews).Select(e => e.RoutePattern.RawText).ToList();
        Assert.True(wrong.Count == 0, "reviews routes outside the reviews area: " + string.Join(", ", wrong));
        var tryIt = endpoints.Single(e => e.RoutePattern.RawText == "/api/v1/clocks/templates/try");
        Assert.Equal(Actions.Administer, tryIt.Metadata.GetMetadata<RequirePermissionAttribute>()!.Action);
    }

    [Fact] // PEN-10 Design (five places, conventions 5): the reviews area exists with exactly view, create, approve, administer (Areas, AreaActions, system-seed permission_areas and area_actions)
    public void PEN10_GivenAccessRegistry_WhenRead_ThenReviewsAreaWithFourVerbs()
    {
        var field = typeof(Areas).GetFields(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(f => f.IsLiteral && (string?)f.GetRawConstantValue() == Reviews);
        Assert.True(field is not null, "Areas has the constant \"reviews\"");
        Assert.Equal(new[] { Actions.Administer, Actions.Approve, Actions.Create, Actions.View }, AreaActions.Of(Reviews).Order(StringComparer.Ordinal).ToArray());
        using var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        Assert.Contains(Reviews, seed.RootElement.GetProperty("permission_areas").EnumerateArray().Select(a => a.GetString()));
        Assert.True(seed.RootElement.GetProperty("area_actions").TryGetProperty(Reviews, out var acts), "area_actions lists reviews");
        Assert.Equal(["administer", "approve", "create", "view"], acts.EnumerateArray().Select(a => a.GetString()!).Order(StringComparer.Ordinal).ToArray());
    }

    // ============================================================================ T4: migrations M085, M086, M087

    private static Dictionary<string, string> LockEntries()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        return doc.RootElement.GetProperty("migrations").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.Ordinal);
    }

    private static string? MigrationFile(int n) => Directory.GetFiles(SqlDir, $"M{n:000}_*.sql").SingleOrDefault();

    private static string MigrationSql(int n)
    {
        var file = MigrationFile(n);
        Assert.True(file is not null, $"Migrations/Sql/M{n:000}_*.sql exists (one file)");
        return StripSql(File.ReadAllText(file!));
    }

    [Theory] // T4: M085 (clock engine), M086 (review tables), M087 (checklist calculated step, pm keep_running, reminder_log item types) are one file each, registered in Migrations.cs and in migrations.lock.json; additive (no DROP TABLE or COLUMN, no RENAME)
    [InlineData(85)]
    [InlineData(86)]
    [InlineData(87)]
    public void R1b_GivenMigration_WhenRead_ThenRegisteredLockedAndAdditive(int n)
    {
        var file = MigrationFile(n);
        Assert.True(file is not null, $"Migrations/Sql/M{n:000}_*.sql exists (one file)");
        var name = Path.GetFileNameWithoutExtension(file!);
        Assert.Matches($@"\[Migration\(""\d{{8}}0000{n:00}_{Regex.Escape(name)}""\)\]", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")));
        Assert.True(LockEntries().ContainsKey("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(file)), $"migrations.lock.json has the M{n:000} entry");
        Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN)\b|\bRENAME\s+(COLUMN|TO)\b", StripSql(File.ReadAllText(file!)));
    }

    /// <summary>The conventions of a new org-owned table (spec 2): org_id NOT NULL, UUIDv7 CHECK, key (org_id, id), RLS enabled and forced with ww_tenant_isolation, PUBLIC revoked, no DELETE grant.</summary>
    public static List<string> TableFindings(string sql, string table)
    {
        var f = new List<string>();
        var m = Regex.Match(sql, $@"(?is)CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?app\.{table}\s*\(.*?\);");
        if (!m.Success) return [$"no CREATE TABLE app.{table}"];
        var create = m.Value;
        if (!Regex.IsMatch(create, @"(?i)org_id\s+uuid\s+NOT\s+NULL")) f.Add("org_id uuid NOT NULL");
        if (!Regex.IsMatch(create, @"(?i)uuid_extract_version\(\s*id\s*\)\s*=\s*7")) f.Add("UUIDv7 CHECK");
        if (!Regex.IsMatch(sql, $@"(?is)(CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?app\.{table}\s*\(.*?PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\))|(ALTER\s+TABLE\s+app\.{table}\s+ADD\s+CONSTRAINT\s+\w+\s+PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\))")) f.Add("PRIMARY KEY (org_id, id)");
        if (!Regex.IsMatch(sql, $@"(?i)ALTER\s+TABLE\s+app\.{table}\s+ENABLE\s+ROW\s+LEVEL\s+SECURITY")) f.Add("ENABLE RLS");
        if (!Regex.IsMatch(sql, $@"(?i)ALTER\s+TABLE\s+app\.{table}\s+FORCE\s+ROW\s+LEVEL\s+SECURITY")) f.Add("FORCE RLS");
        if (!Regex.IsMatch(sql, $@"(?is)CREATE\s+POLICY\s+ww_tenant_isolation\s+ON\s+app\.{table}\b")) f.Add("policy ww_tenant_isolation");
        if (!Regex.IsMatch(sql, $@"(?i)REVOKE\s+ALL\s+ON\s+(TABLE\s+)?app\.{table}\s+FROM\s+PUBLIC")) f.Add("REVOKE ALL FROM PUBLIC");
        if (Regex.IsMatch(sql, $@"(?is)GRANT\s[^;]*\bDELETE\b[^;]*\bapp\.{table}\b")) f.Add("a DELETE grant");
        return f;
    }

    [Theory] // spec 2 / conventions 2: each new table of M085 and M086 follows the org-owned table conventions
    [InlineData(85, "work_order_clock_pause")]
    [InlineData(85, "work_order_clock_version_change")]
    [InlineData(85, "clock_event_cursor")]
    [InlineData(86, "review_task_template")]
    [InlineData(86, "review_task")]
    public void R1b_GivenNewTable_WhenRead_ThenForceRlsKeyUuid7NoDelete(int n, string table)
    {
        var f = TableFindings(MigrationSql(n), table);
        Assert.True(f.Count == 0, $"app.{table} in M{n:000}: " + string.Join("; ", f));
    }

    [Fact] // T4 control: the table matcher reports a planted table without RLS and with a DELETE grant
    public void R1b_Control_GivenPlantedTable_WhenMatched_ThenFindings()
    {
        const string planted = "CREATE TABLE app.review_task (org_id uuid NOT NULL, id uuid NOT NULL, PRIMARY KEY (org_id, id));\nGRANT SELECT, INSERT, DELETE ON app.review_task TO ww_app;";
        var f = TableFindings(planted, "review_task");
        Assert.Contains("FORCE RLS", f);
        Assert.Contains("a DELETE grant", f);
        Assert.Contains("UUIDv7 CHECK", f);
        Assert.Equal(["no CREATE TABLE app.review_task_template"], TableFindings(planted, "review_task_template"));
    }

    [Fact] // PEN-02/03/04/07 Design (D4, K502-K504): M085 widens the clock: unit hours (duration only), due_at, earliest_close_at, paused status, subject columns, site_id, source_run_id, late_entry; one open pause per clock; one open version change per clock with decided_by <> proposed_by; the subject start unique index
    public void R1b_M085_GivenClockEngine_WhenRead_ThenColumnsChecksAndIndexes()
    {
        var sql = MigrationSql(85);
        Assert.Matches(@"(?is)ck_clock_template_version_unit\b[^;]*'hours'", sql);
        foreach (var col in new[] { "warn_lead_hours", "escalation_hours", "pause_allowed", "pause_reason_required", "pause_event_code", "resume_event_code", "pause_extends_cap", "min_wait_length", "min_wait_unit", "early_close" })
            Assert.Matches($@"(?is)ALTER\s+TABLE\s+app\.clock_template_version\b[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{col}\b", sql);
        foreach (var col in new[] { "start_event_filter", "repeat_event_policy" })
            Assert.Matches($@"(?is)ALTER\s+TABLE\s+app\.clock_template\b[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{col}\b", sql);
        foreach (var col in new[] { "due_at", "earliest_close_at", "last_warned_hours", "last_escalated_hours", "paused_total_days", "subject_kind", "subject_id", "site_id", "source_run_id", "late_entry" })
            Assert.Matches($@"(?is)ALTER\s+TABLE\s+app\.work_order_clock\b[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{col}\b", sql);
        Assert.Matches(@"(?is)ALTER\s+TABLE\s+app\.work_order_clock\b[^;]*ALTER\s+COLUMN\s+work_order_id\s+DROP\s+NOT\s+NULL", sql);
        Assert.Matches(@"(?is)deadline_status[^;]*'paused'", sql);
        Assert.Matches(@"(?is)num_nonnulls\s*\(\s*work_order_id\s*,\s*subject_id\s*\)\s*=\s*1", sql);
        Assert.Matches(@"(?is)CREATE\s+UNIQUE\s+INDEX\s+ux_work_order_clock_subject_start\s+ON\s+app\.work_order_clock\b", sql);
        Assert.Matches(@"(?is)CREATE\s+UNIQUE\s+INDEX\s+\w+\s+ON\s+app\.work_order_clock_pause\s*(USING\s+\w+\s*)?\([^)]*clock_id[^)]*\)\s*WHERE\s+resumed_at\s+IS\s+NULL", sql);
        Assert.Matches(@"(?is)CREATE\s+UNIQUE\s+INDEX\s+\w+\s+ON\s+app\.work_order_clock_version_change\s*(USING\s+\w+\s*)?\([^)]*clock_id[^)]*\)\s*WHERE\s+state\s*=\s*'proposed'", sql);
        Assert.Matches(@"(?is)decided_by\s*<>\s*proposed_by", sql);
        Assert.Matches(@"(?is)ALTER\s+TABLE\s+app\.work_order_clock_(extension|correction)\b[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?new_due_at\b", sql);
    }

    [Fact] // PEN-10 Design: M086 review_task has one of subject or batch, one open task per (template, subject), a state guard; review tasks never deleted
    public void R1b_M086_GivenReviewTables_WhenRead_ThenSubjectOrBatchAndOpenUnique()
    {
        var sql = MigrationSql(86);
        Assert.Matches(@"(?is)num_nonnulls\s*\(\s*subject_id\s*,\s*batch_ref\s*\)\s*=\s*1", sql);
        Assert.Matches(@"(?is)CREATE\s+UNIQUE\s+INDEX\s+\w+\s+ON\s+app\.review_task\s*(USING\s+\w+\s*)?\(\s*org_id\s*,\s*template_id\s*,\s*subject_kind\s*,\s*subject_id\s*\)\s*WHERE\s+state\s*=\s*'open'", sql);
        Assert.Matches(@"(?is)state\b[^;]*'open'[^;]*'done'[^;]*'cancelled'", sql);
    }

    [Fact] // PEN-07 (K501) / PEN-12 / PEN-02: M087 adds 'calculated' to the step-type CHECKs and the two number checks, the calculated-step columns, pm keep_running with ck_pm_schedule_keep_running, and the two reminder_log item types
    public void R1b_M087_GivenChecklistPmReminder_WhenRead_ThenWidened()
    {
        var sql = MigrationSql(87);
        Assert.True(Regex.Matches(sql, @"(?is)CHECK\s*\([^;]*step_type[^;]*'calculated'").Count >= 1, "a step_type CHECK with 'calculated'");
        foreach (var ck in new[] { "ck_checklist_template_step_number_fields", "ck_work_order_step_number_value" }) Assert.Matches($@"(?is)\b{ck}\b", sql);
        foreach (var col in new[] { "calculation_name", "calculation_version", "parameter_set_code", "input_map", "result_name", "pass_result_name" }) Assert.Matches($@"(?is)ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{col}\b", sql);
        Assert.Matches(@"(?is)ALTER\s+TABLE\s+app\.work_order_step\b[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?calculation_run_id\b", sql);
        Assert.Matches(@"(?is)ALTER\s+TABLE\s+app\.pm_schedule\b[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?keep_running_when_out_of_service\s+boolean\s+NOT\s+NULL\s+DEFAULT\s+false", sql);
        Assert.Matches(@"(?is)ck_pm_schedule_keep_running\b[^;]*NOT\s+keep_running_when_out_of_service\s+OR\s+NOT\s+regulated", sql);
        Assert.Matches(@"(?is)item_type[^;]*'clock_hours_warning'[^;]*'clock_escalation'|item_type[^;]*'clock_escalation'[^;]*'clock_hours_warning'", sql);
    }

    // ============================================================================ registration: record types, exemptions, rule data

    [Theory] // spec 7 / RS retention: each new table has a record type (purge false) in system-seed.json, or (operational scratch) an exemption row in docs/audit/table-registration.md
    [InlineData("work_order_clock_pause", true)]
    [InlineData("work_order_clock_version_change", true)]
    [InlineData("review_task_template", true)]
    [InlineData("review_task", true)]
    [InlineData("clock_event_cursor", false)]
    public void R1b_GivenNewTable_WhenRegistrationRead_ThenRecordTypeOrExemption(string table, bool recordType)
    {
        using var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var types = seed.RootElement.GetProperty("record_types").EnumerateArray().ToList();
        var hit = types.Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == $"app.{table}").ToList();
        var exemption = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "table-registration.md")).Contains($"| `app.{table}` |", StringComparison.Ordinal);
        if (recordType)
        {
            Assert.True(hit.Count == 1, $"system-seed.json has one record type for app.{table}");
            Assert.False(hit[0].GetProperty("purge").GetBoolean(), $"{table}: purge false");
            Assert.False(exemption, $"{table}: not also an exemption");
        }
        else
        {
            Assert.Empty(hit);
            Assert.True(exemption, $"docs/audit/table-registration.md has an exemption row for app.{table}");
        }
    }

    [Fact] // spec 2.2 rule data: clocks.engine carries max_length_hours 8760, hour_check_minutes 5, early_close_reason_min_length 10, late_entry_minutes 5 (no literal in code, T1)
    public void R1b_GivenSystemSeed_WhenRuleDataRead_ThenClockEngineHourValues()
    {
        using var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var values = seed.RootElement.GetProperty("rule_sets").EnumerateArray().Where(r => r.GetProperty("name").GetString() == "clocks.engine")
            .SelectMany(r => r.GetProperty("values").EnumerateArray()).GroupBy(v => v.GetProperty("key").GetString()!)
            .ToDictionary(g => g.Key, g => g.Last().GetProperty("number").GetDecimal(), StringComparer.Ordinal);
        Assert.True(values.ContainsKey("max_length"), "control: the Run 4 value is read");
        foreach (var (key, number) in new[] { ("max_length_hours", 8760m), ("hour_check_minutes", 5m), ("early_close_reason_min_length", 10m), ("late_entry_minutes", 5m) })
        {
            Assert.True(values.TryGetValue(key, out var got), $"clocks.engine has {key}");
            Assert.Equal(number, got);
        }
    }

    [Fact] // K506 / spec 4: the Worker jobs HourClockJobs and ClockEventStarterJob exist in Wrenchwell.Hosting with static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken) and are called from OrganizationJobs
    public void R1b_GivenHosting_WhenRead_ThenHourAndStarterJobsRegistered()
    {
        var asm = typeof(Wrenchwell.Hosting.OrganizationJobs).Assembly;
        var jobs = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Hosting", "OrganizationJobs.cs"));
        foreach (var name in new[] { "HourClockJobs", "ClockEventStarterJob" })
        {
            var t = asm.GetTypes().SingleOrDefault(x => x.Name == name);
            Assert.True(t is not null, $"Wrenchwell.Hosting.{name} exists");
            Assert.NotNull(t!.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]));
            Assert.Matches($@"\b{name}\.RunInScopeAsync\(", StripComments(jobs));
        }
    }

    // ============================================================================ AM-01 (AC1, AC3): PMS-21 amended wording and the log row gate

    private const string Am01Clause =
        "a deadline equals a start event plus a length in days, hours or months, a fixed date, or a capped two-input rule, counted by stored parameters (PEN-01, 02, 03); a pack-defined pause is allowed (PEN-04); the version used is the one in force on the start-event date (PEN-05)";

    private const string Am01Old = "start event plus N days";

    private static string Norm2(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static List<string> RowsOf(string moduleB, string id) => [.. Norm2(moduleB).Split('\n').Where(l => l.TrimStart().StartsWith($"| {id} |", StringComparison.Ordinal))];

    /// <summary>The Requirement section of an entry (from "## Requirement" to the next "## ").</summary>
    private static string RequirementOf(string entry)
    {
        var m = Regex.Match(Norm2(entry), @"(?s)## Requirement\n(.*?)(\n## |\z)");
        return m.Success ? m.Groups[1].Value : string.Empty;
    }

    private static List<string> LogRows(string log, string id) => [.. Norm2(log).Split('\n').Where(l => l.TrimStart().StartsWith($"| {id} |", StringComparison.Ordinal))];

    public static List<string> Am01Findings(string moduleB, string entry, string log)
    {
        var f = new List<string>();
        var rows = RowsOf(moduleB, "PMS-21");
        if (rows.Count != 1) f.Add($"module B has {rows.Count} PMS-21 rows");
        foreach (var r in rows)
        {
            if (!r.Contains(Am01Clause, StringComparison.Ordinal)) f.Add("row lacks the amended clause");
            if (r.Contains(Am01Old, StringComparison.Ordinal)) f.Add("row still has \"start event plus N days\"");
            if (!r.Contains("with extension requests tracked (reason, request date, new deadline, cap)", StringComparison.Ordinal)) f.Add("row lost the rest of the clause");
        }

        if (!RequirementOf(entry).Contains(Am01Clause, StringComparison.Ordinal)) f.Add("PMS-21.md Requirement lacks the amended clause");
        if (!LogRows(log, "AM-01").Any(l => l.Contains(Am01Old, StringComparison.Ordinal) && l.Contains("a length in days, hours or months", StringComparison.Ordinal)))
            f.Add("the amendment log has no AM-01 row with the before and after text");
        return f;
    }

    /// <summary>AM-01-AC3: the log row may stand only when every proving entry (PEN-01 to PEN-05) is Resolved or Closed.</summary>
    public static List<string> Am01GateFindings(string log, IReadOnlyDictionary<string, string> statusById)
    {
        if (LogRows(log, "AM-01").Count == 0) return [];
        return [.. new[] { "PEN-01", "PEN-02", "PEN-03", "PEN-04", "PEN-05" }
            .Where(id => !(statusById.TryGetValue(id, out var s) && s is "Resolved" or "Closed"))
            .Select(id => $"AM-01 cites {id} which is not Resolved")];
    }

    private static string Doc(params string[] parts)
    {
        var p = Path.Combine([RepoRoot, .. parts]);
        Assert.True(File.Exists(p), $"{string.Join('/', parts)} exists");
        return File.ReadAllText(p);
    }

    private static string StatusOf(string id) =>
        Regex.Match(Doc("docs", "requirements", "entries", id + ".md"), @"(?m)^status:\s*(\S+)").Groups[1].Value;

    private static string ModuleB => Doc("docs", "requirements", "modules", "cmms-business-requirements-B-pm-and-scheduling.md");

    private static string AmLog => Doc("docs", "requirements", "run9-amendment-log.md");

    [Fact] // AM-01-AC1: module B's PMS-21 row and PMS-21.md's Requirement say the amended clause with PEN-01 to PEN-05; "start event plus N days" is gone from the row; the log has the AM-01 row with before and after
    public void AM01_AC1_GivenModuleBAndPms21_WhenScanned_ThenAmendedWording()
    {
        var f = Am01Findings(ModuleB, Doc("docs", "requirements", "entries", "PMS-21.md"), AmLog);
        Assert.True(f.Count == 0, "AM-01 wording: " + string.Join("; ", f));
    }

    [Fact] // AM-01-AC3: the AM-01 log row is present only once PEN-01 to PEN-05 are Resolved or Closed (red until the R1 entries are resolved and the row is written)
    public void AM01_AC3_GivenLogRow_WhenEntryStatusesRead_ThenProvingEntriesResolved()
    {
        Assert.NotEmpty(LogRows(AmLog, "AM-01")); // the row exists (AC1)
        var statuses = new[] { "PEN-01", "PEN-02", "PEN-03", "PEN-04", "PEN-05" }.ToDictionary(i => i, StatusOf, StringComparer.Ordinal);
        var f = Am01GateFindings(AmLog, statuses);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // AM-01 detector controls: the planted old row fails the scan; the amended texts pass; the gate fails with "AM-01 cites PEN-02 which is not Resolved" and passes when all are Resolved or Closed
    public void AM01_Control_GivenPlantedOldRowAndOpenEntry_WhenScanned_ThenFails()
    {
        const string oldRow = "| PMS-21 | **Deadline clocks:** a deadline equals a start event plus N days, with extension requests tracked (reason, request date, new deadline, cap). Used for x | Must | x | none |";
        var newRow = $"| PMS-21 | **Deadline clocks:** {Am01Clause}, with extension requests tracked (reason, request date, new deadline, cap). Used for x | Must | x | none |";
        var entry = $"## Requirement\n\nFull source text: \"Deadline clocks: {Am01Clause}, with extension requests tracked\"\n\n## Grounding\n";
        const string log = "| AM-01 | PMS-21 | before: \"start event plus N days\" | after: \"a length in days, hours or months\" | x | R1 |";

        Assert.Contains("row still has \"start event plus N days\"", Am01Findings(oldRow, entry, log));
        Assert.Contains("row lacks the amended clause", Am01Findings(oldRow, entry, log));
        Assert.Empty(Am01Findings(newRow, entry, log));
        Assert.Contains("the amendment log has no AM-01 row with the before and after text", Am01Findings(newRow, entry, "| AM-03 | PMS-05 |"));

        var open = new Dictionary<string, string> { ["PEN-01"] = "Resolved", ["PEN-02"] = "Open", ["PEN-03"] = "Resolved", ["PEN-04"] = "Closed", ["PEN-05"] = "Resolved" };
        Assert.Equal(["AM-01 cites PEN-02 which is not Resolved"], Am01GateFindings(log, open));
        open["PEN-02"] = "Closed";
        Assert.Empty(Am01GateFindings(log, open));
        Assert.Empty(Am01GateFindings("| AM-03 | PMS-05 |", new Dictionary<string, string>())); // no row, nothing to gate
    }

    // ============================================================================ AM-02 (AC1): PMS-14 added sentence

    private const string Am02Sentence =
        "Regulated clocks are exempt from the automatic suspend; a pack-defined pause (PEN-04) is not an automatic suspend. A non-regulated PM can opt in to keep running (PEN-12).";

    private const string Am02Original = "Regulated PMs and deadline clocks (PMS-21) are exempt from auto-suspend";

    /// <summary>
    /// AM-02 findings. QA reading (spec-accuracy finding, reported): the repo module B PMS-14 row does NOT carry the "Before" sentence the entry
    /// quotes (it is only in PMS-14.md), so the row must carry the added sentence and keep its own text, and the entry must keep the original
    /// sentence with the added one immediately after it.
    /// </summary>
    public static List<string> Am02Findings(string moduleB, string entry, string log)
    {
        var f = new List<string>();
        var rows = RowsOf(moduleB, "PMS-14");
        if (rows.Count != 1) f.Add($"module B has {rows.Count} PMS-14 rows");
        foreach (var r in rows)
        {
            if (!r.Contains(Am02Sentence, StringComparison.Ordinal)) f.Add("row lacks the added sentence");
            if (!r.Contains("A PM can be suspended, resumed or retired with a reason.", StringComparison.Ordinal)) f.Add("row lost its original text");
        }

        var req = RequirementOf(entry);
        var at = req.IndexOf(Am02Original, StringComparison.Ordinal);
        if (at < 0) f.Add("PMS-14.md lost the original sentence");
        var added = req.IndexOf(Am02Sentence, StringComparison.Ordinal);
        if (added < 0) f.Add("PMS-14.md lacks the added sentence");
        else if (at >= 0 && added < at) f.Add("PMS-14.md has the added sentence before the original");
        if (!LogRows(log, "AM-02").Any(l => l.Contains("PEN-04", StringComparison.Ordinal) && l.Contains("PEN-12", StringComparison.Ordinal)))
            f.Add("the amendment log has no AM-02 row with the after text");
        return f;
    }

    [Fact] // AM-02-AC1: module B's PMS-14 row and PMS-14.md carry the added sentence with PEN-04 and PEN-12; the original sentence is unchanged; the log has the AM-02 row
    public void AM02_AC1_GivenModuleBAndPms14_WhenScanned_ThenAmendedWording()
    {
        var f = Am02Findings(ModuleB, Doc("docs", "requirements", "entries", "PMS-14.md"), AmLog);
        Assert.True(f.Count == 0, "AM-02 wording: " + string.Join("; ", f));
    }

    [Fact] // AM-02 detector control: a planted row without the sentence fails; the amended planted texts pass
    public void AM02_Control_GivenPlantedRowWithoutSentence_WhenScanned_ThenFails()
    {
        const string oldRow = "| PMS-14 | A PM can be suspended, resumed or retired with a reason. An asset set to out of service (WOM-47) or retired suspends its PMs automatically and records it | Must | x | none |";
        var newRow = $"| PMS-14 | A PM can be suspended, resumed or retired with a reason. An asset set to out of service (WOM-47) or retired suspends its PMs automatically and records it. {Am02Sentence} | Must | x | none |";
        var entry = $"## Requirement\n\nFull source text: \"... {Am02Original} and keep running. {Am02Sentence}\"\n\n## Grounding\n";
        const string log = "| AM-02 | PMS-14 | before: x | after: \"... (PEN-04) ... (PEN-12).\" | x | R1 |";

        Assert.Contains("row lacks the added sentence", Am02Findings(oldRow, entry, log));
        Assert.Empty(Am02Findings(newRow, entry, log));
        Assert.Contains("PMS-14.md lacks the added sentence", Am02Findings(newRow, $"## Requirement\n\n{Am02Original}\n", log));
        Assert.Contains("the amendment log has no AM-02 row with the after text", Am02Findings(newRow, entry, "| AM-03 | x |"));
    }
}
