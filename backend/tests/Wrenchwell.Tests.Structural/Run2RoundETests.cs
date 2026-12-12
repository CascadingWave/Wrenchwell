using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 2 Round E structural checks, AST-30 / INV-29 custody (FunctionalSpec_Wrenchwell_Custody_v1).
/// 1. The overdue job runs every cycle: OrganizationJobs.RunCycleAsync calls CustodyOverdueJobs (spec section 7).
/// 2. The custody form keys of the mockups (ast-custody-filter, ast-custody-checkout, ast-custody-checkin) are defined once, as
///    constants in frontend/src/app/features/assets/custody-forms.ts (QA assumption of the file path, Round E brief), and no
///    other app source repeats the string (UX1 OF1: one constant per form, never repeated as a string).
/// 3. Custody records have no DELETE and no PUT route (spec section 9: "No DELETE and no PUT on a record").
/// 4. (C-01 docs-pass defect) RunCycleAsync calls SamlReplayPurgeJobs, which purges expired app.saml_assertion_seen rows.
/// </summary>
public sealed class Run2RoundETests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static bool Generated(string f) =>
        f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    [Fact] // AST-30 spec 7: OrganizationJobs.RunCycleAsync runs the custody overdue job for each organization
    public void Custody_Job_GivenOrganizationJobs_WhenRead_ThenRunCycleCallsCustodyOverdueJobs()
    {
        var text = File.ReadAllText(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Hosting", "OrganizationJobs.cs"));
        var start = text.IndexOf("public async Task RunCycleAsync", StringComparison.Ordinal);
        Assert.True(start >= 0, "RunCycleAsync not found in OrganizationJobs.cs");
        var end = text.IndexOf("\n    public ", start + 10, StringComparison.Ordinal);
        var body = end > start ? text[start..end] : text[start..];
        Assert.Contains("CustodyOverdueJobs", body, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Hosting", "CustodyOverdueJobs.cs"))
            || Directory.EnumerateFiles(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Hosting"), "*.cs").Any(f => File.ReadAllText(f).Contains("class CustodyOverdueJobs", StringComparison.Ordinal)),
            "class CustodyOverdueJobs exists in Wrenchwell.Hosting");
    }

    [Fact] // C-01 docs-pass defect (M027, Identity addendum 2.4): OrganizationJobs.RunCycleAsync purges expired SAML replay rows through SamlReplayPurgeJobs
    public void SamlPurge_GivenOrganizationJobs_WhenRead_ThenRunCycleCallsSamlReplayPurgeJobs()
    {
        var text = File.ReadAllText(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Hosting", "OrganizationJobs.cs"));
        var start = text.IndexOf("public async Task RunCycleAsync", StringComparison.Ordinal);
        Assert.True(start >= 0, "RunCycleAsync not found in OrganizationJobs.cs");
        var end = text.IndexOf("\n    public ", start + 10, StringComparison.Ordinal);
        var body = end > start ? text[start..end] : text[start..];
        Assert.Contains("SamlReplayPurgeJobs", body, StringComparison.Ordinal);
        Assert.Contains(Directory.EnumerateFiles(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Hosting"), "*.cs"),
            f => File.ReadAllText(f).Contains("class SamlReplayPurgeJobs", StringComparison.Ordinal));
    }

    [Fact] // INV-29-AC4 "one feature, not two": one custody table (app.custody_record, M028), no tool table, the item key points at app.asset only, one /custody endpoints file
    public void INV29_AC4_GivenMigrationsAndEndpoints_WhenListed_ThenOneCustodyTableNoToolTableAssetOnlyItemKeyOneEndpointsFile()
    {
        var sqlDir = Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Data", "Migrations", "Sql");
        var created = new List<(string File, string Table)>();
        var createTable = new Regex(@"CREATE\s+TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?(?<name>[a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*|[a-z_][a-z0-9_]*)", RegexOptions.IgnoreCase);
        foreach (var f in Directory.EnumerateFiles(sqlDir, "*.sql"))
        {
            foreach (Match m in createTable.Matches(File.ReadAllText(f))) created.Add((Path.GetFileName(f), m.Groups["name"].Value.ToLowerInvariant()));
        }

        Assert.True(created.Count > 20, "the migration SQL was read");
        var custody = created.Where(c => c.Table.Contains("custody", StringComparison.Ordinal)).ToList();
        Assert.True(custody.Count == 1 && custody[0].Table == "app.custody_record" && custody[0].File.StartsWith("M028", StringComparison.Ordinal),
            "exactly one custody table, app.custody_record in M028: " + string.Join(", ", custody.Select(c => $"{c.File}:{c.Table}")));
        var tool = new Regex(@"(^|[._])tools?($|_)");
        var tools = created.Where(c => tool.IsMatch(c.Table)).Select(c => $"{c.File}:{c.Table}").ToList();
        Assert.True(tools.Count == 0, "no tool table: " + string.Join(", ", tools));

        // app.custody_record's references: the item is an asset; the rest are organization, people, site and location (no part)
        var m028 = File.ReadAllText(Directory.EnumerateFiles(sqlDir, "M028*.sql").Single(f => File.ReadAllText(f).Contains("CREATE TABLE app.custody_record", StringComparison.Ordinal)));
        var fk = new Regex(@"ALTER\s+TABLE\s+app\.custody_record\s+ADD\s+CONSTRAINT\s+\w+\s+FOREIGN\s+KEY\s*\((?<cols>[^)]*)\)\s*REFERENCES\s+(?<target>[a-z_]+\.[a-z_]+)", RegexOptions.IgnoreCase);
        var refs = fk.Matches(m028).Select(m => (Cols: m.Groups["cols"].Value.Replace(" ", string.Empty, StringComparison.Ordinal), Target: m.Groups["target"].Value.ToLowerInvariant())).ToList();
        Assert.Contains(refs, r => r.Target == "app.asset" && r.Cols.EndsWith("asset_id", StringComparison.Ordinal));
        var allowed = new[] { "platform.organization", "app.asset", "app.app_user", "app.site", "app.location_node" };
        var other = refs.Where(r => !allowed.Contains(r.Target)).Select(r => $"{r.Cols} -> {r.Target}").ToList();
        Assert.True(other.Count == 0, "app.custody_record references only the asset as its item: " + string.Join(", ", other));
        Assert.Single(refs, r => r.Target == "app.asset");
        var tableBody = Regex.Match(m028, @"CREATE TABLE app\.custody_record \((?<body>.*?)\n\);", RegexOptions.Singleline).Groups["body"].Value;
        Assert.False(string.IsNullOrEmpty(tableBody), "the custody_record column list was found");
        Assert.DoesNotMatch(new Regex(@"^\s*\w*(part|tool|item)\w*\s", RegexOptions.Multiline | RegexOptions.IgnoreCase), tableBody);

        // one endpoints file maps the /custody group
        var endpoints = Directory.EnumerateFiles(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Api"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Generated(f) && Regex.IsMatch(File.ReadAllText(f), @"MapGroup\(""/custody""\)")).Select(Path.GetFileName).ToList();
        Assert.Equal(["CustodyEndpoints.cs"], endpoints);
    }

    [Fact] // UX1 OF1 applied to custody: every custody form key is one constant in features/assets/custody-forms.ts, repeated nowhere else in app sources
    public void Custody_FormKeys_GivenFrontendSources_WhenScanned_ThenEachKeyDefinedOnceInCustodyForms()
    {
        var app = Path.Combine(RepoRoot, "frontend", "src", "app");
        var keysFile = Path.Combine(app, "features", "assets", "custody-forms.ts");
        Assert.True(File.Exists(keysFile), "frontend/src/app/features/assets/custody-forms.ts holds the custody form keys");
        var keysText = File.ReadAllText(keysFile);
        var sources = Directory.EnumerateFiles(app, "*.ts", SearchOption.AllDirectories).Where(f => !Generated(f) && !f.EndsWith(".spec.ts", StringComparison.Ordinal)).ToList();
        foreach (var key in new[] { "ast-custody-filter", "ast-custody-checkout", "ast-custody-checkin" })
        {
            Assert.Matches(new Regex($@"export const [A-Z0-9_]+\s*=\s*'{Regex.Escape(key)}'"), keysText);
            var literal = new Regex($@"['""`]{Regex.Escape(key)}['""`]");
            var hits = sources.Sum(f => literal.Matches(File.ReadAllText(f)).Count);
            var elsewhere = sources.Where(f => f != keysFile && literal.IsMatch(File.ReadAllText(f))).Select(f => Path.GetRelativePath(RepoRoot, f)).ToList();
            Assert.True(hits == 1 && elsewhere.Count == 0, $"{key}: {hits} literal(s); also in {string.Join(", ", elsewhere)}");
        }
    }

    [Fact] // AST-30 spec 9: no DELETE and no PUT route on custody records
    public void Custody_Routes_GivenEndpointSources_WhenRead_ThenCustodyMappedWithoutDeleteOrPut()
    {
        var files = Directory.EnumerateFiles(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Api"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Generated(f) && File.ReadAllText(f).Contains("\"/custody", StringComparison.Ordinal)).ToList();
        Assert.True(files.Count > 0, "an endpoint file maps the /custody routes");
        foreach (var f in files)
        {
            foreach (var line in File.ReadAllLines(f).Where(l => l.Contains("custody", StringComparison.OrdinalIgnoreCase)))
            {
                Assert.DoesNotContain("MapDelete", line, StringComparison.Ordinal);
                Assert.False(line.Contains("MapPut", StringComparison.Ordinal) && !line.Contains("classes", StringComparison.Ordinal), $"{Path.GetFileName(f)}: {line.Trim()}");
            }

            var custodyGroup = Regex.Match(File.ReadAllText(f), @"var (\w+)\s*=\s*api\.MapGroup\(""/custody""\)");
            if (custodyGroup.Success)
            {
                var g = custodyGroup.Groups[1].Value;
                Assert.DoesNotMatch(new Regex($@"\b{g}\.Map(Delete|Put)\("), File.ReadAllText(f));
            }
        }
    }
}
