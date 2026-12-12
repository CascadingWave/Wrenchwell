using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>Result of checking a form token. Every value other than <see cref="Valid"/> answers the one API code form_token_invalid.</summary>
public enum FormTokenResult
{
    Valid,
    Invalid,
    Expired,
    TooFast,
}

/// <summary>
/// The per-form token of the public intake (spec 7.4, contract F22): an ASP.NET Core Data Protection time-limited payload
/// (purpose <see cref="Purpose"/>) over the link id, the issue time and a random nonce, written base64url. Lifetime and
/// minimum fill time come from rule data (intake.form_token_minutes, intake.min_fill_seconds) through the caller. Single
/// use is enforced by the database (UNIQUE submission_token_hash), not here. <see cref="Validate"/> never throws.
/// </summary>
public sealed class IntakeFormTokens(IDataProtectionProvider protection, IClock clock)
{
    public const string Purpose = "requests.intake.form-token";

    private const int NonceBytes = 16;

    private ITimeLimitedDataProtector Protector => protection.CreateProtector(Purpose).ToTimeLimitedDataProtector();

    private sealed record Payload(Guid L, long I, string N);

    public string Issue(Guid linkId, TimeSpan lifetime)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Payload(linkId, clock.UtcNow.ToUnixTimeMilliseconds(), Convert.ToBase64String(RandomNumberGenerator.GetBytes(NonceBytes))));
        // the protector's own expiry runs on real time (the clock seam only decides the minimum fill time)
        return Base64Url.EncodeToString(Protector.Protect(payload, DateTimeOffset.UtcNow + lifetime));
    }

    public FormTokenResult Validate(string? token, Guid linkId, TimeSpan minimumFill)
    {
        if (string.IsNullOrWhiteSpace(token)) return FormTokenResult.Invalid;
        Payload? p;
        try
        {
            var bytes = Base64Url.DecodeFromChars(token.Trim());
            p = JsonSerializer.Deserialize<Payload>(Protector.Unprotect(bytes, out _));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException or ArgumentException)
        {
            return ex.Message.Contains("expired", StringComparison.OrdinalIgnoreCase) ? FormTokenResult.Expired : FormTokenResult.Invalid;
        }

        if (p is null || p.L != linkId) return FormTokenResult.Invalid;
        var issued = DateTimeOffset.FromUnixTimeMilliseconds(p.I);
        return clock.UtcNow - issued < minimumFill ? FormTokenResult.TooFast : FormTokenResult.Valid;
    }

    /// <summary>
    /// The anonymous idempotency key (work_request.submission_token_hash): SHA-256 of the DECODED token bytes, so every textual form the
    /// decoder accepts (padding, whitespace) maps to one hash and single use holds (CO-R7-14, CSE-19). A text the decoder refuses (already
    /// refused by <see cref="Validate"/> on the submit and attach paths) hashes as its trimmed UTF-8 text, so the function stays total.
    /// </summary>
    public static byte[] Hash(string token)
    {
        var text = token.Trim();
        try
        {
            return SHA256.HashData(Base64Url.DecodeFromChars(text));
        }
        catch (FormatException)
        {
            return SHA256.HashData(Encoding.UTF8.GetBytes(text));
        }
    }

    /// <summary>
    /// The stable id of one filled-in form (the first 16 bytes of the token hash): photos uploaded with a form token are
    /// attached to it (file_object.attached_to) until the submission of that same form links them to the request.
    /// </summary>
    public static Guid FormId(string token) => new(Hash(token).AsSpan(0, NonceBytes));
}
