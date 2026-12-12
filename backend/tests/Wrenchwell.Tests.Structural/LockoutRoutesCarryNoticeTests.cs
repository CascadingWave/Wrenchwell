using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R1b (QA, red first): every route under safety/procedures and safety/lockout carries data.noticeCode (SAF-12 AC3; spec 6: one lazy
/// safety.routes.ts parent; F514), the ww-pack-notice component exists, and the Safety screen strings (core/strings/safety.ts) never claim
/// compliance (SAF-12 wording guard, O6). QA seam R1: each route entry whose path starts with "procedures" or "lockout" (relative to the safety
/// parent, or with the "safety/" prefix) carries noticeCode in its own route object, the text from its "path:" to the next "path:"; a flat list
/// (procedures, procedures/:id, procedures/:id/print) or a parent with data.noticeCode before its children both satisfy it. The checkers have
/// planted controls.
/// </summary>
public sealed partial class LockoutRoutesCarryNoticeTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string App => Path.Combine(RepoRoot, "frontend", "src", "app");

    private static readonly string[] Forbidden = ["compliant", "complies", "certified compliant"];

    [GeneratedRegex(@"path\s*:\s*['""`]([^'""`]*)['""`]", RegexOptions.CultureInvariant)]
    private static partial Regex PathEntry();

    [GeneratedRegex(@"'(?:[^'\\\n]|\\.)*'|""(?:[^""\\\n]|\\.)*""|`(?:[^`\\]|\\.)*`", RegexOptions.CultureInvariant)]
    private static partial Regex StringLiteral();

    private static string StripComments(string ts) => Regex.Replace(ts, @"(?<![:'""`])//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> Files(string pattern) =>
        Directory.EnumerateFiles(App, pattern, SearchOption.AllDirectories).Where(f => !f.Contains("node_modules", StringComparison.OrdinalIgnoreCase));

    /// <summary>The route paths under procedures or lockout whose route object does not carry noticeCode (R1).</summary>
    public static List<string> MissingNotice(string routesText)
    {
        var text = StripComments(routesText);
        var matches = PathEntry().Matches(text);
        var missing = new List<string>();
        for (var i = 0; i < matches.Count; i++)
        {
            var path = matches[i].Groups[1].Value.TrimStart('/');
            if (path.StartsWith("safety/", StringComparison.Ordinal)) path = path["safety/".Length..];
            if (!(path.StartsWith("procedures", StringComparison.Ordinal) || path.StartsWith("lockout", StringComparison.Ordinal))) continue;
            var end = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
            var block = text[matches[i].Index..end];
            if (!block.Contains("noticeCode", StringComparison.Ordinal)) missing.Add(path);
        }

        return missing;
    }

    private static string SafetyRoutes()
    {
        var files = Files("safety.routes.ts").ToList();
        Assert.True(files.Count == 1, $"one lazy safety.routes.ts parent (spec 6): found {files.Count}");
        return File.ReadAllText(files[0]);
    }

    [Fact] // SAF-12-AC3: every route under safety/procedures (list, detail, print) and safety/lockout carries data.noticeCode
    public void SAF12_AC3_GivenSafetyRoutes_WhenScanned_ThenEveryProcedureAndLockoutRouteCarriesNoticeCode()
    {
        var routes = SafetyRoutes();
        var paths = PathEntry().Matches(StripComments(routes)).Select(m => m.Groups[1].Value).ToList();
        Assert.Contains(paths, p => p.TrimStart('/').Replace("safety/", string.Empty, StringComparison.Ordinal).StartsWith("procedures", StringComparison.Ordinal));
        Assert.Contains(paths, p => p.Contains("print", StringComparison.Ordinal));
        var missing = MissingNotice(routes);
        Assert.True(missing.Count == 0, "routes without data.noticeCode: " + string.Join(", ", missing));
    }

    [Fact] // SAF-12-AC3: a route added under safety/procedures without noticeCode fails the check (planted control); the same route with it passes
    public void SAF12_AC3_GivenPlantedRouteWithoutNoticeCode_WhenScanned_ThenFound()
    {
        const string planted = """
            export const SAFETY_ROUTES: Routes = [
              { path: 'procedures', loadComponent: () => import('./procedure-list').then(m => m.ProcedureList), data: { noticeCode: 'energy_control_applicability' } },
              { path: 'procedures/:id/history', loadComponent: () => import('./procedure-history').then(m => m.ProcedureHistory), data: { title: 'History' } },
              { path: 'lockout', loadComponent: () => import('./lockout-list').then(m => m.LockoutList) },
              { path: 'no-procedure', loadComponent: () => import('./no-procedure').then(m => m.NoProcedure) },
            ];
            """;
        Assert.Equal(["procedures/:id/history", "lockout"], MissingNotice(planted));
        Assert.Empty(MissingNotice(planted.Replace("data: { title: 'History' }", "data: { title: 'History', noticeCode: 'energy_control_applicability' }", StringComparison.Ordinal)
            .Replace("m.LockoutList) }", "m.LockoutList), data: { noticeCode: 'energy_control_applicability' } }", StringComparison.Ordinal)));
    }

    [Fact] // SAF-12 design: the notice component ww-pack-notice exists (lazy, in the safety route family)
    public void SAF12_AC3_GivenFrontend_WhenScanned_ThenPackNoticeComponentExists()
    {
        var component = Files("*.ts").FirstOrDefault(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal)
            && File.ReadAllText(f).Contains("selector: 'ww-pack-notice'", StringComparison.Ordinal));
        Assert.True(component is not null, "a component with selector 'ww-pack-notice' exists");
        Assert.Contains($"{Path.DirectorySeparatorChar}safety{Path.DirectorySeparatorChar}", component!, StringComparison.Ordinal);
    }

    /// <summary>The string literals of a TypeScript file (comments removed) that carry a claim word.</summary>
    public static List<string> ClaimLiterals(string ts) =>
        [.. StringLiteral().Matches(StripComments(ts)).Select(m => m.Value).Where(s => Forbidden.Any(w => s.Contains(w, StringComparison.OrdinalIgnoreCase)))];

    [Fact] // SAF-12 wording guard (O6): the Safety screen strings exist in core/strings/safety.ts and never say "compliant", "complies" or "certified compliant"; the re-confirmation line reads "Notice version {..} effective {..}: confirm"
    public void SAF12_Wording_GivenSafetyStrings_WhenScanned_ThenNoClaimWord()
    {
        var file = Path.Combine(App, "core", "strings", "safety.ts");
        Assert.True(File.Exists(file), "core/strings/safety.ts holds the Safety strings (spec 6)");
        var text = File.ReadAllText(file);
        var claims = ClaimLiterals(text);
        Assert.True(claims.Count == 0, "claim words in Safety strings: " + string.Join(", ", claims));
        Assert.Matches(@"Notice version \{\w+\} effective \{\w+\}: confirm", text);
    }

    [Fact] // the wording checker can fail (planted control) and ignores comments
    public void SAF12_Wording_GivenPlantedStrings_WhenScanned_ThenClaimFoundCommentIgnored()
    {
        const string planted = """
            /** Word rules: never "compliant". */
            export const S = { ok: 'The product records and reminds.', bad: 'Your site is compliant.', worse: "It complies with the rule" };
            """;
        Assert.Equal(2, ClaimLiterals(planted).Count);
        Assert.Empty(ClaimLiterals("// never compliant\nexport const S = { ok: 'Wrenchwell records information and does not certify compliance or decide applicability' };"));
    }
}
