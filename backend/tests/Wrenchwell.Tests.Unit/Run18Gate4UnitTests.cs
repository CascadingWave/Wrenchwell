using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Wrenchwell.Modules.Files;

namespace Wrenchwell.Tests.Unit;

/// <summary>
/// Run 18 Gate 4 fix loop (Compliance/Security findings), unit layer. QA, red first; the Developer fixes afterwards.
/// G4-C11 StorageOptions.Validate: an AzureBlob ServiceUri over plain http is refused (naming Storage:AzureBlob:ServiceUri) unless the host is
///        a loopback address (the local emulator form); https is accepted; an S3 ServiceUrl over http stays accepted (S3-compatible stores in
///        a private network, documented).
/// G4-B6 DatabaseOptions.Validate names Db:SslMode for a value that is not one of the six modes (today an invalid value is only found when a
///        connection string is built, after start-up validation passed).
/// G4-B4 bootstrap-managed sends a SCRAM-SHA-256 verifier, never the plain password: a public helper DatabaseSetup.ScramVerifier(string)
///        (or ScramSha256.Verifier(string)) answers "SCRAM-SHA-256$4096:&lt;salt b64&gt;$&lt;StoredKey b64&gt;:&lt;ServerKey b64&gt;". The helper is
///        looked up by reflection so this file compiles before it exists (red: "no helper"). The test's own SCRAM math is proved on the
///        RFC 7677 example first, so a mismatch is the helper's, not the test's. The integration test (Run18Gate4FixTests) cross-checks the
///        same math against the verifier PostgreSQL itself stores.
/// Values are synthetic; no real secret.
/// </summary>
public sealed class Run18Gate4UnitTests
{
    // ------------------------------------------------------------------------------------------------ G4-C11 StorageOptions

    private static StorageOptions Azure(string serviceUri) =>
        new() { Provider = StorageProviders.AzureBlob, AzureBlob = new AzureBlobStorageOptions { ServiceUri = serviceUri, Container = "files" } };

    private static StorageOptions S3(string serviceUrl) =>
        new() { Provider = StorageProviders.S3, S3 = new S3StorageOptions { Bucket = "fake-files", ServiceUrl = serviceUrl } };

    private static string All(IReadOnlyList<string> problems) => "[" + string.Join(" | ", problems) + "]";

    [Fact] // G4-C11: an AzureBlob service address over plain http (not loopback) is refused, naming Storage:AzureBlob:ServiceUri
    public void G4_C11_GivenAzureBlobHttpServiceUri_WhenValidated_ThenServiceUriNamed()
    {
        var problems = Azure("http://fakeaccount.blob.core.windows.net").Validate();
        Assert.True(problems.Any(p => p.Contains("Storage:AzureBlob:ServiceUri", StringComparison.Ordinal)),
            "an http (not https) blob service address is a problem naming Storage:AzureBlob:ServiceUri; got " + All(problems));
    }

    [Theory] // G4-C11 (controls): https, and http to a loopback address (the local storage emulator), are accepted
    [InlineData("https://fakeaccount.blob.core.windows.net")]
    [InlineData("http://127.0.0.1:10000/fakeaccount")]
    public void G4_C11_GivenHttpsOrLoopbackServiceUri_WhenValidated_ThenNoProblem(string uri) =>
        Assert.True(Azure(uri).Validate().Count == 0, $"{uri} is accepted; got " + All(Azure(uri).Validate()));

    [Theory] // G4-C11 (control): an S3 ServiceUrl over http stays accepted (S3-compatible store in a private network)
    [InlineData("http://minio.fake.internal:9000")]
    [InlineData("https://s3.fake.example")]
    public void G4_C11_GivenS3HttpOrHttpsServiceUrl_WhenValidated_ThenNoProblem(string url) =>
        Assert.True(S3(url).Validate().Count == 0, $"{url} is accepted; got " + All(S3(url).Validate()));

    // ------------------------------------------------------------------------------------------------ G4-B6 DatabaseOptions.Validate

    private static DatabaseOptions Db(string? sslMode) => new() { Name = "wrenchwell_fake", AppPasswordFile = @"C:\fake\app.pw", SslMode = sslMode };

    [Theory] // G4-B6: an invalid Db:SslMode is a start-up problem naming the setting
    [InlineData("VerifyFul")]
    [InlineData("on")]
    [InlineData("verify-full")]
    public void G4_B6_GivenInvalidSslMode_WhenValidated_ThenSslModeNamed(string value)
    {
        var problems = Db(value).Validate();
        Assert.True(problems.Any(p => p.Contains("Db:SslMode", StringComparison.Ordinal)), $"SslMode '{value}' is a problem naming Db:SslMode; got " + All(problems));
    }

    [Theory] // G4-B6 (controls): unset, and every valid mode in any letter case, is no problem
    [InlineData(null)]
    [InlineData("VerifyFull")]
    [InlineData("verifyca")]
    [InlineData("Prefer")]
    [InlineData("Disable")]
    public void G4_B6_GivenValidOrUnsetSslMode_WhenValidated_ThenNoSslModeProblem(string? value) =>
        Assert.DoesNotContain(Db(value).Validate(), p => p.Contains("SslMode", StringComparison.Ordinal));

    // ------------------------------------------------------------------------------------------------ G4-B4 SCRAM-SHA-256 verifier

    /// <summary>RFC 5802 / 7677 key derivation: SaltedPassword = PBKDF2-HMAC-SHA-256, StoredKey = H(HMAC(SP, "Client Key")), ServerKey = HMAC(SP, "Server Key").</summary>
    internal static (byte[] ClientKey, byte[] StoredKey, byte[] ServerKey) ScramKeys(string password, byte[] salt, int iterations)
    {
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        var client = HMACSHA256.HashData(salted, "Client Key"u8.ToArray());
        return (client, SHA256.HashData(client), HMACSHA256.HashData(salted, "Server Key"u8.ToArray()));
    }

    /// <summary>Parses "SCRAM-SHA-256$&lt;iter&gt;:&lt;salt&gt;$&lt;stored&gt;:&lt;server&gt;"; null when the text is not of that form.</summary>
    internal static (int Iterations, byte[] Salt, byte[] Stored, byte[] Server)? ParseVerifier(string? v)
    {
        var m = System.Text.RegularExpressions.Regex.Match(v ?? string.Empty, @"^SCRAM-SHA-256\$(\d+):([A-Za-z0-9+/=]+)\$([A-Za-z0-9+/=]+):([A-Za-z0-9+/=]+)$");
        if (!m.Success) return null;
        try
        {
            return (int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), Convert.FromBase64String(m.Groups[2].Value),
                Convert.FromBase64String(m.Groups[3].Value), Convert.FromBase64String(m.Groups[4].Value));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>True when the verifier's StoredKey and ServerKey are the ones of this password with the verifier's own salt and iterations.</summary>
    internal static bool VerifierMatches(string verifier, string password)
    {
        if (ParseVerifier(verifier) is not { } p) return false;
        var (_, stored, server) = ScramKeys(password, p.Salt, p.Iterations);
        return stored.AsSpan().SequenceEqual(p.Stored) && server.AsSpan().SequenceEqual(p.Server);
    }

    /// <summary>The product helper: DatabaseSetup.ScramVerifier(string), or a static Verifier(string) on a type named ScramSha256, in Wrenchwell.Data.</summary>
    private static MethodInfo? Helper()
    {
        bool Fits(MethodInfo m) => m.IsStatic && m.IsPublic && m.ReturnType == typeof(string) && m.GetParameters() is [{ ParameterType: var t }] && t == typeof(string);
        var onSetup = typeof(DatabaseSetup).GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(m => m.Name == "ScramVerifier" && Fits(m));
        if (onSetup is not null) return onSetup;
        return typeof(DatabaseOptions).Assembly.GetTypes().Where(t => t.Name == "ScramSha256")
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static)).FirstOrDefault(m => m.Name == "Verifier" && Fits(m));
    }

    private static string Verifier(string password)
    {
        var h = Helper();
        Assert.True(h is not null, "a public static helper DatabaseSetup.ScramVerifier(string password) (or ScramSha256.Verifier(string)) in Wrenchwell.Data answers the SCRAM-SHA-256 verifier (not built yet)");
        return (string)h!.Invoke(null, [password])!;
    }

    [Fact] // G4-B4 (control of the test's own math): the RFC 7677 example (user "user", password "pencil") gives its published proof and server signature
    public void G4_B4_Control_GivenRfc7677Example_WhenKeysDerived_ThenPublishedProofAndSignature()
    {
        const string ClientFirstBare = "n=user,r=rOprNGfwEbeRWgbNEkqO";
        const string ServerFirst = "r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0,s=W22ZaJ0SNY7soEsUEjb6gQ==,i=4096";
        const string ClientFinalNoProof = "c=biws,r=rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0";
        var auth = Encoding.UTF8.GetBytes($"{ClientFirstBare},{ServerFirst},{ClientFinalNoProof}");
        var (client, stored, server) = ScramKeys("pencil", Convert.FromBase64String("W22ZaJ0SNY7soEsUEjb6gQ=="), 4096);
        var signature = HMACSHA256.HashData(stored, auth);
        var proof = client.Zip(signature, (a, b) => (byte)(a ^ b)).ToArray();
        Assert.Equal("dHzbZapWIk4jUhN+Ute9ytag9zjfMHgsqmmiz7AndVQ=", Convert.ToBase64String(proof));
        Assert.Equal("6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4=", Convert.ToBase64String(HMACSHA256.HashData(server, auth)));
    }

    [Fact] // G4-B4 (negative control of the matcher): a verifier made for another password, a plain password and a broken form are not accepted
    public void G4_B4_Control_GivenWrongPasswordOrForm_WhenMatched_ThenRejected()
    {
        var salt = Encoding.ASCII.GetBytes("fake-salt-16byte");
        var (_, stored, server) = ScramKeys("FakePassword0123456789", salt, 4096);
        var made = $"SCRAM-SHA-256$4096:{Convert.ToBase64String(salt)}${Convert.ToBase64String(stored)}:{Convert.ToBase64String(server)}";
        Assert.True(VerifierMatches(made, "FakePassword0123456789"), "the matcher accepts the verifier of its own password");
        Assert.False(VerifierMatches(made, "FakePassword0123456780"), "another password is rejected");
        Assert.False(VerifierMatches("FakePassword0123456789", "FakePassword0123456789"), "a plain password is not a verifier");
        Assert.False(VerifierMatches("md5" + Convert.ToHexStringLower(MD5.HashData("x"u8)), "x"), "an md5 hash is not a SCRAM verifier");
    }

    [Fact] // G4-B4: the helper answers SCRAM-SHA-256$4096:salt$StoredKey:ServerKey (16+ byte salt, 32-byte keys) whose keys are those of the password
    public void G4_B4_GivenPassword_WhenScramVerifier_ThenRfc5802VerifierOfThatPassword()
    {
        const string Password = "FakeR18G4Password0123456789abcd";
        var v = Verifier(Password);
        var parsed = ParseVerifier(v);
        Assert.True(parsed is not null, "the verifier has the form SCRAM-SHA-256$<iter>:<salt b64>$<StoredKey b64>:<ServerKey b64>");
        Assert.Equal(4096, parsed!.Value.Iterations);
        Assert.True(parsed.Value.Salt.Length >= 16, $"a salt of at least 16 random bytes (got {parsed.Value.Salt.Length})");
        Assert.Equal(32, parsed.Value.Stored.Length);
        Assert.Equal(32, parsed.Value.Server.Length);
        Assert.True(VerifierMatches(v, Password), "StoredKey and ServerKey are the RFC 5802 keys of the password with the verifier's salt");
        Assert.False(VerifierMatches(v, Password + "x"), "and not those of another password");
        Assert.DoesNotContain(Password, v, StringComparison.Ordinal);
    }

    [Fact] // G4-B4: each call draws a new random salt (two verifiers of one password differ, both match it)
    public void G4_B4_GivenSamePasswordTwice_WhenScramVerifier_ThenDifferentSaltsBothMatch()
    {
        const string Password = "FakeR18G4Password0123456789abcd";
        var a = Verifier(Password);
        var b = Verifier(Password);
        Assert.NotEqual(a, b);
        Assert.True(VerifierMatches(a, Password) && VerifierMatches(b, Password), "both verifiers match the password");
    }
}
