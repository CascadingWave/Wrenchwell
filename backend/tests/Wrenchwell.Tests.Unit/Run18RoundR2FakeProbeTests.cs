using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using Azure;
using Azure.Storage.Blobs.Models;
using Wrenchwell.Tests.Integration.Run18;

namespace Wrenchwell.Tests.Unit;

/// <summary>
/// Run 18 R2 (F1964): self-tests of the QA test doubles (GREEN by design). They drive the REAL SDK clients (Azure.Storage.Blobs, AWSSDK.S3)
/// directly against the in-process fake endpoints, proving the doubles speak enough of each REST surface for the provider tests, and
/// recording the request shapes the SDKs actually send (written to dev_scratch\logs\qa-r2-probe.txt when the run helper's WW_Files__Root
/// points into dev_scratch; nothing secret is written: only method, path and header NAMES plus the conditional and blob-type values).
/// So a red provider test is red because of the product, never because of the double.
/// </summary>
public sealed class Run18RoundR2FakeProbeTests
{
    private static readonly byte[] Hello = Encoding.UTF8.GetBytes("hello from a FAKE object store test");
    private const string Key = "0193a7c2-0000-7000-8000-000000000001/2026/12/0193a7c2-0000-7000-8000-0000000000aa";

    private static void Probe(string title, FakeObjectEndpoint fake, IEnumerable<string> facts)
    {
        var root = Environment.GetEnvironmentVariable("WW_Files__Root");
        if (string.IsNullOrWhiteSpace(root)) return;
        var logs = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root.TrimEnd('/', '\\')))!, "logs");
        if (!Directory.Exists(logs)) return;
        var lines = new List<string> { $"== {title} ({DateTime.UtcNow:O})" };
        lines.AddRange(facts);
        foreach (var r in fake.Requests)
        {
            var interesting = r.Headers.Where(h => h.Key is "If-None-Match" or "x-ms-blob-type" or "x-amz-content-sha256" or "Content-Encoding" or "x-ms-range" or "Range"
                or "x-amz-checksum-crc32" or "x-amz-sdk-checksum-algorithm" or "x-amz-trailer" or "x-amz-decoded-content-length" or "Content-Length" or "x-ms-version")
                .Select(h => $"{h.Key}={h.Value}");
            lines.Add($"{r.Method} {r.PathAndQuery} | headers: {string.Join(",", r.Headers.Keys.Order(StringComparer.OrdinalIgnoreCase))} | {string.Join("; ", interesting)}");
        }

        File.AppendAllLines(Path.Combine(logs, "qa-r2-probe.txt"), lines);
    }

    [Fact] // the Azure SDK against the fake: create-only upload, 409 on the second, download, exists, delete, paged listing
    public async Task Fake_AzureBlob_SpeaksEnoughRestForTheRealSdk()
    {
        var fake = new FakeAzureBlobEndpoint();
        var c = fake.Container(fake.FilesBucket);
        var blob = c.GetBlobClient(Key);
        var create = new BlobUploadOptions { Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All } };
        await blob.UploadAsync(BinaryData.FromBytes(Hello), create);
        var second = await Assert.ThrowsAsync<RequestFailedException>(() => blob.UploadAsync(BinaryData.FromBytes([1, 2, 3]), create));
        Assert.Equal(409, second.Status);
        Assert.Equal("BlobAlreadyExists", second.ErrorCode);
        Assert.Equal(Hello, fake.Read(fake.FilesBucket, Key));
        Assert.Equal(Hello, (await blob.DownloadContentAsync()).Value.Content.ToArray());
        Assert.True((await blob.ExistsAsync()).Value);
        var missing = c.GetBlobClient(Key + "x");
        Assert.False((await missing.ExistsAsync()).Value);
        var notFound = await Assert.ThrowsAsync<RequestFailedException>(() => missing.DownloadContentAsync());
        Assert.Equal(404, notFound.Status);
        Assert.Equal("BlobNotFound", notFound.ErrorCode);
        Assert.True((await blob.DeleteIfExistsAsync()).Value);
        Assert.False((await blob.DeleteIfExistsAsync()).Value);

        fake.PageSize = 2;
        var b = fake.Container(fake.BackupBucket);
        foreach (var n in new[] { "set-b/3", "set-a/2", "set-a/1", "set-a/3" }) await b.GetBlobClient(n).UploadAsync(BinaryData.FromBytes(Hello), create);
        var names = new List<string>();
        await foreach (var item in b.GetBlobsAsync(new GetBlobsOptions { Prefix = "set-a/" })) names.Add(item.Name);
        Assert.Equal(["set-a/1", "set-a/2", "set-a/3"], names);
        Assert.DoesNotContain(fake.Requests, r => FakeCloud.Secrets.Any(s => r.PathAndQuery.Contains(s, StringComparison.Ordinal)));
        Probe("Azure.Storage.Blobs", fake, [$"second create: RequestFailedException Status={second.Status} ErrorCode={second.ErrorCode}", $"missing download: Status={notFound.Status} ErrorCode={notFound.ErrorCode}"]);
    }

    [Fact] // the S3 SDK against the fake: create-only put, 412 on the second, get, head, delete (204 even when missing), paged ListObjectsV2
    public async Task Fake_S3_SpeaksEnoughRestForTheRealSdk()
    {
        var fake = new FakeS3Endpoint();
        using var s3 = fake.Client();
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = fake.FilesBucket, Key = Key, InputStream = new MemoryStream(Hello), IfNoneMatch = "*" });
        Assert.Equal(Hello, fake.Read(fake.FilesBucket, Key));
        var second = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() =>
            s3.PutObjectAsync(new PutObjectRequest { BucketName = fake.FilesBucket, Key = Key, InputStream = new MemoryStream([1, 2, 3]), IfNoneMatch = "*" }));
        Assert.Equal(System.Net.HttpStatusCode.PreconditionFailed, second.StatusCode);
        Assert.Equal(Hello, fake.Read(fake.FilesBucket, Key));
        using (var got = await s3.GetObjectAsync(fake.FilesBucket, Key))
        {
            using var ms = new MemoryStream();
            await got.ResponseStream.CopyToAsync(ms);
            Assert.Equal(Hello, ms.ToArray());
        }

        var meta = await s3.GetObjectMetadataAsync(fake.FilesBucket, Key);
        Assert.Equal(Hello.Length, meta.ContentLength);
        var headMissing = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.GetObjectMetadataAsync(fake.FilesBucket, Key + "x"));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, headMissing.StatusCode);
        var getMissing = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.GetObjectAsync(fake.FilesBucket, Key + "x"));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, getMissing.StatusCode);
        Assert.Equal("NoSuchKey", getMissing.ErrorCode);
        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await s3.DeleteObjectAsync(fake.FilesBucket, Key)).HttpStatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await s3.DeleteObjectAsync(fake.FilesBucket, Key)).HttpStatusCode);
        Assert.Null(fake.Read(fake.FilesBucket, Key));

        fake.PageSize = 2;
        foreach (var n in new[] { "set-b/3", "set-a/2", "set-a/1", "set-a/3" })
            await s3.PutObjectAsync(new PutObjectRequest { BucketName = fake.BackupBucket, Key = n, InputStream = new MemoryStream(Hello), IfNoneMatch = "*" });
        var names = new List<string>();
        string? token = null;
        do
        {
            var page = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = fake.BackupBucket, Prefix = "set-a/", ContinuationToken = token });
            names.AddRange((page.S3Objects ?? []).Select(o => o.Key));
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        }
        while (token is not null);
        Assert.Equal(["set-a/1", "set-a/2", "set-a/3"], names);
        Assert.Equal(Hello, fake.Read(fake.BackupBucket, "set-a/1"));
        Assert.DoesNotContain(fake.Requests, r => FakeCloud.Secrets.Any(s => r.PathAndQuery.Contains(s, StringComparison.Ordinal)));
        Probe("AWSSDK.S3", fake, [
            $"second create: {second.GetType().Name} StatusCode={(int)second.StatusCode} ErrorCode={second.ErrorCode}",
            $"head missing: {headMissing.GetType().Name} StatusCode={(int)headMissing.StatusCode} ErrorCode={headMissing.ErrorCode}",
            $"get missing: {getMissing.GetType().Name} StatusCode={(int)getMissing.StatusCode} ErrorCode={getMissing.ErrorCode}"]);
    }
}
