using System.Text;
using Wrenchwell.Hosting;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 R2 FX18-16 (C4, F1966): the operator commands behind files-archive / files-restore / backup-put / backup-get (StorageMaintenance),
/// each over three stores: "Memory" (a plain in-memory double: red ONLY because StorageMaintenance is not built), and the real AzureBlob and
/// S3 providers over their FAKE endpoints (also red because the providers are not built). The service provider is the Tools' one
/// (AddWrenchwell over the test environment) with the store swapped in. Files are synthetic; scratch under dev_scratch\qa\r18r2.
/// Note: files-archive covers EVERY organization's files, so before each archive the store under test is preloaded with the objects other
/// tests left in the local test store (by app.file_object key, hash-checked); assertions are about this test's own keys plus counts.
/// </summary>
public sealed class Run18RoundR2StorageMaintenanceTests(TestDatabase fx)
{
    public static TheoryData<string> Stores => new() { StoreCase.Memory, "AzureBlob", "S3" };

    private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

    private async Task<List<(Guid Id, string Key, byte[] Bytes)>> StoreThreeAsync(IServiceProvider root, string tag)
    {
        var made = new List<(Guid, string, byte[])>();
        foreach (var (org, name) in new[] { (fx.Alpha.OrgId, "alpha-1"), (fx.Alpha.OrgId, "alpha-2"), (fx.Bravo.OrgId, "bravo-1") })
        {
            var bytes = Text($"R18 R2 {tag} {name} {Guid.NewGuid()} (synthetic)");
            var (id, key) = await R18R2.StoreFileAsync(fx, root, org, $"r18r2-{name}.txt", bytes);
            Assert.StartsWith(org + "/", key, StringComparison.Ordinal);
            made.Add((id, key, bytes));
        }

        return made;
    }

    [Theory] // FX18-16 AC1: archive -> one tar entry per stored file named by its key; restore into an EMPTY store writes all, identical; again skips all
    [MemberData(nameof(Stores))]
    public async Task FX18_16_AC1_GivenStoredFiles_WhenArchivedAndRestoredIntoEmptyStore_ThenAllWrittenIdenticalThenAllSkipped(string store)
    {
        var source = StoreCase.Create(store);
        await using var root = R18R2.Services(source);
        var mine = await StoreThreeAsync(root, "ac1");
        await R18R2.PreloadFromLocalAsync(fx, source);
        var tar = Path.Combine(R18R2.Scratch("archive"), "files.tar");

        var count = await StorageMaintenance.ArchiveFilesAsync(root, tar);

        var entries = await R18R2.ReadTarAsync(tar);
        Assert.Equal(entries.Count, count);
        foreach (var (_, key, bytes) in mine)
        {
            Assert.True(entries.TryGetValue(key, out var got), $"the tar holds {key}");
            Assert.Equal(bytes, got);
        }

        var rows = (await R18R2.FileRowsAsync(fx)).ToDictionary(r => r.Key, r => r.Sha, StringComparer.Ordinal);
        Assert.All(entries, e => Assert.True(rows.TryGetValue(e.Key, out var sha) && sha == R18R2.Sha(e.Value), $"{e.Key} is a file_object key with its recorded hash"));

        var target = StoreCase.Create(store);
        await using var targetRoot = R18R2.Services(target);
        var first = await StorageMaintenance.RestoreFilesAsync(targetRoot, tar);
        Assert.Equal((count, 0), (first.Written, first.Skipped));
        Assert.Equal(entries.Keys.Order(StringComparer.Ordinal), target.FileKeys);
        foreach (var (key, bytes) in entries) Assert.Equal(bytes, target.ReadFile(key));

        var again = await StorageMaintenance.RestoreFilesAsync(targetRoot, tar);
        Assert.Equal((0, count), (again.Written, again.Skipped));
    }

    [Theory] // FX18-16 AC2: a tar entry whose bytes were changed, and an entry under a key no file_object row has, are refused (nothing written for them) and reported; the rest are written
    [MemberData(nameof(Stores))]
    public async Task FX18_16_AC2_GivenTamperedAndUnknownTarEntries_WhenRestored_ThenThoseRefusedAndOthersWritten(string store)
    {
        var source = StoreCase.Create(store);
        await using var root = R18R2.Services(source);
        var mine = await StoreThreeAsync(root, "ac2");
        await R18R2.PreloadFromLocalAsync(fx, source);
        var folder = R18R2.Scratch("tamper");
        var tar = Path.Combine(folder, "files.tar");
        var count = await StorageMaintenance.ArchiveFilesAsync(root, tar);
        var entries = await R18R2.ReadTarAsync(tar);

        var tamperedKey = mine[0].Key;
        var unknownKey = $"{fx.Alpha.OrgId}/2026/12/{Guid.NewGuid()}";
        entries[tamperedKey] = Text("forged content in the archive");
        entries[unknownKey] = Text("an object no file row knows");
        var forged = Path.Combine(folder, "forged.tar");
        await R18R2.WriteTarAsync(forged, entries);

        var target = StoreCase.Create(store);
        await using var targetRoot = R18R2.Services(target);
        (int Written, int Skipped)? result = null;
        Exception? refused = null;
        try
        {
            result = await StorageMaintenance.RestoreFilesAsync(targetRoot, forged);
        }
        catch (Exception ex) when (ex is not NotImplementedException)
        {
            refused = ex;
        }

        Assert.Null(target.ReadFile(tamperedKey));
        Assert.Null(target.ReadFile(unknownKey));
        Assert.Equal(entries.Keys.Where(k => k != tamperedKey && k != unknownKey).Order(StringComparer.Ordinal), target.FileKeys);
        if (result is { } r)
        {
            Assert.Equal(count - 1, r.Written); // every good entry, not the tampered one nor the unknown one
        }
        else
        {
            Assert.True(refused!.Message.Contains(tamperedKey, StringComparison.Ordinal) || refused.Message.Contains(mine[0].Id.ToString(), StringComparison.Ordinal),
                $"the refusal names the tampered entry: {refused.Message}");
        }
    }

    [Theory] // FX18-16 AC3: archive refuses when a stored object's bytes differ from its recorded SHA-256; the message names the file and no secret
    [MemberData(nameof(Stores))]
    public async Task FX18_16_AC3_GivenStoredObjectWithWrongBytes_WhenArchived_ThenRefusedNamingFileAndNoSecret(string store)
    {
        var source = StoreCase.Create(store);
        await using var root = R18R2.Services(source);
        var mine = await StoreThreeAsync(root, "ac3");
        await R18R2.PreloadFromLocalAsync(fx, source);
        source.PlantFile(mine[1].Key, Text("bytes changed in the store after the row was written"));

        var ex = await R18R2.RefusedAsync(() => StorageMaintenance.ArchiveFilesAsync(root, Path.Combine(R18R2.Scratch("bad"), "files.tar")), "archive of a changed object");

        Assert.True(ex.Message.Contains(mine[1].Key, StringComparison.Ordinal) || ex.Message.Contains(mine[1].Id.ToString(), StringComparison.Ordinal),
            $"the refusal names the file: {ex.Message}");
        Assert.DoesNotContain(FakeCloud.Secrets, s => ex.ToString().Contains(s, StringComparison.Ordinal));
    }

    private static string NewBackupFolder(string parent, bool withSums, out Dictionary<string, byte[]> files)
    {
        var name = $"wrenchwell-backup-r18r2_test-{DateTime.UtcNow:yyyyMMddTHHmmss}Z-{Guid.NewGuid():N}"[..72];
        var dir = Path.Combine(parent, name);
        Directory.CreateDirectory(dir);
        files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["database.dump"] = System.Security.Cryptography.RandomNumberGenerator.GetBytes(4096),
            ["files.tar"] = Text("a synthetic files archive " + Guid.NewGuid()),
        };
        foreach (var (f, b) in files) File.WriteAllBytes(Path.Combine(dir, f), b);
        if (withSums)
        {
            var sums = string.Concat(files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{R18R2.Sha(f.Value)}  {f.Key}\n"));
            files["SHA256SUMS"] = Text(sums);
            File.WriteAllBytes(Path.Combine(dir, "SHA256SUMS"), files["SHA256SUMS"]);
        }

        return dir;
    }

    [Theory] // FX18-16 AC4: backup-put copies the folder to the backup container as "{folder}/{file}"; backup-get brings it back identical and SHA256SUMS verifies; a second put is refused (write-once)
    [MemberData(nameof(Stores))]
    public async Task FX18_16_AC4_GivenBackupFolder_WhenPutThenGet_ThenIdenticalAndWriteOnce(string store)
    {
        var target = StoreCase.Create(store);
        await using var root = R18R2.Services(target);
        var dir = NewBackupFolder(R18R2.Scratch("backup"), withSums: true, out var files);
        var name = Path.GetFileName(dir);

        var put = await StorageMaintenance.PutBackupAsync(root, dir);

        Assert.Equal(3, put);
        Assert.Equal(files.Keys.Order(StringComparer.Ordinal).Select(f => $"{name}/{f}"), target.BackupKeys);
        Assert.Empty(target.FileKeys); // nothing went to the files container
        foreach (var (f, b) in files) Assert.Equal(b, target.ReadBackup($"{name}/{f}"));

        var parent = R18R2.Scratch("restore");
        var got = await StorageMaintenance.GetBackupAsync(root, name, parent);
        var back = Path.Combine(parent, name);
        Assert.True(Directory.Exists(back), "backup-get writes the folder under the parent with the backup's name");
        Assert.Equal(files.Keys.Order(StringComparer.Ordinal), Directory.GetFiles(back).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(Directory.GetFiles(back).Length, got);
        foreach (var (f, b) in files) Assert.Equal(b, File.ReadAllBytes(Path.Combine(back, f)));
        foreach (var line in File.ReadAllLines(Path.Combine(back, "SHA256SUMS")).Where(l => l.Length > 0))
        {
            var (sha, file) = (line[..64], line[66..]);
            Assert.Equal(sha, R18R2.Sha(File.ReadAllBytes(Path.Combine(back, file))));
        }

        var again = await R18R2.RefusedAsync(() => StorageMaintenance.PutBackupAsync(root, dir), "second backup-put of the same folder");
        Assert.IsAssignableFrom<InvalidOperationException>(again);
        foreach (var (f, b) in files) Assert.Equal(b, target.ReadBackup($"{name}/{f}"));
    }

    [Theory] // FX18-16 AC5: backup-get re-checks SHA256SUMS: an object changed in the backup container is refused, naming the file
    [MemberData(nameof(Stores))]
    public async Task FX18_16_AC5_GivenChangedBackupObject_WhenGet_ThenRefused(string store)
    {
        var target = StoreCase.Create(store);
        await using var root = R18R2.Services(target);
        var dir = NewBackupFolder(R18R2.Scratch("backup"), withSums: true, out _);
        var name = Path.GetFileName(dir);
        await StorageMaintenance.PutBackupAsync(root, dir);
        target.PlantBackup($"{name}/database.dump", Text("changed in the backup container"));

        var ex = await R18R2.RefusedAsync(() => StorageMaintenance.GetBackupAsync(root, name, R18R2.Scratch("restore")), "backup-get of a changed object");
        Assert.Contains("database.dump", ex.Message, StringComparison.Ordinal);
    }

    [Theory] // FX18-16 AC6: a folder without SHA256SUMS (not a finished backup) is refused and nothing is put
    [MemberData(nameof(Stores))]
    public async Task FX18_16_AC6_GivenFolderWithoutSums_WhenPut_ThenRefusedAndNothingPut(string store)
    {
        var target = StoreCase.Create(store);
        await using var root = R18R2.Services(target);
        var dir = NewBackupFolder(R18R2.Scratch("backup"), withSums: false, out _);

        var ex = await R18R2.RefusedAsync(() => StorageMaintenance.PutBackupAsync(root, dir), "backup-put of a folder without SHA256SUMS");

        Assert.Contains("SHA256SUMS", ex.Message, StringComparison.Ordinal);
        Assert.Empty(target.BackupKeys);
    }
}
