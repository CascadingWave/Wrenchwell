using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 9 round R1a (calculation registry: PEN-06, PEN-08, PEN-09, AM-03-AC1) structural checks, red first (QA). Comments are stripped before
/// source and SQL are matched, so a rule explained in a comment but missing in code fails. Every scanner has a control proving it can fail.
/// QA decisions (each lives here once):
/// S1. PEN-06-AC5 detector control: the "fixture project" Wrenchwell.Modules.Automation.Fixture is a SYNTHETIC csproj text handed to the same
///     closure function that reads the real tree (lighter than a fixture project in the solution, and it cannot leak into a build); a second
///     synthetic pair proves the closure is transitive (fixture -> middle Contracts -> Calculations.Contracts).
/// S2. "Any project with Ai in its name" = a dotted name segment that is "Ai" or starts with "Ai" followed by an upper-case letter
///     (Wrenchwell.Modules.Ai, Wrenchwell.Modules.AiAssist); none exists today, the rule is ready for one.
/// S3. K510: Packs.Contracts exposes no interface whose name contains Calculat, Due or DeadlineClock, and no interface member named Calculate or
///     ComputeDue (IReadingCalculationExtension and IDeadlineClockExtension are removed); ICalculation is not an IPackExtension, so
///     PackRegistry.All&lt;ICalculation&gt;() cannot even be written (the compile-time form of "is empty").
/// S4. Routes and verbs are the Developer brief's (all /api/v1, area calculations; POST /calculations/runs also RequiresOperationId).
/// S5. Migration M084 creates app.calc_parameter_set, app.calc_run and app.calc_recompute_request (one file, number assigned at Gate 3).
/// </summary>
public sealed class Run9RoundR1CalcTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string StripCs(string cs) =>
        Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/|""(?:\\.|[^""\\])*""", string.Empty, RegexOptions.Singleline);

    private static string StripSql(string sql) => Regex.Replace(sql.Replace("\r\n", "\n", StringComparison.Ordinal), @"--[^\n]*", string.Empty);

    private static IEnumerable<string> CsFiles(string dir) =>
        Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(d => d is "bin" or "obj"))
            : [];

    private const string CalcImpl = "Wrenchwell.Modules.Calculations";
    private const string CalcContracts = "Wrenchwell.Modules.Calculations.Contracts";

    // ============================================================================ PEN-06-AC5 (1): project-reference closure (RS no-path)

    /// <summary>The ProjectReference names (file name without extension) of a csproj text.</summary>
    public static IReadOnlyList<string> References(string csprojXml) =>
        [.. XDocument.Parse(csprojXml).Descendants("ProjectReference")
            .Select(r => Path.GetFileNameWithoutExtension(((string?)r.Attribute("Include") ?? string.Empty).Replace('\\', '/')))];

    /// <summary>
    /// The transitive ProjectReference closure of <paramref name="root"/> (excluding the root), each csproj text read through
    /// <paramref name="read"/> (null = unknown project, a leaf). The same function scans the real tree and the synthetic fixture (S1).
    /// </summary>
    public static HashSet<string> Closure(string root, Func<string, string?> read)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>([root]);
        while (stack.Count > 0)
        {
            var p = stack.Pop();
            var xml = read(p);
            if (xml is null) continue;
            foreach (var r in References(xml))
                if (seen.Add(r)) stack.Push(r);
        }

        seen.Remove(root);
        return seen;
    }

    /// <summary>The no-path finding for one root: the Calculations projects reached through its closure.</summary>
    public static List<string> NoPathFindings(string root, Func<string, string?> read) =>
        [.. Closure(root, read).Where(p => p is CalcImpl or CalcContracts).Select(p => $"{root} -> {p}")];

    private static string? ReadReal(string project)
    {
        var path = Path.Combine(Src, project, project + ".csproj");
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public static bool IsAiName(string project) => project.Split('.').Any(s => s == "Ai" || (s.Length > 2 && s.StartsWith("Ai", StringComparison.Ordinal) && char.IsUpper(s[2])));

    private static List<string> NoPathRoots()
    {
        var all = Directory.GetDirectories(Src).Select(Path.GetFileName).Where(n => n is not null).Cast<string>().ToList();
        return [.. all.Where(n => n.StartsWith("Wrenchwell.Modules.Automation", StringComparison.Ordinal) || n.StartsWith("Wrenchwell.Modules.Rules", StringComparison.Ordinal) || IsAiName(n))
            .Where(n => ReadReal(n) is not null)];
    }

    [Fact] // PEN-06-AC5 (1) / RS no-path: the transitive project-reference closure of Automation, Rules (and their Contracts) and any Ai-named project contains neither Calculations project
    public void PEN06_AC5_1_GivenAutomationRulesAiProjects_WhenClosureRead_ThenNoCalculationsProject()
    {
        var roots = NoPathRoots();
        Assert.True(roots.Count >= 4, $"the Automation and Rules projects and their Contracts are scanned (found {string.Join(", ", roots)})"); // detector control
        Assert.Contains("Wrenchwell.Modules.Automation", roots);
        Assert.Contains("Wrenchwell.Modules.Rules.Contracts", roots);

        var findings = roots.SelectMany(r => NoPathFindings(r, ReadReal)).ToList();
        Assert.True(findings.Count == 0, "a reference path from Automation, Rules or AI to the Calculations module: " + string.Join("; ", findings));
    }

    [Fact] // PEN-06-AC5 detector control (S1): the fixture project Wrenchwell.Modules.Automation.Fixture referencing the Calculations module makes test (1) fail, directly and transitively
    public void PEN06_AC5_1_Control_GivenFixtureProjectReferencingCalculations_WhenClosureRead_ThenFound()
    {
        const string fixture = "Wrenchwell.Modules.Automation.Fixture";
        var synthetic = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [fixture] = "<Project><ItemGroup><ProjectReference Include=\"../Wrenchwell.SharedKernel/Wrenchwell.SharedKernel.csproj\" />"
                + "<ProjectReference Include=\"..\\Wrenchwell.Modules.Calculations\\Wrenchwell.Modules.Calculations.csproj\" /></ItemGroup></Project>",
            ["Wrenchwell.Modules.Automation.Fixture2"] = "<Project><ItemGroup><ProjectReference Include=\"../Wrenchwell.Modules.Middle.Contracts/Wrenchwell.Modules.Middle.Contracts.csproj\" /></ItemGroup></Project>",
            ["Wrenchwell.Modules.Middle.Contracts"] = "<Project><ItemGroup><ProjectReference Include=\"../Wrenchwell.Modules.Calculations.Contracts/Wrenchwell.Modules.Calculations.Contracts.csproj\" /></ItemGroup></Project>",
        };
        string? Read(string p) => synthetic.TryGetValue(p, out var x) ? x : ReadReal(p);

        Assert.Contains($"{fixture} -> {CalcImpl}", NoPathFindings(fixture, Read));
        Assert.Contains($"{fixture} -> {CalcContracts}", NoPathFindings(fixture, Read)); // through the real Calculations csproj (transitive on disk)
        Assert.Equal(["Wrenchwell.Modules.Automation.Fixture2 -> " + CalcContracts], NoPathFindings("Wrenchwell.Modules.Automation.Fixture2", Read));
        Assert.True(IsAiName("Wrenchwell.Modules.Ai") && IsAiName("Wrenchwell.Modules.AiAssist.Contracts") && !IsAiName("Wrenchwell.Modules.Maintenance"), "S2 Ai-name rule");
    }

    // ============================================================================ PEN-06-AC5 (2): no type of those assemblies refers to a Calculations type

    private static readonly string[] NoPathAssemblies = ["Wrenchwell.Modules.Automation", "Wrenchwell.Modules.Automation.Contracts", "Wrenchwell.Modules.Rules", "Wrenchwell.Modules.Rules.Contracts"];

    private static IEnumerable<Type> Expand(Type? t)
    {
        if (t is null) yield break;
        yield return t;
        if (t.HasElementType)
            foreach (var x in Expand(t.GetElementType()))
                yield return x;
        if (t.IsGenericType)
            foreach (var g in t.GetGenericArguments())
            foreach (var x in Expand(g))
                yield return x;
    }

    /// <summary>Every (type, member) of <paramref name="asm"/> whose signature or base names a type of the Calculations namespaces, plus assembly references to them.</summary>
    public static List<string> CalcTypeRefs(Assembly asm)
    {
        var hits = new List<string>();
        hits.AddRange(asm.GetReferencedAssemblies().Where(a => a.Name is CalcImpl or CalcContracts).Select(a => $"{asm.GetName().Name} references assembly {a.Name}"));
        Type[] types;
        try
        {
            types = asm.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = [.. e.Types.Where(t => t is not null).Cast<Type>()];
        }

        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        static bool IsCalc(Type x) => x.Namespace is { } ns && (ns == CalcImpl || ns.StartsWith(CalcImpl + ".", StringComparison.Ordinal));
        foreach (var t in types)
        {
            var used = new List<Type?> { t.BaseType };
            used.AddRange(t.GetInterfaces());
            used.AddRange(t.GetFields(all).Select(f => f.FieldType));
            used.AddRange(t.GetProperties(all).Select(p => p.PropertyType));
            foreach (var m in t.GetMethods(all))
            {
                used.Add(m.ReturnType);
                used.AddRange(m.GetParameters().Select(p => p.ParameterType));
            }

            foreach (var c in t.GetConstructors(all)) used.AddRange(c.GetParameters().Select(p => p.ParameterType));
            hits.AddRange(used.SelectMany(Expand).Where(IsCalc).Select(x => $"{t.FullName} uses {x.FullName}").Distinct(StringComparer.Ordinal));
        }

        return hits;
    }

    private static Assembly? TryLoad(string name)
    {
        _ = typeof(Program);
        try
        {
            return Assembly.Load(name);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    [Fact] // PEN-06-AC5 (2): no type of the Automation, Rules (and Contracts) or any Ai-named assembly refers to a Calculations type, and none references a Calculations assembly
    public void PEN06_AC5_2_GivenAutomationRulesAssemblies_WhenTypesScanned_ThenNoCalculationsType()
    {
        var names = NoPathAssemblies.Concat(Directory.GetFiles(AppContext.BaseDirectory, "Wrenchwell.*.dll").Select(Path.GetFileNameWithoutExtension).Where(n => n is not null && IsAiName(n)).Cast<string>())
            .Distinct(StringComparer.Ordinal).ToList();
        var loaded = names.Select(TryLoad).Where(a => a is not null).Cast<Assembly>().ToList();
        Assert.True(loaded.Count >= 4, $"the Automation and Rules assemblies load ({loaded.Count})"); // detector control

        var hits = loaded.SelectMany(CalcTypeRefs).ToList();
        Assert.True(hits.Count == 0, "Calculations types reachable from Automation, Rules or AI: " + string.Join("; ", hits.Take(20)));
    }

    [Fact] // control: the type scanner finds the Calculations references the Hosting registration really has (the scanner can fail)
    public void PEN06_AC5_2_Control_GivenHostingAssembly_WhenTypesScanned_ThenCalculationsTypesFound()
    {
        var hosting = TryLoad("Wrenchwell.Hosting");
        Assert.NotNull(hosting);
        Assert.NotEmpty(CalcTypeRefs(hosting!));
    }

    // ============================================================================ PEN-06-AC5 (3): the automation action catalogue has no calculation kind

    [Fact] // PEN-06-AC5 (3): the closed action catalogue (AutomationCatalogData.Actions: notify, assign, set_field, create_work_order) has no calculation kind, and no trigger event is a calculation event
    public void PEN06_AC5_3_GivenAutomationCatalogue_WhenRead_ThenNoCalculationKindOrTrigger()
    {
        var asm = TryLoad("Wrenchwell.Modules.Automation");
        Assert.NotNull(asm);
        var data = asm!.GetType("Wrenchwell.Modules.Automation.AutomationCatalogData");
        Assert.True(data is not null, "AutomationCatalogData exists");
        var actions = (System.Collections.IEnumerable?)(data!.GetField("Actions", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? data.GetProperty("Actions", BindingFlags.Public | BindingFlags.Static)?.GetValue(null));
        Assert.NotNull(actions);
        var kinds = actions!.Cast<object>().Select(a => (string)a.GetType().GetProperty("Kind")!.GetValue(a)!).ToList();
        Assert.True(kinds.Count >= 4, $"the four existing actions are read ({string.Join(", ", kinds)})"); // detector control
        Assert.Contains("notify", kinds);
        Assert.DoesNotContain(kinds, k => k.Contains("calc", StringComparison.OrdinalIgnoreCase));

        var triggers = TryLoad("Wrenchwell.Modules.Automation.Contracts")!.GetType("Wrenchwell.Modules.Automation.Contracts.AutomationTriggerEvents")!
            .GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Contains("synthetic.workorder.overdue", triggers); // detector control
        Assert.DoesNotContain(triggers, t => t.StartsWith("calculations.", StringComparison.Ordinal) || t.StartsWith(CalcEventCodes.Prefix, StringComparison.Ordinal));
    }

    // ============================================================================ PEN-06-AC5 (4): every /calculations route .Requires(Areas.Calculations, ...)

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

    public static TheoryData<string, string, string> CalcRoutes() => new()
    {
        { "GET", "/api/v1/calculations", Actions.View },
        { "GET", "/api/v1/calculations/parameter-sets", Actions.View },
        { "POST", "/api/v1/calculations/parameter-sets", Actions.Edit },
        { "POST", "/api/v1/calculations/parameter-sets/{}/approve", Actions.Approve },
        { "POST", "/api/v1/calculations/parameter-sets/{}/withdraw", Actions.Edit },
        { "POST", "/api/v1/calculations/runs", Actions.Create },
        { "POST", "/api/v1/calculations/runs/{}/supersede", Actions.Create },
        { "GET", "/api/v1/calculations/runs", Actions.View },
        { "GET", "/api/v1/calculations/runs/{}", Actions.View },
        { "POST", "/api/v1/calculations/runs/{}/replay", Actions.View },
        { "GET", "/api/v1/calculations/recompute-requests", Actions.Administer },
    };

    [Theory] // PEN-06-AC5 (4) / spec 5: each calculations route exists once and carries .Requires(Areas.Calculations, the stated verb)
    [MemberData(nameof(CalcRoutes))]
    public async Task PEN06_AC5_4_GivenCalculationsRoute_WhenEnumerated_ThenRequiresCalculationsArea(string method, string route, string verb)
    {
        var hit = (await EndpointsAsync()).Where(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && Methods(e).Contains(method, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.True(hit.Count == 1, $"{method} {route}: exactly one endpoint, found {hit.Count}");
        var p = hit[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(p is not null, $"{method} {route}: carries .Requires(area, verb)");
        Assert.Equal(Areas.Calculations, p!.Area);
        Assert.Equal(verb, p.Action);
    }

    [Fact] // PEN-06-AC5 (4): EVERY route under /api/v1/calculations requires the calculations area (none is SignedIn-only, public or of another area); POST /calculations/runs requires X-Client-Operation-Id
    public async Task PEN06_AC5_4_GivenAllCalculationsRoutes_WhenEnumerated_ThenAllInCalculationsArea()
    {
        var endpoints = await EndpointsAsync();
        Assert.True(endpoints.Count > 100, "the API's endpoints are enumerated"); // detector control
        var calc = endpoints.Where(e => (e.RoutePattern.RawText ?? string.Empty).StartsWith("/api/v1/calculations", StringComparison.Ordinal)).ToList();
        Assert.True(calc.Count >= 11, $"the calculations routes exist ({calc.Count})");
        var wrong = calc.Where(e => e.Metadata.GetMetadata<RequirePermissionAttribute>()?.Area != Areas.Calculations).Select(e => e.RoutePattern.RawText).ToList();
        Assert.True(wrong.Count == 0, "calculations routes outside the calculations area: " + string.Join(", ", wrong));

        var run = calc.Single(e => Norm(e.RoutePattern.RawText!) == "/api/v1/calculations/runs" && Methods(e).Contains("POST"));
        Assert.True(run.Metadata.Any(m => m.GetType().Name == "RequiresOperationIdAttribute"), "POST /calculations/runs carries .RequiresOperationId()");
    }

    // ============================================================================ PEN-06-AC5 (5) / K510: Packs.Contracts has no calculation interface

    public static List<string> PackCalcFindings(IEnumerable<Type> types)
    {
        var found = new List<string>();
        foreach (var t in types.Where(t => t.IsInterface))
        {
            if (Regex.IsMatch(t.Name, "Calculat|Due|DeadlineClock")) found.Add($"interface {t.FullName}");
            found.AddRange(t.GetMethods().Where(m => m.Name is "Calculate" or "ComputeDue").Select(m => $"{t.FullName}.{m.Name}"));
        }

        return found;
    }

    [Fact] // PEN-06-AC5 (5) / K510 / SAF-K1-14: Packs.Contracts exposes no calculation or due-date interface (IReadingCalculationExtension and IDeadlineClockExtension are removed), and ICalculation is not a pack extension
    public void PEN06_AC5_5_GivenPacksContracts_WhenScanned_ThenNoCalculationInterface()
    {
        var types = typeof(IPackExtension).Assembly.GetTypes();
        Assert.Contains(types, t => t.Name == "IMaximumIntervalExtension"); // detector control: the scan reads the real interfaces
        var findings = PackCalcFindings(types);
        Assert.True(findings.Count == 0, "pack calculation seams (D2, PK1: a pack never ships calculation code): " + string.Join(", ", findings));
        Assert.False(typeof(IPackExtension).IsAssignableFrom(typeof(ICalculation)), "ICalculation is not an IPackExtension (PackRegistry.All<ICalculation>() cannot exist)");
        Assert.DoesNotContain(typeof(RatioAnnualizedV1).GetInterfaces(), i => i == typeof(IPackExtension));
    }

    [Fact] // control: the pack-interface scanner flags a calculation interface and a ComputeDue member
    public void PEN06_AC5_5_Control_GivenCalculationInterfaces_WhenScanned_ThenFlagged()
    {
        Assert.NotEmpty(PackCalcFindings([typeof(ICalculation)]));
        Assert.Empty(PackCalcFindings([typeof(IPackExtension)]));
    }

    // ============================================================================ PEN-06-AC5 (6): all ICalculation implementations are in the Calculations assembly

    [Fact] // PEN-06-AC5 (6) / D2: every ICalculation implementation in the product assemblies lives in Wrenchwell.Modules.Calculations (no pack, rule, AI or other module ships one)
    public void PEN06_AC5_6_GivenProductAssemblies_WhenScanned_ThenICalculationOnlyInCalculations()
    {
        _ = typeof(Program);
        var impls = new List<Type>();
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "Wrenchwell.*.dll").Where(f => !Path.GetFileName(f).StartsWith("Wrenchwell.Tests.", StringComparison.Ordinal)))
        {
            Assembly asm;
            try
            {
                asm = Assembly.Load(AssemblyName.GetAssemblyName(file));
            }
            catch (Exception e) when (e is BadImageFormatException or FileLoadException or FileNotFoundException)
            {
                continue;
            }

            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.Where(t => t is not null).Cast<Type>()];
            }

            impls.AddRange(types.Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ICalculation).IsAssignableFrom(t)));
        }

        Assert.True(impls.Count >= 3, $"the shipped calculations are found ({impls.Count})"); // detector control
        var outside = impls.Where(t => t.Assembly.GetName().Name != CalcImpl).Select(t => $"{t.FullName} in {t.Assembly.GetName().Name}").ToList();
        Assert.True(outside.Count == 0, "ICalculation implementations outside the Calculations assembly: " + string.Join(", ", outside));
    }

    // ============================================================================ PEN-08-AC5: no binary floating point in stock or calculation code

    public static List<string> FloatHits(IEnumerable<(string Path, string Text)> files) =>
        [.. files.Where(f => Regex.IsMatch(StripCs(f.Text), @"\b(double|float|Double|Single)\b")).Select(f => f.Path)];

    [Fact] // PEN-08-AC5 / D3: no double or float type in the Calculations module, its Contracts, Inventory and Purchasing sources (the INV01_AC6 scan extended)
    public void PEN08_AC5_GivenStockAndCalculationSources_WhenScanned_ThenNoFloatingPoint()
    {
        // Run 14 R1 (F1312, RR5, RR7; disclosed amendment): the Refrigerant projects and the Run 14 hand-written entity files join the scan; the rule is unchanged
        var dirs = new[] { "Wrenchwell.Modules.Calculations*", "Wrenchwell.Modules.Inventory*", "Wrenchwell.Modules.Purchasing*", "Wrenchwell.Modules.Refrigerant*" }.SelectMany(p => Directory.GetDirectories(Src, p)).ToList();
        Assert.Contains(dirs, d => Path.GetFileName(d) == CalcContracts);
        var run14Entities = Directory.Exists(Path.Combine(Src, "Wrenchwell.Data", "HandWritten")) ? Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Data", "HandWritten"), "Run14*.cs") : [];
        var files = dirs.SelectMany(CsFiles).Concat(run14Entities).Select(f => (Path: Path.GetRelativePath(Src, f), Text: File.ReadAllText(f))).ToList();
        Assert.Contains(files, f => f.Path.StartsWith(CalcImpl + Path.DirectorySeparatorChar, StringComparison.Ordinal)); // detector control: the Calculations sources are read

        var hits = FloatHits(files);
        Assert.True(hits.Count == 0, "binary floating point in: " + string.Join(", ", hits));
    }

    [Fact] // PEN-08-AC5 detector control: a planted fixture file with a double makes the scan fail; the word in a comment or a string does not
    public void PEN08_AC5_Control_GivenPlantedDouble_WhenScanned_ThenFails()
    {
        (string, string)[] planted =
        [
            ("Wrenchwell.Modules.Calculations/Planted.cs", "public static class Planted { public static double Rate(decimal a) => (double)a; }"),
            ("Wrenchwell.Modules.Calculations/Clean.cs", "// no double here\npublic static class Clean { public const string Note = \"float\"; public static decimal Rate(decimal a) => a; }"),
        ];
        Assert.Equal(["Wrenchwell.Modules.Calculations/Planted.cs"], FloatHits(planted));
    }

    // ============================================================================ audit events: 11 constants, catalogued

    private static readonly string[] CalcEventNames =
    [
        "calculations.parameterset.drafted", "calculations.parameterset.approved", "calculations.parameterset.withdrawn", "calculations.parameterset.superseded",
        "calculations.run.completed", "calculations.run.superseded", "calculations.run.replayed", "calculations.run.refused", "calculations.event.emitted",
        "calculations.recompute.requested", "calculations.recompute.completed",
    ];

    public static TheoryData<string> CalcEvents() => new(CalcEventNames);

    private static string Catalog => File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));

    [Theory] // spec 7 / RS audit: each of the 11 calculation events is a CalculationEvents constant (three segments) and backticked in docs/audit/event-catalog.md
    [MemberData(nameof(CalcEvents))]
    public void PEN06_Events_GivenCalculationEvent_WhenScanned_ThenConstantAndCatalogued(string name)
    {
        var consts = typeof(CalculationEvents).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Contains(name, consts);
        Assert.Contains(name, CalculationEvents.All);
        Assert.Matches(@"^calculations\.[a-z]+(_[a-z]+)*\.[a-z]+(_[a-z]+)*$", name);
        Assert.True(Catalog.Contains($"`{name}`", StringComparison.Ordinal), $"{name}: listed (backticked) in docs/audit/event-catalog.md");
    }

    [Fact] // control: CalculationEvents.All is exactly the 11 names (no stray, no duplicate), and the catalog scan rejects an invented name
    public void PEN06_Events_Control_GivenRegistry_WhenCompared_ThenExactlyElevenAndScanCanFail()
    {
        Assert.Equal(CalcEventNames.Order(StringComparer.Ordinal), CalculationEvents.All.Order(StringComparer.Ordinal));
        Assert.Equal(CalculationEvents.All.Length, CalculationEvents.All.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("`reporting.export.created`", Catalog, StringComparison.Ordinal);
        Assert.DoesNotContain("`calculations.qa.no_such_event`", Catalog, StringComparison.Ordinal);
    }

    // ============================================================================ M084: registered, locked, the three tables

    private static Dictionary<string, string> LockEntries()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        return doc.RootElement.GetProperty("migrations").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.Ordinal);
    }

    private static string? M084File() => Directory.GetFiles(SqlDir, "M084_*.sql").SingleOrDefault();

    [Fact] // S5: M084 is one SQL file, registered in Migrations.cs (id <yyyyMMdd>000084_M084_<Name>) and in migrations.lock.json
    public void PEN06_M084_GivenMigrations_WhenRead_ThenRegisteredAndLocked()
    {
        var file = M084File();
        Assert.True(file is not null, "Migrations/Sql/M084_*.sql exists (one file)");
        var name = Path.GetFileNameWithoutExtension(file!);
        Assert.Matches($@"\[Migration\(""\d{{8}}000084_{Regex.Escape(name)}""\)\]", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")));
        Assert.True(LockEntries().ContainsKey("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(file)), "migrations.lock.json has the M084 entry");
    }

    /// <summary>The CREATE TABLE statement of app.<paramref name="table"/> (to its closing ";").</summary>
    private static string CreateOf(string sql, string table)
    {
        var m = Regex.Match(sql, $@"(?is)CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?app\.{table}\s*\(.*?\);");
        Assert.True(m.Success, $"M084 creates app.{table}");
        return m.Value;
    }

    [Theory] // spec 2 / conventions 2: each M084 table forces RLS with ww_tenant_isolation, keys (org_id, id), checks UUIDv7 ids, revokes PUBLIC and grants ww_app no DELETE
    [InlineData("calc_parameter_set")]
    [InlineData("calc_run")]
    [InlineData("calc_recompute_request")]
    public void PEN06_M084_GivenTable_WhenRead_ThenForceRlsKeyUuid7NoDelete(string table)
    {
        var file = M084File();
        Assert.True(file is not null, "M084 exists");
        var sql = StripSql(File.ReadAllText(file!));
        var create = CreateOf(sql, table);
        Assert.Matches(@"(?i)org_id\s+uuid\s+NOT\s+NULL", create);
        Assert.Matches(@"(?i)uuid_extract_version\(\s*id\s*\)\s*=\s*7", create);
        Assert.Matches($@"(?is)(CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?app\.{table}\s*\(.*?PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\))|(ALTER\s+TABLE\s+app\.{table}\s+ADD\s+CONSTRAINT\s+\w+\s+PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\))", sql);
        Assert.Matches($@"(?i)ALTER\s+TABLE\s+app\.{table}\s+ENABLE\s+ROW\s+LEVEL\s+SECURITY", sql);
        Assert.Matches($@"(?i)ALTER\s+TABLE\s+app\.{table}\s+FORCE\s+ROW\s+LEVEL\s+SECURITY", sql);
        Assert.Matches($@"(?is)CREATE\s+POLICY\s+ww_tenant_isolation\s+ON\s+app\.{table}\b", sql);
        Assert.Matches($@"(?i)REVOKE\s+ALL\s+ON\s+(TABLE\s+)?app\.{table}\s+FROM\s+PUBLIC", sql);
        Assert.DoesNotMatch($@"(?is)GRANT\s[^;]*\bDELETE\b[^;]*\bapp\.{table}\b", sql);
        Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN)\b|\bRENAME\s+(COLUMN|TO)\b", sql);
    }

    [Fact] // PEN-06-AC2 / AC3 / PEN-09: calc_run is append-only (ww_app SELECT and INSERT only, frozen trigger), refuses JSON numbers by CHECK, a run is superseded at most once; one recompute request per trigger run
    public void PEN06_M084_GivenCalcRun_WhenRead_ThenAppendOnlyNumberCheckAndUniqueKeys()
    {
        var file = M084File();
        Assert.True(file is not null, "M084 exists");
        var sql = StripSql(File.ReadAllText(file!));
        var grants = Regex.Matches(sql, @"(?is)GRANT\s+([^;]*?)\s+ON\s+(TABLE\s+)?app\.calc_run\s+TO\s+ww_app").Select(m => m.Groups[1].Value).ToList();
        Assert.True(grants.Count >= 1, "a GRANT on app.calc_run to ww_app");
        Assert.All(grants, g => Assert.DoesNotMatch(@"(?i)\b(UPDATE|DELETE|TRUNCATE|ALL)\b", g)); // SELECT, INSERT only
        Assert.Matches(@"(?is)CREATE\s+TRIGGER\s+tg_a_calc_run_frozen\b[^;]*\bUPDATE\b[^;]*\bON\s+app\.calc_run\b", sql);
        Assert.Matches(@"(?is)CHECK\s*\([^;]*jsonb_path_exists\s*\(\s*inputs\b", sql);
        Assert.Matches(@"(?is)CHECK\s*\([^;]*jsonb_path_exists\s*\(\s*results\b", sql);
        Assert.Matches(@"(?is)CREATE\s+UNIQUE\s+INDEX\s+\w+\s+ON\s+app\.calc_run\s*(USING\s+\w+\s*)?\(\s*org_id\s*,\s*supersedes_run_id\s*\)\s*WHERE\s+supersedes_run_id\s+IS\s+NOT\s+NULL", sql);
        Assert.Matches(@"(?is)(UNIQUE\s*\(\s*org_id\s*,\s*trigger_run_id\s*\))|(CREATE\s+UNIQUE\s+INDEX\s+\w+\s+ON\s+app\.calc_recompute_request\s*\(\s*org_id\s*,\s*trigger_run_id\s*\))", sql);
    }

    [Fact] // control: the M084 matchers fail on planted SQL that grants UPDATE on calc_run and has no number CHECK
    public void PEN06_M084_Control_GivenPlantedSql_WhenMatched_ThenRefused()
    {
        const string planted = "CREATE TABLE app.calc_run (org_id uuid NOT NULL, id uuid NOT NULL, inputs jsonb);\nGRANT SELECT, INSERT, UPDATE ON app.calc_run TO ww_app;";
        var grants = Regex.Matches(planted, @"(?is)GRANT\s+([^;]*?)\s+ON\s+(TABLE\s+)?app\.calc_run\s+TO\s+ww_app").Select(m => m.Groups[1].Value).ToList();
        Assert.Single(grants);
        Assert.Matches(@"(?i)\b(UPDATE|DELETE|TRUNCATE|ALL)\b", grants[0]);
        Assert.DoesNotMatch(@"(?is)CHECK\s*\([^;]*jsonb_path_exists\s*\(\s*inputs\b", planted);
    }

    // ============================================================================ AM-03-AC1: the PMS-05 row and entry carry the amended wording

    private const string NewExample = "a stored calculation result";
    private const string NewSentence = "An event can be emitted by a registered calculation (PEN-07).";
    private const string OldExample = "a refrigerant addition";

    /// <summary>The AM-03 doc findings over the module B text, the PMS-05 entry text and the Run 9 amendment log text (empty = amended).</summary>
    public static List<string> Am03Findings(string moduleB, string entry, string log)
    {
        var f = new List<string>();
        var row = moduleB.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(l => l.TrimStart().StartsWith("| PMS-05 |", StringComparison.Ordinal)).ToList();
        if (row.Count != 1) f.Add($"module B has {row.Count} PMS-05 rows");
        foreach (var r in row)
        {
            if (!r.Contains(NewExample, StringComparison.Ordinal)) f.Add("row lacks the new example");
            if (!r.Contains(NewSentence, StringComparison.Ordinal)) f.Add("row lacks the new sentence");
            if (r.Contains(OldExample, StringComparison.Ordinal)) f.Add("row still has the old example");
        }

        if (!entry.Contains(NewExample, StringComparison.Ordinal)) f.Add("PMS-05.md lacks the new example");
        if (!entry.Contains(NewSentence, StringComparison.Ordinal)) f.Add("PMS-05.md lacks the new sentence");
        var logRows = log.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(l => l.Contains("AM-03", StringComparison.Ordinal)).ToList();
        if (!logRows.Any(l => l.Contains(OldExample, StringComparison.Ordinal) && l.Contains(NewExample, StringComparison.Ordinal)))
            f.Add("the amendment log has no AM-03 row with the before and after text");
        return f;
    }

    private static string Doc(params string[] parts)
    {
        var p = Path.Combine([RepoRoot, .. parts]);
        Assert.True(File.Exists(p), $"{string.Join('/', parts)} exists");
        return File.ReadAllText(p);
    }

    [Fact] // AM-03-AC1: module B's PMS-05 row and docs/requirements/entries/PMS-05.md say "a stored calculation result" and the PEN-07 sentence; the old example is gone from the row; the log has the AM-03 row
    public void AM03_AC1_GivenModuleBAndPms05_WhenScanned_ThenAmendedWording()
    {
        var findings = Am03Findings(
            Doc("docs", "requirements", "modules", "cmms-business-requirements-B-pm-and-scheduling.md"),
            Doc("docs", "requirements", "entries", "PMS-05.md"),
            Doc("docs", "requirements", "run9-amendment-log.md"));
        Assert.True(findings.Count == 0, "AM-03 wording: " + string.Join("; ", findings));
    }

    [Fact] // AM-03-AC1 detector control: a planted row with the old example makes the scan fail; the amended planted texts pass
    public void AM03_AC1_Control_GivenPlantedOldRow_WhenScanned_ThenFails()
    {
        const string oldRow = "| PMS-05 | **Event trigger:** an admin-defined event (for example a failure or a refrigerant addition) starts a PM or a deadline clock | Should | x | none |";
        const string newRow = "| PMS-05 | **Event trigger:** an admin-defined event (for example a failure or a stored calculation result) starts a PM or a deadline clock. An event can be emitted by a registered calculation (PEN-07). | Should | x | none |";
        const string entry = "Event trigger ... a stored calculation result ... An event can be emitted by a registered calculation (PEN-07).";
        const string log = "| AM-03 | PMS-05 | before: a refrigerant addition | after: a stored calculation result |";

        Assert.Contains("row still has the old example", Am03Findings(oldRow, entry, log));
        Assert.Contains("row lacks the new example", Am03Findings(oldRow, entry, log));
        Assert.Empty(Am03Findings(newRow, entry, log));
        Assert.Contains("the amendment log has no AM-03 row with the before and after text", Am03Findings(newRow, entry, "| AM-02 | other |"));
    }
}
