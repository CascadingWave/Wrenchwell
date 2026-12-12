using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 2 Round C structural checks, C-10 (CI pipeline, no GitHub run, no spend): ONE ordered step list
/// (scripts/ci/steps.txt) run by scripts/ci/run-steps.sh, used unchanged by the GitHub workflow (manual trigger only, actions
/// pinned by commit SHA, no secrets) and by the local wrappers scripts/dev/ci-local.sh / ci-local.ps1, which carry no step
/// command of their own. C-02: the "Passkeys are not available in this version" text is gone from the frontend.
/// </summary>
public sealed class Run2RoundCTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string PathOf(params string[] parts) => Path.Combine([RepoRoot, .. parts]);

    private static string Read(params string[] parts)
    {
        var path = PathOf(parts);
        Assert.True(File.Exists(path), $"{string.Join('/', parts)} exists");
        return File.ReadAllText(path);
    }

    private static string Workflow => Read(".github", "workflows", "ci.yml");

    /// <summary>The top-level "on:" block of the workflow (the lines indented under it, or an inline value).</summary>
    private static string OnBlock(string yml)
    {
        var lines = yml.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
        var i = Array.FindIndex(lines, l => Regex.IsMatch(l, "^(on|\"on\"|'on'):"));
        Assert.True(i >= 0, "ci.yml has a top-level on: key");
        var block = new List<string> { lines[i] };
        for (var j = i + 1; j < lines.Length && (lines[j].Length == 0 || char.IsWhiteSpace(lines[j][0]) || lines[j].TrimStart().StartsWith('#')); j++) block.Add(lines[j]);
        return string.Join('\n', block);
    }

    private static string[] StepLines => [.. Read("scripts", "ci", "steps.txt").Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n')
        .Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#'))];

    [Fact] // C-10: .github/workflows/ci.yml exists and its on: has workflow_dispatch only (no push, pull_request or schedule)
    public void C10_GivenWorkflow_WhenTriggersRead_ThenWorkflowDispatchOnly()
    {
        var on = OnBlock(Workflow);
        Assert.Contains("workflow_dispatch", on, StringComparison.Ordinal);
        foreach (var other in new[] { "push", "pull_request", "pull_request_target", "schedule", "workflow_run", "repository_dispatch", "release", "merge_group" })
        {
            Assert.False(Regex.IsMatch(on, $@"(^|[\s\[,]){other}\s*[:,\]]?\s*($|[\s,\]])", RegexOptions.Multiline), $"on: does not include {other}");
        }
    }

    [Fact] // C-10: every uses: is pinned by a full 40-hex commit SHA (no @v4 tags, no branches)
    public void C10_GivenWorkflow_WhenUsesRead_ThenEveryActionPinnedByFullSha()
    {
        var uses = Regex.Matches(Workflow, @"^\s*-?\s*uses:\s*['""]?([^'""\s#]+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(uses);
        foreach (var u in uses)
        {
            Assert.True(u.StartsWith("./", StringComparison.Ordinal) || Regex.IsMatch(u, "^[^@]+@[0-9a-f]{40}$"), $"uses: {u} is pinned by a 40-hex commit SHA");
        }
    }

    [Fact] // C-10: no secrets. reference; the job runs scripts/ci/run-steps.sh scripts/ci/steps.txt; postgres 18 on host port 5435; isolation artifact
    public void C10_GivenWorkflow_WhenRead_ThenNoSecretsRunsTheOneStepListAndPostgresOn5435()
    {
        var yml = Workflow;
        Assert.DoesNotContain("secrets.", yml, StringComparison.Ordinal);
        Assert.Contains("bash scripts/ci/run-steps.sh scripts/ci/steps.txt", yml, StringComparison.Ordinal);
        Assert.Contains("postgres:18", yml, StringComparison.Ordinal);
        Assert.Matches(@"['""]?5435:5432['""]?", yml);
        Assert.Contains("ubuntu-latest", yml, StringComparison.Ordinal);
        Assert.Matches(@"uses:\s*actions/upload-artifact@[0-9a-f]{40}", yml);
        Assert.DoesNotContain("playwright", yml, StringComparison.OrdinalIgnoreCase);
    }

    [Theory] // C-10: the local wrappers call the one step list and carry no step command of their own
    [InlineData("ci-local.sh")]
    [InlineData("ci-local.ps1")]
    public void C10_GivenLocalWrapper_WhenRead_ThenCallsRunStepsWithStepsTxtAndNoOwnStep(string file)
    {
        var text = Read("scripts", "dev", file);
        Assert.Contains("scripts/ci/run-steps.sh", text.Replace('\\', '/'), StringComparison.Ordinal);
        Assert.Contains("scripts/ci/steps.txt", text.Replace('\\', '/'), StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet test", text, StringComparison.Ordinal);
        Assert.False(Regex.IsMatch(text, @"\bnpm\b"), $"{file} does not mention npm");
        foreach (var arg in new[] { "--db-name", "--secrets-dir", "--super-password-file", "--files-root", "--keys-dir", "--results" })
        {
            Assert.Contains(arg, text, StringComparison.Ordinal);
        }
    }

    [Fact] // C-10: steps.txt has the required step ids in order, each line "<id> | <description> | <command>"
    public void C10_GivenStepsTxt_WhenParsed_ThenRequiredStepsInOrderAndWellFormed()
    {
        var lines = StepLines;
        Assert.All(lines, l => Assert.True(l.Split('|').Length >= 3 && l.Split('|')[0].Trim().Length > 0 && l.Split('|')[2].Trim().Length > 0, $"step line well formed: {l}"));
        var ids = lines.Select(l => l.Split('|')[0].Trim()).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        var required = new[]
        {
            "restore", "build-backend", "test-unit", "test-structural", "test-integration", "test-isolation", "frontend-install", "frontend-build",
            "frontend-test", "release-scan-harness", "release-gate-harness", "newer-backup-refusal", "egress-scan",
        };
        var positions = required.Select(r => (r, ids.IndexOf(r))).ToList();
        Assert.All(positions, p => Assert.True(p.Item2 >= 0, $"steps.txt has step {p.r}"));
        Assert.True(positions.Select(p => p.Item2).SequenceEqual(positions.Select(p => p.Item2).OrderBy(x => x)), "required steps appear in the stated order: " + string.Join(", ", ids));
    }

    [Fact] // C-10: the isolation step uses FullyQualifiedName~Isolation and is followed by a check that NC1 and NC2 ran; integration excludes isolation; no E2E
    public void C10_GivenStepsTxt_WhenRead_ThenIsolationStepNegativeControlCheckAndNoPlaywright()
    {
        var lines = StepLines;
        var ids = lines.Select(l => l.Split('|')[0].Trim()).ToList();
        string Cmd(string id) => string.Join('|', lines[ids.IndexOf(id)].Split('|').Skip(2));

        var iso = ids.IndexOf("test-isolation");
        Assert.True(iso >= 0, "test-isolation step");
        Assert.Contains("FullyQualifiedName~Isolation", Cmd("test-isolation"), StringComparison.Ordinal);
        Assert.Contains("FullyQualifiedName!~Isolation", Cmd("test-integration"), StringComparison.Ordinal);
        var after = lines.Skip(iso + 1).ToList();
        Assert.Contains(after, l => l.Contains("NC1", StringComparison.Ordinal) && l.Contains("NC2", StringComparison.Ordinal));
        Assert.Contains("npm ci", Cmd("frontend-install"), StringComparison.Ordinal);
        Assert.Contains("scripts/ops/tests/release-scan.test.sh", Cmd("release-scan-harness"), StringComparison.Ordinal);
        Assert.Contains("scripts/ops/tests/release-gate.test.sh", Cmd("release-gate-harness"), StringComparison.Ordinal);
        Assert.Contains("scripts/ops/tests/newer-backup-refusal.test.sh", Cmd("newer-backup-refusal"), StringComparison.Ordinal);
        Assert.All(lines, l => Assert.DoesNotContain("playwright", l, StringComparison.OrdinalIgnoreCase));
        Assert.All(lines, l => Assert.DoesNotContain("e2e", l.Split('|').Skip(2).FirstOrDefault() ?? string.Empty, StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // C-10: the runner and its harness exist
    public void C10_GivenCiFolder_WhenListed_ThenRunnerAndHarnessExist()
    {
        Assert.True(File.Exists(PathOf("scripts", "ci", "run-steps.sh")), "scripts/ci/run-steps.sh exists");
        Assert.True(File.Exists(PathOf("scripts", "ci", "tests", "run-steps.test.sh")), "scripts/ci/tests/run-steps.test.sh exists");
    }

    [Fact] // C-02 (addendum 3.7): the v1 text "Passkeys are not available in this version" is gone from the frontend sources
    public void C02_GivenFrontendSources_WhenSearched_ThenPasskeyUnavailableTextGone()
    {
        var hits = Directory.EnumerateFiles(PathOf("frontend", "src"), "*.ts", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("Passkeys are not available in this version", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(RepoRoot, f)).ToList();
        Assert.True(hits.Count == 0, "still present in: " + string.Join(", ", hits));
    }
}
