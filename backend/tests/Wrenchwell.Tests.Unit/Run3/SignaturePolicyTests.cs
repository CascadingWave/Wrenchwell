// Run 3 R4b (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R4B (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public static class SignatureLevels { const string Simple = "simple", Part11 = "part11"; }
//   public static class DeviceClasses { const string Personal = "personal", Shared = "shared"; }
//   public static class SignatureAuthMethods { const string Session = "session", Credential = "credential", Pin = "pin",
//       CredentialAndSecondFactor = "credential_and_second_factor"; }
//   // what the dialog must ask for (GET /signature-policy "requires"): none = confirm in the dialog
//   public sealed record SignatureRequirement(bool CredentialOrPin, bool Credential, bool SecondFactor);
//   public static class SignaturePolicy
//   {
//       // D9 table: simple+personal -> nothing; simple+shared -> credential or PIN; part11 (either device) -> credential AND second factor
//       public static SignatureRequirement Required(string level, string deviceClass);
//       // the auth method the supplied factors satisfy, or null when they do not satisfy the level and device (part11: never a PIN)
//       public static string? AuthMethod(string level, string deviceClass, bool password, bool pin, bool secondFactor);
//       // F62: the device class of a session: kind "shared_device" (badge) or the sign-in "This is a shared device" flag -> shared
//       public static string DeviceClass(string sessionKind, bool sharedDeviceFlag);
//       // the level: part11 only when the organization enabled it (signature.part11_enabled) AND the closeout policy asks for it
//       public static string Level(bool part11Enabled, bool policyAsksPart11);
//       // F63: SHA-256 of the RFC 8785 canonical JSON of the subject content (Wrenchwell.Modules.Audit.CanonicalJson)
//       public static byte[] RecordHash(System.Text.Json.JsonElement content);
//   }
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R4b: signature level x device -> required factors (Checklists spec 10, ruling D9; contract F62, F63); the record hash is the
/// SHA-256 of the canonical JSON and is stable. Boundary cases live here; SignatureTests proves the HTTP side.
/// </summary>
public sealed class SignaturePolicyTests
{
    private const string Simple = "simple";
    private const string Part11 = "part11";
    private const string Personal = "personal";
    private const string Shared = "shared";

    // ============================================================================ D9 table: what the dialog asks

    [Fact] // D9: simple on a personal device = confirm only
    public void WOM25_AC1_GivenSimplePersonal_WhenRequired_ThenConfirmOnly()
    {
        var r = SignaturePolicy.Required(Simple, Personal);
        Assert.False(r.CredentialOrPin);
        Assert.False(r.Credential);
        Assert.False(r.SecondFactor);
    }

    [Fact] // D9: simple on a shared device = a fresh credential or the personal PIN, no second factor
    public void WOM25_AC2_GivenSimpleShared_WhenRequired_ThenCredentialOrPin()
    {
        var r = SignaturePolicy.Required(Simple, Shared);
        Assert.True(r.CredentialOrPin);
        Assert.False(r.SecondFactor);
    }

    [Theory] // D9: Part-11-style = password AND second factor on either device
    [InlineData(Personal)]
    [InlineData(Shared)]
    public void WOM51_AC2_GivenPart11_WhenRequired_ThenCredentialAndSecondFactor(string device)
    {
        var r = SignaturePolicy.Required(Part11, device);
        Assert.True(r.Credential);
        Assert.True(r.SecondFactor);
    }

    // ============================================================================ D9 table: which supplied factors satisfy it

    [Theory] // simple + personal: confirming is enough (session); simple + shared: password -> credential, PIN -> pin, nothing -> refused
    [InlineData(Simple, Personal, false, false, false, "session")]
    [InlineData(Simple, Shared, false, false, false, null)]
    [InlineData(Simple, Shared, true, false, false, "credential")]
    [InlineData(Simple, Shared, false, true, false, "pin")]
    [InlineData(Simple, Shared, false, false, true, null)] // a second factor alone is not a credential
    public void WOM25_GivenSimpleLevel_WhenFactorsSupplied_ThenAuthMethod(string level, string device, bool password, bool pin, bool second, string? expected) =>
        Assert.Equal(expected, SignaturePolicy.AuthMethod(level, device, password, pin, second));

    [Theory] // part11: only password + second factor; never a PIN alone, never a PIN with a code, never one component
    [InlineData(Personal, false, false, false, null)]
    [InlineData(Personal, true, false, false, null)]
    [InlineData(Personal, false, true, false, null)]
    [InlineData(Personal, false, true, true, null)]
    [InlineData(Personal, false, false, true, null)]
    [InlineData(Personal, true, false, true, "credential_and_second_factor")]
    [InlineData(Shared, false, true, false, null)]
    [InlineData(Shared, true, false, false, null)]
    [InlineData(Shared, true, false, true, "credential_and_second_factor")]
    public void WOM51_AC2_GivenPart11_WhenFactorsSupplied_ThenOnlyPasswordAndSecondFactor(string device, bool password, bool pin, bool second, string? expected) =>
        Assert.Equal(expected, SignaturePolicy.AuthMethod(Part11, device, password, pin, second));

    // ============================================================================ F62 device class, level

    [Theory] // F62: a badge session (kind shared_device) or the sign-in flag makes the device shared; an ordinary staff session is personal
    [InlineData("shared_device", false, Shared)]
    [InlineData("shared_device", true, Shared)]
    [InlineData("staff", true, Shared)]
    [InlineData("staff", false, Personal)]
    public void WOM25_GivenSessionKindAndFlag_WhenClassified_ThenDeviceClass(string kind, bool flag, string expected) =>
        Assert.Equal(expected, SignaturePolicy.DeviceClass(kind, flag));

    [Theory] // spec 10: part11 is off by default per organization; it applies only when enabled AND the policy asks for it
    [InlineData(false, false, Simple)]
    [InlineData(false, true, Simple)]
    [InlineData(true, false, Simple)]
    [InlineData(true, true, Part11)]
    public void WOM51_GivenPart11SettingAndPolicy_WhenResolved_ThenLevel(bool enabled, bool asks, string expected) =>
        Assert.Equal(expected, SignaturePolicy.Level(enabled, asks));

    // ============================================================================ F63 record hash

    private static byte[] Hash(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return SignaturePolicy.RecordHash(doc.RootElement);
    }

    [Fact] // F63: SHA-256 of the RFC 8785 canonical JSON (the audit canonicalizer), 32 bytes
    public void WOM51_AC1_GivenContent_WhenHashed_ThenSha256OfCanonicalJson()
    {
        const string Json = "{\"result\":\"done\",\"label\":\"Technician sign-off\",\"value\":null,\"n\":1.50}";
        using var doc = JsonDocument.Parse(Json);
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJson.Serialize(doc.RootElement)));
        var actual = SignaturePolicy.RecordHash(doc.RootElement);
        Assert.Equal(32, actual.Length);
        Assert.Equal(expected, actual);
    }

    [Fact] // stable: member order and whitespace do not change the hash; computed twice it is identical
    public void WOM51_GivenSameContentDifferentLayout_WhenHashed_ThenEqual()
    {
        var a = Hash("{\"a\":1,\"b\":{\"y\":true,\"x\":\"t\"}}");
        var b = Hash("{ \"b\" : { \"x\" : \"t\", \"y\" : true }, \"a\" : 1 }");
        Assert.Equal(a, b);
        Assert.Equal(a, Hash("{\"a\":1,\"b\":{\"y\":true,\"x\":\"t\"}}"));
    }

    [Theory] // WOM-51-AC4: any content change (a value, a note, an added member) changes the hash, which is how "changed after signing" is detected
    [InlineData("{\"note\":\"Bolts tight\",\"result\":\"done\"}", "{\"note\":\"Bolts tight.\",\"result\":\"done\"}")]
    [InlineData("{\"note\":\"Bolts tight\",\"result\":\"done\"}", "{\"note\":\"Bolts tight\",\"result\":\"failed\"}")]
    [InlineData("{\"note\":\"Bolts tight\",\"result\":\"done\"}", "{\"note\":\"Bolts tight\",\"result\":\"done\",\"addendum\":\"x\"}")]
    [InlineData("{\"v\":\"7.125\"}", "{\"v\":\"7.1250\"}")]
    public void WOM51_AC4_GivenChangedContent_WhenHashed_ThenDifferent(string before, string after) => Assert.NotEqual(Hash(before), Hash(after));
}
