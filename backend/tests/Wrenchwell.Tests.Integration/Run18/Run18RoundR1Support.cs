using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 round R1 helpers (QA, red first). A SECOND in-process API host on the same test database: its own DI container (so its own
/// singletons: the in-memory IntakeQrOnce holder of today, the request limiters), the same configuration, the same Data Protection key
/// path. The first host is <see cref="TestDatabase.Api"/>. Synthetic data only; no password or token is ever printed.
/// Limitation (FX18-3): a STATIC field of a product class is one value per test PROCESS, so two in-process hosts share it; only a
/// structural check can prove a static window is gone (Run18RoundR1Tests).
/// </summary>
public static class R18
{
    private static readonly object Sync = new();
    private static WebApplicationFactory<Program>? host2;

    /// <summary>The second API host (built once per run, never disposed, like R6.Host).</summary>
    public static WebApplicationFactory<Program> Host2(TestDatabase fx)
    {
        _ = fx.Api;
        lock (Sync) return host2 ??= fx.Api.WithWebHostBuilder(_ => { });
    }

    public static HttpClient Raw(WebApplicationFactory<Program> host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });

    /// <summary>A minimal intake link body (disabled on create) at the organization's main site.</summary>
    public static Dictionary<string, object?> LinkBody(ApprovalOrg o) => new()
    {
        ["siteId"] = o.Org.SiteId,
        ["label"] = $"R18 poster {Guid.NewGuid():N}"[..20],
        ["scopeLocationId"] = o.Org.SiteId,
        ["emergencyNotice"] = "This form is not for emergencies. Call 555-0100 for anything dangerous.",
        ["showSiteName"] = false,
        ["holdUnknownContacts"] = true,
        ["expiresAt"] = null,
    };

    public static string Qr(Guid link) => $"{RqQa.Links}/{link}/qr";

    /// <summary>Runs two calls released at the same moment (a start gate), the way two hosts answer one burst.</summary>
    public static async Task<(T A, T B)> TogetherAsync<T>(Func<Task<T>> a, Func<Task<T>> b)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ta = Task.Run(async () => { await gate.Task; return await a(); });
        var tb = Task.Run(async () => { await gate.Task; return await b(); });
        gate.SetResult();
        await Task.WhenAll(ta, tb);
        return (ta.Result, tb.Result);
    }

    /// <summary>Waits (real time) until the TOTP step is later than <paramref name="usedStep"/>; a code is accepted once per step.</summary>
    public static async Task<long> NextStepAsync(long usedStep)
    {
        var step = Totp.StepAt(DateTimeOffset.UtcNow);
        while (step <= usedStep)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            step = Totp.StepAt(DateTimeOffset.UtcNow);
        }

        return step;
    }

    /// <summary>The password step on one host: answers the mfa ticket.</summary>
    public static async Task<string> PasswordStepAsync(WebApplicationFactory<Program> host, string orgCode, string email, string password)
    {
        var c = new ApiClient(host);
        var res = await c.PostAsync("/api/v1/auth/sign-in", new { organization = orgCode, email, password });
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"password step: 200, got {(int)res.StatusCode}");
        var body = (JsonNode.Parse(text) as JsonObject)!;
        Assert.Equal("mfa_required", (string?)body["status"]);
        return (string)body["ticket"]!;
    }

    /// <summary>The second-factor step on one host with a fresh client: (status, body text, the client that holds any session).</summary>
    public static async Task<(HttpStatusCode Status, string Body, ApiClient Client)> MfaStepAsync(WebApplicationFactory<Program> host, string ticket, string code)
    {
        var c = new ApiClient(host);
        var res = await c.PostAsync("/api/v1/auth/mfa/verify", new { ticket, code });
        return (res.StatusCode, await res.Content.ReadAsStringAsync(), c);
    }

    /// <summary>A fresh enrolled staff user (Technician) signed in on the first host; returns the secret and the step used at enrolment.</summary>
    public static async Task<(string Email, ApiClient Client, byte[] Secret, long Step)> EnrolledAsync(TestDatabase fx, ApprovalOrg o, string who)
    {
        var email = $"{who}.{Guid.NewGuid():N}"[..24] + $"@{o.Org.Code}.test";
        await fx.CreateUserAsync(o.Org.OrgId, "R18 " + who, email, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician);
        byte[] secret = [];
        long step = 0;
        var c = await ApiClient.SignInWithEnrolmentAsync(fx.Api, o.Org.Code, email, fx.Password, onEnrolled: (s, st) => { secret = s; step = st; });
        return (email, c, secret, step);
    }

    /// <summary>Envelopes delivered through the device-secret quarantine intake of one host (no bearer, no cookie).</summary>
    public static async Task<HttpResponseMessage> QuarantineAsync(WebApplicationFactory<Program> host, Guid deviceId, string deviceSecret, params object[] envelopes)
    {
        var http = Raw(host);
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/mobile/sync/quarantine");
        req.Headers.TryAddWithoutValidation("X-Device-Id", deviceId.ToString());
        req.Headers.TryAddWithoutValidation("X-Device-Secret", deviceSecret);
        req.Content = JsonContent.Create(new { items = envelopes });
        return await http.SendAsync(req);
    }

    // ------------------------------------------------------------------------------------------- throwaway databases and roles (F1959, F1960)

    /// <summary>The only throwaway databases this round may create or drop.</summary>
    public static string ThrowawayDatabase(string name)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^wrenchwell_20261208_run18_test_[a-z0-9_]+$") || name.Length > 63)
            throw new InvalidOperationException($"Refusing throwaway database '{name}' (outside ^wrenchwell_20261208_run18_test_[a-z0-9_]+$).");
        if (name == TestEnvironment.TestDatabaseName) throw new InvalidOperationException("The shared fixture database is never a throwaway.");
        return name;
    }

    /// <summary>The only throwaway roles this round may create or drop (never ww_owner, ww_app, ww_operator, ww_reporting).</summary>
    public static string ThrowawayRole(string name)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^ww_r18(nc|_mgd)_[a-z0-9_]+$"))
            throw new InvalidOperationException($"Refusing throwaway role '{name}'.");
        return name;
    }

    public static string Stamp() => DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture) + Convert.ToHexString(RandomNumberGenerator.GetBytes(2)).ToLowerInvariant();

    /// <summary>A random password of ASCII letters and digits (never printed).</summary>
    public static string RandomPassword(int length = 24)
    {
        const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        return new string([.. Enumerable.Range(0, length).Select(_ => Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)])]);
    }

    /// <summary>A superuser connection to the cluster's postgres database (no pooling).</summary>
    public static async Task<NpgsqlConnection> SuperPostgresAsync(TestDatabase fx)
    {
        var c = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(fx.Db.SuperConnectionString("postgres", "wrenchwell-tests-r18")) { Pooling = false }.ConnectionString);
        await c.OpenAsync();
        return c;
    }

    /// <summary>A connection as a login role with a password (no pooling), to a database of the cluster.</summary>
    public static async Task<NpgsqlConnection> LoginAsync(TestDatabase fx, string user, string password, string database)
    {
        var c = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
        {
            Host = fx.Db.Host, Port = fx.Db.Port, Database = database, Username = user, Password = password, Pooling = false,
            ApplicationName = "wrenchwell-tests-r18", IncludeErrorDetail = false,
        }.ConnectionString);
        await c.OpenAsync();
        return c;
    }
}
