using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-35 (F1719, ruling RS-R5-2; spec R5 4.5): POST /api/v1/audit/verify-signatures carries the named rate limit policy
/// "signature-verify": a fixed window per organization (partition from the request's organization), default 6 per 60 seconds, values from the
/// Web settings Web:SignatureVerifyPerWindow and Web:SignatureVerifyWindowSeconds. Over the limit: 429 with Retry-After from the existing
/// OnRejected, no run row, no audit row for the rejection. Other organizations are unaffected; concurrent runs inside the limit both run (no 409,
/// REC-12-AC4); the nightly job and the Tools audit-verify path (non-HTTP service calls) are never limited. The limited host is derived from the
/// R9 clock host with the limit set to 2 per 60 seconds (host setting and last configuration source). Red first: AC1 (the third call is 200
/// today) and the endpoint metadata pin; AC2, AC3 and AC4 are pins.
/// </summary>
public sealed class Run16RoundR5VerifyRateLimitTests(TestDatabase fx)
{
    public const string Policy = "signature-verify";
    public const string PerWindowKey = "Web:SignatureVerifyPerWindow";
    public const string WindowSecondsKey = "Web:SignatureVerifyWindowSeconds";
    public const string VerifiedAll = "records.signature.verifiedall";

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _limited;

    /// <summary>The R9 clock host with the signature-verify policy at 2 per 60 seconds (setting and last configuration source).</summary>
    private static WebApplicationFactory<Program> LimitedHost(TestDatabase fx)
    {
        lock (HostGate)
        {
            var values = new Dictionary<string, string?> { [PerWindowKey] = "2", [WindowSecondsKey] = "60" };
            return _limited ??= Host(fx).WithWebHostBuilder(b =>
            {
                b.UseSetting(PerWindowKey, "2");
                b.UseSetting(WindowSecondsKey, "60");
                b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(values));
            });
        }
    }

    private static Task<HttpResponseMessage> VerifyAsync(ApiClient c, string? op = null) => R15.VerifyAllAsync(c, op);

    private Task<long> RunsAsync(Guid org) => R15.RunRowsAsync(fx, org);

    private Task<long> VerifiedRowsAsync(Guid org) => R9Calc.AuditAsync(fx, org, VerifiedAll);

    private async Task<R9Calc.Ctx> OrgAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        Now = R3Sig.Day16(8);
        return x;
    }

    [Fact] // FX16-35 (red first, route metadata): the verify route carries EnableRateLimiting("signature-verify"); no other route does
    public void FX16_35_Route_GivenEndpoints_WhenRead_ThenVerifyRouteHasThePolicy()
    {
        var endpoints = fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var verify = endpoints.Where(e => (e.RoutePattern.RawText ?? string.Empty).TrimStart('/').EndsWith("audit/verify-signatures", StringComparison.Ordinal)).ToList();
        Assert.True(verify.Count == 1, $"one verify-signatures endpoint, found {verify.Count}");
        var policies = verify[0].Metadata.GetOrderedMetadata<EnableRateLimitingAttribute>().Select(a => a.PolicyName).ToList();
        Assert.Contains(Policy, policies);
        var others = endpoints.Where(e => e != verify[0] && e.Metadata.GetOrderedMetadata<EnableRateLimitingAttribute>().Any(a => a.PolicyName == Policy))
            .Select(e => e.RoutePattern.RawText).ToList();
        Assert.True(others.Count == 0, "only the verify route uses the policy: " + string.Join(", ", others));
    }

    [Fact] // FX16-35-AC1 (red first): limit 2 per window; three verify calls of Alpha's auditor: 200, 200 (a run row and a verifiedall row each), then 429 with Retry-After, no third run row and no audit row for the rejection
    public async Task FX16_35_AC1_GivenLimitTwo_WhenThirdCall_Then429WithRetryAfterAndNoRun()
    {
        var x = await OrgAsync("r16-r5-vr1");
        var c = x.AdminA.Clone(LimitedHost(fx));
        await R9Calc.OkAsync(await VerifyAsync(c), "first verify");
        await R9Calc.OkAsync(await VerifyAsync(c), "second verify");
        Assert.Equal(2L, await RunsAsync(x.Org));
        Assert.Equal(2L, await VerifiedRowsAsync(x.Org));

        var third = await VerifyAsync(c);
        Assert.True(third.StatusCode == HttpStatusCode.TooManyRequests, $"the third verify in the window is 429: {(int)third.StatusCode} {await third.Content.ReadAsStringAsync()}");
        Assert.True(third.Headers.RetryAfter is not null, "the 429 carries Retry-After");
        var seconds = third.Headers.RetryAfter!.Delta?.TotalSeconds ?? 0;
        Assert.InRange(seconds, 1, 60);
        Assert.Equal(2L, await RunsAsync(x.Org));
        Assert.Equal(2L, await VerifiedRowsAsync(x.Org));
    }

    [Fact] // FX16-35-AC1 (the limit counts requests, not people): Alpha's two administrators share one organization window: the third call (by the second administrator) is 429
    public async Task FX16_35_AC1_GivenTwoPeopleOfOneOrganization_WhenThirdCall_Then429()
    {
        var x = await OrgAsync("r16-r5-vr1p");
        var host = LimitedHost(fx);
        await R9Calc.OkAsync(await VerifyAsync(x.AdminA.Clone(host)), "Ada verifies");
        await R9Calc.OkAsync(await VerifyAsync(x.AdminA.Clone(host)), "Ada verifies again");
        var res = await VerifyAsync(x.AdminB.Clone(host));
        Assert.True(res.StatusCode == HttpStatusCode.TooManyRequests, $"Bea's call is the organization's third: {(int)res.StatusCode}");
        Assert.Equal(2L, await RunsAsync(x.Org));
    }

    [Fact] // FX16-35-AC2 (isolation with a control): Alpha's window is used up (429); Bravo's auditor calls the route: 200 and Bravo's own run row; Alpha still 429
    public async Task FX16_35_AC2_GivenAlphaThrottled_WhenBravoCalls_Then200()
    {
        var a = await OrgAsync("r16-r5-vr2a");
        var b = await OrgAsync("r16-r5-vr2b");
        var host = LimitedHost(fx);
        var alpha = a.AdminA.Clone(host);
        await R9Calc.OkAsync(await VerifyAsync(alpha), "Alpha 1");
        await R9Calc.OkAsync(await VerifyAsync(alpha), "Alpha 2");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await VerifyAsync(alpha)).StatusCode);

        await R9Calc.OkAsync(await VerifyAsync(b.AdminA.Clone(host)), "Bravo verifies while Alpha is throttled");
        Assert.Equal(1L, await RunsAsync(b.Org));
        Assert.Equal(2L, await RunsAsync(a.Org));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await VerifyAsync(alpha)).StatusCode);
    }

    [Fact] // FX16-35-AC3 (concurrency, pin): two verify calls sent at the same instant inside the limit both answer 200 (no 409 verify_run_in_progress) and write two run rows
    public async Task FX16_35_AC3_GivenTwoOverlappingCalls_WhenInsideLimit_ThenBoth200()
    {
        var x = await OrgAsync("r16-r5-vr3");
        var host = LimitedHost(fx);
        var both = await Task.WhenAll(VerifyAsync(x.AdminA.Clone(host)), VerifyAsync(x.AdminB.Clone(host)));
        foreach (var r in both)
            Assert.True(r.StatusCode == HttpStatusCode.OK, $"concurrent run: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        Assert.Equal(2L, await RunsAsync(x.Org));
    }

    [Fact] // FX16-35-AC3 (replay is not a new run): a verify with one operation id sent twice is answered from the first (one run row) and counts as requests against the window only
    public async Task FX16_35_AC3_GivenReplayedOperation_WhenSentTwice_ThenOneRunRow()
    {
        var x = await OrgAsync("r16-r5-vr3r");
        var c = x.AdminA.Clone(LimitedHost(fx));
        var op = Guid.NewGuid().ToString();
        await R9Calc.OkAsync(await VerifyAsync(c, op), "first");
        await R9Calc.OkAsync(await VerifyAsync(c, op), "the replay inside the limit");
        Assert.Equal(1L, await RunsAsync(x.Org));
    }

    [Fact] // FX16-35-AC4 (pin): with Alpha's HTTP window used up, the nightly job's verify (trigger job, forced nightly) and the Tools audit-verify path (the service in a unit of work as a system job, trigger restore) both complete and write their run rows
    public async Task FX16_35_AC4_GivenWindowExhausted_WhenJobAndToolsVerify_ThenBothComplete()
    {
        var x = await OrgAsync("r16-r5-vr4");
        var c = x.AdminA.Clone(LimitedHost(fx));
        await R9Calc.OkAsync(await VerifyAsync(c), "1");
        await R9Calc.OkAsync(await VerifyAsync(c), "2");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await VerifyAsync(c)).StatusCode);

        var (status, detail) = await R15.NightlyAsync(fx, x.Org);
        Assert.True(status == "succeeded", $"the nightly job completes: {status} {detail}");
        Assert.Equal(3L, await RunsAsync(x.Org));

        var run = await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(x.Org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorId = SystemActor.Id;
            actor.ActorKind = ActorKind.SystemJob;
            actor.ActorName = $"{SystemActor.Name} (audit-verify)";
            actor.Source = "job";
            return await sp.GetRequiredService<ISignatureIntegrity>().VerifyAllAsync(Run15RecordsR1Values.TriggerRestore, CancellationToken.None);
        }, CancellationToken.None);
        Assert.Equal(0, run.MismatchCount);
        Assert.Equal(4L, await RunsAsync(x.Org));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.signature_verification_run WHERE trigger = 'restore'"));
    }
}
