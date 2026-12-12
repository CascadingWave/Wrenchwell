using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run8;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>A backup store double that records the order of backup puts (over the in-memory store).</summary>
public sealed class RecordingBackupStore : IFileStore, IBackupObjectStore
{
    public InMemoryObjectStore Inner { get; } = new();

    public List<string> PutOrder { get; } = [];

    public Task PutAsync(string key, byte[] content, CancellationToken ct = default) => Inner.PutAsync(key, content, ct);

    public Task<byte[]?> GetAsync(string key, CancellationToken ct = default) => Inner.GetAsync(key, ct);

    public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => Inner.ExistsAsync(key, ct);

    public Task<bool> DeleteAsync(string key, CancellationToken ct = default) => Inner.DeleteAsync(key, ct);

    public async Task PutBackupAsync(string key, Stream content, CancellationToken ct = default)
    {
        await Inner.PutBackupAsync(key, content, ct);
        lock (PutOrder) PutOrder.Add(key);
    }

    public Task<Stream?> OpenBackupAsync(string key, CancellationToken ct = default) => Inner.OpenBackupAsync(key, ct);

    public Task<IReadOnlyList<string>> ListBackupKeysAsync(string prefix, CancellationToken ct = default) => Inner.ListBackupKeysAsync(prefix, ct);
}

/// <summary>
/// Run 18 Gate 4 orchestrator review fix round (head 39762ee8), integration layer. QA, red first; the Developer fixes afterwards.
/// O3  MobileQuarantineService.EnforceRateAsync counts every RECEIVED envelope per device per minute, replays of an already-held envelope
///     included (they add no held row, so a count of held rows never limits them); the count is shared by two API copies (host 1 / host 2).
///     RS identity. Limit: the default 20 per minute (the rule quarantine_intake_per_minute is not set for a fresh organization; the same
///     assumption as Run18RoundR1PerCopyStateTests.FX18_3_AC1); refusal = 429 rate_limited (WoQa.RefusedAsync).
///     Orchestrator ruling (recorded by the Developer as a fork): an EMPTY batch counts as one received request; its test
///     (O3_GivenEmptyBatches_...) was written after the fix was on disk and was NOT seen red (disclosed).
/// O4  backup-put (StorageMaintenance.PutBackupAsync) rerun after a partial failure: an object already in the backup container with the
///     same SHA-256 is skipped, not refused; a DIFFERENT existing object is still refused; SHA256SUMS is put LAST.
///     NOTE: FX18_16_AC4 (Run18RoundR2StorageMaintenanceTests) asserts a second put of a COMPLETE folder (SHA256SUMS already stored) is
///     refused. The tests here only cover a partial earlier put (no SHA256SUMS stored), so both can hold; if the Developer chooses to skip
///     a complete rerun too, AC4 conflicts and needs an Orchestrator ruling (not edited here).
/// O5  backup-get (StorageMaintenance.GetBackupAsync): a failure (SHA mismatch) leaves NO target folder and no partial sibling; after the
///     object is put right the same call succeeds, and a success leaves no partial sibling.
/// Data and credentials are synthetic; scratch under dev_scratch\qa\r18r2.
/// </summary>
public sealed class Run18Gate4OrchFixIntegrationTests(TestDatabase fx)
{
    private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

    // =========================================================================================== O3 quarantine rate counts replays

    [Fact] // O3: one held envelope replayed until 21 envelopes were received in a minute, alternating host 1 / host 2: the 21st is 429 rate_limited (sends 1..20 accepted); still one held row
    public async Task O3_GivenReplaysOfHeldEnvelope_WhenOverPerMinuteAcrossTwoHosts_Then429RateLimited()
    {
        var x = await WoQa.SetupAsync(fx, "r18o3-mq");
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "r18o3");
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        Assert.False(string.IsNullOrEmpty(s.DeviceSecret), "the mobile sign-in issued a device secret");
        if (DateTimeOffset.UtcNow.Second >= 40) await Task.Delay(TimeSpan.FromSeconds(61 - DateTimeOffset.UtcNow.Second));

        var envelope = R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = "R18 O3 replayed (synthetic)" });
        var answers = new List<string>();
        HttpResponseMessage? refused = null;
        var refusedAt = 0;
        for (var i = 1; i <= 21; i++)
        {
            var host = i % 2 == 1 ? fx.Api : R18.Host2(fx);
            var r = await R18.QuarantineAsync(host, s.DeviceId, s.DeviceSecret!, envelope);
            answers.Add($"{i}:{(int)r.StatusCode}");
            if (!r.IsSuccessStatusCode)
            {
                refused = r;
                refusedAt = i;
                break;
            }
        }

        Assert.True(refusedAt == 21, $"the 21st received envelope of the minute (replays of one held envelope, two hosts) is refused, and not earlier: {string.Join(" ", answers)}");
        await WoQa.RefusedAsync(refused!, HttpStatusCode.TooManyRequests, "rate_limited", "the 21st replay in a minute");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.sync_quarantine_item WHERE device_id = @d", ("d", s.DeviceId)));
    }

    [Fact] // O3 (Orchestrator ruling: an empty batch counts as one received request): 21 empty batches from one device in a minute, alternating host 1 / host 2: the 21st is 429 rate_limited; another device is not affected
    public async Task O3_GivenEmptyBatches_WhenOverPerMinuteAcrossTwoHosts_Then429RateLimitedOtherDeviceUnaffected()
    {
        // DISCLOSED: written after the Developer's O3 fix was already on disk and never run before it, so this test was NOT seen red.
        var x = await WoQa.SetupAsync(fx, "r18o3-empty");
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "r18o3e");
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        var u2 = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "r18o3f");
        var s2 = await R8.MobileSignInAsync(fx, x.O.Org.Code, u2);
        Assert.False(string.IsNullOrEmpty(s.DeviceSecret) || string.IsNullOrEmpty(s2.DeviceSecret), "both mobile sign-ins issued a device secret");
        Assert.NotEqual(s.DeviceId, s2.DeviceId);
        if (DateTimeOffset.UtcNow.Second >= 40) await Task.Delay(TimeSpan.FromSeconds(61 - DateTimeOffset.UtcNow.Second));

        var answers = new List<string>();
        HttpResponseMessage? refused = null;
        var refusedAt = 0;
        for (var i = 1; i <= 21; i++)
        {
            var host = i % 2 == 1 ? fx.Api : R18.Host2(fx);
            var r = await R18.QuarantineAsync(host, s.DeviceId, s.DeviceSecret!); // no envelopes: an empty batch
            answers.Add($"{i}:{(int)r.StatusCode}");
            if (!r.IsSuccessStatusCode)
            {
                refused = r;
                refusedAt = i;
                break;
            }
        }

        Assert.True(refusedAt == 21, $"the 21st empty batch of the minute (two hosts) is refused, and not earlier: {string.Join(" ", answers)}");
        await WoQa.RefusedAsync(refused!, HttpStatusCode.TooManyRequests, "rate_limited", "the 21st empty batch in a minute");

        // control: the limit is per device; another device of the same organization is still served
        var other = await R18.QuarantineAsync(R18.Host2(fx), s2.DeviceId, s2.DeviceSecret!);
        Assert.True(other.IsSuccessStatusCode, $"another device is not affected by the first device's limit: {(int)other.StatusCode} {await other.Content.ReadAsStringAsync()}");
    }

    // =========================================================================================== O4 / O5 backup put and get

    private static ServiceProvider Services(RecordingBackupStore store)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-r18orch");
        if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
        services.AddSingleton<IFileStore>(store);
        services.AddSingleton<IBackupObjectStore>(store);
        return services.BuildServiceProvider();
    }

    private static string NewBackupFolder(string parent, out Dictionary<string, byte[]> files)
    {
        var name = $"wrenchwell-backup-r18orch_test-{DateTime.UtcNow:yyyyMMddTHHmmss}Z-{Guid.NewGuid():N}"[..72];
        var dir = Path.Combine(parent, name);
        Directory.CreateDirectory(dir);
        files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["database.dump"] = System.Security.Cryptography.RandomNumberGenerator.GetBytes(4096),
            ["files.tar"] = Text("a synthetic files archive " + Guid.NewGuid()),
        };
        var sums = string.Concat(files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{R18R2.Sha(f.Value)}  {f.Key}\n"));
        files["SHA256SUMS"] = Text(sums);
        foreach (var (f, b) in files) File.WriteAllBytes(Path.Combine(dir, f), b);
        return dir;
    }

    [Fact] // O4: SHA256SUMS is the LAST object backup-put writes (a partial copy never looks complete)
    public async Task O4_GivenBackupFolder_WhenPut_ThenSha256SumsPutLast()
    {
        var store = new RecordingBackupStore();
        await using var root = Services(store);
        var dir = NewBackupFolder(R18R2.Scratch("o4-order"), out var files);
        var name = Path.GetFileName(dir);

        await StorageMaintenance.PutBackupAsync(root, dir);

        Assert.Equal(files.Count, store.PutOrder.Count);
        Assert.True(store.PutOrder[^1] == $"{name}/SHA256SUMS", "SHA256SUMS is put last: " + string.Join(", ", store.PutOrder));
    }

    [Fact] // O4: a rerun after a partial put (database.dump already stored, identical; no SHA256SUMS yet) succeeds: the identical object is skipped, the rest written, SHA256SUMS last
    public async Task O4_GivenPartialEarlierPut_WhenRerun_ThenIdenticalSkippedAndCompleted()
    {
        var store = new RecordingBackupStore();
        await using var root = Services(store);
        var dir = NewBackupFolder(R18R2.Scratch("o4-rerun"), out var files);
        var name = Path.GetFileName(dir);
        store.Inner.Backups[$"{name}/database.dump"] = [.. files["database.dump"]]; // the earlier run stopped after this object

        try
        {
            await StorageMaintenance.PutBackupAsync(root, dir);
        }
        catch (InvalidOperationException ex)
        {
            Assert.Fail($"a rerun of backup-put skips an object already stored with the same SHA-256 instead of refusing: {ex.Message}");
        }

        foreach (var (f, b) in files) Assert.Equal(b, store.Inner.Backups.GetValueOrDefault($"{name}/{f}"));
        Assert.DoesNotContain($"{name}/database.dump", store.PutOrder); // skipped, not written again
        Assert.Equal($"{name}/SHA256SUMS", store.PutOrder[^1]);
    }

    [Fact] // O4 (guard): an object already stored with DIFFERENT bytes is refused, never overwritten, and SHA256SUMS is not put
    public async Task O4_GivenDifferentExistingObject_WhenPut_ThenRefusedAndSumsNotPut()
    {
        var store = new RecordingBackupStore();
        await using var root = Services(store);
        var dir = NewBackupFolder(R18R2.Scratch("o4-diff"), out _);
        var name = Path.GetFileName(dir);
        var other = Text("different bytes already in the backup container (synthetic)");
        store.Inner.Backups[$"{name}/files.tar"] = other;

        var ex = await R18R2.RefusedAsync(() => StorageMaintenance.PutBackupAsync(root, dir), "backup-put over a different existing object");
        Assert.IsAssignableFrom<InvalidOperationException>(ex);
        Assert.Equal(other, store.Inner.Backups[$"{name}/files.tar"]);
        Assert.False(store.Inner.Backups.ContainsKey($"{name}/SHA256SUMS"), "SHA256SUMS is not put when an object was refused");
    }

    [Fact] // O5: backup-get refused for a SHA mismatch leaves no target folder and nothing else under the parent; after the object is put right the same call succeeds and leaves no partial
    public async Task O5_GivenShaMismatch_WhenGet_ThenNoTargetFolderAndRetrySucceeds()
    {
        var store = new RecordingBackupStore();
        await using var root = Services(store);
        var dir = NewBackupFolder(R18R2.Scratch("o5-src"), out var files);
        var name = Path.GetFileName(dir);
        foreach (var (f, b) in files) store.Inner.Backups[$"{name}/{f}"] = b;
        store.Inner.Backups[$"{name}/database.dump"] = Text("changed in the backup container (synthetic)");

        var parent = R18R2.Scratch("o5-get");
        var ex = await R18R2.RefusedAsync(() => StorageMaintenance.GetBackupAsync(root, name, parent), "backup-get with a SHA mismatch");
        Assert.Contains("database.dump", ex.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(parent, name)), "a failed backup-get leaves no target folder");
        var left = Directory.GetFileSystemEntries(parent);
        Assert.True(left.Length == 0, "a failed backup-get leaves nothing under the parent (no partial): " + string.Join(", ", left.Select(Path.GetFileName)));

        store.Inner.Backups[$"{name}/database.dump"] = files["database.dump"];
        int got;
        try
        {
            got = await StorageMaintenance.GetBackupAsync(root, name, parent);
        }
        catch (InvalidOperationException io)
        {
            Assert.Fail($"after a failed backup-get the same call succeeds once the object is right: {io.Message}");
            return;
        }

        Assert.Equal(files.Count, got);
        Assert.Equal(new[] { name }, Directory.GetFileSystemEntries(parent).Select(Path.GetFileName));
        foreach (var (f, b) in files) Assert.Equal(b, File.ReadAllBytes(Path.Combine(parent, name, f)));
    }
}
