using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Files;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit;

/// <summary>
/// Run 18 R2 FX18-13 (C1, F1963) and FX18-18 (C6, F1967): the composition root chooses the store from Storage:Provider. Local keeps
/// LocalFileStore and needs Files:Root; AzureBlob and S3 need their own settings and NOT Files:Root; IBackupObjectStore is registered only
/// for AzureBlob and S3; StorageProviderStatus carries the provider name. Nothing here opens a connection: AddWrenchwell only registers,
/// and the provider clients are built without a network call (FAKE settings, files in a temp folder, deleted after).
/// QA, red first: AddWrenchwell still requires Files:Root unconditionally and registers LocalFileStore whatever the provider.
/// </summary>
public sealed class Run18RoundR2HostingUnitTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ww-r18r2-host-" + Guid.NewGuid().ToString("N"));

    public Run18RoundR2HostingUnitTests()
    {
        Directory.CreateDirectory(_folder);
        Directory.CreateDirectory(Path.Combine(_folder, "keys"));
        Directory.CreateDirectory(Path.Combine(_folder, "files"));
        File.WriteAllText(Path.Combine(_folder, "app.pw"), "FAKE-db-password-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(Path.Combine(_folder, "s3.id"), "FAKEKEYID");
        File.WriteAllText(Path.Combine(_folder, "s3.secret"), "FAKESECRET");
        File.WriteAllText(Path.Combine(_folder, "azure.conn"),
            $"DefaultEndpointsProtocol=http;AccountName=fakeaccount;AccountKey={Convert.ToBase64String("FAKE-KEY-FOR-TESTS-ONLY"u8.ToArray())};BlobEndpoint=http://127.0.0.1:10000/fakeaccount;");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // a Data Protection file handle may linger; the temp folder is synthetic
        }
    }

    private Dictionary<string, string?> Base(bool withFilesRoot) => new()
    {
        ["Db:Name"] = "wrenchwell_20261208_run18_test_unit_never_opened",
        ["Db:AppPasswordFile"] = Path.Combine(_folder, "app.pw"),
        ["DataProtection:KeyPath"] = Path.Combine(_folder, "keys"),
        ["Files:Root"] = withFilesRoot ? Path.Combine(_folder, "files") : null,
    };

    private Dictionary<string, string?> S3Settings(bool withFilesRoot = false)
    {
        var d = Base(withFilesRoot);
        d["Storage:Provider"] = "S3";
        d["Storage:S3:Bucket"] = "fake-files";
        d["Storage:S3:BackupBucket"] = "fake-backups";
        d["Storage:S3:Region"] = "us-east-1";
        d["Storage:S3:ServiceUrl"] = "http://127.0.0.1:9";
        d["Storage:S3:ForcePathStyle"] = "true";
        d["Storage:S3:AccessKeyIdFile"] = Path.Combine(_folder, "s3.id");
        d["Storage:S3:SecretAccessKeyFile"] = Path.Combine(_folder, "s3.secret");
        return d;
    }

    private Dictionary<string, string?> AzureSettings(bool withFilesRoot = false)
    {
        var d = Base(withFilesRoot);
        d["Storage:Provider"] = "AzureBlob";
        d["Storage:AzureBlob:Container"] = "files";
        d["Storage:AzureBlob:BackupContainer"] = "backups";
        d["Storage:AzureBlob:ConnectionStringFile"] = Path.Combine(_folder, "azure.conn");
        return d;
    }

    private static (List<string> Problems, ServiceCollection Services) Add(Dictionary<string, string?> settings)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(settings.Where(kv => kv.Value is not null)).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        return (services.AddWrenchwell(cfg, "wrenchwell-unit-r18r2"), services);
    }

    [Fact] // FX18-13 AC4 (control, green today): Local without Files:Root still names Files:Root
    public void FX18_13_AC4_GivenLocalWithoutFilesRoot_WhenAdded_ThenFilesRootNamed()
    {
        var (problems, _) = Add(Base(withFilesRoot: false));
        Assert.Contains(problems, p => p.Contains("Files:Root", StringComparison.Ordinal));
    }

    [Fact] // FX18-13 AC4: Local with Files:Root registers LocalFileStore, StorageProviderStatus "Local" and no IBackupObjectStore
    public void FX18_13_AC4_GivenLocal_WhenResolved_ThenLocalFileStoreAndNoBackupStore()
    {
        var (problems, services) = Add(Base(withFilesRoot: true));
        Assert.Empty(problems);
        using var sp = services.BuildServiceProvider();
        Assert.IsType<LocalFileStore>(sp.GetRequiredService<IFileStore>());
        Assert.Null(sp.GetService<IBackupObjectStore>());
        Assert.Equal("Local", sp.GetRequiredService<StorageProviderStatus>().Provider);
    }

    [Theory] // FX18-13 AC4: AzureBlob or S3 complete and WITHOUT Files:Root adds with no problem (Files:Root is required only for Local)
    [InlineData("S3")]
    [InlineData("AzureBlob")]
    public void FX18_13_AC4_GivenCloudProviderWithoutFilesRoot_WhenAdded_ThenNoProblem(string provider)
    {
        var (problems, _) = Add(provider == "S3" ? S3Settings() : AzureSettings());
        Assert.True(problems.Count == 0, "problems: " + string.Join(" | ", problems));
    }

    [Fact] // FX18-14/15 AC7: S3 selected: IFileStore and IBackupObjectStore are the S3 provider, StorageProviderStatus "S3"
    public void FX18_15_AC7_GivenS3Selected_WhenResolved_ThenS3FileStoreForFilesAndBackups()
    {
        var (problems, services) = Add(S3Settings());
        Assert.True(problems.Count == 0, "problems: " + string.Join(" | ", problems));
        using var sp = services.BuildServiceProvider();
        Assert.IsType<S3FileStore>(sp.GetRequiredService<IFileStore>());
        Assert.IsType<S3FileStore>(sp.GetRequiredService<IBackupObjectStore>());
        Assert.Equal("S3", sp.GetRequiredService<StorageProviderStatus>().Provider);
    }

    [Fact] // FX18-14 AC7: AzureBlob selected: IFileStore and IBackupObjectStore are the Azure Blob provider, StorageProviderStatus "AzureBlob"
    public void FX18_14_AC7_GivenAzureBlobSelected_WhenResolved_ThenAzureBlobFileStoreForFilesAndBackups()
    {
        var (problems, services) = Add(AzureSettings());
        Assert.True(problems.Count == 0, "problems: " + string.Join(" | ", problems));
        using var sp = services.BuildServiceProvider();
        Assert.IsType<AzureBlobFileStore>(sp.GetRequiredService<IFileStore>());
        Assert.IsType<AzureBlobFileStore>(sp.GetRequiredService<IBackupObjectStore>());
        Assert.Equal("AzureBlob", sp.GetRequiredService<StorageProviderStatus>().Provider);
    }

    [Fact] // FX18-13 AC3 at start-up: an unknown provider and an incomplete cloud setting are named by AddWrenchwell (startup validation by name only)
    public void FX18_13_AC3_GivenBadStorageSettings_WhenAdded_ThenNamed()
    {
        var ftp = Base(withFilesRoot: true);
        ftp["Storage:Provider"] = "Ftp";
        Assert.Contains(Add(ftp).Problems, p => p.Contains("Storage:Provider", StringComparison.Ordinal));
        var azure = AzureSettings();
        azure["Storage:AzureBlob:Container"] = null;
        var problems = Add(azure).Problems;
        Assert.Contains(problems, p => p.Contains("Storage:AzureBlob:Container", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains("FAKE", StringComparison.Ordinal) || p.Contains(_folder, StringComparison.OrdinalIgnoreCase));
    }
}
