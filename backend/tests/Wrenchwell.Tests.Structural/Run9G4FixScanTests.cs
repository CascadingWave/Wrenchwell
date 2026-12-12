using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 9 Gate 4 fix loop (QA, red first): structural scan of L3 (gate4_cse_findings.md). Contract: app.record_is_closed(text, uuid) (M100,
/// SECURITY INVOKER) is granted to ww_app AND its default PUBLIC execute right is revoked by a migration (REVOKE EXECUTE ON FUNCTION
/// app.record_is_closed(text, uuid) FROM PUBLIC), the convention of the other Run 9 functions. M001 to M100 are frozen, so the revoke lives in a
/// new migration; the scan reads every migration SQL file. K759 (Orchestrator ruling): Clock:Fake:Enabled is turned on only by test code; no
/// appsettings*.json, launchSettings.json or C# file under backend/src sets it true (reading it is fine). Each scanner has a planted control.
/// </summary>
public sealed class Run9G4FixScanTests
{
    private static string Migrations => Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Data", "Migrations", "Sql");

    private static string StripSqlComments(string sql) => Regex.Replace(sql, @"--[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    /// <summary>True when the SQL text revokes the PUBLIC execute right of <paramref name="function"/> (any argument list spelling).</summary>
    public static bool RevokesPublic(string sql, string function) =>
        Regex.IsMatch(StripSqlComments(sql), @"REVOKE\s+(EXECUTE|ALL)(\s+PRIVILEGES)?\s+ON\s+FUNCTION\s+" + Regex.Escape(function) + @"\s*\([^)]*\)\s+FROM\s+PUBLIC",
            RegexOptions.IgnoreCase);

    [Fact] // L3: some migration revokes PUBLIC's execute right on app.record_is_closed(text, uuid)
    public void L3_GivenMigrations_WhenScanned_ThenRecordIsClosedRevokedFromPublic()
    {
        var files = Directory.EnumerateFiles(Migrations, "*.sql", SearchOption.AllDirectories).ToList();
        Assert.Contains(files, f => File.ReadAllText(f).Contains("app.record_is_closed", StringComparison.Ordinal)); // the function exists (M100)
        Assert.True(files.Any(f => RevokesPublic(File.ReadAllText(f), "app.record_is_closed")),
            "no migration has REVOKE EXECUTE ON FUNCTION app.record_is_closed(text, uuid) FROM PUBLIC (granted to ww_app in M100:349 without it)");
    }

    // ============================================================================ K759: Clock:Fake:Enabled is never on outside test code

    private static IEnumerable<string> Files(string root, params string[] patterns) =>
        patterns.SelectMany(p => Directory.EnumerateFiles(root, p, SearchOption.AllDirectories))
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj" or "node_modules"));

    /// <summary>
    /// True when a configuration or host text turns the fake time source on: a JSON "Clock": { "Fake": { "Enabled": true|"true" } } shape, a
    /// "Clock:Fake:Enabled" key or a Clock__Fake__Enabled variable set to true, or C# code assigning "true" to the key.
    /// </summary>
    public static bool EnablesFake(string text)
    {
        var t = Regex.Replace(text, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        if (Regex.IsMatch(t, @"""Clock(:|__)Fake(:|__)Enabled""\s*[:=,\]]\s*\]?\s*=?\s*""?true", RegexOptions.IgnoreCase)) return true;
        if (Regex.IsMatch(t, @"Clock(:|__)Fake(:|__)Enabled\s*=\s*""?true", RegexOptions.IgnoreCase)) return true;
        return Regex.IsMatch(t, @"""Fake""\s*:\s*\{[^{}]*""Enabled""\s*:\s*""?true", RegexOptions.IgnoreCase | RegexOptions.Singleline);
    }

    [Fact] // K759: no appsettings*.json, launchSettings.json or host/Program code under backend/src turns Clock:Fake:Enabled on (only test code does)
    public void K759_GivenSourceConfigAndHosts_WhenScanned_ThenFakeClockNeverEnabled()
    {
        var src = Path.Combine(RepoPaths.Backend, "src");
        var bad = Files(src, "appsettings*.json", "launchSettings.json", "*.cs").Where(f => EnablesFake(File.ReadAllText(f))).Select(f => Path.GetRelativePath(src, f)).ToList();
        Assert.True(bad.Count == 0, "Clock:Fake:Enabled is turned on outside test code in: " + string.Join(", ", bad));
    }

    [Fact] // K759 control: planted enabling texts are found; the read of the flag and a false value are not
    public void K759_Control_GivenPlanted_WhenScanned_ThenDetected()
    {
        Assert.True(EnablesFake("""{ "Clock": { "Fake": { "Enabled": true } } }"""));
        Assert.True(EnablesFake("""{ "environmentVariables": { "Clock__Fake__Enabled": "true" } }"""));
        Assert.True(EnablesFake("""cfg["Clock:Fake:Enabled"] = "true";"""));
        Assert.True(EnablesFake("""new Dictionary<string, string?> { ["Clock:Fake:Enabled"] = "true" }"""));
        Assert.False(EnablesFake("""if (string.Equals(cfg["Clock:Fake:Enabled"], "true", StringComparison.OrdinalIgnoreCase)) services.AddScoped<X>();"""));
        Assert.False(EnablesFake("""{ "Clock": { "Fake": { "Enabled": false } } }"""));
    }

    [Fact] // L3 control: a planted revoke is found; a commented one and a grant are not
    public void L3_Control_GivenPlanted_WhenScanned_ThenRevokeDetected()
    {
        Assert.True(RevokesPublic("REVOKE EXECUTE ON FUNCTION app.record_is_closed(text, uuid) FROM PUBLIC;", "app.record_is_closed"));
        Assert.True(RevokesPublic("revoke all on function app.record_is_closed (text,uuid) from public;", "app.record_is_closed"));
        Assert.False(RevokesPublic("-- REVOKE EXECUTE ON FUNCTION app.record_is_closed(text, uuid) FROM PUBLIC;", "app.record_is_closed"));
        Assert.False(RevokesPublic("GRANT EXECUTE ON FUNCTION app.record_is_closed(text, uuid) TO ww_app;", "app.record_is_closed"));
    }
}
