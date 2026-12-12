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
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 4 round R5 structural checks (inspections; Functional Spec Inspections v1 sections 8, 9, 11, 13; forks K79-K88).
/// 1. Every R5 route exists once, is not public and carries its permission: scheduling.view (lists, detail, pre-use tab), edit (result,
///    addenda - the correction's scheduling.approve is the service's check, K79), move (schedule dialog), create (existing certificate),
///    export (export); checklists.execute for the pre-use check view and submit (K81); work_orders.execute for the stop skip (K82).
/// 2. The checklists area gains the verb execute in AccessContracts and system-seed.json area_actions; the latest permission action CHECK
///    allows it (M031 already does: M051 notes no SQL change is needed).
/// 3. Baselines (K81): OperatorDriver gains exactly checklists.execute and nothing else (its pre-R5 grants unchanged); Technician and
///    Supervisor hold checklists.execute; Administrator holds every checklists verb; existing tenants get it (UpgradeVerbs for the three
///    roles that already held checklists; the Operator through UpgradeAreas). The last item is a QA assumption (backfill), see the report.
/// 4. SchedulingEvents.All contains the eight inspection names; PmEventCodes.InspectionFailed listens to SchedulingEvents.InspectionFailed.
/// 5. Rule data: no numeric literal for the scheduling.inspections values (60, 30, 14, 7, 100) next to inspection/expiry/pre-use/route words in
///    Modules.Scheduling (scanner with detector controls); system-seed.json scheduling.inspections version 1 carries the K83 values; the
///    notification type inspection_defect and the three record types (regulated, never purged) are seeded.
/// Red until the round exists.
/// </summary>
public sealed class Run4RoundR5Tests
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

    private const string I = "^/api/v1/scheduling/inspections";
    private const string Param = @"/\{[A-Za-z]+(:guid)?\}";

    private static List<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase) || s.Equals("obj", StringComparison.OrdinalIgnoreCase))).ToList();

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    public sealed record Finding(string File, int Line, string What);

    // ============================================================================ 1. routes and permissions

    public static TheoryData<string, string, string, string> Routes => new()
    {
        { "GET", I + "$", Areas.Scheduling, Actions.View },
        { "GET", I + Param + "$", Areas.Scheduling, Actions.View },
        { "POST", I + Param + "/result$", Areas.Scheduling, Actions.Edit },
        { "POST", I + Param + "/addenda$", Areas.Scheduling, Actions.Edit },
        { "POST", I + Param + "/schedule$", Areas.Scheduling, Actions.Move },
        { "POST", I + Param + "/seal$", Areas.Scheduling, Actions.Approve }, // K97 (R5c)
        { "POST", I + "/existing$", Areas.Scheduling, Actions.Create },
        { "GET", I + "/export$", Areas.Scheduling, Actions.Export },
        { "GET", I + "/preuse$", Areas.Scheduling, Actions.View },
        { "GET", I + "/preuse" + Param + "$", Areas.Checklists, Actions.Execute },
        { "POST", I + "/preuse" + Param + "/submit$", Areas.Checklists, Actions.Execute },
        { "POST", "^/api/v1/work-orders" + Param + "/assets" + Param + "/skip$", Areas.WorkOrders, Actions.Execute },
    };

    [Theory] // K79 / K81 / K82 / K88 route contract (spec 9): each R5 route exists once, is not public and carries its permission
    [MemberData(nameof(Routes))]
    public async Task R5_GivenApiHost_WhenRouteEnumerated_ThenExistsOnceWithContractPermission(string method, string pattern, string area, string action)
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

    [Fact] // 5.1 / 7.3 / K79: nobody can cancel an instance: no route under /scheduling/inspections ends in cancel, and no DELETE route exists there
    public async Task R5_GivenApiHost_WhenInspectionRoutesEnumerated_ThenNoCancelOrDelete()
    {
        var endpoints = (await EndpointsAsync()).Where(x => Regex.IsMatch(Raw(x), I)).ToList();

        Assert.NotEmpty(endpoints); // detector control
        Assert.DoesNotContain(endpoints, x => Raw(x).EndsWith("/cancel", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(endpoints, x => Is(x, "DELETE"));
    }

    // ============================================================================ 2. checklists.execute

    [Fact] // K81 (four places): Areas.Checklists has the verb execute in AreaActions; system-seed.json area_actions mirrors it; the latest permission action CHECK in the migration SQL allows execute
    public void K81_GivenChecklistsArea_WhenRead_ThenExecuteVerbDeclaredSeededAndAllowed()
    {
        Assert.Contains(Actions.Execute, AreaActions.Of(Areas.Checklists));
        foreach (var earlier in new[] { Actions.View, Actions.Create, Actions.Edit, Actions.Approve, Actions.Administer }) Assert.Contains(earlier, AreaActions.Of(Areas.Checklists));

        using var doc = Seed();
        var seeded = doc.RootElement.GetProperty("area_actions").GetProperty(Areas.Checklists).EnumerateArray().Select(v => v.GetString()!).ToArray();
        Assert.Equal(AreaActions.Of(Areas.Checklists).Order(StringComparer.Ordinal), seeded.Order(StringComparer.Ordinal));

        var files = Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "*.sql").Order(StringComparer.Ordinal)
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f)));
        var (file, allowed) = Run4RoundR1aTests.LatestCheck(files, PermissionActionCheck);
        Assert.True(allowed.Count >= 8, $"control: found the permission action CHECK (latest in {file})");
        Assert.Contains(Actions.Execute, allowed);
    }

    private static readonly Regex PermissionActionCheck = new(
        @"(?:permission_action_check\s+CHECK\s*\(\s*action\s+IN\s*\((?<list>[^)]*)\))|(?:CREATE\s+TABLE\s+platform\.permission\s*\([^;]*?action\s+text\s+CHECK\s*\(\s*action\s+IN\s*\((?<list>[^)]*)\))",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);

    // ============================================================================ 3. baselines

    private static Type TenantProvisioningType => typeof(Wrenchwell.Modules.Tenancy.TenantProvisioning);

    private static Dictionary<string, Dictionary<string, HashSet<string>>> Definitions()
    {
        var field = TenantProvisioningType.GetField("Definitions", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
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

    [Fact] // K81 (least privilege, Q4 RS): the Operator baseline is exactly its pre-R5 grants plus checklists.execute (assets view; meters view, create; requests view, create; comments view)
    public void K81_GivenOperatorBaseline_WhenRead_ThenExactlyPreviousGrantsPlusChecklistsExecute()
    {
        var op = Definitions()[BaselineRoles.OperatorDriver];
        var expected = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [Areas.Assets] = [Actions.View], [Areas.Meters] = [Actions.View, Actions.Create], [Areas.Requests] = [Actions.View, Actions.Create],
            [Areas.Comments] = [Actions.View], [Areas.Checklists] = [Actions.Execute],
        };

        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), op.Keys.Order(StringComparer.Ordinal));
        foreach (var (area, verbs) in expected)
            Assert.True(op[area].SetEquals(verbs), $"Operator {area}: [{string.Join(", ", op[area])}] expected [{string.Join(", ", verbs)}]");
    }

    [Fact] // K81: Technician and Supervisor hold checklists.execute; the Administrator holds every checklists verb; Planner, Auditor, Storeroom and Requester do not get it
    public void K81_GivenBaselines_WhenRead_ThenChecklistsExecuteForTheExecutingRolesOnly()
    {
        var defs = Definitions();
        bool Holds(string role) => defs[role].TryGetValue(Areas.Checklists, out var v) && v.Contains(Actions.Execute);

        Assert.True(Holds(BaselineRoles.Technician));
        Assert.True(Holds(BaselineRoles.Supervisor));
        Assert.True(Holds(BaselineRoles.OperatorDriver));
        Assert.True(defs[BaselineRoles.Administrator][Areas.Checklists].IsSupersetOf(AreaActions.Of(Areas.Checklists)));
        foreach (var role in new[] { BaselineRoles.Planner, BaselineRoles.Auditor, BaselineRoles.Storeroom, BaselineRoles.Requester })
            Assert.False(Holds(role), $"{role} must not hold checklists.execute");
    }

    [Fact] // K81 for existing tenants (QA assumption, Run 3 R7a F124 pattern): UpgradeVerbs gives checklists.execute to Administrator, Supervisor and Technician (they already held checklists); the Operator, who never held checklists, is covered by UpgradeAreas
    public void K81_GivenExistingTenants_WhenUpgradeListsRead_ThenChecklistsExecuteBackfilled()
    {
        var verbs = TenantProvisioningType.GetField("UpgradeVerbs", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("TenantProvisioning.UpgradeVerbs not found");
        var list = ((IEnumerable)verbs.GetValue(null)!).Cast<ITuple>().Select(t => ((string)t[0]!, (string)t[1]!, (string)t[2]!)).ToList();
        foreach (var role in new[] { BaselineRoles.Administrator, BaselineRoles.Supervisor, BaselineRoles.Technician })
            Assert.Contains((role, Areas.Checklists, Actions.Execute), list);

        var areas = TenantProvisioningType.GetField("UpgradeAreas", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("TenantProvisioning.UpgradeAreas not found");
        Assert.Contains(Areas.Checklists, (IEnumerable<string>)areas.GetValue(null)!);
    }

    // ============================================================================ 4. audit names and the event allow-list

    private static readonly string[] InspectionNames =
    [
        "scheduling.inspection.due", "scheduling.inspection.scheduled", "scheduling.inspection.performed", "scheduling.inspection.passed",
        "scheduling.inspection.failed", "scheduling.inspection.sealed", "scheduling.inspection.reminded", "scheduling.inspection.expired",
    ];

    [Fact] // spec 8 / K80: SchedulingEvents.All contains exactly the eight scheduling.inspection.* names (no other inspection name); K84: PmEventCodes.InspectionFailed listens to SchedulingEvents.InspectionFailed
    public void K80_GivenSchedulingEvents_WhenRead_ThenEightInspectionNamesAndTheEventCode()
    {
        foreach (var n in InspectionNames) Assert.Contains(n, SchedulingEvents.All);
        Assert.Equal(InspectionNames.Order(StringComparer.Ordinal), SchedulingEvents.All.Where(n => n.StartsWith("scheduling.inspection.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal(SchedulingEvents.InspectionFailed, PmEventCodes.AuditEventOf[PmEventCodes.InspectionFailed]);
        Assert.True(PmEventCodes.IsAllowed(PmEventCodes.InspectionFailed));
    }

    // ============================================================================ 5. rule data

    private static readonly double[] InspectionRuleValues = [7, 14, 30, 60, 100];

    private static readonly Regex InspectionRuleContext = new(
        @"inspection|expiry|expir|certificate|preuse|pre_use|missed_?visible|route_?stop|stop_?max|stopcount|reminder_?days|warn_?days",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Numeric literals with a scheduling.inspections value whose expression, assigned name, call, returning member or holding statement mentions inspections, expiry, certificates, pre-use, missed days or route stops (the R3/R4 scanner's method).</summary>
    public static List<Finding> ScanInspectionRuleLiterals(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var findings = new List<Finding>();
        foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
        {
            var value = Convert.ToDouble(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
            if (!InspectionRuleValues.Contains(value)) continue;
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
            if (InspectionRuleContext.IsMatch(text))
                findings.Add(new Finding(file, lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1, $"{lit.Token.Text} in '{(text.Length > 120 ? text[..120] : text)}'"));
        }

        return findings;
    }

    [Fact] // spec 11 / K83 / RuleGovernedLiteralTests family: no numeric literal reminder/expiry warning days, missed-day window or route stop maximum in Modules.Scheduling (read from rule set scheduling.inspections)
    public void K83_GivenSchedulingModule_WhenScanned_ThenNoInspectionRuleDataLiterals()
    {
        var files = SourceFiles(SchedulingModule);

        Assert.NotEmpty(files); // detector control
        var findings = files.SelectMany(f => ScanInspectionRuleLiterals(File.ReadAllText(f), Path.GetRelativePath(Src, f))).ToList();
        Assert.True(findings.Count == 0, "inspection rule-data literals in code: " + string.Join("; ", findings.Select(f => $"{f.File}:{f.Line} {f.What}")));
    }

    [Theory] // detector control: the scanner flags the inspection rule values written in code and ignores unrelated numbers and rule reads
    [InlineData("class C { static readonly int[] InspectionReminderDays = [60, 30, 14, 7]; }", 4)]
    [InlineData("class C { bool Expiring(int expiryDays) => expiryDays <= 30; }", 1)]
    [InlineData("class C { const int RouteStopMax = 100; }", 1)]
    [InlineData("class C { void M(DateOnly d) { var preuseMissedFrom = d.AddDays(-7); } }", 1)]
    [InlineData("class C { void M(List<int> items) { var page = items.Take(30); for (var i = 0; i < 7; i++) { } var x = 100; } }", 0)]
    [InlineData("class C { async Task M() { var max = await rules.IntAsync(\"scheduling.inspections\", \"route_stop_max\"); } }", 0)]
    public void K83_GivenProbeSource_WhenScannedForInspectionRuleLiterals_ThenFlagged(string source, int expected)
    {
        Assert.Equal(expected, ScanInspectionRuleLiterals(source, "probe.cs").Count);
    }

    [Fact] // spec 11 / K83 (orchestrator default, to confirm): system-seed.json rule set scheduling.inspections version 1: reminder_days [60,30,14,7], expiry_warn_days [60,30,14,7], preuse_cadence per_working_day, preuse_missed_visible_days 7, route_stop_max 100; the shared reminder values are NOT duplicated there (they stay in scheduling.pm v3)
    public void K83_GivenSystemSeed_WhenRuleSetRead_ThenSchedulingInspectionsVersion1Values()
    {
        using var doc = Seed();
        var set = doc.RootElement.GetProperty("rule_sets").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "scheduling.inspections" && s.GetProperty("version").GetInt32() == 1);
        Assert.Contains("to confirm", set.GetProperty("citation").GetString(), StringComparison.Ordinal);
        var v = set.GetProperty("values").EnumerateArray().ToDictionary(x => x.GetProperty("key").GetString()!, x => x, StringComparer.Ordinal);

        static int[] Ints(JsonElement e) => e.GetProperty("json").EnumerateArray().Select(x => x.GetInt32()).ToArray();
        Assert.Equal(new[] { 60, 30, 14, 7 }, Ints(v["reminder_days"]));
        Assert.Equal(new[] { 60, 30, 14, 7 }, Ints(v["expiry_warn_days"]));
        Assert.Contains("per_working_day", v["preuse_cadence"].GetRawText(), StringComparison.Ordinal);
        Assert.Equal(7, v["preuse_missed_visible_days"].GetProperty("number").GetInt32());
        Assert.Equal(100, v["route_stop_max"].GetProperty("number").GetInt32());
        foreach (var shared in new[] { PmRuleKeys.SweepMinutes, PmRuleKeys.DigestHourLocal, PmRuleKeys.EscalationRepeatHours, PmRuleKeys.ReminderMaxAttempts })
            Assert.False(v.ContainsKey(shared), $"{shared} stays in scheduling.pm (one source, K83)");
    }

    [Fact] // K81 / K86: the notification type inspection_defect (in-app and email) and the record types inspection_instance, inspection_addendum, inspection_preuse_check (regulated, never purged) are in system-seed.json
    public void K86_GivenSystemSeed_WhenRead_ThenDefectNoticeAndRegulatedRecordTypes()
    {
        using var doc = Seed();
        var notice = doc.RootElement.GetProperty("notification_types").EnumerateArray().Single(n => n.GetProperty("code").GetString() == "inspection_defect");
        var channels = notice.GetProperty("channels").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("in_app", channels);
        Assert.Contains("email", channels);

        foreach (var code in new[] { "inspection_instance", "inspection_addendum", "inspection_preuse_check" })
        {
            var rt = doc.RootElement.GetProperty("record_types").EnumerateArray().Single(r => r.GetProperty("code").GetString() == code);
            Assert.Equal("app." + code, rt.GetProperty("table").GetString());
            Assert.False(rt.GetProperty("purge").GetBoolean(), $"{code} is never purged");
            Assert.True(rt.TryGetProperty("regulated", out var reg) && reg.GetBoolean(), $"{code} is regulated");
        }
    }
}
