// Run 3 R7a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R7A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure; Developer rules at Gate 3).
//   public static class WorkOrderLinks
//   {
//       public const string NotFoundCode = "qr_not_found";
//       // the opaque, unguessable 12-character code (moved from WorkOrderService/WorkOrderCreation NewQrCode; app.work_order CHECK
//       // '^[A-Za-z0-9_-]{12}$'); cryptographic randomness, never derived from the number, title, asset or tenant
//       public static string NewQrCode();
//       // the shape check GET /work-orders/by-code/{code} runs first: a malformed code answers the same 404 without a lookup
//       public static bool IsQrCode(string? code);
//       // spec 7.10: {PublicBaseUrl}/w/{qr_code} - exactly one slash between, no trailing slash, nothing else in the text
//       public static string DeepLink(string publicBaseUrl, string qrCode);
//   }
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R7a: the QR deep link's opaque code (WOM-39 AC1, AC2; spec 4.1, 7.10; F127). QrLinkTests (integration) proves the resolve
/// endpoint, the 404 without an oracle and the refusal audit.
/// </summary>
public sealed class QrCodeTests
{
    private static readonly Regex Shape = new("^[A-Za-z0-9_-]{12}$");

    [Fact] // WOM-39-AC2 / spec 4.1: 12 characters of the URL-safe alphabet (the column CHECK)
    public void WOM39_AC2_GivenNewCode_WhenMinted_ThenTwelveUrlSafeCharacters()
    {
        for (var i = 0; i < 200; i++)
        {
            var code = WorkOrderLinks.NewQrCode();
            Assert.Matches(Shape, code);
            Assert.True(WorkOrderLinks.IsQrCode(code));
        }
    }

    [Fact] // WOM-39-AC2 "opaque and unguessable": 5000 codes, no repeats, no common prefix, not all digits (not a number in disguise)
    public void WOM39_AC2_GivenManyCodes_WhenMinted_ThenUniqueAndNotSequential()
    {
        var codes = Enumerable.Range(0, 5000).Select(_ => WorkOrderLinks.NewQrCode()).ToList();
        Assert.Equal(codes.Count, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.True(codes.Select(c => c[..4]).Distinct(StringComparer.Ordinal).Count() > 1000, "no shared prefix (randomness from the first character)");
        Assert.Contains(codes, c => c.Any(char.IsLetter));
    }

    [Theory] // the shape check the resolve endpoint runs before any lookup (same 404 either way)
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("abcDEF123_-x", true)]
    [InlineData("abcDEF123_-", false)] // 11
    [InlineData("abcDEF123_-xy", false)] // 13
    [InlineData("abcDEF123+/x", false)] // plain base64 characters are not in the code alphabet
    [InlineData("abc DEF123_x", false)]
    [InlineData("../../etc/pa", false)]
    public void WOM39_GivenText_WhenShapeChecked_ThenOnlyTheCodeShapePasses(string? text, bool ok)
    {
        Assert.Equal(ok, WorkOrderLinks.IsQrCode(text));
    }

    [Theory] // WOM-39-AC2 / spec 7.10: the decoded text is the application URL plus the opaque code, nothing else
    [InlineData("https://cmms.example.test", "https://cmms.example.test/w/abcDEF123_-x")]
    [InlineData("https://cmms.example.test/", "https://cmms.example.test/w/abcDEF123_-x")]
    [InlineData("http://127.0.0.1:4400", "http://127.0.0.1:4400/w/abcDEF123_-x")]
    public void WOM39_AC2_GivenBaseUrl_WhenLinkBuilt_ThenBasePlusCodeOnly(string baseUrl, string expected)
    {
        Assert.Equal(expected, WorkOrderLinks.DeepLink(baseUrl, "abcDEF123_-x"));
    }

    [Fact] // negative: a malformed code is never turned into a link
    public void WOM39_GivenMalformedCode_WhenLinkBuilt_ThenRefused()
    {
        Assert.ThrowsAny<ArgumentException>(() => WorkOrderLinks.DeepLink("https://cmms.example.test", "WO-000123"));
        Assert.ThrowsAny<ArgumentException>(() => WorkOrderLinks.DeepLink("https://cmms.example.test", "abc/../x1234"));
    }

    [Fact] // WOM-39-AC3 code name of the contract
    public void WOM39_AC3_GivenNotFoundCode_WhenRead_ThenContractCode()
    {
        Assert.Equal("qr_not_found", WorkOrderLinks.NotFoundCode);
    }
}
