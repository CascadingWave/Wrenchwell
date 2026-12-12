namespace Wrenchwell.Modules.Identity.Contracts;

/// <summary>
/// The identity module's token and RFC 6238 TOTP primitives, offered to other realms (the operator console, PLT-43 AC5)
/// so second-factor code exists once. Implemented over Tokens/Totp in Wrenchwell.Modules.Identity.
/// </summary>
public interface IOneTimeCodes
{
    int TotpStepSeconds { get; }

    string NewToken();

    byte[] HashToken(string token);

    byte[] NewTotpSecret();

    string Base32(byte[] data);

    /// <summary>The matched time step within +/- window steps, or null.</summary>
    long? VerifyTotp(byte[] secret, string code, DateTimeOffset now, int windowSteps);

    string OtpAuthUri(string issuer, string account, byte[] secret);

    /// <summary>A server-generated SVG QR code of the text (no third-party script).</summary>
    string QrSvg(string text);
}
