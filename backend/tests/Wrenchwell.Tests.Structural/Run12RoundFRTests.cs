using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 final-head fix round, structural half (QA, red first; head 1bf9ec85): work\fixitems_final.txt item 4 (LOW). The behaviour half is
/// Wrenchwell.Tests.Integration Run12/FR4AssetStatusLockOrderTests (guards: the out-of-site 404, the visible move, the stale row version,
/// cross-org). QA decisions (each lives here once; the Developer honours them or raises them):
/// FR4a. (red) AssetService.ChangeStatusAsync takes the row lock (FOR NO KEY UPDATE) only AFTER the visibility load (LoadAsync(id ...)): today
///       the lock is the first statement of the method (AssetService.Status.cs:25), before LoadAsync (line 31).
/// FR4b. (guard, sibling) the lock stays in ChangeStatusAsync (one status change of an asset at a time, SAF-60-AC6), and after the lock the
///       method reads the row afresh (a LoadAsync, a Reload, or a row_version read) so the row-version checks compare against the locked row.
/// Assumption: "or record as carried" (the item's alternative) is the Developer's ruling; FR4a is then withdrawn with the ruling cited.
/// Cross-organization: n/a (source checks).
/// </summary>
public sealed class Run12RoundFRTests
{
    private static string StatusText => File.ReadAllText(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Modules.Assets", "AssetService.Status.cs"));

    /// <summary>The body of ChangeStatusAsync: from its signature to the next public member.</summary>
    private static string ChangeStatus
    {
        get
        {
            var text = StatusText;
            var m = Regex.Match(text, @"public\s+async\s+Task<[^>]+>\s+ChangeStatusAsync\s*\(");
            Assert.True(m.Success, "AssetService.ChangeStatusAsync exists in AssetService.Status.cs");
            var next = text.IndexOf("\n    public ", m.Index + 1, StringComparison.Ordinal);
            var doc = text.IndexOf("/// <summary>", m.Index, StringComparison.Ordinal);
            var end = new[] { next, doc }.Where(i => i > 0).DefaultIfEmpty(text.Length).Min();
            return text[m.Index..end];
        }
    }

    [Fact] // FR4a (red): the row lock comes after the visibility load
    public void FR4_GivenStatusChange_ThenRowLockAfterVisibilityLoad()
    {
        var body = ChangeStatus;
        var load = body.IndexOf("LoadAsync(id", StringComparison.Ordinal);
        var lockAt = body.IndexOf("FOR NO KEY UPDATE", StringComparison.Ordinal);
        Assert.True(load > 0, "ChangeStatusAsync loads the asset under site visibility (LoadAsync(id ...))");
        Assert.True(lockAt > 0, "ChangeStatusAsync takes the row lock (FOR NO KEY UPDATE)");
        Assert.True(lockAt > load,
            $"FR4a: the row lock (FOR NO KEY UPDATE, at {lockAt}) is taken before the visibility load (LoadAsync, at {load}); an out-of-site caller holds it for the 404 path. Take it after LoadAsync and re-read the row version.");
    }

    [Fact] // FR4b (guard, sibling): the lock stays and the row is read afresh after it
    public void FR4_Sibling_GivenStatusChange_ThenLockKeptAndRowReadAfterIt()
    {
        var body = ChangeStatus;
        var lockAt = body.IndexOf("FOR NO KEY UPDATE", StringComparison.Ordinal);
        Assert.True(lockAt > 0, "FR4b: ChangeStatusAsync keeps the row lock (one status change of an asset at a time, SAF-60-AC6)");
        var after = body[lockAt..];
        Assert.True(Regex.IsMatch(after, @"LoadAsync\(|ReloadAsync|row_version|RowVersion\s*=\s*await"),
            "FR4b: after the lock ChangeStatusAsync reads the row afresh (LoadAsync, ReloadAsync or a row_version read) before comparing row versions");
    }
}
