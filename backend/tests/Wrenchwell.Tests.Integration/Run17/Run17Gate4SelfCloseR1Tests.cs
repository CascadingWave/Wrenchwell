using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 Gate 4 self-close review round 1 (QA red first; tests only, grounded at 4f8972e2): CR1-3, BadgeService's per-address bucket
/// (BadgeAttemptLimiter.AddressKey, S17-10 / OR-1, 5 x the device threshold).
/// (a) a successful badge sign-in never clears the per-address bucket (today a request with no device id has key == address key, and
///     limiter.Clear(key) on success wipes the address bucket, including failures recorded under other device ids);
/// (b) a wrong PIN on a recognised badge counts toward the address bucket too (today only the per-device key counts it).
/// Own API host per test (its own singleton limiter); client addresses from a test header (the S17-10 pattern). Synthetic data only.
/// </summary>
public sealed class Run17Gate4SelfCloseR1BadgeTests(TestDatabase fx)
{
    private const string ClientAddressHeader = "X-Test-Client-Address";
    private const string Pin = "2580";
    private const string WrongPin = "9753";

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

    private WebApplicationFactory<Program> Host()
    {
        _ = fx.Api;
        return fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, ClientAddressStartupFilter>()));
    }

    private static async Task<(int Status, string? State)> PostAsync(WebApplicationFactory<Program> host, string address, string path, object body)
    {
        var c = new ApiClient(host);
        c.Headers[ClientAddressHeader] = address;
        var res = await c.PostAsync(path, body);
        var text = await res.Content.ReadAsStringAsync();
        var json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject;
        return ((int)res.StatusCode, (string?)json?["status"]);
    }

    private static Task<(int Status, string? State)> MisScanAsync(WebApplicationFactory<Program> host, string org, string address, string device) =>
        PostAsync(host, address, "/api/v1/auth/badge/check", new { organization = org, code = BadgeCodes.New(), deviceId = device });

    private static Task<(int Status, string? State)> SignInAsync(WebApplicationFactory<Program> host, string org, string address, string code, string pin, string? device) =>
        PostAsync(host, address, "/api/v1/auth/badge/sign-in", new { organization = org, code, pin, deviceId = device });

    /// <summary>A fresh organization, its lockout threshold, and <paramref name="badgesFor"/>(threshold) operators each holding a badge (PIN 2580).</summary>
    private async Task<(string Org, int Threshold, List<string> Codes)> WorldAsync(string tag, Func<int, int> badgesFor)
    {
        var key = Guid.NewGuid().ToString("N")[..8];
        var org = await fx.SeedOrgAsync($"qa-r17sc-{tag}-{key}", $"QA R17 SC {tag} {key}");
        var threshold = (int)await fx.CountAsync(org.OrgId, "SELECT lockout_threshold::bigint FROM app.tenant_configuration");
        Assert.True(threshold is >= 2 and <= 20, $"setup: a usable lockout threshold ({threshold})");
        var admin = await fx.SessionAsync(org.Code, org.AdminEmail);
        var codes = new List<string>();
        var badges = badgesFor(threshold);
        for (var i = 0; i < badges; i++)
        {
            var op = await fx.OperatorAsync(org.OrgId, $"Otto Operator {i}", $"otto{i}.{key}@{org.Code}.test");
            codes.Add(await R5Labels.IssueBadgeAsync(admin, op, Pin));
        }

        return (org.Code, threshold, codes);
    }

    // Expected red (4f8972e2): the device-less sign-in has key == address key, so limiter.Clear(key) wipes the T-1 earlier failures; after the
    // further 4T+1 mis-scans the address holds only 4T+1 < 5T failures and the fresh device is answered 401 failed, not 429.
    [Fact] // CR1-3 (a): T-1 mis-scans from one address under rotating device ids; one successful sign-in from that address WITHOUT a device id; 4T+1 further mis-scans under new device ids (5T in total): a further fresh device at the address is 429 rate_limited (the success did not reset the address bucket); control: another address is not limited
    public async Task CR1_3a_GivenFailuresUnderOtherDevices_WhenDevicelessBadgeSignInSucceeds_ThenAddressBucketNotClearedAndLimitedAtFiveTimesThreshold()
    {
        var (org, threshold, codes) = await WorldAsync("a", _ => 1);
        var addressThreshold = BadgeAttemptLimiter.AddressFactor * threshold;
        Assert.Equal(5 * threshold, addressThreshold); // premise: the OR-1 ruling
        await using var host = Host();
        var key = Guid.NewGuid().ToString("N")[..8];
        var nat = "203.0.113." + Random.Shared.Next(10, 250);
        var other = "198.51.100." + Random.Shared.Next(10, 250);

        // phase 1: T-1 mis-scans, one new device id each (a device-less request is itself keyed by the address at the device threshold,
        // so the device-less sign-in must come while the address holds fewer than T failures)
        var before = new List<int>();
        for (var i = 0; i < threshold - 1; i++) before.Add((await MisScanAsync(host, org, nat, $"qa-sc-a-{key}-p1-{i}")).Status);
        Assert.True(before.All(s => s == 401), "setup: each mis-scan before the sign-in is answered 401: " + string.Join(",", before));

        // the successful sign-in, same address, no device id
        var ok = await SignInAsync(host, org, nat, codes[0], Pin, null);
        Assert.True(ok.Status == 200 && ok.State == "signed_in", $"setup: the device-less badge sign-in succeeds: {ok.Status} {ok.State}");

        // phase 2: 4T+1 mis-scans under new device ids, 5T failures at the address in total
        var after = new List<int>();
        for (var i = 0; i < addressThreshold - (threshold - 1); i++) after.Add((await MisScanAsync(host, org, nat, $"qa-sc-a-{key}-p2-{i}")).Status);
        Assert.True(after.All(s => s == 401), $"below 5 x the device threshold ({addressThreshold}) in total no mis-scan is limited: " + string.Join(",", after));

        var fresh = await MisScanAsync(host, org, nat, $"qa-sc-a-{key}-fresh");
        Assert.True(fresh.Status == 429 && fresh.State == "rate_limited",
            $"after {addressThreshold} failures in total at the address (a successful sign-in in between) a fresh device is limited: {fresh.Status} {fresh.State}");

        var control = await MisScanAsync(host, org, other, $"qa-sc-a-{key}-other");
        Assert.True(control.Status == 401, $"control: another address is not limited: {control.Status} {control.State}");
    }

    // Expected red (4f8972e2): a wrong PIN calls limiter.Fail(key) only, never Fail(addressKey): after 5T wrong PINs under rotating device ids
    // the address bucket is empty and the fresh device is answered 401 failed, not 429.
    [Fact] // CR1-3 (b): wrong PINs on several known badges from one address, one new device id per attempt, each badge below its own lockout (T-1 each): after 5T wrong PINs in total a further attempt from a new device id at that address is 429 rate_limited; controls: each wrong PIN is answered 401 with the badge's own attempt count (per-badge counter unchanged), another address is not limited
    public async Task CR1_3b_GivenWrongPinsOnKnownBadgesUnderRotatingDevices_WhenFiveTimesThresholdReached_ThenAddressLimited()
    {
        var key = Guid.NewGuid().ToString("N")[..8];
        // each badge takes T-1 wrong PINs (below its own lockout); enough badges for 5T wrong PINs in total
        var (org, threshold, codes) = await WorldAsync("b", t => (BadgeAttemptLimiter.AddressFactor * t + (t - 2)) / (t - 1));
        var perBadge = threshold - 1;
        var addressThreshold = BadgeAttemptLimiter.AddressFactor * threshold;
        await using var host = Host();
        var nat = "203.0.113." + Random.Shared.Next(10, 250);
        var other = "198.51.100." + Random.Shared.Next(10, 250);

        var problems = new List<string>();
        var sent = 0;
        for (var b = 0; b < codes.Count && sent < addressThreshold; b++)
        {
            for (var i = 0; i < perBadge && sent < addressThreshold; i++, sent++)
            {
                var c = new ApiClient(host);
                c.Headers[ClientAddressHeader] = nat;
                var res = await c.PostAsync("/api/v1/auth/badge/sign-in", new { organization = org, code = codes[b], pin = WrongPin, deviceId = $"qa-sc-b-{key}-{sent}" });
                var json = JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject;
                if (res.StatusCode != HttpStatusCode.Unauthorized || (int?)json?["attemptsUsed"] != i + 1)
                    problems.Add($"badge {b} attempt {i + 1}: {(int)res.StatusCode} {json?.ToJsonString()}");
            }
        }

        Assert.Equal(addressThreshold, sent);
        Assert.True(problems.Count == 0, "each wrong PIN below 5 x the device threshold is answered 401 with the badge's own count: " + string.Join("; ", problems));

        var fresh = await MisScanAsync(host, org, nat, $"qa-sc-b-{key}-fresh");
        Assert.True(fresh.Status == 429 && fresh.State == "rate_limited",
            $"after {addressThreshold} wrong PINs at the address (rotating device ids) a new device id is limited: {fresh.Status} {fresh.State}");

        var control = await MisScanAsync(host, org, other, $"qa-sc-b-{key}-other");
        Assert.True(control.Status == 401, $"control: another address is not limited: {control.Status} {control.State}");
    }
}
