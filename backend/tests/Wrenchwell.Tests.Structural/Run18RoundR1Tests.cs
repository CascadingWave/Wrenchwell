using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 18 round R1 (workstreams A and B; FX18-1..12; rulings F1953-F1961, F1955 as amended at Gate 3) structural checks, red first (QA). Missing
/// files make a test FAIL with a message. Every scanner has a planted control.
/// S1. FX18-2 M294: a Migrations.cs class 20261208000294_M294_&lt;Name&gt; (Group "M294") and a migrations.lock.json line; the M294 SQL creates
///     app.intake_link_qr_once (org_id, id uuidv7, link_id, qr_token_sealed bytea, expires_at, taken_at, row_version) with a composite primary
///     key (org_id, id), FORCE ROW LEVEL SECURITY, ww_tenant_isolation, the tg_bump_row_version trigger and no DELETE grant; M294 adds no column
///     to app.intake_link (its rowVersion never changes when the QR is taken). IntakeLinkService.cs holds no ConcurrentDictionary.
/// S2. FX18-3 / FX18-4 (F1956): MobileQuarantineService.cs holds no static ConcurrentDictionary window; OrganizationJobs.cs takes
///     pg_advisory_xact_lock (the nightly start).
/// S3. FX18-1 / FX18-6 / FX18-12 docs: docs/install/scaling.md carries the per-server state audit table naming at least IntakeQrOnce,
///     MobileQuarantineService, RequestLimits and the key ring (KeyPath); docs/install/database-bootstrap.md names bootstrap-managed and
///     bootstrap-verify; deploy/env.example states the per-copy meaning of the request limits next to WW_Web__AuthRequestsPerWindow.
/// S4. FX18-8 / FX18-9 tools: Wrenchwell.Tools Program.cs dispatches "bootstrap-managed" and "bootstrap-verify"; BootstrapAsync's role statement
///     is byte-identical to trunk; BootstrapManagedAsync is built (no NotImplementedException) and grants no SUPERUSER, BYPASSRLS or REPLICATION
///     token that is not prefixed by NO.
/// </summary>
public sealed class Run18RoundR1Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private const string QrTable = "intake_link_qr_once";

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string StripSql(string sql) => Regex.Replace(sql.Replace("\r\n", "\n", StringComparison.Ordinal), @"--[^\n]*", string.Empty);

    private static string ReadOrFail(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetFileName(path)} exists ({path})");
        return File.ReadAllText(path);
    }

    private static string M294Sql()
    {
        var files = Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M294_*.sql");
        Assert.True(files.Length == 1, $"exactly one M294_*.sql (found {files.Length})");
        return StripSql(File.ReadAllText(files[0]));
    }

    // ============================================================================ S1 FX18-2 M294

    [Fact] // FX18-2 / S1: M294 is a Migrations.cs class 20261208000294_M294_<Name> (Group "M294") and a migrations.lock.json line
    public void FX18_2_GivenM294_WhenMigrationsAndLockRead_ThenRegistered()
    {
        var migrations = ReadOrFail(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs"));
        Assert.Matches(new Regex(@"\[Migration\(""20261208000294_M294_\w+""\)\]"), migrations);
        Assert.Matches(new Regex(@"Group\s*=>\s*""M294"""), migrations);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject(), p => p.Name.StartsWith("Wrenchwell.Data.Migrations.Sql.M294_", StringComparison.Ordinal));
    }

    [Fact] // FX18-2 / S1 (F1955 amended): M294 creates app.intake_link_qr_once with the composite key, FORCE RLS, the tenant policy, the row-version trigger, no DELETE grant, and the token columns
    public void FX18_2_GivenM294Sql_WhenRead_ThenQrOnceTableIsATenantTable()
    {
        var t = M294Sql();
        Assert.Matches($@"(?i)CREATE TABLE app\.{QrTable}\s*\(", t);
        Assert.Matches(@"(?i)PRIMARY KEY\s*\(\s*org_id\s*,\s*id\s*\)", t);
        Assert.Matches($@"(?i)ALTER TABLE app\.{QrTable}\s+FORCE ROW LEVEL SECURITY", t);
        Assert.Matches($@"(?i)CREATE POLICY ww_tenant_isolation ON app\.{QrTable}\b", t);
        Assert.Matches($@"(?i)CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app\.{QrTable}\b", t);
        Assert.DoesNotMatch($@"(?i)GRANT[^;]*\bDELETE\b[^;]*ON\s+(TABLE\s+)?app\.{QrTable}\b", t);
        Assert.Matches(@"(?i)\bid uuid\b", t);
        Assert.Matches(@"(?i)uuid_extract_version\(\s*id\s*\)\s*=\s*7", t);
        Assert.Matches(@"(?i)\blink_id uuid\b", t);
        Assert.Matches(@"(?i)\bqr_token_sealed bytea\b", t);
        Assert.Matches(@"(?i)\bexpires_at timestamptz\b", t);
        Assert.Matches(@"(?i)\btaken_at timestamptz\b", t);
        Assert.Matches(@"(?i)\brow_version integer\b", t);
    }

    [Fact] // FX18-2 / S1 (F1955 amended): M294 adds nothing to app.intake_link (the token never lives on the link row, so its rowVersion is untouched)
    public void FX18_2_GivenM294Sql_WhenRead_ThenIntakeLinkNotAltered()
    {
        var t = M294Sql();
        Assert.DoesNotMatch(@"(?i)ALTER TABLE (ONLY )?app\.intake_link\s+ADD", t);
        Assert.DoesNotMatch(@"(?i)ALTER TABLE (ONLY )?app\.intake_link\b(?!_)[^;]*qr_token", t);
    }

    [Fact] // FX18-2 / S1: the in-memory holder is gone: IntakeLinkService.cs holds no ConcurrentDictionary (comments excluded)
    public void FX18_2_GivenIntakeLinkService_WhenScanned_ThenNoConcurrentDictionary()
    {
        var text = StripComments(ReadOrFail(Path.Combine(Src, "Wrenchwell.Modules.Work", "IntakeLinkService.cs")));
        Assert.DoesNotContain("ConcurrentDictionary", text, StringComparison.Ordinal);
    }

    // ============================================================================ S2 FX18-3 / FX18-4

    private static readonly Regex StaticWindow = new(@"\bstatic\s+readonly\s+(System\.Collections\.Concurrent\.)?ConcurrentDictionary\b");

    [Fact] // FX18-3 / S2 (F1956): MobileQuarantineService.cs holds no static ConcurrentDictionary window (the per-device window is counted in the database)
    public void FX18_3_GivenMobileQuarantineService_WhenScanned_ThenNoStaticWindow()
    {
        var text = StripComments(ReadOrFail(Path.Combine(Src, "Wrenchwell.Modules.Mobile", "MobileQuarantineService.cs")));
        Assert.DoesNotMatch(StaticWindow, text);
    }

    [Fact] // S2 scanner control: the static-window scanner flags a planted static field and passes an instance field
    public void FX18_3_GivenPlantedStaticWindow_WhenScanned_ThenFlagged()
    {
        Assert.Matches(StaticWindow, "private static readonly ConcurrentDictionary<Guid, (long Minute, int Count)> Window = new();");
        Assert.Matches(StaticWindow, "static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> W = new();");
        Assert.DoesNotMatch(StaticWindow, "private readonly ConcurrentDictionary<Guid, int> _byKey = new();");
    }

    [Fact] // FX18-4 / S2 (F1956): the nightly records start takes pg_advisory_xact_lock (comments excluded)
    public void FX18_4_GivenOrganizationJobs_WhenScanned_ThenAdvisoryXactLock()
    {
        var text = StripComments(ReadOrFail(Path.Combine(Src, "Wrenchwell.Hosting", "OrganizationJobs.cs")));
        var start = text.IndexOf("RunNightlyIfDueAsync(Guid org", StringComparison.Ordinal);
        Assert.True(start >= 0, "RunNightlyIfDueAsync is in OrganizationJobs.cs");
        var end = text.IndexOf("RunNightlyOnRecordAsync(Guid org", start, StringComparison.Ordinal);
        var body = end > start ? text[start..end] : text[start..];
        Assert.Contains("pg_advisory_xact_lock", body, StringComparison.Ordinal);
    }

    // ============================================================================ S3 docs

    private static readonly string[] AuditItems = ["IntakeQrOnce", "MobileQuarantineService", "RequestLimits", "KeyPath"];

    [Fact] // FX18-1 / S3: docs/install/scaling.md carries the per-server state audit table naming at least IntakeQrOnce, MobileQuarantineService, RequestLimits and the key ring (KeyPath)
    public void FX18_1_GivenScalingDoc_WhenRead_ThenAuditTableNamesPerServerState()
    {
        var lines = ReadOrFail(Path.Combine(RepoRoot, "docs", "install", "scaling.md")).Split('\n');
        var rows = lines.Where(l => l.TrimStart().StartsWith('|')).ToList();
        Assert.True(rows.Count >= 5, $"a markdown audit table (header, rule, rows): {rows.Count} table lines");
        var missing = AuditItems.Where(i => !rows.Any(r => r.Contains(i, StringComparison.Ordinal))).ToList();
        Assert.True(missing.Count == 0, "audit table rows name: " + string.Join(", ", missing));
    }

    [Fact] // FX18-12 / S3: docs/install/database-bootstrap.md names bootstrap-managed and bootstrap-verify
    public void FX18_12_GivenDatabaseBootstrapDoc_WhenRead_ThenNamesBothVerbs()
    {
        var text = ReadOrFail(Path.Combine(RepoRoot, "docs", "install", "database-bootstrap.md"));
        Assert.Contains("bootstrap-managed", text, StringComparison.Ordinal);
        Assert.Contains("bootstrap-verify", text, StringComparison.Ordinal);
    }

    [Fact] // FX18-6 / S3 (F1954): deploy/env.example states the per-copy meaning near WW_Web__AuthRequestsPerWindow (within the 8 lines above it)
    public void FX18_6_GivenEnvExample_WhenRead_ThenRequestLimitsArePerCopy()
    {
        var lines = ReadOrFail(Path.Combine(RepoRoot, "deploy", "env.example")).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var at = Array.FindIndex(lines, l => l.StartsWith("WW_Web__AuthRequestsPerWindow=", StringComparison.Ordinal));
        Assert.True(at >= 0, "env.example sets WW_Web__AuthRequestsPerWindow");
        var near = string.Join("\n", lines[Math.Max(0, at - 8)..(at + 1)]);
        Assert.Contains("per copy", near, StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ S4 tools and bootstrap source

    [Theory] // FX18-8 / FX18-9 / S4: Wrenchwell.Tools dispatches the two new verbs
    [InlineData("bootstrap-managed")]
    [InlineData("bootstrap-verify")]
    public void FX18_8_GivenToolsProgram_WhenRead_ThenVerbDispatched(string verb)
    {
        var text = StripComments(ReadOrFail(Path.Combine(Src, "Wrenchwell.Tools", "Program.cs")));
        Assert.Contains($"case \"{verb}\"", text, StringComparison.Ordinal);
    }

    private static string SetupSource() => ReadOrFail(Path.Combine(Src, "Wrenchwell.Data", "Setup", "DatabaseSetup.cs"));

    /// <summary>The text of a method of DatabaseSetup.cs from its signature to the next member's doc comment or signature.</summary>
    private static string MethodRegion(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{signature} is in DatabaseSetup.cs");
        var next = Regex.Match(source[(start + signature.Length)..], @"\n\s*(///|public |private |internal )");
        return next.Success ? source.Substring(start, signature.Length + next.Index) : source[start..];
    }

    [Fact] // FX18-8 / S4: the existing superuser bootstrap's role statement is byte-identical to trunk (the existing path is untouched)
    public void FX18_8_GivenBootstrapAsync_WhenRead_ThenRoleStatementUnchanged()
    {
        var region = MethodRegion(SetupSource(), "public static async Task BootstrapAsync(");
        Assert.Contains("$\"{verb} ROLE {role} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{pw}'\"", region, StringComparison.Ordinal);
        Assert.Contains("$\"{biVerb} ROLE {ReportingRole} NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS\"", region, StringComparison.Ordinal);
    }

    /// <summary>Tokens SUPERUSER, BYPASSRLS, REPLICATION (and CREATEROLE / CREATEDB granted to an app role) not prefixed by NO.</summary>
    private static readonly Regex DangerousGrant = new(@"(?<![A-Za-z_])(?<!NO)(SUPERUSER|BYPASSRLS|REPLICATION)\b");

    [Fact] // FX18-8 / S4: BootstrapManagedAsync is built (no NotImplementedException) and its code grants no SUPERUSER, BYPASSRLS or REPLICATION that is not NO-prefixed (comments excluded)
    public void FX18_8_GivenBootstrapManagedAsync_WhenScanned_ThenBuiltAndNoDangerousAttribute()
    {
        var region = StripComments(MethodRegion(SetupSource(), "BootstrapManagedAsync("));
        Assert.DoesNotContain("NotImplementedException", region, StringComparison.Ordinal);
        var hits = DangerousGrant.Matches(region).Select(m => m.Value).ToList();
        Assert.True(hits.Count == 0, "attributes granted without NO: " + string.Join(", ", hits));
    }

    [Fact] // S4 scanner control: the attribute scanner flags a planted grant and passes the NO-prefixed forms
    public void FX18_8_GivenPlantedAttributes_WhenScanned_ThenFlaggedOrPassed()
    {
        Assert.Matches(DangerousGrant, "CREATE ROLE ww_app LOGIN SUPERUSER");
        Assert.Matches(DangerousGrant, "ALTER ROLE ww_app BYPASSRLS");
        Assert.Matches(DangerousGrant, "ALTER ROLE ww_app REPLICATION;");
        Assert.DoesNotMatch(DangerousGrant, "LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD");
        Assert.DoesNotMatch(DangerousGrant, "rolsuper rolbypassrls"); // lower-case catalogue column names are reads, not grants
    }
}
