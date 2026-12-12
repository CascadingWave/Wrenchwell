using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round 2, OR30 (orchestrator review R5 at a8e11da8; RequestLimits.OnRejectedAsync, RequestLimits.cs:184-215 at b74ea50c): the 429 of
/// the "signature-verify" policy falls through to the generic text built from the organization and session limits ("Your organization or this
/// session has reached its request rate limit (6000 requests per organization and ... per session or key, per 60 seconds)"), which is not the limit
/// that was hit. CONTRACT: the verify 429 carries its own text naming the configured Web:SignatureVerifyPerWindow and Web:SignatureVerifyWindowSeconds
/// (here 3 per 45 seconds) and never the generic organization/session text; Retry-After stays. The wording is the Developer's; this test pins only
/// the two numbers and the absence of the generic sentence. World: the Run16RoundR5VerifyRateLimitTests set-up (R2Pack.OrgAsync, R3Sig.Day16(8)),
/// on its own host derived from the R9 clock host (limit 3 per 45 seconds; the values differ from every global default so they identify the policy).
/// </summary>
public sealed class Run16RoundFix2VerifyLimitTextTests(TestDatabase fx)
{
    private const string PerWindowKey = "Web:SignatureVerifyPerWindow";
    private const string WindowSecondsKey = "Web:SignatureVerifyWindowSeconds";
    private const string Generic = "has reached its request rate limit";

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _limited;

    private static WebApplicationFactory<Program> LimitedHost(TestDatabase fx)
    {
        lock (HostGate)
        {
            var values = new Dictionary<string, string?> { [PerWindowKey] = "3", [WindowSecondsKey] = "45" };
            return _limited ??= Host(fx).WithWebHostBuilder(b =>
            {
                b.UseSetting(PerWindowKey, "3");
                b.UseSetting(WindowSecondsKey, "45");
                b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(values));
            });
        }
    }

    // Expected red (b74ea50c): the fourth call's 429 detail is the generic organization/session sentence (no 3, no 45).
    [Fact] // OR30: limit 3 per 45 seconds; the fourth verify call in the window: 429 with Retry-After, its message names 3 and 45 seconds and is not the generic request-rate sentence
    public async Task OR30_GivenVerifyLimitHit_When429_ThenItsOwnTextNamesTheVerifyLimit()
    {
        var x = await R2Pack.OrgAsync(fx, "r16fx2-or30");
        Now = R3Sig.Day16(8);
        var c = x.AdminA.Clone(LimitedHost(fx));
        for (var i = 1; i <= 3; i++) await R9Calc.OkAsync(await R15.VerifyAllAsync(c), $"verify {i}");

        var res = await R15.VerifyAllAsync(c);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.TooManyRequests, $"the fourth verify in the window is 429: {(int)res.StatusCode} {body}");
        Assert.True(res.Headers.RetryAfter is not null, "the 429 carries Retry-After");
        var json = JsonNode.Parse(body);
        var message = R9Calc.S(json, "detail") ?? R9Calc.S(json, "message") ?? R9Calc.S(json, "title") ?? body;
        Assert.DoesNotContain(Generic, message, StringComparison.Ordinal);
        Assert.DoesNotContain("per organization and", message, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"\b3\b"), message);
        Assert.Matches(new Regex(@"\b45 seconds\b"), message);
    }
}
