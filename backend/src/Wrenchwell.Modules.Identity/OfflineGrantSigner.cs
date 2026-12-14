using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Mobile.Contracts;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 8 K8-130 (MOB-21-AC3, ruling Owner; Developer forks (1)-(4)): the offline grant is signed with ES256 (ECDSA P-256 /
/// SHA-256, IEEE P1363 r||s) so the DEVICE can verify it with the public key from GET /mobile/config and refuse an edited
/// grant. One installation-wide key pair (organization-independent), created on first use and SEALED in the key folder
/// with Data Protection under <see cref="KeyPurpose"/> - the file holds Protect(base64(PKCS#8)), never the plain key. A
/// second instance over the same key ring and folder loads the same key, so the kid (the RFC 7638 JWK thumbprint) is
/// stable. The private key is never returned, logged or printed (ToString names the kid only).
/// </summary>
public sealed class OfflineGrantSigner : IOfflineGrantSigner, IDisposable
{
    /// <summary>The Data Protection purpose that seals the signing key.</summary>
    public const string KeyPurpose = "ww.mobile.offline_grant.signing_key.v1";

    /// <summary>The one sealed key file in the key folder.</summary>
    public const string KeyFileName = "offline-grant-key.sealed";

    private readonly IDataProtectionProvider protection;
    private readonly DirectoryInfo keyFolder;
    private readonly ILogger<OfflineGrantSigner>? log;
    private readonly Lazy<(ECDsa Key, OfflineGrantKeyView Public)> state;
    private readonly Lock signLock = new();

    public OfflineGrantSigner(IDataProtectionProvider protection, DirectoryInfo keyFolder, ILogger<OfflineGrantSigner>? log = null)
    {
        this.protection = protection;
        this.keyFolder = keyFolder;
        this.log = log;
        state = new Lazy<(ECDsa, OfflineGrantKeyView)>(LoadOrCreate, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public OfflineGrantKeyView PublicKey => state.Value.Public;

    public string Sign(OfflineGrantClaims claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        var (key, pub) = state.Value;
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            u = claims.UserId,
            d = claims.DeviceId,
            o = claims.OrgId,
            iat = claims.IssuedAt.ToUnixTimeSeconds(),
            exp = claims.ExpiresAt.ToUnixTimeSeconds(),
            ph = claims.PeriodHours,
            kid = pub.Kid,
        });
        var seg = Base64Url.EncodeToString(payload);
        byte[] sig;
        lock (signLock) sig = key.SignData(Encoding.ASCII.GetBytes(seg), HashAlgorithmName.SHA256); // P1363 r||s (default)
        return seg + "." + Base64Url.EncodeToString(sig);
    }

    /// <summary>Never the key material: the kid only, and only once the key is loaded.</summary>
    public override string ToString() => state.IsValueCreated ? $"{nameof(OfflineGrantSigner)}(kid={state.Value.Public.Kid})" : nameof(OfflineGrantSigner);

    public void Dispose()
    {
        if (state.IsValueCreated) state.Value.Key.Dispose();
    }

    private (ECDsa, OfflineGrantKeyView) LoadOrCreate()
    {
        var protector = protection.CreateProtector(KeyPurpose);
        keyFolder.Create();
        var path = Path.Combine(keyFolder.FullName, KeyFileName);
        var created = false;
        if (!File.Exists(path))
        {
            // write a sealed temp file, then move it into place WITHOUT overwrite: two hosts starting together (API and worker)
            // agree on one key - the loser deletes its own temp file and loads the winner's
            using var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var sealedText = protector.Protect(Convert.ToBase64String(fresh.ExportPkcs8PrivateKey()));
            var temp = Path.Combine(keyFolder.FullName, $".{KeyFileName}.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(temp, sealedText, new UTF8Encoding(false));
            try
            {
                File.Move(temp, path, overwrite: false);
                created = true;
            }
            catch (IOException) when (File.Exists(path))
            {
                // another instance created the key first: use that one
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp); // the losing instance's temp file (sealed text only)
            }
        }

        var key = ECDsa.Create();
        try
        {
            var pkcs8 = Convert.FromBase64String(protector.Unprotect(File.ReadAllText(path).Trim()));
            try
            {
                key.ImportPkcs8PrivateKey(pkcs8, out _);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pkcs8);
            }

            var q = key.ExportParameters(false).Q;
            if (key.KeySize != 256 || q.X is not { Length: 32 } || q.Y is not { Length: 32 })
            {
                throw new InvalidOperationException("The offline grant key in the key folder is not a P-256 key.");
            }

            var x = Base64Url.EncodeToString(q.X);
            var y = Base64Url.EncodeToString(q.Y);
            var view = new OfflineGrantKeyView("EC", "P-256", "ES256", Thumbprint(x, y), x, y);
            if (created) log?.LogInformation("Offline grant signing key created (kid {Kid})", view.Kid);
            else log?.LogInformation("Offline grant signing key loaded (kid {Kid})", view.Kid);
            return (key, view);
        }
        catch (CryptographicException)
        {
            key.Dispose();
            // no exception text: it could describe the sealed payload; the cause is a key ring that no longer holds the key
            log?.LogError("The offline grant signing key cannot be unsealed with the current Data Protection key ring");
            throw new InvalidOperationException("The offline grant signing key cannot be unsealed with the current Data Protection key ring.");
        }
        catch (FormatException)
        {
            key.Dispose();
            log?.LogError("The offline grant signing key file is not a sealed key");
            throw new InvalidOperationException("The offline grant signing key file is not a sealed key.");
        }
    }

    /// <summary>RFC 7638 JWK thumbprint (SHA-256 over the required members in lexical order), base64url: a stable key id.</summary>
    private static string Thumbprint(string x, string y)
    {
        var canonical = $"{{\"crv\":\"P-256\",\"kty\":\"EC\",\"x\":\"{x}\",\"y\":\"{y}\"}}";
        return Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
