namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 2 Round D structural checks, C-01 (SAML 2.0, decision D1: metadata is pasted, never fetched; SAML makes no outbound call at
/// sign-in). The SAML implementation is the Identity module source that uses the ITfoxtec library; it lives in its own file(s),
/// apart from the OpenID Connect client (Federation.cs, which uses HttpClient by design), and none of it uses an HTTP client.
/// The "SAML 2.0 is not available in this version" statement is gone from the product.
/// </summary>
public sealed class Run2RoundDTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] HttpMarkers = ["HttpClient", "IHttpClientFactory", "GetAsync(", "GetStringAsync(", "SendAsync(", "WebClient", "HttpWebRequest", "WebRequest.Create"];

    private static List<string> SamlSources()
    {
        var root = Path.Combine(RepoPaths.Backend, "src");
        return [.. Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("ITfoxtec", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];
    }

    [Fact] // C-01 (D1): the SAML code path makes no HTTP call: the source files using ITfoxtec exist and contain no HTTP client use
    public void C01_GivenSamlSources_WhenRead_ThenNoHttpClientUse()
    {
        var files = SamlSources();
        Assert.True(files.Count > 0, "the SAML implementation (source using ITfoxtec.Identity.Saml2) exists under backend/src");
        foreach (var f in files)
        {
            var text = File.ReadAllText(f);
            var found = HttpMarkers.Where(m => text.Contains(m, StringComparison.Ordinal)).ToList();
            Assert.True(found.Count == 0, $"{Path.GetRelativePath(RepoPaths.Backend, f)} uses {string.Join(", ", found)}");
        }

        // the OIDC client file is not where SAML lives (it calls the token endpoint by design)
        Assert.DoesNotContain(files, f => Path.GetFileName(f) == "Federation.cs");
    }

    [Fact] // C-01 supersedes PLT-14 AC5: the "SAML 2.0 is not available" text is gone from the backend and the frontend
    public void C01_GivenProductSources_WhenSearched_ThenSamlNotAvailableTextIsGone()
    {
        var hits = new List<string>();
        foreach (var (dir, pattern) in new[] { (Path.Combine(RepoPaths.Backend, "src"), "*.cs"), (Path.Combine(RepoRoot, "frontend", "src"), "*.ts") })
        {
            foreach (var f in Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories))
            {
                if (f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal) || f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
                if (f.EndsWith(".spec.ts", StringComparison.Ordinal)) continue;
                if (File.ReadAllText(f).Contains("SAML 2.0 is not available", StringComparison.Ordinal)) hits.Add(Path.GetRelativePath(RepoRoot, f));
            }
        }

        Assert.Empty(hits);
    }
}
