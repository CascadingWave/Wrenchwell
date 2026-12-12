using System.Collections;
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
using Wrenchwell.Modules.Exports;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 4 round R7 structural checks (automation engine; Functional Spec Automation v1 sections 2, 5, 6.3, 6.6, 8, 10, 11; forks K131-K143).
/// The Automation module did not exist when this was written: its types are found by NAME through reflection on the loaded assemblies and its
/// sources are read from disk, so this file compiles today and the checks fail red until the round exists (no skip, brief rule).
/// 1. Every K141 route exists once, is not public and carries its permission; no DELETE route under /api/v1/automation.
/// 2. AutomationEvents holds exactly the fifteen K140 names; AutomationTriggerEvents holds the K133 catalog: every non-synthetic entry names an
///    audit event that exists in the code outside the Automation module, the four synthetic events are present, nothing else is synthetic.
/// 3. Modules.Automation and Modules.Automation.Contracts follow the module reference rule (ModuleReferenceTests) and are in the solution.
/// 4. No rule path passes a human user id into a call (or sets a human actor id): a Roslyn scan with detector probes (PLT-60 AC4, K137).
/// 5. No outside call: no HttpClient, WebRequest, socket, SMTP client or webhook in Modules.Automation (PLT-04, D27, K135).
/// 6. Rule data: no numeric literal for an automation.engine key next to its words (K132; RuleGovernedLiteralTests family) with probes.
/// 7. system-seed.json: automation.engine v1 with the K132 values and the "to confirm" citation; the four notification types; record types
///    automation_rule and automation_rule_version (retained) and automation_run (purge-supported).
/// 8. The automation area and its five verbs in all four places (PLT-59 AC4); only the Administrator and (view, through every area) the Auditor
///    hold it; the job is registered in the per-org loop after the PM sweep and the reminders (K131).
/// 9. K143: the complete tenant export does not exclude the automation tables and the tenant import arrives rules disabled.
/// </summary>
public sealed class Run4RoundR7Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string AutomationModule => Path.Combine(Src, "Wrenchwell.Modules.Automation");

    private static string AutomationContracts => Path.Combine(Src, "Wrenchwell.Modules.Automation.Contracts");

    private static string JobFile => Path.Combine(Src, "Wrenchwell.Hosting", "AutomationJobs.cs");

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

    private static List<string> SourceFiles(string root) =>
        !Directory.Exists(root)
            ? []
            : Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase) || s.Equals("obj", StringComparison.OrdinalIgnoreCase))).ToList();

    private static List<string> AutomationSources() => [.. SourceFiles(AutomationModule), .. SourceFiles(AutomationContracts), .. File.Exists(JobFile) ? new[] { JobFile } : []];

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    public sealed record Finding(string File, int Line, string What);

    // ============================================================================ 1. routes and permissions (K141)

    private const string A = "^/api/v1/automation";
    private const string Param = @"/\{[A-Za-z]+(:[a-z]+)?\}";

    public static TheoryData<string, string, string, string> Routes => new()
    {
        { "GET", A + "/rules$", Areas.Automation, Actions.View },
        { "POST", A + "/rules$", Areas.Automation, Actions.Create },
        { "GET", A + "/rules" + Param + "$", Areas.Automation, Actions.View },
        { "PUT", A + "/rules" + Param + "$", Areas.Automation, Actions.Edit },
        { "POST", A + "/rules" + Param + "/enable$", Areas.Automation, Actions.Enable },
        { "POST", A + "/rules" + Param + "/disable$", Areas.Automation, Actions.Enable },
        { "POST", A + "/rules" + Param + "/retire$", Areas.Automation, Actions.Administer },
        { "POST", A + "/rules" + Param + "/test$", Areas.Automation, Actions.Edit },
        { "GET", A + "/rules" + Param + "/versions$", Areas.Automation, Actions.View },
        { "GET", A + "/templates$", Areas.Automation, Actions.View },
        { "GET", A + "/runs$", Areas.Automation, Actions.View },
        { "GET", A + "/runs" + Param + "$", Areas.Automation, Actions.View },
        { "GET", A + "/runs/export\\.csv$", Areas.Automation, Actions.View }, // K141 ruling: automation.view, audited automation.runlog.exported
        { "GET", A + "/engine$", Areas.Automation, Actions.View },
        { "POST", A + "/engine$", Areas.Automation, Actions.Administer },
        { "GET", A + "/catalog$", Areas.Automation, Actions.View },
    };

    [Theory] // K141 route contract (spec 7.1, 8): each automation route exists once, is not public and carries its permission (enable/disable automation.enable, retire and the kill switch automation.administer, dry run automation.edit)
    [MemberData(nameof(Routes))]
    public async Task K141_GivenApiHost_WhenRouteEnumerated_ThenExistsOnceWithContractPermission(string method, string pattern, string area, string action)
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

    [Fact] // spec 2.3 / PLT-57-AC4: no DELETE route under /api/v1/automation (rules are retired, runs are never deleted by a person)
    public async Task Spec2_GivenApiHost_WhenAutomationRoutesEnumerated_ThenNoDelete()
    {
        var endpoints = (await EndpointsAsync()).Where(x => Regex.IsMatch(Raw(x), A + "/")).ToList();

        Assert.NotEmpty(endpoints); // detector control
        Assert.DoesNotContain(endpoints, x => Is(x, "DELETE"));
    }

    // ============================================================================ 2. the two registries (K140, K133)

    private static readonly string[] K140 =
    [
        "automation.rule.created", "automation.rule.edited", "automation.rule.enabled", "automation.rule.disabled", "automation.rule.retired", "automation.rule.tested",
        "automation.run.executed", "automation.run.skipped", "automation.run.throttled", "automation.run.loopblocked", "automation.run.failed", "automation.run.dryrun",
        "automation.engine.paused", "automation.engine.resumed", "automation.runlog.exported",
    ];

    private static readonly string[] K133Audit =
    [
        "workorders.workorder.created", "workorders.workorder.approved", "workorders.workorder.completed", "workorders.workorder.held", "checklists.step.failed",
        "asset.status_changed", "scheduling.inspection.failed", "scheduling.pmcycle.missed", "scheduling.schedulefreeze.breakin", "requests.request.converted",
    ];

    private static readonly string[] K133Synthetic =
    [
        "synthetic.workorder.overdue", "synthetic.workorder.on_hold_age", "synthetic.workorder.repeat_failure", "synthetic.asset.downtime_over_threshold",
    ];

    /// <summary>The loaded type named <paramref name="name"/> in the Automation assemblies (Contracts first), or null.</summary>
    private static Type? AutomationType(string name)
    {
        _ = typeof(Program); // the API host references the module: its assemblies are next to the test
        foreach (var asm in new[] { "Wrenchwell.Modules.Automation.Contracts", "Wrenchwell.Modules.Automation" })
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

    private static string[] ConstStrings(Type t) =>
        [.. t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!)];

    /// <summary>Every string the registry type exposes: constants, static string collections, and the keys and values of static string dictionaries.</summary>
    private static string[] RegistryStrings(Type t)
    {
        var found = new List<string>(ConstStrings(t));
        var members = t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => !f.IsLiteral).Select(f => f.GetValue(null))
            .Concat(t.GetProperties(BindingFlags.Public | BindingFlags.Static).Where(p => p.GetIndexParameters().Length == 0).Select(p => p.GetValue(null)));
        foreach (var v in members)
        {
            switch (v)
            {
                case string s:
                    found.Add(s);
                    break;
                case IDictionary d:
                    foreach (DictionaryEntry kv in d)
                    {
                        if (kv.Key is string k) found.Add(k);
                        if (kv.Value is string val) found.Add(val);
                    }

                    break;
                case IEnumerable e:
                    foreach (var o in e)
                    {
                        if (o is string s2) found.Add(s2);
                        else if (o?.GetType().GetProperty("Value")?.GetValue(o) is string kvv) found.Add(kvv); // KeyValuePair of a read-only dictionary
                        if (o?.GetType().GetProperty("Key")?.GetValue(o) is string kvk) found.Add(kvk);
                    }

                    break;
            }
        }

        return [.. found.Distinct(StringComparer.Ordinal)];
    }

    [Fact] // K140 / spec 10 (RS audit): one constants class AutomationEvents holds exactly the fifteen names (rule x6, run x6, engine paused/resumed, runlog exported)
    public void K140_GivenAutomationEvents_WhenReflected_ThenExactlyTheFifteenNames()
    {
        var t = AutomationType("AutomationEvents");

        Assert.True(t is not null, "Wrenchwell.Modules.Automation(.Contracts) has no AutomationEvents class yet (K140)");
        Assert.Equal(K140.Order(StringComparer.Ordinal), ConstStrings(t!).Order(StringComparer.Ordinal));
    }

    [Fact] // K133 / spec 6.3 / E28: AutomationTriggerEvents holds the registry: every K133 audit name and the four synthetic events; every non-synthetic entry names an audit event that exists in the code outside the Automation module; no other synthetic entry than the K133 ones and the optional meter crossing
    public void K133_GivenTriggerRegistry_WhenReflected_ThenEntriesNameExistingAuditEventsAndSyntheticEvents()
    {
        var t = AutomationType("AutomationTriggerEvents");
        Assert.True(t is not null, "Wrenchwell.Modules.Automation.Contracts has no AutomationTriggerEvents registry yet (K133)");

        var entries = RegistryStrings(t!).Where(s => Regex.IsMatch(s, @"^[a-z_]+(\.[a-z_]+){1,2}$")).ToList();
        foreach (var name in K133Audit) Assert.Contains(name, entries);
        foreach (var name in K133Synthetic) Assert.Contains(name, entries);
        Assert.All(entries.Where(e => e.StartsWith("synthetic.", StringComparison.Ordinal)),
            e => Assert.True(K133Synthetic.Contains(e) || e == "synthetic.meter.threshold_crossed", $"unexpected synthetic event {e}"));
        Assert.DoesNotContain(entries, e => e.StartsWith("automation.", StringComparison.Ordinal)); // a rule's own audit events are never triggers

        var outside = Directory.GetDirectories(Src).Where(d => !Path.GetFileName(d).StartsWith("Wrenchwell.Modules.Automation", StringComparison.Ordinal))
            .SelectMany(SourceFiles).Select(File.ReadAllText).ToList();
        foreach (var audited in entries.Where(x => !x.StartsWith("synthetic.", StringComparison.Ordinal)))
            Assert.True(outside.Any(text => text.Contains($"\"{audited}\"", StringComparison.Ordinal)), $"{audited} is not an audit event written anywhere outside the Automation module");
    }

    // ============================================================================ 3. module boundaries (K131)

    [Theory] // K131 / O10: the Automation module and its Contracts reference only SharedKernel, Data, Packs.Contracts and other modules' Contracts; both are in the solution
    [InlineData("Wrenchwell.Modules.Automation")]
    [InlineData("Wrenchwell.Modules.Automation.Contracts")]
    public void K131_GivenAutomationProjects_WhenReferencesRead_ThenOnlyContracts(string project)
    {
        var csproj = Path.Combine(Src, project, project + ".csproj");

        Assert.True(File.Exists(csproj), $"{project}.csproj exists (K131)");
        Assert.Empty(ModuleReferenceTests.Violations(project, File.ReadAllText(csproj)));
        Assert.Contains($"{project}.csproj", File.ReadAllText(Path.Combine(RepoPaths.Backend, "Wrenchwell.sln")), StringComparison.Ordinal);
    }

    // ============================================================================ 4. no human identity on rule paths (PLT-60 AC4, K137)

    private static readonly HashSet<string> HumanIdNames = new(StringComparer.Ordinal)
    {
        "CreatedBy", "CreatedByUserId", "OwnerUserId", "OwnerId", "EnabledBy", "EnabledByUserId", "UpdatedBy", "UpdatedByUserId", "AuthorId", "AuthorUserId", "SavedBy",
        "SavedByUserId", "TestedBy", "RetiredBy",
    };

    private static string? NameOf(ExpressionSyntax e)
    {
        while (true)
        {
            switch (e)
            {
                case ParenthesizedExpressionSyntax p: e = p.Expression; continue;
                case CastExpressionSyntax c: e = c.Expression; continue;
                case PostfixUnaryExpressionSyntax u when u.IsKind(SyntaxKind.SuppressNullableWarningExpression): e = u.Operand; continue;
                case MemberAccessExpressionSyntax m: return m.Name.Identifier.ValueText;
                case ConditionalAccessExpressionSyntax ca: e = ca.WhenNotNull; continue;
                case MemberBindingExpressionSyntax mb: return mb.Name.Identifier.ValueText;
                case IdentifierNameSyntax id: return id.Identifier.ValueText;
                default: return null;
            }
        }
    }

    /// <summary>
    /// Rule-path findings: a call or constructor argument that IS a human-id member (rule.CreatedBy, version.EnabledBy, ...); an object
    /// initializer that copies one (AssignedBy = rule.OwnerUserId); an ActorId assignment whose value is not SystemActor.Id. A human id used
    /// inside a lambda or comparison (reading the rule's owner for display) is not a finding.
    /// </summary>
    public static List<Finding> ScanHumanIds(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var findings = new List<Finding>();
        int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        foreach (var arg in root.DescendantNodes().OfType<ArgumentSyntax>())
            if (NameOf(arg.Expression) is { } n && HumanIdNames.Contains(n)) findings.Add(new Finding(file, Line(arg), $"argument {arg}"));
        foreach (var asg in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            if (asg.Parent is InitializerExpressionSyntax && NameOf(asg.Right) is { } n && HumanIdNames.Contains(n)) findings.Add(new Finding(file, Line(asg), $"initializer {asg}"));
            if (NameOf(asg.Left) == "ActorId" && !asg.Right.ToString().Contains("SystemActor.Id", StringComparison.Ordinal)) findings.Add(new Finding(file, Line(asg), $"actor {asg}"));
        }

        return findings;
    }

    private static List<string> RulePathFiles() =>
        [.. AutomationSources().Where(f => Regex.IsMatch(Path.GetFileName(f), "engine|executor|action|runner|job|dispatch|evaluat", RegexOptions.IgnoreCase))];

    [Fact] // PLT-60-AC4 / K137 / spec 6.6: the rule execution path (engine, executor, actions, runner and AutomationJobs) passes no human user id into any call and sets no actor id other than SystemActor.Id
    public void PLT60_AC4_GivenRulePath_WhenScanned_ThenNoHumanUserIdPassed()
    {
        var files = RulePathFiles();

        Assert.NotEmpty(files); // detector control: red until the engine exists
        var findings = files.SelectMany(f => ScanHumanIds(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(findings.Count == 0, "human identity on a rule path: " + string.Join("; ", findings.Select(f => $"{f.File}:{f.Line} {f.What}")));
    }

    [Theory] // detector control: the scanner flags a creator id passed to a service, an owner id set as the actor, an enabler id copied by an initializer; it ignores the system actor and a creator id used inside a lambda
    [InlineData("class C { void M(R r, S s) { s.AssignAsync(r.CreatedBy); } }", 1)]
    [InlineData("class C { void M(ActorContext a, R r) { a.ActorId = r.OwnerUserId; } }", 1)]
    [InlineData("class C { object M(R r) => new Run { AssignedBy = r.EnabledBy }; }", 1)]
    [InlineData("class C { void M(S s, V v) { s.Notify(new N(v.EnabledByUserId!)); } }", 1)]
    [InlineData("class C { void M(ActorContext a) { a.ActorId = SystemActor.Id; a.ActorKind = ActorKind.Rule; } }", 0)]
    [InlineData("class C { void M(S s, R r) { s.Find(r.Id, x => x.CreatedBy == r.Id); var owner = r.OwnerUserId; } }", 0)]
    public void PLT60_AC4_GivenProbeSource_WhenScannedForHumanIds_ThenFlagged(string source, int expected)
    {
        Assert.Equal(expected, ScanHumanIds(source, "probe.cs").Count);
    }

    // ============================================================================ 5. no outside call (PLT-04, D27)

    private static readonly Regex Egress = new(@"\bHttpClient\b|\bIHttpClientFactory\b|\bWebRequest\b|\bHttpWebRequest\b|\bTcpClient\b|\bSocket\b|\bSmtpClient\b|\bwebhook", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [Fact] // PLT-04 / D27 / K135 / E21: Modules.Automation and its Contracts make no outside call and offer no webhook (comments excluded)
    public void PLT04_GivenAutomationModule_WhenScanned_ThenNoEgressAndNoWebhook()
    {
        var files = AutomationSources();

        Assert.NotEmpty(files); // detector control
        var hits = new List<string>();
        foreach (var f in files)
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f)).GetRoot();
            // code tokens only: comments are trivia and string literals (an error message naming the refused "webhook" kind) are not calls
            var code = string.Concat(root.DescendantTokens().Where(t => !t.IsKind(SyntaxKind.StringLiteralToken) && !t.IsKind(SyntaxKind.InterpolatedStringTextToken)).Select(t => t.Text + " "));
            foreach (Match m in Egress.Matches(code)) hits.Add($"{Path.GetRelativePath(Src, f)}: {m.Value}");
        }

        Assert.True(hits.Count == 0, "outside call or webhook in the Automation module: " + string.Join("; ", hits));
    }

    // ============================================================================ 6. rule data literals (K132)

    private static readonly (double Value, Regex Context)[] EngineLiterals =
    [
        (3, new Regex(@"depth|retry_?limit|retrylimit|max_?attempts|overdue_?days|overduedays", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (20, new Regex(@"tenant_?rate|tenantrate|tenant_?cap|tenantcap", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (10, new Regex(@"rule_?rate|rulerate|rule_?cap|rulecap", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (60, new Regex(@"backoff", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (400, new Regex(@"retention|runlog", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (7, new Regex(@"on_?hold|hold_?age|holdage", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (30, new Regex(@"repeat_?failure|repeatfailure", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (8, new Regex(@"downtime|threshold_?hours|thresholdhours", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    ];

    /// <summary>Numeric literals with a K132 value whose expression, assigned name, call, enclosing member or holding statement mentions that value's words (the R6a scanner's method, plus the enclosing member always).</summary>
    public static List<Finding> ScanEngineLiterals(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var findings = new List<Finding>();
        foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
        {
            var value = Convert.ToDouble(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
            var rules = EngineLiterals.Where(r => r.Value == value).Select(r => r.Context).ToList();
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
                _ => string.Empty,
            };
            text += " " + member; // the enclosing method or property name always counts (TimeSpan Backoff() => TimeSpan.FromSeconds(60))
            var holder = lit.Ancestors().FirstOrDefault(a => a is StatementSyntax or MemberDeclarationSyntax);
            if (holder is LocalDeclarationStatementSyntax or ExpressionStatementSyntax or FieldDeclarationSyntax) text += " " + holder.ToString();
            if (rules.Any(r => r.IsMatch(text))) findings.Add(new Finding(file, lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1, $"{lit.Token.Text} in '{(text.Length > 120 ? text[..120] : text)}'"));
        }

        return findings;
    }

    [Fact] // K132 / spec 5 / RuleGovernedLiteralTests family: no depth cap, rate cap, retry limit, backoff, run-log retention or synthetic threshold written in the Automation module or the job (read from automation.engine)
    public void K132_GivenAutomationModule_WhenScanned_ThenNoEngineRuleDataLiterals()
    {
        var files = AutomationSources();

        Assert.NotEmpty(files); // detector control
        var findings = files.SelectMany(f => ScanEngineLiterals(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(findings.Count == 0, "automation rule-data literals in code: " + string.Join("; ", findings.Select(f => $"{f.File}:{f.Line} {f.What}")));
    }

    [Theory] // detector control: the scanner flags the K132 values written in code and ignores unrelated numbers and rule reads
    [InlineData("class C { const int DepthCap = 3; }", 1)]
    [InlineData("class C { static readonly int TenantRatePerMinute = 20; }", 1)]
    [InlineData("class C { TimeSpan Backoff() => TimeSpan.FromSeconds(60); }", 1)]
    [InlineData("class C { int RunlogRetentionDays => 400; }", 1)]
    [InlineData("class C { bool Old(int ageDays) { var onHoldAgeDays = 7; return ageDays > onHoldAgeDays; } }", 1)]
    [InlineData("class C { void M() { var x = list.Take(3); var y = 60 * 60; var z = new int[8]; } }", 0)]
    [InlineData("class C { async Task M() { var cap = await rules.IntAsync(\"automation.engine\", \"depth_cap\"); } }", 0)]
    public void K132_GivenProbeSource_WhenScannedForEngineLiterals_ThenFlagged(string source, int expected)
    {
        Assert.Equal(expected, ScanEngineLiterals(source, "probe.cs").Count);
    }

    // ============================================================================ 7. seed (K132, spec 11)

    [Fact] // K132 (orchestrator default 2026-11-06, to confirm): system-seed.json automation.engine v1: depth_cap 3, tenant_rate_per_minute 20, rule_rate_per_minute 10, retry_limit 3, retry_backoff_seconds 60, runlog_retention_days 400, settable_fields [priority], overdue_days 3, on_hold_age_days 7, repeat_failure_days 30, downtime_threshold_hours 8
    public void K132_GivenSystemSeed_WhenRuleSetRead_ThenEngineVersion1Values()
    {
        using var doc = Seed();
        var set = doc.RootElement.GetProperty("rule_sets").EnumerateArray()
            .SingleOrDefault(s => s.GetProperty("name").GetString() == "automation.engine" && s.GetProperty("version").GetInt32() == 1);

        Assert.True(set.ValueKind == JsonValueKind.Object, "system-seed.json has rule set automation.engine version 1");
        Assert.Contains("to confirm", set.GetProperty("citation").GetString(), StringComparison.Ordinal);
        var values = set.GetProperty("values").EnumerateArray().ToDictionary(x => x.GetProperty("key").GetString()!, x => x, StringComparer.Ordinal);
        foreach (var (key, n) in new[] { ("depth_cap", 3), ("tenant_rate_per_minute", 20), ("rule_rate_per_minute", 10), ("retry_limit", 3), ("retry_backoff_seconds", 60),
                     ("runlog_retention_days", 400), ("overdue_days", 3), ("on_hold_age_days", 7), ("repeat_failure_days", 30), ("downtime_threshold_hours", 8) })
        {
            Assert.True(values.ContainsKey(key), $"automation.engine carries {key}");
            Assert.Equal(n, values[key].GetProperty("number").GetInt32());
        }

        Assert.Contains("priority", values["settable_fields"].GetRawText(), StringComparison.Ordinal);
    }

    [Fact] // spec 11 / K132: notification types automation_rule_notify, automation_throttle_alert, automation_run_failed, automation_engine_paused (in-app at least); record types automation_rule and automation_rule_version retained, automation_run and automation_run_action purge-supported (their app tables)
    public void K132_GivenSystemSeed_WhenRead_ThenNotificationTypesAndRecordTypes()
    {
        using var doc = Seed();
        var notices = doc.RootElement.GetProperty("notification_types").EnumerateArray().ToDictionary(n => n.GetProperty("code").GetString()!, n => n, StringComparer.Ordinal);
        foreach (var code in new[] { "automation_rule_notify", "automation_throttle_alert", "automation_run_failed", "automation_engine_paused" })
        {
            Assert.True(notices.ContainsKey(code), $"notification type {code} is seeded");
            Assert.Contains("in_app", notices[code].GetProperty("channels").EnumerateArray().Select(x => x.GetString()));
        }

        foreach (var (code, purge) in new[] { ("automation_rule", false), ("automation_rule_version", false), ("automation_run", true), ("automation_run_action", true) })
        {
            var rt = doc.RootElement.GetProperty("record_types").EnumerateArray().SingleOrDefault(r => r.GetProperty("code").GetString() == code);
            Assert.True(rt.ValueKind == JsonValueKind.Object, $"record type {code} is seeded");
            Assert.Equal("app." + code, rt.GetProperty("table").GetString());
            Assert.Equal(purge, rt.GetProperty("purge").GetBoolean());
        }
    }

    // ============================================================================ 8. four places and the job (PLT-59 AC4, K131)

    [Fact] // PLT-59-AC4 / spec 8 (RS roles): the automation area and its five verbs in the registry (AreaActions), the seed (permission_areas, area_actions), provisioning (AllAreas) and the upgrade path (UpgradeAreas), the SQL CHECK knows enable and administer; no baseline role but the Administrator (and the Auditor's view through every area) names the area
    public void PLT59_AC4_GivenBuild_WhenPermissionPlacesRead_ThenAutomationVerbsInAllFour()
    {
        string[] verbs = ["view", "create", "edit", "enable", "administer"];
        Assert.Equal(verbs, AreaActions.Of(Areas.Automation));

        using var doc = Seed();
        Assert.Contains("automation", doc.RootElement.GetProperty("permission_areas").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(verbs, doc.RootElement.GetProperty("area_actions").GetProperty("automation").EnumerateArray().Select(x => x.GetString()!));

        var provisioning = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Tenancy", "TenantProvisioning.cs"));
        var allAreas = Regex.Match(provisioning, @"IEnumerable<string> AllAreas\(\)\s*=>[^;]+;", RegexOptions.Singleline).Value;
        Assert.Contains("A.Automation", allAreas, StringComparison.Ordinal);
        var upgrade = Regex.Match(provisioning, @"UpgradeAreas\s*=[^;]+;", RegexOptions.Singleline).Value;
        Assert.Contains("A.Automation", upgrade, StringComparison.Ordinal);
        var otherRoles = Regex.Match(provisioning, @"\[BaselineRoles\.Planner\].*?\[BaselineRoles\.Auditor\]", RegexOptions.Singleline).Value;
        Assert.NotEmpty(otherRoles); // detector control
        Assert.DoesNotContain("A.Automation", otherRoles, StringComparison.Ordinal);

        var sql = string.Concat(Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "*.sql").Select(File.ReadAllText));
        Assert.Matches(@"permission_action_check[^;]*'enable'", sql);
    }

    [Fact] // K131: Hosting AutomationJobs (RunInScopeAsync, RunForOrganizationAsync) is called in the per-org loop of OrganizationJobs after the PM sweep and the reminder jobs
    public void K131_GivenOrganizationJobs_WhenRead_ThenAutomationJobsAfterSweepAndReminders()
    {
        Assert.True(File.Exists(JobFile), "Wrenchwell.Hosting/AutomationJobs.cs exists (K131)");
        var job = File.ReadAllText(JobFile);
        Assert.Contains("RunForOrganizationAsync", job, StringComparison.Ordinal);
        Assert.Contains("RunInScopeAsync", job, StringComparison.Ordinal);

        var loop = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Hosting", "OrganizationJobs.cs"));
        var automation = loop.IndexOf("AutomationJobs.RunInScopeAsync", StringComparison.Ordinal);
        Assert.True(automation > 0, "OrganizationJobs calls AutomationJobs.RunInScopeAsync");
        Assert.True(automation > loop.IndexOf("PmGenerationJobs.RunInScopeAsync", StringComparison.Ordinal), "after the PM sweep");
        Assert.True(automation > loop.IndexOf("ReminderJobs.RunInScopeAsync", StringComparison.Ordinal), "after the reminder jobs");
    }

    // ============================================================================ 9. tenant export and import (K143, PLT-61 AC4)

    [Fact] // K143 / PLT-61-AC4: the complete tenant export (schema-driven, every org_id table) does not exclude the automation tables, and the tenant import (Tools TenantImport) brings rules in DISABLED
    public void K143_GivenTenantExportAndImport_WhenRead_ThenRulesIncludedAndImportedDisabled()
    {
        foreach (var t in new[] { "app.automation_rule", "app.automation_rule_version", "app.automation_run", "app.automation_run_action" })
            Assert.False(ExportExclusions.Excludes(t), $"{t} is part of the complete export");

        var import = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Tools", "TenantImport.cs"));
        Assert.Contains("automation_rule", import, StringComparison.Ordinal);
        Assert.Matches(@"automation_rule[\s\S]{0,400}disabled|disabled[\s\S]{0,400}automation_rule", import);
    }
}
