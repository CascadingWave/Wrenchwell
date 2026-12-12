using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Operations;

/// <summary>
/// Records every outbound attempt the process makes: HTTP requests (DiagnosticListener "HttpHandlerDiagnosticListener"),
/// socket connects ("System.Net.Sockets" ConnectStart) and name lookups ("System.Net.NameResolution" ResolutionStart).
/// The in-process stand-in for the PLT-04 packet capture and DNS sinkhole.
/// </summary>
public sealed class EgressRecorder : EventListener, IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
{
    private readonly IDisposable _subscription;

    public EgressRecorder() => _subscription = DiagnosticListener.AllListeners.Subscribe(this);

    public ConcurrentQueue<string> HttpRequests { get; } = new();

    public ConcurrentQueue<string> Connects { get; } = new();

    public ConcurrentQueue<string> Lookups { get; } = new();

    public void Clear()
    {
        HttpRequests.Clear();
        Connects.Clear();
        Lookups.Clear();
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name is "System.Net.Sockets" or "System.Net.NameResolution") EnableEvents(source, EventLevel.Informational);
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventSource.Name == "System.Net.Sockets" && e.EventName == "ConnectStart") Connects.Enqueue(e.Payload?[0]?.ToString() ?? "?");
        if (e.EventSource.Name == "System.Net.NameResolution" && e.EventName == "ResolutionStart") Lookups.Enqueue(e.Payload?[0]?.ToString() ?? "?");
    }

    public void OnNext(DiagnosticListener value)
    {
        if (value.Name == "HttpHandlerDiagnosticListener") value.Subscribe(this);
    }

    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (value.Key is "System.Net.Http.HttpRequestOut.Start" or "System.Net.Http.Request") HttpRequests.Enqueue(value.Value?.ToString() ?? "?");
    }

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }

    /// <summary>True for a SocketAddress text ("InterNetwork:16:{port,port,a,b,c,d,...}") on the loopback interface.</summary>
    public static bool IsLoopback(string socketAddress)
    {
        var open = socketAddress.IndexOf('{', StringComparison.Ordinal);
        if (open < 0) return false;
        var bytes = socketAddress[(open + 1)..].TrimEnd('}').Split(',').Select(b => byte.Parse(b.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if (socketAddress.StartsWith("InterNetworkV6", StringComparison.Ordinal))
        {
            var addr = new IPAddress(bytes[6..22]);
            return IPAddress.IsLoopback(addr) || (addr.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(addr.MapToIPv4()));
        }

        return socketAddress.StartsWith("InterNetwork", StringComparison.Ordinal) && bytes[2] == 127;
    }

    public override void Dispose()
    {
        _subscription.Dispose();
        base.Dispose();
    }
}

/// <summary>Fails any outbound HTTP call made through IHttpClientFactory (the product makes none; this proves it).</summary>
public sealed class NoEgressHandler : HttpMessageHandler
{
    public static int Attempts;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Attempts);
        throw new HttpRequestException($"Outbound call refused by the no-egress test: {request.RequestUri?.Host}");
    }
}

/// <summary>
/// PLT-04 AC1/AC4/AC6 (in-process form) and PLT-28 AC3: the API host boots with every outbound HTTP handler replaced by
/// one that fails, and sign-in, invitation, export and notification dispatch (SMTP not configured) attempt no
/// outbound HTTP request, no socket connection off the loopback interface and no name lookup outside the allow-list.
/// A test email to the configured SMTP host contacts only that host. The container-level packet capture and DNS
/// sinkhole (AC2) remain an ops-script item.
/// </summary>
public sealed class NoEgressTests(TestDatabase fx)
{
    private static readonly string[] AllowedLookups = ["localhost", "127.0.0.1", "::1", Environment.MachineName];

    [Fact]
    public async Task PLT04_AC1_AC4_GivenNoEgressHost_WhenMainFlowsRun_ThenNoOutboundAttempt()
    {
        var o = await R2.OrgAsync(fx, "egress");
        using var recorder = new EgressRecorder();
        await using var factory = fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddHttpClient();
            s.ConfigureAll<HttpClientFactoryOptions>(opt => opt.HttpMessageHandlerBuilderActions.Add(h => h.PrimaryHandler = new NoEgressHandler()));
        }));

        // control: the trap works - an outbound call through the host's client factory is refused and counted
        var before = NoEgressHandler.Attempts;
        var client = factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient();
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://egress-probe.invalid/"));
        Assert.Equal(before + 1, NoEgressHandler.Attempts);
        recorder.Clear();
        before = NoEgressHandler.Attempts;

        // sign-in with first-time MFA enrolment
        var admin = await ApiClient.SignInWithEnrolmentAsync(factory, o.Org.Code, o.Org.AdminEmail, fx.Password);
        // invitation
        var role = await fx.RoleIdAsync(o.Org.OrgId, Modules.Tenancy.Contracts.BaselineRoles.Technician);
        await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users", new { fullName = "Egress Invitee", email = "invitee@egress.test", roleId = role, allSites = true }));
        // export
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "app_user", entityId = o.Org.TechId, formats = new[] { "readable", "electronic" } }));
        // notification dispatch with SMTP not configured, then the worker's delivery cycle
        var r = await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.TransferRequested, [o.Org.TechId, o.Org.AdminId], new() { ["asset"] = "AST-EGRESS", ["from"] = "A", ["to"] = "B" });
        Assert.All(r.Recipients, x => Assert.Equal("not_configured", x.EmailOutcome));
        await fx.NotificationCycleAsync(o.Org.OrgId);
        var inbox = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/notifications"));
        Assert.True((int)inbox["total"]! >= 1);
        await R2.OkJsonAsync(await admin.GetAsync("/api/v1/about"));

        Assert.Equal(before, NoEgressHandler.Attempts);
        Assert.Empty(recorder.HttpRequests);
        Assert.All(recorder.Connects, c => Assert.True(EgressRecorder.IsLoopback(c), $"non-loopback connection attempted: {c}"));
        Assert.All(recorder.Lookups, l => Assert.Contains(l, AllowedLookups));

        // PLT-28 AC3 / PLT-04 AC4: with a mail server configured, a test email contacts that host only
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink);
        recorder.Clear();
        var sent = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/settings/mail/test", new { to = "ada@example.test" }));
        Assert.Equal("sent", (string?)sent["outcome"]);
        Assert.Equal(1, sink.Connections);
        Assert.NotEmpty(recorder.Connects);
        Assert.All(recorder.Connects, c => Assert.True(EgressRecorder.IsLoopback(c), $"non-loopback connection attempted: {c}"));
        Assert.Empty(recorder.HttpRequests);
    }

    [Fact] // control for the recorder's address check
    public void PLT04_GivenSocketAddresses_WhenClassified_ThenOnlyLoopbackAccepted()
    {
        Assert.True(EgressRecorder.IsLoopback("InterNetwork:16:{21,59,127,0,0,1,0,0,0,0,0,0,0,0}"));
        Assert.False(EgressRecorder.IsLoopback("InterNetwork:16:{0,80,93,184,216,34,0,0,0,0,0,0,0,0}"));
        Assert.True(EgressRecorder.IsLoopback("InterNetworkV6:28:{21,59,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,1,0,0,0,0}"));
        Assert.False(EgressRecorder.IsLoopback("InterNetworkV6:28:{0,80,0,0,0,0,38,6,40,0,2,32,0,1,2,72,24,147,37,200,25,70,0,0,0,0}"));
    }
}
