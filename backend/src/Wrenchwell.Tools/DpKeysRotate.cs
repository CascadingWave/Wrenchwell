using Microsoft.Extensions.Configuration;
using Wrenchwell.Hosting;

namespace Wrenchwell.Tools;

/// <summary>
/// C-15 AC3: <c>dp-keys-rotate --backup-dir &lt;folder&gt;</c> re-protects key files written before a certificate was
/// configured. Refuses (exit 1, nothing changed) when no certificate is set or it cannot be loaded, or when the backup
/// folder is inside the key folder. Prints counts only, never key material or the password.
/// </summary>
internal static class DpKeysRotate
{
    public static int Run(IConfiguration config, string[] args)
    {
        var keyPath = config["DataProtection:KeyPath"];
        var backup = args.SkipWhile(a => a != "--backup-dir").Skip(1).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(keyPath) || string.IsNullOrWhiteSpace(backup))
        {
            Console.Error.WriteLine("dp-keys-rotate needs WW_DataProtection__KeyPath and --backup-dir <folder outside the key folder>.");
            return 2;
        }

        var certFile = config[KeyRingProtection.CertificateFileKey];
        if (string.IsNullOrWhiteSpace(certFile))
        {
            Console.Error.WriteLine("dp-keys-rotate refused: no certificate is configured (WW_DataProtection__CertificateFile). Nothing was changed.");
            return 1;
        }

        var cert = KeyRingProtection.Load(certFile, config[KeyRingProtection.CertificatePasswordFileKey], out var problem);
        if (cert is null)
        {
            Console.Error.WriteLine($"dp-keys-rotate refused: {problem} Nothing was changed.");
            return 1;
        }

        try
        {
            var (done, already) = KeyRingReprotect.Run(keyPath, cert, backup);
            Console.WriteLine($"dp-keys-rotate ok: {done} key file(s) re-protected, {already} already protected; originals copied to the backup folder (move it to protected storage or delete it after checking the application starts).");
            return 0;
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine("dp-keys-rotate refused: " + ex.Message);
            return 1;
        }
    }
}
