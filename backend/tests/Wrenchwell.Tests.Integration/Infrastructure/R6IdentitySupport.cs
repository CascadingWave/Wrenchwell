using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>
/// Round R6c helpers. A second in-process API host that (a) takes the client address from the X-Test-Remote-Ip header,
/// because the in-process test server has no remote address and the address allow-list (PLT-19) needs one, and (b)
/// captures every log line it writes, so secret-scanning tests (PLT-21 AC1, PLT-20 AC5) read the real log output.
/// </summary>
public static class R6
{
    public const string RemoteIpHeader = "X-Test-Remote-Ip";

    private static readonly Lazy<(WebApplicationFactory<Program> Host, CapturingLoggerProvider Logs)> Lazy = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

    public static WebApplicationFactory<Program> Host(TestDatabase fx)
    {
        _ = fx.Api; // the base factory (and the test database redirection) first
        return Lazy.Value.Host;
    }

    public static CapturingLoggerProvider Logs => Lazy.Value.Logs;

    private static (WebApplicationFactory<Program>, CapturingLoggerProvider) Create()
    {
        var logs = new CapturingLoggerProvider();
        var host = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.ConfigureLogging(l => l.AddProvider(logs).SetMinimumLevel(LogLevel.Information));
            b.ConfigureServices(s => s.AddSingleton<IStartupFilter, RemoteIpStartupFilter>());
        });
        return (host, logs);
    }

    private sealed class RemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(RemoteIpHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    /// <summary>A person with a baseline role, signed in on the R6 host from an address (fresh user: the TOTP enrolment runs once per user).</summary>
    public static async Task<(Guid Id, string Email, ApiClient Client)> PersonAsync(TestDatabase fx, ApprovalOrg o, string name, string role, string ip = "198.51.100.10")
    {
        var email = $"{name.ToLowerInvariant().Replace(' ', '.')}.{Guid.NewGuid():N}"[..40] + $"@{o.Org.Code}.test";
        var id = await fx.CreateUserAsync(o.Org.OrgId, name, email, role);
        var client = await ApiClient.SignInWithEnrolmentAsync(Host(fx), o.Org.Code, email, fx.Password, new Dictionary<string, string> { [RemoteIpHeader] = ip });
        return (id, email, client);
    }

    /// <summary>A plain HTTP client for machine calls: no cookies, no CSRF token; the key goes in the X-Api-Key header.</summary>
    public static HttpClient Machine(TestDatabase fx, string? key)
    {
        var http = fx.Api.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        if (key is not null) http.DefaultRequestHeaders.Add("X-Api-Key", key);
        return http;
    }

    public static Task<HttpResponseMessage> PostJsonAsync(HttpClient http, string path, object body) => http.PostAsJsonAsync(path, body);

    public static async Task<Guid> ServiceAccountAsync(ApiClient admin, Guid owner, string name, params string[] scopes) =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/service-accounts", new { name, purpose = "QA machine client", ownerUserId = owner, scopes })))["id"]!);

    public static async Task<JsonObject> KeyAsync(ApiClient admin, Guid account, DateOnly expiresOn, params string[] scopes) =>
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/service-accounts/{account}/keys", new { label = "qa key", scopes, expiresOn }));

    public static Task<long> AuditCountAsync(this TestDatabase fx, Guid org, string action, Guid? entity = null) =>
        entity is { } e
            ? fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", action), ("e", e))
            : fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", action));

    public static Guid NewId() => Ids.New();
}

/// <summary>Collects formatted log lines (with exception text) of one host.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _lines = new();

    public IReadOnlyList<string> Lines => [.. _lines];

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _lines);

    public void Dispose()
    {
    }

    private sealed class Logger(string category, ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {exception}");
    }
}
