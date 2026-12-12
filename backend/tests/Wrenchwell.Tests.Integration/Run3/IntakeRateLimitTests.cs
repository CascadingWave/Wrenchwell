using System.Net;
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
using static Wrenchwell.Tests.Integration.Run3.RqQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R2a rate limiting of the public intake (WRQ-12 AC2 first half, spec 6 and 7.4, contract F24) and carry-over CO-C
/// (the SAML ACS route gets its own bucket instead of sharing the credentials limiter).
/// Policy "public-intake": fixed windows per client address and per link (token hash from the route), limits from rule set
/// requests.intake (defaults intake.per_ip_per_hour 10, intake.per_link_per_hour 60, intake.per_contact_per_day 5,
/// intake.status_lookups_per_hour_per_ip 10); 429 with Retry-After, nothing stored.
/// Assumptions encoded: every public route (GET form included) counts toward the per-address and per-link windows; the
/// per-contact limit answers 429 too (counted in the service from stored requests). Client addresses are simulated through the
/// R6 host header (the in-process server has no remote address).
/// </summary>
public sealed class IntakeRateLimitTests(TestDatabase fx)
{
    private const string PublicPolicy = "public-intake";

    private static async Task Is429Async(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.TooManyRequests, $"{what}: expected 429, got {(int)res.StatusCode}: {text}");
        Assert.True(res.Headers.TryGetValues("Retry-After", out var retry) && int.TryParse(retry.Single(), out var s) && s >= 1, $"{what}: 429 carries Retry-After in whole seconds");
        Assert.Contains("rate-limited", text, StringComparison.Ordinal);
    }

    [Fact] // WRQ-12-AC2 / F24: from one address, 10 calls pass in the hour; the 11th (a valid submit) is 429 with Retry-After and nothing is stored; another address is unaffected
    public async Task WRQ12_AC2_GivenOneAddressOverPerIpLimit_WhenSubmitting_Then429AndNothingStoredAndOtherAddressFine()
    {
        var x = await SetupAsync(fx, "r2a-rl-ip");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var before = await fx.RequestCountAsync(x.Org);
        var c = PublicClient(fx);
        var f = await FormAsync(c, link.Token); // 1
        for (var i = 2; i <= 10; i++)
        {
            var res = await GetFormAsync(c, link.Token);
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"call {i} of 10 passes: {(int)res.StatusCode}");
        }

        await Is429Async(await SubmitAsync(c, link.Token, f, Submission(f, x.S.Room1)), "11th call from the address");
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));

        var other = PublicClient(fx);
        var of = await FormAsync(other, link.Token);
        await SubmittedAsync(await SubmitAsync(other, link.Token, of, Submission(of, x.S.Room1)));
    }

    [Fact] // WRQ-12-AC2 / F24: one link takes 60 calls in the hour across addresses; the 61st (from a fresh address) is 429; another link from that address is unaffected
    public async Task WRQ12_AC2_GivenOneLinkOverPerLinkLimit_WhenCalledFromFreshAddress_Then429AndOtherLinkFine()
    {
        var x = await SetupAsync(fx, "r2a-rl-link");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var other = await EnabledLinkAsync(x, sink);
        var calls = 0;
        while (calls < 60)
        {
            var c = PublicClient(fx);
            for (var i = 0; i < 6 && calls < 60; i++, calls++)
            {
                var res = await GetFormAsync(c, link.Token);
                Assert.True(res.StatusCode == HttpStatusCode.OK, $"call {calls + 1} of 60 on the link passes: {(int)res.StatusCode}");
            }
        }

        var fresh = PublicClient(fx);
        await Is429Async(await GetFormAsync(fresh, link.Token), "61st call on the link");
        Assert.Equal(HttpStatusCode.OK, (await GetFormAsync(fresh, other.Token)).StatusCode);
    }

    [Fact] // spec 6 intake.per_contact_per_day 5: the 6th submission of one email in a day (from fresh addresses) is refused 429 and not stored
    public async Task WRQ12_AC2_GivenOneContactOverDailyLimit_WhenSixthSubmitted_Then429AndNotStored()
    {
        var x = await SetupAsync(fx, "r2a-rl-contact");
        await using var sink = new SmtpSink();
        var link = await EnabledLinkAsync(x, sink);
        var email = Email("daily");
        for (var i = 1; i <= 5; i++) await SubmitOkAsync(fx, link.Token, x.S.Room1, email, $"Report number {i} {Guid.NewGuid():N}"[..30]);
        var before = await fx.RequestCountAsync(x.Org);

        var c = PublicClient(fx);
        var f = await FormAsync(c, link.Token);
        var res = await SubmitAsync(c, link.Token, f, Submission(f, x.S.Room1, email, "Report number 6 of the day"));

        await Is429Async(res, "6th submission of the contact");
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }

    [Fact] // F29 / WRQ-02-AC4 "the burst is rate limited": 10 status lookups from one address pass (generic 404), the 11th is 429
    public async Task WRQ02_AC4_GivenStatusLookupBurst_WhenOverPerIpLimit_Then429()
    {
        var c = PublicClient(fx);
        for (var i = 1; i <= 10; i++)
        {
            var res = await StatusAsync(c, "ZZZZ-ZZZ" + "23456789"[i % 8], "not-a-token-" + i);
            Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"lookup {i}: generic 404, got {(int)res.StatusCode}");
        }

        await Is429Async(await StatusAsync(c, "ZZZZ-ZZZZ", "not-a-token-11"), "11th status lookup");
    }

    [Fact] // WRQ-12 structural (test notes "public route does not use CredentialsPolicy") / F24: every /api/v1/public/* endpoint carries policy public-intake, none carries credentials, none disables limiting
    public void WRQ12_GivenPublicRoutes_WhenInspected_ThenEveryOneCarriesPublicIntakePolicy()
    {
        var endpoints = fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => (e.RoutePattern.RawText ?? string.Empty).StartsWith("/api/v1/public/", StringComparison.Ordinal)).ToList();
        Assert.True(endpoints.Count >= 6, $"the six R2a public routes exist (found {endpoints.Count})");
        foreach (var route in new[] { "/api/v1/public/intake/{token}/form", "/api/v1/public/intake/{token}/requests", "/api/v1/public/intake/{token}/attachments",
                     "/api/v1/public/requests/confirm", "/api/v1/public/requests/status", "/api/v1/public/intake/{token}/assets/{code}" })
        {
            Assert.Contains(endpoints, e => e.RoutePattern.RawText == route);
        }

        var wrong = endpoints.Where(e => e.Metadata.GetOrderedMetadata<EnableRateLimitingAttribute>().LastOrDefault()?.PolicyName != PublicPolicy
                                         || e.Metadata.GetMetadata<DisableRateLimitingAttribute>() is not null)
            .Select(e => e.RoutePattern.RawText).ToList();
        Assert.Empty(wrong);
    }

    // ============================================================================ CO-C: the SAML ACS bucket

    /// <summary>A host with the credential policy at its real 20 per 60 seconds (the CredentialRateLimitTests pattern) and simulated client addresses.</summary>
    private WebApplicationFactory<Program> LimitedHost()
    {
        _ = fx.Api;
        var values = new Dictionary<string, string?> { ["Web:AuthRequestsPerWindow"] = "20", ["Web:AuthWindowSeconds"] = "60" };
        var host = fx.Api.WithWebHostBuilder(b =>
        {
            b.UseSetting("Web:AuthRequestsPerWindow", "20");
            b.UseSetting("Web:AuthWindowSeconds", "60");
            b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(values));
            b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>());
        });
        var before = Environment.GetEnvironmentVariable("WW_Web__AuthRequestsPerWindow");
        var beforeWindow = Environment.GetEnvironmentVariable("WW_Web__AuthWindowSeconds");
        try
        {
            Environment.SetEnvironmentVariable("WW_Web__AuthRequestsPerWindow", "20");
            Environment.SetEnvironmentVariable("WW_Web__AuthWindowSeconds", "60");
            _ = host.Server;
        }
        finally
        {
            Environment.SetEnvironmentVariable("WW_Web__AuthRequestsPerWindow", before);
            Environment.SetEnvironmentVariable("WW_Web__AuthWindowSeconds", beforeWindow);
        }

        return host;
    }

    private sealed class AddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(R6.RemoteIpHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    [Fact] // CO-C (F24): the SAML ACS endpoint carries its own named rate limiting policy, not "credentials" (and not none)
    public void COC_GivenAcsEndpoint_WhenInspected_ThenOwnPolicyNotCredentials()
    {
        var acs = Assert.Single(fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(),
            e => e.RoutePattern.RawText == "/api/v1/auth/sso/saml/acs");
        var policy = acs.Metadata.GetOrderedMetadata<EnableRateLimitingAttribute>().LastOrDefault()?.PolicyName;
        Assert.False(string.IsNullOrEmpty(policy), "the ACS keeps a rate limiting policy");
        Assert.NotEqual("credentials", policy);
        Assert.NotEqual(PublicPolicy, policy);
        Assert.Null(acs.Metadata.GetMetadata<DisableRateLimitingAttribute>());
    }

    [Fact] // CO-C behaviour: an address that used up the credentials bucket (21 sign-ins) still reaches the ACS (303, not 429): separate buckets
    public async Task COC_GivenCredentialsBucketExhausted_WhenAcsPostedFromSameAddress_ThenNotRateLimited()
    {
        await using var host = LimitedHost();
        var address = "203.0.113." + Random.Shared.Next(10, 250);
        var c = new ApiClient(host);
        c.Headers[R6.RemoteIpHeader] = address;
        var email = $"nobody.{Guid.NewGuid():N}"[..20] + "@qa-alpha.test";
        HttpStatusCode last = HttpStatusCode.OK;
        for (var i = 0; i < 21; i++) last = (await c.PostAsync("/api/v1/auth/sign-in", new { organization = fx.Alpha.Code, email, password = "wrong-" + i })).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last); // control: the credentials bucket of the address is used up

        var acs = new ApiClient(host);
        acs.DropCookie("XSRF-TOKEN");
        acs.Headers[R6.RemoteIpHeader] = address;
        var res = await acs.SendAsync(HttpMethod.Post, "/api/v1/auth/sso/saml/acs", new FormUrlEncodedContent([new("SAMLResponse", "x"), new("RelayState", "y")]), echoXsrf: false);
        Assert.True(res.StatusCode != HttpStatusCode.TooManyRequests, $"the ACS has its own bucket: got {(int)res.StatusCode}");
        // R7b (disclosed edit): a throttled ACS now answers 303 to sign-in with sso=throttled (CO-C AC2), never 429; prove the bucket is separate by that too
        Assert.DoesNotContain("sso=throttled", res.Headers.Location?.ToString() ?? string.Empty, StringComparison.Ordinal);
    }
}
