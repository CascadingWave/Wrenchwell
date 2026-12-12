using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Identity;

namespace Wrenchwell.Tests.Unit;

/// <summary>
/// Gate 4 fix round R6g (decision D87): findings of the integrator's /code-review medium self-check on f75d2a3.
/// Item 1 (OIDC redirects followed below the private-network guard), item 8 (audit redaction too narrow after R6f
/// finding 9) and item 9 (IPv6 forms and reserved IPv4 ranges that reach internal addresses). Red before, green after.
/// </summary>
public sealed partial class R6gSecurityFixUnitTests
{
    // ---------------------------------------------------------------- item 1: redirects

    [Fact] // R6g item 1: the registered OIDC client never follows a redirect (an identity provider endpoint must not redirect)
    public async Task R6g_1_GivenRegisteredOidcClient_WhenProviderAnswers302_ThenRedirectNotFollowed()
    {
        await using var server = await RedirectServer.StartAsync();
        var services = new ServiceCollection();
        services.AddWrenchwellConfig();
        using var sp = services.BuildServiceProvider();
        var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient(OidcExternalLoginProvider.HttpClientName);

        // private addresses allowed (installed mode) so that the loopback test server is reachable at all: the redirect is what is tested
        var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}/token") { Content = new StringContent("code=x") };
        request.Options.Set(PrivateNetworkPolicy.AllowKey, true);
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.DoesNotContain("/meta", server.Paths);
    }

    // ---------------------------------------------------------------- item 9: address forms

    [Theory] // R6g item 9: IPv6 forms that embed an internal IPv4 address, and reserved IPv4 ranges, are private
    [InlineData("64:ff9b::a9fe:a9fe")]      // NAT64 well-known prefix -> 169.254.169.254
    [InlineData("64:ff9b::a00:1")]          // NAT64 -> 10.0.0.1
    [InlineData("2002:a9fe:a9fe::1")]       // 6to4 -> 169.254.169.254
    [InlineData("2002:c0a8:0101::")]        // 6to4 -> 192.168.1.1
    [InlineData("::7f00:1")]                // IPv4-compatible ::127.0.0.1
    [InlineData("::a9fe:a9fe")]             // IPv4-compatible ::169.254.169.254
    [InlineData("::ffff:10.0.0.1")]         // IPv4-mapped (already covered, kept as a control of the mapping path)
    [InlineData("198.18.0.1")]              // benchmarking 198.18.0.0/15
    [InlineData("198.19.255.254")]
    [InlineData("192.0.0.8")]               // IETF protocol assignments 192.0.0.0/24
    [InlineData("100.64.0.1")]              // carrier-grade NAT 100.64.0.0/10
    [InlineData("100.127.255.254")]
    [InlineData("0.1.2.3")]                 // 0.0.0.0/8
    [InlineData("240.0.0.1")]               // reserved 240.0.0.0/4
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fd00::1")]
    [InlineData("fe80::1")]
    public void R6g_9_GivenInternalAddressForm_WhenChecked_ThenPrivate(string address) =>
        Assert.True(PrivateNetworkPolicy.IsPrivate(IPAddress.Parse(address)), address);

    [Theory] // R6g item 9 controls: public addresses, also inside the translation prefixes, stay public
    [InlineData("8.8.8.8")]
    [InlineData("198.20.0.1")]
    [InlineData("192.0.1.1")]
    [InlineData("100.128.0.1")]
    [InlineData("64:ff9b::808:808")]        // NAT64 -> 8.8.8.8
    [InlineData("2002:808:808::1")]         // 6to4 -> 8.8.8.8
    [InlineData("2606:4700:4700::1111")]
    public void R6g_9_GivenPublicAddress_WhenChecked_ThenNotPrivate(string address) =>
        Assert.False(PrivateNetworkPolicy.IsPrivate(IPAddress.Parse(address)), address);

    // ---------------------------------------------------------------- item 8: redaction

    [Theory] // R6g item 8: any name segment that is a secret word, or a key/hash/code segment qualified by a secret context, is redacted
    [InlineData("secret_key")]
    [InlineData("private_key")]
    [InlineData("signing_key")]
    [InlineData("token_value")]
    [InlineData("access_token_plain")]
    [InlineData("passwordNew")]
    [InlineData("recovery_code_hashes")]
    [InlineData("api_key")]
    [InlineData("credentials")]
    [InlineData("passwd")]
    [InlineData("pin_verifier")]
    [InlineData("key_hash")]
    public void R6g_8_GivenSecretName_WhenChecked_ThenRedacted(string name) => Assert.True(AuditWriter.IsSecretName(name), name);

    [Theory] // R6g item 8 controls: metadata about a secret and business values that merely contain a marker are kept
    [InlineData("password_set_at")]
    [InlineData("token_expires_at")]
    [InlineData("password_history_depth")]
    [InlineData("password_min_length")]
    [InlineData("password_reset_cooldown_minutes")]
    [InlineData("mfa_required_for_staff")]
    [InlineData("assets_keeping_class")]
    [InlineData("spinner")]
    [InlineData("external_key")]
    [InlineData("asset_key")]
    [InlineData("token_endpoint")]
    public void R6g_8_GivenMetadataOrBusinessName_WhenChecked_ThenKept(string name) => Assert.False(AuditWriter.IsSecretName(name), name);

    [Fact] // R6g item 8: through the audit serializer, the members named in the review are written redacted (camelCase dictionary keys too)
    public void R6g_8_GivenReviewedMembers_WhenSerializedForAudit_ThenRedacted()
    {
        var json = AuditWriter.ToJson(new
        {
            SecretKey = "sk-1", PrivateKey = "-----BEGIN", SigningKey = "sig-1", TokenValue = "tv-1", AccessTokenPlain = "atp-1",
            RecoveryCodeHashes = new[] { "rch-1" }, PasswordSetAt = "2026-10-31", AssetsKeepingClass = "Pumps",
            Raw = new Dictionary<string, string> { ["passwordNew"] = "pn-1", ["label"] = "kept" },
        })!;
        foreach (var leaked in new[] { "sk-1", "BEGIN", "sig-1", "tv-1", "atp-1", "rch-1", "pn-1" }) Assert.DoesNotContain(leaked, json, StringComparison.Ordinal);
        var o = JsonNode.Parse(json)!.AsObject();
        Assert.Equal("2026-10-31", (string?)o["password_set_at"]);
        Assert.Equal("Pumps", (string?)o["assets_keeping_class"]);
        Assert.Equal("kept", (string?)o["raw"]!["label"]);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// A minimal HTTP server on 127.0.0.1: /token answers 302 to http://localhost:port/meta (standing in for an internal
    /// address), /meta answers 200 with a body that must never reach the caller. Records the paths it was asked for.
    /// </summary>
    private sealed class RedirectServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly List<string> _paths = [];
        private Task _loop = Task.CompletedTask;

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public IReadOnlyList<string> Paths
        {
            get
            {
                lock (_paths) return _paths.ToList();
            }
        }

        public static Task<RedirectServer> StartAsync()
        {
            var s = new RedirectServer();
            s._listener.Start();
            s._loop = s.LoopAsync();
            return Task.FromResult(s);
        }

        private async Task LoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient c;
                try
                {
                    c = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                _ = Task.Run(() => ServeAsync(c));
            }
        }

        private async Task ServeAsync(TcpClient c)
        {
            using (c)
            {
                var stream = c.GetStream();
                var buffer = new byte[8192];
                var head = new StringBuilder();
                while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    var n = await stream.ReadAsync(buffer);
                    if (n == 0) return;
                    head.Append(Encoding.ASCII.GetString(buffer, 0, n));
                }

                var path = head.ToString().Split(' ')[1];
                lock (_paths) _paths.Add(path);
                var response = path == "/token"
                    ? $"HTTP/1.1 302 Found\r\nLocation: http://localhost:{Port}/meta\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                    : "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 19\r\nConnection: close\r\n\r\n{\"secret\":\"inside\"}";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            await _loop;
            _stop.Dispose();
        }
    }
}
