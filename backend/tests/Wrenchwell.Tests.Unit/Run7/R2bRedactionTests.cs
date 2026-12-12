using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 round R2b, CO-R7-15 unit tests: I-3 (CloseoutSignatureInput redacting ToString, the SignRequest pattern) and CSE-26a
/// (RequestTokens.EmailHashPrefix keyed form). The keyed seam is reached by reflection so this compiles before it exists:
/// assumed a public static RequestTokens.EmailHashPrefix overload taking the email (string) and the organization key (byte[]),
/// in either order, answering the first 12 lower-case hex digits of HMAC-SHA256(key, UTF-8 of the trimmed, lower-cased email).
/// </summary>
public sealed class R2bRedactionTests
{
    [Fact] // CO-R7-15-AC9 (I-3, red): a CloseoutSignatureInput with a credential, PIN and second factor converts to a string containing none of the three values (RED today: the generated record ToString prints them)
    public void CO_R7_15_AC9_GivenSignatureInputWithSecrets_WhenConvertedToString_ThenNoSecretPrinted()
    {
        var input = new CloseoutSignatureInput("completed_by", "pw-QA-Credential-7731", "4711-QA-PIN", "QA-TOTP-902211");

        var text = input.ToString();
        var interpolated = $"{input}";

        foreach (var s in new[] { text, interpolated })
        {
            Assert.DoesNotContain("pw-QA-Credential-7731", s, StringComparison.Ordinal);
            Assert.DoesNotContain("4711-QA-PIN", s, StringComparison.Ordinal);
            Assert.DoesNotContain("QA-TOTP-902211", s, StringComparison.Ordinal);
        }
    }

    private static MethodInfo? KeyedOverload() =>
        typeof(Wrenchwell.Modules.Work.RequestTokens).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == "EmailHashPrefix" && m.ReturnType == typeof(string))
            .FirstOrDefault(m => m.GetParameters().Select(p => p.ParameterType).Order(Comparer<Type>.Create((a, b) => string.CompareOrdinal(a.Name, b.Name)))
                .SequenceEqual(new[] { typeof(byte[]), typeof(string) }));

    private static string Invoke(MethodInfo m, string email, byte[] key) =>
        (string)m.Invoke(null, m.GetParameters()[0].ParameterType == typeof(string) ? [email, key] : [key, email])!;

    [Fact] // CO-R7-15-AC4 (CSE-26a unit, red): the keyed EmailHashPrefix is HMAC-SHA256(key, trimmed lower-cased email), 12 hex digits; the same email under two keys differs and never equals the unsalted SHA-256 prefix
    public void CO_R7_15_AC4_GivenTwoKeys_WhenEmailHashed_ThenKeyedPrefixPerKey()
    {
        var m = KeyedOverload();
        Assert.True(m is not null, "RequestTokens.EmailHashPrefix(email, key) (keyed form) does not exist yet");
        var keyA = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var keyB = Enumerable.Range(101, 32).Select(i => (byte)i).ToArray();
        const string email = "  Pat.Requester@Example.TEST ";

        var a = Invoke(m!, email, keyA);
        var b = Invoke(m!, email, keyB);

        Assert.Matches("^[0-9a-f]{12}$", a);
        Assert.Equal(Convert.ToHexStringLower(HMACSHA256.HashData(keyA, Encoding.UTF8.GetBytes("pat.requester@example.test")))[..12], a);
        Assert.NotEqual(a, b);
        Assert.NotEqual(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("pat.requester@example.test")))[..12], a);
        Assert.Equal(a, Invoke(m!, "pat.requester@example.test", keyA)); // case and surrounding spaces do not matter
    }
}
