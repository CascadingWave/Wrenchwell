using System.Formats.Tar;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Files;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run8;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 Gate 4 orchestrator review, second and last fix round (head 7426c8b9), integration layer. QA, red first; the Developer fixes afterwards.
/// A  MobileQuarantineService: the M295 per-device counter (app.sync_quarantine_rate) is committed BEFORE the envelopes are validated, so a
///    request that is later refused (413 envelope_too_large, or a validation refusal) still counts. Limit: the default 20 per minute (the rule
///    quarantine_intake_per_minute is not set for a fresh organization; same assumption as Run18Gate4OrchFixIntegrationTests.O3). Refused requests
///    over the limit answer 429 rate_limited and never push envelope_count above the limit (read as superuser). Another device is unaffected.
///    NOTE: an invalid envelope (method GET) is refused by ValidationException, which this API answers 422 (the brief said 400); the test accepts
///    400 or 422 for those requests and asserts on the 429 afterwards.
/// C  S3FileStore.PutBackupAsync goes multipart over MultipartThresholdBytes (public init, default 100 MiB) in parts of MultipartPartBytes
///    (default 64 MiB): CreateMultipartUpload, UploadPart, CompleteMultipartUpload with If-None-Match "*", AbortMultipartUpload on any failure.
///    The properties are set by REFLECTION so this file compiles before they exist (red = "not built"). FakeS3Endpoint gained a multipart
///    emulation for this round (DISCLOSED fixture change, Run18RoundR2Fakes.cs).
/// E  StorageMaintenance.ArchiveFilesAsync refuses BEFORE writing or moving the tar when "{tar}.missing.txt" already exists.
/// F  StorageMaintenance.RestoreFilesAsync: a database failure while looking up a key's row is not reported as "(no file row)". Forced cheaply by
///    a service provider whose Db:Port is 1 (nothing listens; the connection is refused at once).
/// Data and credentials are synthetic/FAKE; scratch under dev_scratch\qa\r18r2.
/// </summary>
public sealed class Run18Gate4Orch2IntegrationTests(TestDatabase fx)
{
    private const int PerMinute = 20;

    private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

    // =========================================================================================== A quarantine counter counts refused requests

    private static object Oversized() =>
        R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = new string('x', 260 * 1024) });

    private static object Invalid() =>
        R8.Envelope(Guid.CreateVersion7(), "note", "GET", "/api/v1/work-orders/x/comments", new { body = "R18 orch2 invalid method (synthetic)" });

    private static object Valid() =>
        R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = "R18 orch2 valid (synthetic)" });

    private async Task<(Guid Org, R8.MobileSession S, R8.MobileSession Other)> DevicesAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, key + "a");
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        var u2 = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, key + "b");
        var s2 = await R8.MobileSignInAsync(fx, x.O.Org.Code, u2);
        Assert.False(string.IsNullOrEmpty(s.DeviceSecret) || string.IsNullOrEmpty(s2.DeviceSecret), "both mobile sign-ins issued a device secret");
        Assert.NotEqual(s.DeviceId, s2.DeviceId);
        return (x.Org, s, s2);
    }

    /// <summary>Sends <paramref name="count"/> requests of one envelope each (alternating host 1 / host 2); every one must be refused with one of <paramref name="expected"/>.</summary>
    private async Task SendRefusedAsync(R8.MobileSession s, int count, Func<object> envelope, string what, params int[] expected)
    {
        var answers = new List<string>();
        for (var i = 1; i <= count; i++)
        {
            var host = i % 2 == 1 ? fx.Api : R18.Host2(fx);
            var r = await R18.QuarantineAsync(host, s.DeviceId, s.DeviceSecret!, envelope());
            answers.Add($"{i}:{(int)r.StatusCode}");
        }

        Assert.True(answers.All(a => expected.Any(e => a.EndsWith(":" + e, StringComparison.Ordinal))),
            $"{what}: every request is refused {string.Join(" or ", expected)}: {string.Join(" ", answers)}");
    }

    private Task<long> EnvelopeCountAsync(Guid device) =>
        fx.SuperScalarAsync<long>("SELECT coalesce((SELECT envelope_count::bigint FROM app.sync_quarantine_rate WHERE device_id = @d), -1)", ("d", device));

    [Fact] // A: 20 requests of one oversized envelope each (413 envelope_too_large) count; the device's next VALID request in the minute is 429 rate_limited
    public async Task A_GivenTwentyOversizedEnvelopes_WhenNextValidRequest_Then429RateLimited()
    {
        var (_, s, _) = await DevicesAsync("r18o2a1");
        await SendRefusedAsync(s, PerMinute, Oversized, "20 oversized envelopes", 413);

        var next = await R18.QuarantineAsync(fx.Api, s.DeviceId, s.DeviceSecret!, Valid());
        await WoQa.RefusedAsync(next, HttpStatusCode.TooManyRequests, "rate_limited", "the valid request after 20 refused 413 requests in the minute");
    }

    [Fact] // A: 20 requests of one invalid envelope each (method GET; refused 400/422 by validation) count; the next valid request is 429 rate_limited
    public async Task A_GivenTwentyInvalidEnvelopes_WhenNextValidRequest_Then429RateLimited()
    {
        var (_, s, _) = await DevicesAsync("r18o2a2");
        await SendRefusedAsync(s, PerMinute, Invalid, "20 invalid envelopes", 400, 422);

        var next = await R18.QuarantineAsync(R18.Host2(fx), s.DeviceId, s.DeviceSecret!, Valid());
        await WoQa.RefusedAsync(next, HttpStatusCode.TooManyRequests, "rate_limited", "the valid request after 20 refused invalid requests in the minute");
    }

    [Fact] // A: requests over the limit are refused 429 rate_limited and do not push envelope_count above the limit (superuser read: exactly 20)
    public async Task A_GivenLimitReachedByOversized_WhenMoreRequests_Then429AndCountStaysAtLimit()
    {
        var (_, s, _) = await DevicesAsync("r18o2a3");
        await SendRefusedAsync(s, PerMinute, Oversized, "20 oversized envelopes", 413);
        Assert.True(await EnvelopeCountAsync(s.DeviceId) == PerMinute, $"the 20 refused requests are counted: envelope_count = {await EnvelopeCountAsync(s.DeviceId)}");

        await SendRefusedAsync(s, 3, Oversized, "3 more oversized envelopes over the limit", 429);
        await SendRefusedAsync(s, 2, Valid, "2 valid envelopes over the limit", 429);

        var count = await EnvelopeCountAsync(s.DeviceId);
        Assert.True(count == PerMinute, $"requests refused over the limit do not push envelope_count above {PerMinute}: {count}");
    }

    [Fact] // A: another device of the same organization is unaffected by the first device's refused-and-counted requests
    public async Task A_GivenOneDeviceAtLimit_WhenAnotherDeviceSends_ThenServed()
    {
        var (_, s, other) = await DevicesAsync("r18o2a4");
        await SendRefusedAsync(s, PerMinute, Oversized, "20 oversized envelopes", 413);
        var blocked = await R18.QuarantineAsync(fx.Api, s.DeviceId, s.DeviceSecret!, Valid());
        await WoQa.RefusedAsync(blocked, HttpStatusCode.TooManyRequests, "rate_limited", "the first device is at its limit");

        var served = await R18.QuarantineAsync(R18.Host2(fx), other.DeviceId, other.DeviceSecret!, Valid());
        Assert.True(served.IsSuccessStatusCode, $"another device is not affected: {(int)served.StatusCode} {await served.Content.ReadAsStringAsync()}");
        Assert.True(await EnvelopeCountAsync(other.DeviceId) == 1, $"the other device's own counter holds its one envelope: {await EnvelopeCountAsync(other.DeviceId)}");
    }

    // =========================================================================================== C S3 multipart backup put

    private const long MiB = 1024 * 1024;

    private static void SetLong(object store, string name, long value)
    {
        var p = store.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        Assert.True(p is not null && p.PropertyType == typeof(long) && p.SetMethod is not null,
            $"S3FileStore has a public long {name} {{ get; init; }} (not built yet)");
        p!.SetValue(store, value);
    }

    private static (FakeS3Endpoint Fake, S3FileStore Store) Multipart(long threshold = MiB, long part = MiB)
    {
        var fake = new FakeS3Endpoint();
        var store = fake.Store();
        SetLong(store, "MultipartThresholdBytes", threshold);
        SetLong(store, "MultipartPartBytes", part);
        return (fake, store);
    }

    private static string BackupKey(string file) => $"wrenchwell-backup-r18o2-{Guid.NewGuid():N}"[..48] + "/" + file;

    [Fact] // C fixture control (the disclosed FakeS3Endpoint change): the real SDK client drives a multipart upload end to end against the fake; complete with If-None-Match * over an existing key is 412; abort is recorded
    public async Task C_Control_GivenFakeS3_WhenSdkMultipart_ThenRoundTripsAndConditionalCompleteAndAbort()
    {
        var fake = new FakeS3Endpoint();
        using var client = fake.Client();
        var key = BackupKey("probe.bin");
        var bytes = RandomNumberGenerator.GetBytes((int)(1.5 * MiB));

        async Task<string> UploadAsync(byte[] data)
        {
            var start = await client.InitiateMultipartUploadAsync(new Amazon.S3.Model.InitiateMultipartUploadRequest { BucketName = fake.BackupBucket, Key = key });
            var etags = new List<Amazon.S3.Model.PartETag>();
            for (var at = 0; at < data.Length; at += (int)MiB)
            {
                var n = (at / (int)MiB) + 1;
                var size = Math.Min((int)MiB, data.Length - at);
                var part = await client.UploadPartAsync(new Amazon.S3.Model.UploadPartRequest
                {
                    BucketName = fake.BackupBucket, Key = key, UploadId = start.UploadId, PartNumber = n, PartSize = size,
                    InputStream = new MemoryStream(data, at, size, writable: false),
                });
                etags.Add(new Amazon.S3.Model.PartETag { PartNumber = n, ETag = part.ETag });
            }

            await client.CompleteMultipartUploadAsync(new Amazon.S3.Model.CompleteMultipartUploadRequest
            {
                BucketName = fake.BackupBucket, Key = key, UploadId = start.UploadId, PartETags = etags, IfNoneMatch = "*",
            });
            return start.UploadId;
        }

        await UploadAsync(bytes);
        Assert.Equal(bytes, fake.Read(fake.BackupBucket, key));
        Assert.Equal(2, fake.MultipartParts.Count);
        Assert.Equal(0, fake.OpenUploads);

        var again = await Record.ExceptionAsync(() => UploadAsync(RandomNumberGenerator.GetBytes((int)MiB)));
        Assert.True(again is Amazon.S3.AmazonS3Exception { StatusCode: HttpStatusCode.PreconditionFailed }, $"412 for a complete over an existing key: {again?.GetType().Name} {again?.Message}");
        Assert.Equal(1, fake.OpenUploads);
        var open = fake.Requests.Last(r => r.Method == "POST" && r.PathAndQuery.Contains("uploadId=", StringComparison.Ordinal));
        var uploadId = System.Web.HttpUtility.ParseQueryString(new Uri(FakeS3Endpoint.ServiceUrl, open.PathAndQuery).Query)["uploadId"];
        await client.AbortMultipartUploadAsync(new Amazon.S3.Model.AbortMultipartUploadRequest { BucketName = fake.BackupBucket, Key = key, UploadId = uploadId });
        Assert.Equal(new[] { key }, fake.MultipartAborts);
        Assert.Equal(0, fake.OpenUploads);
        Assert.Equal(bytes, fake.Read(fake.BackupBucket, key));
    }

    [Fact] // C: the defaults are 100 MiB (threshold) and 64 MiB (part size)
    public void C_GivenNewS3Store_WhenReadingMultipartSettings_ThenDefaults100And64MiB()
    {
        var store = new FakeS3Endpoint().Store();
        long Get(string name)
        {
            var p = store.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            Assert.True(p is not null && p.PropertyType == typeof(long), $"S3FileStore has a public long {name} (not built yet)");
            return (long)p!.GetValue(store)!;
        }

        Assert.Equal(100 * MiB, Get("MultipartThresholdBytes"));
        Assert.Equal(64 * MiB, Get("MultipartPartBytes"));
    }

    [Fact] // C: a 3.5 MiB backup object over a 1 MiB threshold is stored byte-identical through a multipart upload of at least 2 parts, completed write-once
    public async Task C_GivenObjectOverThreshold_WhenPutBackup_ThenMultipartAndByteIdentical()
    {
        var (fake, store) = Multipart();
        var key = BackupKey("database.dump");
        var bytes = RandomNumberGenerator.GetBytes((int)(3.5 * MiB));

        await store.PutBackupAsync(key, new MemoryStream(bytes, writable: false));

        Assert.Equal(new[] { key }, fake.MultipartStarts);
        var parts = fake.MultipartParts.Where(p => p.Key == key).ToList();
        Assert.True(parts.Count >= 2, $"at least 2 parts: {parts.Count}");
        Assert.All(parts, p => Assert.True(p.Size <= MiB, $"part {p.PartNumber} is at most the part size: {p.Size}"));
        Assert.Equal(new[] { key }, fake.MultipartCompletes);
        Assert.Empty(fake.MultipartAborts);
        Assert.Equal(0, fake.OpenUploads);
        Assert.Equal(bytes, fake.Read(fake.BackupBucket, key));
        var complete = fake.Requests.Single(r => r.Method == "POST" && r.Key == key && r.PathAndQuery.Contains("uploadId=", StringComparison.Ordinal));
        Assert.True(complete.Header("If-None-Match") == "*", $"CompleteMultipartUpload carries If-None-Match: * (write-once): {complete.Header("If-None-Match") ?? "(none)"}");
        Assert.DoesNotContain(fake.ObjectPuts, r => r.Key == key && !r.PathAndQuery.Contains("uploadId=", StringComparison.Ordinal));
    }

    [Fact] // C: a second multipart put of the same key throws InvalidOperationException (write-once), the upload is aborted, the stored object is unchanged
    public async Task C_GivenExistingKey_WhenMultipartPutAgain_ThenRefusedAndAborted()
    {
        var (fake, store) = Multipart();
        var key = BackupKey("files.tar");
        var first = RandomNumberGenerator.GetBytes((int)(3.5 * MiB));
        await store.PutBackupAsync(key, new MemoryStream(first, writable: false));
        var second = RandomNumberGenerator.GetBytes((int)(2.5 * MiB));

        var ex = await Record.ExceptionAsync(() => store.PutBackupAsync(key, new MemoryStream(second, writable: false)));

        Assert.True(ex is InvalidOperationException, $"a second put of a backup key is refused with InvalidOperationException (write-once): {ex?.GetType().Name ?? "nothing thrown"} {ex?.Message}");
        Assert.Contains(key, fake.MultipartAborts);
        Assert.Equal(0, fake.OpenUploads);
        Assert.Equal(first, fake.Read(fake.BackupBucket, key));
    }

    [Fact] // C: an object under the threshold still goes through ONE PutObject with If-None-Match: * (no multipart upload)
    public async Task C_GivenObjectUnderThreshold_WhenPutBackup_ThenSinglePutObject()
    {
        var (fake, store) = Multipart();
        var key = BackupKey("SHA256SUMS");
        var bytes = RandomNumberGenerator.GetBytes((int)(MiB / 2));

        await store.PutBackupAsync(key, new MemoryStream(bytes, writable: false));

        Assert.Empty(fake.MultipartStarts);
        var puts = fake.ObjectPuts.Where(r => r.Key == key).ToList();
        Assert.Single(puts);
        Assert.DoesNotContain("uploadId=", puts[0].PathAndQuery, StringComparison.Ordinal);
        Assert.Equal("*", puts[0].Header("If-None-Match"));
        Assert.Equal(bytes, fake.Read(fake.BackupBucket, key));
    }

    // =========================================================================================== E archive refuses an existing .missing.txt first

    [Fact] // E: "{tar}.missing.txt" already exists: files-archive refuses BEFORE writing or moving the tar; no tar, no partial file, the existing list unchanged
    public async Task E_GivenExistingMissingList_WhenArchive_ThenRefusedBeforeTarAndNothingLeft()
    {
        var store = StoreCase.Create(StoreCase.Memory);
        await using var root = R18R2.Services(store);
        var folder = R18R2.Scratch("o2-e");
        var tar = Path.Combine(folder, "files.tar");
        var missing = tar + ".missing.txt";
        var before = Text("a missing list from an earlier archive (synthetic)\n");
        await File.WriteAllBytesAsync(missing, before);

        await R18R2.RefusedAsync(() => StorageMaintenance.ArchiveFilesAsync(root, tar), "files-archive over an existing .missing.txt");

        Assert.False(File.Exists(tar), "no tar is left at the --out path when the missing list already exists (refused before the tar is written or moved)");
        var left = Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.True(left.SequenceEqual([Path.GetFileName(missing)]), "nothing but the pre-existing missing list is left (no tar, no partial): " + string.Join(", ", left));
        Assert.Equal(before, await File.ReadAllBytesAsync(missing));
    }

    // =========================================================================================== F restore: a database failure is not "no file row"

    [Fact] // F: the row lookup fails (database unreachable): the entry is refused with its own text, never "(no file row)", and nothing is written
    public async Task F_GivenDatabaseUnreachable_WhenRestore_ThenRefusalIsNotNoFileRow()
    {
        var folder = R18R2.Scratch("o2-f");
        var tar = Path.Combine(folder, "files.tar");
        var key = $"{Guid.NewGuid():D}/r18o2-f.txt";
        await using (var file = File.Create(tar))
        await using (var writer = new TarWriter(file, TarEntryFormat.Pax, leaveOpen: false))
        {
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, key) { DataStream = new MemoryStream(Text("R18 orch2 F (synthetic)")) });
        }

        var store = new InMemoryObjectStore();
        var cfg = new ConfigurationBuilder()
            .AddConfiguration(TestEnvironment.Configuration())
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Db:Port"] = "1", ["Db:Host"] = "127.0.0.1" })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        var problems = services.AddWrenchwell(cfg, "wrenchwell-tests-r18o2f");
        Assert.True(problems.Count == 0, "settings: " + string.Join(", ", problems));
        services.AddSingleton<IFileStore>(store);
        services.AddSingleton<IBackupObjectStore>(store);
        await using var root = services.BuildServiceProvider();

        var ex = await R18R2.RefusedAsync(() => StorageMaintenance.RestoreFilesAsync(root, tar), "files-restore with the database unreachable");

        Assert.DoesNotContain("no file row", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(key, ex.Message, StringComparison.Ordinal); // the refusal names the entry it could not check
        Assert.Empty(store.Files);
    }
}
