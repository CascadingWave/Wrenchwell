namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R1f (QA, red first; forks F629, F630): the frontend draws pack record layouts from the API's <c>layout</c> (GET /pack-records/types,
/// GET /pack-records/{id}), never from a hand copy. The hand copy frontend/src/app/features/pack-records/pack-layouts.ts (KNOWN_LAYOUTS,
/// layoutFields, entryKinds) is retired. QA decision: this is checked here (a source scan of frontend/src) rather than in a vitest spec, because
/// the Angular unit-test builder bundles specs with esbuild for the browser (no import.meta.glob, no node:fs), and a scan never skips.
/// </summary>
public sealed class Run12RoundR1fTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string FrontendSrc => Path.Combine(RepoRoot, "frontend", "src");

    [Fact] // F630: the hand copy of the shipped layouts is gone
    public void F630_PackLayoutsHandCopy_DoesNotExist()
    {
        Assert.True(Directory.Exists(FrontendSrc), $"frontend/src not found at {FrontendSrc}: the scan must run on every build");
        var copy = Path.Combine(FrontendSrc, "app", "features", "pack-records", "pack-layouts.ts");
        Assert.False(File.Exists(copy), $"{copy} still exists: the screens draw the layout the API answers (F629), never a mirrored copy (F630)");
    }

    [Fact] // F630: no frontend source imports the hand copy or names its mirror (specs included: a spec importing it keeps it alive)
    public void F630_NoFrontendSource_ImportsPackLayoutsOrKnownLayouts()
    {
        Assert.True(Directory.Exists(FrontendSrc), $"frontend/src not found at {FrontendSrc}");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(FrontendSrc, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".html", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            foreach (var marker in new[] { "/pack-layouts'", "/pack-layouts\"", "KNOWN_LAYOUTS" })
            {
                if (text.Contains(marker, StringComparison.Ordinal)) offenders.Add($"{Path.GetRelativePath(RepoRoot, file)}: {marker}");
            }
        }

        Assert.True(offenders.Count == 0, "the layout comes from the API (F629); these sources still use the hand copy (F630):\n" + string.Join("\n", offenders));
    }
}
