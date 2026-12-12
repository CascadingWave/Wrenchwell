using Wrenchwell.Modules.Identity;

namespace Wrenchwell.Tests.Unit.Run2;

/// <summary>
/// Run 2 Gate 4, CSE-R2-05: ExternalSignInService.SafeReturn (the return URL of OIDC and SAML sign-in, put in the state / RelayState)
/// accepts only a local path. Browsers strip TAB, CR and LF inside a URL, so "/\t/evil.example" becomes "//evil.example", a
/// protocol-relative URL to another site; a percent-encoded control (%09) is decoded by some routers the same way. Contract: any
/// value containing a character below 0x20 (raw or %-encoded as %00-%1F) answers "/"; ordinary local paths are kept.
/// </summary>
public sealed class SafeReturnTests
{
    [Theory] // CSE-R2-05: control characters that a browser drops would turn the path into //evil.example: refused to "/"
    [InlineData("/\t/evil.example")]
    [InlineData("/\n/evil.example")]
    [InlineData("/\r/evil.example")]
    [InlineData("/%09/evil.example")]
    [InlineData("/%0a/evil.example")]
    [InlineData("/%0D/evil.example")]
    [InlineData("/\u0000/evil.example")]
    [InlineData("/\u001f/evil.example")]
    [InlineData("/admin/\u000busers")]
    public void CSE_R2_05_GivenReturnUrlWithControlCharacter_WhenMadeSafe_ThenRoot(string url)
    {
        Assert.Equal("/", ExternalSignInService.SafeReturn(url));
    }

    [Theory] // CSE-R2-05 controls: local paths stay; the existing refusals (absolute, protocol-relative, backslash, empty) stay "/"
    [InlineData("/admin/users", "/admin/users")]
    [InlineData("/assets?x=1", "/assets?x=1")]
    [InlineData("/assets/custody/check-out?code=AST-000231", "/assets/custody/check-out?code=AST-000231")]
    [InlineData("//evil.example", "/")]
    [InlineData("https://evil.example/", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("", "/")]
    [InlineData(null, "/")]
    public void CSE_R2_05_GivenOrdinaryValues_WhenMadeSafe_ThenLocalPathsKeptOthersRoot(string? url, string expected)
    {
        Assert.Equal(expected, ExternalSignInService.SafeReturn(url));
    }
}
