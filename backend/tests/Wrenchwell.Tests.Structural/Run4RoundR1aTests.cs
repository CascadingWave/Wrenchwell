using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 4 round R1a structural checks (Addendum D24 + A1, change set section 8, Gate 3 forks K4, K5, K6, K14, K15; PLT-59-AC4;
/// PEN-01-AC11; Clocks spec 6.1 and 8).
/// 1. The four new permission areas (scheduling, clocks, automation, projects) are declared in all FOUR places: the Areas
///    constants with AreaActions.Of listing exactly the change-set verbs; system-seed.json permission_areas, with area_actions
///    mirroring AreaActions for every area listed there; TenantProvisioning AllAreas and Definitions (Administrator holds every
///    verb); UpgradeAreas (backfill for existing tenants, K6). The LATEST permission action CHECK in the migration SQL holds every
///    verb any AreaActions list uses; the LATEST audit actor_kind CHECK holds every ActorKinds.ToDb value (including 'rule').
/// 2. Baselines of the four areas per role (fork K5, binding; registry and A1 win over D24 prose).
/// 3. NoLiteralClockLength (PEN-01-AC11, K15): no numeric literal other than 0, 1, -1 is passed as a clock length, cap or fixed
///    date in clock code, with a planted detector control.
/// 4. ClockEvents names are three-segment registry names (clocks.template.created/versioned/retired).
/// ModuleReferenceTests stays green unchanged (Work.Contracts now references Tenancy.Contracts: contracts to contracts is allowed).
/// Red until the R1a permission work, M046 and the clock code exist.
/// </summary>
public sealed class Run4RoundR1aTests
{
    private static readonly string[] NewAreas = ["scheduling", "clocks", "automation", "projects"];

    /// <summary>Change set section 8 (final verb set, binding).</summary>
    private static readonly Dictionary<string, string[]> ChangeSetVerbs = new(StringComparer.Ordinal)
    {
        ["scheduling"] = ["view", "create", "edit", "approve", "suspend", "administer", "move", "freeze", "availability", "generate", "export"],
        ["clocks"] = ["view", "administer"],
        ["automation"] = ["view", "create", "edit", "enable", "administer"],
        ["projects"] = ["view", "create", "edit", "administer"],
    };

    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static Type TenantProvisioningType => typeof(Wrenchwell.Modules.Tenancy.TenantProvisioning);

    private static HashSet<string> AreaConstantValues() =>
        typeof(Areas).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToHashSet(StringComparer.Ordinal);

    /// <summary>role name -> area -> actions, from TenantProvisioning.Definitions (role -> (Description, (Area, Actions[])[])), merged per area.</summary>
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

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    // ============================================================================ 1. four places (PLT-59-AC4, D24, K4)

    [Fact] // PLT-59-AC4 / D24: the four areas are Areas constants
    public void PLT59_AC4_FourPlaces_GivenAreasConstants_WhenRead_ThenTheFourNewAreasExist()
    {
        var values = AreaConstantValues();
        foreach (var area in NewAreas) Assert.Contains(area, values);
        Assert.Equal("scheduling", Areas.Scheduling);
        Assert.Equal("clocks", Areas.Clocks);
        Assert.Equal("automation", Areas.Automation);
        Assert.Equal("projects", Areas.Projects);
    }

    [Theory] // change set section 8 / A1: AreaActions.Of lists exactly the final verb set of each new area
    [InlineData("scheduling")]
    [InlineData("clocks")]
    [InlineData("automation")]
    [InlineData("projects")]
    public void PLT59_AC4_GivenAreaActions_WhenRead_ThenExactlyTheChangeSetVerbs(string area)
    {
        var actual = AreaActions.Of(area);
        Assert.Equal(actual.Length, actual.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ChangeSetVerbs[area].Order(StringComparer.Ordinal).ToArray(), actual.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact] // D24: the four areas are in system-seed.json permission_areas
    public void PLT59_AC4_FourPlaces_GivenSystemSeed_WhenRead_ThenPermissionAreasListTheFourNewAreas()
    {
        using var doc = Seed();
        var seeded = doc.RootElement.GetProperty("permission_areas").EnumerateArray().Select(e => e.GetString()!).ToHashSet(StringComparer.Ordinal);
        foreach (var area in NewAreas) Assert.Contains(area, seeded);
        // every Areas constant is seeded (an area missing from the seed has no permission rows at all)
        var missing = AreaConstantValues().Where(a => !seeded.Contains(a)).ToList();
        Assert.True(missing.Count == 0, "Areas constants missing from permission_areas: " + string.Join(", ", missing));
    }

    [Fact] // M031 pattern: system-seed.json area_actions mirrors AreaActions exactly for every area listed there, and lists every area whose verbs are not the classic eight (so the four new areas)
    public void PLT59_AC4_FourPlaces_GivenSystemSeedAreaActions_WhenRead_ThenMirrorsAreaActions()
    {
        using var doc = Seed();
        var listed = doc.RootElement.GetProperty("area_actions").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(v => v.GetString()!).ToArray(), StringComparer.Ordinal);
        foreach (var area in NewAreas) Assert.True(listed.ContainsKey(area), $"area_actions lists {area}");
        foreach (var (area, verbs) in listed)
        {
            Assert.True(verbs.Order(StringComparer.Ordinal).SequenceEqual(AreaActions.Of(area).Order(StringComparer.Ordinal)),
                $"area_actions[{area}] = [{string.Join(", ", verbs)}] but AreaActions.Of = [{string.Join(", ", AreaActions.Of(area))}]");
        }

        var classic = Actions.All.Order(StringComparer.Ordinal).ToArray();
        var unlisted = AreaConstantValues().Where(a => !listed.ContainsKey(a) && !AreaActions.Of(a).Order(StringComparer.Ordinal).SequenceEqual(classic)).ToList();
        Assert.True(unlisted.Count == 0, "areas with their own verbs but no area_actions entry (the seeder would give them the classic eight): " + string.Join(", ", unlisted));
    }

    [Fact] // D24: TenantProvisioning.AllAreas() returns the four areas
    public void PLT59_AC4_FourPlaces_GivenTenantProvisioning_WhenAllAreasRead_ThenTheFourNewAreasAreThere()
    {
        var method = TenantProvisioningType.GetMethod("AllAreas", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("TenantProvisioning.AllAreas not found");
        var all = ((IEnumerable<string>)method.Invoke(null, null)!).ToHashSet(StringComparer.Ordinal);
        foreach (var area in NewAreas) Assert.Contains(area, all);
    }

    [Fact] // D24 behaviour: the Administrator baseline definition holds every AreaActions verb of the four areas
    public void PLT59_AC4_FourPlaces_GivenAdministratorDefinition_WhenRead_ThenEveryVerbOfTheFourAreas()
    {
        var admin = Definitions()[BaselineRoles.Administrator];
        foreach (var area in NewAreas)
        {
            Assert.True(admin.TryGetValue(area, out var held), $"Administrator holds {area}");
            var missing = AreaActions.Of(area).Where(v => !held!.Contains(v)).ToList();
            Assert.True(missing.Count == 0, $"Administrator {area} missing [{string.Join(", ", missing)}]");
        }
    }

    [Fact] // K6 / O6: UpgradeAreas backfills the four areas for existing organizations (and keeps the earlier ones)
    public void PLT59_AC4_FourPlaces_GivenTenantProvisioning_WhenUpgradeAreasRead_ThenTheFourNewAreasAreBackfilled()
    {
        var field = TenantProvisioningType.GetField("UpgradeAreas", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("TenantProvisioning.UpgradeAreas not found");
        var upgrade = ((IEnumerable<string>)field.GetValue(null)!).ToHashSet(StringComparer.Ordinal);
        foreach (var area in NewAreas) Assert.Contains(area, upgrade);
        foreach (var earlier in new[] { "custody", "requests", "work_orders", "checklists", "comments" }) Assert.Contains(earlier, upgrade);
    }

    // ---------------------------------------------------------------- the LATEST CHECK constraints in the migration SQL

    private static List<(string File, string Body)> MigrationSql() =>
        Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "*.sql")
            .Order(StringComparer.Ordinal).Select(f => (Path.GetFileName(f), File.ReadAllText(f))).ToList();

    /// <summary>The value list of the last definition (in migration order) of a CHECK matched by <paramref name="pattern"/> (group "list").</summary>
    public static (string File, HashSet<string> Values) LatestCheck(IEnumerable<(string File, string Body)> files, Regex pattern)
    {
        (string File, HashSet<string> Values) latest = (string.Empty, new HashSet<string>(StringComparer.Ordinal));
        foreach (var (file, body) in files)
        {
            foreach (Match m in pattern.Matches(body))
            {
                latest = (file, Regex.Matches(m.Groups["list"].Value, "'([^']*)'").Select(x => x.Groups[1].Value).ToHashSet(StringComparer.Ordinal));
            }
        }

        return latest;
    }

    private static readonly Regex PermissionActionCheck = new(
        @"(?:permission_action_check\s+CHECK\s*\(\s*action\s+IN\s*\((?<list>[^)]*)\))|(?:CREATE\s+TABLE\s+platform\.permission\s*\([^;]*?action\s+text\s+CHECK\s*\(\s*action\s+IN\s*\((?<list>[^)]*)\))",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);

    private static readonly Regex AuditActorKindCheck = new(
        @"(?:audit_event_actor_kind_check\s+CHECK\s*\(\s*actor_kind\s+IN\s*\((?<list>[^)]*)\))|(?:CREATE\s+TABLE\s+audit\.audit_event\s*\([^;]*?actor_kind\s+text\s+CHECK\s*\(\s*actor_kind\s+IN\s*\((?<list>[^)]*)\))",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);

    [Fact] // D24 / K4: the latest platform.permission action CHECK (M046 widening) holds every verb used by any AreaActions list
    public void PLT59_AC4_GivenMigrationSql_WhenLatestPermissionActionCheckRead_ThenEveryAreaActionsVerbAllowed()
    {
        var (file, allowed) = LatestCheck(MigrationSql(), PermissionActionCheck);
        Assert.True(allowed.Count >= 8, $"control: found the permission action CHECK (latest in {file})");
        var used = AreaConstantValues().SelectMany(AreaActions.Of).Concat(Actions.All).ToHashSet(StringComparer.Ordinal);
        var missing = used.Where(v => !allowed.Contains(v)).Order(StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, $"verbs missing from the latest permission action CHECK ({file}): {string.Join(", ", missing)}");
    }

    [Fact] // PLT-60 / D14: the latest audit.audit_event actor_kind CHECK holds every ActorKinds.ToDb value, including 'rule'
    public void PLT60_GivenMigrationSql_WhenLatestAuditActorKindCheckRead_ThenEveryActorKindAllowed()
    {
        var (file, allowed) = LatestCheck(MigrationSql(), AuditActorKindCheck);
        Assert.True(allowed.Count >= 5, $"control: found the audit actor_kind CHECK (latest in {file})");
        var kinds = Enum.GetValues<ActorKind>().Select(ActorKinds.ToDb).ToList();
        Assert.Contains("rule", kinds);
        var missing = kinds.Where(k => !allowed.Contains(k)).ToList();
        Assert.True(missing.Count == 0, $"actor kinds missing from the latest audit actor_kind CHECK ({file}): {string.Join(", ", missing)}");
    }

    [Fact] // control: LatestCheck takes the LAST definition in migration order (a later widening wins over the original)
    public void PLT59_GivenTwoCheckDefinitions_WhenLatestCheckRead_ThenLaterWins()
    {
        var files = new[]
        {
            ("M002_X.sql", "CREATE TABLE platform.permission (\n  id uuid,\n  action text CHECK (action IN ('view','create')) NOT NULL\n);"),
            ("M031_Y.sql", "ALTER TABLE platform.permission ADD CONSTRAINT permission_action_check CHECK (action IN (\n 'view','create','triage'));"),
        };
        var (file, values) = LatestCheck(files, PermissionActionCheck);
        Assert.Equal("M031_Y.sql", file);
        Assert.Equal(["create", "triage", "view"], values.Order(StringComparer.Ordinal).ToArray());
    }

    // ============================================================================ 2. baselines of the four areas (fork K5, change set section 8)

    public static TheoryData<string, string[], string[], string[], string[]> Baselines => new()
    {
        // role, scheduling, clocks, automation, projects (exact verb sets; [] = nothing in the area)
        { BaselineRoles.Planner, ["view", "create", "edit", "move", "availability", "generate"], ["view"], [], ["view", "create", "edit"] },
        { BaselineRoles.Supervisor, ["view", "create", "edit", "move", "availability", "generate", "approve", "suspend", "freeze", "export"], ["view"], [], ["view", "create", "edit", "administer"] },
        { BaselineRoles.Technician, ["view"], [], [], [] },
        { BaselineRoles.Auditor, ["view", "export"], ["view"], ["view"], ["view"] },
        { BaselineRoles.Administrator, ["view", "create", "edit", "approve", "suspend", "administer", "move", "freeze", "availability", "generate", "export"], ["view", "administer"], ["view", "create", "edit", "enable", "administer"], ["view", "create", "edit", "administer"] },
        { BaselineRoles.OperatorDriver, [], [], [], [] },
        { BaselineRoles.Storeroom, [], [], [], [] },
        { BaselineRoles.Requester, [], [], [], [] },
    };

    [Theory] // K5 (RS): exact baseline verbs per role in the four areas; scheduling.administer and automation are Administrator only (automation.view for the Auditor)
    [MemberData(nameof(Baselines))]
    public void K5_GivenBaselineDefinitions_WhenRead_ThenFourAreaVerbsMatchTheBaseline(string role, string[] scheduling, string[] clocks, string[] automation, string[] projects)
    {
        var defs = Definitions();
        Assert.True(defs.TryGetValue(role, out var areas), $"baseline role {role}");
        var expected = new Dictionary<string, string[]> { ["scheduling"] = scheduling, ["clocks"] = clocks, ["automation"] = automation, ["projects"] = projects };
        var problems = new List<string>();
        foreach (var (area, verbs) in expected)
        {
            var held = areas!.TryGetValue(area, out var s) ? s : [];
            var missing = verbs.Where(v => !held.Contains(v)).ToList();
            var extra = held.Where(v => !verbs.Contains(v)).ToList();
            if (missing.Count > 0 || extra.Count > 0) problems.Add($"{area}: missing [{string.Join(", ", missing)}], must not hold [{string.Join(", ", extra)}]");
        }

        Assert.True(problems.Count == 0, $"{role}: " + string.Join("; ", problems));
    }

    // ============================================================================ 3. NoLiteralClockLength (PEN-01-AC11, K15)

    public sealed record Finding(string File, int Line, string Literal, string Context);

    private static readonly string[] ExcludedSegments = ["Generated", "Seed", "bin", "obj"];

    /// <summary>Calls whose numeric arguments are clock lengths, caps or offsets when written in clock code.</summary>
    private static readonly HashSet<string> DateArithmetic = new(StringComparer.Ordinal) { "AddDays", "AddMonths", "AddYears", "AddBusinessDays", "FromDays" };

    /// <summary>Template members that hold a clock length, cap, fixed date or extension bound.</summary>
    private static readonly HashSet<string> ClockMembers = new(StringComparer.Ordinal)
    {
        "Length", "CapDays", "FixedMonth", "FixedDay", "FixedYearOffset", "ExtensionCapDays", "ExtensionMaxCount", "WarnLeadDays",
    };

    /// <summary>Types whose constructor arguments are template data.</summary>
    private static readonly HashSet<string> ClockRuleTypes = new(StringComparer.Ordinal) { "ClockRule", "ClockTemplateVersionInput" };

    private static bool IsClockName(string name) =>
        name.Contains("Clock", StringComparison.OrdinalIgnoreCase) || name.Contains("Deadline", StringComparison.OrdinalIgnoreCase);

    private static bool Allowed(LiteralExpressionSyntax lit)
    {
        var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
        return value is 0m or 1m; // -1 is a unary minus on the literal 1
    }

    private static IEnumerable<LiteralExpressionSyntax> NumericLiterals(SyntaxNode node) =>
        node.DescendantNodesAndSelf().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression));

    /// <summary>
    /// Numeric literals other than 0, 1 and -1 used as clock lengths, caps or fixed dates in clock code: the whole file when its path
    /// mentions Clock or Deadline, otherwise only inside types whose name does. Flags (a) arguments of AddDays, AddMonths, AddYears,
    /// AddBusinessDays and TimeSpan.FromDays; (b) values assigned to, initialised into or named-argument-passed as Length, CapDays,
    /// FixedMonth, FixedDay, FixedYearOffset, ExtensionCapDays, ExtensionMaxCount or WarnLeadDays; (c) any argument of a ClockRule or
    /// ClockTemplateVersionInput construction. Attribute arguments are ignored.
    /// </summary>
    public static List<Finding> ScanClockLiterals(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var scopes = IsClockName(file)
            ? new List<SyntaxNode> { root }
            : root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Where(t => IsClockName(t.Identifier.ValueText)).Cast<SyntaxNode>().ToList();
        var findings = new List<Finding>();
        var seen = new HashSet<TextSpan>();

        void Flag(SyntaxNode valueNode, string context)
        {
            foreach (var lit in NumericLiterals(valueNode))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax) || Allowed(lit) || !seen.Add(lit.Span)) continue;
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
                if (DateArithmetic.Contains(name)) Flag(inv.ArgumentList, name);
            }

            foreach (var asg in scope.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>())
            {
                var target = asg.Left switch
                {
                    IdentifierNameSyntax i => i.Identifier.ValueText,
                    MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                    _ => string.Empty,
                };
                if (ClockMembers.Contains(target)) Flag(asg.Right, target);
            }

            foreach (var arg in scope.DescendantNodesAndSelf().OfType<ArgumentSyntax>().Where(a => a.NameColon is not null))
            {
                var target = arg.NameColon!.Name.Identifier.ValueText;
                if (ClockMembers.Contains(target) || ClockMembers.Contains(char.ToUpperInvariant(target[0]) + target[1..])) Flag(arg.Expression, target);
            }

            foreach (var prop in scope.DescendantNodesAndSelf().OfType<PropertyDeclarationSyntax>().Where(p => ClockMembers.Contains(p.Identifier.ValueText)))
            {
                if (prop.Initializer is not null) Flag(prop.Initializer.Value, prop.Identifier.ValueText);
                if (prop.ExpressionBody is not null) Flag(prop.ExpressionBody.Expression, prop.Identifier.ValueText);
            }

            foreach (var creation in scope.DescendantNodesAndSelf().OfType<ObjectCreationExpressionSyntax>())
            {
                var typeName = creation.Type switch
                {
                    IdentifierNameSyntax i => i.Identifier.ValueText,
                    QualifiedNameSyntax q => q.Right.Identifier.ValueText,
                    _ => creation.Type.ToString(),
                };
                if (ClockRuleTypes.Contains(typeName) && creation.ArgumentList is not null) Flag(creation.ArgumentList, typeName);
            }
        }

        return findings;
    }

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => ExcludedSegments.Contains(s, StringComparer.OrdinalIgnoreCase)));

    [Fact] // PEN-01-AC11 (K15): no literal clock length, cap or fixed date in the clock code of backend/src
    public void PEN01_AC11_GivenSourceTree_WhenScanningClockCode_ThenNoLiteralClockLengths()
    {
        var files = SourceFiles().ToList();
        Assert.True(files.Count >= 40, $"expected the backend source tree, found {files.Count} files");
        var clockFiles = files.Where(f => IsClockName(Path.GetFileName(f))).Select(f => Path.GetFileName(f)).ToList();
        Assert.Contains("ClockContracts.cs", clockFiles); // control: the scan reaches the clock contracts
        var findings = files.SelectMany(f => ScanClockLiterals(File.ReadAllText(f), Path.GetRelativePath(RepoPaths.Backend, f))).ToList();
        Assert.True(findings.Count == 0, "Literal clock lengths in clock code (move them to template data or rule data): " +
            string.Join("; ", findings.Select(x => $"{x.File}:{x.Line} {x.Context}({x.Literal})")));
    }

    [Fact] // PEN-01-AC11 detector control: a planted fixture with a literal clock length makes the same scanner report a violation
    public void PEN01_AC11_GivenPlantedLiteralClockLength_WhenScanned_ThenViolationReported()
    {
        const string planted = """
            public static class DeadlineClockProbe
            {
                public static System.DateOnly Due(System.DateOnly start)
                {
                    var due = start.AddDays(30); // clock length
                    return due;
                }
            }
            """;
        var findings = ScanClockLiterals(planted, "Fixtures/DeadlineClockProbe.cs");
        Assert.Equal(["AddDays:30"], findings.Select(f => $"{f.Context}:{f.Literal}").ToArray());
        Assert.Equal(5, findings.Single().Line);
    }

    [Fact] // detector control: the other banned shapes are flagged; 0, 1, -1, attributes and non-clock code are not
    public void PEN01_AC11_GivenProbeShapes_WhenScanned_ThenOnlyBannedShapesFlagged()
    {
        const string probe = """
            public sealed class ClockTemplateProbe
            {
                public int CapDays { get; set; } = 180;
                public void Build(System.DateOnly d)
                {
                    var r = new ClockRule("duration", "days", 30, null, "start", null, null, 0, false, true, "none");
                    var v = new Template { Length = 45, FixedMonth = 3 };
                    var x = Make(fixedDay: 29);
                    var a = d.AddDays(1).AddDays(-1).AddMonths(0);
                    var y = d.AddMonths(12);
                }
            }

            public sealed class ReportProbe
            {
                public System.DateOnly Later(System.DateOnly d) => d.AddDays(30); // not clock code: not scanned
            }
            """;
        var found = ScanClockLiterals(probe, "Probes/Probe.cs").Select(f => $"{f.Context}:{f.Literal}").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["AddMonths:12", "CapDays:180", "ClockRule:30", "FixedMonth:3", "Length:45", "fixedDay:29"], found);

        // the same non-clock class in a file whose path mentions Clock IS scanned (path rule)
        Assert.Single(ScanClockLiterals("public sealed class ReportProbe { public System.DateOnly L(System.DateOnly d) => d.AddDays(30); }", "Work/DeadlineHelpers.cs"));
    }

    // ============================================================================ 4. ClockEvents (Clocks spec 8, K14)

    [Fact] // K14 / UI Standard 11: every ClockEvents name is module.entity.transition and is one of the registry names
    public void PEN01_GivenClockEvents_WhenRead_ThenRegistryNamesOnly()
    {
        var consts = typeof(ClockEvents).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToList();
        string[] registry = ["clocks.template.created", "clocks.template.versioned", "clocks.template.retired"];
        Assert.All(consts, n => Assert.Matches("^[a-z]+\\.[a-z_]+\\.[a-z_]+$", n));
        Assert.All(consts, n => Assert.Contains(n, registry));
        Assert.Equal(registry.Order(StringComparer.Ordinal), consts.Order(StringComparer.Ordinal));
        Assert.Equal(registry.Order(StringComparer.Ordinal), ClockEvents.All.Order(StringComparer.Ordinal));
    }
}
