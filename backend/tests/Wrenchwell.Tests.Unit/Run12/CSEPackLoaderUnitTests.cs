using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Modules.Rules;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 Gate 4 Compliance/Security fix loop (QA30 writer F, red first; head 3b26a0b9): cse_report.md CSE-29 and CSE-34 (log line half).
/// QA contract (each lives here once; the Developer honours it or raises it):
/// U29a. (red) A licensee key on brainpoolP256r1 (256-bit, not P-256) with a correct signature over the exact bytes is refused
///       pack_signature_invalid (S2 says P-256: the curve OID 1.2.840.10045.3.1.7 is checked, not the key size; PackLoaderContracts.cs:139).
/// U29b. (red) The same with secp256k1.
/// U29c. (guard, sibling) A P-256 key with the same signature path is accepted; a P-384 key is refused pack_signature_invalid.
/// U34a. (red) PackContentLoader logs a registration failure (here: the database cannot be reached, an NpgsqlException) with NO exception
///       object; the line names the file and the exception type (F1035 sanitized-line standard; PackContentLoader.cs:122). The loader is built
///       with no handler and a database that never answers (port 1); the refusal write then fails too, which the test tolerates.
/// Cross-organization: n/a (platform content: the verifier and the loader act on the pack catalog, which has no organization).
/// </summary>
public sealed class CSEPackLoaderUnitTests
{
    private const string KeyId = "licensee-2027";

    private static readonly byte[] File0 = Encoding.UTF8.GetBytes("""
        { "pack": { "code": "qa_cse29", "name": "QA signed (CSE-29)", "version": "1.0.0" }, "content": { "version": "1", "citation": "starter structure", "effectiveFrom": "2027-01-01", "releasedOn": "2027-01-01", "summary": "QA30 signed fixture" } }
        """);

    private static SignedPackVerdict SignAndVerify(ECCurve curve)
    {
        using var key = ECDsa.Create(curve);
        var pub = new PackImportKey(KeyId, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
        var sig = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["alg"] = SignedPackVerifier.Algorithm, ["key_id"] = KeyId,
            ["signature"] = Convert.ToBase64String(key.SignData(File0, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        });
        return SignedPackVerifier.Verify(File0, sig, [pub], SignedPackVerifier.InstalledMode);
    }

    [Fact] // U29a (red): a brainpoolP256r1 key (256 bits, not P-256) with a valid signature is refused pack_signature_invalid
    public void CSE29_GivenBrainpoolP256Key_WhenVerified_ThenRefused()
    {
        var v = SignAndVerify(ECCurve.NamedCurves.brainpoolP256r1);
        Assert.False(v.Accepted, "U29a: a brainpoolP256r1 key is not P-256 and is refused (S2; CSE-29)");
        Assert.Equal(SignedPackVerifier.SignatureInvalid, v.Code);
    }

    [Fact] // U29b (red): a secp256k1 key (256 bits, not P-256) with a valid signature is refused pack_signature_invalid
    public void CSE29_GivenSecp256k1Key_WhenVerified_ThenRefused()
    {
        var v = SignAndVerify(ECCurve.CreateFromFriendlyName("secP256k1"));
        Assert.False(v.Accepted, "U29b: a secp256k1 key is not P-256 and is refused (S2; CSE-29)");
        Assert.Equal(SignedPackVerifier.SignatureInvalid, v.Code);
    }

    [Fact] // U29c (guard, sibling): P-256 accepted; P-384 refused pack_signature_invalid
    public void CSE29_Sibling_GivenP256AndP384_WhenVerified_ThenP256AcceptedP384Refused()
    {
        var p256 = SignAndVerify(ECCurve.NamedCurves.nistP256);
        Assert.True(p256.Accepted, $"U29c: P-256 is accepted: {p256.Code} {p256.Message}");
        var p384 = SignAndVerify(ECCurve.NamedCurves.nistP384);
        Assert.False(p384.Accepted);
        Assert.Equal(SignedPackVerifier.SignatureInvalid, p384.Code);
    }

    // ------------------------------------------------------------------------------------------- CSE-34

    private sealed record Entry(LogLevel Level, string Message, Exception? Exception);

    private sealed class CaptureLogger : ILogger<PackContentLoader>
    {
        public List<Entry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(new Entry(logLevel, formatter(state, exception), exception));
    }

    [Fact] // U34a (red): a registration failure (database unreachable) is logged with no exception object; the line names the file and the exception type
    public async Task CSE34_GivenRegistrationFailure_WhenLoaded_ThenWarningCarriesNoExceptionObject()
    {
        var dir = Path.Combine(Path.GetTempPath(), "qa30-cse34-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var pw = Path.Combine(dir, "pw.txt");
            await File.WriteAllTextAsync(pw, "qa-not-a-password");
            var packs = Path.Combine(dir, "packs");
            Directory.CreateDirectory(packs);
            await File.WriteAllBytesAsync(Path.Combine(packs, "qa_cse34.pack.json"), File0);
            var db = new DatabaseOptions { Host = "127.0.0.1", Port = 1, Name = "qa_never_connects", AppPasswordFile = pw, OwnerPasswordFile = pw };
            var log = new CaptureLogger();
            var loader = new PackContentLoader(db, [], [], log);
            try
            {
                await loader.LoadFolderAsync(packs);
            }
            catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException or System.Net.Sockets.SocketException)
            {
                // the refusal row cannot be written either (no database): tolerated, the log line is under test
            }

            var line = log.Entries.FirstOrDefault(e => e.Message.Contains("registration", StringComparison.OrdinalIgnoreCase));
            Assert.True(line is not null, "U34a premise: the registration failure is logged: " + string.Join(" || ", log.Entries.Select(e => e.Message)));
            Assert.True(line!.Exception is null, $"U34a: the registration warning carries no exception object (F1035, CSE-34): {line.Exception?.GetType().Name}");
            Assert.Contains("qa_cse34.pack.json", line.Message, StringComparison.Ordinal);
            Assert.Contains("NpgsqlException", line.Message, StringComparison.Ordinal);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException)
            {
            }
        }
    }
}
