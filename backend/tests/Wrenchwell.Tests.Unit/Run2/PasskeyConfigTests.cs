using System.Collections;
using System.Reflection;
using Microsoft.Extensions.Configuration;

namespace Wrenchwell.Tests.Unit.Run2;

/// <summary>
/// Run 2 Round C, C-02 (Identity addendum 3.2, RP id rule): Wrenchwell.Modules.Identity.PasskeyOptions.From(IConfiguration)
/// derives the relying party from Notifications:PublicBaseUrl (ServerDomain = its host, no port; Origins = scheme://host[:port])
/// unless Fido2:ServerDomain / Fido2:Origins (comma list) are set. Reached by reflection so this file compiles before the
/// type exists; the result may be any object with a string ServerDomain and an enumerable of strings Origins.
/// </summary>
public sealed class PasskeyConfigTests
{
    private static (string Domain, string[] Origins) From(params (string Key, string Value)[] settings)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value)).Build();
        var type = typeof(Wrenchwell.Modules.Identity.MfaService).Assembly.GetType("Wrenchwell.Modules.Identity.PasskeyOptions");
        Assert.True(type is not null, "Wrenchwell.Modules.Identity.PasskeyOptions exists");
        var from = type!.GetMethod("From", BindingFlags.Public | BindingFlags.Static, [typeof(IConfiguration)]);
        Assert.True(from is not null, "PasskeyOptions.From(IConfiguration) is a public static method");
        var result = from!.Invoke(null, [cfg])!;
        var domain = (string)result.GetType().GetProperty("ServerDomain")!.GetValue(result)!;
        var origins = ((IEnumerable)result.GetType().GetProperty("Origins")!.GetValue(result)!).Cast<object>().Select(o => o.ToString()!).OrderBy(o => o, StringComparer.Ordinal).ToArray();
        return (domain, origins);
    }

    [Fact]
    public void C02_GivenHttpsPublicBaseUrl_WhenDerived_ThenHostAndOriginWithoutDefaultPort()
    {
        var (d, o) = From(("Notifications:PublicBaseUrl", "https://cmms.example.org"));
        Assert.Equal("cmms.example.org", d);
        Assert.Equal(["https://cmms.example.org"], o);
    }

    [Fact]
    public void C02_GivenPublicBaseUrlWithPortAndPath_WhenDerived_ThenDomainHasNoPortOriginKeepsPort()
    {
        var (d, o) = From(("Notifications:PublicBaseUrl", "https://cmms.example.org:8443/app/"));
        Assert.Equal("cmms.example.org", d);
        Assert.Equal(["https://cmms.example.org:8443"], o);
    }

    [Fact]
    public void C02_GivenLocalhostHttpWithPort_WhenDerived_ThenLocalhostAndFullOrigin()
    {
        var (d, o) = From(("Notifications:PublicBaseUrl", "http://localhost:4410"));
        Assert.Equal("localhost", d);
        Assert.Equal(["http://localhost:4410"], o);
    }

    [Fact]
    public void C02_GivenUpperCaseHost_WhenDerived_ThenLowerCase()
    {
        var (d, o) = From(("Notifications:PublicBaseUrl", "https://CMMS.Example.ORG"));
        Assert.Equal("cmms.example.org", d);
        Assert.Equal(["https://cmms.example.org"], o);
    }

    [Fact]
    public void C02_GivenBothOverrides_WhenDerived_ThenOverridesWinAndCommaListIsTrimmed()
    {
        var (d, o) = From(("Notifications:PublicBaseUrl", "https://cmms.example.org"), ("Fido2:ServerDomain", "example.org"),
            ("Fido2:Origins", "https://a.example.org, https://b.example.org:9443"));
        Assert.Equal("example.org", d);
        Assert.Equal(["https://a.example.org", "https://b.example.org:9443"], o);
    }

    [Fact]
    public void C02_GivenOnlyServerDomainOverride_WhenDerived_ThenOriginsStillFromPublicBaseUrl()
    {
        var (d, o) = From(("Notifications:PublicBaseUrl", "https://cmms.example.org:8443"), ("Fido2:ServerDomain", "example.org"));
        Assert.Equal("example.org", d);
        Assert.Equal(["https://cmms.example.org:8443"], o);
    }

    [Fact]
    public void C02_GivenOnlyOriginsOverride_WhenDerived_ThenDomainStillFromPublicBaseUrl()
    {
        var (d, o) = From(("Notifications:PublicBaseUrl", "https://cmms.example.org"), ("Fido2:Origins", "https://cmms.example.org:9443"));
        Assert.Equal("cmms.example.org", d);
        Assert.Equal(["https://cmms.example.org:9443"], o);
    }
}
