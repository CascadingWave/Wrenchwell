// K8-124 (disclosed): DELETE route replaced by POST .../retire|unregister (PLT-23 AC2) (route table row).
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 8 round R4a structural checks, written RED FIRST (PLT-27-R8, MR8-20, MOB-20, PLT-53-R8, MR8-21 server; K8-46, K8-49,
/// K8-53). New types are reached BY NAME, sources as text, so this file compiles today and fails red until R4a exists.
/// 1. IPushProvider { SendAsync(PushMessage) -> Accepted | InvalidToken | RetryLater | Rejected } in Notifications.Contracts.
/// 2. FakePushProvider is the only working implementation; any other is a Disabled* seam; no push type holds an HttpClient.
/// 3. Wiring: Hosting calls PushDispatchJob and PushRegistrationPurgeJob; the purge job calls app.purge_push_registrations.
/// 4. K8-46: OutboxDelivery's claim filters the channel to in_app and email (the email branch never sees a push row).
/// 5. The R4a route table: every new route exists with the access marker of the contract (R4aSupport.cs P1..P8 in the
///    integration project): devices.administer on the admin routes, SignedIn on the bearer routes, Public on the device-secret
///    status routes and the badge sign-in. NOTE: EndpointMetadataTests' exact public-route list must be amended by the
///    Developer (register entry) for /mobile/auth/badge and /mobile/devices/{id}/status - surfaced, not edited here.
/// </summary>
public sealed class Run8RoundR4aTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static readonly string[] Assemblies =
    [
        "Wrenchwell.Modules.Notifications", "Wrenchwell.Modules.Notifications.Contracts", "Wrenchwell.Hosting", "Wrenchwell.Api",
        "Wrenchwell.Modules.Mobile", "Wrenchwell.Modules.Mobile.Contracts", "Wrenchwell.Modules.Identity",
    ];

    private static IEnumerable<Type> AllTypes()
    {
        _ = typeof(Program);
        foreach (var asm in Assemblies)
        {
            Type[] types;
            try
            {
                types = Assembly.Load(asm).GetTypes();
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.Where(t => t is not null).Cast<Type>()];
            }

            foreach (var t in types) yield return t;
        }
    }

    private static Type? FindType(string name) => AllTypes().FirstOrDefault(t => t.Name == name);

    private static string StripCs(string cs) => Regex.Replace(Regex.Replace(cs, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"//[^\n]*", string.Empty);

    private static readonly Lazy<string> TestDbName = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name");
        if (string.IsNullOrWhiteSpace(run)) throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh before running the tests.");
        var test = run.Trim().EndsWith("_test", StringComparison.Ordinal) ? run.Trim() : run.Trim() + "_test";
        Environment.SetEnvironmentVariable("WW_Db__Name", test);
        return test;
    });

    // ============================================================================ 1-2. the provider seam

    [Fact] // PLT-27-R8 / D16: IPushProvider lives in Notifications.Contracts with SendAsync(PushMessage) answering the four outcomes
    public void PLT27R8_GivenPushSeam_WhenReflected_ThenSendAsyncWithFourOutcomes()
    {
        var seam = FindType("IPushProvider");
        Assert.True(seam is { IsInterface: true }, "IPushProvider interface exists");
        Assert.Equal("Wrenchwell.Modules.Notifications.Contracts", seam!.Assembly.GetName().Name);
        var send = seam.GetMethod("SendAsync");
        Assert.True(send is not null, "IPushProvider.SendAsync exists");
        Assert.Contains(send!.GetParameters(), p => p.ParameterType.Name == "PushMessage");
        var result = send.ReturnType.IsGenericType ? send.ReturnType.GetGenericArguments()[0] : send.ReturnType;
        var outcome = result.IsEnum ? result : result.GetProperties().Select(p => p.PropertyType).FirstOrDefault(p => p.IsEnum);
        Assert.True(outcome is not null, $"the answer carries an outcome enum ({result.Name})");
        Assert.Superset(new HashSet<string>(["Accepted", "InvalidToken", "RetryLater", "Rejected"]), new HashSet<string>(Enum.GetNames(outcome!)));
    }

    [Fact] // K8-53 / PH-1: the fake is the only working implementation; live providers are Disabled* seams; no push type holds an HttpClient (no egress)
    public void K853_GivenImplementations_WhenReflected_ThenFakeOnlyAndNoHttpClient()
    {
        var seam = FindType("IPushProvider");
        Assert.NotNull(seam);
        var impls = AllTypes().Where(t => t is { IsClass: true, IsAbstract: false } && seam!.IsAssignableFrom(t)).ToList();
        Assert.Contains(impls, t => t.Name == "FakePushProvider");
        Assert.All(impls.Where(t => t.Name != "FakePushProvider"), t => Assert.StartsWith("Disabled", t.Name, StringComparison.Ordinal));

        var pushTypes = AllTypes().Where(t => t.Name.Contains("Push", StringComparison.Ordinal) && t.Namespace?.StartsWith("Wrenchwell", StringComparison.Ordinal) == true).ToList();
        Assert.True(pushTypes.Count >= 3, "detector: the push types are found (seam, fake, job)");
        foreach (var t in pushTypes)
        {
            var held = t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Select(f => f.FieldType)
                .Concat(t.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType));
            Assert.DoesNotContain(held, x => x.Name is "HttpClient" or "IHttpClientFactory" or "HttpMessageHandler");
        }
    }

    // ============================================================================ 3. wiring

    [Fact] // standing wiring rule: the Worker composition calls PushDispatchJob and PushRegistrationPurgeJob; the purge job calls the M203 function
    public void Wiring_GivenHostingSource_WhenRead_ThenPushJobsCalled()
    {
        var hosting = Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Hosting"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToDictionary(f => f, f => StripCs(File.ReadAllText(f)));
        Assert.Contains(hosting.Values, t => t.Contains("NotificationJobs", StringComparison.Ordinal)); // detector control
        Assert.Contains(hosting.Values, t => Regex.IsMatch(t, @"PushDispatchJob\b[^;]*\.\s*RunAsync|GetRequiredService<\s*PushDispatchJob\s*>"));
        Assert.Contains(hosting.Values, t => Regex.IsMatch(t, @"PushRegistrationPurgeJob\b"));

        var all = Directory.GetFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => StripCs(File.ReadAllText(f)));
        Assert.Contains(all, t => t.Contains("PushRegistrationPurgeJob", StringComparison.Ordinal) && t.Contains("purge_push_registrations", StringComparison.Ordinal));
    }

    // ============================================================================ 4. K8-46 channel filter

    [Fact] // K8-46: OutboxDelivery claims in_app and email rows only; a push row can never go down the email branch (with a detector control)
    public void K846_GivenOutboxDelivery_WhenRead_ThenClaimFiltersChannel()
    {
        var pattern = new Regex(@"channel\s+IN\s*\(\s*'in_app'\s*,\s*'email'\s*\)|channel\s*(<>|!=)\s*'push'|channel\s*=\s*ANY", RegexOptions.IgnoreCase);
        Assert.DoesNotMatch(pattern, "SELECT * FROM app.outbox_message WHERE org_id = {orgId} AND status IN ('pending','retrying')"); // detector control
        var text = StripCs(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Notifications", "OutboxDelivery.cs")));
        Assert.Matches(pattern, text);
    }

    // ============================================================================ 5. the route table

    public static TheoryData<string, string, string> Routes() => new()
    {
        { "POST", "/api/v1/mobile/push/registrations", "signedin" },
        // Was: { "DELETE", "/api/v1/mobile/push/registrations/{id}", "signedin" },
        { "POST", "/api/v1/mobile/push/registrations/{id}/unregister", "signedin" },
        { "GET", "/api/v1/devices/push-settings", "devices.administer" },
        { "PUT", "/api/v1/devices/push-settings", "devices.administer" },
        { "POST", "/api/v1/devices/push-settings/{id}/approve", "devices.administer" },
        { "GET", "/api/v1/devices/settings", "devices.administer" },
        { "PUT", "/api/v1/devices/settings", "devices.administer" },
        { "POST", "/api/v1/devices/{id}/wipe", "devices.administer" },
        { "POST", "/api/v1/devices/{id}/cancel-wipe", "devices.administer" },
        { "PUT", "/api/v1/devices/{id}/mode", "devices.administer" }, // K8-57: the mode flag is the administrator's (DR-7)
        { "GET", "/api/v1/mobile/devices/{id}/status", "public" },
        { "POST", "/api/v1/mobile/devices/{id}/status", "public" },
        { "POST", "/api/v1/mobile/auth/badge", "public" },
        { "POST", "/api/v1/mobile/sync/quarantine", "public" }, // W6-E: the device-secret intake keeps its Public marker beside the new read
        { "GET", "/api/v1/mobile/sync/quarantine", "signedin" }, // W6-E (K8-116 (4)): the device's own held items, mobile bearer only
    };

    private static readonly Lazy<List<RouteEndpoint>> Endpoints = new(() =>
    {
        _ = TestDbName.Value;
        using var factory = new WebApplicationFactory<Program>();
        return factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
    });

    private static string Normal(string raw) => Regex.Replace(raw.TrimEnd('/'), @"\{(\w+)(:[^}]*)?\}", "{$1}");

    [Theory] // the contract routes exist with the right access marker (an id parameter is matched whatever its name)
    [MemberData(nameof(Routes))]
    public void R4a_GivenApiHost_WhenEnumerated_ThenRouteExistsWithMarker(string verb, string route, string marker)
    {
        var shape = Regex.Replace(route, @"\{\w+\}", "{x}");
        var hits = Endpoints.Value.Where(e => Regex.Replace(Normal(e.RoutePattern.RawText ?? string.Empty), @"\{\w+\}", "{x}") == shape
            && (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods.Contains(verb) ?? false)).ToList();
        Assert.True(hits.Count == 1, $"{verb} {route} is mapped once (found {hits.Count})");
        var e = hits[0];
        switch (marker)
        {
            case "public":
                Assert.NotNull(e.Metadata.GetMetadata<PublicEndpointAttribute>());
                break;
            case "signedin":
                Assert.True(e.Metadata.GetMetadata<RequireSignedInAttribute>() is not null || e.Metadata.GetMetadata<RequirePermissionAttribute>() is not null, "SignedIn marker");
                break;
            default:
                var p = e.Metadata.GetMetadata<RequirePermissionAttribute>();
                Assert.True(p is not null, "a permission marker");
                Assert.Equal(marker, $"{p!.Area}.{p.Action}");
                break;
        }
    }
}
