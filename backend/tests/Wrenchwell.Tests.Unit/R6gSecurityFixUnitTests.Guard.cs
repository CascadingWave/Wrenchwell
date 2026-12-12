using System.Net;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;

namespace Wrenchwell.Tests.Unit;

/// <summary>R6g item 1 (D87): the hosted-organization refusal end to end, and the connect-time check on its own.</summary>
public sealed partial class R6gSecurityFixUnitTests
{
    // the test server stands in for a public provider: 127.0.0.1 counts as public here, every other address keeps the real rule
    private static bool LoopbackV4IsPublic(IPAddress a) => !a.Equals(IPAddress.Loopback) && PrivateNetworkPolicy.IsPrivate(a);

    [Fact] // R6g item 1: hosted organization, a public provider host whose token endpoint redirects to an internal address: refused, the internal address is never contacted
    public async Task R6g_1_GivenHostedOrganization_WhenTokenEndpointRedirectsToPrivateAddress_ThenRefusedAndNeverContacted()
    {
        await using var server = await RedirectServer.StartAsync();
        var provider = new OidcExternalLoginProvider(new SingleClientFactory(new HttpClient(new PrivateNetworkGuardHandler(LoopbackV4IsPublic)
        {
            InnerHandler = PrivateNetworkPolicy.CreatePrimaryHandler(LoopbackV4IsPublic),
        })));
        var config = new ExternalProviderConfig(Guid.NewGuid(), "oidc", "https://issuer.test", $"http://127.0.0.1:{server.Port}/authorize",
            $"http://127.0.0.1:{server.Port}/token", $"http://127.0.0.1:{server.Port}/jwks", "client", "secret", "openid", "email", AllowPrivateNetwork: false);

        await Assert.ThrowsAsync<ExternalLoginRejectedException>(() => provider.CompleteAsync(config,
            new ExternalChallenge("state", "nonce", "verifier", "https://app.test/callback"), new ExternalCallback("code", null, null)));
        Assert.Equal(["/token"], server.Paths);
    }

    [Fact] // R6g item 1: the address check runs when the connection is made, on the addresses actually connected to (no DNS rebinding window)
    public async Task R6g_1_GivenConnectTimeGuard_WhenHostResolvesToPrivateAddress_ThenConnectionRefused()
    {
        await using var server = await RedirectServer.StartAsync();
        // no pre-check handler: only the primary handler's connect callback stands between the request and the address
        using var client = new HttpClient(PrivateNetworkPolicy.CreatePrimaryHandler(LoopbackV4IsPublic));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"http://localhost:{server.Port}/meta"));
        Assert.Empty(server.Paths);

        // control: the same handler with private addresses allowed for the request (installed mode) connects
        var allowed = new HttpRequestMessage(HttpMethod.Get, $"http://localhost:{server.Port}/meta");
        allowed.Options.Set(PrivateNetworkPolicy.AllowKey, true);
        using var ok = await client.SendAsync(allowed);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact] // R6g item 5: an error file read for import gets exactly the neutralising quote removed; any other file is read as written
    public void R6g_5_GivenErrorFile_WhenParsedForImport_ThenNeutralisingQuoteRemovedOnly()
    {
        var source = "external_key,name,note\nK1,-5,=SUM(A1)\nK2,'already quoted,@cmd\n";
        var doc = Modules.Imports.Csv.Parse(System.Text.Encoding.UTF8.GetBytes(source));
        var results = new List<Data.Entities.ImportRowResult>
        {
            new() { RowNumber = 2, Outcome = "error", RawValues = "{}", Messages = "[]" },
            new() { RowNumber = 3, Outcome = "error", RawValues = "{}", Messages = "[]" },
        };
        var back = Modules.Imports.Csv.ParseForImport(Modules.Imports.ImportService.ErrorFile(doc, results));
        Assert.Equal(["K1", "-5", "=SUM(A1)"], back.Rows[0].Cells.Take(3));
        Assert.Equal(["K2", "'already quoted", "@cmd"], back.Rows[1].Cells.Take(3));

        // a file without the error-file columns is read exactly as written (a value that starts with '- stays as it is)
        var plain = Modules.Imports.Csv.ParseForImport(System.Text.Encoding.UTF8.GetBytes("external_key,name\nK1,'-5\n"));
        Assert.Equal("'-5", plain.Rows[0].Cells[1]);
        Assert.Equal("'x", Modules.Imports.Csv.Restore("'x"));
        Assert.Equal("'", Modules.Imports.Csv.Restore("'"));
    }

    private sealed class SingleClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
}
