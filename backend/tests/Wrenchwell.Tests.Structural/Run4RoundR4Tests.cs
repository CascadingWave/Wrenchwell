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
/// Run 4 round R4 structural checks (meters, events, parts, CSV; Functional Spec PM v1 sections 5.2, 5.3, 7.10-7.12, 8, 11, 12; forks
/// K49, K51, K53, K57-K61, K63).
/// 1. Every R4 route exists once, is not public and carries its contract permission (Requires scheduling.action).
/// 2. SchedulingEvents = the R3 names plus exactly scheduling.export.created (spec 8, Addendum A2), listed in All, declared only there.
/// 3. The condition-trigger seam IPmConditionTrigger has NO implementation anywhere in backend/src (PMS-05 AC5; detector controls).
/// 4. The parts port: Hosting registers exactly one IPmPartsEvents, a singleton NoPmPartsEvents that does nothing (spec 12).
/// 5. Rule data: no numeric literal for the R4 rule keys (max attempts 5, repeat hours 24, digest hour 7, usage readings 10, import max rows
///    5000) in Modules.Scheduling (scanner with detector controls); system-seed.json scheduling.pm version 3 carries them with every
///    version-2 value kept, versions 1 and 2 kept.
/// 6. Boundaries: the port, the seam and the event allow-list live in Scheduling.Contracts; Modules.Scheduling references only kernel, data
///    and .Contracts projects (no Meters, Imports or Work implementation); every allow-listed audit name is a name declared by its owning
///    module (it exists today; K59).
/// Red until the round exists.
/// </summary>
public sealed class Run4RoundR4Tests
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

    public sealed record Finding(string File, int Line, string What);

    // ============================================================================ 1. routes and permissions

    public static TheoryData<string, string, string, string> Routes => new()
    {
        { "POST", P + "/cycles" + Param + "/skip-group$", Areas.Scheduling, Actions.Edit },
        { "GET", P + Param + "/meter-forecast$", Areas.Scheduling, Actions.View },
        { "GET", P + "/parts-forecast$", Areas.Scheduling, Actions.View },
        { "GET", P + "/export$", Areas.Scheduling, Actions.Export },
        { "POST", P + "/import/preview$", Areas.Scheduling, Actions.Create },
        { "POST", P + "/import" + Param + "/commit$", Areas.Scheduling, Actions.Create },
        { "GET", P + "/import/template$", Areas.Scheduling, Actions.View },
    };

    [Theory] // K53 / K58 / K60 / K61 / K63 route contract (spec 9 action-to-permission): each R4 route exists once, is not public and carries its permission
    [MemberData(nameof(Routes))]
    public async Task R4_GivenApiHost_WhenRouteEnumerated_ThenExistsOnceWithContractPermission(string method, string pattern, string area, string action)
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

    // ============================================================================ 2. audit names

    private static readonly string[] R3Names =
    [
        "scheduling.pmschedule.created", "scheduling.pmschedule.edited", "scheduling.pmschedule.activated", "scheduling.pmschedule.suspended",
        "scheduling.pmschedule.resumed", "scheduling.pmschedule.retired", "scheduling.pmschedule.version_proposed", "scheduling.pmschedule.version_approved",
        "scheduling.pmschedule.version_rejected",
        "scheduling.pmtrigger.added", "scheduling.pmtrigger.edited", "scheduling.pmtrigger.removed",
        "scheduling.pminstance.created", "scheduling.pminstance.rebased", "scheduling.pminstance.skipped", "scheduling.pminstance.completed", "scheduling.pminstance.missed",
        "scheduling.pmcycle.generated", "scheduling.pmcycle.consolidated", "scheduling.pmcycle.suppressed", "scheduling.pmcycle.missed",
        "scheduling.reminder.sent",
        "scheduling.pminstance.retire_converted", "scheduling.pminstance.skip_requested", "scheduling.pminstance.skip_rejected", "scheduling.schedulefreeze.elapsed", // CO-R7-16 (disclosed edit): RC/CR-3 dedicated names, A15 elapsed week
    ];

    private const string ExportCreated = "scheduling.export.created";

    [Fact] // spec 8 / A2 / K61: SchedulingEvents = the 22 R3 names plus exactly scheduling.export.created (23); All lists the same set; each module.entity.transition
    public void R4_GivenSchedulingEvents_WhenRead_ThenR3NamesPlusExportCreatedOnly()
    {
        var values = typeof(SchedulingEvents).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!).ToList();
        var expected = R3Names.Append(ExportCreated).Concat(["scheduling.inspection.due", "scheduling.inspection.scheduled", "scheduling.inspection.performed", "scheduling.inspection.passed", "scheduling.inspection.failed", "scheduling.inspection.sealed", "scheduling.inspection.reminded", "scheduling.inspection.expired", "scheduling.schedulechange.moved", "scheduling.schedulechange.refused", "scheduling.schedulefreeze.frozen", "scheduling.schedulefreeze.thawed", "scheduling.schedulefreeze.breakin", "scheduling.availability.created", "scheduling.availability.edited", "scheduling.availability.removed"]).Order(StringComparer.Ordinal).ToArray(); // R5 disclosed edit: Inspections spec 8 (K80)

        Assert.Equal(expected, values.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(expected, SchedulingEvents.All.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(ExportCreated, SchedulingEvents.ExportCreated);
        Assert.All(values, v => Assert.Matches(@"^[a-z]+\.[a-z_]+\.[a-z_]+$", v));
    }

    [Fact] // K14: the literal scheduling.export.created appears only in SchedulingEvents across backend/src (the export uses the constant)
    public void R4_GivenBackendSource_WhenScanned_ThenExportCreatedLiteralOnlyInSchedulingEvents()
    {
        var owners = new List<string>();
        var strays = new List<string>();
        foreach (var file in SourceFiles(Src))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file).GetRoot();
            foreach (var hit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.StringLiteralExpression) && l.Token.ValueText == ExportCreated))
            {
                if (hit.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText == "SchedulingEvents") owners.Add(file);
                else strays.Add($"{Path.GetRelativePath(Src, file)}:{hit.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");
            }
        }

        Assert.Single(owners); // detector control
        Assert.True(strays.Count == 0, "scheduling.export.created written as a literal outside SchedulingEvents: " + string.Join("; ", strays));
    }

    // ============================================================================ 3. the condition seam has no implementation

    /// <summary>Type declarations (class, record, struct) whose base list names IPmConditionTrigger (simple or qualified).</summary>
    public static List<Finding> ScanConditionImplementations(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        return root.DescendantNodes().OfType<TypeDeclarationSyntax>()
            .Where(t => t is not InterfaceDeclarationSyntax && t.BaseList is not null
                        && t.BaseList.Types.Any(b => b.Type.ToString().Split('.').Last().Split('<')[0] == nameof(IPmConditionTrigger)))
            .Select(t => new Finding(file, t.GetLocation().GetLineSpan().StartLinePosition.Line + 1, t.Identifier.ValueText))
            .ToList();
    }

    [Fact] // PMS-05-AC5 / K59 / Addendum D8: the IPmConditionTrigger seam exists in Scheduling.Contracts and NOTHING in backend/src implements it (no condition evaluator in Run 4)
    public void R4_GivenBackendSource_WhenScanned_ThenNoConditionTriggerImplementation()
    {
        Assert.True(typeof(IPmConditionTrigger).IsInterface);
        Assert.Equal("Wrenchwell.Modules.Scheduling.Contracts", typeof(IPmConditionTrigger).Assembly.GetName().Name);

        var findings = SourceFiles(Src).SelectMany(f => ScanConditionImplementations(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();

        Assert.True(findings.Count == 0, "IPmConditionTrigger implemented: " + string.Join("; ", findings.Select(f => $"{f.File}:{f.Line} {f.What}")));
    }

    [Theory] // detector control for the seam scanner
    [InlineData("class C : IPmConditionTrigger { }", 1)]
    [InlineData("sealed record R(int X) : Wrenchwell.Modules.Scheduling.Contracts.IPmConditionTrigger;", 1)]
    [InlineData("class C : Base, IDisposable, IPmConditionTrigger { }", 1)]
    [InlineData("interface IMore : IPmConditionTrigger { }", 0)]
    [InlineData("class C { IPmConditionTrigger? seam; }", 0)]
    public void R4_GivenProbeSource_WhenScannedForConditionImplementations_ThenFlagged(string source, int expected)
    {
        Assert.Equal(expected, ScanConditionImplementations(source, "probe.cs").Count);
    }

    // ============================================================================ 4. the parts port

    // Run 5 R2 disclosed edit (K205; Addendum section 1, D18, O9): the inventory adapter replaces the no-op, so this test now asserts exactly
    // ONE registration that is NOT NoPmPartsEvents (scoped: it runs in the PM caller's unit of work). The no-op class stays in Hosting.
    [Fact] // spec 12 / K51 -> Run 5 D18: the API host resolves exactly one IPmPartsEvents, the inventory adapter, never the no-op
    public async Task R4_GivenApiHost_WhenPartsPortResolved_ThenOneNoOpSingleton()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();

        using var s1 = factory.Services.CreateScope();
        var all = s1.ServiceProvider.GetServices<IPmPartsEvents>().ToList();
        Assert.Single(all);
        Assert.Equal("InventoryPmPartsEvents", all[0].GetType().Name);
        Assert.NotEqual("NoPmPartsEvents", all[0].GetType().Name);
        await Task.CompletedTask;
    }

    // ============================================================================ 5. rule data

    private static readonly double[] R4RuleValues = [5, 7, 10, 24, 5000];

    private static readonly Regex R4RuleContext = new(@"attempt|repeat|escalat|digest|usage|readings|maxrows|max_rows|importmax|import_max|rowlimit|row_limit",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Numeric literals with an R4 rule value (5, 7, 10, 24, 5000) whose top-level expression, assigned name, call, returning member or holding
    /// statement mentions attempts, repeats or escalation, the digest, usage or readings, or import row limits (the R3 scanner's method).
    /// </summary>
    public static List<Finding> ScanR4RuleLiterals(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var findings = new List<Finding>();
        foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
        {
            var value = Convert.ToDouble(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
            if (!R4RuleValues.Contains(value)) continue;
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
            if (R4RuleContext.IsMatch(text))
                findings.Add(new Finding(file, lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1, $"{lit.Token.Text} in '{(text.Length > 120 ? text[..120] : text)}'"));
        }

        return findings;
    }

    [Fact] // spec 11 / K49 / RuleGovernedLiteralTests family: no numeric literal reminder max attempts, escalation repeat hours, digest hour, usage-rate readings or import max rows in Modules.Scheduling (read from rule set scheduling.pm)
    public void R4_GivenSchedulingModule_WhenScanned_ThenNoR4RuleDataLiterals()
    {
        var files = SourceFiles(SchedulingModule);

        Assert.NotEmpty(files); // detector control
        var findings = files.SelectMany(f => ScanR4RuleLiterals(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(findings.Count == 0, "R4 rule-data literals in code: " + string.Join("; ", findings.Select(f => $"{f.File}:{f.Line} {f.What}")));
    }

    [Theory] // detector control: the scanner flags R4 rule values written in code and ignores unrelated numbers
    [InlineData("class C { const int ReminderMaxAttempts = 5; }", 1)]
    [InlineData("class C { void M() { var repeatAfter = TimeSpan.FromHours(24); } }", 1)]
    [InlineData("class C { bool Due(int hour, bool digest) => digest && hour >= 7; }", 1)]
    [InlineData("class C { void M(List<decimal> readings) { var last = readings.TakeLast(10); } }", 1)]
    [InlineData("class C { int ImportMaxRows => 5000; }", 1)]
    [InlineData("class C { void M(List<int> items) { var page = items.Take(10); for (var i = 0; i < 5; i++) { } var x = 24; } }", 0)]
    [InlineData("class C { async Task M() { var max = await rules.IntAsync(PmRuleKeys.RuleSet, PmRuleKeys.ReminderMaxAttempts); } }", 0)]
    public void R4_GivenProbeSource_WhenScannedForR4RuleLiterals_ThenFlagged(string source, int expected)
    {
        Assert.Equal(expected, ScanR4RuleLiterals(source, "probe.cs").Count);
    }

    private static JsonElement[] RuleSets(JsonDocument doc, string name) =>
        doc.RootElement.GetProperty("rule_sets").EnumerateArray().Where(s => s.GetProperty("name").GetString() == name).ToArray();

    private static Dictionary<string, JsonElement> Values(JsonElement set) =>
        set.GetProperty("values").EnumerateArray().ToDictionary(v => v.GetProperty("key").GetString()!, v => v, StringComparer.Ordinal);

    [Fact] // spec 11 / K49 (orchestrator default 2026-11-05, to confirm): scheduling.pm version 3 carries reminder max attempts 5, escalation repeat 24 hours, digest hour 7, usage-rate readings 10, import max rows 5000 and every version-2 value unchanged; versions 1 (3 values) and 2 (11 values) are kept
    public void R4_GivenSystemSeed_WhenRuleSetRead_ThenSchedulingPmVersion3Values()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var sets = RuleSets(doc, PmRuleKeys.RuleSet);

        Assert.Equal(3, Values(sets.Single(s => s.GetProperty("version").GetInt32() == 1)).Count);
        var v2 = Values(sets.Single(s => s.GetProperty("version").GetInt32() == 2));
        Assert.Equal(11, v2.Count);
        var v3Set = sets.Single(s => s.GetProperty("version").GetInt32() == 3);
        Assert.Contains("to confirm", v3Set.GetProperty("citation").GetString(), StringComparison.Ordinal);
        var v3 = Values(v3Set);
        int N(string key) => v3[key].GetProperty("number").GetInt32();
        Assert.Equal(5, N(PmRuleKeys.ReminderMaxAttempts));
        Assert.Equal(24, N(PmRuleKeys.EscalationRepeatHours));
        Assert.Equal(7, N(PmRuleKeys.DigestHourLocal));
        Assert.Equal(10, N(PmRuleKeys.UsageRateReadings));
        Assert.Equal(5000, N(PmRuleKeys.ImportMaxRows));
        foreach (var (key, value) in v2)
        {
            Assert.True(v3.ContainsKey(key), $"version 3 keeps {key}");
            Assert.True(JsonElement.DeepEquals(value, v3[key]), $"version 3 keeps {key} unchanged: v2 {value} / v3 {v3[key]}");
        }
    }

    // ============================================================================ 6. boundaries

    private static string[] ProjectRefs(string project) =>
        XDocument.Parse(File.ReadAllText(Path.Combine(Src, project, project + ".csproj"))).Descendants("ProjectReference")
            .Select(r => Path.GetFileNameWithoutExtension(((string?)r.Attribute("Include") ?? string.Empty).Replace('\\', '/'))).ToArray();

    [Fact] // spec 12 / K51 / K59: the parts port, the condition seam and the event allow-list are declared in Scheduling.Contracts only (one declaration each in backend/src); Modules.Scheduling references only SharedKernel, Data and .Contracts projects (meters, imports and work orders through their contracts)
    public void R4_GivenPortsAndModule_WhenRead_ThenContractsOnlyAndNoImplementationReferences()
    {
        foreach (var t in new[] { typeof(IPmPartsEvents), typeof(IPmConditionTrigger), typeof(PmEventCodes) })
            Assert.Equal("Wrenchwell.Modules.Scheduling.Contracts", t.Assembly.GetName().Name);

        var declarations = new Dictionary<string, List<string>>(StringComparer.Ordinal) { ["IPmPartsEvents"] = [], ["IPmConditionTrigger"] = [], ["PmEventCodes"] = [] };
        foreach (var file in SourceFiles(Src))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file).GetRoot();
            foreach (var d in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Where(d => declarations.ContainsKey(d.Identifier.ValueText)))
                declarations[d.Identifier.ValueText].Add(Path.GetRelativePath(Src, file));
        }

        foreach (var (name, files) in declarations)
        {
            var only = Assert.Single(files);
            Assert.StartsWith("Wrenchwell.Modules.Scheduling.Contracts", only, StringComparison.Ordinal);
            Assert.True(name.Length > 0);
        }

        var refs = ProjectRefs("Wrenchwell.Modules.Scheduling");
        Assert.Contains("Wrenchwell.Modules.Scheduling.Contracts", refs); // detector control
        var bad = refs.Where(r => r is not ("Wrenchwell.SharedKernel" or "Wrenchwell.Data") && !(r.StartsWith("Wrenchwell.Modules.", StringComparison.Ordinal) && r.EndsWith(".Contracts", StringComparison.Ordinal))).ToList();
        Assert.True(bad.Count == 0, "forbidden references: " + string.Join(", ", bad));
    }

    [Fact] // K59 "use only names that exist in the audit registry today": every audit name of PmEventCodes.AuditEventOf is written as a literal by its owning module somewhere in backend/src outside Scheduling.Contracts; the allow-list has no admin-defined entry (exactly the four codes)
    public void R4_GivenEventAllowList_WhenRead_ThenEveryAuditNameExistsInItsOwningModule()
    {
        // R5 disclosed edit (K84): inspection_failed joins the allow-list now that scheduling.inspection.failed exists (declared in SchedulingEvents)
        Assert.Equal(new[] { PmEventCodes.AssetStatusChanged, PmEventCodes.ChecklistStepFailed, PmEventCodes.RequestConverted, PmEventCodes.WorkOrderCompleted, PmEventCodes.InspectionFailed,
            PmEventCodes.AssetCheckedOut, PmEventCodes.CalculationEvent /* Run 9 R1b (disclosed amendment, register K577): PEN-11 and AM-03 add two codes */,
            /* Run 12 R3 (disclosed amendment, F509: three event codes added) */ PmEventCodes.DocumentRevisionApproved, PmEventCodes.WorkOrderPinned, PmEventCodes.LockoutRecordOpened,
            /* Run 12 R4 (disclosed amendment, QA17 owed: three event codes added, spec R4 section 2) */ PmEventCodes.AssetCreated, PmEventCodes.AssetAltered, PmEventCodes.PackRecordCreated,
            /* Developer fix after green run 1: Run 13 R3 adds pack_record_signed (spec R3 4, Run13RoundR3Tests PEN07; disclosed amendment, the R12 pattern) */ PmEventCodes.PackRecordSigned,
            /* Run 15 G4 (disclosed amendment, ST-6): Run 15 R7 adds calibration_approved (FDA-36 "event calibration_approved", O4, RC17; audit name
               inventory.calibration.approved owned by InventoryEvents, checked below like every other code) */ PmEventCodes.CalibrationApproved }
            .Order(StringComparer.Ordinal),
            PmEventCodes.AuditEventOf.Keys.Order(StringComparer.Ordinal));
        var literals = new HashSet<string>(StringComparer.Ordinal);
        // R5 disclosed edit (K84): the scheduling.* name is owned by SchedulingEvents (PmContracts.cs), the one Scheduling file read here
        foreach (var file in SourceFiles(Src).Where(f => !Path.GetRelativePath(Src, f).StartsWith("Wrenchwell.Modules.Scheduling", StringComparison.Ordinal)
                                                       || Path.GetRelativePath(Src, f) == Path.Combine("Wrenchwell.Modules.Scheduling.Contracts", "PmContracts.cs")))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file).GetRoot();
            foreach (var l in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.StringLiteralExpression))) literals.Add(l.Token.ValueText);
            foreach (var i in root.DescendantNodes().OfType<InterpolatedStringExpressionSyntax>()) literals.Add(i.ToString().Trim('$', '"'));
        }

        foreach (var (code, audit) in PmEventCodes.AuditEventOf)
            Assert.True(literals.Contains(audit), $"{code}: audit event {audit} is not declared anywhere outside Scheduling (K59: only names that exist today)");
        Assert.True(PmEventCodes.IsAllowed(PmEventCodes.WorkOrderCompleted));
        Assert.False(PmEventCodes.IsAllowed("work_order_exploded"));
        Assert.False(PmEventCodes.IsAllowed(null));
    }
}
