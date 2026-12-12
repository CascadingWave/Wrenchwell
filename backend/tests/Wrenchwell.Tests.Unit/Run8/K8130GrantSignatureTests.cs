using System.Buffers.Text;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;

namespace Wrenchwell.Tests.Unit.Run8;

/// <summary>
/// Run 8 K8-130 (QA Engineer, RED first) - MOB-21-AC3 server half: the offline grant is signed with ES256 (ECDSA P-256 /
/// SHA-256) and the PUBLISHED public key verifies it; any edited claim fails; the private key is sealed under the Data
/// Protection key ring and never reaches a response, a ToString or a log line. Ruling: Scott, K8-130 (Developer forks (1)-(4)).
///
/// CONTRACT the implementer must match (the device side is mobile/src/auth/__tests__/k8130-grant-signature.test.ts):
///   Wrenchwell.Modules.Mobile.Contracts.OfflineGrantClaims(Guid UserId, Guid DeviceId, Guid OrgId, DateTimeOffset IssuedAt,
///     DateTimeOffset ExpiresAt, int PeriodHours)  - record.
///   Wrenchwell.Modules.Mobile.Contracts.OfflineGrantKeyView(string Kty, string Crv, string Alg, string Kid, string X, string Y)
///     - record; "EC", "P-256", "ES256", X/Y base64url (no padding) 32 bytes each; served as GET /mobile/config `grantKey`.
///   Wrenchwell.Modules.Identity.OfflineGrantSigner(IDataProtectionProvider protection, DirectoryInfo keyFolder,
///     ILogger&lt;OfflineGrantSigner&gt;? log = null)  - one installation-wide key pair (org-independent), created on first use
///     and SEALED in keyFolder: one file whose text is protection.CreateProtector(OfflineGrantSigner.KeyPurpose)
///     .Protect(base64(PKCS#8 private key)); a second instance over the same provider and folder loads the SAME key (stable kid).
///     public const string KeyPurpose; public OfflineGrantKeyView PublicKey { get; }; public string Sign(OfflineGrantClaims c).
///   Token: "&lt;seg&gt;.&lt;sig&gt;", seg = base64url(UTF-8 JSON {u, d, o, iat, exp, ph, kid}) (GUIDs "D" format, iat/exp unix
///     seconds, ph = PeriodHours, kid = PublicKey.Kid); sig = base64url(ECDSA P-256 SHA-256 over ASCII(seg), IEEE P1363 r||s,
///     64 bytes - ECDsa.SignData's default format).
/// The types are found by NAME (reflection) so the unit project keeps building while they do not exist: each test is red with a
/// named "not implemented" reason, never a compile error elsewhere. Rename here ON PURPOSE (register row) if the Developer
/// rules a different name.
/// </summary>
public sealed class K8130GrantSignatureTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("ww-k8130-");
    private readonly IDataProtectionProvider protection = new EphemeralDataProtectionProvider();

    public void Dispose()
    {
        try { folder.Delete(true); } catch (IOException) { } // a temp folder; best effort
    }

    private static readonly Guid User = Guid.Parse("0193a1b2-0000-7000-8000-00000000a001");
    private static readonly Guid Device = Guid.Parse("0193a1b2-0000-7000-8000-00000000d001");
    private static readonly Guid Org = Guid.Parse("0193a1b2-0000-7000-8000-00000000f001");
    private static readonly DateTimeOffset Issued = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Fact] // MOB-21-AC3 (K8-130): the issuer signs; the published public key verifies; the payload carries every trusted field
    public void K8130_GivenClaims_WhenSigned_ThenPublishedKeyVerifiesAndPayloadCarriesEveryTrustedField()
    {
        var signer = Contract.Signer(protection, folder);
        var key = signer.PublicKey;
        Assert.Equal(("EC", "P-256", "ES256"), (key.Kty, key.Crv, key.Alg));
        Assert.False(string.IsNullOrWhiteSpace(key.Kid));
        Assert.Equal(32, Base64Url.DecodeFromChars(key.X).Length);
        Assert.Equal(32, Base64Url.DecodeFromChars(key.Y).Length);

        var token = signer.Sign(User, Device, Org, Issued, Issued.AddHours(48), 48);
        var parts = token.Split('.');
        Assert.Equal(2, parts.Length);
        Assert.Equal(64, Base64Url.DecodeFromChars(parts[1]).Length); // P1363 r||s
        Assert.True(Verify(token, key), "the published key verifies the genuine grant");

        var p = Payload(token);
        Assert.Equal(User, Guid.Parse((string)p["u"]!));
        Assert.Equal(Device, Guid.Parse((string)p["d"]!));
        Assert.Equal(Org, Guid.Parse((string)p["o"]!));
        Assert.Equal(Issued.ToUnixTimeSeconds(), (long)p["iat"]!);
        Assert.Equal(Issued.AddHours(48).ToUnixTimeSeconds(), (long)p["exp"]!);
        Assert.Equal(48, (int)p["ph"]!);
        Assert.Equal(key.Kid, (string)p["kid"]!);
    }

    public static TheoryData<string> Edits() => new("iat", "exp", "iat+exp", "u", "d", "o", "ph", "kid");

    [Theory] // MOB-21-AC3: an edited claim (iat, exp, both together keeping the span, user, device, org, period, kid) fails verification
    [MemberData(nameof(Edits))]
    public void K8130_GivenSignedGrant_WhenClaimEdited_ThenVerificationFails(string edit)
    {
        var signer = Contract.Signer(protection, folder);
        var token = signer.Sign(User, Device, Org, Issued, Issued.AddHours(48), 48);
        var p = Payload(token);
        switch (edit)
        {
            case "iat": p["iat"] = (long)p["iat"]! + 36_000; break;
            case "exp": p["exp"] = (long)p["exp"]! + 864_000; break;
            case "iat+exp": p["iat"] = (long)p["iat"]! + 144_000; p["exp"] = (long)p["exp"]! + 144_000; break;
            case "u": p["u"] = Guid.CreateVersion7().ToString(); break;
            case "d": p["d"] = Guid.CreateVersion7().ToString(); break;
            case "o": p["o"] = Guid.CreateVersion7().ToString(); break;
            case "ph": p["ph"] = 336; break;
            case "kid": p["kid"] = "another-kid"; break;
        }

        var tampered = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(p.ToJsonString())) + "." + token.Split('.')[1];
        Assert.True(Verify(token, signer.PublicKey), "control: the untouched grant verifies");
        Assert.False(Verify(tampered, signer.PublicKey), $"an edited {edit} must fail verification");
    }

    [Fact] // fork (3): one installation key, reloaded from the sealed file - a second signer has the same kid and key
    public void K8130_GivenSameKeyRing_WhenSignerRecreated_ThenSameKidAndKeyAndOldGrantsVerify()
    {
        var first = Contract.Signer(protection, folder);
        var token = first.Sign(User, Device, Org, Issued, Issued.AddHours(48), 48);
        var second = Contract.Signer(protection, folder);
        Assert.Equal(first.PublicKey.Kid, second.PublicKey.Kid);
        Assert.Equal((first.PublicKey.X, first.PublicKey.Y), (second.PublicKey.X, second.PublicKey.Y));
        Assert.True(Verify(token, second.PublicKey));
    }

    [Fact] // fork (3): the private key is sealed under Data Protection and never in a response shape, a ToString, the token or a log
    public void K8130_GivenSigner_WhenUsedAndLogged_ThenPrivateKeyIsSealedAndNeverExposed()
    {
        var logs = new List<string>();
        var signer = Contract.Signer(protection, folder, logs);
        var token = signer.Sign(User, Device, Org, Issued, Issued.AddHours(48), 48);

        // the sealed file: exactly one file in the folder unseals (KeyPurpose) to the PKCS#8 key whose public point is the published one
        var unsealer = protection.CreateProtector(Contract.KeyPurpose());
        byte[]? d = null;
        string? pkcs8 = null;
        var files = folder.GetFiles("*", SearchOption.AllDirectories);
        foreach (var f in files)
        {
            try
            {
                pkcs8 = unsealer.Unprotect(File.ReadAllText(f.FullName).Trim());
                using var ec = ECDsa.Create();
                ec.ImportPkcs8PrivateKey(Convert.FromBase64String(pkcs8), out _);
                var prm = ec.ExportParameters(true);
                Assert.Equal(signer.PublicKey.X, Base64Url.EncodeToString(prm.Q.X!));
                Assert.Equal(signer.PublicKey.Y, Base64Url.EncodeToString(prm.Q.Y!));
                d = prm.D;
            }
            catch (CryptographicException)
            {
                // not the sealed key file
            }
        }

        Assert.True(d is { Length: 32 }, $"one file in the key folder unseals to the P-256 private key ({files.Length} file(s) present)");
        var sentinels = new[] { Base64Url.EncodeToString(d!), Convert.ToBase64String(d!), Convert.ToHexString(d!), pkcs8! };

        // the response shape: exactly the public JWK members, never `d`
        var json = JsonSerializer.Serialize(signer.PublicKey.Raw, signer.PublicKey.Raw.GetType(), JsonSerializerOptions.Web);
        var members = JsonNode.Parse(json)!.AsObject().Select(kv => kv.Key).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["alg", "crv", "kid", "kty", "x", "y"], members);

        var surfaces = new Dictionary<string, string>
        {
            ["signer.ToString()"] = signer.Raw.ToString() ?? string.Empty,
            ["PublicKey.ToString()"] = signer.PublicKey.Raw.ToString() ?? string.Empty,
            ["PublicKey JSON"] = json,
            ["token"] = token,
            ["logs"] = string.Join("\n", logs),
            ["sealed file text"] = string.Join("\n", files.Select(f => File.ReadAllText(f.FullName))),
        };
        foreach (var (where, text) in surfaces)
        {
            foreach (var s in sentinels) Assert.False(text.Contains(s, StringComparison.OrdinalIgnoreCase), $"the private key appears in {where}");
        }
    }

    // ------------------------------------------------------------------------------------------------ helpers (oracle)

    private static JsonObject Payload(string token) =>
        JsonNode.Parse(Base64Url.DecodeFromChars(token.Split('.')[0]))!.AsObject();

    /// <summary>The device's check, written independently: ES256 over ASCII(seg) with the published x/y, kid must match.</summary>
    private static bool Verify(string token, Contract.Key key)
    {
        var parts = token.Split('.');
        if (parts.Length != 2 || parts[1].Length == 0) return false;
        if ((string?)Payload(token)["kid"] != key.Kid) return false;
        using var ec = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = Base64Url.DecodeFromChars(key.X), Y = Base64Url.DecodeFromChars(key.Y) },
        });
        return ec.VerifyData(Encoding.ASCII.GetBytes(parts[0]), Base64Url.DecodeFromChars(parts[1]), HashAlgorithmName.SHA256);
    }

    /// <summary>The K8-130 types by name: a missing one is a NAMED red reason (the mobile load() precedent), not a compile error.</summary>
    private static class Contract
    {
        private const string SignerName = "Wrenchwell.Modules.Identity.OfflineGrantSigner";
        private const string ClaimsName = "Wrenchwell.Modules.Mobile.Contracts.OfflineGrantClaims";

        private static Type Find(string name) =>
            AppDomain.CurrentDomain.GetAssemblies().Append(typeof(Wrenchwell.Modules.Identity.MobileAuthService).Assembly)
                .Append(typeof(Wrenchwell.Modules.Mobile.Contracts.MobileConfigView).Assembly)
                .Select(a => a.GetType(name)).FirstOrDefault(t => t is not null)
            ?? throw new InvalidOperationException($"not implemented: {name} arrives with K8-130 (MOB-21-AC3 grant signature)");

        public static string KeyPurpose() =>
            Find(SignerName).GetField("KeyPurpose", BindingFlags.Public | BindingFlags.Static)?.GetRawConstantValue() as string
            ?? throw new InvalidOperationException($"not implemented: {SignerName}.KeyPurpose (public const string)");

        public static SignerHandle Signer(IDataProtectionProvider protection, DirectoryInfo folder, List<string>? logs = null)
        {
            var type = Find(SignerName);
            var logger = Activator.CreateInstance(typeof(CaptureLogger<>).MakeGenericType(type), logs ?? []);
            return new SignerHandle(Activator.CreateInstance(type, protection, folder, logger)!);
        }

        public sealed record Key(object Raw, string Kty, string Crv, string Alg, string Kid, string X, string Y);

        public sealed class SignerHandle(object raw)
        {
            public object Raw => raw;

            public Key PublicKey
            {
                get
                {
                    var k = raw.GetType().GetProperty("PublicKey")?.GetValue(raw)
                        ?? throw new InvalidOperationException("not implemented: OfflineGrantSigner.PublicKey");
                    string S(string p) => k.GetType().GetProperty(p)?.GetValue(k) as string
                        ?? throw new InvalidOperationException($"not implemented: OfflineGrantKeyView.{p}");
                    return new Key(k, S("Kty"), S("Crv"), S("Alg"), S("Kid"), S("X"), S("Y"));
                }
            }

            public string Sign(Guid user, Guid device, Guid org, DateTimeOffset iat, DateTimeOffset exp, int periodHours)
            {
                var claims = Activator.CreateInstance(Find(ClaimsName), user, device, org, iat, exp, periodHours)!;
                var sign = raw.GetType().GetMethod("Sign", [claims.GetType()])
                    ?? throw new InvalidOperationException("not implemented: OfflineGrantSigner.Sign(OfflineGrantClaims)");
                return (string)sign.Invoke(raw, [claims])!;
            }
        }
    }

    /// <summary>Captures every formatted line and exception text the signer logs.</summary>
    private sealed class CaptureLogger<T>(List<string> lines) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (lines) lines.Add(formatter(state, exception) + " " + exception + " " + state);
        }
    }
}
