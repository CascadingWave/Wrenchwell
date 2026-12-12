using System.Text;
using Wrenchwell.Modules.Identity;

namespace Wrenchwell.Tests.Unit;

/// <summary>PLT-13 second factor: RFC 6238 TOTP (HMAC-SHA1, 30 s step) and the base32 encoding of the manual key.</summary>
public sealed class TotpTests
{
    private static readonly byte[] Rfc6238Secret = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory] // RFC 6238 appendix B (SHA1): the 8-digit values 94287082 and 07081804 truncate to the 6-digit codes below
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    public void PLT13_GivenRfc6238Vector_WhenComputingCode_ThenMatchesTheRfc(long unixSeconds, string expected)
    {
        var step = Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(unixSeconds));
        Assert.Equal(expected, Totp.Code(Rfc6238Secret, step));
    }

    [Fact]
    public void PLT13_GivenTimeWithinStep_WhenComputingStep_ThenThirtySecondBoundaries()
    {
        Assert.Equal(1, Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(59)));
        Assert.Equal(2, Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(60)));
        Assert.Equal(0, Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(29)));
    }

    [Fact]
    public void PLT13_GivenCodeOfAdjacentStep_WhenVerifyingWithWindowOne_ThenAcceptedWithThatStep_AndTwoStepsAwayRejected()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1111111109);
        var step = Totp.StepAt(now);
        Assert.Equal(step, Totp.Verify(Rfc6238Secret, "081804", now, 1));
        Assert.Equal(step + 1, Totp.Verify(Rfc6238Secret, Totp.Code(Rfc6238Secret, step + 1), now, 1));
        Assert.Null(Totp.Verify(Rfc6238Secret, Totp.Code(Rfc6238Secret, step + 2), now, 1));
    }

    [Theory] // boundary/negative inputs: wrong length, non-digits, empty, whitespace
    [InlineData("")]
    [InlineData("08180")]
    [InlineData("0818044")]
    [InlineData("08180a")]
    [InlineData("      ")]
    [InlineData("081 804")]
    public void PLT13_GivenMalformedCode_WhenVerifying_ThenRejected(string code) =>
        Assert.Null(Totp.Verify(Rfc6238Secret, code, DateTimeOffset.FromUnixTimeSeconds(1111111109), 1));

    [Theory] // RFC 4648 section 10 test vectors (without padding, as used in otpauth URIs)
    [InlineData("", "")]
    [InlineData("f", "MY")]
    [InlineData("fo", "MZXQ")]
    [InlineData("foo", "MZXW6")]
    [InlineData("foob", "MZXW6YQ")]
    [InlineData("fooba", "MZXW6YTB")]
    [InlineData("foobar", "MZXW6YTBOI")]
    [InlineData("12345678901234567890", "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ")]
    public void PLT13_GivenBytes_WhenBase32Encoding_ThenMatchesRfc4648(string input, string expected) =>
        Assert.Equal(expected, Totp.ToBase32(Encoding.ASCII.GetBytes(input)));

    [Fact]
    public void PLT13_GivenSecret_WhenBuildingOtpAuthUri_ThenCarriesBase32SecretIssuerDigitsAndPeriod()
    {
        var uri = Totp.OtpAuthUri("Wrenchwell", "ada@example.test", Rfc6238Secret);
        Assert.Equal("otpauth://totp/Wrenchwell:ada%40example.test?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&issuer=Wrenchwell&digits=6&period=30", uri);
    }

    [Fact]
    public void PLT13_GivenNewSecret_WhenGenerated_Then160BitsAndNotRepeated()
    {
        var a = Totp.NewSecret();
        Assert.Equal(20, a.Length);
        Assert.NotEqual(a, Totp.NewSecret());
    }
}
