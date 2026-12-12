using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 2 Round A structural checks. C-14 AC4: the credential rate limit settings are documented in deploy/env.example and
/// the authentication document no longer says there is no request rate limiter. C-15 AC4: the backup's keys archive reads
/// only the key folder (never the certificate or the secrets folder), the restore runbook restores the certificate first,
/// and the host applies the key ring protection.
/// </summary>
public sealed class Run2RoundATests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([RepoRoot, .. parts]));

    [Fact] // C-14 AC4: deploy/env.example names both credential rate limit settings
    public void C14_AC4_GivenEnvExample_WhenRead_ThenCredentialRateLimitSettingsListed()
    {
        var env = Read("deploy", "env.example");
        Assert.Contains("WW_Web__AuthRequestsPerWindow", env, StringComparison.Ordinal);
        Assert.Contains("WW_Web__AuthWindowSeconds", env, StringComparison.Ordinal);
    }

    [Fact] // C-14 AC4: the authentication document describes the credential limit and no longer says there is none
    public void C14_AC4_GivenAuthenticationDoc_WhenRead_ThenNoClaimOfNoRateLimiterAndSettingNamed()
    {
        var doc = Read("docs", "security", "authentication-and-mfa.md");
        Assert.DoesNotContain("no general request rate limiter", Regex.Replace(doc, @"\s+", " "), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("AuthRequestsPerWindow", doc, StringComparison.Ordinal);
    }

    [Fact] // C-15 AC4: the backup's keys archive step reads only the key folder: no certificate setting, no secrets folder
    public void C15_AC4_GivenBackupScript_WhenKeysArchived_ThenOnlyTheKeyFolderIsRead()
    {
        var script = Read("scripts", "ops", "backup.sh");
        var start = script.IndexOf("Data Protection keys folder", StringComparison.Ordinal);
        Assert.True(start >= 0, "control: the keys step is found");
        var end = script.IndexOf("missing_files", start, StringComparison.Ordinal);
        Assert.True(end > start, "control: the end of the keys step is found");
        var keysStep = script[start..end];
        Assert.Contains("archive_out keys", keysStep, StringComparison.Ordinal);
        foreach (var forbidden in new[] { "CertificateFile", "CertificatePasswordFile", "WW_SECRETS_DIR", ".pfx" })
        {
            Assert.DoesNotContain(forbidden, keysStep, StringComparison.OrdinalIgnoreCase);
        }

        // the host-mode folder of "keys" is the key path setting only
        var common = Read("scripts", "ops", "lib", "common.sh");
        var keysLine = Assert.Single(common.Split('\n'), l => l.TrimStart().StartsWith("keys)", StringComparison.Ordinal));
        Assert.Contains("WW_DataProtection__KeyPath", keysLine, StringComparison.Ordinal);
        Assert.DoesNotContain("Certificate", keysLine, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // C-15 AC4: the restore runbook covers the certificate and restores it first
    public void C15_AC4_GivenRestoreRunbook_WhenRead_ThenCertificateRestoredFirst()
    {
        var doc = Regex.Replace(Read("docs", "runbooks", "restore.md"), @"\s+", " ");
        Assert.Contains("certificate", doc, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(new Regex("restore the certificate", RegexOptions.IgnoreCase), doc);
        Assert.Matches(new Regex(@"restore the certificate[^.]*\bfirst\b|\bfirst\b[^.]*restore the certificate", RegexOptions.IgnoreCase), doc);
    }

    [Fact] // C-15 AC4: the host applies the key ring protection when it registers Data Protection
    public void C15_AC4_GivenHostRegistration_WhenRead_ThenKeyRingProtectionApplied()
    {
        var src = Read("backend", "src", "Wrenchwell.Hosting", "WrenchwellServices.cs");
        Assert.Contains("KeyRingProtection.Apply", src, StringComparison.Ordinal);
    }
}
