using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 4 round R1b structural checks (site time zone PLN-09, calendar exclusions PLN-08, deadline clocks PMS-21; fork K14; Clocks spec 8;
/// Planning spec 10).
/// 1. Every R1b route exists once, is not public and carries the contract permission (Requires area.action): scheduling.view /
///    scheduling.administer on the zone and exclusion routes; work_orders.view/edit/approve/correct/close on the clock routes (the withdraw
///    route needs an access marker; its verb is not fixed by the contract).
/// 2. No DELETE route under /api/v1/scheduling or /api/v1/work-orders/{id}/clocks (removal is retirement; clocks are closed, never deleted).
/// 3. Audit names: the site zone and exclusion events live in ONE constants class, Tenancy.Contracts SiteCalendarEvents (SchedulingEvents in
///    Scheduling.Contracts does not exist yet in R1b), with the exact registry names; the deadline clock reuses the existing workorders.clock.*
///    names (no new name in that family); the registry strings are written only in their constants class (no literal elsewhere in src).
/// CO-5 AC6 (no RetentionService change in R1) is a manual check at Gate 4, not a test. Red until the round exists.
/// </summary>
public sealed class Run4RoundR1bTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static readonly string[] SiteCalendarNames = ["scheduling.sitetimezone.changed", "scheduling.calendarexception.added", "scheduling.calendarexception.removed"];

    private static readonly string[] ClockFamily =
        ["workorders.clock.started", "workorders.clock.paused", "workorders.clock.resumed", "workorders.clock.stopped", "workorders.clock.breached", "workorders.clock.retargeted",
         // Run 14 R1 (disclosed amendment, F1371; F1345 approved at Gate 3): the provisional clock transitions of the pack clock port, written by Work
         "workorders.clock.provisional_started", "workorders.clock.provisional_decided"];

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

    private const string Site = @"^/api/v1/scheduling/sites/\{siteId(:guid)?\}";
    private const string Clock = @"^/api/v1/work-orders/\{id(:guid)?\}/clocks";
    private const string G = @"(:guid)?\}";

    // ============================================================================ 1. routes and permissions

    public static TheoryData<string, string, string?, string?> Routes => new()
    {
        // method, pattern, area, action (null = any access marker)
        { "GET", Site + "/time-zone$", Areas.Scheduling, Actions.View },
        { "POST", Site + "/time-zone/preview$", Areas.Scheduling, Actions.Administer },
        { "PUT", Site + "/time-zone$", Areas.Scheduling, Actions.Administer },
        { "GET", Site + "/exclusions$", Areas.Scheduling, Actions.View },
        { "POST", Site + "/exclusions$", Areas.Scheduling, Actions.Administer },
        { "POST", Site + @"/exclusions/\{id" + G + "/retire$", Areas.Scheduling, Actions.Administer },
        { "GET", Clock + "$", Areas.WorkOrders, Actions.View },
        { "POST", Clock + "$", Areas.WorkOrders, Actions.Edit },
        { "POST", Clock + @"/\{clockId" + G + "/extensions$", Areas.WorkOrders, Actions.Edit },
        { "POST", Clock + @"/\{clockId" + G + @"/extensions/\{extId" + G + "/decide$", Areas.WorkOrders, Actions.Approve },
        { "POST", Clock + @"/\{clockId" + G + @"/extensions/\{extId" + G + "/withdraw$", null, null },
        { "POST", Clock + @"/\{clockId" + G + "/corrections$", Areas.WorkOrders, Actions.Correct },
        { "POST", Clock + @"/\{clockId" + G + "/close$", Areas.WorkOrders, Actions.Close },
    };

    [Theory] // PLN-09 / PLN-08 / PMS-21 route contract (K5 Q1: scheduling.administer for zone and exclusion changes; CK-C3: existing work_orders verbs on clocks): each route exists once, is not public and carries its permission
    [MemberData(nameof(Routes))]
    public async Task R1b_GivenApiHost_WhenRouteEnumerated_ThenExistsOnceWithContractPermission(string method, string pattern, string? area, string? action)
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

    // ============================================================================ 2. no DELETE

    [Fact] // PLN-08 (removal is retirement) / PMS-21 (a clock is closed, never deleted) / WOM-49: no DELETE route under /api/v1/scheduling or the clock routes of a work order
    public async Task R1b_GivenApiHost_WhenRoutesEnumerated_ThenNoDeleteUnderSchedulingOrClocks()
    {
        var endpoints = await EndpointsAsync();

        var deletes = endpoints.Where(x => Is(x, "DELETE") && (Regex.IsMatch(Raw(x), @"^/api/v1/scheduling(/|$)") || Regex.IsMatch(Raw(x), Clock))).Select(Raw).ToList();

        Assert.True(deletes.Count == 0, "DELETE routes: " + string.Join(", ", deletes));
        // detector control: the scan sees the R1b GET routes it guards
        Assert.Contains(endpoints, x => Is(x, "GET") && Regex.IsMatch(Raw(x), @"^/api/v1/scheduling/"));
    }

    // ============================================================================ 3. audit names

    private static Type? SiteCalendarEventsType() => typeof(SiteDateMath).Assembly.GetType("Wrenchwell.Modules.Tenancy.Contracts.SiteCalendarEvents");

    private static Dictionary<string, string> ConstStrings(Type t) =>
        t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);

    [Fact] // K14 / Planning spec 10 / Clocks spec 8: SiteCalendarEvents (Tenancy.Contracts) holds exactly the three registry names, each three-segment module.entity.transition
    public void R1b_GivenSiteCalendarEvents_WhenRead_ThenExactRegistryNames()
    {
        var type = SiteCalendarEventsType();
        Assert.True(type is not null, "Wrenchwell.Modules.Tenancy.Contracts.SiteCalendarEvents exists (one constants class for the site zone and exclusion events)");

        var values = ConstStrings(type!).Values.ToHashSet(StringComparer.Ordinal);

        foreach (var name in SiteCalendarNames) Assert.Contains(name, values);
        foreach (var v in values) Assert.Matches(@"^[a-z]+\.[a-z_]+\.[a-z_]+$", v);
    }

    [Fact] // CK-C3 / Clocks spec 8: the deadline clock reuses the workorders.clock.* family; no new name in that family is declared anywhere in Work.Contracts
    public void R1b_GivenWorkContracts_WhenClockEventNamesRead_ThenOnlyTheExistingFamily()
    {
        Assert.Equal("workorders.clock.started", WorkOrderEvents.ClockStarted);
        Assert.Equal("workorders.clock.stopped", WorkOrderEvents.ClockStopped);
        Assert.Equal("workorders.clock.breached", WorkOrderEvents.ClockBreached);
        Assert.Equal("workorders.clock.retargeted", WorkOrderEvents.ClockRetargeted);

        var declared = typeof(WorkOrderEvents).Assembly.GetTypes().SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (Field: $"{f.DeclaringType!.Name}.{f.Name}", Value: (string)f.GetRawConstantValue()!))
            .Where(f => f.Value.StartsWith("workorders.clock.", StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(declared); // detector control
        var foreign = declared.Where(f => !ClockFamily.Contains(f.Value)).Select(f => $"{f.Field} = {f.Value}").ToList();
        Assert.True(foreign.Count == 0, "new workorders.clock.* names (reuse the family instead): " + string.Join(", ", foreign));
    }

    [Fact] // K14 (Run 3 had 23 mismatched literals): the three site calendar registry strings appear as literals only in SiteCalendarEvents, nowhere else in backend/src
    public void R1b_GivenBackendSource_WhenScanned_ThenSiteCalendarEventLiteralsOnlyInConstantsClass()
    {
        var files = Directory.EnumerateFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).ToList();
        var owners = new List<string>();
        var strays = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var hits = SiteCalendarNames.Where(n => text.Contains('"' + n + '"', StringComparison.Ordinal)).ToList();
            if (hits.Count == 0) continue;
            if (Regex.IsMatch(text, @"\bclass\s+SiteCalendarEvents\b")) owners.Add(file);
            else strays.Add($"{Path.GetRelativePath(Src, file)}: {string.Join(", ", hits)}");
        }

        Assert.True(owners.Count == 1, $"the names are declared in one SiteCalendarEvents class ({owners.Count} found)"); // detector control
        Assert.True(strays.Count == 0, "registry literals outside SiteCalendarEvents (use the constants): " + string.Join("; ", strays));
    }
}
