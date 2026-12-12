using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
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
/// Run 4 round R2 structural checks (PM core; Functional Spec Preventive Maintenance v1 sections 2.3, 8, 9, 11; fork K14; Developer's R2 brief).
/// 1. Every R2 route exists once, is not public and carries its contract permission (Requires scheduling.action); the withdraw route (the
///    proposer only) needs an access marker, its verb is not fixed by the contract.
/// 2. No DELETE route under /api/v1/scheduling (lifecycle by state, spec 2.3).
/// 3. SchedulingEvents holds exactly the stage3 registry names (pmschedule 9, pmtrigger 3, pminstance 5, pmcycle 4), each module.entity.transition,
///    and those literals appear only in SchedulingEvents across backend/src (detector control: exactly one owner).
/// 4. Module boundaries: Modules.Scheduling references only SharedKernel, Data and .Contracts projects; Scheduling.Contracts only SharedKernel and
///    .Contracts (ModuleReferenceTests itself unchanged).
/// 5. Rule data: no numeric literal lead time 14 or grace 3 in Modules.Scheduling (a scanner with its own detector control), and the rule set
///    scheduling.pm carries lead_time_default_days 14, regulated_floating_allowed false, max_interval_count 3650 in system-seed.json.
/// Red until the round exists.
/// </summary>
public sealed class Run4RoundR2Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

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

    // ============================================================================ 1. routes and permissions

    public static TheoryData<string, string, string?, string?> Routes => new()
    {
        // method, pattern, area, action (null = any access marker)
        { "GET", P + "$", Areas.Scheduling, Actions.View },
        { "POST", P + "$", Areas.Scheduling, Actions.Create },
        { "GET", P + Param + "$", Areas.Scheduling, Actions.View },
        { "PUT", P + Param + "$", Areas.Scheduling, Actions.Edit },
        { "POST", P + Param + "/activate$", Areas.Scheduling, Actions.Edit },
        { "POST", P + Param + "/proposals$", Areas.Scheduling, Actions.Edit },
        { "GET", P + "/proposals$", Areas.Scheduling, Actions.View },
        { "GET", P + "/proposals" + Param + "$", Areas.Scheduling, Actions.View },
        { "POST", P + "/proposals" + Param + "/decide$", Areas.Scheduling, Actions.Approve },
        { "POST", P + "/proposals" + Param + "/withdraw$", null, null },
        { "POST", P + Param + "/suspend$", Areas.Scheduling, Actions.Suspend },
        { "POST", P + Param + "/resume$", Areas.Scheduling, Actions.Suspend },
        { "GET", P + Param + "/retire-check$", Areas.Scheduling, Actions.Administer },
        { "POST", P + Param + "/retire$", Areas.Scheduling, Actions.Administer },
        { "POST", P + "/preview$", Areas.Scheduling, Actions.View },
        { "GET", "^/api/v1/scheduling/assets" + Param + "/pm$", Areas.Scheduling, Actions.View },
    };

    [Theory] // PMS-01/02/03/07/09/13/14/15 route contract (spec 9 action-to-permission): each R2 route exists once, is not public and carries its permission
    [MemberData(nameof(Routes))]
    public async Task R2_GivenApiHost_WhenRouteEnumerated_ThenExistsOnceWithContractPermission(string method, string pattern, string? area, string? action)
    {
        var endpoints = await EndpointsAsync();

        var e = endpoints.Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();

        Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count}: {string.Join(", ", e.Select(Raw))})");
        Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
        Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        if (area is null) return;
        var perm = e[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(perm is not null, $"{method} {pattern} carries Requires({area}, {action})");
        Assert.Equal(area, perm!.Area);
        Assert.Equal(action, perm.Action);
    }

    [Fact] // spec 9 / K14: every verb used by a /api/v1/scheduling route's Requires exists in AreaActions.Of(scheduling)
    public async Task R2_GivenSchedulingRoutes_WhenPermissionsRead_ThenEveryVerbExistsInTheArea()
    {
        var endpoints = await EndpointsAsync();

        var perms = endpoints.Where(x => Regex.IsMatch(Raw(x), @"^/api/v1/scheduling/(pm|assets)"))
            .Select(x => x.Metadata.GetMetadata<RequirePermissionAttribute>()).Where(p => p is not null).Select(p => p!).ToList();

        Assert.NotEmpty(perms); // detector control
        var verbs = AreaActions.Of(Areas.Scheduling);
        Assert.All(perms, p => Assert.Equal(Areas.Scheduling, p.Area));
        Assert.All(perms, p => Assert.Contains(p.Action, verbs));
    }

    // ============================================================================ 2. no DELETE

    [Fact] // spec 2.3 "No delete anywhere": no DELETE route under /api/v1/scheduling (detector control: the scan sees the PM routes)
    public async Task R2_GivenApiHost_WhenRoutesEnumerated_ThenNoDeleteUnderScheduling()
    {
        var endpoints = await EndpointsAsync();

        var deletes = endpoints.Where(x => Is(x, "DELETE") && Regex.IsMatch(Raw(x), @"^/api/v1/scheduling(/|$)")).Select(Raw).ToList();

        Assert.True(deletes.Count == 0, "DELETE routes: " + string.Join(", ", deletes));
        Assert.Contains(endpoints, x => Is(x, "GET") && Regex.IsMatch(Raw(x), P + "$"));
    }

    // ============================================================================ 3. audit names (stage3 registry)

    private static readonly string[] Registry =
    [
        "scheduling.pmschedule.created", "scheduling.pmschedule.edited", "scheduling.pmschedule.activated", "scheduling.pmschedule.suspended",
        "scheduling.pmschedule.resumed", "scheduling.pmschedule.retired", "scheduling.pmschedule.version_proposed", "scheduling.pmschedule.version_approved",
        "scheduling.pmschedule.version_rejected",
        "scheduling.pmtrigger.added", "scheduling.pmtrigger.edited", "scheduling.pmtrigger.removed",
        "scheduling.pminstance.created", "scheduling.pminstance.rebased", "scheduling.pminstance.skipped", "scheduling.pminstance.completed", "scheduling.pminstance.missed",
        "scheduling.pmcycle.generated", "scheduling.pmcycle.consolidated", "scheduling.pmcycle.suppressed", "scheduling.pmcycle.missed",
        "scheduling.reminder.sent", // R3 (disclosed edit of a Run 4 test): Addendum A7 adds the reminder digest event to SchedulingEvents
        "scheduling.export.created", // R4 (disclosed edit of a Run 4 test): spec 8 / Addendum A2 CSV export event
        "scheduling.inspection.due", "scheduling.inspection.scheduled", "scheduling.inspection.performed", "scheduling.inspection.passed", "scheduling.inspection.failed", "scheduling.inspection.sealed", "scheduling.inspection.reminded", "scheduling.inspection.expired", // R5 (disclosed edit of a Run 4 test): Inspections spec 8
        "scheduling.schedulechange.moved", "scheduling.schedulechange.refused", "scheduling.schedulefreeze.frozen", "scheduling.schedulefreeze.thawed", "scheduling.schedulefreeze.breakin", "scheduling.availability.created", "scheduling.availability.edited", "scheduling.availability.removed", // R6a (disclosed edit of a Run 4 test): Planning spec 10
        "scheduling.pminstance.retire_converted", "scheduling.pminstance.skip_requested", "scheduling.pminstance.skip_rejected", "scheduling.schedulefreeze.elapsed", // CO-R7-16 (disclosed edit): RC/CR-3 dedicated names, A15 elapsed week
    ];

    private static Dictionary<string, string> ConstStrings(Type t) =>
        t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);

    [Fact] // spec 8 / K14: SchedulingEvents holds exactly the 21 registry names (pmschedule 9, pmtrigger 3, pminstance 5, pmcycle 4), each three-segment module.entity.transition; All lists the same set
    public void R2_GivenSchedulingEvents_WhenRead_ThenExactlyTheRegistryNames()
    {
        var values = ConstStrings(typeof(SchedulingEvents)).Values.ToList();

        Assert.Equal(Registry.Order(StringComparer.Ordinal).ToArray(), values.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(Registry.Order(StringComparer.Ordinal).ToArray(), SchedulingEvents.All.Order(StringComparer.Ordinal).ToArray());
        Assert.All(values, v => Assert.Matches(@"^[a-z]+\.[a-z_]+\.[a-z_]+$", v));
        Assert.Equal(9, values.Count(v => v.StartsWith("scheduling.pmschedule.", StringComparison.Ordinal)));
        Assert.Equal(3, values.Count(v => v.StartsWith("scheduling.pmtrigger.", StringComparison.Ordinal)));
        Assert.Equal(8, values.Count(v => v.StartsWith("scheduling.pminstance.", StringComparison.Ordinal))); // CO-R7-16 (disclosed edit): + retire_converted, skip_requested, skip_rejected
        Assert.Equal(4, values.Count(v => v.StartsWith("scheduling.pmcycle.", StringComparison.Ordinal)));
    }

    private static List<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase) || s.Equals("obj", StringComparison.OrdinalIgnoreCase))).ToList();

    [Fact] // K14 (Run 3 had 23 mismatched literals): the scheduling.pm* registry strings appear as literals only in the SchedulingEvents class, nowhere else in backend/src
    public void R2_GivenBackendSource_WhenScanned_ThenRegistryLiteralsOnlyInSchedulingEvents()
    {
        var owners = new List<string>();
        var strays = new List<string>();
        foreach (var file in SourceFiles(Src))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file).GetRoot();
            var hits = root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.StringLiteralExpression))
                .Where(l => Registry.Contains(l.Token.ValueText, StringComparer.Ordinal)).ToList();
            foreach (var hit in hits)
            {
                var owner = hit.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;
                if (owner == "SchedulingEvents") owners.Add(file);
                else strays.Add($"{Path.GetRelativePath(Src, file)}:{hit.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {hit.Token.ValueText}");
            }
        }

        Assert.True(owners.Distinct().Count() == 1, $"the names are declared in one SchedulingEvents class ({owners.Distinct().Count()} files)"); // detector control
        Assert.Equal(Registry.Length, owners.Count);
        Assert.True(strays.Count == 0, "registry literals outside SchedulingEvents (use the constants): " + string.Join("; ", strays));
    }

    // ============================================================================ 4. module boundaries

    private static string[] ProjectRefs(string project) =>
        XDocument.Parse(File.ReadAllText(Path.Combine(Src, project, project + ".csproj"))).Descendants("ProjectReference")
            .Select(r => Path.GetFileNameWithoutExtension(((string?)r.Attribute("Include") ?? string.Empty).Replace('\\', '/'))).ToArray();

    [Fact] // D2 / O10: Modules.Scheduling references only SharedKernel, Data and .Contracts projects (it reaches Work only through Work.Contracts, never Modules.Work, a host or another module's implementation)
    public void R2_GivenSchedulingModule_WhenReferencesRead_ThenOnlyKernelDataAndContracts()
    {
        var refs = ProjectRefs("Wrenchwell.Modules.Scheduling");

        Assert.Contains("Wrenchwell.Modules.Scheduling.Contracts", refs); // detector control
        var bad = refs.Where(r => r is not ("Wrenchwell.SharedKernel" or "Wrenchwell.Data") && !(r.StartsWith("Wrenchwell.Modules.", StringComparison.Ordinal) && r.EndsWith(".Contracts", StringComparison.Ordinal))).ToList();
        Assert.True(bad.Count == 0, "forbidden references: " + string.Join(", ", bad));
        Assert.Empty(ModuleReferenceTests.Violations("Wrenchwell.Modules.Scheduling", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Scheduling", "Wrenchwell.Modules.Scheduling.csproj"))));
    }

    [Fact] // O10: Scheduling.Contracts references only SharedKernel and other .Contracts projects (never Data or an implementation)
    public void R2_GivenSchedulingContracts_WhenReferencesRead_ThenOnlyKernelAndContracts()
    {
        var refs = ProjectRefs("Wrenchwell.Modules.Scheduling.Contracts");

        Assert.Contains("Wrenchwell.SharedKernel", refs); // detector control
        Assert.Empty(ModuleReferenceTests.Violations("Wrenchwell.Modules.Scheduling.Contracts", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Scheduling.Contracts", "Wrenchwell.Modules.Scheduling.Contracts.csproj"))));
        Assert.DoesNotContain("Wrenchwell.Data", refs);
    }

    // ============================================================================ 5. rule data, no literals

    public sealed record LiteralFinding(string File, int Line, string Literal, string Context);

    /// <summary>Numeric literals 14 or 3 whose top-level expression, assigned name, call or returning member mentions a lead time or a grace period.</summary>
    public static List<LiteralFinding> ScanLeadGraceLiterals(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var findings = new List<LiteralFinding>();
        foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
        {
            var value = Convert.ToDouble(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
            if (value is not (14d or 3d)) continue;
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
                    EnumMemberDeclarationSyntax em => em.Identifier.ValueText,
                    _ => string.Empty,
                },
                ArgumentSyntax arg => " " + (arg.NameColon?.ToString() ?? string.Empty) + " " + (arg.Parent?.Parent?.ToString() ?? string.Empty),
                ArrowExpressionClauseSyntax or ReturnStatementSyntax => " " + member,
                _ => string.Empty,
            };
            if (Regex.IsMatch(text, "lead|grace", RegexOptions.IgnoreCase))
                findings.Add(new LiteralFinding(file, lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1, lit.Token.Text, text.Length > 120 ? text[..120] : text));
        }

        return findings;
    }

    [Fact] // spec 11 / RuleGovernedLiteralTests family: no numeric literal lead time 14 or grace 3 in Modules.Scheduling (read from rule set scheduling.pm instead)
    public void R2_GivenSchedulingModule_WhenScanned_ThenNoLeadTimeOrGraceLiterals()
    {
        var root = Path.Combine(Src, "Wrenchwell.Modules.Scheduling");
        var files = SourceFiles(root);

        Assert.NotEmpty(files); // detector control: the module has source
        var findings = files.SelectMany(f => ScanLeadGraceLiterals(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(findings.Count == 0, "rule-data literals in code: " + string.Join("; ", findings.Select(f => $"{f.File}:{f.Line} {f.Literal} in '{f.Context}'")));
    }

    [Theory] // detector control: the scanner flags a lead time default 14 and a grace 3 written in code, and ignores an unrelated 3 or 14
    [InlineData("class C { int M(int? x) => x ?? 14; void N(Req r) { r.LeadTimeDays = r.LeadTimeDays ?? 14; } }", 1)]
    [InlineData("class C { const int GraceDaysNonRegulated = 3; }", 1)]
    [InlineData("class C { int Lead(int days) => days; int M() => Lead(14); }", 1)]
    [InlineData("class C { int DefaultLeadDays() { return 14; } }", 1)]
    [InlineData("class C { void M() { for (var i = 0; i < 3; i++) { } var w = new int[14]; } }", 0)]
    [InlineData("class C { void M(Pm p) { if (p.Items.Count > 3) { p.LeadTimeDays = rules.LeadTime; } } }", 0)]
    public void R2_GivenProbeSource_WhenScanned_ThenLeadGraceLiteralsFlagged(string source, int expected)
    {
        Assert.Equal(expected, ScanLeadGraceLiterals(source, "probe.cs").Count);
    }

    [Fact] // spec 11 rule data (orchestrator default, to confirm): system-seed.json rule set scheduling.pm carries lead_time_default_days 14, regulated_floating_allowed false, max_interval_count 3650
    public void R2_GivenSystemSeed_WhenRuleSetRead_ThenSchedulingPmValues()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

        // R3 (M048, disclosed edit): scheduling.pm now has version 2 carrying the version 1 keys; the highest version is the one in force
        var set = doc.RootElement.GetProperty("rule_sets").EnumerateArray().Where(s => s.GetProperty("name").GetString() == PmRuleKeys.RuleSet)
            .MaxBy(s => s.GetProperty("version").GetInt32());
        var values = set.GetProperty("values").EnumerateArray().ToDictionary(v => v.GetProperty("key").GetString()!, v => v, StringComparer.Ordinal);

        Assert.Equal(14, values[PmRuleKeys.LeadTimeDefaultDays].GetProperty("number").GetInt32());
        Assert.False(values[PmRuleKeys.RegulatedFloatingAllowed].GetProperty("bool").GetBoolean());
        Assert.Equal(3650, values[PmRuleKeys.MaxIntervalCount].GetProperty("number").GetInt32());
    }
}
