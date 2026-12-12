using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R1b (QA, red first): offline verification of a signed pack file (S2; spec 2.3.7; SAF-14 AC2). The key pair is generated in the test
/// with built-in .NET (ECDSA P-256), the exact file bytes are signed with SHA-256 in IEEE P1363 (r||s) form; no network, no key on disk.
/// QA seams: S1. Signature file = JSON {alg "ECDSA-P256-SHA256", key_id, signature (base64)}; keys are (key_id, SubjectPublicKeyInfo base64).
/// S2. Codes: pack_signature_invalid "The signature does not match this file.", pack_import_no_key "No public key is configured for signed
/// import.", pack_import_unknown_key (no key with that id), and (QA naming, not in the spec) pack_import_installed_only when the deployment mode
/// is not "installed". A malformed signature file is pack_signature_invalid, never an exception.
/// </summary>
public sealed class SignedImportVerifierTests
{
    private const string KeyId = "licensee-2027";

    private static readonly byte[] File = Encoding.UTF8.GetBytes("""
        { "pack": { "code": "qa_signed", "name": "QA signed (unit)", "version": "1.0.0" }, "content": { "version": "1", "citation": "starter structure", "effectiveFrom": "2027-01-01", "releasedOn": "2027-01-01", "summary": "QA signed fixture" } }
        """);

    private static (ECDsa Key, PackImportKey Public) NewKey(string id = KeyId)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key, new PackImportKey(id, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())));
    }

    private static string Sig(ECDsa key, byte[] bytes, string keyId = KeyId, string alg = SignedPackVerifier.Algorithm,
        DSASignatureFormat format = DSASignatureFormat.IeeeP1363FixedFieldConcatenation) =>
        JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["alg"] = alg, ["key_id"] = keyId, ["signature"] = Convert.ToBase64String(key.SignData(bytes, HashAlgorithmName.SHA256, format)),
        });

    private static void Refused(SignedPackVerdict v, string code, string? message = null)
    {
        Assert.False(v.Accepted, $"expected refusal {code}");
        Assert.Equal(code, v.Code);
        if (message is not null) Assert.Equal(message, v.Message);
    }

    [Fact] // SAF-14-AC2: the file signed with the private key of the configured key id is accepted, naming the key id
    public void SAF14_AC2_GivenValidSignature_WhenVerified_ThenAcceptedWithKeyId()
    {
        var (key, pub) = NewKey();
        using var _ = key;
        var v = SignedPackVerifier.Verify(File, Sig(key, File), [pub], "installed");
        Assert.True(v.Accepted, $"{v.Code}: {v.Message}");
        Assert.Equal(KeyId, v.KeyId);
        Assert.Null(v.Code);
    }

    [Fact] // SAF-14-AC2: one byte changed: pack_signature_invalid "The signature does not match this file."
    public void SAF14_AC2_GivenFlippedByte_WhenVerified_ThenSignatureInvalid()
    {
        var (key, pub) = NewKey();
        using var _ = key;
        var sig = Sig(key, File);
        var changed = (byte[])File.Clone();
        changed[^5] ^= 0x01;
        Refused(SignedPackVerifier.Verify(changed, sig, [pub], "installed"), SignedPackVerifier.SignatureInvalid, "The signature does not match this file.");
    }

    [Fact] // SAF-14-AC2: no key configured: pack_import_no_key "No public key is configured for signed import." (never a fall back to trusting the file)
    public void SAF14_AC2_GivenNoKeyConfigured_WhenVerified_ThenNoKey()
    {
        var (key, _) = NewKey();
        using var __ = key;
        Refused(SignedPackVerifier.Verify(File, Sig(key, File), [], "installed"), SignedPackVerifier.NoKey, "No public key is configured for signed import.");
    }

    [Fact] // spec 2.3.7: the signature names a key id the licensee did not configure: pack_import_unknown_key
    public void SAF14_AC2_GivenUnknownKeyId_WhenVerified_ThenUnknownKey()
    {
        var (key, pub) = NewKey();
        using var _ = key;
        Refused(SignedPackVerifier.Verify(File, Sig(key, File, keyId: "someone-else"), [pub], "installed"), SignedPackVerifier.UnknownKey);
    }

    [Fact] // spec 2.3.7: the right key id but signed by another private key: pack_signature_invalid
    public void SAF14_AC2_GivenOtherPrivateKeySameKeyId_WhenVerified_ThenSignatureInvalid()
    {
        var (key, pub) = NewKey();
        var (other, _) = NewKey();
        using var _1 = key;
        using var _2 = other;
        Refused(SignedPackVerifier.Verify(File, Sig(other, File), [pub], "installed"), SignedPackVerifier.SignatureInvalid, "The signature does not match this file.");
    }

    [Fact] // S2: installed mode only; hosted is refused even with a valid signature and a configured key
    public void SAF14_AC2_GivenHostedMode_WhenVerified_ThenRefusedInstalledOnly()
    {
        var (key, pub) = NewKey();
        using var _ = key;
        Refused(SignedPackVerifier.Verify(File, Sig(key, File), [pub], "hosted"), SignedPackVerifier.InstalledOnly);
    }

    [Fact] // spec 2.3.7: the signature form is IEEE P1363 (r||s); a DER signature of the same bytes is refused
    public void SAF14_AC2_GivenDerSignature_WhenVerified_ThenSignatureInvalid()
    {
        var (key, pub) = NewKey();
        using var _ = key;
        Refused(SignedPackVerifier.Verify(File, Sig(key, File, format: DSASignatureFormat.Rfc3279DerSequence), [pub], "installed"), SignedPackVerifier.SignatureInvalid);
    }

    [Fact] // spec 2.3.7: alg other than ECDSA-P256-SHA256 is refused
    public void SAF14_AC2_GivenOtherAlgorithm_WhenVerified_ThenSignatureInvalid()
    {
        var (key, pub) = NewKey();
        using var _ = key;
        Refused(SignedPackVerifier.Verify(File, Sig(key, File, alg: "RS256"), [pub], "installed"), SignedPackVerifier.SignatureInvalid);
    }

    [Theory] // checklist (malformed payload): a signature file that is not JSON, lacks the signature or carries bad base64 is pack_signature_invalid, never an exception
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"alg\":\"ECDSA-P256-SHA256\",\"key_id\":\"licensee-2027\"}")]
    [InlineData("{\"alg\":\"ECDSA-P256-SHA256\",\"key_id\":\"licensee-2027\",\"signature\":\"%%%not-base64%%%\"}")]
    [InlineData("{\"alg\":\"ECDSA-P256-SHA256\",\"key_id\":\"licensee-2027\",\"signature\":\"AAAA\"}")]
    public void SAF14_AC2_GivenMalformedSignatureFile_WhenVerified_ThenSignatureInvalid(string signatureJson)
    {
        var (key, pub) = NewKey();
        using var _ = key;
        Refused(SignedPackVerifier.Verify(File, signatureJson, [pub], "installed"), SignedPackVerifier.SignatureInvalid);
    }

    [Fact] // two configured keys: the one named by key_id is used
    public void SAF14_AC2_GivenTwoKeys_WhenVerified_ThenTheNamedKeyIsUsed()
    {
        var (old, oldPub) = NewKey("licensee-2026");
        var (key, pub) = NewKey();
        using var _1 = old;
        using var _2 = key;
        var v = SignedPackVerifier.Verify(File, Sig(key, File), [oldPub, pub], "installed");
        Assert.True(v.Accepted, $"{v.Code}: {v.Message}");
        Assert.Equal(KeyId, v.KeyId);
    }
}
