using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 4 round R8 structural checks (projects WOM-61..63; Functional Spec Projects v1 sections 3, 5, 8, 9; forks K147-K151, K154).
/// The project constants class did not exist when this was written: it is found by NAME (ProjectEvents or ProjectsEvents) through reflection on
/// the module assemblies, and sources are read from disk, so this file compiles today and the checks fail red until the round exists.
/// 1. Every R8 contract route (R8Support.cs J1, QA proposal - the spec names none) exists once, is not public and carries Requires(projects, verb);
///    no DELETE route under /api/v1/projects.
/// 2. One constants class holds exactly the nine spec 9 names, each module.entity.transition; the literals appear only in that class across
///    backend/src (registry rule, Run 3 had 23 mismatched literals); the frontend audit filter knows the entity type project.
/// 3. app.project in M056 has no stored roll-up column (D23, K148: read time only).
/// 4. The projects area and its four verbs in all four places (AreaActions, system-seed.json, TenantProvisioning AllAreas and UpgradeAreas) with
///    the spec 8 baselines (Planner view/create/edit, Supervisor adds administer, Technician none); record type project retained (purge false).
/// </summary>
public sealed class Run4RoundR8Tests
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

    private static List<string> SourceFiles(string root) =>
        !Directory.Exists(root)
            ? []
            : Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase) || s.Equals("obj", StringComparison.OrdinalIgnoreCase))).ToList();

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    // ============================================================================ 1. routes and permissions (contract J1)

    private const string P = "^/api/v1/projects";
    private const string Param = @"/\{[A-Za-z]+(:guid)?\}";

    public static TheoryData<string, string, string> Routes => new()
    {
        { "GET", P + "$", Actions.View },
        { "POST", P + "$", Actions.Create },
        { "GET", P + Param + "$", Actions.View },
        { "PUT", P + Param + "$", Actions.Edit },
        { "POST", P + Param + "/transition$", Actions.Edit }, // hold, resume, close, cancel check projects.administer in the handler (403; ProjectRollupTests WOM63_AC4)
        { "POST", P + Param + "/orders$", Actions.Edit },
        { "POST", P + Param + "/orders/remove$", Actions.Edit },
        { "GET", P + Param + "/rollup$", Actions.View },
        { "GET", P + Param + "/progress$", Actions.View },
    };

    [Theory] // contract J1 / spec 8 (RS roles): each projects route exists once, is not public and carries Requires(projects, verb)
    [MemberData(nameof(Routes))]
    public async Task J1_GivenApiHost_WhenRouteEnumerated_ThenExistsOnceWithContractPermission(string method, string pattern, string action)
    {
        var endpoints = await EndpointsAsync();

        var e = endpoints.Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();

        Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count}: {string.Join(", ", e.Select(Raw))})");
        Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
        Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        var perm = e[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(perm is not null, $"{method} {pattern} carries Requires(projects, {action})");
        Assert.Equal(Areas.Projects, perm!.Area);
        Assert.Equal(action, perm.Action);
    }

    [Fact] // spec 3.3 / R-J1: no DELETE route under /api/v1/projects (projects are closed or cancelled; membership is removed by unlinking)
    public async Task Spec3_GivenApiHost_WhenProjectRoutesEnumerated_ThenNoDelete()
    {
        var endpoints = (await EndpointsAsync()).Where(x => Regex.IsMatch(Raw(x), P + "(/|$)")).ToList();

        Assert.NotEmpty(endpoints); // detector control
        Assert.DoesNotContain(endpoints, x => Is(x, "DELETE"));
    }

    // ============================================================================ 2. audit names (spec 9, registry EXACT)

    private static readonly string[] Spec9 =
    [
        "projects.project.created", "projects.project.edited", "projects.project.activated", "projects.project.held", "projects.project.closed",
        "projects.project.cancelled", "projects.membership.added", "projects.membership.removed", "projects.export.created",
    ];

    private static Type? EventsType()
    {
        _ = typeof(Program); // the API host references the modules: their assemblies are next to the test
        foreach (var asm in new[] { "Wrenchwell.Modules.Work.Contracts", "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Projects.Contracts", "Wrenchwell.Modules.Projects" })
        {
            try
            {
                var t = Assembly.Load(asm).GetTypes().FirstOrDefault(x => x.Name is "ProjectEvents" or "ProjectsEvents");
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

    [Fact] // spec 9 / K147 (RS audit): one constants class (ProjectEvents) holds exactly the nine registry names, each three-segment module.entity.transition; no projects.costline.class_changed or projects.project.reopened (not in the registry)
    public void Spec9_GivenProjectEvents_WhenReflected_ThenExactlyTheNineRegistryNames()
    {
        var t = EventsType();

        Assert.True(t is not null, "no ProjectEvents constants class yet (spec 9; Work.Contracts or a Projects module)");
        var names = ConstStrings(t!);
        Assert.Equal(Spec9.Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
        Assert.All(names, n => Assert.Matches(@"^[a-z]+\.[a-z_]+\.[a-z_]+$", n));
    }

    [Fact] // registry rule (Run 3 had 23 mismatched literals): the nine projects audit strings appear as literals only in their constants class across backend/src (detector control: exactly one owner)
    public void Spec9_GivenBackendSource_WhenScanned_ThenProjectEventLiteralsOnlyInConstantsClass()
    {
        var owners = new List<string>();
        var strays = new List<string>();
        foreach (var file in SourceFiles(Src))
        {
            var text = File.ReadAllText(file);
            var hits = Spec9.Where(n => text.Contains('"' + n + '"', StringComparison.Ordinal)).ToList();
            if (hits.Count == 0) continue;
            if (Regex.IsMatch(text, @"\bclass\s+Projects?Events\b")) owners.Add(file);
            else strays.Add($"{Path.GetRelativePath(Src, file)}: {string.Join(", ", hits)}");
        }

        Assert.True(owners.Count == 1, $"the names are declared in one ProjectEvents class ({owners.Count} found)");
        Assert.True(strays.Count == 0, "registry literals outside ProjectEvents (use the constants): " + string.Join("; ", strays));
    }

    [Fact] // spec 9 last line: the audit screen's entity-type filter offers project (membership rows are written against the project, spec 6.1)
    public void Spec9_GivenAuditFilter_WhenRead_ThenProjectEntityType()
    {
        var file = Path.Combine(RepoPaths.Backend, "..", "frontend", "src", "app", "features", "audit", "audit.ts");
        var list = Regex.Match(File.ReadAllText(file), @"AUDIT_ENTITY_TYPES\s*=\s*\[[^\]]*\]").Value;

        Assert.NotEmpty(list); // detector control
        Assert.Contains("'project'", list, StringComparison.Ordinal);
    }

    // ============================================================================ 3. no stored totals (D23, K148)

    [Fact] // D23 / K148: the CREATE TABLE app.project of the migrations stores no roll-up (no total, actual, sum, progress, labour, downtime or member count column); the planned fields are the only figures
    public void K148_GivenMigrations_WhenProjectTableRead_ThenNoStoredTotalsColumn()
    {
        var sql = string.Concat(Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "*.sql").Order(StringComparer.Ordinal).Select(File.ReadAllText));
        var table = Regex.Match(sql, @"CREATE TABLE app\.project \((.*?)\n\);", RegexOptions.Singleline);

        Assert.True(table.Success, "a migration creates app.project");
        var columns = table.Groups[1].Value.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Select(l => l.Split(' ')[0]).ToList();
        Assert.Contains("planned_budget_cost", columns); // detector control
        Assert.DoesNotContain(columns, c => Regex.IsMatch(c, "total|actual|sum|rollup|roll_up|progress|percent|labor|labour|downtime|other_cost|parts_cost|member_count|order_count"));
        Assert.DoesNotMatch(@"ALTER TABLE app\.project ADD COLUMN [a-z_]*(total|actual|sum|progress|labor|downtime)", sql);
    }

    // ============================================================================ 4. four places, baselines, record type (spec 8, 5.1)

    [Fact] // spec 8 / K147: the projects area and its four verbs in the registry (AreaActions), the seed (permission_areas, area_actions), provisioning (AllAreas) and the upgrade path (UpgradeAreas); Planner holds view/create/edit, Supervisor adds administer, the Technician block names no projects verb
    public void Spec8_GivenBuild_WhenPermissionPlacesRead_ThenProjectsVerbsInAllFourWithBaselines()
    {
        string[] verbs = ["view", "create", "edit", "administer"];
        Assert.Equal(verbs, AreaActions.Of(Areas.Projects));

        using var doc = Seed();
        Assert.Contains("projects", doc.RootElement.GetProperty("permission_areas").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(verbs, doc.RootElement.GetProperty("area_actions").GetProperty("projects").EnumerateArray().Select(x => x.GetString()!));

        var provisioning = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Tenancy", "TenantProvisioning.cs"));
        Assert.Contains("A.Projects", Regex.Match(provisioning, @"IEnumerable<string> AllAreas\(\)\s*=>[^;]+;", RegexOptions.Singleline).Value, StringComparison.Ordinal);
        Assert.Contains("A.Projects", Regex.Match(provisioning, @"UpgradeAreas\s*=[^;]+;", RegexOptions.Singleline).Value, StringComparison.Ordinal);
        Assert.Contains("(A.Projects, [View, Create, Edit])", provisioning, StringComparison.Ordinal); // Planner
        Assert.Contains("(A.Projects, [View, Create, Edit, Administer])", provisioning, StringComparison.Ordinal); // Supervisor
        var technician = Regex.Match(provisioning, @"\[BaselineRoles\.Technician\].*?\[BaselineRoles\.[A-Za-z]+\]", RegexOptions.Singleline).Value;
        Assert.NotEmpty(technician); // detector control
        Assert.DoesNotContain("A.Projects", technician, StringComparison.Ordinal);
    }

    [Fact] // spec 5.1 / R-J1 / D25: record type project (app.project) is retained, purge false
    public void Spec5_GivenSystemSeed_WhenRecordTypesRead_ThenProjectRetained()
    {
        using var doc = Seed();
        var rt = doc.RootElement.GetProperty("record_types").EnumerateArray().SingleOrDefault(r => r.GetProperty("code").GetString() == "project");

        Assert.True(rt.ValueKind == JsonValueKind.Object, "record type project is seeded");
        Assert.Equal("app.project", rt.GetProperty("table").GetString());
        Assert.False(rt.GetProperty("purge").GetBoolean());
    }
}
