using System.Text;
using Wrenchwell.Hosting;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 Gate 4 code review round 1 (CR1), integration layer. QA, red first; the Developer fixes afterwards.
/// CR1-10 files-archive (StorageMaintenance.ArchiveFilesAsync) leaves nothing behind when it stops: an object whose bytes differ from its
///        row's SHA-256 stops the archive, and afterwards the --out path does not exist (no partial tar an operator could mistake for a
///        good archive, and nothing else is left in the output folder); after the object is put right, a retry with the SAME path succeeds.
/// The store is the in-memory double (StoreCase.Memory) behind the Tools' service provider (R18R2.Services); data are synthetic; scratch
/// under dev_scratch\qa\r18r2.
/// </summary>
public sealed class Run18Gate4ReviewFixTests(TestDatabase fx)
{
    private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

    [Fact] // CR1-10: a failed archive leaves no tar at --out (nor anything else in its folder); a retry with the same path after the fix succeeds
    public async Task CR1_10_GivenObjectWithWrongBytes_WhenArchiveFails_ThenNoPartialTarAndRetrySucceeds()
    {
        var store = StoreCase.Create(StoreCase.Memory);
        await using var root = R18R2.Services(store);
        var good = Text($"R18 CR1-10 {Guid.NewGuid()} (synthetic)");
        var (_, key) = await R18R2.StoreFileAsync(fx, root, fx.Alpha.OrgId, "r18cr1-10.txt", good);
        await R18R2.PreloadFromLocalAsync(fx, store);
        store.PlantFile(key, Text("bytes changed in the store after the row was written (synthetic)"));

        var folder = R18R2.Scratch("cr1-10");
        var tar = Path.Combine(folder, "files.tar");
        var ex = await R18R2.RefusedAsync(() => StorageMaintenance.ArchiveFilesAsync(root, tar), "archive of a changed object");
        Assert.True(ex.Message.Contains(key, StringComparison.Ordinal), $"the refusal names the key: {ex.Message}");

        Assert.False(File.Exists(tar), "a failed files-archive leaves no (partial) tar at the --out path");
        var left = Directory.GetFileSystemEntries(folder);
        Assert.True(left.Length == 0, "a failed files-archive leaves nothing in the output folder: " + string.Join(", ", left.Select(Path.GetFileName)));

        // put the object right; the same --out path is accepted and the archive completes
        store.PlantFile(key, good);
        int count;
        try
        {
            count = await StorageMaintenance.ArchiveFilesAsync(root, tar);
        }
        catch (IOException io)
        {
            Assert.Fail($"a retry with the same --out path after a failed archive succeeds (nothing was left behind): {io.Message}");
            return;
        }

        var entries = await R18R2.ReadTarAsync(tar);
        Assert.Equal(entries.Count, count);
        Assert.True(entries.TryGetValue(key, out var got), $"the retried tar holds {key}");
        Assert.Equal(good, got);
    }
}
