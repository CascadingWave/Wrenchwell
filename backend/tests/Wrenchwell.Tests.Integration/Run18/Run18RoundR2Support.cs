using System.Collections.Concurrent;
using System.Formats.Tar;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Files;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// A plain in-memory IFileStore + IBackupObjectStore (create-only, write-once; no key rule of its own). Used as the "Memory" case of the
/// storage maintenance theories, so those tests are red only because StorageMaintenance is not built, independent of the cloud providers.
/// </summary>
public sealed class InMemoryObjectStore : IFileStore, IBackupObjectStore
{
    public ConcurrentDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    public ConcurrentDictionary<string, byte[]> Backups { get; } = new(StringComparer.Ordinal);

    public Task PutAsync(string key, byte[] content, CancellationToken ct = default) =>
        Files.TryAdd(key, [.. content]) ? Task.CompletedTask : throw new IOException($"The key already exists: {key}");

    public Task<byte[]?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult(Files.TryGetValue(key, out var b) ? b : null);

    public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => Task.FromResult(Files.ContainsKey(key));

    public Task<bool> DeleteAsync(string key, CancellationToken ct = default) => Task.FromResult(Files.TryRemove(key, out _));

    public async Task PutBackupAsync(string key, Stream content, CancellationToken ct = default)
    {
        using var ms = new MemoryStream();
        await content.CopyToAsync(ms, ct);
        if (!Backups.TryAdd(key, ms.ToArray())) throw new InvalidOperationException($"The backup object already exists: {key}");
    }

    public Task<Stream?> OpenBackupAsync(string key, CancellationToken ct = default) =>
        Task.FromResult<Stream?>(Backups.TryGetValue(key, out var b) ? new MemoryStream(b, writable: false) : null);

    public Task<IReadOnlyList<string>> ListBackupKeysAsync(string prefix, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([.. Backups.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal)]);
}

/// <summary>One store under test: the Memory double, or a real cloud provider over its FAKE endpoint; uniform plant/read access for asserts.</summary>
public sealed class StoreCase
{
    public const string Memory = "Memory";

    private StoreCase(string name, object store, InMemoryObjectStore? memory, FakeObjectEndpoint? fake)
    {
        Name = name;
        Store = store;
        MemoryStore = memory;
        Fake = fake;
    }

    public string Name { get; }

    /// <summary>The object that is both IFileStore and IBackupObjectStore.</summary>
    public object Store { get; }

    public InMemoryObjectStore? MemoryStore { get; }

    public FakeObjectEndpoint? Fake { get; }

    public IFileStore Files => (IFileStore)Store;

    public IBackupObjectStore Backups => (IBackupObjectStore)Store;

    public static StoreCase Create(string name)
    {
        if (name == Memory)
        {
            var m = new InMemoryObjectStore();
            return new StoreCase(name, m, m, null);
        }

        var fake = FakeCloud.Endpoint(name);
        return new StoreCase(name, FakeCloud.Store(fake), null, fake);
    }

    public void PlantFile(string key, byte[] data)
    {
        if (MemoryStore is { } m) m.Files[key] = data;
        else Fake!.Plant(Fake.FilesBucket, key, data);
    }

    public byte[]? ReadFile(string key) => MemoryStore is { } m ? m.Files.GetValueOrDefault(key) : Fake!.Read(Fake.FilesBucket, key);

    public IReadOnlyList<string> FileKeys => MemoryStore is { } m ? [.. m.Files.Keys.Order(StringComparer.Ordinal)] : Fake!.Keys(Fake.FilesBucket);

    public void PlantBackup(string key, byte[] data)
    {
        if (MemoryStore is { } m) m.Backups[key] = data;
        else Fake!.Plant(Fake.BackupBucket, key, data);
    }

    public byte[]? ReadBackup(string key) => MemoryStore is { } m ? m.Backups.GetValueOrDefault(key) : Fake!.Read(Fake.BackupBucket, key);

    public IReadOnlyList<string> BackupKeys => MemoryStore is { } m ? [.. m.Backups.Keys.Order(StringComparer.Ordinal)] : Fake!.Keys(Fake.BackupBucket);
}

/// <summary>
/// Run 18 round R2 helpers (QA, red first). Synthetic data only; credentials are FAKE; nothing reaches a network (the cloud SDKs talk to
/// the in-process fakes). Scratch files live under dev_scratch\qa\r18r2 (TestEnvironment.QaScratch).
/// </summary>
public static class R18R2
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, (WebApplicationFactory<Program> Host, StoreCase Case)> Hosts = [];

    public static string Scratch(string what)
    {
        var dir = Path.Combine(TestEnvironment.QaScratch, "r18r2", $"{what}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>A service provider exactly like the Tools' (AddWrenchwell over the test environment) with the store under test swapped in.</summary>
    public static ServiceProvider Services(StoreCase store)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-r18r2");
        if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
        services.AddSingleton<IFileStore>(store.Files);
        services.AddSingleton<IBackupObjectStore>(store.Backups);
        return services.BuildServiceProvider();
    }

    /// <summary>A second API host (per provider, built once per run) whose IFileStore and IBackupObjectStore are the provider over its FAKE endpoint.</summary>
    public static (WebApplicationFactory<Program> Host, StoreCase Case) ProviderHost(TestDatabase fx, string provider)
    {
        _ = fx.Api;
        lock (Sync)
        {
            if (Hosts.TryGetValue(provider, out var h)) return h;
            var store = StoreCase.Create(provider);
            var host = fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            {
                s.AddSingleton<IFileStore>(store.Files);
                s.AddSingleton<IBackupObjectStore>(store.Backups);
            }));
            return Hosts[provider] = (host, store);
        }
    }

    /// <summary>Every app.file_object storage key (all organizations, superuser read) with its recorded SHA-256 and id.</summary>
    public static async Task<List<(Guid Id, string Key, string Sha)>> FileRowsAsync(TestDatabase fx)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        var rows = await Sql.RowsAsync(c, "SELECT id::text || '|' || storage_key || '|' || sha256 FROM app.file_object ORDER BY storage_key");
        return [.. rows.Select(r => r.Split('|')).Select(p => (Guid.Parse(p[0]), p[1], p[2]))];
    }

    public static async Task<string> KeyOfAsync(TestDatabase fx, Guid fileId)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<string>(c, "SELECT storage_key FROM app.file_object WHERE id = @id", ("id", fileId));
    }

    /// <summary>The bytes of every file this round's tests stored into a non-local store (the rows are shared; the stores are not).</summary>
    private static readonly ConcurrentDictionary<string, byte[]> Known = new(StringComparer.Ordinal);

    /// <summary>
    /// Copies every object other tests left elsewhere (the LOCAL test store, this round's other stores and provider hosts) into the store
    /// under test, by app.file_object key and hash-checked, so an archive of "every stored file" sees one object per row whatever ran before.
    /// Answers the keys copied.
    /// </summary>
    public static async Task<HashSet<string>> PreloadFromLocalAsync(TestDatabase fx, StoreCase store)
    {
        var local = new LocalFileStore(Options.Create(new FileStoreOptions { Root = TestEnvironment.FilesRoot }));
        List<StoreCase> hosts;
        lock (Sync) hosts = [.. Hosts.Values.Select(h => h.Case)];
        var copied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, key, sha) in await FileRowsAsync(fx))
        {
            if (store.ReadFile(key) is not null) continue;
            byte[]? bytes = null;
            try
            {
                bytes = await local.GetAsync(key);
            }
            catch (ArgumentException)
            {
                // not a local key
            }

            if (bytes is null || Sha(bytes) != sha) bytes = Known.GetValueOrDefault(key);
            if (bytes is null || Sha(bytes) != sha) bytes = hosts.Select(h => h.ReadFile(key)).FirstOrDefault(b => b is not null && Sha(b) == sha);
            if (bytes is null || Sha(bytes) != sha) continue;
            store.PlantFile(key, bytes);
            copied.Add(key);
        }

        return copied;
    }

    /// <summary>Stores one file for an organization through IFileService (system scope); answers the file id and its storage key.</summary>
    public static async Task<(Guid Id, string Key)> StoreFileAsync(TestDatabase fx, IServiceProvider root, Guid org, string name, byte[] content)
    {
        var stored = await root.GetRequiredService<IUnitOfWork>().RunAsync(org, sp =>
            sp.GetRequiredService<IFileService>().StoreAsync(name, "text/plain", content, null, null));
        var key = await KeyOfAsync(fx, stored.Id);
        Known[key] = content;
        return (stored.Id, key);
    }

    public static async Task<Dictionary<string, byte[]>> ReadTarAsync(string path)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        await using var fs = File.OpenRead(path);
        await using var reader = new TarReader(fs);
        while (await reader.GetNextEntryAsync(copyData: true) is { } e)
        {
            if (e.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
            using var ms = new MemoryStream();
            if (e.DataStream is not null) await e.DataStream.CopyToAsync(ms);
            Assert.False(entries.ContainsKey(e.Name), $"the tar names {e.Name} once");
            entries[e.Name] = ms.ToArray();
        }

        return entries;
    }

    public static async Task WriteTarAsync(string path, IEnumerable<KeyValuePair<string, byte[]>> entries)
    {
        await using var fs = File.Create(path);
        await using var writer = new TarWriter(fs, TarEntryFormat.Pax);
        foreach (var (name, bytes) in entries)
        {
            var e = new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(bytes) };
            await writer.WriteEntryAsync(e);
        }
    }

    public static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    /// <summary>Calls a maintenance step expected to REFUSE; a NotImplementedException (not built yet) is never accepted as the refusal.</summary>
    public static async Task<Exception> RefusedAsync(Func<Task> act, string what)
    {
        Exception? caught = null;
        try
        {
            await act();
        }
        catch (Exception ex)
        {
            caught = ex;
        }

        Assert.True(caught is not null, $"{what}: expected a refusal, nothing was thrown");
        Assert.False(caught is NotImplementedException, $"{what}: not built yet ({caught!.Message})");
        return caught!;
    }

    /// <summary>A capturing host for the secret tests: the given settings, every log line captured (Trace and up).</summary>
    public static (WebApplicationFactory<Program> Host, CapturingLoggerProvider Logs) SettingsHost(TestDatabase fx, IReadOnlyDictionary<string, string> settings)
    {
        _ = fx.Api;
        var logs = new CapturingLoggerProvider();
        var host = fx.Api.WithWebHostBuilder(b =>
        {
            foreach (var (k, v) in settings) b.UseSetting(k, v);
            b.ConfigureLogging(l => l.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        });
        return (host, logs);
    }

    /// <summary>The StorageProviderStatus the given host resolves (null when not registered).</summary>
    public static string? HostProvider(WebApplicationFactory<Program> host) => host.Services.GetService<StorageProviderStatus>()?.Provider;
}
