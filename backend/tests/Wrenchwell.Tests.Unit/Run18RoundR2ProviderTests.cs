using System.Text;
using Wrenchwell.Modules.Files;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Tests.Integration.Run18;

namespace Wrenchwell.Tests.Unit;

/// <summary>
/// Run 18 R2 FX18-14 (C2, Azure Blob) and FX18-15 (C3, S3-compatible, custom endpoint): the provider stores driven through the REAL SDK
/// clients against the in-process FAKE endpoints (F1964; no network, FAKE credentials). Each test is a theory over both providers.
/// QA, red first: AzureBlobFileStore and S3FileStore are stubs that throw NotImplementedException.
/// The contract: Put is create-only (the conditional header If-None-Match: * on every put; a second put of a key throws and the first
/// bytes stay), Get answers null when missing, Exists, Delete answers whether something was removed (S3 answers 204 either way, so the
/// provider decides by a HEAD first), an invalid key is refused BEFORE any request, backups go to the separate backup container or
/// bucket and are write-once (InvalidOperationException), and listing is by prefix in ordinal order across pages.
/// </summary>
public sealed class Run18RoundR2ProviderTests
{
    private static readonly Guid Org = Guid.Parse("0193a7c2-3333-7000-8000-000000000001");

    private static string NewKey() => $"{Org}/2026/12/{Guid.NewGuid()}";

    private static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);

    private static (FakeObjectEndpoint Fake, IFileStore Files, IBackupObjectStore Backups) Make(string provider)
    {
        var fake = FakeCloud.Endpoint(provider);
        var store = FakeCloud.Store(fake);
        return (fake, (IFileStore)store, (IBackupObjectStore)store);
    }

    private static void NoSecretInAnyUrl(FakeObjectEndpoint fake) =>
        Assert.DoesNotContain(fake.Requests, r => FakeCloud.Secrets.Any(s => r.PathAndQuery.Contains(s, StringComparison.Ordinal)));

    private static void EveryPutConditional(FakeObjectEndpoint fake)
    {
        Assert.NotEmpty(fake.ObjectPuts);
        Assert.All(fake.ObjectPuts, r => Assert.True(r.Header("If-None-Match") == "*", $"{r.Method} {r.PathAndQuery} carries If-None-Match: * (got '{r.Header("If-None-Match")}')"));
    }

    private static async Task<byte[]> ReadAllAsync(Stream s)
    {
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms);
        return ms.ToArray();
    }

    // ============================================================================ files

    [Theory] // FX18-14/15 AC1: put then get returns the same bytes; the object sits in the FILES container or bucket under the key itself
    [InlineData(StorageProviders.AzureBlob)]
    [InlineData(StorageProviders.S3)]
    public async Task FX18_14_15_AC1_GivenPut_WhenGet_ThenSameBytes(string provider)
    {
        var (fake, files, _) = Make(provider);
        var key = NewKey();
        var data = Bytes("first content " + provider);
        await files.PutAsync(key, data);
        Assert.Equal(data, await files.GetAsync(key));
        Assert.Equal(data, fake.Read(fake.FilesBucket, key));
        Assert.Empty(fake.Keys(fake.BackupBucket));
        EveryPutConditional(fake);
        NoSecretInAnyUrl(fake);
    }

    [Theory] // FX18-14/15 AC2: a second put of the same key throws (never overwrites) and the stored bytes are still the first; both puts were conditional
    [InlineData(StorageProviders.AzureBlob)]
    [InlineData(StorageProviders.S3)]
    public async Task FX18_14_15_AC2_GivenExistingKey_WhenPutAgain_ThenThrowsAndFirstBytesStay(string provider)
    {
        var (fake, files, _) = Make(provider);
        var key = NewKey();
        await files.PutAsync(key, Bytes("original"));
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => files.PutAsync(key, Bytes("overwrite attempt")));
        Assert.IsNotType<NotImplementedException>(ex);
        Assert.Equal(Bytes("original"), fake.Read(fake.FilesBucket, key));
        Assert.Equal(Bytes("original"), await files.GetAsync(key));
        Assert.Equal(2, fake.ObjectPuts.Count);
        EveryPutConditional(fake);
        NoSecretInAnyUrl(fake);
    }

    [Theory] // FX18-14/15 AC3: get of a missing key answers null; exists answers true and false
    [InlineData(StorageProviders.AzureBlob)]
    [InlineData(StorageProviders.S3)]
    public async Task FX18_14_15_AC3_GivenMissingAndPresentKeys_WhenGetAndExists_ThenNullAndTrueFalse(string provider)
    {
        var (_, files, _) = Make(provider);
        var present = NewKey();
        await files.PutAsync(present, Bytes("here"));
        var missing = NewKey();
        Assert.Null(await files.GetAsync(missing));
        Assert.True(await files.ExistsAsync(present));
        Assert.False(await files.ExistsAsync(missing));
    }

    [Theory] // FX18-14/15 AC4: delete of an existing key answers true and the key is gone; delete of a missing key answers false (S3 answers 204 either way)
    [InlineData(StorageProviders.AzureBlob)]
    [InlineData(StorageProviders.S3)]
    public async Task FX18_14_15_AC4_GivenExistingAndMissingKeys_WhenDeleted_ThenTrueThenFalse(string provider)
    {
        var (fake, files, _) = Make(provider);
        var key = NewKey();
        await files.PutAsync(key, Bytes("to clear"));
        Assert.True(await files.DeleteAsync(key));
        Assert.False(await files.ExistsAsync(key));
        Assert.Null(fake.Read(fake.FilesBucket, key));
        Assert.False(await files.DeleteAsync(key));
        Assert.False(await files.DeleteAsync(NewKey()));
    }

    public static TheoryData<string, string> ProvidersAndBadKeys()
    {
        var d = new TheoryData<string, string>();
        foreach (var p in new[] { StorageProviders.AzureBlob, StorageProviders.S3 })
        {
            d.Add(p, "2026/12/0193a7c2-4444-7000-8000-0000000000bb");          // no organization prefix
            d.Add(p, $"{Org}/../0193a7c2-4444-7000-8000-0000000000bb");         // traversal
            d.Add(p, $"{Org}/%2e%2e/x");                    // encoded traversal
        }

        return d;
    }

    [Theory] // FX18-14/15 AC5: an invalid key is refused with ArgumentException on put, get, exists and delete BEFORE any HTTP request
    [MemberData(nameof(ProvidersAndBadKeys))]
    public async Task FX18_14_15_AC5_GivenInvalidKey_WhenAnyOperation_ThenArgumentExceptionAndNoRequest(string provider, string key)
    {
        var (fake, files, _) = Make(provider);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => files.PutAsync(key, Bytes("x")));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => files.GetAsync(key));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => files.ExistsAsync(key));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => files.DeleteAsync(key));
        Assert.Empty(fake.Requests);
    }

    [Theory] // FX18-14/15 AC6: two parallel puts of one key: exactly one succeeds and the stored bytes are the winner's
    [InlineData(StorageProviders.AzureBlob)]
    [InlineData(StorageProviders.S3)]
    public async Task FX18_14_15_AC6_GivenTwoParallelPutsOfOneKey_WhenRun_ThenExactlyOneSucceeds(string provider)
    {
        var (fake, files, _) = Make(provider);
        var key = NewKey();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<string?> PutAsync(string text)
        {
            await gate.Task;
            try
            {
                await files.PutAsync(key, Bytes(text));
                return text;
            }
            catch (NotImplementedException)
            {
                throw;
            }
            catch (Exception)
            {
                return null;
            }
        }

        var a = Task.Run(() => PutAsync("writer A"));
        var b = Task.Run(() => PutAsync("writer B"));
        gate.SetResult();
        var results = await Task.WhenAll(a, b);
        var winner = Assert.Single(results, r => r is not null);
        Assert.Equal(Bytes(winner!), fake.Read(fake.FilesBucket, key));
        EveryPutConditional(fake);
    }

    // ============================================================================ backups

    [Theory] // FX18-16 (provider part): a backup object put then opened gives the same bytes; a missing one opens as null
    [InlineData(StorageProviders.AzureBlob)]
    [InlineData(StorageProviders.S3)]
    public async Task FX18_16_AC1_GivenBackupPut_WhenOpened_ThenSameBytesAndMissingIsNull(string provider)
    {
        var (fake, _, backups) = Make(provider);
        var data = Bytes("pg_dump bytes (synthetic) " + provider);
        await backups.PutBackupAsync("wrenchwell-backup-r2-20261208T000000Z/database.dump", new MemoryStream(data));
        await using (var s = await backups.OpenBackupAsync("wrenchwell-backup-r2-20261208T000000Z/database.dump"))
        {
            Assert.NotNull(s);
            Assert.Equal(data, await ReadAllAsync(s!));
        }

        Assert.Null(await backups.OpenBackupAsync("wrenchwell-backup-r2-20261208T000000Z/missing.dump"));
        NoSecretInAnyUrl(fake);
    }

    [Theory] // FX18-16 (provider part): a backup object is write-once: a second put of the key throws InvalidOperationException and the first bytes stay
    [InlineData(StorageProviders.AzureBlob)]
    [InlineData(StorageProviders.S3)]
    public async Task FX18_16_AC2_GivenExistingBackupKey_WhenPutAgain_ThenInvalidOperationAndFirstBytesStay(string provider)
    {
        var (fake, _, backups) = Make(provider);
        const string Key = "wrenchwell-backup-r2-20261208T000001Z/SHA256SUMS";
        await backups.PutBackupAsync(Key, new MemoryStream(Bytes("first")));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => backups.PutBackupAsync(Key, new MemoryStream(Bytes("second"))));
        Assert.Equal(Bytes("first"), fake.Read(fake.BackupBucket, Key));
        EveryPutConditional(fake);
    }

    [Theory] // FX18-16 (provider part): list by prefix answers only that folder's keys, in ordinal order, across listing pages
    [InlineData(StorageProviders.AzureBlob)]
    [InlineData(StorageProviders.S3)]
    public async Task FX18_16_AC3_GivenSeveralFolders_WhenListedByPrefix_ThenOnlyThatFolderInOrdinalOrderAcrossPages(string provider)
    {
        var (fake, _, backups) = Make(provider);
        fake.PageSize = 2; // forces the provider to follow the continuation (S3 token, Azure marker)
        foreach (var k in new[] { "set-a/files.tar", "set-a-2/SHA256SUMS", "set-a/SHA256SUMS", "set-b/SHA256SUMS", "set-a/database.dump", "set-a/Z.txt" })
        {
            await backups.PutBackupAsync(k, new MemoryStream(Bytes(k)));
        }

        var listed = await backups.ListBackupKeysAsync("set-a/");
        Assert.Equal(["set-a/SHA256SUMS", "set-a/Z.txt", "set-a/database.dump", "set-a/files.tar"], listed);
    }

    [Theory] // FX18-16 (provider part): backup keys go to the BACKUP container or bucket, file keys to the FILES one (recorded request paths)
    [InlineData(StorageProviders.AzureBlob)]
    [InlineData(StorageProviders.S3)]
    public async Task FX18_16_AC4_GivenFileAndBackupPuts_WhenRecorded_ThenEachInItsOwnContainer(string provider)
    {
        var (fake, files, backups) = Make(provider);
        var fileKey = NewKey();
        await files.PutAsync(fileKey, Bytes("file"));
        fake.ClearRequests();
        await backups.PutBackupAsync("wrenchwell-backup-r2-20261208T000002Z/SHA256SUMS", new MemoryStream(Bytes("sums")));
        await backups.OpenBackupAsync("wrenchwell-backup-r2-20261208T000002Z/SHA256SUMS");
        await backups.ListBackupKeysAsync("wrenchwell-backup-r2-20261208T000002Z/");
        Assert.NotEmpty(fake.Requests);
        Assert.All(fake.Requests, r => Assert.True(r.Bucket == fake.BackupBucket, $"backup request {r.Method} {r.PathAndQuery} went to '{r.Bucket}', not the backup container"));
        Assert.Equal([fileKey], fake.Keys(fake.FilesBucket));
        Assert.Equal(["wrenchwell-backup-r2-20261208T000002Z/SHA256SUMS"], fake.Keys(fake.BackupBucket));
    }

    [Theory] // FX18-16 (provider part): an invalid backup key is refused with ArgumentException before any request
    [InlineData(StorageProviders.AzureBlob)]
    [InlineData(StorageProviders.S3)]
    public async Task FX18_16_AC5_GivenInvalidBackupKey_WhenPutOrOpened_ThenArgumentExceptionAndNoRequest(string provider)
    {
        var (fake, _, backups) = Make(provider);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => backups.PutBackupAsync("../escape", new MemoryStream(Bytes("x"))));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => backups.PutBackupAsync("single-segment", new MemoryStream(Bytes("x"))));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => backups.OpenBackupAsync("set/../x"));
        Assert.Empty(fake.Requests);
    }
}
