using System.Text;
using Wrenchwell.Hosting;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 Gate 4 scope 0 (head e99f2c02), item 1, integration layer. A backup folder that keeps rowcounts.before.tsv (the row counts changed
/// during pg_dump) round-trips through StorageMaintenance backup-put and backup-get when the file is LISTED in SHA256SUMS; the same folder with
/// the file NOT listed is refused by backup-get (an unlisted file), which is the failure the backup.sh fix prevents. These tests exercise
/// StorageMaintenance only (in-memory store); they cannot show the backup.sh change itself and are expected GREEN now. The red test of the fix is
/// the structural Run18Gate4Scope0Tests.S1. Files are synthetic; scratch under dev_scratch\qa\r18r2.
/// </summary>
public sealed class Run18Gate4Scope0IntegrationTests
{
    private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

    /// <summary>A backup-shaped folder with rowcounts.before.tsv; <paramref name="listBefore"/> decides whether SHA256SUMS lists it.</summary>
    private static (string Dir, Dictionary<string, byte[]> Files) Folder(string what, bool listBefore)
    {
        var name = $"wrenchwell-backup-r18s0_test-{DateTime.UtcNow:yyyyMMddTHHmmss}Z-{Guid.NewGuid():N}"[..72];
        var dir = Path.Combine(R18R2.Scratch(what), name);
        Directory.CreateDirectory(dir);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["database.dump"] = System.Security.Cryptography.RandomNumberGenerator.GetBytes(2048),
            ["rowcounts.tsv"] = Text("app.work_order\t12\n"),
            ["rowcounts.before.tsv"] = Text("app.work_order\t11\n"),
            ["manifest.json"] = Text("{\"format\":\"wrenchwell-backup/1\"}"),
        };
        var listed = files.Keys.Where(k => listBefore || k != "rowcounts.before.tsv").Order(StringComparer.Ordinal);
        files["SHA256SUMS"] = Text(string.Concat(listed.Select(f => $"{R18R2.Sha(files[f])}  {f}\n")));
        foreach (var (f, b) in files) File.WriteAllBytes(Path.Combine(dir, f), b);
        return (dir, files);
    }

    [Fact] // S1: rowcounts.before.tsv listed in SHA256SUMS: backup-put then backup-get succeed and every file comes back identical
    public async Task S1_GivenRowcountsBeforeListed_WhenPutThenGet_ThenRoundTrips()
    {
        var store = StoreCase.Create(StoreCase.Memory);
        await using var root = R18R2.Services(store);
        var (dir, files) = Folder("s0-listed", listBefore: true);
        var name = Path.GetFileName(dir);

        Assert.Equal(files.Count, await StorageMaintenance.PutBackupAsync(root, dir));
        var parent = R18R2.Scratch("s0-get");
        Assert.Equal(files.Count, await StorageMaintenance.GetBackupAsync(root, name, parent));
        foreach (var (f, b) in files) Assert.Equal(b, File.ReadAllBytes(Path.Combine(parent, name, f)));
    }

    [Fact] // S1 (the failure backup.sh must avoid): rowcounts.before.tsv present but NOT listed: backup-put copies it, backup-get refuses the stored backup as unlisted
    public async Task S1_GivenRowcountsBeforeNotListed_WhenPutThenGet_ThenGetRefusesUnlisted()
    {
        var store = StoreCase.Create(StoreCase.Memory);
        await using var root = R18R2.Services(store);
        var (dir, files) = Folder("s0-unlisted", listBefore: false);
        var name = Path.GetFileName(dir);

        Assert.Equal(files.Count, await StorageMaintenance.PutBackupAsync(root, dir));
        var parent = R18R2.Scratch("s0-get-unlisted");
        var ex = await R18R2.RefusedAsync(() => StorageMaintenance.GetBackupAsync(root, name, parent), "backup-get of a backup with an unlisted rowcounts.before.tsv");
        Assert.Contains("rowcounts.before.tsv", ex.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(parent));
    }
}
