using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 K8-130 (QA Engineer, RED first; AUTHORED, not yet run - the shared test database was in use) - MOB-21-AC3 over the
/// real host: a real mobile sign-in returns an offline grant whose ES256 signature verifies with the public key GET
/// /api/v1/mobile/config returns; the key is stable across sign-ins (one installation key, a stable kid); the grant binds
/// its organization, so organization B's device cannot use organization A's grant. Ruling: Owner, K8-130.
///
/// CONTRACT (same as backend/tests/Wrenchwell.Tests.Unit/Run8/K8130GrantSignatureTests.cs and the mobile Jest file):
///   tokens.offlineGrant = "&lt;seg&gt;.&lt;sig&gt;"; seg = base64url(UTF-8 JSON {u, d, o, iat, exp, ph, kid}) - u the user id, d the
///     server device row id (tokens.deviceId), o the organization id, iat/exp unix seconds, ph the offline period hours;
///     sig = base64url(ES256, IEEE P1363 r||s 64 bytes) over ASCII(seg).
///   GET /api/v1/mobile/config (bearer) gains `grantKey` {kty:"EC", crv:"P-256", alg:"ES256", kid, x, y} - never `d`.
/// RED today: the grant's second part is a Data Protection blob (no ES256 signature) and the config has no grantKey.
/// The verification below is an independent oracle (System.Security.Cryptography), not the product's code.
/// </summary>
public sealed class K8130GrantSignatureTests(TestDatabase fx)
{
    [Fact] // MOB-21-AC3: the real sign-in's grant verifies with the config's public key and carries the session's identity
    public async Task K8130_GivenMobileSignIn_WhenGrantCheckedWithConfigKey_ThenSignatureVerifiesAndClaimsMatch()
    {
        var o = await R2.OrgAsync(fx, "r8-k8130-a");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "k8130");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var key = await GrantKeyAsync(s.AccessToken);
        var grant = (string)s.MfaBody["offlineGrant"]!;

        Assert.True(Verify(grant, key), "the grant's ES256 signature verifies with GET /mobile/config grantKey");
        var p = Payload(grant);
        Assert.Equal(u.Id, Guid.Parse((string)p["u"]!));
        Assert.Equal(s.DeviceId, Guid.Parse((string)p["d"]!));
        Assert.Equal(o.Org.OrgId, Guid.Parse((string)p["o"]!));
        Assert.Equal((string)key["kid"]!, (string)p["kid"]!);
        Assert.Equal((long)p["exp"]! - (long)p["iat"]!, (long)p["ph"]! * 3600);
        Assert.Equal(((DateTimeOffset)s.MfaBody["offlineGrantExpiresAt"]!).ToUnixTimeSeconds(), (long)p["exp"]!);

        // tamper control (MOB-21-AC3, the K8-117 blind spot): iat and exp moved together keep the span and still fail
        p["iat"] = (long)p["iat"]! + 144_000;
        p["exp"] = (long)p["exp"]! + 144_000;
        Assert.False(Verify(Base64Url.EncodeToString(Encoding.UTF8.GetBytes(p.ToJsonString())) + "." + grant.Split('.')[1], key));
    }

    [Fact] // fork (3): one installation key - the config's key (kid, x, y) is the same across two sign-ins and both grants verify
    public async Task K8130_GivenTwoSignIns_WhenConfigRead_ThenSameKidAndKeyAndBothGrantsVerify()
    {
        var o = await R2.OrgAsync(fx, "r8-k8130-a");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "k8130-stable");
        var s1 = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var k1 = await GrantKeyAsync(s1.AccessToken);
        var s2 = await R8.MobileSignInAsync(fx, o.Org.Code, u); // a second install of the same person
        var k2 = await GrantKeyAsync(s2.AccessToken);

        Assert.Equal(((string)k1["kid"]!, (string)k1["x"]!, (string)k1["y"]!), ((string)k2["kid"]!, (string)k2["x"]!, (string)k2["y"]!));
        Assert.True(Verify((string)s1.MfaBody["offlineGrant"]!, k2));
        Assert.True(Verify((string)s2.MfaBody["offlineGrant"]!, k1));
    }

    [Fact] // cross-tenant (DH2): org A's grant names org A and A's device; re-pointing it at org B's device breaks the signature
    public async Task K8130_GivenOrgAGrant_WhenUsedOnOrgBDevice_ThenItNeverPassesForB()
    {
        var a = await R2.OrgAsync(fx, "r8-k8130-a");
        var b = await R2.OrgAsync(fx, "r8-k8130-b");
        var ua = await R8.EnrolledUserAsync(fx, a.Org.OrgId, a.Org.Code, "k8130-x");
        var ub = await R8.EnrolledUserAsync(fx, b.Org.OrgId, b.Org.Code, "k8130-x");
        var sa = await R8.MobileSignInAsync(fx, a.Org.Code, ua);
        var sb = await R8.MobileSignInAsync(fx, b.Org.Code, ub);
        var keyB = await GrantKeyAsync(sb.AccessToken); // the key org B's device pinned
        var grantA = (string)sa.MfaBody["offlineGrant"]!;
        var grantB = (string)sb.MfaBody["offlineGrant"]!;

        // negative control: org B's own grant passes org B's device check
        Assert.True(PassesFor(grantB, keyB, ub.Id, sb.DeviceId, b.Org.OrgId), "control: B's own grant passes on B's device");

        // A's grant, presented as is on B's device: the signature may verify (one installation key), but the signed claims name A
        Assert.Equal(a.Org.OrgId, Guid.Parse((string)Payload(grantA)["o"]!));
        Assert.False(PassesFor(grantA, keyB, ub.Id, sb.DeviceId, b.Org.OrgId), "A's grant never passes for B's device, user and organization");

        // A's grant re-pointed at B (o, d, u edited to B's): the signature breaks
        var p = Payload(grantA);
        p["o"] = b.Org.OrgId.ToString();
        p["d"] = sb.DeviceId.ToString();
        p["u"] = ub.Id.ToString();
        var repointed = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(p.ToJsonString())) + "." + grantA.Split('.')[1];
        Assert.False(Verify(repointed, keyB), "an org A grant edited to name org B fails the signature");
    }

    [Fact] // fork (3): the private key never reaches a response - the sign-in answer and the config carry only the public JWK
    public async Task K8130_GivenSignInAndConfig_WhenResponsesRead_ThenNoPrivateKeyMember()
    {
        var o = await R2.OrgAsync(fx, "r8-k8130-a");
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "k8130-leak");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        var key = await GrantKeyAsync(s.AccessToken);
        Assert.Equal(["alg", "crv", "kid", "kty", "x", "y"], key.Select(kv => kv.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(s.MfaBody.Select(kv => kv.Key), k => k.Contains("private", StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------------------------------------ helpers (oracle)

    private async Task<JsonObject> GrantKeyAsync(string access)
    {
        var res = await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/mobile/config");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await R8.JsonAsync(res);
        var key = body["grantKey"] as JsonObject;
        Assert.True(key is not null, "GET /mobile/config carries grantKey (K8-130)");
        Assert.Equal(("EC", "P-256", "ES256"), ((string?)key!["kty"], (string?)key["crv"], (string?)key["alg"]));
        return key;
    }

    private static JsonObject Payload(string token) => JsonNode.Parse(Base64Url.DecodeFromChars(token.Split('.')[0]))!.AsObject();

    private static bool Verify(string token, JsonObject key)
    {
        var parts = token.Split('.');
        if (parts.Length != 2 || parts[1].Length == 0) return false;
        if ((string?)Payload(token)["kid"] != (string?)key["kid"]) return false;
        byte[] sig;
        try
        {
            sig = Base64Url.DecodeFromChars(parts[1]);
        }
        catch (FormatException)
        {
            return false; // today's Data Protection blob is not base64url r||s
        }

        using var ec = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = Base64Url.DecodeFromChars((string)key["x"]!), Y = Base64Url.DecodeFromChars((string)key["y"]!) },
        });
        return ec.VerifyData(Encoding.ASCII.GetBytes(parts[0]), sig, HashAlgorithmName.SHA256);
    }

    /// <summary>The device's whole check: the signature AND the signed claims name this device, user and organization.</summary>
    private static bool PassesFor(string token, JsonObject key, Guid user, Guid device, Guid org)
    {
        if (!Verify(token, key)) return false;
        var p = Payload(token);
        return Guid.TryParse((string?)p["u"], out var pu) && pu == user
            && Guid.TryParse((string?)p["d"], out var pd) && pd == device
            && Guid.TryParse((string?)p["o"], out var po) && po == org;
    }
}
