using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 3 round R1 structural checks (R1a contract sections 1, 2, 3 and 6; WorkOrders spec 5 and 8; WOM-41, WOM-42).
/// 1. The four new permission areas (requests, work_orders, checklists, comments) are present in all FOUR places: the Areas
///    constants, system-seed.json permission_areas, TenantProvisioning.AllAreas() and its Definitions, and UpgradeAreas (F16).
///    Read by reflection on the referenced assemblies (Access.Contracts, Tenancy), so this file compiles before they change.
/// 2. The baseline Definitions grant the work_orders verbs of spec 8 (required cells present, "no" cells absent; ambiguous
///    cells - TEC edit "own draft" - left free).
/// 3. Every WorkOrderEvents constant is three segments workorders.entity.transition and unique, and the R1a catalog is
///    present (read from source text with Roslyn: the Work projects are not referenced by this test project).
/// 4. No literal late margin in backend/src/Wrenchwell.Modules.Work* (the margin is rule data workorders.timestamps
///    late_margin_minutes 15, RuleGovernedLiteral pattern), and the rule sets are seeded with citations.
/// 5. M029 and M030 are registered in the migration lock file (MigrationLockTests checks the hashes).
/// Red until the Work module, the permission areas and the migrations exist.
/// </summary>
public sealed class Run3RoundR1Tests
{
    private static readonly string[] NewAreas = ["requests", "work_orders", "checklists", "comments"];

    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static Type TenantProvisioningType =>
        typeof(Wrenchwell.Modules.Tenancy.TenantProvisioning);

    private static Dictionary<string, string> AreaConstants() =>
        typeof(Wrenchwell.Modules.Access.Contracts.Areas).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);

    /// <summary>role name -> area -> actions, from TenantProvisioning.Definitions (role -> (Description, (Area, Actions[])[])).</summary>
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

    // ============================================================================ 1. four places

    [Fact] // WOM-41 / spec 8: the four areas are Areas constants
    public void WOM41_FourPlaces_GivenAreasConstants_WhenRead_ThenTheFourNewAreasExist()
    {
        var values = AreaConstants().Values.ToHashSet(StringComparer.Ordinal);
        foreach (var area in NewAreas) Assert.Contains(area, values);
    }

    [Fact] // WOM-41 / spec 8: the four areas are in system-seed.json permission_areas
    public void WOM41_FourPlaces_GivenSystemSeed_WhenRead_ThenPermissionAreasListTheFourNewAreas()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var seeded = doc.RootElement.GetProperty("permission_areas").EnumerateArray().Select(e => e.GetString()!).ToHashSet(StringComparer.Ordinal);
        foreach (var area in NewAreas) Assert.Contains(area, seeded);
    }

    [Fact] // WOM-41 / spec 8: TenantProvisioning.AllAreas() returns the four areas (the Administrator gets them all)
    public void WOM41_FourPlaces_GivenTenantProvisioning_WhenAllAreasRead_ThenTheFourNewAreasAreThere()
    {
        var method = TenantProvisioningType.GetMethod("AllAreas", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("TenantProvisioning.AllAreas not found");
        var all = ((IEnumerable<string>)method.Invoke(null, null)!).ToHashSet(StringComparer.Ordinal);
        foreach (var area in NewAreas) Assert.Contains(area, all);
    }

    [Fact] // WOM-41-AC4 (F16): UpgradeAreas backfills the four areas for existing organizations
    public void WOM41_FourPlaces_GivenTenantProvisioning_WhenUpgradeAreasRead_ThenTheFourNewAreasAreBackfilled()
    {
        var field = TenantProvisioningType.GetField("UpgradeAreas", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("TenantProvisioning.UpgradeAreas not found");
        var upgrade = ((IEnumerable<string>)field.GetValue(null)!).ToHashSet(StringComparer.Ordinal);
        foreach (var area in NewAreas) Assert.Contains(area, upgrade);
        Assert.Contains("custody", upgrade); // the Run 2 area stays
    }

    // ============================================================================ 2. spec 8 verb matrix on the definitions

    public static TheoryData<string, string[], string[]> Spec8WorkOrders => new()
    {
        // role, required work_orders verbs, forbidden work_orders verbs (spec 8; ambiguous cells omitted from both)
        { "Administrator", ["view", "create", "edit", "approve", "sign", "close", "export", "administer", "assign", "pick", "execute", "verify", "reopen", "correct", "view_costs", "override", "import", "verify_remote"], [] },
        { "Planner/Scheduler", ["view", "create", "edit", "close", "export", "assign", "correct", "view_costs"], ["approve", "sign", "administer", "pick", "execute", "verify", "reopen", "override", "import", "verify_remote"] },
        { "Supervisor/Approver", ["view", "create", "edit", "approve", "sign", "close", "export", "assign", "pick", "execute", "verify", "reopen", "correct", "view_costs", "override", "verify_remote"], ["administer", "import"] },
        { "Technician", ["view", "create", "sign", "pick", "execute"], ["approve", "close", "export", "administer", "assign", "verify", "reopen", "correct", "view_costs", "override", "import", "verify_remote"] },
        { "Storeroom", ["view"], ["create", "edit", "approve", "sign", "close", "export", "administer", "assign", "pick", "execute", "verify", "reopen", "correct", "view_costs", "override", "import", "verify_remote"] },
        { "Read-only/Auditor", ["view", "export", "view_costs"], ["create", "edit", "approve", "sign", "close", "administer", "assign", "pick", "execute", "verify", "reopen", "correct", "override", "import", "verify_remote"] },
    };

    [Theory] // WOM-41 / spec 8 matrix (binding over the contract summary): baseline work_orders grants per role
    [MemberData(nameof(Spec8WorkOrders))]
    public void WOM41_Spec8_GivenBaselineDefinitions_WhenRead_ThenWorkOrderVerbsMatchTheMatrix(string role, string[] required, string[] forbidden)
    {
        var defs = Definitions();
        Assert.True(defs.TryGetValue(role, out var areasOfRole), $"baseline role {role}");
        var held = areasOfRole!.TryGetValue("work_orders", out var s) ? s : [];
        var missing = required.Where(v => !held.Contains(v)).ToList();
        var extra = forbidden.Where(held.Contains).ToList();
        Assert.True(missing.Count == 0 && extra.Count == 0, $"{role}: missing [{string.Join(", ", missing)}], must not hold [{string.Join(", ", extra)}]");
    }

    [Fact] // spec 8 / PEN-31 / R-15: Requester and Operator hold no work_orders grant; both submit requests; neither holds administer or export anywhere in the new areas
    public void WOM41_PEN31_GivenBaselineDefinitions_WhenRead_ThenRequesterAndOperatorHaveNoWorkOrderAccess()
    {
        var defs = Definitions();
        foreach (var role in new[] { "Requester", "Operator and Driver" })
        {
            var areas = defs[role];
            Assert.False(areas.ContainsKey("work_orders") && areas["work_orders"].Count > 0, $"{role} holds no work_orders grant");
            Assert.True(areas.TryGetValue("requests", out var req) && req.Contains("create") && req.Contains("view"), $"{role} requests view and create");
            Assert.True(areas.TryGetValue("comments", out var com) && com.Contains("view"), $"{role} comments view");
            foreach (var area in NewAreas.Where(areas.ContainsKey))
            {
                Assert.DoesNotContain("administer", areas[area]);
                Assert.DoesNotContain("export", areas[area]);
                Assert.DoesNotContain("view_internal", areas[area]);
            }
        }
    }

    // ============================================================================ 3. event catalog

    private static List<string> WorkProjectFiles()
    {
        var dirs = Directory.Exists(Src) ? Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").ToList() : [];
        Assert.True(dirs.Count > 0, "backend/src/Wrenchwell.Modules.Work (and .Contracts) exist");
        return dirs.SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .Where(f => !Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(seg => seg is "bin" or "obj" or "Seed"))
            .ToList();
    }

    private static List<(string Name, string Value)> WorkOrderEventConstants()
    {
        var found = new List<(string, string)>();
        var classes = 0;
        foreach (var f in WorkProjectFiles())
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c => c.Identifier.ValueText == "WorkOrderEvents"))
            {
                classes++;
                foreach (var field in cls.Members.OfType<FieldDeclarationSyntax>().Where(m => m.Modifiers.Any(SyntaxKind.ConstKeyword)))
                {
                    foreach (var v in field.Declaration.Variables)
                    {
                        if (v.Initializer?.Value is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)) found.Add((v.Identifier.ValueText, lit.Token.ValueText));
                    }
                }
            }
        }

        Assert.True(classes == 1, $"exactly one class WorkOrderEvents in the Work projects (found {classes})");
        return found;
    }

    [Fact] // contract 1 / UI Standard 11: every WorkOrderEvents constant is three segments workorders.<entity>.<transition>, lower snake case, and the values are unique
    public void WOM04_Events_GivenWorkOrderEvents_WhenRead_ThenEveryConstantIsThreeSegmentsAndUnique()
    {
        var events = WorkOrderEventConstants();
        Assert.NotEmpty(events);
        var shape = new Regex(@"^workorders\.[a-z][a-z_]*\.[a-z][a-z_]*$");
        var bad = events.Where(e => !shape.IsMatch(e.Value)).Select(e => $"{e.Name}={e.Value}").ToList();
        Assert.True(bad.Count == 0, "not three segments: " + string.Join(", ", bad));
        var dup = events.GroupBy(e => e.Value).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(dup.Count == 0, "duplicate event names: " + string.Join(", ", dup));
    }

    [Fact] // contract 1: the R1a catalog is present; the entry name "resumed" is not used ("released" wins); no "rejected"/"canceled" wording
    public void WOM04_Events_GivenWorkOrderEvents_WhenRead_ThenR1aCatalogPresentWithSpecNames()
    {
        var values = WorkOrderEventConstants().Select(e => e.Value).ToHashSet(StringComparer.Ordinal);
        string[] expected =
        [
            "workorders.workorder.created", "workorders.workorder.submitted", "workorders.workorder.approved", "workorders.workorder.declined",
            "workorders.workorder.planned", "workorders.workorder.scheduled", "workorders.workorder.unscheduled", "workorders.workorder.started",
            "workorders.workorder.held", "workorders.workorder.released", "workorders.workorder.completed", "workorders.workorder.cancelled",
            "workorders.workorder.field_changed", "workorders.workorder.safety_flagged", "workorders.workorder.safety_override",
            "workorders.type.created", "workorders.type.updated", "workorders.status.hidden", "workorders.status.shown", "workorders.status.relabelled",
            "workorders.reason.retired",
        ];
        var missing = expected.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing: " + string.Join(", ", missing));
        Assert.DoesNotContain("workorders.workorder.resumed", values);
        Assert.DoesNotContain(values, v => v.Contains("rejected", StringComparison.Ordinal) || v.Contains("canceled", StringComparison.Ordinal));
    }

    // ============================================================================ 4. late margin is rule data

    [Fact] // WOM-42 / spec 2.4: no literal late margin in the Work module (no numeric 15 and no TimeSpan.FromMinutes(<literal>)); the code reads late_margin_minutes from rule data
    public void WOM42_GivenWorkModuleSources_WhenScanned_ThenNoLiteralLateMarginAndRuleKeyRead()
    {
        var files = WorkProjectFiles();
        var findings = new List<string>();
        var readsRule = false;
        foreach (var f in files)
        {
            var text = File.ReadAllText(f);
            if (text.Contains("late_margin_minutes", StringComparison.Ordinal)) readsRule = true;
            var root = CSharpSyntaxTree.ParseText(text, path: f).GetRoot();
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax)) continue;
                var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                var line = lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                if (value == 15m) findings.Add($"{Path.GetFileName(f)}:{line} literal 15");
                if (lit.Parent?.Parent is ArgumentListSyntax args && args.Parent is InvocationExpressionSyntax inv && inv.Expression.ToString().EndsWith("FromMinutes", StringComparison.Ordinal)
                    && value is not (0m or 1m or 2m))
                {
                    findings.Add($"{Path.GetFileName(f)}:{line} FromMinutes({lit.Token.Text})");
                }
            }
        }

        Assert.True(findings.Count == 0, "late margin literal in the Work module: " + string.Join("; ", findings));
        Assert.True(readsRule, "the Work module reads late_margin_minutes from rule data");
    }

    [Fact] // contract 2: rule sets workorders.timestamps late_margin_minutes 15 and workorders.list bulk_max_selection 100 in system-seed.json, each with a citation
    public void WOM42_GivenSystemSeed_WhenRead_ThenWorkOrderRuleSetsSeededWithCitation()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var sets = doc.RootElement.GetProperty("rule_sets").EnumerateArray().ToList();

        static decimal Value(List<JsonElement> sets, string set, string keySuffix)
        {
            var rs = sets.Where(s => s.GetProperty("name").GetString() == set).ToList();
            Assert.True(rs.Count == 1, $"rule set {set} seeded once");
            Assert.False(string.IsNullOrWhiteSpace(rs[0].GetProperty("citation").GetString()), $"{set} has a citation");
            var v = rs[0].GetProperty("values").EnumerateArray().Where(x => x.GetProperty("key").GetString()!.EndsWith(keySuffix, StringComparison.Ordinal)).ToList();
            Assert.True(v.Count == 1, $"{set} has {keySuffix}");
            return v[0].GetProperty("number").GetDecimal();
        }

        Assert.Equal(15m, Value(sets, "workorders.timestamps", "late_margin_minutes"));
        Assert.Equal(100m, Value(sets, "workorders.list", "bulk_max_selection"));
    }

    // ============================================================================ 5. migrations

    [Fact] // contract 2: M029_WorkCheckWidening and M030_WorkOrderCore are registered in the lock file (hash checks: MigrationLockTests)
    public void WOM02_GivenLockFile_WhenRead_ThenM029AndM030Registered()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        var names = doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains(names, n => n.Contains(".M029_WorkCheckWidening", StringComparison.Ordinal));
        Assert.Contains(names, n => n.Contains(".M030_WorkOrderCore", StringComparison.Ordinal));
    }
}
