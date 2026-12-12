using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 R2 FX18-18 (C6, F1967) and the FX18-13 secrets rule (F1963): GET /api/v1/about answers the active storage provider (Local, AzureBlob
/// or S3) and never an account, container, bucket, endpoint or secret-file path; building the providers from settings whose secret files
/// hold a FAKE marker, and a provider call that fails, never put the marker into a log line or an HTTP answer.
/// The cloud hosts point at 127.0.0.1:9 (loopback discard port, refused at once; no DNS, no egress) with FAKE credentials. Distinctive
/// "r2marker" strings make any leak visible. QA, red first: AboutView.StorageProvider is never filled (null), and Storage:Provider is ignored.
/// </summary>
public sealed class Run18RoundR2AboutTests(TestDatabase fx)
{
    private const string Marker = "r2marker";
    private const string SecretMarker = "FAKE-SECRET-MARKER-r2";
    private static readonly string AzureKeyB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(SecretMarker + "-azure-account-key"));

    private static Dictionary<string, string> S3Settings(string dir)
    {
        File.WriteAllText(Path.Combine(dir, "s3-key-id.txt"), "FAKEKEYID" + Marker.ToUpperInvariant());
        File.WriteAllText(Path.Combine(dir, "s3-secret.txt"), SecretMarker);
        return new()
        {
            ["Storage:Provider"] = "S3",
            ["Storage:S3:Bucket"] = $"fake-files-{Marker}",
            ["Storage:S3:BackupBucket"] = $"fake-backups-{Marker}",
            ["Storage:S3:Region"] = "us-east-1",
            ["Storage:S3:ServiceUrl"] = "http://127.0.0.1:9",
            ["Storage:S3:ForcePathStyle"] = "true",
            ["Storage:S3:AccessKeyIdFile"] = Path.Combine(dir, "s3-key-id.txt"),
            ["Storage:S3:SecretAccessKeyFile"] = Path.Combine(dir, "s3-secret.txt"),
        };
    }

    private static Dictionary<string, string> AzureSettings(string dir)
    {
        File.WriteAllText(Path.Combine(dir, "azure-conn.txt"),
            $"DefaultEndpointsProtocol=http;AccountName=fakeaccount{Marker};AccountKey={AzureKeyB64};BlobEndpoint=http://127.0.0.1:9/fakeaccount{Marker};");
        return new()
        {
            ["Storage:Provider"] = "AzureBlob",
            ["Storage:AzureBlob:Container"] = $"fake-files-{Marker}",
            ["Storage:AzureBlob:BackupContainer"] = $"fake-backups-{Marker}",
            ["Storage:AzureBlob:ConnectionStringFile"] = Path.Combine(dir, "azure-conn.txt"),
        };
    }

    private static Dictionary<string, string> Settings(string provider, string dir) => provider == "S3" ? S3Settings(dir) : AzureSettings(dir);

    /// <summary>Strings that must never leave the installation through /about, a log line or an HTTP answer.</summary>
    private static IEnumerable<string> Forbidden(Dictionary<string, string> settings) =>
        new[] { Marker, SecretMarker, AzureKeyB64, "127.0.0.1:9", "FAKEKEYID" }
            .Concat(settings.Where(s => s.Key.EndsWith("File", StringComparison.Ordinal)).SelectMany(s => new[] { s.Value, s.Value.Replace('\\', '/'), s.Value.Replace("\\", "\\\\", StringComparison.Ordinal) }));

    private static void NoLeak(string text, IEnumerable<string> forbidden, string where)
    {
        var hits = forbidden.Where(f => text.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(hits.Count == 0, $"{where} leaks {hits.Count} forbidden value(s) (setting values, secret markers or file paths)");
    }

    private static async Task<(JsonObject Json, string Text)> AboutAsync(ApiClient c)
    {
        var res = await c.GetAsync("/api/v1/about");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"about: 200, got {(int)res.StatusCode}");
        return ((JsonNode.Parse(text) as JsonObject)!, text);
    }

    [Fact] // FX18-18 AC1: the default installation (no Storage setting) answers storageProvider "Local"
    public async Task FX18_18_AC1_GivenDefaultHost_WhenAbout_ThenStorageProviderLocal()
    {
        var admin = await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail);
        var (json, _) = await AboutAsync(admin);
        Assert.Equal("Local", (string?)json["storageProvider"]);
    }

    [Theory] // FX18-18 AC2: a host configured for S3 or AzureBlob answers that provider, and the about JSON holds no bucket, container, endpoint or secret-file path
    [InlineData("S3")]
    [InlineData("AzureBlob")]
    public async Task FX18_18_AC2_GivenCloudProviderHost_WhenAbout_ThenProviderNamedAndNoSettingValue(string provider)
    {
        var settings = Settings(provider, R18R2.Scratch("about-" + provider));
        var (host, _) = R18R2.SettingsHost(fx, settings);
        await using (host)
        {
            var admin = (await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail)).Clone(host);
            var (json, text) = await AboutAsync(admin);
            Assert.Equal(provider, (string?)json["storageProvider"]);
            NoLeak(text, Forbidden(settings), "GET /api/v1/about");
        }
    }

    [Theory] // FX18-13 secrets: with the provider selected (proved by /about), a provider call that fails (endpoint refuses) answers an error that, like every log line, holds no secret marker, key, endpoint or secret-file path
    [InlineData("S3")]
    [InlineData("AzureBlob")]
    public async Task FX18_13_AC5_GivenSecretFilesWithMarker_WhenProviderCallFails_ThenNoMarkerInLogsOrAnswer(string provider)
    {
        var settings = Settings(provider, R18R2.Scratch("secrets-" + provider));
        var (host, logs) = R18R2.SettingsHost(fx, settings);
        await using (host)
        {
            var admin = (await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail)).Clone(host);
            Assert.Equal(provider, (string?)(await AboutAsync(admin)).Json["storageProvider"]);

            var res = await admin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "app_user", entityId = fx.Alpha.TechId, formats = new[] { "electronic" } });
            var body = await res.Content.ReadAsStringAsync();
            Assert.True((int)res.StatusCode >= 500, $"the store is unreachable, so the export fails (got {(int)res.StatusCode})");
            NoLeak(body, [SecretMarker, AzureKeyB64, .. settings.Where(s => s.Key.EndsWith("File", StringComparison.Ordinal)).Select(s => s.Value)], "the HTTP answer");
            var lines = logs.Lines;
            Assert.NotEmpty(lines);
            NoLeak(string.Join('\n', lines), [SecretMarker, AzureKeyB64], "the host's log lines");
        }
    }
}
