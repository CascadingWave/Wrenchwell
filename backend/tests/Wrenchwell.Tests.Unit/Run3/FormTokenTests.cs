// Run 3 R2a (QA, red first). Guarded until the round's types exist; the builder removes the guard (and adds the unit project's
// reference to Wrenchwell.Modules.Work if the type lives there).
// Expected contract type (contract F22; namespace Wrenchwell.Modules.Work):
//   public sealed class IntakeFormTokens(IDataProtectionProvider protection, IClock clock)
//   {
//       public const string Purpose = "requests.intake.form-token";
//       public string Issue(Guid linkId, TimeSpan lifetime);                              // time-limited protector over {linkId, issuedAt, nonce}
//       public FormTokenResult Validate(string? token, Guid linkId, TimeSpan minimumFill);  // never throws
//   }
//   public enum FormTokenResult { Valid, Invalid, Expired, TooFast }
// Invalid covers tampered, wrong purpose, another link's token, garbage and empty. Every non-Valid result maps to the one API code
// form_token_invalid (7.4: refusals are generic for bot controls). Single use is enforced by the database (UNIQUE
// submission_token_hash), not here. Expiry is proven with a short real lifetime (the protector's own clock is real time).
using Microsoft.AspNetCore.DataProtection;
using Wrenchwell.Modules.Work;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>Run 3 R2a form token (spec 7.4, contract F22): purpose, link binding, lifetime, minimum fill time, tamper.</summary>
public sealed class FormTokenTests
{
    private sealed class ShiftClock : IClock
    {
        public TimeSpan Shift { get; set; }

        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow + Shift;
    }

    private static readonly IDataProtectionProvider Provider = new EphemeralDataProtectionProvider();

    private static IntakeFormTokens Tokens(IClock? clock = null) => new(Provider, clock ?? new SystemClock());

    [Fact] // F22: a fresh token for link A, checked for link A with no minimum fill, is valid; the purpose string is the contract's
    public void F22_GivenFreshToken_WhenValidatedForSameLink_ThenValid()
    {
        Assert.Equal("requests.intake.form-token", IntakeFormTokens.Purpose);
        var link = Guid.CreateVersion7();
        var t = Tokens().Issue(link, TimeSpan.FromMinutes(30));
        Assert.False(string.IsNullOrWhiteSpace(t));
        Assert.Equal(FormTokenResult.Valid, Tokens().Validate(t, link, TimeSpan.Zero));
    }

    [Fact] // F22 / 7.4: two tokens for the same link differ (nonce), and the token text does not carry the link id in clear
    public void F22_GivenTwoTokens_WhenIssued_ThenDifferentAndOpaque()
    {
        var link = Guid.CreateVersion7();
        var a = Tokens().Issue(link, TimeSpan.FromMinutes(30));
        var b = Tokens().Issue(link, TimeSpan.FromMinutes(30));
        Assert.NotEqual(a, b);
        Assert.DoesNotContain(link.ToString("N"), a, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(link.ToString(), a, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // 7.4 "reused across links": a token of link A checked for link B is invalid
    public void F22_GivenTokenOfAnotherLink_WhenValidated_ThenInvalid()
    {
        var t = Tokens().Issue(Guid.CreateVersion7(), TimeSpan.FromMinutes(30));
        Assert.Equal(FormTokenResult.Invalid, Tokens().Validate(t, Guid.CreateVersion7(), TimeSpan.Zero));
    }

    [Fact] // 7.4 minimum fill time (intake.min_fill_seconds 4): checked at once -> TooFast; after the clock moves 5 s -> Valid
    public void F22_GivenMinimumFill_WhenValidatedTooSoonThenLater_ThenTooFastThenValid()
    {
        var clock = new ShiftClock();
        var link = Guid.CreateVersion7();
        var t = Tokens(clock).Issue(link, TimeSpan.FromMinutes(30));
        Assert.Equal(FormTokenResult.TooFast, Tokens(clock).Validate(t, link, TimeSpan.FromSeconds(4)));
        clock.Shift = TimeSpan.FromSeconds(5);
        Assert.Equal(FormTokenResult.Valid, Tokens(clock).Validate(t, link, TimeSpan.FromSeconds(4)));
    }

    [Fact] // 7.4 lifetime (intake.form_token_minutes): a token past its lifetime is Expired (short real lifetime; the protector uses real time)
    public async Task F22_GivenExpiredToken_WhenValidated_ThenExpired()
    {
        var link = Guid.CreateVersion7();
        var t = Tokens().Issue(link, TimeSpan.FromSeconds(1));
        await Task.Delay(TimeSpan.FromMilliseconds(2200), TestContext.Current.CancellationToken);
        var result = Tokens().Validate(t, link, TimeSpan.Zero);
        Assert.True(result is FormTokenResult.Expired or FormTokenResult.Invalid, $"expired token: {result}");
        Assert.NotEqual(FormTokenResult.Valid, result);
    }

    [Theory] // F22 tamper / garbage: a changed character, a truncated token, random text, empty and null are Invalid, never thrown
    [InlineData("flip")]
    [InlineData("truncate")]
    [InlineData("garbage")]
    [InlineData("empty")]
    [InlineData("null")]
    public void F22_GivenTamperedOrGarbage_WhenValidated_ThenInvalid(string kind)
    {
        var link = Guid.CreateVersion7();
        var t = Tokens().Issue(link, TimeSpan.FromMinutes(30));
        string? bad = kind switch
        {
            "flip" => t[..^2] + (t[^2] == 'A' ? 'B' : 'A') + t[^1],
            "truncate" => t[..(t.Length / 2)],
            "garbage" => "eyJub3QiOiJhIHRva2VuIn0",
            "empty" => string.Empty,
            _ => null,
        };
        Assert.Equal(FormTokenResult.Invalid, Tokens().Validate(bad, link, TimeSpan.Zero));
    }

    [Fact] // F22 purpose: data protected under another purpose (for example an invitation token) is not a form token
    public void F22_GivenOtherPurposeToken_WhenValidated_ThenInvalid()
    {
        var other = Provider.CreateProtector("identity.invitation").ToTimeLimitedDataProtector()
            .Protect(System.Text.Encoding.UTF8.GetBytes("{}"), DateTimeOffset.UtcNow.AddMinutes(30));
        var token = Convert.ToBase64String(other).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(FormTokenResult.Invalid, Tokens().Validate(token, Guid.CreateVersion7(), TimeSpan.Zero));
    }
}
