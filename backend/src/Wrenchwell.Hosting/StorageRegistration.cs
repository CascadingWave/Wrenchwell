using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Azure.Identity;
using Azure.Storage.Blobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Files;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 18 R2 (E1b, F1963, RS storage keys): chooses the file store from Storage:Provider. Local (default) is the unchanged LocalFileStore
/// on Files:Root; AzureBlob and S3 are the object-store providers, which also serve the backup container (IBackupObjectStore). Credentials:
/// Azure managed identity unless a connection-string FILE is set; S3 the default credential chain (for example the ECS task role) unless
/// both key FILES are set. Secret file contents are read once here and never logged or shown (not in /about, not in the diagnostic bundle).
/// The clients connect lazily: nothing is called at start-up, and the cloud endpoint is reached only when the provider is selected.
/// </summary>
public static class StorageRegistration
{
    public static void AddWrenchwellStorage(this IServiceCollection services, IConfiguration cfg)
    {
        var options = Options(cfg);
        var provider = StorageProviders.Normalize(options.Provider) ?? StorageProviders.Local;
        services.Configure<FileStoreOptions>(cfg.GetSection(FileStoreOptions.Section));
        services.AddSingleton(new StorageProviderStatus(provider));
        switch (provider)
        {
            case StorageProviders.AzureBlob:
                services.AddSingleton(_ => CreateAzure(options.AzureBlob));
                services.AddSingleton<IFileStore>(sp => sp.GetRequiredService<AzureBlobFileStore>());
                services.AddSingleton<IBackupObjectStore>(sp => sp.GetRequiredService<AzureBlobFileStore>());
                break;
            case StorageProviders.S3:
                services.AddSingleton(_ => CreateS3(options.S3));
                services.AddSingleton<IFileStore>(sp => sp.GetRequiredService<S3FileStore>());
                services.AddSingleton<IBackupObjectStore>(sp => sp.GetRequiredService<S3FileStore>());
                break;
            default:
                services.AddSingleton<IFileStore, LocalFileStore>();
                break;
        }
    }

    private static StorageOptions Options(IConfiguration cfg) => cfg.GetSection(StorageOptions.Section).Get<StorageOptions>() ?? new StorageOptions();

    public static AzureBlobFileStore CreateAzure(AzureBlobStorageOptions o)
    {
        BlobServiceClient service;
        if (!string.IsNullOrWhiteSpace(o.ConnectionStringFile))
        {
            service = new BlobServiceClient(DatabaseOptions.ReadSecretFile(o.ConnectionStringFile));
        }
        else
        {
            var id = string.IsNullOrWhiteSpace(o.ManagedIdentityClientId) ? ManagedIdentityId.SystemAssigned : ManagedIdentityId.FromUserAssignedClientId(o.ManagedIdentityClientId.Trim());
            service = new BlobServiceClient(new Uri(o.ServiceUri!), new ManagedIdentityCredential(id));
        }

        var backups = string.IsNullOrWhiteSpace(o.BackupContainer) ? null : service.GetBlobContainerClient(o.BackupContainer.Trim());
        return new AzureBlobFileStore(service.GetBlobContainerClient(o.Container!.Trim()), backups);
    }

    public static S3FileStore CreateS3(S3StorageOptions o)
    {
        var config = new AmazonS3Config { ForcePathStyle = o.ForcePathStyle };
        if (!string.IsNullOrWhiteSpace(o.ServiceUrl))
        {
            config.ServiceURL = o.ServiceUrl.Trim();
            if (!string.IsNullOrWhiteSpace(o.Region)) config.AuthenticationRegion = o.Region.Trim();
        }
        else
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(o.Region!.Trim());
        }

        var client = !string.IsNullOrWhiteSpace(o.AccessKeyIdFile)
            ? new AmazonS3Client(new BasicAWSCredentials(DatabaseOptions.ReadSecretFile(o.AccessKeyIdFile), DatabaseOptions.ReadSecretFile(o.SecretAccessKeyFile!)), config)
            : new AmazonS3Client(config);
        return new S3FileStore(client, o.Bucket!.Trim(), string.IsNullOrWhiteSpace(o.BackupBucket) ? null : o.BackupBucket.Trim());
    }
}
