using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 R3 (workstream D, F1997, RS identity/address allow-lists): Web:TrustedProxies accepts comma-separated IP addresses OR CIDR networks
/// (KnownProxies / KnownNetworks) and a new optional Web:ForwardLimit (int 1..5, default 1 = today). Behind Azure Front Door + Container Apps
/// (and the AWS ALB) the proxies are a subnet and the chain has two hops. An invalid entry or limit stops startup naming the setting (the
/// value itself is not echoed).
/// Observable: the client address the product sees is the address written to the security.sign_in_ip_denied audit row (PLT-19, as in
/// SessionAndIpAllowTests.PLT19_AC3): the user has an allow-list of 192.0.2.0/24 and every request here comes from outside it, so each
/// password step is refused and audited with the address the API resolved. The connection's remote address is set by a startup filter from
/// the X-Test-Remote-Ip header (the R6 pattern); the filter runs before the product pipeline, so UseForwardedHeaders sees it.
/// Client addresses are RFC 5737 documentation addresses; the proxy hops are private 10.20.0.0/23 addresses (a Container Apps subnet).
/// QA, red first: today TrustedProxies is parsed with IPAddress.Parse (a CIDR entry throws FormatException at startup, naming nothing) and
/// Web:ForwardLimit is ignored.
/// </summary>
public sealed class Run18RoundR3ForwardedTests(TestDatabase fx)
{
    private const string AllowedRange = "192.0.2.0/24"; // nobody below signs in from here
    private const string Client = "203.0.113.7";
    private const string ProxyHop = "10.20.0.5";
    private const string ProxyRemote = "10.20.0.9";
    private const string Untrusted = "198.51.100.2";
    private const string Chain = Client + ", " + ProxyHop;

    private sealed class RemoteIpFilter : IStartupFilter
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

    private static void NoEnvironmentOverride()
    {
        // WW_* environment values win over UseSetting (Program adds them after the builder); a stray one would make every case meaningless
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WW_Web__TrustedProxies")), "WW_Web__TrustedProxies is not set in the test process");
        Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WW_Web__ForwardLimit")), "WW_Web__ForwardLimit is not set in the test process");
    }

    private WebApplicationFactory<Program> Host(string trustedProxies, string? forwardLimit)
    {
        NoEnvironmentOverride();
        _ = fx.Api;
        return fx.Api.WithWebHostBuilder(b =>
        {
            b.UseSetting("Web:TrustedProxies", trustedProxies);
            if (forwardLimit is not null) b.UseSetting("Web:ForwardLimit", forwardLimit);
            b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, RemoteIpFilter>());
        });
    }

    /// <summary>A fresh user with an allow-list nobody here matches; returns its org, id and email.</summary>
    private async Task<(Guid Org, string OrgCode, Guid User, string Email)> RangedUserAsync(string tag)
    {
        var o = await R2.OrgAsync(fx, "r18r3-" + tag);
        var admin = await fx.AdminAsync(o);
        var email = $"fwd.{tag}.{Guid.NewGuid():N}"[..30] + $"@{o.Org.Code}.test";
        var id = await fx.CreateUserAsync(o.Org.OrgId, "Fwd Tester", email, BaselineRoles.Technician);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{id}/ip-ranges", new { range = AllowedRange, description = "R3 forwarded test" }));
        return (o.Org.OrgId, o.Org.Code, id, email);
    }

    /// <summary>One password step from the given remote address with an optional X-Forwarded-For; returns the address the API audited.</summary>
    private async Task<string> SeenAddressAsync(WebApplicationFactory<Program> host, string remote, string? forwardedFor, string tag)
    {
        var (org, code, user, email) = await RangedUserAsync(tag);
        var c = new ApiClient(host);
        c.Headers[R6.RemoteIpHeader] = remote;
        if (forwardedFor is not null) c.Headers["X-Forwarded-For"] = forwardedFor;
        var res = await c.PostAsync("/api/v1/auth/sign-in", new { organization = code, email, password = fx.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode); // outside the allow-list: the generic refusal
        var seen = await fx.AsAppAsync(org, conn => Sql.RowsAsync(conn,
            "SELECT coalesce(new_value->>'address', 'null') FROM audit.audit_event WHERE action = 'security.sign_in_ip_denied' AND entity_id = @u", ("u", user)));
        Assert.True(seen.Count == 1, $"exactly one ip-denied audit row for the attempt (found {seen.Count}: {string.Join(", ", seen)})");
        return seen[0];
    }

    /// <summary>Starts the host; returns the exception text (whole chain) plus anything written to standard error, or null when it started.</summary>
    private static string? StartFailure(WebApplicationFactory<Program> host)
    {
        var before = Console.Error;
        var captured = new StringWriter();
        Console.SetError(captured); // collections run one at a time (xunit.runner.json parallelizeTestCollections false)
        try
        {
            _ = host.Server;
            return null;
        }
        catch (Exception ex)
        {
            return ex + "\n" + captured;
        }
        finally
        {
            Console.SetError(before);
            try { host.Dispose(); } catch (Exception) { /* a host that never started may not dispose cleanly */ }
        }
    }

    // ------------------------------------------------------------------------------------------- (a) CIDR + two hops

    [Fact] // F1997 (a): TrustedProxies is a CIDR network, ForwardLimit 2, X-Forwarded-For "203.0.113.7, 10.20.0.5" from 10.20.0.9 -> the client is 203.0.113.7
    public async Task F1997_A_GivenCidrTrustedAndForwardLimit2_WhenTwoHopChain_ThenClientIsFirstAddress()
    {
        string? failure = null;
        await using var host = Host("10.20.0.0/23", "2");
        try { _ = host.Server; }
        catch (Exception ex) { failure = ex.GetType().Name + ": " + ex.Message; }
        Assert.True(failure is null, $"the host starts with Web:TrustedProxies=10.20.0.0/23 and Web:ForwardLimit=2 (CIDR entries are not supported yet: {failure})");
        Assert.Equal(Client, await SeenAddressAsync(host, ProxyRemote, Chain, "a"));
    }

    // ------------------------------------------------------------------------------------------- (b) CIDR + default limit

    [Fact] // F1997 (b): the same CIDR trust with ForwardLimit unset (default 1): one hop only -> the client is the last hop 10.20.0.5, never 203.0.113.7
    public async Task F1997_B_GivenCidrTrustedAndDefaultLimit_WhenTwoHopChain_ThenOnlyOneHopConsumed()
    {
        string? failure = null;
        await using var host = Host("10.20.0.0/23", null);
        try { _ = host.Server; }
        catch (Exception ex) { failure = ex.GetType().Name + ": " + ex.Message; }
        Assert.True(failure is null, $"the host starts with Web:TrustedProxies=10.20.0.0/23 (CIDR entries are not supported yet: {failure})");
        var seen = await SeenAddressAsync(host, ProxyRemote, Chain, "b");
        Assert.NotEqual(Client, seen);
        Assert.Equal(ProxyHop, seen); // today's single-hop behaviour: the right-most forwarded entry
    }

    // ------------------------------------------------------------------------------------------- (c) untrusted remote

    [Fact] // F1997 (c): a remote outside the trusted network (198.51.100.2) sends the same header -> the header is ignored, the client is the remote
    public async Task F1997_C_GivenUntrustedRemote_WhenForwardedHeaderSent_ThenHeaderIgnored()
    {
        string? failure = null;
        await using var host = Host("10.20.0.0/23", "2");
        try { _ = host.Server; }
        catch (Exception ex) { failure = ex.GetType().Name + ": " + ex.Message; }
        Assert.True(failure is null, $"the host starts with Web:TrustedProxies=10.20.0.0/23 and Web:ForwardLimit=2 (CIDR entries are not supported yet: {failure})");
        Assert.Equal(Untrusted, await SeenAddressAsync(host, Untrusted, Chain, "c"));
    }

    // ------------------------------------------------------------------------------------------- (d) single address regression

    [Fact] // F1997 (d) regression: a single-address entry works exactly as today (the packaged Caddy proxy at 172.30.80.10, one hop)
    public async Task F1997_D_GivenSingleAddressEntry_WhenForwarded_ThenTodayBehaviour()
    {
        await using var host = Host("172.30.80.10", null);
        Assert.Equal(Client, await SeenAddressAsync(host, "172.30.80.10", Client, "d1"));
        Assert.Equal(Client, await SeenAddressAsync(host, "172.30.80.10", "198.51.100.44, " + Client, "d2")); // only the right-most hop is taken
        Assert.Equal(Untrusted, await SeenAddressAsync(host, Untrusted, Client, "d3")); // from anyone else the header is ignored
    }

    // ------------------------------------------------------------------------------------------- (e) invalid values stop startup

    [Theory] // F1997 (e): an invalid Web:TrustedProxies entry stops startup naming the setting, without echoing the value
    [InlineData("10.20.0.0/33")]
    [InlineData("not-an-ip")]
    [InlineData("10.20.0.0/23, not-an-ip")]
    public void F1997_E_GivenInvalidTrustedProxiesEntry_WhenHostStarts_ThenStopsNamingSetting(string value)
    {
        var failure = StartFailure(Host(value, null));
        Assert.True(failure is not null, $"the host refuses to start with Web:TrustedProxies='{value}'");
        Assert.True(failure!.Contains("Web:TrustedProxies", StringComparison.Ordinal), $"the startup failure names Web:TrustedProxies: {Head(failure)}");
        var bad = value.Contains(',', StringComparison.Ordinal) ? "not-an-ip" : value;
        Assert.False(failure.Contains(bad, StringComparison.Ordinal), $"the startup failure does not echo the value: {Head(failure)}");
    }

    [Theory] // F1997 (e): Web:ForwardLimit outside 1..5 (or not a number) stops startup naming the setting
    [InlineData("0")]
    [InlineData("9")]
    [InlineData("two")]
    public void F1997_E_GivenInvalidForwardLimit_WhenHostStarts_ThenStopsNamingSetting(string value)
    {
        var failure = StartFailure(Host("172.30.80.10", value)); // a single address (valid today), so only the limit can be the reason
        Assert.True(failure is not null, $"the host refuses to start with Web:ForwardLimit='{value}'");
        Assert.True(failure!.Contains("Web:ForwardLimit", StringComparison.Ordinal), $"the startup failure names Web:ForwardLimit: {Head(failure)}");
    }

    [Fact] // control for (e): a valid single address with ForwardLimit 1..5 starts (the refusal is about the value, not the presence of the setting)
    public void F1997_E_Control_GivenValidSettings_WhenHostStarts_ThenStarts()
    {
        Assert.Null(StartFailure(Host("172.30.80.10", null)));
        Assert.Null(StartFailure(Host("172.30.80.10", "5")));
    }

    private static string Head(string s) => s.Length <= 600 ? s : s[..600];
}
