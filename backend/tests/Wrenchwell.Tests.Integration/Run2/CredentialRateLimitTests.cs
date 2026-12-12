using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round A, C-14 gaps (credential rate limiting). A named ASP.NET rate limiting policy "credentials" (fixed window
/// per client address; Web:AuthRequestsPerWindow, default 20, and Web:AuthWindowSeconds, default 60) on the credential
/// routes (sign-in, MFA, enrolment, password reset, invitations, SSO start, operator auth POST routes), composed with the
/// existing global limiter. Rejection: 429, Retry-After in whole seconds, problem type urn:wrenchwell:problem:rate-limited,
/// and a detail that does not say which limit was hit. GET /auth/sso/status is not limited by it.
/// The suite itself raises the policy (TestEnvironment sets WW_Web__AuthRequestsPerWindow=100000); these tests build a
/// host with the real values, and simulate client addresses through the X-Test-Client-Address header (the in-process
/// test server has no remote address).
/// </summary>
public sealed class CredentialRateLimitTests(TestDatabase fx)
{
    public const string ClientAddressHeader = "X-Test-Client-Address";

    private const string Policy = "credentials";

    /// <summary>
    /// A host with the credential policy at 20 per 60 seconds. The suite-wide environment value is swapped for the build
    /// only (configuration is read from the environment when the host is built; the suite runs one test at a time), and the
    /// same values are also given as host settings and as the last configuration source, so whichever way the host reads
    /// them it sees 20 / 60.
    /// </summary>
    private WebApplicationFactory<Program> LimitedHost()
    {
        _ = fx.Api;
        var values = new Dictionary<string, string?> { ["Web:AuthRequestsPerWindow"] = "20", ["Web:AuthWindowSeconds"] = "60" };
        var host = fx.Api.WithWebHostBuilder(b =>
        {
            b.UseSetting("Web:AuthRequestsPerWindow", "20");
            b.UseSetting("Web:AuthWindowSeconds", "60");
            b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(values));
            b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, ClientAddressStartupFilter>());
        });
        var before = Environment.GetEnvironmentVariable("WW_Web__AuthRequestsPerWindow");
        var beforeWindow = Environment.GetEnvironmentVariable("WW_Web__AuthWindowSeconds");
        try
        {
            Environment.SetEnvironmentVariable("WW_Web__AuthRequestsPerWindow", "20");
            Environment.SetEnvironmentVariable("WW_Web__AuthWindowSeconds", "60");
            _ = host.Server; // build now, while the environment holds the real values
        }
        finally
        {
            Environment.SetEnvironmentVariable("WW_Web__AuthRequestsPerWindow", before);
            Environment.SetEnvironmentVariable("WW_Web__AuthWindowSeconds", beforeWindow);
        }

        return host;
    }

    private static ApiClient From(WebApplicationFactory<Program> host, string address)
    {
        var c = new ApiClient(host);
        c.Headers[ClientAddressHeader] = address;
        return c;
    }

    private sealed class ClientAddressStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(ClientAddressHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    [Fact] // C-14 AC2: 21 sign-in attempts from address A in one window: 20 answered, the 21st is 429 with Retry-After and the rate-limited type; address B and A's non-credential GET are unaffected
    public async Task C14_AC2_GivenTwentyOneSignInsFromOneAddress_WhenWithinWindow_Then21st429AndOtherAddressAndNonCredentialGetUnaffected()
    {
        await using var host = LimitedHost();
        var addressA = "203.0.113." + Random.Shared.Next(10, 250);
        var addressB = "198.18.0." + Random.Shared.Next(10, 250);
        var a = From(host, addressA);
        var email = $"nobody.{Guid.NewGuid():N}"[..20] + "@qa-alpha.test"; // no account: no lockout of a real user

        var statuses = new List<int>();
        for (var i = 0; i < 20; i++)
        {
            using var res = await a.PostAsync("/api/v1/auth/sign-in", new { organization = fx.Alpha.Code, email, password = "not-the-password-" + i });
            statuses.Add((int)res.StatusCode);
        }

        Assert.True(statuses.All(s => s != 429), "the first 20 attempts must be answered normally: " + string.Join(",", statuses));
        using var limited = await a.PostAsync("/api/v1/auth/sign-in", new { organization = fx.Alpha.Code, email, password = "not-the-password-21" });
        var text = await limited.Content.ReadAsStringAsync();
        Assert.True(limited.StatusCode == HttpStatusCode.TooManyRequests, $"the 21st attempt must be 429, got {(int)limited.StatusCode}: {text}");
        Assert.True(limited.Headers.TryGetValues("Retry-After", out var retry), "429 carries Retry-After");
        Assert.True(int.TryParse(retry!.Single(), out var seconds) && seconds is >= 1 and <= 60, $"Retry-After is whole seconds within the window: {retry!.Single()}");
        var problem = (JsonNode.Parse(text) as JsonObject)!;
        Assert.Equal("urn:wrenchwell:problem:rate-limited", (string?)problem["type"]);
        var detail = (string?)problem["detail"] ?? string.Empty;
        Assert.DoesNotContain("address", detail, StringComparison.OrdinalIgnoreCase); // which limit was hit is not said
        Assert.DoesNotContain("organization", detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" per ", detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("limit 20", detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("(limit", detail, StringComparison.OrdinalIgnoreCase);

        // another address is not affected
        using var other = await From(host, addressB).PostAsync("/api/v1/auth/sign-in", new { organization = fx.Alpha.Code, email, password = "not-the-password-b" });
        Assert.NotEqual(HttpStatusCode.TooManyRequests, other.StatusCode);

        // a non-credential GET from the limited address is not affected (GET /auth/sso/status is outside the policy)
        using var status = await a.GetAsync($"/api/v1/auth/sso/status?org={fx.Alpha.Code}");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        using var orgRead = await a.GetAsync($"/api/v1/auth/organization?org={fx.Alpha.Code}");
        Assert.Equal(HttpStatusCode.OK, orgRead.StatusCode);
    }

    [Fact] // C-14 AC1: the credential routes carry the "credentials" policy; GET /auth/sso/status does not
    public void C14_AC1_GivenApiEndpoints_WhenInspected_ThenCredentialRoutesCarryCredentialsPolicyAndSsoStatusDoesNot()
    {
        var endpoints = fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        static string Method(RouteEndpoint e) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.FirstOrDefault() ?? "*";
        static bool Limited(RouteEndpoint e) => e.Metadata.GetOrderedMetadata<EnableRateLimitingAttribute>().LastOrDefault()?.PolicyName == Policy
            && e.Metadata.GetMetadata<DisableRateLimitingAttribute>() is null;

        var expected = endpoints.Where(e =>
        {
            var p = e.RoutePattern.RawText ?? string.Empty;
            var m = Method(e);
            return (m == "POST" && (p == "/api/v1/auth/sign-in" || p == "/api/v1/auth/mfa/verify" || p.StartsWith("/api/v1/auth/mfa/enrol/", StringComparison.Ordinal)
                       || p.StartsWith("/api/v1/auth/password-reset", StringComparison.Ordinal) || p == "/api/v1/auth/sso/start"
                       || p.StartsWith("/api/v1/operator/auth/", StringComparison.Ordinal)))
                   || p.StartsWith("/api/v1/auth/invitations", StringComparison.Ordinal); // all methods
        }).ToList();
        Assert.True(expected.Count >= 15, $"expected the credential surface, found {expected.Count} endpoints");
        var missing = expected.Where(e => !Limited(e)).Select(e => $"{Method(e)} {e.RoutePattern.RawText}").ToList();
        Assert.Empty(missing);

        // the new body-token endpoints exist and are covered too (C-16)
        foreach (var route in new[] { "/api/v1/auth/invitations/peek", "/api/v1/auth/invitations/accept", "/api/v1/auth/password-reset/peek", "/api/v1/auth/password-reset/complete", "/api/v1/operator/auth/setup" })
        {
            Assert.Contains(expected, e => e.RoutePattern.RawText == route);
        }

        var ssoStatus = Assert.Single(endpoints, e => e.RoutePattern.RawText == "/api/v1/auth/sso/status");
        Assert.False(Limited(ssoStatus), "GET /auth/sso/status is not a credential route");
    }

    [Fact] // Gate 4 CSE-R2-08: POST /auth/password-expired takes the current password (a credential check) and is a credential route; its endpoint carries the "credentials" policy
    public void CSE_R2_08_GivenPasswordExpiredRoute_WhenClassified_ThenCredentialRouteAndEndpointLimited()
    {
        Assert.True(Wrenchwell.Api.Infrastructure.RequestLimits.IsCredentialRoute("POST", "/api/v1/auth/password-expired"), "POST /api/v1/auth/password-expired is a credential route");
        Assert.True(Wrenchwell.Api.Infrastructure.RequestLimits.IsCredentialRoute("POST", "/api/v1/auth/sign-in"), "control: sign-in is one");
        Assert.False(Wrenchwell.Api.Infrastructure.RequestLimits.IsCredentialRoute("GET", "/api/v1/auth/sso/status"), "control: sso/status is not");

        var endpoint = Assert.Single(fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(),
            e => e.RoutePattern.RawText == "/api/v1/auth/password-expired");
        Assert.Equal(Policy, endpoint.Metadata.GetOrderedMetadata<EnableRateLimitingAttribute>().LastOrDefault()?.PolicyName);
        Assert.Null(endpoint.Metadata.GetMetadata<DisableRateLimitingAttribute>());
    }
}
