using QRCoder;
using Wrenchwell.Modules.Identity.Contracts;

namespace Wrenchwell.Modules.Identity;

/// <summary><see cref="IOneTimeCodes"/> over the module's <see cref="Tokens"/> and <see cref="Totp"/> (decision D08).</summary>
public sealed class OneTimeCodes : IOneTimeCodes
{
    public int TotpStepSeconds => Totp.StepSeconds;

    public string NewToken() => Tokens.New();

    public byte[] HashToken(string token) => Tokens.Hash(token);

    public byte[] NewTotpSecret() => Totp.NewSecret();

    public string Base32(byte[] data) => Totp.ToBase32(data);

    public long? VerifyTotp(byte[] secret, string code, DateTimeOffset now, int windowSteps) => Totp.Verify(secret, code, now, windowSteps);

    public string OtpAuthUri(string issuer, string account, byte[] secret) => Totp.OtpAuthUri(issuer, account, secret);

    public string QrSvg(string text)
    {
        using var qr = new QRCodeGenerator().CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return new SvgQRCode(qr).GetGraphic(4);
    }
}
