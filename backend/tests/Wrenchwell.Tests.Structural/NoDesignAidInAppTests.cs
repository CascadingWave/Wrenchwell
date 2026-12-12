using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// UI Standard v2 rule 9.9 (UX1 contract "Item 9"): mockup banners, "States shown" notes, sample role switchers and any
/// other design aid never appear in the built app. The source scan of frontend/src never skips; the production build
/// (frontend/dist) is scanned when it exists. A control proves the scanner flags each marker.
/// </summary>
/// <remarks>
/// contract assumption: the phrases are matched case-insensitively as whole words ("Viewing as" is a design-aid label, but
/// the product sentence "Your role does not include viewing assets." is not a finding); 'mock-aid' is matched
/// case-sensitively anywhere (class names such as ww-mock-aid included).
/// </remarks>
public sealed partial class NoDesignAidInAppTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] SkippedDirs = ["node_modules", ".angular"];

    /// <summary>The case-sensitive class marker of the mockups' design-aid elements.</summary>
    [GeneratedRegex(@"mock-aid")]
    private static partial Regex MockAid();

    /// <summary>The design-aid phrases of the mockups (case-insensitive, whole words).</summary>
    [GeneratedRegex(@"(?i)(?<![A-Za-z])(States shown|Mockup:|Viewing as|Sample role|Design aid|Try it:)(?![A-Za-z])")]
    private static partial Regex Phrase();

    public static List<string> Findings(string text, string file)
    {
        var found = new List<string>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            foreach (var m in MockAid().Matches(lines[i]).Concat(Phrase().Matches(lines[i])))
            {
                found.Add($"{file}:{i + 1}: {m.Value}");
            }
        }

        return found;
    }

    private static IEnumerable<string> Files(string root, Func<string, bool> include) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(include)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => SkippedDirs.Contains(s, StringComparer.OrdinalIgnoreCase)));

    private static bool IsSource(string f) =>
        Path.GetExtension(f).ToLowerInvariant() is ".ts" or ".html" or ".css" or ".scss"
        && !f.EndsWith(".spec.ts", StringComparison.OrdinalIgnoreCase);

    [Fact] // 9.9: no design aid in frontend/src (all .ts, .html, .css, .scss except *.spec.ts); never skipped
    public void Rule9_9_GivenFrontendSource_WhenScanned_ThenNoDesignAid()
    {
        var src = Path.Combine(RepoRoot, "frontend", "src");
        Assert.True(Directory.Exists(src), $"frontend/src not found at {src}: the design-aid scan must run on every build");
        var files = Files(src, IsSource).ToList();
        Assert.True(files.Count >= 50, $"expected the frontend source tree, found {files.Count} files");
        var findings = files.SelectMany(f => Findings(File.ReadAllText(f), Path.GetRelativePath(RepoRoot, f))).ToList();
        Assert.True(findings.Count == 0, "Design aids found in the app source (UI Standard 9.9): " + string.Join("; ", findings));
    }

    [Fact] // 9.9: no design aid in the production build (frontend/dist), when it exists
    public void Rule9_9_GivenProductionBuild_WhenScanned_ThenNoDesignAid()
    {
        var dist = Path.Combine(RepoRoot, "frontend", "dist");
        if (!Directory.Exists(dist))
        {
            Assert.Skip("frontend/dist does not exist: run `npx ng build` in frontend/ first; the source half of the scan runs in Rule9_9_GivenFrontendSource_WhenScanned_ThenNoDesignAid.");
        }

        var built = Files(dist, f => Path.GetExtension(f).ToLowerInvariant() is ".js" or ".mjs" or ".html" or ".css").ToList();
        Assert.True(built.Count >= 3, $"expected the production web build in frontend/dist, found {built.Count} files");
        var findings = built.SelectMany(f => Findings(File.ReadAllText(f), Path.GetRelativePath(RepoRoot, f))).ToList();
        Assert.True(findings.Count == 0, "Design aids found in the production build (UI Standard 9.9): " + string.Join("; ", findings));
    }

    [Fact] // control: each marker is flagged with file and line; ordinary product wording is not
    public void Rule9_9_GivenDesignAidSamples_WhenScanned_ThenEachFlaggedWithLine()
    {
        const string sample = """
            <div class="ww-mock-aid">Mockup: scr-ast-asset-list</div>
            <p>States shown: empty, loading, error</p>
            <label>Viewing as <select><option>Sample role: Planner</option></select></label>
            <aside>Design aid - not part of the app</aside>
            <p>TRY IT: click a row</p>
            <p>viewing as planner</p>
            """;
        var f = Findings(sample, "probe.html");
        Assert.Equal(8, f.Count);
        Assert.Contains("probe.html:1: mock-aid", f);
        Assert.Contains("probe.html:1: Mockup:", f);
        Assert.Contains("probe.html:2: States shown", f);
        Assert.Contains("probe.html:3: Viewing as", f);
        Assert.Contains("probe.html:3: Sample role", f);
        Assert.Contains("probe.html:4: Design aid", f);
        Assert.Contains("probe.html:5: TRY IT:", f);
        Assert.Contains("probe.html:6: viewing as", f);

        const string clean = """
            deniedBody: 'Your role does not include viewing assets.',
            <div class="Mock-Aid-free">The mockup shows the table.</div>
            const tryIt = 'Try it again';
            """;
        Assert.Empty(Findings(clean, "clean.ts"));
    }
}
