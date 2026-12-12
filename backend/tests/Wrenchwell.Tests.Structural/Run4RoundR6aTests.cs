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
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 4 round R6a structural checks (planning; Functional Spec Planning v1 sections 5, 8, 10, 11, 12; forks K100-K106).
/// 1. Every R6a route exists once, is not public and carries its permission: scheduling.move (schedule, unschedule), scheduling.view (preview,
///    history, board, freeze view), scheduling.availability (availability list, create, edit, remove), scheduling.freeze (freeze now, thaw),
///    scheduling.export (break-ins CSV); the Run 3 broke-in override now requires scheduling.move (CO-5, K102).
/// 2. SchedulingEvents.All contains exactly the eight R6a names under scheduling.schedulechange., scheduling.schedulefreeze. and
///    scheduling.availability. (K101; the exact-list tests of R2-R4 were updated by the Developer).
/// 3. IScheduleFreezePoint resolves to the Scheduling implementation, not NoScheduleFreezePoint (K105, spec 6.1).
/// 4. Rule data (K100, spec 5): no numeric literal for default_block_hours_no_estimate (1), max_rows (50) or warn_threshold_percent (100) next to
///    their words in Modules.Scheduling, no "15:00" literal and no DayOfWeek.Thursday (freeze moment) there (scanner with detector controls);
///    system-seed.json carries scheduling.board, scheduling.freeze, scheduling.capacity, scheduling.reschedule version 1 with the K100 values and
///    the "to confirm" citation, the five notification types and the three retained record types; baseline-config.json seeds the config lists
///    Reschedule reason and Leave type.
/// 5. PmCycleFact gains FrozenScheduleFlag, RescheduleCount, LastRescheduleReason (K106).
/// Red until the round exists.
/// </summary>
public sealed class Run4RoundR6aTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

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
        { "POST", Wo + "/schedule$", Areas.Scheduling, Actions.Move },
        { "POST", Wo + "/unschedule$", Areas.Scheduling, Actions.Move },
        { "GET", Wo + "/schedule-preview$", Areas.Scheduling, Actions.View },
        { "GET", Wo + "/schedule-history$", Areas.Scheduling, Actions.View },
        { "GET", S + "/board$", Areas.Scheduling, Actions.View },
        { "GET", S + "/availability$", Areas.Scheduling, Actions.Availability },
        { "POST", S + "/availability$", Areas.Scheduling, Actions.Availability },
        { "PUT", S + "/availability" + Param + "$", Areas.Scheduling, Actions.Availability },
        { "POST", S + "/availability" + Param + "/remove$", Areas.Scheduling, Actions.Availability },
        { "GET", S + "/freeze$", Areas.Scheduling, Actions.View },
        { "POST", S + "/freeze" + Param + Param + "/freeze$", Areas.Scheduling, Actions.Freeze },
        { "POST", S + "/freeze" + Param + Param + "/thaw$", Areas.Scheduling, Actions.Freeze },
        { "GET", S + "/freeze/breakins\\.csv$", Areas.Scheduling, Actions.Export },
        // K110 (Developer ruling): the broke-in override keeps work_orders.override (CO-5, R1; RS roles) - covered by Run4 CarryOverR1Tests CO5_AC1
    };

    [Theory] // K102-K105 route contract (spec 8, 9): each R6a route exists once, is not public and carries its permission; the broke-in override now requires scheduling.move (CO-5)
    [MemberData(nameof(Routes))]
    public async Task R6a_GivenApiHost_WhenRouteEnumerated_ThenExistsOnceWithContractPermission(string method, string pattern, string area, string action)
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

    [Fact] // spec 2.3 / 4.1: no DELETE route under the R6a paths (board, availability, freeze, the schedule command) - entries are removed by state, decisions are append-only
    public async Task R6a_GivenApiHost_WhenPlanningRoutesEnumerated_ThenNoDelete()
    {
        var endpoints = (await EndpointsAsync()).Where(x => Regex.IsMatch(Raw(x), S + "/(board|availability|freeze|work-orders)")).ToList();

        Assert.NotEmpty(endpoints); // detector control
        Assert.DoesNotContain(endpoints, x => Is(x, "DELETE"));
    }

    // ============================================================================ 2. audit names

    private static readonly string[] R6aNames =
    [
        "scheduling.availability.created", "scheduling.availability.edited", "scheduling.availability.removed",
        "scheduling.schedulechange.moved", "scheduling.schedulechange.refused",
        "scheduling.schedulefreeze.breakin", "scheduling.schedulefreeze.frozen", "scheduling.schedulefreeze.thawed",
        "scheduling.schedulefreeze.elapsed", // Run 7 CO-R7-16 A15 (disclosed amendment): the freeze-elapsed audit name
    ];

    [Fact] // spec 10 / K101: SchedulingEvents.All contains the eight R6a names and no other name under the three R6a prefixes
    public void K101_GivenSchedulingEvents_WhenRead_ThenEightPlanningNames()
    {
        foreach (var n in R6aNames) Assert.Contains(n, SchedulingEvents.All);
        string[] prefixes = ["scheduling.schedulechange.", "scheduling.schedulefreeze.", "scheduling.availability."];
        Assert.Equal(R6aNames.Order(StringComparer.Ordinal), SchedulingEvents.All.Where(n => prefixes.Any(p => n.StartsWith(p, StringComparison.Ordinal))).Order(StringComparer.Ordinal));
    }

    // ============================================================================ 3. the freeze point seam

    [Fact] // spec 6.1 / 12 / K105: the application resolves IScheduleFreezePoint to an implementation in Wrenchwell.Modules.Scheduling (first real consumer), not the Run 3 NoScheduleFreezePoint
    public void K105_GivenApiHost_WhenFreezePointResolved_ThenSchedulingImplementation()
    {
        _ = TestDbName.Value;
        using var factory = new WebApplicationFactory<Program>();
        using var scope = factory.Services.CreateScope();

        var impl = scope.ServiceProvider.GetRequiredService<IScheduleFreezePoint>();

        Assert.IsNotType<NoScheduleFreezePoint>(impl);
        Assert.Equal("Wrenchwell.Modules.Scheduling", impl.GetType().Assembly.GetName().Name);
    }

    // ============================================================================ 4. rule data

    private static readonly (double Value, Regex Context)[] RuleLiterals =
    [
        (1, new Regex(@"block_?hours|default_?block|no_?estimate|noestimate|lead_?weeks|leadweeks", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (50, new Regex(@"max_?rows|maxrows|board_?rows|rowcap|row_?limit", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (100, new Regex(@"warn_?threshold|threshold_?percent|capacity_?warn|overload|over_?allocat", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    ];

    /// <summary>
    /// Numeric literals with a K100 value whose expression, assigned name, call, returning member or holding statement mentions that value's rule
    /// words (the R3-R5 scanner's method); a 100 that is a multiplication or division operand (a percentage conversion) is not a threshold.
    /// Also every "15:00" string literal and every DayOfWeek.Thursday member access (the freeze moment is rule data).
    /// </summary>
    public static List<Finding> ScanPlanningRuleLiterals(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var findings = new List<Finding>();
        foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>())
        {
            var line = lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            if (lit.IsKind(SyntaxKind.StringLiteralExpression))
            {
                if (lit.Token.ValueText == "15:00") findings.Add(new Finding(file, line, "\"15:00\""));
                continue;
            }

            if (!lit.IsKind(SyntaxKind.NumericLiteralExpression)) continue;
            var value = Convert.ToDouble(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
            var rule = RuleLiterals.Where(r => r.Value == value).Select(r => r.Context).FirstOrDefault();
            if (rule is null) continue;
            if (value == 100 && lit.Parent is BinaryExpressionSyntax b && (b.IsKind(SyntaxKind.MultiplyExpression) || b.IsKind(SyntaxKind.DivideExpression))) continue;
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
            if (rule.IsMatch(text)) findings.Add(new Finding(file, line, $"{lit.Token.Text} in '{(text.Length > 120 ? text[..120] : text)}'"));
        }

        foreach (var ma in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Where(m => m.ToString() is "DayOfWeek.Thursday" or "System.DayOfWeek.Thursday"))
            findings.Add(new Finding(file, ma.GetLocation().GetLineSpan().StartLinePosition.Line + 1, ma.ToString()));

        return findings;
    }

    [Fact] // spec 5 / K100 / RuleGovernedLiteralTests family: no default block hours, board row cap, capacity warning threshold or freeze moment written in Modules.Scheduling (read from scheduling.board, scheduling.capacity, scheduling.freeze)
    public void K100_GivenSchedulingModule_WhenScanned_ThenNoPlanningRuleDataLiterals()
    {
        var files = SourceFiles(SchedulingModule);

        Assert.NotEmpty(files); // detector control
        var findings = files.SelectMany(f => ScanPlanningRuleLiterals(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(findings.Count == 0, "planning rule-data literals in code: " + string.Join("; ", findings.Select(f => $"{f.File}:{f.Line} {f.What}")));
    }

    [Theory] // detector control: the scanner flags the K100 values written in code and ignores unrelated numbers, percentage conversions and rule reads
    [InlineData("class C { const decimal DefaultBlockHours = 1; }", 1)]
    [InlineData("class C { static readonly int MaxRows = 50; }", 1)]
    [InlineData("class C { bool Over(decimal pct) { var warnThreshold = 100; return pct > warnThreshold; } }", 1)]
    [InlineData("class C { TimeOnly FreezeAt() => TimeOnly.Parse(\"15:00\"); }", 1)]
    [InlineData("class C { bool IsFreezeDay(DateOnly d) => d.DayOfWeek == DayOfWeek.Thursday; }", 1)]
    [InlineData("class C { decimal Pct(decimal a, decimal b) => a / b * 100; void M(DateOnly d) { var x = d.AddDays(1); var n = 50 + 1; } }", 0)]
    [InlineData("class C { async Task M() { var max = await rules.IntAsync(\"scheduling.board\", \"max_rows\"); var lead = await rules.IntAsync(\"scheduling.freeze\", \"freeze_lead_weeks\"); } }", 0)]
    public void K100_GivenProbeSource_WhenScannedForPlanningRuleLiterals_ThenFlagged(string source, int expected)
    {
        Assert.Equal(expected, ScanPlanningRuleLiterals(source, "probe.cs").Count);
    }

    private static Dictionary<string, JsonElement> RuleSet(JsonDocument doc, string name)
    {
        var set = doc.RootElement.GetProperty("rule_sets").EnumerateArray().Single(s => s.GetProperty("name").GetString() == name && s.GetProperty("version").GetInt32() == 1);
        Assert.Contains("to confirm", set.GetProperty("citation").GetString(), StringComparison.Ordinal);
        return set.GetProperty("values").EnumerateArray().ToDictionary(x => x.GetProperty("key").GetString()!, x => x, StringComparer.Ordinal);
    }

    [Fact] // spec 5 / K100 (orchestrator default 2026-11-06, to confirm): system-seed.json scheduling.board v1 (default_block_hours_no_estimate 1, max_rows 50, week_start_day monday), scheduling.freeze v1 (thursday, 15:00, lead 1 week, break-in reason required), scheduling.capacity v1 (warn 100 %, unestimated counts 0 h), scheduling.reschedule v1 (hard_max_mode_default block)
    public void K100_GivenSystemSeed_WhenRuleSetsRead_ThenPlanningVersion1Values()
    {
        using var doc = Seed();

        var board = RuleSet(doc, "scheduling.board");
        Assert.Equal(1, board["default_block_hours_no_estimate"].GetProperty("number").GetInt32());
        Assert.Equal(50, board["max_rows"].GetProperty("number").GetInt32());
        Assert.Contains("monday", board["week_start_day"].GetRawText(), StringComparison.OrdinalIgnoreCase);

        var freeze = RuleSet(doc, "scheduling.freeze");
        Assert.Contains("thursday", freeze["freeze_weekday"].GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("15:00", freeze["freeze_local_time"].GetRawText(), StringComparison.Ordinal);
        Assert.Equal(1, freeze["freeze_lead_weeks"].GetProperty("number").GetInt32());
        Assert.True(freeze["breakin_reason_required"].GetProperty("bool").GetBoolean());

        var capacity = RuleSet(doc, "scheduling.capacity");
        Assert.Equal(100, capacity["warn_threshold_percent"].GetProperty("number").GetInt32());
        Assert.Equal(0, capacity["unestimated_counts_as_hours"].GetProperty("number").GetInt32());

        var reschedule = RuleSet(doc, "scheduling.reschedule");
        Assert.Contains("block", reschedule["hard_max_mode_default"].GetRawText(), StringComparison.Ordinal);
    }

    [Fact] // spec 11 / 12 / K100: the notification types schedule_changed (in-app and email), schedule_break_in, schedule_leave_overlap, schedule_digest_planner, schedule_digest_technician and the record types schedule_change, person_availability, schedule_freeze (their app tables, never purged) are in system-seed.json
    public void K100_GivenSystemSeed_WhenRead_ThenNoticesAndRetainedRecordTypes()
    {
        using var doc = Seed();
        var notices = doc.RootElement.GetProperty("notification_types").EnumerateArray().ToDictionary(n => n.GetProperty("code").GetString()!, n => n, StringComparer.Ordinal);
        foreach (var code in new[] { "schedule_changed", "schedule_break_in", "schedule_leave_overlap", "schedule_digest_planner", "schedule_digest_technician" })
            Assert.True(notices.ContainsKey(code), $"notification type {code} is seeded");
        var channels = notices["schedule_changed"].GetProperty("channels").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("in_app", channels);
        Assert.Contains("email", channels);

        foreach (var code in new[] { "schedule_change", "person_availability", "schedule_freeze" })
        {
            var rt = doc.RootElement.GetProperty("record_types").EnumerateArray().Single(r => r.GetProperty("code").GetString() == code);
            Assert.Equal("app." + code, rt.GetProperty("table").GetString());
            Assert.False(rt.GetProperty("purge").GetBoolean(), $"{code} is retained, never purged");
        }
    }

    [Fact] // spec 5 / K100: baseline-config.json seeds the config lists Reschedule reason (parts delay, access, crew unavailable, higher priority, weather, customer or production request, other) and Leave type (vacation, sick, training, other)
    public void K100_GivenBaselineConfig_WhenRead_ThenRescheduleReasonAndLeaveTypeLists()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Config", "Seed", "baseline-config.json")));
        var lists = doc.RootElement.GetProperty("lists").EnumerateArray().ToDictionary(l => l.GetProperty("name").GetString()!, l => l, StringComparer.OrdinalIgnoreCase);

        Assert.True(lists.ContainsKey("Reschedule reason"), "the config list Reschedule reason is seeded");
        Assert.True(lists.ContainsKey("Leave type"), "the config list Leave type is seeded");
        string[] Codes(string list) => [.. lists[list].GetProperty("values").EnumerateArray().Select(v => v.GetProperty("code").GetString()!)];
        Assert.Equal(7, Codes("Reschedule reason").Length);
        Assert.Contains("other", Codes("Reschedule reason"));
        Assert.Equal(["other", "sick", "training", "vacation"], Codes("Leave type").Order(StringComparer.Ordinal));
    }

    // ============================================================================ 5. KPI facts

    [Fact] // spec 7.11 / K106: PmCycleFact gains trailing FrozenScheduleFlag (bool), RescheduleCount (int), LastRescheduleReason (string?)
    public void K106_GivenPmCycleFact_WhenReflected_ThenPlanningFactsPresent()
    {
        var props = typeof(PmCycleFact).GetProperties().ToDictionary(p => p.Name, p => p.PropertyType, StringComparer.Ordinal);

        Assert.True(props.TryGetValue("FrozenScheduleFlag", out var frozen) && frozen == typeof(bool), "PmCycleFact.FrozenScheduleFlag (bool)");
        Assert.True(props.TryGetValue("RescheduleCount", out var count) && count == typeof(int), "PmCycleFact.RescheduleCount (int)");
        Assert.True(props.TryGetValue("LastRescheduleReason", out var reason) && reason == typeof(string), "PmCycleFact.LastRescheduleReason (string?)");
    }
}
