using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round A, C-15 (key protection). The Data Protection key ring is encrypted at rest with a certificate named by
/// DataProtection:CertificateFile and DataProtection:CertificatePasswordFile (env WW_DataProtection__CertificateFile,
/// WW_DataProtection__CertificatePasswordFile). Production contract (reached by reflection so this file compiles before
/// it exists; the tests fail at run time until then):
///   Wrenchwell.Hosting.KeyRingProtection.Apply(IDataProtectionBuilder, IConfiguration) -> KeyRingProtectionStatus
///     (Wrenchwell.SharedKernel; bool Encrypted, string? Warning, string? Problem)
///   Wrenchwell.Hosting.KeyRingReprotect.Run(string keyDirectory, X509Certificate2 certificate, string backupDirectory)
///     -> (int reprotected, int alreadyProtected); copies the original key-*.xml into backupDirectory (which must be
///     outside the key directory, else it throws and changes nothing) before rewriting each plaintext key; throws when
///     the certificate has no private key.
/// The test certificate is generated at test time (RSA 2048, self-signed), exported as PFX with a random password into a
/// temporary folder under the suite's dev_scratch\qa area, and deleted afterwards. Nothing is committed or printed.
/// </summary>
public sealed class KeyRingProtectionTests(TestDatabase fx) : IDisposable
{
    private readonly string _root = Path.Combine(EnsureScratch(fx), "c15-keyring", Guid.NewGuid().ToString("N"));

    private static string EnsureScratch(TestDatabase fx)
    {
        _ = fx.Db; // the fixture has redirected the scratch folders
        return TestEnvironment.QaScratch;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // best effort: a key file still open by a provider is removed on the next run's clean-up
        }
    }

    private string NewDir(string name)
    {
        var d = Path.Combine(_root, name);
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>A fresh self-signed RSA 2048 certificate with its private key, written as PFX + password file.</summary>
    private (X509Certificate2 Cert, string PfxPath, string PasswordPath) NewCertificate()
    {
        var dir = NewDir("cert-" + Guid.NewGuid().ToString("N")[..8]);
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=Wrenchwell QA key ring " + Guid.NewGuid().ToString("N")[..8], rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DataEncipherment, false));
        using var self = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(2));
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var pfx = Path.Combine(dir, "keyring.pfx");
        File.WriteAllBytes(pfx, self.Export(X509ContentType.Pfx, password));
        var pw = Path.Combine(dir, "keyring.pw");
        File.WriteAllText(pw, password);
        var cert = X509CertificateLoader.LoadPkcs12(File.ReadAllBytes(pfx), password, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
        return (cert, pfx, pw);
    }

    private static IConfiguration Config(string? pfx, string? passwordFile)
    {
        var values = new Dictionary<string, string?>();
        if (pfx is not null) values["DataProtection:CertificateFile"] = pfx;
        if (passwordFile is not null) values["DataProtection:CertificatePasswordFile"] = passwordFile;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static readonly Assembly Hosting = typeof(WrenchwellServices).Assembly;

    private static MethodInfo ApplyMethod()
    {
        var type = Hosting.GetType("Wrenchwell.Hosting.KeyRingProtection");
        Assert.True(type is not null, "Wrenchwell.Hosting.KeyRingProtection does not exist yet");
        var m = type!.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static, [typeof(IDataProtectionBuilder), typeof(IConfiguration)]);
        Assert.True(m is not null, "KeyRingProtection.Apply(IDataProtectionBuilder, IConfiguration) does not exist yet");
        return m!;
    }

    private static MethodInfo ReprotectMethod()
    {
        var type = Hosting.GetType("Wrenchwell.Hosting.KeyRingReprotect");
        Assert.True(type is not null, "Wrenchwell.Hosting.KeyRingReprotect does not exist yet");
        var m = type!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(X509Certificate2), typeof(string)]);
        Assert.True(m is not null, "KeyRingReprotect.Run(string, X509Certificate2, string) does not exist yet");
        return m!;
    }

    private static object? Invoke(MethodInfo m, params object?[] args)
    {
        try
        {
            return m.Invoke(null, args);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }

    private sealed record Status(bool Encrypted, string? Warning, string? Problem);

    private static Status Read(object? status)
    {
        Assert.NotNull(status);
        var t = status!.GetType();
        Assert.Equal("Wrenchwell.SharedKernel.KeyRingProtectionStatus", t.FullName);
        return new Status((bool)t.GetProperty("Encrypted")!.GetValue(status)!, (string?)t.GetProperty("Warning")!.GetValue(status), (string?)t.GetProperty("Problem")!.GetValue(status));
    }

    /// <summary>A Data Protection provider over the key folder, optionally with KeyRingProtection.Apply.</summary>
    private static (ServiceProvider Sp, Status? Status) Provider(string keyDir, IConfiguration? protection)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var builder = services.AddDataProtection().SetApplicationName("wrenchwell").PersistKeysToFileSystem(new DirectoryInfo(keyDir));
        Status? status = protection is null ? null : Read(Invoke(ApplyMethod(), builder, protection));
        return (services.BuildServiceProvider(), status);
    }

    private static string[] KeyFiles(string dir) => Directory.GetFiles(dir, "key-*.xml");

    /// <summary>True when the key file holds a masterKey element that is not inside an encryptedSecret (a plaintext key).</summary>
    private static bool HasPlaintextMasterKey(string file) =>
        XDocument.Load(file).Descendants().Any(e => e.Name.LocalName == "masterKey" && !e.Ancestors().Any(a => a.Name.LocalName == "encryptedSecret"));

    private static bool HasEncryptedSecret(string file) => XDocument.Load(file).Descendants().Any(e => e.Name.LocalName == "encryptedSecret");

    [Fact] // C-15 AC1: with a valid certificate the ring is written encrypted: Protect/Unprotect round-trips; every key file holds encryptedSecret and no plaintext masterKey
    public void C15_AC1_GivenValidCertificate_WhenKeysCreated_ThenRoundTripAndEveryKeyFileEncrypted()
    {
        var keys = NewDir("keys-ac1");
        var (cert, pfx, pw) = NewCertificate();
        using (cert)
        {
            var (sp, status) = Provider(keys, Config(pfx, pw));
            using (sp)
            {
                Assert.True(status!.Encrypted);
                Assert.Null(status.Problem);
                var protector = sp.GetRequiredService<IDataProtectionProvider>().CreateProtector("qa.c15");
                var sealedText = protector.Protect("payload-ac1");
                Assert.Equal("payload-ac1", protector.Unprotect(sealedText));
            }

            var files = KeyFiles(keys);
            Assert.NotEmpty(files);
            Assert.All(files, f =>
            {
                Assert.True(HasEncryptedSecret(f), $"{Path.GetFileName(f)} holds encryptedSecret");
                Assert.False(HasPlaintextMasterKey(f), $"{Path.GetFileName(f)} holds no plaintext masterKey");
            });
        }
    }

    [Fact] // C-15 AC2: no certificate configured: not encrypted, and the warning names the setting; no problem (startup continues)
    public void C15_AC2_GivenNoCertificateSetting_WhenApplied_ThenNotEncryptedAndWarningNamesSetting()
    {
        var keys = NewDir("keys-ac2");
        var (sp, status) = Provider(keys, Config(null, null));
        using (sp)
        {
            Assert.False(status!.Encrypted);
            Assert.Null(status.Problem);
            Assert.Contains("DataProtection:CertificateFile", status.Warning ?? string.Empty, StringComparison.Ordinal);
        }
    }

    [Fact] // C-15 AC2: a certificate setting that cannot be used (file missing, wrong password) is a problem, and AddWrenchwell refuses to start with it
    public void C15_AC2_GivenUnusableCertificateSetting_WhenApplied_ThenProblemAndStartupRefused()
    {
        var (cert, pfx, pw) = NewCertificate();
        cert.Dispose();
        var wrongPw = Path.Combine(Path.GetDirectoryName(pw)!, "wrong.pw");
        File.WriteAllText(wrongPw, "not-the-password");
        var missing = Path.Combine(_root, "no-such-folder", "keyring.pfx");

        foreach (var (what, cfg) in new[] { ("file missing", Config(missing, pw)), ("password wrong", Config(pfx, wrongPw)), ("password file missing", Config(pfx, Path.Combine(_root, "no.pw"))) })
        {
            var (sp, status) = Provider(NewDir("keys-ac2-" + what.Replace(' ', '-')), cfg);
            using (sp)
            {
                Assert.False(status!.Encrypted, what);
                Assert.False(string.IsNullOrWhiteSpace(status.Problem), $"{what}: a problem is reported");
                Assert.DoesNotContain(File.ReadAllText(pw), status.Problem!, StringComparison.Ordinal); // never the password
            }

            // startup refuses: AddWrenchwell returns the problem in its list
            var full = new ConfigurationBuilder().AddConfiguration(TestEnvironment.Configuration()).AddConfiguration(cfg).Build();
            var problems = new ServiceCollection().AddLogging().AddWrenchwell(full, "wrenchwell-tests-c15");
            Assert.True(problems.Any(p => p.Contains("DataProtection:Certificate", StringComparison.Ordinal)), $"{what}: AddWrenchwell must refuse: " + string.Join(", ", problems));
        }

        // control: the valid setting starts
        var good = new ConfigurationBuilder().AddConfiguration(TestEnvironment.Configuration()).AddConfiguration(Config(pfx, pw)).Build();
        Assert.Empty(new ServiceCollection().AddLogging().AddWrenchwell(good, "wrenchwell-tests-c15"));
    }

    [Fact] // C-15 AC2: the test host runs without a certificate, so About answers secretsProtectedAtRest: false
    public async Task C15_AC2_GivenTestHostWithoutCertificate_WhenAboutRead_ThenKeyRingEncryptedFalse()
    {
        var o = await R2.OrgAsync(fx, "r2-c15-about");
        var tech = await fx.TechAsync(o);
        var about = await R2.OkJsonAsync(await tech.GetAsync("/api/v1/about"));
        Assert.True(about.ContainsKey("secretsProtectedAtRest"), "About carries secretsProtectedAtRest");
        Assert.False((bool)about["secretsProtectedAtRest"]!);
    }

    [Fact] // C-15 AC3: a plaintext ring is re-protected with the certificate (backup first, outside the key folder); the payload still opens; a second run finds nothing to do
    public void C15_AC3_GivenPlaintextRing_WhenReprotected_ThenBackupOutsideKeysEncryptedAndPayloadStillOpens()
    {
        var keys = NewDir("keys-ac3");
        var backup = NewDir("backup-ac3");
        string sealedText;
        var (sp0, _) = Provider(keys, null);
        using (sp0) sealedText = sp0.GetRequiredService<IDataProtectionProvider>().CreateProtector("qa.c15").Protect("payload-ac3");
        var originals = KeyFiles(keys);
        Assert.NotEmpty(originals);
        Assert.All(originals, f => Assert.True(HasPlaintextMasterKey(f), "control: the ring starts in plaintext"));
        var originalBytes = originals.ToDictionary(f => Path.GetFileName(f), f => File.ReadAllBytes(f));

        var (cert, pfx, pw) = NewCertificate();
        using (cert)
        {
            var run = ReprotectMethod();
            var result = Invoke(run, keys, cert, backup)!;
            var (reprotected, already) = ((int, int))result;
            Assert.Equal(originals.Length, reprotected);
            Assert.Equal(0, already);

            // the backup holds the original files, outside the key folder; the key folder has no subfolder and no plaintext key
            var backedUp = Directory.GetFiles(backup, "key-*.xml", SearchOption.AllDirectories);
            Assert.Equal(originals.Length, backedUp.Length);
            Assert.All(backedUp, f => Assert.Equal(originalBytes[Path.GetFileName(f)!], File.ReadAllBytes(f)));
            Assert.Empty(Directory.GetDirectories(keys));
            Assert.All(KeyFiles(keys), f =>
            {
                Assert.True(HasEncryptedSecret(f), $"{Path.GetFileName(f)} holds encryptedSecret");
                Assert.False(HasPlaintextMasterKey(f), $"{Path.GetFileName(f)} holds no plaintext masterKey");
            });

            var (sp1, status) = Provider(keys, Config(pfx, pw));
            using (sp1)
            {
                Assert.True(status!.Encrypted);
                Assert.Equal("payload-ac3", sp1.GetRequiredService<IDataProtectionProvider>().CreateProtector("qa.c15").Unprotect(sealedText));
            }

            var again = ((int, int))Invoke(run, keys, cert, NewDir("backup-ac3-again"))!;
            Assert.Equal((0, originals.Length), again);
        }
    }

    [Fact] // C-15 AC3: a certificate without its private key is refused and nothing changes (no backup, files as they were)
    public void C15_AC3_GivenCertificateWithoutPrivateKey_WhenReprotecting_ThenThrowsAndFilesUnchanged()
    {
        var keys = NewDir("keys-ac3-nokey");
        var backup = NewDir("backup-ac3-nokey");
        var (sp0, _) = Provider(keys, null);
        using (sp0) sp0.GetRequiredService<IDataProtectionProvider>().CreateProtector("qa.c15").Protect("payload");
        var before = KeyFiles(keys).ToDictionary(f => Path.GetFileName(f), f => File.ReadAllBytes(f));

        var (cert, _, _) = NewCertificate();
        using (cert)
        using (var publicOnly = X509CertificateLoader.LoadCertificate(cert.Export(X509ContentType.Cert)))
        {
            Assert.False(publicOnly.HasPrivateKey);
            var run = ReprotectMethod();
            Assert.ThrowsAny<Exception>(() => Invoke(run, keys, publicOnly, backup));
        }

        Assert.Equal(before.Keys.Order(), KeyFiles(keys).Select(f => Path.GetFileName(f)).Order());
        Assert.All(KeyFiles(keys), f => Assert.Equal(before[Path.GetFileName(f)!], File.ReadAllBytes(f)));
        Assert.Empty(Directory.GetFileSystemEntries(backup));
        Assert.Empty(Directory.GetDirectories(keys));
    }

    [Fact] // C-15 AC3 (correction 2026-11-01): a backup folder inside the key folder is refused (it would land in keys.tar as plaintext); nothing changes
    public void C15_AC3_GivenBackupDirectoryInsideKeyDirectory_WhenReprotecting_ThenThrowsAndNothingChanges()
    {
        var keys = NewDir("keys-ac3-inside");
        var (sp0, _) = Provider(keys, null);
        using (sp0) sp0.GetRequiredService<IDataProtectionProvider>().CreateProtector("qa.c15").Protect("payload");
        var before = KeyFiles(keys).ToDictionary(f => Path.GetFileName(f), f => File.ReadAllBytes(f));
        var inside = Path.Combine(keys, "backup-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ", System.Globalization.CultureInfo.InvariantCulture));

        var (cert, _, _) = NewCertificate();
        using (cert)
        {
            var run = ReprotectMethod();
            Assert.ThrowsAny<Exception>(() => Invoke(run, keys, cert, inside));
            Assert.ThrowsAny<Exception>(() => Invoke(run, keys, cert, keys)); // the key folder itself
        }

        Assert.Empty(Directory.GetDirectories(keys));
        Assert.Equal(before.Keys.Order(), KeyFiles(keys).Select(f => Path.GetFileName(f)).Order());
        Assert.All(KeyFiles(keys), f =>
        {
            Assert.Equal(before[Path.GetFileName(f)!], File.ReadAllBytes(f));
            Assert.True(HasPlaintextMasterKey(f), "unchanged: still the original plaintext key");
        });
    }
}
