using System.Net;
using Wrenchwell.Modules.Identity;

namespace Wrenchwell.Tests.Unit;

/// <summary>
/// Review fix round R6h (decision D88), CR3: the OIDC primary handler must connect directly to the identity provider.
/// With a proxy in effect the connect-time private-address check (R6g item 1) would see the proxy's address, not the
/// provider's, so the handler does not use a proxy at all. Red on d1ee8e3 (the request went through the proxy), green after.
/// </summary>
public sealed partial class R6gSecurityFixUnitTests
{
    [Fact] // R6h CR3: a proxy configured for the process (HTTPS_PROXY/HTTP_PROXY, or an explicit proxy) is not used: the provider is contacted directly
    public async Task R6h_CR3_GivenProxyConfigured_WhenOidcHandlerCallsProvider_ThenConnectsDirectlyAndProxyNeverContacted()
    {
        await using var provider = await RedirectServer.StartAsync();
        await using var proxy = await RedirectServer.StartAsync(); // answers 200 too, so a proxied request would succeed and be visible here

        var handler = PrivateNetworkPolicy.CreatePrimaryHandler(LoopbackV4IsPublic);
        // what HTTPS_PROXY/HTTP_PROXY would give the handler, without the loopback bypass of WebProxy, so the test is not
        // passed by the bypass rule but only by the handler not using a proxy
        handler.Proxy = new EveryRequestProxy(new Uri($"http://127.0.0.1:{proxy.Port}"));
        using var client = new HttpClient(handler);

        using var response = await client.GetAsync($"http://127.0.0.1:{provider.Port}/meta");

        Assert.Empty(proxy.Paths);
        Assert.Equal(["/meta"], provider.Paths);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(handler.UseProxy);
    }

    [Theory] // R6h CR4: neutralise then restore gives the original value back, also for values that already start with apostrophes before a trigger
    [InlineData("'=A1")]
    [InlineData("''-5")]
    [InlineData("'''+1")]
    [InlineData("'@cmd")]
    [InlineData("'\tx")]
    [InlineData("-5")]
    [InlineData("=SUM(1)")]
    [InlineData("plain text")]
    [InlineData("'")]
    [InlineData("''")]
    [InlineData("'x")]
    [InlineData("")]
    public void R6h_CR4_GivenAnyCellValue_WhenNeutralisedThenRestored_ThenOriginalValue(string value)
    {
        var written = Modules.Imports.Csv.Neutralise(value);
        Assert.Equal(value, Modules.Imports.Csv.Restore(written));
        // what a spreadsheet would run as a formula never starts the written cell
        Assert.False(written.Length > 0 && written[0] is '=' or '+' or '-' or '@' or '\t' or '\r');
    }

    [Fact] // R6h CR4: the whole error-file path (write, parse for import) keeps values that start with apostrophes before a trigger
    public void R6h_CR4_GivenErrorFileWithApostropheValues_WhenParsedForImport_ThenOriginalValues()
    {
        string[] values = ["'=A1", "''-5", "-5", "=SUM(1)", "plain text", "'"];
        var source = "external_key," + string.Join(',', values.Select((_, i) => "c" + i)) + "\nK1," + string.Join(',', values) + "\n";
        var doc = Modules.Imports.Csv.Parse(System.Text.Encoding.UTF8.GetBytes(source));
        Assert.Equal(values, doc.Rows[0].Cells.Skip(1)); // setup: the parser reads the values as written
        var results = new List<Data.Entities.ImportRowResult> { new() { RowNumber = 2, Outcome = "error", RawValues = "{}", Messages = "[]" } };
        var back = Modules.Imports.Csv.ParseForImport(Modules.Imports.ImportService.ErrorFile(doc, results));
        Assert.Equal(values, back.Rows[0].Cells.Skip(1).Take(values.Length));
    }

    private sealed class EveryRequestProxy(Uri proxy) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public Uri GetProxy(Uri destination) => proxy;
        public bool IsBypassed(Uri host) => false;
    }
}
