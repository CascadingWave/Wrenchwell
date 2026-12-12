using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round C (C-02): a SOFTWARE WebAuthn authenticator for the integration tests. One ECDSA P-256 credential
/// (COSE alg -7, ES256) with a random credential id and a settable signature counter. It builds the two browser answers
/// the server receives, in the WebAuthn JSON form Fido2 4.x reads (AuthenticatorAttestationRawResponse /
/// AuthenticatorAssertionRawResponse: id, rawId, type "public-key", response {...}, clientExtensionResults; every binary
/// value base64url):
/// <list type="bullet">
/// <item>registration: attestation format "none" (CBOR attestationObject {fmt:"none", attStmt:{}, authData}); authData =
/// SHA-256(rpId) | flags (UP 0x01, UV 0x04, AT 0x40) | signCount (4 bytes, big-endian) | AAGUID (16) | credIdLen (2) |
/// credId | COSE_Key {1:2 (EC2), 3:-7 (ES256), -1:1 (P-256), -2:x, -3:y}; clientDataJSON {type "webauthn.create",
/// challenge, origin}</item>
/// <item>assertion: authenticatorData = rpIdHash | flags (UP, UV) | counter; signature = ECDSA SHA-256, DER encoded, over
/// authenticatorData || SHA-256(clientDataJSON); clientDataJSON type "webauthn.get"</item>
/// </list>
/// Test knobs: <see cref="Counter"/>, <see cref="UserVerified"/>, and per-call origin / rpId overrides (wrong origin and
/// wrong rpIdHash cases). Holds no secret of the product; the private key lives only in this object.
/// </summary>
public sealed class SoftAuthenticator : IDisposable
{
    public const byte FlagUserPresent = 0x01;
    public const byte FlagUserVerified = 0x04;
    public const byte FlagAttestedCredentialData = 0x40;

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public SoftAuthenticator(byte[]? credentialId = null, Guid? aaguid = null)
    {
        CredentialId = credentialId ?? RandomNumberGenerator.GetBytes(32);
        Aaguid = aaguid ?? Guid.Parse("5c7b7e9a-2b1d-4f8e-9a3c-0d6e1f2a3b4c"); // a made-up AAGUID (no metadata lookup: attestation none)
    }

    /// <summary>A second authenticator holding the SAME credential id (and a different key): duplicate-registration cases.</summary>
    public SoftAuthenticator CloneIdWithNewKey() => new(CredentialId, Aaguid);

    public byte[] CredentialId { get; }

    /// <summary>The public key's x coordinate (the no-key-material-in-audit check looks for it).</summary>
    public byte[] PublicX => _key.ExportParameters(false).Q.X!;

    public Guid Aaguid { get; }

    public string CredentialIdB64 => B64Url(CredentialId);

    /// <summary>The signature counter written into the next authenticator data (registration and assertion).</summary>
    public uint Counter { get; set; }

    /// <summary>Whether the UV flag is set (false: an authenticator that cannot verify the user).</summary>
    public bool UserVerified { get; set; } = true;

    public string[] Transports { get; set; } = ["internal", "hybrid"];

    /// <summary>The COSE_Key bytes of the public key (as the server must store them, or an equivalent form).</summary>
    public byte[] CosePublicKey()
    {
        var p = _key.ExportParameters(false);
        var w = new CborWriter(CborConformanceMode.Ctap2Canonical);
        w.WriteStartMap(5);
        w.WriteInt32(1); w.WriteInt32(2);   // kty: EC2
        w.WriteInt32(3); w.WriteInt32(-7);  // alg: ES256
        w.WriteInt32(-1); w.WriteInt32(1);  // crv: P-256
        w.WriteInt32(-2); w.WriteByteString(p.Q.X!);
        w.WriteInt32(-3); w.WriteByteString(p.Q.Y!);
        w.WriteEndMap();
        return w.Encode();
    }

    /// <summary>
    /// The registration answer for creation options (the "options" object the server returned): challenge and rp.id are
    /// read from them. <paramref name="origin"/> and <paramref name="rpIdOverride"/> make the wrong-origin and wrong-rpIdHash cases.
    /// </summary>
    public JsonObject Register(JsonObject creationOptions, string origin, string? rpIdOverride = null)
    {
        var challenge = (string)creationOptions["challenge"]!;
        var rpId = rpIdOverride ?? (string?)creationOptions["rp"]?["id"] ?? throw new InvalidOperationException("creation options carry no rp.id");
        var clientData = ClientData("webauthn.create", challenge, origin);

        var authData = new List<byte>();
        authData.AddRange(SHA256.HashData(Encoding.UTF8.GetBytes(rpId)));
        authData.Add((byte)(FlagUserPresent | (UserVerified ? FlagUserVerified : 0) | FlagAttestedCredentialData));
        authData.AddRange(BigEndian(Counter));
        authData.AddRange(Aaguid.ToByteArray(bigEndian: true));
        authData.Add((byte)(CredentialId.Length >> 8));
        authData.Add((byte)(CredentialId.Length & 0xff));
        authData.AddRange(CredentialId);
        authData.AddRange(CosePublicKey());

        var w = new CborWriter(CborConformanceMode.Ctap2Canonical);
        w.WriteStartMap(3);
        w.WriteTextString("fmt"); w.WriteTextString("none");
        w.WriteTextString("attStmt"); w.WriteStartMap(0); w.WriteEndMap();
        w.WriteTextString("authData"); w.WriteByteString([.. authData]);
        w.WriteEndMap();

        return new JsonObject
        {
            ["id"] = CredentialIdB64,
            ["rawId"] = CredentialIdB64,
            ["type"] = "public-key",
            ["response"] = new JsonObject
            {
                ["attestationObject"] = B64Url(w.Encode()),
                ["clientDataJSON"] = B64Url(clientData),
                ["transports"] = new JsonArray([.. Transports.Select(t => (JsonNode)t)]),
            },
            ["clientExtensionResults"] = new JsonObject(),
        };
    }

    /// <summary>
    /// The assertion answer for request options (challenge and rpId read from them; rpId defaults to
    /// <paramref name="defaultRpId"/> when the options do not carry one). The counter written is <see cref="Counter"/>.
    /// </summary>
    public JsonObject GetAssertion(JsonObject requestOptions, string origin, string defaultRpId, string? userHandleB64 = null, string? rpIdOverride = null)
    {
        var challenge = (string)requestOptions["challenge"]!;
        var rpId = rpIdOverride ?? (string?)requestOptions["rpId"] ?? defaultRpId;
        var clientData = ClientData("webauthn.get", challenge, origin);

        var authData = new List<byte>();
        authData.AddRange(SHA256.HashData(Encoding.UTF8.GetBytes(rpId)));
        authData.Add((byte)(FlagUserPresent | (UserVerified ? FlagUserVerified : 0)));
        authData.AddRange(BigEndian(Counter));
        var authBytes = authData.ToArray();

        var signed = authBytes.Concat(SHA256.HashData(clientData)).ToArray();
        var signature = _key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        var response = new JsonObject
        {
            ["authenticatorData"] = B64Url(authBytes),
            ["clientDataJSON"] = B64Url(clientData),
            ["signature"] = B64Url(signature),
        };
        if (userHandleB64 is not null) response["userHandle"] = userHandleB64;
        return new JsonObject
        {
            ["id"] = CredentialIdB64,
            ["rawId"] = CredentialIdB64,
            ["type"] = "public-key",
            ["response"] = response,
            ["clientExtensionResults"] = new JsonObject(),
        };
    }

    /// <summary>The same assertion with one signature byte changed (a wrong passkey answer).</summary>
    public static JsonObject WithBadSignature(JsonObject assertion)
    {
        var copy = (JsonObject)assertion.DeepClone();
        var sig = FromB64Url((string)copy["response"]!["signature"]!);
        sig[^1] ^= 0x5a;
        copy["response"]!["signature"] = B64Url(sig);
        return copy;
    }

    private static byte[] ClientData(string type, string challenge, string origin) =>
        Encoding.UTF8.GetBytes(new JsonObject { ["type"] = type, ["challenge"] = challenge, ["origin"] = origin, ["crossOrigin"] = false }.ToJsonString());

    private static byte[] BigEndian(uint v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    public static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromB64Url(string s)
    {
        var t = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(t + new string('=', (4 - t.Length % 4) % 4));
    }

    public void Dispose() => _key.Dispose();
}
