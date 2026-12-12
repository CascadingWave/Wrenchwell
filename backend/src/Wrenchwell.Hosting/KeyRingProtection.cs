using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// C-15 (D7): encrypts the Data Protection key ring at rest with a certificate the licensee supplies (a PFX file and a
/// file holding its password, both mounted as secrets). Unset means the ring stays as it was with a loud warning (the
/// licensee upgrade path); set but unusable means the host refuses to start. DPAPI is not used: the shipped target is
/// Linux containers.
/// </summary>
public static class KeyRingProtection
{
    public const string CertificateFileKey = "DataProtection:CertificateFile";
    public const string CertificatePasswordFileKey = "DataProtection:CertificatePasswordFile";

    public static KeyRingProtectionStatus Apply(IDataProtectionBuilder builder, IConfiguration cfg)
    {
        var certFile = cfg[CertificateFileKey];
        var pwFile = cfg[CertificatePasswordFileKey];
        if (string.IsNullOrWhiteSpace(certFile))
        {
            return new KeyRingProtectionStatus(false,
                $"Key ring not encrypted: set {CertificateFileKey} (WW_DataProtection__CertificateFile) and {CertificatePasswordFileKey} (WW_DataProtection__CertificatePasswordFile) to protect the keys at rest.",
                null);
        }

        var cert = Load(certFile, pwFile, out var problem);
        if (cert is null) return new KeyRingProtectionStatus(false, null, problem);
        builder.ProtectKeysWithCertificate(cert);
        builder.UnprotectKeysWithAnyCertificate(cert);
        var warning = cert.NotAfter.ToUniversalTime() < DateTime.UtcNow
            ? $"The key ring certificate expired on {cert.NotAfter.ToUniversalTime():yyyy-MM-dd}; keys stay readable, but replace it (docs/runbooks/key-rotation.md)."
            : null;
        return new KeyRingProtectionStatus(true, warning, null);
    }

    /// <summary>Loads the PFX with the password from its file. Never puts the password in the problem text.</summary>
    public static X509Certificate2? Load(string certFile, string? passwordFile, out string? problem)
    {
        problem = null;
        if (!File.Exists(certFile))
        {
            problem = $"{CertificateFileKey}: the certificate file does not exist.";
            return null;
        }

        if (string.IsNullOrWhiteSpace(passwordFile) || !File.Exists(passwordFile))
        {
            problem = $"{CertificatePasswordFileKey}: the certificate password file is not set or does not exist.";
            return null;
        }

        try
        {
            var password = File.ReadAllText(passwordFile).Trim();
            var cert = X509CertificateLoader.LoadPkcs12FromFile(certFile, password);
            if (!cert.HasPrivateKey)
            {
                problem = $"{CertificateFileKey}: the certificate has no private key.";
                return null;
            }

            return cert;
        }
        catch (CryptographicException)
        {
            problem = $"{CertificateFileKey}: the certificate cannot be opened with the password in {CertificatePasswordFileKey}.";
            return null;
        }
    }
}

/// <summary>Logs the key ring warning once when a host starts (API, Worker).</summary>
public sealed class KeyRingProtectionWarning(KeyRingProtectionStatus status, ILogger<KeyRingProtectionWarning> log) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (status.Warning is { } w) log.LogWarning("{KeyRingWarning}", w);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// C-15 AC3: re-protects key files written before a certificate was configured. Each key-*.xml whose descriptor holds
/// a plaintext masterKey is copied to the backup folder (outside the key folder, so no plaintext copy reaches keys.tar)
/// and then rewritten with the masterKey encrypted to the certificate, the same form the framework writes for new keys.
/// Keys are not revoked, so data protected earlier still opens.
/// </summary>
public static class KeyRingReprotect
{
    public static (int Reprotected, int AlreadyProtected) Run(string keyDirectory, X509Certificate2 certificate, string backupDirectory)
    {
        if (!certificate.HasPrivateKey) throw new InvalidOperationException("The certificate has no private key; nothing was changed.");
        var keys = Path.GetFullPath(keyDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var backup = Path.GetFullPath(backupDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (backup.StartsWith(keys, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The backup folder must be outside the key folder (a copy inside it would be archived in plaintext); nothing was changed.");
        }

        var files = Directory.GetFiles(keys, "key-*.xml", SearchOption.TopDirectoryOnly);
        var plain = files.Where(f => PlaintextMasterKey(XDocument.Load(f)) is not null).ToList();
        if (plain.Count == 0) return (0, files.Length);
        // every file to change must carry the framework's requiresEncryption marker; checked before anything is written
        var unknown = plain.FirstOrDefault(f => !PlaintextMasterKey(XDocument.Load(f))!.Attributes().Any(x => x.Name.LocalName == "requiresEncryption"));
        if (unknown is not null) throw new InvalidOperationException($"{Path.GetFileName(unknown)} is not a key file this tool knows; nothing was changed.");

        Directory.CreateDirectory(backup);
        foreach (var f in plain) File.Copy(f, Path.Combine(backup, Path.GetFileName(f)), overwrite: false);

        var encryptor = new CertificateXmlEncryptor(certificate, NullLoggerFactory.Instance);
        foreach (var f in plain)
        {
            var doc = XDocument.Load(f);
            var masterKey = PlaintextMasterKey(doc)!;
            // the framework's own namespace, read from the key file (the masterKey carries its requiresEncryption marker)
            var dp = masterKey.Attributes().FirstOrDefault(a => a.Name.LocalName == "requiresEncryption")?.Name.Namespace
                ?? throw new InvalidOperationException($"{Path.GetFileName(f)} is not a key file this tool knows.");
            var info = encryptor.Encrypt(new XElement(masterKey));
            masterKey.ReplaceWith(new XElement(dp + "encryptedSecret", new XAttribute("decryptorType", info.DecryptorType.AssemblyQualifiedName!), info.EncryptedElement));
            var tmp = f + ".tmp";
            doc.Save(tmp);
            File.Move(tmp, f, overwrite: true);
        }

        return (plain.Count, files.Length - plain.Count);
    }

    private static XElement? PlaintextMasterKey(XDocument doc) =>
        doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "masterKey" && !e.Ancestors().Any(a => a.Name.LocalName == "encryptedSecret"));
}
