using System.Net;
using System.Text.RegularExpressions;
using Amazon.S3;
using Amazon.S3.Model;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Wrenchwell.Modules.Files.Contracts;

namespace Wrenchwell.Modules.Files;

/// <summary>Run 18 R2 (E1b, F1963): the names of the storage providers (setting Storage:Provider).</summary>
public static class StorageProviders
{
    public const string Local = "Local";
    public const string AzureBlob = "AzureBlob";
    public const string S3 = "S3";
    public static readonly IReadOnlyList<string> All = [Local, AzureBlob, S3];

    /// <summary>The canonical name of a configured provider (case-insensitive), or null when it is not one of <see cref="All"/>. Empty means Local.</summary>
    public static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? Local : All.FirstOrDefault(p => string.Equals(p, value.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>Run 18 R2 (E1b, F1963): settings section "Storage" (WW_Storage__*). Secrets only from files; never logged.</summary>
public sealed class StorageOptions
{
    public const string Section = "Storage";

    /// <summary>Local (default, the Files:Root volume), AzureBlob or S3.</summary>
    public string Provider { get; set; } = StorageProviders.Local;

    public AzureBlobStorageOptions AzureBlob { get; set; } = new();
    public S3StorageOptions S3 { get; set; } = new();

    /// <summary>The names of missing or invalid settings for the chosen provider (startup validation by name only; values are never echoed).</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        switch (StorageProviders.Normalize(Provider))
        {
            case null:
                problems.Add("Storage:Provider (WW_Storage__Provider: Local, AzureBlob or S3)");
                break;
            case StorageProviders.AzureBlob:
                if (string.IsNullOrWhiteSpace(AzureBlob.Container)) problems.Add("Storage:AzureBlob:Container (WW_Storage__AzureBlob__Container)");
                var hasUri = !string.IsNullOrWhiteSpace(AzureBlob.ServiceUri);
                var hasFile = !string.IsNullOrWhiteSpace(AzureBlob.ConnectionStringFile);
                if (!hasUri && !hasFile)
                {
                    problems.Add("Storage:AzureBlob:ServiceUri or Storage:AzureBlob:ConnectionStringFile (WW_Storage__AzureBlob__ServiceUri / __ConnectionStringFile)");
                }

                // Gate 4 (CSE-C-11): https only (plain http only to a loopback emulator)
                if (hasUri && !IsHttpsOrLoopback(AzureBlob.ServiceUri)) problems.Add("Storage:AzureBlob:ServiceUri (an absolute https address)");
                break;
            case StorageProviders.S3:
                if (string.IsNullOrWhiteSpace(S3.Bucket)) problems.Add("Storage:S3:Bucket (WW_Storage__S3__Bucket)");
                if (string.IsNullOrWhiteSpace(S3.Region) && string.IsNullOrWhiteSpace(S3.ServiceUrl)) problems.Add("Storage:S3:Region or Storage:S3:ServiceUrl (WW_Storage__S3__Region / __ServiceUrl)");
                if (!string.IsNullOrWhiteSpace(S3.ServiceUrl) && !IsHttpUri(S3.ServiceUrl)) problems.Add("Storage:S3:ServiceUrl (an absolute http or https address)");
                if (string.IsNullOrWhiteSpace(S3.AccessKeyIdFile) != string.IsNullOrWhiteSpace(S3.SecretAccessKeyFile))
                {
                    problems.Add("Storage:S3:AccessKeyIdFile and Storage:S3:SecretAccessKeyFile (both or neither)");
                }

                break;
        }

        return problems;
    }

    private static bool IsHttpsOrLoopback(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback));

    private static bool IsHttpUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);
}

public sealed class AzureBlobStorageOptions
{
    /// <summary>The blob service address of the storage account (https, host name ending blob.core.windows.net; used with managed identity).</summary>
    public string? ServiceUri { get; set; }
    public string? Container { get; set; }
    public string? BackupContainer { get; set; }
    /// <summary>A file holding a connection string (instead of managed identity). Never logged.</summary>
    public string? ConnectionStringFile { get; set; }
    /// <summary>Client id of a user-assigned managed identity (empty: the system-assigned identity).</summary>
    public string? ManagedIdentityClientId { get; set; }
}

public sealed class S3StorageOptions
{
    public string? Bucket { get; set; }
    public string? BackupBucket { get; set; }
    public string? Region { get; set; }
    /// <summary>A custom S3-compatible endpoint (empty: AWS S3 in Region).</summary>
    public string? ServiceUrl { get; set; }
    public bool ForcePathStyle { get; set; }
    /// <summary>Files holding an access key id and secret (empty: the default credential chain, for example the ECS task role). Never logged.</summary>
    public string? AccessKeyIdFile { get; set; }
    public string? SecretAccessKeyFile { get; set; }
}

/// <summary>
/// Run 18 R2 (E1b, F1963): the ONE key rule of every provider (it was LocalFileStore.PathOf only): a file key is
/// "{org_id}/..." whose first segment is an organization id (GUID, "D" format) and whose segments hold only letters, digits, dot,
/// dash and underscore, never "." or "..", at most 500 characters (the app.file_object CHECK). A backup key is "{folder}/{file}" with
/// the same segment rule and no organization prefix.
/// </summary>
public static partial class StorageKey
{
    public const int MaxLength = 500;

    public static void Validate(string key)
    {
        if (!IsValid(key)) throw new ArgumentException("A file key is '{org_id}/...' with letter, digit, dot, dash and underscore segments.", nameof(key));
    }

    public static bool IsValid(string key)
    {
        var parts = Parts(key);
        return parts is not null && parts.Length >= 2 && Guid.TryParseExact(parts[0], "D", out _);
    }

    public static void ValidateBackup(string key)
    {
        var parts = Parts(key);
        if (parts is null || parts.Length < 2) throw new ArgumentException("A backup key is '{backup folder}/{file}' with letter, digit, dot, dash and underscore segments.", nameof(key));
    }

    private static string[]? Parts(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > MaxLength) return null;
        var parts = key.Split('/');
        return parts.Any(p => p.Length == 0 || p is "." or ".." || !Segment().IsMatch(p)) ? null : parts;
    }

    [GeneratedRegex("^[A-Za-z0-9._-]+$")]
    internal static partial Regex Segment();
}

/// <summary>
/// Run 18 R2 (E1b C2, F1963): Azure Blob provider. Put is create-only (If-None-Match: *): an existing key is refused like the local
/// CreateNew (IOException) and is never overwritten. Every key passes <see cref="StorageKey"/> before any request. Credentials come from
/// the client (managed identity or a connection string file, built by the host); nothing here logs.
/// </summary>
public sealed class AzureBlobFileStore(BlobContainerClient files, BlobContainerClient? backups) : IFileStore, IBackupObjectStore
{
    public async Task PutAsync(string key, byte[] content, CancellationToken ct = default)
    {
        StorageKey.Validate(key);
        try
        {
            await files.GetBlobClient(key).UploadAsync(BinaryData.FromBytes(content),
                new BlobUploadOptions { Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All } }, ct);
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            throw new IOException("The file key already exists; a stored file is never overwritten.");
        }
    }

    public async Task<byte[]?> GetAsync(string key, CancellationToken ct = default)
    {
        StorageKey.Validate(key);
        try
        {
            return (await files.GetBlobClient(key).DownloadContentAsync(ct)).Value.Content.ToArray();
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    public async Task<bool> ExistsAsync(string key, CancellationToken ct = default)
    {
        StorageKey.Validate(key);
        return (await files.GetBlobClient(key).ExistsAsync(ct)).Value;
    }

    public async Task<bool> DeleteAsync(string key, CancellationToken ct = default)
    {
        StorageKey.Validate(key);
        return (await files.GetBlobClient(key).DeleteIfExistsAsync(cancellationToken: ct)).Value;
    }

    public async Task PutBackupAsync(string key, Stream content, CancellationToken ct = default)
    {
        StorageKey.ValidateBackup(key);
        try
        {
            await Backups.GetBlobClient(key).UploadAsync(content, new BlobUploadOptions { Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All } }, ct);
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            throw new InvalidOperationException("The backup object already exists; backups are write-once.");
        }
    }

    public async Task<Stream?> OpenBackupAsync(string key, CancellationToken ct = default)
    {
        StorageKey.ValidateBackup(key);
        try
        {
            return (await Backups.GetBlobClient(key).DownloadStreamingAsync(cancellationToken: ct)).Value.Content;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<string>> ListBackupKeysAsync(string prefix, CancellationToken ct = default)
    {
        var keys = new List<string>();
        await foreach (var item in Backups.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix, ct)) keys.Add(item.Name);
        keys.Sort(StringComparer.Ordinal);
        return keys;
    }

    private BlobContainerClient Backups => backups ?? throw new InvalidOperationException("Setting Storage:AzureBlob:BackupContainer is required for backups.");
}

/// <summary>
/// Run 18 R2 (E1b C3, F1963): S3-compatible provider (AWS S3 or a custom endpoint). Put is create-only (If-None-Match: *, the S3 conditional
/// write): an existing key is refused (IOException) and never overwritten. Every key passes <see cref="StorageKey"/> before any request.
/// </summary>
public sealed class S3FileStore(IAmazonS3 client, string bucket, string? backupBucket) : IFileStore, IBackupObjectStore
{
    /// <summary>Review fix round 2 (C): a backup object larger than this goes multipart (one PutObject is limited to 5 GB).</summary>
    public long MultipartThresholdBytes { get; init; } = 100L * 1024 * 1024;

    /// <summary>The part size of a multipart backup upload (S3 needs at least 5 MiB for every part but the last).</summary>
    public long MultipartPartBytes { get; init; } = 64L * 1024 * 1024;

    public async Task PutAsync(string key, byte[] content, CancellationToken ct = default)
    {
        StorageKey.Validate(key);
        try
        {
            using var body = new MemoryStream(content, writable: false);
            await client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, InputStream = body, IfNoneMatch = "*", AutoCloseStream = false }, ct);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict)
        {
            throw new IOException("The file key already exists; a stored file is never overwritten.");
        }
    }

    public async Task<byte[]?> GetAsync(string key, CancellationToken ct = default)
    {
        StorageKey.Validate(key);
        try
        {
            using var res = await client.GetObjectAsync(bucket, key, ct);
            using var ms = new MemoryStream();
            await res.ResponseStream.CopyToAsync(ms, ct);
            return ms.ToArray();
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<bool> ExistsAsync(string key, CancellationToken ct = default)
    {
        StorageKey.Validate(key);
        return await HeadAsync(bucket, key, ct);
    }

    public async Task<bool> DeleteAsync(string key, CancellationToken ct = default)
    {
        StorageKey.Validate(key);
        // S3 answers 204 for a missing key too, so the result comes from a HEAD first
        if (!await HeadAsync(bucket, key, ct)) return false;
        await client.DeleteObjectAsync(bucket, key, ct);
        return true;
    }

    public async Task PutBackupAsync(string key, Stream content, CancellationToken ct = default)
    {
        StorageKey.ValidateBackup(key);
        if (!content.CanSeek || content.Length - content.Position > MultipartThresholdBytes)
        {
            await PutBackupMultipartAsync(key, content, ct);
            return;
        }

        try
        {
            await client.PutObjectAsync(new PutObjectRequest { BucketName = Backups, Key = key, InputStream = content, IfNoneMatch = "*", AutoCloseStream = false }, ct);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict)
        {
            throw new InvalidOperationException("The backup object already exists; backups are write-once.");
        }
    }

    /// <summary>
    /// Review fix round 2 (C): a large backup object in parts. The upload is completed with If-None-Match: * (write-once, as a single put);
    /// any failure, a refused completion included, aborts the upload so no parts are left behind.
    /// </summary>
    private async Task PutBackupMultipartAsync(string key, Stream content, CancellationToken ct)
    {
        var started = await client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = Backups, Key = key }, ct);
        var parts = new List<PartETag>();
        try
        {
            var buffer = new byte[MultipartPartBytes];
            for (var number = 1; ; number++)
            {
                var filled = 0;
                int read;
                while (filled < buffer.Length && (read = await content.ReadAsync(buffer.AsMemory(filled, buffer.Length - filled), ct)) > 0) filled += read;
                if (filled == 0 && number > 1) break;
                using var part = new MemoryStream(buffer, 0, filled, writable: false);
                var up = await client.UploadPartAsync(new UploadPartRequest
                {
                    BucketName = Backups, Key = key, UploadId = started.UploadId, PartNumber = number, InputStream = part, PartSize = filled,
                }, ct);
                parts.Add(new PartETag(number, up.ETag));
                if (filled < buffer.Length) break;
            }

            await client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
            {
                BucketName = Backups, Key = key, UploadId = started.UploadId, PartETags = parts, IfNoneMatch = "*",
            }, ct);
        }
        catch (Exception ex)
        {
            try { await client.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = Backups, Key = key, UploadId = started.UploadId }, CancellationToken.None); }
            catch (Exception abortError) when (abortError is AmazonS3Exception or HttpRequestException or IOException) { /* the original error is what is reported */ }

            if (ex is AmazonS3Exception s3 && s3.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict)
            {
                throw new InvalidOperationException("The backup object already exists; backups are write-once.");
            }

            throw;
        }
    }

    public async Task<Stream?> OpenBackupAsync(string key, CancellationToken ct = default)
    {
        StorageKey.ValidateBackup(key);
        try
        {
            // Gate 4 (CSE-C-4): the response stream itself (never the whole object in memory); disposing it disposes the response
            var res = await client.GetObjectAsync(Backups, key, ct);
            return new OwnedStream(res.ResponseStream, res);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<string>> ListBackupKeysAsync(string prefix, CancellationToken ct = default)
    {
        var keys = new List<string>();
        var req = new ListObjectsV2Request { BucketName = Backups, Prefix = prefix };
        ListObjectsV2Response res;
        do
        {
            res = await client.ListObjectsV2Async(req, ct);
            keys.AddRange((res.S3Objects ?? []).Select(o => o.Key));
            req.ContinuationToken = res.NextContinuationToken;
        }
        while (res.IsTruncated == true);
        keys.Sort(StringComparer.Ordinal);
        return keys;
    }

    private string Backups => string.IsNullOrWhiteSpace(backupBucket) ? throw new InvalidOperationException("Setting Storage:S3:BackupBucket is required for backups.") : backupBucket;

    private async Task<bool> HeadAsync(string b, string key, CancellationToken ct)
    {
        try
        {
            await client.GetObjectMetadataAsync(b, key, ct);
            return true;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }
}

/// <summary>A read stream that also disposes the object owning it (an SDK response) when it is disposed.</summary>
internal sealed class OwnedStream(Stream inner, IDisposable owner) : Stream
{
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }
    public override void Flush() => inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
            owner.Dispose();
        }

        base.Dispose(disposing);
    }
}
