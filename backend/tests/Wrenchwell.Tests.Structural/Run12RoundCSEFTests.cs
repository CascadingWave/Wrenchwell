using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 Gate 4 Compliance/Security fix loop, structural half (QA30 writer F, red first; head 3b26a0b9): cse_report.md CSE-30 under ruling
/// F1065 ("the production pack switch accepts signed content only; unsigned folder loading is allowed only by the development seeder/tooling
/// path and refused through the API"). The Tools command and its configuration are not drivable from the integration host (no process is
/// started by tests), hence source checks. QA decisions (each lives here once; the Developer honours them or raises them):
/// S30a. (red) PackCommands.LoadAsync no longer loads the configured Packs:Folder unsigned unconditionally: the folder branch either goes
///       through signed verification (ImportSignedAsync) or is allowed only behind an explicit development/tooling allowance (a name containing
///       Development, AllowUnsigned, Unsigned, DevSeed, Seeder or Tooling) - red today: the configured folder is added to the unsigned loop.
/// S30b. (guard, sibling) The shipped content (ShippedRoot) still loads through LoadFolderAsync (shipped packs stay unsigned, S2).
/// S30c. (guard, sibling) No API source calls IPackContentLoader.LoadFolderAsync (unsigned folder loading is never reachable over HTTP).
/// Cross-organization: n/a (platform content; the loader writes the catalog, which has no organization).
/// </summary>
public sealed class Run12RoundCSEFTests
{
    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoPaths.Backend, "src" }.Concat(parts).ToArray()));

    private static string Method(string text, string name)
    {
        var m = Regex.Match(text, @"\b(Task|Task<[^>]+>|void)\s+" + Regex.Escape(name) + @"\s*\(");
        Assert.True(m.Success, $"the method {name} exists");
        var open = text.IndexOf('{', m.Index);
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[m.Index..(i + 1)];
        }

        return text[m.Index..];
    }

    private static string LoadBody => Method(Src("Wrenchwell.Tools", "PackCommands.cs"), "LoadAsync");

    [Fact] // S30a (red): the configured Packs:Folder is loaded signed, or unsigned only behind an explicit development/tooling allowance
    public void CSE30_GivenConfiguredPackFolder_WhenLoaded_ThenSignedOrDevelopmentOnly()
    {
        var body = LoadBody;
        Assert.Contains("Packs:Folder", body, StringComparison.Ordinal);
        var signed = body.Contains("ImportSignedAsync", StringComparison.Ordinal);
        var gated = Regex.IsMatch(body, "Development|AllowUnsigned|Unsigned|DevSeed|Seeder|Tooling");
        Assert.True(signed || gated,
            "S30a (F1065, CSE-30): PackCommands.LoadAsync loads the configured Packs:Folder unsigned in any mode; it must verify a signature or be allowed only on the development/tooling path:\n" + body);
    }

    [Fact] // S30b (guard, sibling): the shipped content still loads through the one loader
    public void CSE30_Sibling_GivenShippedContent_WhenLoaded_ThenStillLoadedThroughLoader()
    {
        var body = LoadBody;
        Assert.Contains("ShippedRoot", body, StringComparison.Ordinal);
        Assert.Contains("LoadFolderAsync", body, StringComparison.Ordinal);
    }

    [Fact] // S30c (guard, sibling): no API source loads a pack folder (unsigned loading is refused through the API by having no route)
    public void CSE30_Sibling_GivenApiSources_ThenNoFolderLoad()
    {
        var offenders = Directory.GetDirectories(Path.Combine(RepoPaths.Backend, "src"), "Wrenchwell.Api*")
            .SelectMany(d => Directory.GetFiles(d, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("LoadFolderAsync", StringComparison.Ordinal)).ToList();
        Assert.True(offenders.Count == 0, "S30c: an API source loads a pack folder: " + string.Join(", ", offenders));
    }
}
