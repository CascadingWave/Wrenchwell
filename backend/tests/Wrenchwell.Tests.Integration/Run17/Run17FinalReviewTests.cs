using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 final review fix round (QA red first; tests only, grounded at 3dc21ce2): FR-1, the per-address request window of the badge routes.
/// Today POST /api/v1/auth/badge/check|sign-in are credential routes (RequestLimits.IsCredentialRoute, S17-10), so they share the "credentials"
/// per-address fixed window (Web:AuthRequestsPerWindow, default 20 per 60 s) with the password sign-in, and successful badge sign-ins use it up:
/// a kiosk site behind one NAT gets 429 at shift change. CONTRACT: the badge routes have their own, larger per-address window (a badge-only
/// partition); the password sign-in keeps its 20 per 60 s window, not shared with badges. BadgeAttemptLimiter (the failure-based limits) is unchanged.
/// Assumption (flagged): the new badge window allows at least 30 requests per 60 s from one address at its default.
/// Host: the real credential values (20 / 60), built as CredentialRateLimitTests.LimitedHost; client addresses from the X-Test-Client-Address
/// header (the S17-10 / CR1 / CR2 pattern). Own host per test (its own limiter). Synthetic data only.
/// </summary>
public sealed class Run17FinalReviewBadgeWindowTests(TestDatabase fx)
{
    private const string ClientAddressHeader = "X-Test-Client-Address";
    private const string Pin = "2580";
    private const int BadgeSignIns = 30; // > 20 (the password window), <= the assumed new badge window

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

    /// <summary>A host with the credential window at its real 20 per 60 s (the suite raises it through the environment; swapped for the build only).</summary>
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
            _ = host.Server;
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

    private static async Task<(int Status, string? State)> BadgeSignInAsync(WebApplicationFactory<Program> host, string org, string address, string code)
    {
        var res = await From(host, address).PostAsync("/api/v1/auth/badge/sign-in", new { organization = org, code, pin = Pin, deviceId = (string?)null });
        var text = await res.Content.ReadAsStringAsync();
        var json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject;
        // a badge answer carries status as text; the request limiter's 429 problem carries status as a number (its type names the limit)
        var state = json?["status"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : (string?)json?["type"];
        return ((int)res.StatusCode, state);
    }

    // Expected red (3dc21ce2): the badge sign-in shares the 20-per-60-s "credentials" window of the address, so sign-in 21 is 429 rate_limited.
    [Fact] // FR-1: 30 successful badge sign-ins (three operators at one kiosk) from one address inside 60 s: none is 429; control: the password sign-in from that address still has its own 20 per 60 s (20 answered, the 21st 429)
    public async Task FR_1_GivenThirtySuccessfulBadgeSignInsFromOneAddress_WhenWithinWindow_ThenNoneLimitedAndPasswordSignInKeepsTwentyPerWindow()
    {
        var key = Guid.NewGuid().ToString("N")[..8];
        var o = await fx.SeedOrgAsync($"qa-r17fr1-{key}", $"QA R17 FR1 {key}");
        var admin = await fx.SessionAsync(o.Code, o.AdminEmail);
        var codes = new List<string>();
        foreach (var name in new[] { "Ada", "Ben", "Cleo" })
            codes.Add(await R5Labels.IssueBadgeAsync(admin, await fx.OperatorAsync(o.OrgId, $"{name} Operator", $"{name.ToLowerInvariant()}.{key}@{o.Code}.test"), Pin));
        await using var host = LimitedHost();
        var kiosk = "203.0.113." + Random.Shared.Next(10, 250);

        var problems = new List<string>();
        for (var i = 0; i < BadgeSignIns; i++)
        {
            var r = await BadgeSignInAsync(host, o.Code, kiosk, codes[i % codes.Count]);
            if (r.Status != 200 || r.State != "signed_in") problems.Add($"#{i + 1}: {r.Status} {r.State}");
        }

        Assert.True(problems.Count == 0, $"{BadgeSignIns} successful badge sign-ins from one address inside the window are all signed in (badge window, not the 20-per-60-s password window): " + string.Join("; ", problems));

        // control: the password sign-in from the same address keeps its own 20 per 60 s (no account: no lockout of a real user)
        var email = $"nobody.{Guid.NewGuid():N}"[..20] + "@qa-fr1.test";
        var a = From(host, kiosk);
        var statuses = new List<int>();
        for (var i = 0; i < 20; i++)
        {
            using var res = await a.PostAsync("/api/v1/auth/sign-in", new { organization = o.Code, email, password = "not-the-password-" + i });
            statuses.Add((int)res.StatusCode);
        }

        Assert.True(statuses.All(s => s != 429), "the first 20 password sign-ins from the address are answered normally (badge sign-ins did not use the password window): " + string.Join(",", statuses));
        using var limited = await a.PostAsync("/api/v1/auth/sign-in", new { organization = o.Code, email, password = "not-the-password-21" });
        Assert.True(limited.StatusCode == HttpStatusCode.TooManyRequests, $"the 21st password sign-in from the address is 429 (20 per 60 s kept), got {(int)limited.StatusCode}");
    }
}

/// <summary>
/// Run 17 final review fix round (QA red first; tests only, grounded at 3dc21ce2): FR-5, the DVIR defect photo (S17-16, FleetDriverService.cs
/// PhotoAcceptableAsync ~:776). Today an accepted photo is left attached to nothing (AttachedToType null), so the same file id passes the check
/// again and a second regulated DVIR can name the same photo. CONTRACT (option-neutral): a second DVIR naming a photo id that an accepted DVIR already
/// carries is 422 at defects[0].photoFileId and stores nothing. Both fixes satisfy it: attaching the file to the DVIR record on acceptance
/// (AttachedToType/AttachedToId set; PhotoAcceptableAsync then refuses it), or refusing a photo id another record already references.
/// Files are planted by SQL as the superuser (setup only), as Run17RoundR4DataDvirPhotoTests. World: the Run 13 R2 DVIR world. Synthetic data only.
/// </summary>
public sealed class Run17FinalReviewDvirPhotoTests(TestDatabase fx)
{
    private async Task<Guid> FileAsync(Guid org, Guid by, string name)
    {
        var id = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.file_object (org_id, id, original_name, content_type, size_bytes, sha256, storage_key, scan_status, created_by, updated_by)
            VALUES (@o, @i, @n, 'image/jpeg', 2048, @h, @k, 'not_scanned', @b, @b)
            """, ("o", org), ("i", id), ("n", name), ("h", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(id.ToByteArray()))),
            ("k", $"{org}/r17fr5/{id:N}"), ("b", by));
        return id;
    }

    private static Dictionary<string, object?> BodyWithPhoto(Dv d, Guid photo, Df defect) =>
        DvirBody(d.T114, Run9.R9Clk.Now, [defect], d.Jamal.Pin, change: b => ((Dictionary<string, object?>[])b["defects"]!)[0]["photoFileId"] = photo);

    private Task<long> EntriesNamingAsync(Guid org, Guid photo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_entry WHERE fields::text LIKE @p", ("p", $"%{photo}%"));

    // Expected red (3dc21ce2): the accepted photo stays attached to nothing, so the second DVIR with the same photo id is 201 and two entries name it.
    [Fact] // FR-5: Jamal's DVIR with his own photo is accepted; a later DVIR naming the same photo id is 422 at defects[0].photoFileId and stores nothing; control: a later DVIR with a fresh own photo is 201 (a second report is otherwise allowed)
    public async Task FR_5_GivenPhotoOnAcceptedDvir_WhenSecondDvirNamesSamePhoto_Then422AndNothingStored()
    {
        var d = await DvirWorldAsync(fx, "r17fr5");
        await MoveAsync(fx, d.W, At(3, 8, 7, 30));
        var photo = await FileAsync(d.Org, d.Jamal.Id, "fr5-photo.jpg");

        var first = await PostAsync(d.Jamal.Client, BodyWithPhoto(d, photo, TireBulge));
        Assert.True(first.StatusCode == HttpStatusCode.Created, $"setup: the first DVIR with Jamal's own photo is accepted: {(int)first.StatusCode} {await first.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await EntriesNamingAsync(d.Org, photo));

        await MoveAsync(fx, d.W, At(3, 8, 9, 30));
        var before = await DvirCountAsync(fx, d.Org, d.T114);
        var reuse = await PostAsync(d.Jamal.Client, BodyWithPhoto(d, photo, MarkerLamp));
        var text = await reuse.Content.ReadAsStringAsync();
        Assert.True(reuse.StatusCode == (HttpStatusCode)422, $"a second DVIR naming the photo an accepted DVIR carries is 422, got {(int)reuse.StatusCode}: {text}");
        Assert.Contains("defects[0].photoFileId", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await DvirCountAsync(fx, d.Org, d.T114));
        Assert.Equal(1L, await EntriesNamingAsync(d.Org, photo));

        // control: a fresh own photo on a later report is accepted
        var fresh = await FileAsync(d.Org, d.Jamal.Id, "fr5-fresh.jpg");
        var ok = await PostAsync(d.Jamal.Client, BodyWithPhoto(d, fresh, MarkerLamp));
        Assert.True(ok.StatusCode == HttpStatusCode.Created, $"control: a later DVIR with a fresh own photo is accepted: {(int)ok.StatusCode} {await ok.Content.ReadAsStringAsync()}");
    }
}
