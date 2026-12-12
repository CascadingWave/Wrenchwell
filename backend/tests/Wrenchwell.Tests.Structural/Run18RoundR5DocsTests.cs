using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 18 round R5 (workstreams F and G: documentation only) structural checks, red first (QA). Missing files and sections make a test
/// FAIL with a message naming them. Every scanner has a planted negative control on inline text (green before the docs exist, and proof
/// the scanner can fail). Helpers shared with R3/R4 (N, WithoutCode, AwsSecretFindings) are reused, never copied.
/// D1. docs/install/managed-postgres-versions.md (E1d): both clouds, the two official pages cited, 18.6, "documentation read on 2026-12-08,
///     not verified by deployment", both fallback flags (postgresMode vm, postgres_mode ec2).
/// D2. docs/install/scaling.md (E3): Vertical and Horizontal sections, the Run 17 budgets file named and at least three of its numbers
///     (ms or kB), the per-server state audit table kept (FX18-1), read replicas, the database as the limit.
/// D3. docs/install/mobile-build-guide.md: the nine sections, the build-time server address (EXPO_PUBLIC_API_BASE, no runtime field), the
///     development id com.wrenchwell.technician.dev, adopter-owned accounts, push, the checklist link, "automated tests and simulators only",
///     no real-device tests and no store publishing, links to mobile-build.md and mobile-reachability.md, and no secret or real identifier.
/// D4. docs/release/Wrenchwell_1.0_ReleaseNotes.md: the "1.0 install kit" addendum (deploy/azure, deploy/aws, kit-verification.md,
///     live-proof owed).
/// D5. docs/release/known-issues.md: a Run 18 section (C-15 key ring in the cloud kits, per-copy request limits, tenant-import on managed
///     PostgreSQL, live-proof owed).
/// D6. docs/release/Wrenchwell_1.0_Acceptance.md: a Run 18 install-kit part with FX18 rows and evidence (kit-verification.md, test classes).
/// D7. docs/install/kit-verification.md: a consolidated "Live-proof owed" section and a product changes section (R1 bootstrap-managed, R2
///     storage providers, R3 forwarded client address) with their test classes.
/// D8. docs/install/README.md links the eight cloud-kit documents.
/// D9. docs/install/database-bootstrap.md section 3: no "(R5:" placeholder; azure_pg_admin, azure.extensions, rds_superuser,
///     rds.allowed_extensions and "documentation read on 2026-12-08".
/// D10. OWED items carried into the Run 18 sections (root LICENSE, pack/FIFO scope ruling); no "Licensor: name" line under docs/release or
///     in a root LICENSE (the licensor name is CascadingWave's to supply, never invented).
/// </summary>
public sealed class Run18RoundR5DocsTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Doc(params string[] parts) => Path.Combine([RepoRoot, "docs", .. parts]);

    private static string ReadOrFail(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetRelativePath(RepoRoot, path)} exists (Run 18 R5 docs not written yet?)");
        return Run18RoundR4KitTests.N(File.ReadAllText(path));
    }

    private const string ReadPhrase = "documentation read on 2026-12-08";

    private const string E1dPhrase = "documentation read on 2026-12-08, not verified by deployment";

    // ============================================================================ markdown helpers

    internal sealed record MdSection(int Level, string Heading, string Body);

    /// <summary>Every heading with its body up to the next heading of the same or a higher level (fenced code is not read as headings).</summary>
    internal static List<MdSection> Sections(string md)
    {
        var lines = Run18RoundR4KitTests.N(md).Split('\n');
        var heads = new List<(int Line, int Level, string Text)>();
        var fence = false;
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal)) { fence = !fence; continue; }
            if (fence) continue;
            var m = Regex.Match(lines[i], @"^(#{1,6})\s+(.+?)\s*#*\s*$");
            if (m.Success) heads.Add((i, m.Groups[1].Value.Length, m.Groups[2].Value));
        }

        var result = new List<MdSection>();
        for (var h = 0; h < heads.Count; h++)
        {
            var end = lines.Length;
            for (var k = h + 1; k < heads.Count; k++)
            {
                if (heads[k].Level <= heads[h].Level) { end = heads[k].Line; break; }
            }

            result.Add(new MdSection(heads[h].Level, heads[h].Text, string.Join("\n", lines[(heads[h].Line + 1)..end])));
        }

        return result;
    }

    /// <summary>Sections below the document title (level 2 and deeper) whose heading contains the text (case-insensitive).</summary>
    internal static List<MdSection> SectionsNamed(string md, string headingPart) =>
        [.. Sections(md).Where(s => s.Level >= 2 && s.Heading.Contains(headingPart, StringComparison.OrdinalIgnoreCase))];

    internal static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);

    /// <summary>A markdown link to a file of that name (any relative folder, optional anchor).</summary>
    internal static bool LinksTo(string md, string file) =>
        Regex.IsMatch(md, $@"\]\(\s*<?(?:[\w./-]*/)?{Regex.Escape(file)}(?:#[^)\s]*)?>?\s*\)");

    // ============================================================================ D1 managed-postgres-versions.md

    internal const string AzureVersionsPage = "learn.microsoft.com/en-us/azure/postgresql/configure-maintain/concepts-supported-versions";

    internal const string AwsCalendarPage = "docs.aws.amazon.com/AmazonRDS/latest/PostgreSQLReleaseNotes/postgresql-release-calendar.html";

    internal static List<string> ManagedVersionsProblems(string md)
    {
        var problems = new List<string>();
        if (!Regex.IsMatch(md, @"\bAzure\b")) problems.Add("Azure is not named");
        if (!Regex.IsMatch(md, @"\bAWS\b|Amazon RDS")) problems.Add("AWS is not named");
        if (!md.Contains(AzureVersionsPage, StringComparison.Ordinal)) problems.Add("the Azure supported-versions page is not cited");
        if (!md.Contains(AwsCalendarPage, StringComparison.Ordinal)) problems.Add("the AWS RDS PostgreSQL release calendar is not cited");
        if (!md.Contains("18.6", StringComparison.Ordinal)) problems.Add("PostgreSQL 18.6 not named");
        if (!md.Contains(E1dPhrase, StringComparison.Ordinal)) problems.Add($"no statement \"{E1dPhrase}\"");
        if (!Regex.IsMatch(md, @"postgresMode[^\n]{0,40}\bvm\b")) problems.Add("the Azure fallback flag postgresMode vm is not named");
        if (!Regex.IsMatch(md, @"postgres_mode[^\n]{0,40}\bec2\b")) problems.Add("the AWS fallback flag postgres_mode ec2 is not named");
        return problems;
    }

    [Fact] // D1 (E1d): the official-docs record for PostgreSQL 18.6 on both managed services, cited with the date read, and both fallback flags
    public void D1_GivenManagedPostgresVersions_WhenRead_ThenBothCloudsCitedDatedAndFallbacks()
    {
        var problems = ManagedVersionsProblems(ReadOrFail(Doc("install", "managed-postgres-versions.md")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // D1 planted controls
    public void D1_Control_GivenPlantedRecord_WhenChecked_ThenProblems()
    {
        var good = $"# Managed PostgreSQL versions\n## Azure\nSee https://{AzureVersionsPage}. PostgreSQL 18.6.\nFallback: set `postgresMode` = `vm`.\n## AWS\nSee https://{AwsCalendarPage}.\nFallback: set `postgres_mode` = `ec2`.\n{E1dPhrase}.\n";
        Assert.Empty(ManagedVersionsProblems(good));
        Assert.Contains(ManagedVersionsProblems(good.Replace(AwsCalendarPage, "docs.aws.amazon.com/rds", StringComparison.Ordinal)), p => p.Contains("calendar", StringComparison.Ordinal));
        Assert.Contains(ManagedVersionsProblems(good.Replace(AzureVersionsPage, "learn.microsoft.com", StringComparison.Ordinal)), p => p.Contains("Azure supported-versions", StringComparison.Ordinal));
        Assert.Contains(ManagedVersionsProblems(good.Replace(", not verified by deployment", string.Empty, StringComparison.Ordinal)), p => p.Contains("not verified", StringComparison.Ordinal));
        Assert.Contains(ManagedVersionsProblems(good.Replace("18.6", "18", StringComparison.Ordinal)), p => p.Contains("18.6", StringComparison.Ordinal));
        Assert.Contains(ManagedVersionsProblems(good.Replace("`ec2`", "`rds`", StringComparison.Ordinal)), p => p.Contains("postgres_mode", StringComparison.Ordinal));
        Assert.Contains(ManagedVersionsProblems(good.Replace("`vm`", "`flexible`", StringComparison.Ordinal)), p => p.Contains("postgresMode", StringComparison.Ordinal));
    }

    // ============================================================================ D2 scaling.md

    private static readonly Regex NumberWithUnit = new(@"(?<![\d.,])(\d{1,3}(?:,\d{3})+|\d+)(?:\.\d+)?\s?(ms|kB)\b", RegexOptions.Compiled);

    /// <summary>Numbers with a unit (ms or kB), normalised ("1,000 ms" = "1000ms").</summary>
    internal static HashSet<string> UnitNumbers(string text) =>
        [.. NumberWithUnit.Matches(text).Select(m => Regex.Replace(m.Value, @"[,\s]", string.Empty))];

    internal static readonly string[] AuditItems = ["IntakeQrOnce", "MobileQuarantineService", "RequestLimits", "KeyPath"];

    internal static List<string> ScalingProblems(string md, string budgets)
    {
        var problems = new List<string>();
        var heads = Sections(md).Where(s => s.Level >= 2).Select(s => s.Heading).ToList();
        if (!heads.Any(h => Has(h, "vertical"))) problems.Add("no section heading containing \"Vertical\"");
        if (!heads.Any(h => Has(h, "horizontal"))) problems.Add("no section heading containing \"Horizontal\"");
        if (!md.Contains("performance-budgets.md", StringComparison.Ordinal)) problems.Add("the Run 17 budgets (docs/release/performance-budgets.md) are not named");
        var shared = UnitNumbers(md).Intersect(UnitNumbers(budgets)).ToList();
        if (shared.Count < 3) problems.Add($"fewer than three numbers (ms or kB) from performance-budgets.md (found {shared.Count}: {string.Join(", ", shared)})");

        var rows = md.Split('\n').Where(l => l.TrimStart().StartsWith('|')).ToList();
        var missing = AuditItems.Where(i => !rows.Any(r => r.Contains(i, StringComparison.Ordinal))).ToList();
        if (missing.Count > 0) problems.Add("the per-server state audit table lost rows: " + string.Join(", ", missing));
        if (!Regex.IsMatch(md, @"read[- ]replica", RegexOptions.IgnoreCase)) problems.Add("read replicas are not mentioned");
        if (!Regex.IsMatch(md, @"database[^.\n]{0,100}\b(limit|bottleneck|ceiling)\b|\b(limit|bottleneck|ceiling)\b[^.\n]{0,100}database", RegexOptions.IgnoreCase)) problems.Add("the database is not named as the limit");
        return problems;
    }

    [Fact] // D2 (E3): vertical and horizontal scaling, the Run 17 budgets as the starting numbers, the audit table kept, replicas and the database limit
    public void D2_GivenScalingDoc_WhenRead_ThenVerticalHorizontalBudgetsAuditAndDatabaseLimit()
    {
        var budgets = ReadOrFail(Doc("release", "performance-budgets.md"));
        var problems = ScalingProblems(ReadOrFail(Doc("install", "scaling.md")), budgets);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    internal const string PlantedBudgets = "| List calls | p95 at most 500 ms |\n| Reports | p95 at most 1,000 ms |\n| Page load | p95 at most 2,500 ms |\n| Bundle | at most 600 kB |\n";

    internal const string PlantedScaling = "# Scaling\n## 1. Vertical scaling\nStart from docs/release/performance-budgets.md: 500 ms list calls, 1,000 ms reports, 2500 ms page load.\n## 2. Horizontal scaling\nRead replicas are not used; the database is the limit.\n## 3. Audit\n| Item | Verdict |\n|---|---|\n| IntakeQrOnce | shared |\n| MobileQuarantineService | per copy |\n| RequestLimits | per copy |\n| KeyPath | shared |\n";

    [Fact] // D2 planted controls
    public void D2_Control_GivenPlantedScaling_WhenChecked_ThenProblems()
    {
        Assert.True(UnitNumbers(PlantedBudgets).SetEquals(["500ms", "1000ms", "2500ms", "600kB"]), string.Join(",", UnitNumbers(PlantedBudgets)));
        Assert.Empty(UnitNumbers("p95 at most 2 s"));
        Assert.Empty(ScalingProblems(PlantedScaling, PlantedBudgets));
        Assert.Contains(ScalingProblems(PlantedScaling.Replace("## 2. Horizontal scaling", "## 2. More copies", StringComparison.Ordinal), PlantedBudgets), p => p.Contains("Horizontal", StringComparison.Ordinal));
        // the document title alone is not a section
        Assert.Contains(ScalingProblems(PlantedScaling.Replace("# Scaling\n## 1. Vertical scaling", "# Scaling: vertical, horizontal\n## 1. Bigger machine", StringComparison.Ordinal), PlantedBudgets), p => p.Contains("Vertical", StringComparison.Ordinal));
        Assert.Contains(ScalingProblems(PlantedScaling.Replace(", 2500 ms page load", string.Empty, StringComparison.Ordinal), PlantedBudgets), p => p.StartsWith("fewer than three", StringComparison.Ordinal));
        Assert.Contains(ScalingProblems(PlantedScaling.Replace("500 ms list calls", "450 ms list calls", StringComparison.Ordinal), PlantedBudgets), p => p.StartsWith("fewer than three", StringComparison.Ordinal));
        Assert.Contains(ScalingProblems(PlantedScaling.Replace("| KeyPath | shared |\n", string.Empty, StringComparison.Ordinal), PlantedBudgets), p => p.Contains("KeyPath", StringComparison.Ordinal));
        Assert.Contains(ScalingProblems(PlantedScaling.Replace("Read replicas are not used; ", string.Empty, StringComparison.Ordinal), PlantedBudgets), p => p.Contains("replicas", StringComparison.Ordinal));
        Assert.Contains(ScalingProblems(PlantedScaling.Replace("the database is the limit", "add copies", StringComparison.Ordinal), PlantedBudgets), p => p.Contains("database", StringComparison.Ordinal));
        Assert.Contains(ScalingProblems(PlantedScaling.Replace("docs/release/performance-budgets.md", "the Run 17 numbers", StringComparison.Ordinal), PlantedBudgets), p => p.Contains("performance-budgets.md", StringComparison.Ordinal));
    }

    // ============================================================================ D3 mobile-build-guide.md

    /// <summary>The R3/R4 secrets scan plus an Apple team id, an EAS project id and an Expo access token with a value.</summary>
    internal static List<string> MobileSecretFindings(string text)
    {
        var findings = Run18RoundR4KitTests.AwsSecretFindings(text);
        static bool Fake(string v) => v.Contains("fake", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(v, @"^[xX*.\-_<>]+$|^<[^>]*>$");
        foreach (Match m in Regex.Matches(text, @"(?i)(apple)?[_-]?team[_-]?id[""'`]?\s*[:=]\s*[""'`]?([A-Za-z0-9<>_*-]{6,})"))
        {
            if (!Fake(m.Groups[2].Value) && Regex.IsMatch(m.Groups[2].Value, "^[A-Z0-9]{10}$")) findings.Add("Apple team id value");
        }

        foreach (Match m in Regex.Matches(text, @"(?i)project[_-]?id[""'`]?\s*[:=]\s*[""'`]?([A-Za-z0-9<>_*-]{8,})"))
        {
            if (!Fake(m.Groups[1].Value)) findings.Add("EAS project id value");
        }

        foreach (Match m in Regex.Matches(text, @"(?i)EXPO_TOKEN\s*=\s*[""']?([^\s""'$<{]{8,})"))
        {
            if (!Fake(m.Groups[1].Value)) findings.Add("EXPO_TOKEN value");
        }

        return findings;
    }

    /// <summary>The first level-2+ section whose heading contains any of the parts; null when none.</summary>
    private static MdSection? Section(string md, params string[] headingParts) =>
        Sections(md).FirstOrDefault(s => s.Level >= 2 && headingParts.Any(p => Has(s.Heading, p)));

    internal static List<string> MobileGuideProblems(string md)
    {
        var problems = new List<string>();
        if (Section(md, "prerequisite") is null) problems.Add("no section: prerequisites");

        var build = Sections(md).FirstOrDefault(s => s.Level >= 2 && Has(s.Heading, "build") && !Has(s.Heading, "server"));
        if (build is null) problems.Add("no section: building (EAS and local)");
        else if (!Regex.IsMatch(build.Body, @"\bEAS\b") || !Has(build.Body, "local")) problems.Add("the building section does not cover both EAS and local builds");

        if (Section(md, "device") is null) problems.Add("no section: install on a test device");

        var server = Section(md, "server address");
        if (server is null) problems.Add("no section: server address");
        else
        {
            if (!server.Body.Contains("EXPO_PUBLIC_API_BASE", StringComparison.Ordinal)) problems.Add("the server address section does not name EXPO_PUBLIC_API_BASE");
            if (!Regex.IsMatch(server.Body, @"build[- ]time", RegexOptions.IgnoreCase)) problems.Add("the server address section does not say it is set at build time");
            if (!Regex.IsMatch(server.Body, @"\bno\b[^.\n]{0,60}\b(runtime|run-time|in-app)\b|\b(runtime|run-time|in-app)\b[^.\n]{0,60}\b(no|not|none)\b", RegexOptions.IgnoreCase)) problems.Add("the server address section does not say there is no runtime field");
        }

        var appId = Section(md, "app id");
        if (appId is null) problems.Add("no section: app id, name and icon");
        else if (!appId.Body.Contains("com.wrenchwell.technician.dev", StringComparison.Ordinal)) problems.Add("the app id section does not name com.wrenchwell.technician.dev (the development id that stays)");

        var accounts = Section(md, "signing", "store", "account");
        if (accounts is null) problems.Add("no section: accounts, signing and store submission");
        else if (!Has(accounts.Body, "adopter")) problems.Add("the accounts section does not say they are the adopter's");

        var push = Section(md, "push");
        if (push is null) problems.Add("no section: push");
        else if (!Has(push.Body, "without")) problems.Add("the push section does not say what works without it");

        var checklist = Section(md, "checklist");
        if (checklist is null) problems.Add("no section: human verification checklist");
        else if (!LinksTo(checklist.Body, "mobile-verification-checklist.md")) problems.Add("the checklist section does not link mobile-verification-checklist.md");

        if (!md.Contains("automated tests and simulators only", StringComparison.Ordinal)) problems.Add("no statement \"automated tests and simulators only\"");
        if (!Regex.IsMatch(md, @"\bno real[- ]device test", RegexOptions.IgnoreCase)) problems.Add("no statement that there were no real-device tests");
        if (!Regex.IsMatch(md, @"\bno (app[- ])?store publish", RegexOptions.IgnoreCase)) problems.Add("no statement that there was no app store publishing");
        if (!LinksTo(md, "mobile-build.md")) problems.Add("no link to mobile-build.md");
        if (!LinksTo(md, "mobile-reachability.md")) problems.Add("no link to mobile-reachability.md");
        problems.AddRange(MobileSecretFindings(md).Select(f => "secret-looking value: " + f));
        return problems;
    }

    [Fact] // D3: the mobile build guide has every section and statement, links its neighbours, and carries no secret or real identifier
    public void D3_GivenMobileBuildGuide_WhenRead_ThenSectionsStatementsLinksAndNoSecrets()
    {
        var problems = MobileGuideProblems(ReadOrFail(Doc("install", "mobile-build-guide.md")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    internal const string PlantedMobileGuide = """
        # Mobile build guide
        Verified by automated tests and simulators only: no real-device tests and no app store publishing. See [build](mobile-build.md) and [reachability](./mobile-reachability.md).
        ## 1. Prerequisites
        Node, the Expo CLI.
        ## 2. Building (EAS and local)
        Use EAS Build, or a local build with `npx expo run:android`.
        ## 3. Install on a test device
        Side-load the APK.
        ## 4. Server address
        Set EXPO_PUBLIC_API_BASE at build time; there is no runtime field in the app.
        ## 5. App id, name and icon
        com.wrenchwell.technician.dev is the development id that stays.
        ## 6. Accounts, signing and store submission
        These are the adopter's.
        ## 7. Push
        Push needs a push service; everything else works without it.
        ## 8. Human verification checklist
        Walk [the checklist](mobile-verification-checklist.md).
        """;

    [Fact] // D3 planted controls
    public void D3_Control_GivenPlantedGuide_WhenChecked_ThenProblems()
    {
        var good = Run18RoundR4KitTests.N(PlantedMobileGuide);
        Assert.Empty(MobileGuideProblems(good));
        Assert.Contains(MobileGuideProblems(good.Replace("## 7. Push", "## 7. Notifications", StringComparison.Ordinal)), p => p.Contains("push", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good.Replace("Use EAS Build, or a local build", "Use a local build", StringComparison.Ordinal)), p => p.Contains("EAS", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good.Replace("Set EXPO_PUBLIC_API_BASE", "Set the API base", StringComparison.Ordinal)), p => p.Contains("EXPO_PUBLIC_API_BASE", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good.Replace("; there is no runtime field in the app", string.Empty, StringComparison.Ordinal)), p => p.Contains("runtime", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good.Replace("com.wrenchwell.technician.dev is", "The id is", StringComparison.Ordinal)), p => p.Contains("com.wrenchwell.technician.dev", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good.Replace("These are the adopter's.", "We sign it.", StringComparison.Ordinal)), p => p.Contains("adopter", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good.Replace("[the checklist](mobile-verification-checklist.md)", "the checklist", StringComparison.Ordinal)), p => p.Contains("mobile-verification-checklist.md", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good.Replace("automated tests and simulators only", "tests", StringComparison.Ordinal)), p => p.Contains("simulators only", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good.Replace("no real-device tests and ", string.Empty, StringComparison.Ordinal)), p => p.Contains("real-device", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good.Replace(" and no app store publishing", string.Empty, StringComparison.Ordinal)), p => p.Contains("store publishing", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good.Replace("[build](mobile-build.md)", "build", StringComparison.Ordinal)), p => p.Contains("mobile-build.md", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good.Replace("## 3. Install on a test device", "## 3. Install", StringComparison.Ordinal)), p => p.Contains("test device", StringComparison.Ordinal));

        // secrets (planted values built at run time so this file itself stays clean)
        Assert.Contains(MobileGuideProblems(good + "\n\"appleTeamId\": \"AB" + "CDE12345\"\n"), p => p.Contains("Apple team id", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good + "\n\"projectId\": \"1b2c3d4e-1111-4222-" + "8333-123456789abc\"\n"), p => p.Contains("EAS project id", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good + "\nEXPO_TOKEN=" + "abcd1234efgh5678\n"), p => p.Contains("EXPO_TOKEN", StringComparison.Ordinal));
        Assert.Contains(MobileGuideProblems(good + "\n-----" + "BEGIN PRIVATE KEY-----\n"), p => p.StartsWith("secret-looking", StringComparison.Ordinal));
        Assert.Empty(MobileSecretFindings("\"appleTeamId\": \"FAKE-TEAM\"\n\"projectId\": \"<your EAS project id>\"\nEXPO_TOKEN=<from expo.dev, never committed>"));
    }

    // ============================================================================ D4 release notes addendum

    internal static List<string> AddendumProblems(string md)
    {
        var s = SectionsNamed(md, "install kit");
        if (s.Count == 0) return ["no section heading containing \"install kit\" (the 1.0 install kit addendum)"];
        var body = string.Join("\n", s.Select(x => x.Heading + "\n" + x.Body));
        var problems = new List<string>();
        foreach (var part in new[] { "deploy/azure", "deploy/aws", "kit-verification.md" }.Where(p => !body.Contains(p, StringComparison.Ordinal))) problems.Add($"the install kit addendum does not name {part}");
        if (!Has(body, "live-proof owed")) problems.Add("the install kit addendum does not say \"live-proof owed\"");
        return problems;
    }

    [Fact] // D4: the 1.0 install kit addendum in the release notes
    public void D4_GivenReleaseNotes_WhenRead_ThenInstallKitAddendum()
    {
        var problems = AddendumProblems(ReadOrFail(Doc("release", "Wrenchwell_1.0_ReleaseNotes.md")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // D4 planted controls
    public void D4_Control_GivenPlantedAddendum_WhenChecked_ThenProblems()
    {
        const string good = "# Release notes\n## 9. Licence\n## 10. 1.0 install kit (Run 18)\nKits: deploy/azure and deploy/aws. Evidence: docs/install/kit-verification.md. Live-proof owed.\n## 11. Next\n";
        Assert.Empty(AddendumProblems(good));
        Assert.NotEmpty(AddendumProblems(good.Replace("1.0 install kit", "Cloud", StringComparison.Ordinal)));
        Assert.Contains(AddendumProblems(good.Replace("deploy/aws", "AWS", StringComparison.Ordinal)), p => p.Contains("deploy/aws", StringComparison.Ordinal));
        Assert.Contains(AddendumProblems(good.Replace("Live-proof owed.", string.Empty, StringComparison.Ordinal)), p => p.Contains("live-proof", StringComparison.Ordinal));
        // the phrase outside the section does not count
        Assert.Contains(AddendumProblems(good.Replace(" Live-proof owed.\n## 11. Next\n", "\n## 11. Next\nLive-proof owed.\n", StringComparison.Ordinal)), p => p.Contains("live-proof", StringComparison.Ordinal));
    }

    // ============================================================================ D5 known issues

    internal static string Run18Text(string md) => string.Join("\n", SectionsNamed(md, "Run 18").Select(s => s.Heading + "\n" + s.Body));

    internal static List<string> KnownIssuesProblems(string md)
    {
        var text = Run18Text(md);
        if (text.Length == 0) return ["no section heading containing \"Run 18\""];
        var problems = new List<string>();
        if (!text.Contains("C-15", StringComparison.Ordinal) || !Has(text, "key ring")) problems.Add("the Run 18 section does not name the key ring certificate protection item (C-15)");
        if (!Regex.IsMatch(text, @"per[- ]copy", RegexOptions.IgnoreCase) || !Has(text, "limit")) problems.Add("the Run 18 section does not name the per-copy request limits");
        if (!Has(text, "tenant-import") || !Regex.IsMatch(text, @"managed\s+PostgreSQL", RegexOptions.IgnoreCase)) problems.Add("the Run 18 section does not name tenant-import on managed PostgreSQL");
        if (!Has(text, "live-proof owed")) problems.Add("the Run 18 section does not say \"live-proof owed\"");
        return problems;
    }

    [Fact] // D5: known-issues.md has a Run 18 section with the cloud-kit items
    public void D5_GivenKnownIssues_WhenRead_ThenRun18Section()
    {
        var problems = KnownIssuesProblems(ReadOrFail(Doc("release", "known-issues.md")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    internal const string PlantedKnownIssues = "# Known issues\n## Run 17 R3: the root LICENSE is owed\n## Run 18: cloud install kit\n- Key ring certificate protection (C-15) is not wired in the cloud kits.\n- Request limits are per copy.\n- tenant-import does not run on managed PostgreSQL.\n- Live-proof owed for both kits.\n";

    [Fact] // D5 planted controls
    public void D5_Control_GivenPlantedKnownIssues_WhenChecked_ThenProblems()
    {
        Assert.Empty(KnownIssuesProblems(PlantedKnownIssues));
        Assert.NotEmpty(KnownIssuesProblems(PlantedKnownIssues.Replace("## Run 18: cloud install kit", "## Cloud install kit", StringComparison.Ordinal)));
        Assert.Contains(KnownIssuesProblems(PlantedKnownIssues.Replace("(C-15) ", string.Empty, StringComparison.Ordinal)), p => p.Contains("C-15", StringComparison.Ordinal));
        Assert.Contains(KnownIssuesProblems(PlantedKnownIssues.Replace("per copy", "shared", StringComparison.Ordinal)), p => p.Contains("per-copy", StringComparison.Ordinal));
        Assert.Contains(KnownIssuesProblems(PlantedKnownIssues.Replace("on managed PostgreSQL", "everywhere", StringComparison.Ordinal)), p => p.Contains("tenant-import", StringComparison.Ordinal));
        Assert.Contains(KnownIssuesProblems(PlantedKnownIssues.Replace("Live-proof owed", "Proven", StringComparison.Ordinal)), p => p.Contains("live-proof", StringComparison.Ordinal));
    }

    // ============================================================================ D6 acceptance record

    private static readonly Regex Fx18 = new(@"\bFX18-\d+\b", RegexOptions.Compiled);

    private static readonly Regex TestClass = new(@"\bRun18Round\w*Tests\b", RegexOptions.Compiled);

    internal static List<string> AcceptanceProblems(string md)
    {
        var parts = SectionsNamed(md, "Run 18");
        if (parts.Count == 0) return ["no part heading containing \"Run 18\" (the install-kit part)"];
        var text = string.Join("\n", parts.Select(s => s.Heading + "\n" + s.Body));
        var problems = new List<string>();
        if (!Has(text, "install kit") && !Has(text, "install-kit")) problems.Add("the Run 18 part does not say it covers the install kit");
        var rows = text.Split('\n').Where(l => l.TrimStart().StartsWith('|') && Fx18.IsMatch(l)).ToList();
        if (rows.Count == 0) problems.Add("no table row naming an FX18 id");
        else if (!rows.Any(r => r.Contains("kit-verification.md", StringComparison.Ordinal) || TestClass.IsMatch(r))) problems.Add("no FX18 row carries evidence (kit-verification.md or a test class)");
        if (!text.Contains("kit-verification.md", StringComparison.Ordinal)) problems.Add("the Run 18 part does not cite kit-verification.md");
        if (!TestClass.IsMatch(text)) problems.Add("the Run 18 part does not name a test class (Run18Round...Tests)");
        return problems;
    }

    [Fact] // D6: the acceptance record has a Run 18 install-kit part with FX18 rows and evidence
    public void D6_GivenAcceptanceRecord_WhenRead_ThenRun18PartWithEvidence()
    {
        var problems = AcceptanceProblems(ReadOrFail(Doc("release", "Wrenchwell_1.0_Acceptance.md")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    internal const string PlantedAcceptance = "# Acceptance\n## Part C. Other\n## Part D. Run 18 install kit\n| Id | Evidence |\n|---|---|\n| FX18-21 | Run18RoundR3KitTests; docs/install/kit-verification.md |\n";

    [Fact] // D6 planted controls
    public void D6_Control_GivenPlantedAcceptance_WhenChecked_ThenProblems()
    {
        Assert.Empty(AcceptanceProblems(PlantedAcceptance));
        Assert.NotEmpty(AcceptanceProblems(PlantedAcceptance.Replace("Run 18 install kit", "Install kit", StringComparison.Ordinal)));
        Assert.Contains(AcceptanceProblems(PlantedAcceptance.Replace("FX18-21", "item", StringComparison.Ordinal)), p => p.Contains("FX18", StringComparison.Ordinal));
        Assert.Contains(AcceptanceProblems(PlantedAcceptance.Replace("Run18RoundR3KitTests; ", string.Empty, StringComparison.Ordinal)), p => p.Contains("test class", StringComparison.Ordinal));
        Assert.Contains(AcceptanceProblems(PlantedAcceptance.Replace("Run18RoundR3KitTests; docs/install/kit-verification.md", "done", StringComparison.Ordinal)), p => p.Contains("evidence", StringComparison.Ordinal));
    }

    // ============================================================================ D7 kit-verification.md

    internal static List<string> KitVerificationProblems(string md)
    {
        var problems = new List<string>();
        var owed = Sections(md).Where(s => s.Level >= 2 && Has(s.Heading, "live-proof owed") && !Regex.IsMatch(s.Heading, @"\b(azure|aws)\b", RegexOptions.IgnoreCase)).ToList();
        if (owed.Count == 0) problems.Add("no consolidated \"Live-proof owed\" section (a heading not limited to Azure or AWS)");
        else
        {
            var body = owed[0].Body;
            if (!Regex.IsMatch(body, @"\bAzure\b") || !Regex.IsMatch(body, @"\bAWS\b")) problems.Add("the live-proof owed list does not cover both Azure and AWS");
            if (Regex.Matches(body, @"(?m)^\s*(\d+\.|[-*])\s+\S").Count < 2) problems.Add("the live-proof owed section has fewer than two list items");
            if (!Has(body, "approv")) problems.Add("the live-proof owed section does not say it waits for approval");
            if (!Regex.IsMatch(body, @"subscription|account", RegexOptions.IgnoreCase)) problems.Add("the live-proof owed section does not name a real subscription or account");
        }

        var product = Sections(md).Where(s => s.Level >= 2 && Has(s.Heading, "product change")).ToList();
        if (product.Count == 0) problems.Add("no section on the product changes (heading containing \"product change\")");
        else
        {
            var body = string.Join("\n", product.Select(s => s.Body));
            if (!body.Contains("bootstrap-managed", StringComparison.Ordinal)) problems.Add("the product changes section does not name bootstrap-managed (R1)");
            if (!Regex.IsMatch(body, @"storage provider", RegexOptions.IgnoreCase)) problems.Add("the product changes section does not name the storage providers (R2)");
            if (!Regex.IsMatch(body, @"forwarded client address", RegexOptions.IgnoreCase)) problems.Add("the product changes section does not name the forwarded client address (R3)");
            foreach (var r in new[] { "R1", "R2", "R3" }.Where(r => !Regex.IsMatch(body, $@"\bRun18Round{r}\w*Tests\b"))) problems.Add($"the product changes section does not name a Run18Round{r}...Tests class");
        }

        return problems;
    }

    [Fact] // D7: kit-verification.md has the consolidated live-proof owed list and the product changes with their test classes
    public void D7_GivenKitVerification_WhenRead_ThenLiveProofOwedAndProductChanges()
    {
        var problems = KitVerificationProblems(ReadOrFail(Doc("install", "kit-verification.md")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    internal const string PlantedKitVerification = "# Kit verification\n## Azure kit\n### Azure: not provable without a live account (live-proof owed)\n- deploy\n## Product changes (R1, R2, R3)\n- bootstrap-managed: Run18RoundR1BootstrapTests\n- storage providers: Run18RoundR2IsolationTests\n- forwarded client address: Run18RoundR3ForwardedTests\n## Live-proof owed (consolidated)\nNeeds approval and a real subscription or account.\n1. Azure: deploy and sign in.\n2. AWS: apply and sign in.\n";

    [Fact] // D7 planted controls
    public void D7_Control_GivenPlantedKitVerification_WhenChecked_ThenProblems()
    {
        Assert.Empty(KitVerificationProblems(PlantedKitVerification));
        // the per-cloud "(live-proof owed)" subsections alone do not count as the consolidated list
        Assert.Contains(KitVerificationProblems(PlantedKitVerification.Replace("## Live-proof owed (consolidated)", "## Summary", StringComparison.Ordinal)), p => p.Contains("consolidated", StringComparison.Ordinal));
        Assert.Contains(KitVerificationProblems(PlantedKitVerification.Replace("2. AWS: apply and sign in.\n", string.Empty, StringComparison.Ordinal)), p => p.Contains("both Azure and AWS", StringComparison.Ordinal));
        Assert.Contains(KitVerificationProblems(PlantedKitVerification.Replace("Needs approval and", "Needs", StringComparison.Ordinal)), p => p.Contains("approval", StringComparison.Ordinal));
        Assert.Contains(KitVerificationProblems(PlantedKitVerification.Replace("## Product changes (R1, R2, R3)", "## Code", StringComparison.Ordinal)), p => p.Contains("product change", StringComparison.Ordinal));
        Assert.Contains(KitVerificationProblems(PlantedKitVerification.Replace(": Run18RoundR3ForwardedTests", string.Empty, StringComparison.Ordinal)), p => p.Contains("Run18RoundR3", StringComparison.Ordinal));
        Assert.Contains(KitVerificationProblems(PlantedKitVerification.Replace("bootstrap-managed:", "bootstrap:", StringComparison.Ordinal)), p => p.Contains("bootstrap-managed", StringComparison.Ordinal));
    }

    // ============================================================================ D8 README links

    internal static readonly string[] ReadmeLinks = ["azure.md", "aws.md", "database-bootstrap.md", "storage.md", "scaling.md", "kit-verification.md", "mobile-build-guide.md", "managed-postgres-versions.md"];

    internal static List<string> ReadmeProblems(string md) => [.. ReadmeLinks.Where(f => !LinksTo(md, f)).Select(f => "no link to " + f)];

    [Fact] // D8: docs/install/README.md links the cloud-kit documents
    public void D8_GivenInstallReadme_WhenRead_ThenLinksEveryKitDocument()
    {
        var problems = ReadmeProblems(ReadOrFail(Doc("install", "README.md")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // D8 planted controls: link forms accepted, a bare name and a longer file name are not a link
    public void D8_Control_GivenPlantedReadme_WhenChecked_ThenProblems()
    {
        var good = string.Join("\n", ReadmeLinks.Select((f, i) => i % 2 == 0 ? $"- [{f}]({f})" : $"- [{f}](./{f}#top)"));
        Assert.Empty(ReadmeProblems(good));
        Assert.Equal(["no link to aws.md"], ReadmeProblems(good.Replace("[aws.md](./aws.md#top)", "aws.md", StringComparison.Ordinal)));
        Assert.False(LinksTo("[x](mobile-build-guide.md)", "mobile-build.md"));
        Assert.False(LinksTo("[x](waws.md)", "aws.md"));
        Assert.True(LinksTo("[x](docs/install/aws.md)", "aws.md"));
    }

    // ============================================================================ D9 database-bootstrap.md section 3

    internal static List<string> BootstrapSection3Problems(string md)
    {
        var s = Sections(md).FirstOrDefault(x => x.Level >= 2 && Regex.IsMatch(x.Heading, @"^3\b"));
        if (s is null) return ["no section 3"];
        var problems = new List<string>();
        if (s.Body.Contains("(R5:", StringComparison.Ordinal)) problems.Add("section 3 still holds the \"(R5:\" placeholder");
        foreach (var term in new[] { "azure_pg_admin", "azure.extensions", "rds_superuser", "rds.allowed_extensions" }.Where(t => !s.Body.Contains(t, StringComparison.Ordinal))) problems.Add($"section 3 does not name {term}");
        if (!s.Body.Contains(ReadPhrase, StringComparison.Ordinal)) problems.Add($"section 3 does not say \"{ReadPhrase}\"");
        return problems;
    }

    [Fact] // D9: database-bootstrap.md section 3 is filled from the official documentation with the date read
    public void D9_GivenDatabaseBootstrap_WhenSection3Read_ThenFilledAndDated()
    {
        var problems = BootstrapSection3Problems(ReadOrFail(Doc("install", "database-bootstrap.md")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // D9 planted controls
    public void D9_Control_GivenPlantedSection3_WhenChecked_ThenProblems()
    {
        const string good = "# Bootstrap\n## 2. Steps\n(R5: elsewhere is fine)\n## 3. Azure and AWS differences\nAzure: azure_pg_admin, azure.extensions. AWS: rds_superuser, rds.allowed_extensions. Source: documentation read on 2026-12-08.\n## 4. Next\n";
        Assert.Empty(BootstrapSection3Problems(good));
        Assert.Contains(BootstrapSection3Problems(good.Replace("Azure: azure_pg_admin", "(R5: cite) Azure: azure_pg_admin", StringComparison.Ordinal)), p => p.Contains("(R5:", StringComparison.Ordinal));
        Assert.Contains(BootstrapSection3Problems(good.Replace(", rds.allowed_extensions", string.Empty, StringComparison.Ordinal)), p => p.Contains("rds.allowed_extensions", StringComparison.Ordinal));
        Assert.Contains(BootstrapSection3Problems(good.Replace(" Source: documentation read on 2026-12-08.", string.Empty, StringComparison.Ordinal)), p => p.Contains("documentation read", StringComparison.Ordinal));
        Assert.NotEmpty(BootstrapSection3Problems(good.Replace("## 3. Azure", "## Azure", StringComparison.Ordinal)));
    }

    // ============================================================================ D10 OWED items carried, no licensor invented

    /// <summary>OWED wording in the Run 18 text: the root LICENSE and the pack/FIFO scope ruling, each on one line, carried as owed (before 2026-12-12) or as closed (the rulings were given in Run 20).</summary>
    internal static List<string> OwedProblems(string run18Text)
    {
        var lines = run18Text.Split('\n');
        var problems = new List<string>();
        if (!lines.Any(l => Regex.IsMatch(l, @"root LICENSE", RegexOptions.IgnoreCase) && Regex.IsMatch(l, @"\b(owed|closed)\b", RegexOptions.IgnoreCase))) problems.Add("the Run 18 text does not carry the root LICENSE as owed");
        if (!lines.Any(l => Regex.IsMatch(l, @"\bFIFO\b") && Regex.IsMatch(l, @"\bpacks?\b", RegexOptions.IgnoreCase) && Regex.IsMatch(l, @"\b(scope|ruling)\b", RegexOptions.IgnoreCase) && Regex.IsMatch(l, @"\b(owed|closed)\b", RegexOptions.IgnoreCase))) problems.Add("the Run 18 text does not carry the pack/FIFO scope ruling as owed");
        return problems;
    }

    /// <summary>"Licensor: name" lines (a licensor named in a file); "Licensor: OWED" or a placeholder is not a name.</summary>
    internal static List<string> LicensorLines(string text) =>
        [.. Regex.Matches(text, @"(?im)^[\s>*_|-]*\**Licensor\**\s*:\**\s*(\S[^\n]*)$")
            .Where(m => !Regex.IsMatch(m.Groups[1].Value.Trim(), @"^[(\[<`*_]*\s*(owed|tbd|to be supplied|not yet named|none)\b", RegexOptions.IgnoreCase))
            .Select(m => m.Value.Trim())];

    [Fact] // D10: the OWED items are carried into the Run 18 sections of the release notes or known issues (not invented, not dropped)
    public void D10_GivenRun18ReleaseText_WhenRead_ThenLicenseAndScopeRulingCarriedAsOwed()
    {
        var notes = ReadOrFail(Doc("release", "Wrenchwell_1.0_ReleaseNotes.md"));
        var issues = ReadOrFail(Doc("release", "known-issues.md"));
        var run18 = string.Join("\n", SectionsNamed(notes, "install kit").Concat(SectionsNamed(notes, "Run 18")).Select(s => s.Heading + "\n" + s.Body)) + "\n" + Run18Text(issues);
        var problems = OwedProblems(run18);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // D10: no licensor name under docs/release or in a root LICENSE (absent is fine)
    public void D10_GivenReleaseDocsAndRootLicense_WhenScanned_ThenNoLicensorNameInvented()
    {
        var files = Directory.EnumerateFiles(Doc("release"), "*", SearchOption.AllDirectories).ToList();
        var license = Path.Combine(RepoRoot, "LICENSE");
        if (File.Exists(license)) files.Add(license);
        var hits = files.SelectMany(f => LicensorLines(File.ReadAllText(f)).Select(l => $"{Path.GetRelativePath(RepoRoot, f)}: {l}")).ToList();
        Assert.True(hits.Count == 0, "a licensor name was added (it is CascadingWave's to supply):\n" + string.Join("\n", hits));
    }

    [Fact] // D10 planted controls
    public void D10_Control_GivenPlantedText_WhenChecked_ThenProblems()
    {
        const string good = "## Run 18\n- The repository root LICENSE is still owed (F1924).\n- Whether the packs and FIFO costing are in 1.0 scope is still an owed ruling.\n";
        Assert.Empty(OwedProblems(good));
        Assert.Contains(OwedProblems(good.Replace("is still owed (F1924)", "was added", StringComparison.Ordinal)), p => p.Contains("root LICENSE", StringComparison.Ordinal));
        Assert.Contains(OwedProblems(good.Replace("is still an owed ruling", "was ruled in", StringComparison.Ordinal)), p => p.Contains("FIFO", StringComparison.Ordinal));
        Assert.NotEmpty(OwedProblems(string.Empty));

        Assert.Single(LicensorLines("Some text\nLicensor: " + "Example Holdings LLC\n"));
        Assert.Single(LicensorLines("- **Licensor:** " + "Somebody Ltd\n"));
        Assert.Empty(LicensorLines("Licensor: OWED (CascadingWave to supply)\nThe licensor name is CascadingWave's to supply.\n"));
        Assert.Empty(LicensorLines("The FSL text names a licensor; see the owed root LICENSE.\n"));
    }
}
