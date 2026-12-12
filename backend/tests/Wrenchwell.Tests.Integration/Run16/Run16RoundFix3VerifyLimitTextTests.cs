using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round 3, OR41 (orchestrator review at db32fb75; RequestLimits.OnRejectedAsync, RequestLimits.cs:212-221 at db32fb75): the 429 text
/// is chosen by the ENDPOINT's policy name, so every 429 on POST /audit/verify-signatures says "Signature verification is limited to N runs ...",
/// also when the GENERAL chained limiter (per organization / per client, rule set platform.request_limits) rejected the request. That names a limit
/// that was not hit and hides the one that was. CONTRACT: a 429 caused by the general organization/client limiter carries the general text (naming
/// the organization's per-window limit, "N requests per organization"); a 429 caused by the verify limiter carries the verify text (control).
/// The wording is the Developer's; these tests pin only the numbers and the absence of the other limiter's sentence.
/// World: R2Pack.OrgAsync + R3Sig.Day16(8) (the Run16RoundFix2VerifyLimitTextTests set-up) on its own host derived from the R9 clock host with the
/// verify policy at 5 per 45 seconds. The general limit is lowered for ONE organization by its own approved platform.request_limits version
/// (the R6dClosureTests PLT-49 set-up SQL: 3 per organization, 100 per client, 3600 seconds) and the host's RequestLimitCache entry is dropped, so
/// the general limiter rejects the 4th call before the verify limiter (5) can.
/// </summary>
public sealed class Run16RoundFix3VerifyLimitTextTests(TestDatabase fx)
{
    private const string PerWindowKey = "Web:SignatureVerifyPerWindow";
    private const string WindowSecondsKey = "Web:SignatureVerifyWindowSeconds";
    private const string VerifyText = "Signature verification";
    private const string GeneralText = "requests per organization";

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _limited;

    private static WebApplicationFactory<Program> LimitedHost(TestDatabase fx)
    {
        lock (HostGate)
        {
            var values = new Dictionary<string, string?> { [PerWindowKey] = "5", [WindowSecondsKey] = "45" };
            return _limited ??= Host(fx).WithWebHostBuilder(b =>
            {
                b.UseSetting(PerWindowKey, "5");
                b.UseSetting(WindowSecondsKey, "45");
                b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(values));
            });
        }
    }

    /// <summary>The organization's own approved platform.request_limits version (R6dClosureTests.OrgRequestLimitsAsync set-up SQL).</summary>
    private async Task OrgRequestLimitsAsync(R9Calc.Ctx x, int perOrganization, int perClient, int windowSeconds)
    {
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), 'platform.request_limits', 1, 'QA organization limit', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", x.Org), ("a", x.O.Admin2Id), ("c", x.AdminAId));
        foreach (var (key, value) in new[] { ("http.organization_requests_per_window", perOrganization), ("http.client_requests_per_window", perClient), ("http.window_seconds", windowSeconds), ("idempotency.key_retention_hours", 72) })
        {
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                SELECT @o, uuidv7(), s.id, @k, 'number', @v, 'requests', 'QA organization limit', current_date - 1, @c, @c
                FROM rules.rule_set s WHERE s.org_id = @o AND s.name = 'platform.request_limits'
                """, ("o", x.Org), ("k", key), ("v", (decimal)value), ("c", x.AdminAId));
        }
    }

    private static async Task<string> MessageAsync(HttpResponseMessage res)
    {
        var body = await res.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body);
        return R9Calc.S(json, "detail") ?? R9Calc.S(json, "message") ?? R9Calc.S(json, "title") ?? body;
    }

    // Expected red (db32fb75): the 429 (general organization limit 3 reached) carries the verify text "Signature verification is limited to 5 runs
    // per 45 seconds ..." (the policy name decides the text), not the general sentence naming 3 requests per organization.
    [Fact] // OR41: organization limit 3 per 3600 seconds, verify limit 5 per 45 seconds; verify calls until the first 429 (at most the 4th): 429 with Retry-After, its text names the general limit (3 requests per organization) and not the signature verification limit
    public async Task OR41_GivenGeneralOrganizationLimitHitOnVerifyRoute_When429_ThenGeneralText()
    {
        var x = await R2Pack.OrgAsync(fx, "r16fx3-or41g");
        Now = R3Sig.Day16(8);
        var host = LimitedHost(fx);
        await OrgRequestLimitsAsync(x, perOrganization: 3, perClient: 100, windowSeconds: 3600);
        host.Services.GetRequiredService<RequestLimitCache>().Forget(x.Org);
        var c = x.AdminA.Clone(host);

        HttpResponseMessage? refused = null;
        var served = 0;
        for (var i = 1; i <= 5 && refused is null; i++)
        {
            var res = await R15.VerifyAllAsync(c);
            if (res.StatusCode == HttpStatusCode.TooManyRequests) refused = res;
            else
            {
                await R9Calc.OkAsync(res, $"verify {i}");
                served++;
            }
        }

        Assert.True(refused is not null, "set-up: the organization limit 3 refuses a verify call");
        Assert.True(served <= 3, $"set-up: the general limiter (3) rejected first, never the verify limiter (5): {served} calls served");
        Assert.True(refused!.Headers.RetryAfter is not null, "the 429 carries Retry-After");
        var message = await MessageAsync(refused);
        Assert.DoesNotContain(VerifyText, message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("45 seconds", message, StringComparison.Ordinal);
        Assert.Contains("3 " + GeneralText, message, StringComparison.Ordinal);
    }

    // Pin (green at db32fb75, the OR30 behaviour): the verify limiter's own 429 keeps the verify text.
    [Fact] // OR41 (control): default general limits; the 6th verify call in the window: 429, its text names the verify limit 5 and 45 seconds and not the general sentence
    public async Task OR41_GivenVerifyLimitHit_When429_ThenVerifyText()
    {
        var x = await R2Pack.OrgAsync(fx, "r16fx3-or41v");
        Now = R3Sig.Day16(8);
        var c = x.AdminA.Clone(LimitedHost(fx));
        for (var i = 1; i <= 5; i++) await R9Calc.OkAsync(await R15.VerifyAllAsync(c), $"verify {i}");

        var res = await R15.VerifyAllAsync(c);
        Assert.True(res.StatusCode == HttpStatusCode.TooManyRequests, $"the sixth verify in the window is 429: {(int)res.StatusCode}");
        var message = await MessageAsync(res);
        Assert.DoesNotContain(GeneralText, message, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"\b5\b"), message);
        Assert.Matches(new Regex(@"\b45 seconds\b"), message);
    }
}
