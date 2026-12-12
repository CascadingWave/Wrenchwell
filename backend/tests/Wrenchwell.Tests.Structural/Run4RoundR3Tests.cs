using System.Reflection;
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
/// Run 4 round R3 structural checks (generation, completion, reminders; Functional Spec PM v1 sections 7.2, 7.14, 9, 11, 12; Inspections 7.5;
/// Addendum D2, D13, A7; CO-4; Developer's R3 brief "Route contract").
/// 1. Every R3 route exists once, is not public and carries its contract permission (Requires scheduling.action).
/// 2. No DELETE route under /api/v1/scheduling (facts are never deleted, PLN-14 AC4).
/// 3. SchedulingEvents = the R2 registry names plus exactly scheduling.reminder.sent (A7), which is declared only there.
/// 4. IWorkOrderGenerator is the only path from Modules.Scheduling into order creation: the module uses it, and names no WorkOrderService /
///    WorkOrderCreation type, creates no WorkOrder entity and writes no INSERT INTO app.work_order (detector controls on probes).
/// 5. The PM and reminder jobs make no outside calls: no HttpClient, SmtpClient, WebRequest, TcpClient, MailKit or IMailTransport in
///    Modules.Scheduling or in the Hosting job classes (detector controls on probes).
/// 6. Rule data: no numeric literal lead time, grace, open-order cap, generation cap, sweep or heartbeat minutes, or warning days in
///    Modules.Scheduling (scanner with detector controls); system-seed.json rule set scheduling.pm version 2 carries the R3 keys and
///    version 1 is kept; the four R3 notification types are seeded.
/// 7. CO-4 / CSE-17: no log call in Modules.Scheduling or the reminder job passes an e-mail address, an address-like member or an exception
///    message (the log line takes ids and codes; detector controls).
/// Red until the round exists.
/// </summary>
public sealed class Run4RoundR3Tests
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

    private const string P = "^/api/v1/scheduling/pm";
    private const string Param = @"/\{[A-Za-z]+(:guid)?\}";

    private static List<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase) || s.Equals("obj", StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>The R3 job classes in Hosting (PmGenerationJobs, ReminderJobs) that exist on disk.</summary>
    private static List<string> JobFiles() =>
        new[] { "PmGenerationJobs.cs", "ReminderJobs.cs" }.Select(f => Path.Combine(Src, "Wrenchwell.Hosting", f)).Where(File.Exists).ToList();

    // ============================================================================ 1. routes and permissions

    public static TheoryData<string, string, string, string> Routes => new()
    {
        { "POST", P + "/instances" + Param + "/generate$", Areas.Scheduling, Actions.Generate },
        { "POST", P + "/instances" + Param + "/skip$", Areas.Scheduling, Actions.Edit },
        { "POST", P + "/instances" + Param + "/skip/decide$", Areas.Scheduling, Actions.Approve },
        { "GET", P + "/lookahead$", Areas.Scheduling, Actions.View },
        { "GET", P + "/cycles$", Areas.Scheduling, Actions.View },
        { "GET", P + "/kpi-definitions$", Areas.Scheduling, Actions.View },
        { "POST", P + "/kpi-definitions$", Areas.Scheduling, Actions.Administer },
        { "GET", P + "/worker-status$", Areas.Scheduling, Actions.View },
    };

    [Theory] // PMS-10/11/12/14 route contract (spec 9 action-to-permission; R3 brief): each R3 route exists once, is not public and carries its permission
    [MemberData(nameof(Routes))]
    public async Task R3_GivenApiHost_WhenRouteEnumerated_ThenExistsOnceWithContractPermission(string method, string pattern, string area, string action)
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

    // ============================================================================ 2. no DELETE

    [Fact] // spec 2.3 / PLN-14-AC4 "no row is ever deleted": no DELETE route under /api/v1/scheduling (detector control: the scan sees the R3 cycles route)
    public async Task R3_GivenApiHost_WhenRoutesEnumerated_ThenNoDeleteUnderScheduling()
    {
        var endpoints = await EndpointsAsync();

        var deletes = endpoints.Where(x => Is(x, "DELETE") && Regex.IsMatch(Raw(x), @"^/api/v1/scheduling(/|$)")).Select(Raw).ToList();

        Assert.True(deletes.Count == 0, "DELETE routes: " + string.Join(", ", deletes));
        Assert.Contains(endpoints, x => Is(x, "GET") && Regex.IsMatch(Raw(x), P + "/cycles$"));
    }

    // ============================================================================ 3. audit names

    private static readonly string[] R2Registry =
    [
        "scheduling.pmschedule.created", "scheduling.pmschedule.edited", "scheduling.pmschedule.activated", "scheduling.pmschedule.suspended",
        "scheduling.pmschedule.resumed", "scheduling.pmschedule.retired", "scheduling.pmschedule.version_proposed", "scheduling.pmschedule.version_approved",
        "scheduling.pmschedule.version_rejected",
        "scheduling.pmtrigger.added", "scheduling.pmtrigger.edited", "scheduling.pmtrigger.removed",
        "scheduling.pminstance.created", "scheduling.pminstance.rebased", "scheduling.pminstance.skipped", "scheduling.pminstance.completed", "scheduling.pminstance.missed",
        "scheduling.pmcycle.generated", "scheduling.pmcycle.consolidated", "scheduling.pmcycle.suppressed", "scheduling.pmcycle.missed",
        "scheduling.pminstance.retire_converted", "scheduling.pminstance.skip_requested", "scheduling.pminstance.skip_rejected", "scheduling.schedulefreeze.elapsed", // CO-R7-16 (disclosed edit): RC/CR-3 dedicated names, A15 elapsed week
    ];

    private const string ReminderSent = "scheduling.reminder.sent";

    [Fact] // A7 / spec 8: SchedulingEvents = the 21 R2 registry names plus exactly scheduling.reminder.sent (22); All lists the same set; each module.entity.transition
    public void R3_GivenSchedulingEvents_WhenRead_ThenR2NamesPlusReminderSentOnly()
    {
        var values = typeof(SchedulingEvents).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!).ToList();
        var expected = R2Registry.Append(ReminderSent).Append("scheduling.export.created").Concat(["scheduling.inspection.due", "scheduling.inspection.scheduled", "scheduling.inspection.performed", "scheduling.inspection.passed", "scheduling.inspection.failed", "scheduling.inspection.sealed", "scheduling.inspection.reminded", "scheduling.inspection.expired", "scheduling.schedulechange.moved", "scheduling.schedulechange.refused", "scheduling.schedulefreeze.frozen", "scheduling.schedulefreeze.thawed", "scheduling.schedulefreeze.breakin", "scheduling.availability.created", "scheduling.availability.edited", "scheduling.availability.removed"]).Order(StringComparer.Ordinal).ToArray(); // R4/R5 disclosed edits: spec 8 / A2 CSV export event; Inspections spec 8

        Assert.Equal(expected, values.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(expected, SchedulingEvents.All.Order(StringComparer.Ordinal).ToArray());
        Assert.All(values, v => Assert.Matches(@"^[a-z]+\.[a-z_]+\.[a-z_]+$", v));
    }

    [Fact] // K14: the literal scheduling.reminder.sent appears only in SchedulingEvents across backend/src (the service uses the constant)
    public void R3_GivenBackendSource_WhenScanned_ThenReminderSentLiteralOnlyInSchedulingEvents()
    {
        var owners = new List<string>();
        var strays = new List<string>();
        foreach (var file in SourceFiles(Src))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file).GetRoot();
            foreach (var hit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.StringLiteralExpression) && l.Token.ValueText == ReminderSent))
            {
                if (hit.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText == "SchedulingEvents") owners.Add(file);
                else strays.Add($"{Path.GetRelativePath(Src, file)}:{hit.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");
            }
        }

        Assert.Single(owners); // detector control
        Assert.True(strays.Count == 0, "scheduling.reminder.sent written as a literal outside SchedulingEvents: " + string.Join("; ", strays));
    }

    // ============================================================================ 4. IWorkOrderGenerator is the only creation path

    public sealed record Finding(string File, int Line, string What);

    private static readonly string[] ForbiddenCreationTypes = ["WorkOrderService", "WorkOrderCreation", "WorkOrderFollowUps"];

    /// <summary>Order creation that bypasses IWorkOrderGenerator: a named Work implementation type, a new WorkOrder entity, or raw SQL inserting into app.work_order.</summary>
    public static List<Finding> ScanOrderCreation(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var findings = new List<Finding>();
        int Line(SyntaxNode n) => n.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        foreach (var id in root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(i => ForbiddenCreationTypes.Contains(i.Identifier.ValueText)))
            findings.Add(new Finding(file, Line(id), id.Identifier.ValueText));
        foreach (var created in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            var name = created.Type.ToString();
            if (name == "WorkOrder" || name.EndsWith(".WorkOrder", StringComparison.Ordinal)) findings.Add(new Finding(file, Line(created), "new " + name));
        }

        foreach (var lit in root.DescendantNodes().Where(n => n is LiteralExpressionSyntax or InterpolatedStringExpressionSyntax))
        {
            if (Regex.IsMatch(lit.ToString(), @"INSERT\s+INTO\s+(app\.)?work_order\b", RegexOptions.IgnoreCase)) findings.Add(new Finding(file, Line(lit), "INSERT INTO work_order"));
        }

        return findings;
    }

    [Fact] // D2 / spec 12 / K35: Modules.Scheduling creates orders only through IWorkOrderGenerator (it uses the interface; it names no Work implementation type, creates no WorkOrder entity, inserts no work_order row)
    public void R3_GivenSchedulingModule_WhenScanned_ThenOrdersOnlyThroughIWorkOrderGenerator()
    {
        var files = SourceFiles(SchedulingModule);
        var text = string.Join("\n", files.Select(File.ReadAllText));

        Assert.Contains("IWorkOrderGenerator", text, StringComparison.Ordinal); // detector control: the module uses the port
        var findings = files.SelectMany(f => ScanOrderCreation(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(findings.Count == 0, "order creation outside IWorkOrderGenerator: " + string.Join("; ", findings.Select(f => $"{f.File}:{f.Line} {f.What}")));
    }

    [Theory] // detector control for the creation scanner
    [InlineData("class C { void M(WorkOrderService s) { } }", 1)]
    [InlineData("class C { void M() { var w = new WorkOrder { Title = \"x\" }; } }", 1)]
    [InlineData("class C { const string S = \"INSERT INTO app.work_order (id) VALUES (@id)\"; }", 1)]
    [InlineData("class C { async Task M(IWorkOrderGenerator g) { await g.GenerateAsync(null!); } }", 0)]
    [InlineData("class C { void M() { var c = new PmCycle(); var s = \"SELECT id FROM app.work_order\"; } }", 0)]
    public void R3_GivenProbeSource_WhenScannedForCreation_ThenBypassFlagged(string source, int expected)
    {
        Assert.Equal(expected, ScanOrderCreation(source, "probe.cs").Count);
    }

    // ============================================================================ 5. no outside calls from the jobs

    private static readonly Regex Egress = new(@"\b(HttpClient|IHttpClientFactory|SmtpClient|WebRequest|HttpWebRequest|TcpClient|Socket|MailKit|IMailTransport|MailTransport)\b", RegexOptions.Compiled);

    /// <summary>Identifiers naming a network client or the mail transport (strings and comments are ignored).</summary>
    public static List<Finding> ScanEgress(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        return root.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(i => Egress.IsMatch(i.Identifier.ValueText) && !i.Ancestors().OfType<UsingDirectiveSyntax>().Any())
            .Select(i => new Finding(file, i.GetLocation().GetLineSpan().StartLinePosition.Line + 1, i.Identifier.ValueText))
            .Concat(root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(u => u.Name is not null && Egress.IsMatch(u.Name.ToString()))
                .Select(u => new Finding(file, u.GetLocation().GetLineSpan().StartLinePosition.Line + 1, u.Name!.ToString())))
            .ToList();
    }

    [Fact] // spec 7.2 / 7.14 / CO-4: the Worker's PM and reminder jobs make no outside calls: no network client or mail transport in Modules.Scheduling or the Hosting job classes (mail leaves only through INotifier's outbox)
    public void R3_GivenSchedulingAndJobs_WhenScanned_ThenNoOutsideCalls()
    {
        var files = SourceFiles(SchedulingModule).Concat(JobFiles()).ToList();

        Assert.NotEmpty(SourceFiles(SchedulingModule)); // detector control
        Assert.Equal(2, JobFiles().Count); // both job classes exist in Hosting
        var findings = files.SelectMany(f => ScanEgress(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(findings.Count == 0, "outside calls: " + string.Join("; ", findings.Select(f => $"{f.File}:{f.Line} {f.What}")));
    }

    [Theory] // detector control for the egress scanner
    [InlineData("class C { HttpClient h = new(); }", 1)]
    [InlineData("using MailKit.Net.Smtp; class C { }", 1)]
    [InlineData("class C { void M(IMailTransport t) { } }", 1)]
    [InlineData("class C { void M(INotifier n) { var s = \"HttpClient in a string\"; } }", 0)]
    public void R3_GivenProbeSource_WhenScannedForEgress_ThenFlagged(string source, int expected)
    {
        Assert.Equal(expected, ScanEgress(source, "probe.cs").Count);
    }

    // ============================================================================ 6. rule data

    private static readonly double[] RuleValues = [0, 2, 3, 7, 14, 30, 60, 180, 200];

    private static readonly Regex RuleContext = new(@"lead|grace|cap(?!ture|acity|ital|tion)|maxopen|max_open|openper|perinstance|stale|heartbeat|sweep|warn(?!ing\(|\()|remind|threshold",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Numeric literals with a rule value (0, 2, 3, 7, 14, 30, 60, 180, 200) whose top-level expression, assigned name, call or returning member
    /// mentions a lead time, grace, cap, open-order limit, heartbeat, sweep, warning or reminder threshold (the R2 scanner, widened for R3).
    /// </summary>
    public static List<Finding> ScanRuleLiterals(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var findings = new List<Finding>();
        foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
        {
            var value = Convert.ToDouble(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
            if (!RuleValues.Contains(value)) continue;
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
            // the one declaration or expression statement holding the literal (var staleAfter = TimeSpan.FromMinutes(180); int[] WarnDays = ...)
            var holder = lit.Ancestors().FirstOrDefault(a => a is StatementSyntax or MemberDeclarationSyntax);
            if (holder is LocalDeclarationStatementSyntax or ExpressionStatementSyntax or FieldDeclarationSyntax) text += " " + holder.ToString();
            // a zero compared or assigned to a count is not rule data unless it names a grace, lead or threshold
            if (value == 0 && !Regex.IsMatch(text, "grace|lead|threshold", RegexOptions.IgnoreCase)) continue;
            if (RuleContext.IsMatch(text))
                findings.Add(new Finding(file, lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1, $"{lit.Token.Text} in '{(text.Length > 120 ? text[..120] : text)}'"));
        }

        return findings;
    }

    [Fact] // spec 11 / RuleGovernedLiteralTests family: no numeric literal lead, grace, open cap, generation cap, sweep or heartbeat minutes, warning or reminder days in Modules.Scheduling (read from rule set scheduling.pm)
    public void R3_GivenSchedulingModule_WhenScanned_ThenNoRuleDataLiterals()
    {
        var files = SourceFiles(SchedulingModule);

        Assert.NotEmpty(files); // detector control
        var findings = files.SelectMany(f => ScanRuleLiterals(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(findings.Count == 0, "rule-data literals in code: " + string.Join("; ", findings.Select(f => $"{f.File}:{f.Line} {f.What}")));
    }

    [Theory] // detector control: the scanner flags rule values written in code and ignores unrelated numbers
    [InlineData("class C { const int MaxOpenPerInstance = 2; }", 1)]
    [InlineData("class C { int Cap(int? c) => c ?? 200; void M() { var staleAfter = TimeSpan.FromMinutes(180); } }", 2)]
    [InlineData("class C { int GraceFor(bool regulated) => regulated ? 0 : 3; }", 2)]
    [InlineData("class C { int[] WarnDays = new[] { 30, 14, 7 }; }", 3)]
    [InlineData("class C { void M() { if (SweepMinutes() < 60) { } } }", 1)]
    [InlineData("class C { void M(List<int> xs) { if (xs.Count == 0) return; var page = xs.Take(30); for (var i = 0; i < 2; i++) { } } }", 0)]
    [InlineData("class C { void M() { var grace = rules.Number(PmRuleKeys.GraceDaysRegulated); var lead = pm.LeadTimeDays; } }", 0)]
    public void R3_GivenProbeSource_WhenScannedForRuleLiterals_ThenFlagged(string source, int expected)
    {
        Assert.Equal(expected, ScanRuleLiterals(source, "probe.cs").Count);
    }

    private static JsonElement[] RuleSets(JsonDocument doc, string name) =>
        doc.RootElement.GetProperty("rule_sets").EnumerateArray().Where(s => s.GetProperty("name").GetString() == name).ToArray();

    private static Dictionary<string, JsonElement> Values(JsonElement set) =>
        set.GetProperty("values").EnumerateArray().ToDictionary(v => v.GetProperty("key").GetString()!, v => v, StringComparer.Ordinal);

    [Fact] // spec 11 (orchestrator default, to confirm): scheduling.pm version 1 is kept unchanged; version 2 carries the version-1 keys plus sweep 60, heartbeat stale 180, cap 200 per sweep, 2 open per instance, grace 0 / 3, hard-max warnings 30,14,7 and due reminder 14 days
    public void R3_GivenSystemSeed_WhenRuleSetRead_ThenSchedulingPmVersion2Values()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var sets = RuleSets(doc, PmRuleKeys.RuleSet);

        var v1 = Values(sets.Single(s => s.GetProperty("version").GetInt32() == 1));
        Assert.Equal(3, v1.Count); // version 1 never edited (R2: lead 14, regulated floating false, max interval count)
        var v2 = Values(sets.Single(s => s.GetProperty("version").GetInt32() == 2));
        int N(string key) => v2[key].GetProperty("number").GetInt32();
        Assert.Equal(14, N(PmRuleKeys.LeadTimeDefaultDays));
        Assert.False(v2[PmRuleKeys.RegulatedFloatingAllowed].GetProperty("bool").GetBoolean());
        Assert.Equal(3650, N(PmRuleKeys.MaxIntervalCount));
        Assert.Equal(60, N(PmRuleKeys.SweepMinutes));
        Assert.Equal(180, N(PmRuleKeys.HeartbeatStaleMinutes));
        Assert.Equal(200, N(PmRuleKeys.GenerationCapPerCycle));
        Assert.Equal(2, N(PmRuleKeys.MaxOpenPerInstance));
        Assert.Equal(0, N(PmRuleKeys.GraceDaysRegulated));
        Assert.Equal(3, N(PmRuleKeys.GraceDaysNonRegulated));
        Assert.Equal(14, N(PmRuleKeys.DueReminderDays));
        var warn = v2[PmRuleKeys.HardMaxWarnDays];
        var days = warn.TryGetProperty("json", out var j) ? j.EnumerateArray().Select(e => e.GetInt32()).ToArray()
            : (warn.TryGetProperty("text", out var t) ? t.GetString()! : string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(new[] { 30, 14, 7 }, days);
    }

    [Fact] // PM spec 7.14 / D13: the four R3 notification types are seeded (scheduling/clocks module, in_app and email); regulated overdue is an emergency type (cannot be muted, PLN-10 AC3)
    public void R3_GivenSystemSeed_WhenNotificationTypesRead_ThenR3TypesPresent()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var types = doc.RootElement.GetProperty("notification_types").EnumerateArray().ToDictionary(t => t.GetProperty("code").GetString()!, t => t, StringComparer.Ordinal);

        foreach (var code in new[] { "pm_due_digest", "pm_overdue_regulated", "pm_change_notice", "clock_warning" })
        {
            Assert.Contains(code, types.Keys);
            var channels = types[code].GetProperty("channels").EnumerateArray().Select(c => c.GetString()).ToArray();
            Assert.Contains("in_app", channels);
            Assert.Contains("email", channels);
        }

        Assert.True(types["pm_overdue_regulated"].GetProperty("emergency").GetBoolean());
        Assert.False(types["pm_due_digest"].GetProperty("emergency").GetBoolean());
    }

    // ============================================================================ 7. log calls carry ids and codes only (CO-4, CSE-17)

    private static readonly Regex AddressLike = new(@"email|e_mail|address|toaddress|recipientaddress|\.Message\b|smtp|reply", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Log calls (Log, LogTrace..LogCritical) one of whose arguments (other than the message template and the exception object) names an address-like value or an exception message.</summary>
    public static List<Finding> ScanLogArguments(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var findings = new List<Finding>();
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = call.Expression switch
            {
                MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                IdentifierNameSyntax i => i.Identifier.ValueText,
                _ => string.Empty,
            };
            if (!Regex.IsMatch(name, "^Log(Trace|Debug|Information|Warning|Error|Critical)?$")) continue;
            foreach (var arg in call.ArgumentList.Arguments)
            {
                // a literal (the message template, a code) carries no value; an interpolated string is judged by its holes; anything else by its text
                var text = arg.Expression switch
                {
                    LiteralExpressionSyntax => string.Empty,
                    InterpolatedStringExpressionSyntax interp => string.Join(" ", interp.Contents.OfType<InterpolationSyntax>().Select(x => x.Expression.ToString())),
                    _ => arg.Expression.ToString(),
                };
                if (AddressLike.IsMatch(text))
                    findings.Add(new Finding(file, call.GetLocation().GetLineSpan().StartLinePosition.Line + 1, text));
            }
        }

        return findings;
    }

    [Fact] // CO-4-AC1/AC4 / CSE-17: no log call in Modules.Scheduling or the reminder job passes an e-mail address, an address-like member, an SMTP reply or an exception message (ids and codes only)
    public void R3_GivenSchedulingAndReminderJob_WhenLogCallsScanned_ThenIdsAndCodesOnly()
    {
        var files = SourceFiles(SchedulingModule).Concat(JobFiles()).ToList();

        Assert.NotEmpty(files); // detector control
        var findings = files.SelectMany(f => ScanLogArguments(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(findings.Count == 0, "log calls with address-like arguments: " + string.Join("; ", findings.Select(f => $"{f.File}:{f.Line} {f.What}")));
    }

    [Theory] // detector control for the log scanner
    [InlineData("class C { void M(ILogger l, User u) { l.LogWarning(\"Reminder failed for {Email}\", u.Email); } }", 1)]
    [InlineData("class C { void M(ILogger l, Exception ex) { l.LogError(\"Send failed: {Reason}\", ex.Message); } }", 1)]
    [InlineData("class C { void M(ILogger l, Guid id) { l.LogInformation($\"sent to {recipient.EmailAddress}\"); } }", 1)]
    [InlineData("class C { void M(ILogger l, Exception ex, Guid n, Guid u) { l.LogWarning(ex, \"Reminder {NoticeId} for {UserId} failed {Code}\", n, u, \"send_failed\"); } }", 0)]
    public void R3_GivenProbeSource_WhenLogCallsScanned_ThenAddressArgumentsFlagged(string source, int expected)
    {
        Assert.Equal(expected, ScanLogArguments(source, "probe.cs").Count);
    }
}
