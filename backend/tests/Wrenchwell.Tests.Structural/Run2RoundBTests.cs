namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 2 Round B structural checks, C-08 (release gate): the gate script exists and uses both the scan gate and the
/// restore-test evidence; the release runbook names both scripts; release evidence never lands in the repository.
/// </summary>
public sealed class Run2RoundBTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string PathOf(params string[] parts) => Path.Combine([RepoRoot, .. parts]);

    [Fact] // C-08: scripts/ops/release-gate.sh exists and references release-scan.sh and restore-test-evidence
    public void C08_GivenReleaseGateScript_WhenRead_ThenReferencesScanAndRestoreEvidence()
    {
        var path = PathOf("scripts", "ops", "release-gate.sh");
        Assert.True(File.Exists(path), "scripts/ops/release-gate.sh exists");
        var text = File.ReadAllText(path);
        Assert.Contains("release-scan.sh", text, StringComparison.Ordinal);
        Assert.Contains("restore-test-evidence", text, StringComparison.Ordinal);
    }

    [Fact] // C-08: the evidence writer and the PowerShell wrapper exist next to the gate
    public void C08_GivenOpsFolder_WhenListed_ThenEvidenceWriterAndWrapperExist()
    {
        Assert.True(File.Exists(PathOf("scripts", "ops", "restore-test-evidence.sh")), "scripts/ops/restore-test-evidence.sh exists");
        var ps1 = PathOf("scripts", "ops", "release-gate.ps1");
        Assert.True(File.Exists(ps1), "scripts/ops/release-gate.ps1 exists");
        Assert.Contains("release-gate.sh", File.ReadAllText(ps1), StringComparison.Ordinal); // a thin wrapper over the .sh
    }

    [Fact] // C-08: docs/runbooks/release.md exists and names release-gate.sh and restore-test-evidence.sh
    public void C08_GivenReleaseRunbook_WhenRead_ThenNamesGateAndEvidenceScripts()
    {
        var path = PathOf("docs", "runbooks", "release.md");
        Assert.True(File.Exists(path), "docs/runbooks/release.md exists");
        var text = File.ReadAllText(path);
        Assert.Contains("release-gate.sh", text, StringComparison.Ordinal);
        Assert.Contains("restore-test-evidence.sh", text, StringComparison.Ordinal);
    }

    [Fact] // C-08: .gitignore excludes release-evidence/
    public void C08_GivenGitignore_WhenRead_ThenReleaseEvidenceExcluded()
    {
        var lines = File.ReadAllLines(PathOf(".gitignore")).Select(l => l.Trim());
        Assert.Contains(lines, l => l is "release-evidence/" or "/release-evidence/");
    }
}
