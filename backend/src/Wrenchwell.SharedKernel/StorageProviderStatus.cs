namespace Wrenchwell.SharedKernel;

/// <summary>
/// Run 18 R2 (E1b, F1967): the active file and backup storage provider of this installation (Local, AzureBlob or S3), shown on /about.
/// Never an account name, container, bucket, endpoint or key.
/// </summary>
public sealed record StorageProviderStatus(string Provider);
