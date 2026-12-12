using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 9 round R7 (platform and export: PEN-48 to PEN-53, AM-09, AM-23, AM-25, and the R6 create routes' operation ids; D23 to D30) structural
/// checks, red first (QA). Every scanner has a planted control proving it can fail; the R3 matchers are reused (Run9RoundR3Tests.EventFindings,
/// TableFindings; Run9RoundR5Tests.AmFindings). The binding API contract is the doc comment of
/// backend/tests/Wrenchwell.Tests.Integration/Run9/R7Support.cs T1 to T10. QA decisions (each lives here once):
/// V1. Events: the 10 three-segment R7 names are string constants of some Contracts class, each backticked in docs/audit/event-catalog.md; the
///     legacy two-segment pack_switch.changed becomes ConfigEvents.PackSwitchChanged (Config.Contracts) with its catalog row, and the literal leaves
///     PackSwitchService.
/// V2. Migrations: R7 schema lives in M110 to M119 only (M001 to M100 frozen), registered in Migrations.cs and the lock file; additive or relaxing
///     only; no extension. The five tables follow the conventions (composite PK, UUIDv7, FORCE RLS, ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no
///     DELETE grant, tg_bump_row_version, tg_reject_delete, tg_immutable_keys); four have a record type (purge false), packet_required_item the
///     reference-data exemption; each has a SchemaCatalogExtras row and a Run 9 Isolation class with NC1_ and NC2_.
/// V3. CHECK lists restate the full value sets of the spec (item_kind, export_ref_kind, key_source, upgrade_outcome, source, trigger, outcome,
///     check_basis); app.clock_template gains pack_id uuid with a key to platform.pack (spec 2.2: the other three tables reuse their R2 to R5
///     columns); platform.migration_ids() is SECURITY DEFINER with the pinned search path and granted to ww_app; app.export_protection has no column
///     that could hold key material, a fingerprint, a salt, a nonce or the signature.
/// V4. Seeds, jobs and seams: record types, the clock_drift notification type, rule sets platform.clock (5, 60, none) and mobile.offline (60);
///     ReleaseRecordJobs and ClockHealthJobs in Hosting and the per-organization cycle; ITimeSourceProvider and IUpgradeLogReader (Platform.Contracts),
///     IPackSwitchBlocker (Config.Contracts), IPacketItemFinder (Reporting.Contracts); the clock code references no HttpClient, socket or NTP
///     client; the switch path writes no signature table; the AI and Automation modules never reach an R7 writer; cover strings carry no claim word
///     and keep the fixed footer; keyB64 and passphrase are secret names of the audit writer; release-record.json is embedded in the Api (and named
///     in the Worker project) with migration_list equal to the [Migration] ids and the build's version.
/// V5. AM doc scans read the repo module rows, the entries and docs/requirements/run9-amendment-log.md, with planted-old-text controls; AM-25-AC2's
///     id check reads the KB Business_Requirements pack files (WW_KB_ROOT, default the product working folder).
/// </summary>
public sealed class Run9RoundR7Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string StripSql(string sql) => Regex.Replace(sql.Replace("\r\n", "\n", StringComparison.Ordinal), @"--[^\n]*", string.Empty);

    private static readonly string[] Excluded = ["bin", "obj"];

    private static IEnumerable<string> SourceFiles(string root, params string[] patterns) =>
        patterns.SelectMany(p => Directory.EnumerateFiles(root, p, SearchOption.AllDirectories))
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    private static string Catalog => File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));

    private static string Doc(params string[] parts) => File.ReadAllText(Path.Combine([RepoRoot, .. parts])).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static Type[] TypesOf(string assembly)
    {
        try
        {
            return Assembly.Load(new AssemblyName(assembly)).GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return [.. e.Types.OfType<Type>()];
        }
        catch (FileNotFoundException)
        {
            return [];
        }
    }

    // ============================================================================ V1: events

    public static TheoryData<string> R7Events() =>
    [
        "reporting.packet.cover_built", "reporting.packet_item.registered", "reporting.packet_item.retired", "export.protection.applied", "platform.release_record.recorded",
        "platform.install_check.completed", "platform.install_check.failed", "platform.clock_check.drift_detected", "platform.clock_check.recovered", "config.pack_switch.blocked",
    ];

    private static readonly Lazy<HashSet<string>> ContractConsts = new(() =>
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.GetFiles(AppContext.BaseDirectory, "Wrenchwell.*.Contracts.dll"))
        {
            foreach (var t in TypesOf(Path.GetFileNameWithoutExtension(f)))
            {
                foreach (var fld in t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(x => x.IsLiteral && x.FieldType == typeof(string)))
                    set.Add((string)fld.GetRawConstantValue()!);
            }
        }

        return set;
    });

    [Theory] // spec 7 / RS audit (O3): each R7 event is a constant of a Contracts class and backticked in the event catalog (red until R7)
    [MemberData(nameof(R7Events))]
    public void R7_Events_GivenNewEvent_WhenScanned_ThenConstantAndCatalogued(string name)
    {
        var f = Run9RoundR3Tests.EventFindings(name, ContractConsts.Value, Catalog);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // V1 / PEN-52 (K6 A5): ConfigEvents.PackSwitchChanged = "pack_switch.changed" in Config.Contracts, the missing catalog row added, and the literal gone from PackSwitchService (red until R7)
    public void PEN52_GivenLegacySwitchEvent_WhenScanned_ThenConstantCatalogRowAndNoLiteral()
    {
        var t = TypesOf("Wrenchwell.Modules.Config.Contracts").FirstOrDefault(x => x.Name == "ConfigEvents");
        Assert.True(t is not null, "a ConfigEvents class in Wrenchwell.Modules.Config.Contracts");
        Assert.Equal("pack_switch.changed", t!.GetField("PackSwitchChanged")?.GetRawConstantValue() as string);
        Assert.Contains("`pack_switch.changed`", Catalog, StringComparison.Ordinal);
        Assert.DoesNotContain("\"pack_switch.changed\"", StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Config", "PackSwitchService.cs"))), StringComparison.Ordinal);
    }

    [Fact] // V1 control: a planted unknown name is reported; an existing catalogued Run 9 constant passes
    public void R7_Events_Control_GivenPlantedAndExisting_WhenScanned_ThenReportedOrClean()
    {
        Assert.NotEmpty(Run9RoundR3Tests.EventFindings("platform.qa.no_such_event", ContractConsts.Value, Catalog));
        Assert.Empty(Run9RoundR3Tests.EventFindings("assets.hold.placed", ContractConsts.Value, Catalog));
    }

    // ============================================================================ V2: M110 to M119

    private static string[] R7Files() =>
        [.. Directory.GetFiles(SqlDir, "M1*.sql").Where(f => Regex.IsMatch(Path.GetFileName(f), @"^M11\d_")).OrderBy(f => f, StringComparer.Ordinal)];

    private static string R7Sql()
    {
        var files = R7Files();
        Assert.True(files.Length > 0, "Migrations/Sql/M110_*.sql to M119_*.sql exist (R7 uses M110 to M119)");
        return string.Join("\n", files.Select(f => StripSql(File.ReadAllText(f))));
    }

    [Fact] // V2: every R7 migration (M110 to M119) is registered in Migrations.cs and the lock file; no DROP TABLE, DROP COLUMN or RENAME; no CREATE EXTENSION
    public void R7_GivenMigrations_WhenRead_ThenRegisteredLockedAdditive()
    {
        var files = R7Files();
        Assert.NotEmpty(files);
        var registry = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs"));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        var locked = doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var f in files)
        {
            var name = Path.GetFileNameWithoutExtension(f);
            var no = name[1..4];
            Assert.Matches($@"\[Migration\(""\d{{8}}000{no}_{Regex.Escape(name)}""\)\]", registry);
            Assert.Contains("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(f), locked);
        }

        var sql = R7Sql();
        Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN)\b|\bRENAME\s+(COLUMN|TO)\b", sql);
        Assert.DoesNotMatch(@"(?i)CREATE\s+EXTENSION", sql);
    }

    [Fact] // V2 control (green guard of the freeze): the R7 range regex picks M110..M119 and never M100 or M120
    public void R7_Control_GivenFileNames_WhenMatched_ThenRangeOnly()
    {
        Assert.Matches(@"^M11\d_", "M110_PlatformExport.sql");
        Assert.DoesNotMatch(@"^M11\d_", "M100_CouplingValidityChecklistsHooks.sql");
        Assert.DoesNotMatch(@"^M11\d_", "M120_Later.sql");
    }

    public static TheoryData<string> NewTables() => ["packet_required_item", "export_protection", "release_record", "install_check_result", "clock_check"];

    [Theory] // V2 conventions (red until R7)
    [MemberData(nameof(NewTables))]
    public void R7_GivenNewTable_WhenRead_ThenConventions(string table)
    {
        var sql = R7Sql();
        var f = Run9RoundR3Tests.TableFindings(sql, table);
        foreach (var trg in new[] { "tg_bump_row_version", "tg_reject_delete", "tg_immutable_keys" })
        {
            if (!Regex.IsMatch(sql, $@"(?is)CREATE\s+TRIGGER\s+{trg}\s+BEFORE\s+(UPDATE|DELETE)\s+ON\s+app\.{table}\b")) f.Add(trg);
        }

        Assert.True(f.Count == 0, $"app.{table}: " + string.Join("; ", f));
    }

    [Theory] // V2 / RS retention (O3): a record type (event created, purge false) for each new table with a record and a SchemaCatalogExtras row (red until R7)
    [InlineData("export_protection", "export_protection")]
    [InlineData("release_record", "release_record")]
    [InlineData("install_check_result", "install_check_result")]
    [InlineData("clock_check", "clock_check")]
    public void R7_GivenNewTable_WhenRegistrationRead_ThenRecordTypeAndCatalogRow(string table, string code)
    {
        using var seed = Seed();
        var hit = seed.RootElement.GetProperty("record_types").EnumerateArray().Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == "app." + table).ToList();
        Assert.True(hit.Count == 1, $"system-seed.json has one record type for app.{table} (found {hit.Count})");
        Assert.Equal(code, hit[0].GetProperty("code").GetString());
        Assert.Equal("created", hit[0].GetProperty("event").GetString());
        Assert.False(hit[0].GetProperty("purge").GetBoolean(), $"{table}: purge false");
        Assert.Matches($@"new\(""app"",\s*""{table}""", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")));
    }

    [Fact] // V2 / PEN-48 design: app.packet_required_item is reference data: an exemption row (reason class "reference data") in docs/audit/table-registration.md and a SchemaCatalogExtras row, no record type (red until R7)
    public void PEN48_GivenRequiredItemTable_WhenRegistrationRead_ThenReferenceDataExemption()
    {
        var row = Doc("docs", "audit", "table-registration.md").Split('\n').FirstOrDefault(l => l.StartsWith("| `app.packet_required_item` |", StringComparison.Ordinal));
        Assert.True(row is not null && row.Contains("| reference data |", StringComparison.Ordinal), "an exemption row for app.packet_required_item with reason class reference data");
        Assert.Matches(@"new\(""app"",\s*""packet_required_item""", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")));
    }

    [Fact] // O1 / D28: a Run 9 integration class with "Isolation" in its name names each R7 table and carries NC1_ and NC2_ (green once the class exists)
    public void R7_GivenIsolationClasses_WhenScanned_ThenEveryTableCovered()
    {
        var dir = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Run9");
        var classes = Directory.GetFiles(dir, "*.cs").Select(File.ReadAllText)
            .Where(t => Regex.IsMatch(t, @"\bclass\s+\w*Isolation\w*\b") && t.Contains("NC1_", StringComparison.Ordinal) && t.Contains("NC2_", StringComparison.Ordinal)).ToList();
        foreach (var table in new[] { "packet_required_item", "export_protection", "release_record", "install_check_result", "clock_check" })
            Assert.True(classes.Any(t => t.Contains($"\"{table}\"", StringComparison.Ordinal)), $"an Isolation class names {table} with NC1_ and NC2_");
    }

    // ============================================================================ V3: CHECK lists, columns, function

    private static bool CheckLists(string sql, string column, params string[] values)
    {
        var m = Regex.Match(sql, $@"(?is)\b{column}\b[^;,]*?CHECK\s*\(\s*{column}\s+IN\s*\(([^)]*)\)");
        if (!m.Success) m = Regex.Match(sql, $@"(?is)CHECK\s*\(\s*\(?\s*{column}\s+IN\s*\(([^)]*)\)");
        return m.Success && values.All(v => m.Groups[1].Value.Contains($"'{v}'", StringComparison.Ordinal));
    }

    private static string CreateOf(string sql, string table) => Regex.Match(sql, $@"(?is)CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?app\.{table}\s*\(.*?\);").Value;

    /// <summary>The CREATE TABLE of app.<paramref name="table"/> plus its ALTER TABLE statements (inline or table-level CHECKs).</summary>
    private static string TableText(string sql, string table) =>
        CreateOf(sql, table) + "\n" + string.Join("\n", Regex.Matches(sql, $@"(?is)ALTER\s+TABLE\s+(ONLY\s+)?app\.{table}\b[^;]*;").Select(m => m.Value));

    public static List<string> SchemaFindings(string sql)
    {
        var f = new List<string>();
        foreach (var (table, column, values) in new (string, string, string[])[]
                 {
                     ("packet_required_item", "item_kind", ["document", "certification", "record", "inspection", "attachment_category"]),
                     ("export_protection", "export_ref_kind", ["export_manifest", "background_job"]),
                     ("export_protection", "key_source", ["key", "passphrase"]),
                     ("release_record", "upgrade_outcome", ["succeeded", "failed", "rolled_back"]),
                     ("release_record", "source", ["install", "upgrade"]),
                     ("install_check_result", "trigger", ["install", "upgrade", "manual"]),
                     ("install_check_result", "outcome", ["pass", "warn", "fail", "error"]),
                     ("clock_check", "outcome", ["ok", "drift", "provider_unavailable"]),
                     ("clock_check", "check_basis", ["database", "database_and_provider"]),
                 })
        {
            if (!CheckLists(TableText(sql, table), column, values)) f.Add($"app.{table}.{column} CHECK ({string.Join(", ", values)})");
        }

        if (!sql.Contains("ux_release_record_version", StringComparison.Ordinal)) f.Add("ux_release_record_version");
        if (!Regex.IsMatch(sql, @"(?is)install_check_result[^;]*FOREIGN\s+KEY\s*\(\s*org_id\s*,\s*release_record_id\s*\)\s*REFERENCES\s+app\.release_record\s*\(\s*org_id\s*,\s*id\s*\)")) f.Add("install_check_result (org_id, release_record_id) key");
        if (!Regex.IsMatch(sql, @"(?is)ALTER\s+TABLE\s+app\.clock_template\s+[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?pack_id\s+uuid")) f.Add("app.clock_template.pack_id uuid");
        if (!Regex.IsMatch(sql, @"(?is)clock_template[^;]*FOREIGN\s+KEY\s*\(\s*pack_id\s*\)\s*REFERENCES\s+platform\.pack")) f.Add("clock_template.pack_id key to platform.pack");
        var fn = Regex.Match(sql, @"(?is)CREATE\s+(OR\s+REPLACE\s+)?FUNCTION\s+platform\.migration_ids\s*\(\s*\).*?(\$\$|\$function\$).*?(\$\$|\$function\$)[^;]*;").Value;
        if (fn.Length == 0) f.Add("function platform.migration_ids()");
        else
        {
            if (!Regex.IsMatch(fn, @"(?i)SECURITY\s+DEFINER")) f.Add("platform.migration_ids() SECURITY DEFINER");
            if (!Regex.IsMatch(fn, @"(?i)SET\s+search_path\s*=\s*pg_catalog\s*,\s*platform\s*,\s*pg_temp")) f.Add("platform.migration_ids() search_path pg_catalog, platform, pg_temp");
        }

        if (!Regex.IsMatch(sql, @"(?i)GRANT\s+EXECUTE\s+ON\s+FUNCTION\s+platform\.migration_ids\s*\(\s*\)\s+TO\s+ww_app")) f.Add("GRANT EXECUTE ON FUNCTION platform.migration_ids() TO ww_app");
        var protection = CreateOf(sql, "export_protection");
        foreach (Match col in Regex.Matches(protection, @"(?im)^\s*([a-z_][a-z0-9_]*)\s+(text|bytea|jsonb|varchar|character)"))
        {
            var name = col.Groups[1].Value;
            if (name != "key_source" && Regex.IsMatch(name, @"(^|_)(key|keys|fingerprint|signature|sig|salt|nonce|iv|secret|passphrase|hmac_value)(_|$)")) f.Add($"export_protection.{name} could hold secret material");
        }

        return f;
    }

    [Fact] // V3 / spec 2: the R7 migrations carry the CHECK lists, the release key, the composite key of the check, clock_template.pack_id, platform.migration_ids() hardened and granted, and no secret-capable column on export_protection (red until R7)
    public void R7_GivenMigrations_WhenRead_ThenChecksColumnsAndFunction()
    {
        var f = SchemaFindings(R7Sql());
        Assert.True(f.Count == 0, "missing: " + string.Join("; ", f));
    }

    [Fact] // V3 control: an empty text reports the findings; a planted export_protection with a salt column is reported; a planted complete check list passes
    public void R7_Control_GivenPlantedSql_WhenMatched_ThenFindings()
    {
        Assert.Contains("ux_release_record_version", SchemaFindings(string.Empty));
        var salty = "CREATE TABLE app.export_protection (\n  org_id uuid NOT NULL,\n  key_salt text,\n  key_source text CHECK (key_source IN ('key','passphrase')) NOT NULL\n);";
        Assert.Contains("export_protection.key_salt could hold secret material", SchemaFindings(salty));
        Assert.DoesNotContain(SchemaFindings(salty), x => x.StartsWith("app.export_protection.key_source", StringComparison.Ordinal));
    }

    // ============================================================================ V4: seeds, jobs, seams, scans

    [Fact] // V4 / spec 2.3: the clock_drift notification type and the rule sets platform.clock (tolerance 5, interval 60, provider none) and mobile.offline (staleness 60) are seeded (red until R7)
    public void R7_GivenSeed_WhenRead_ThenNotificationTypeAndRuleSets()
    {
        using var seed = Seed();
        Assert.Contains(seed.RootElement.GetProperty("notification_types").EnumerateArray(), n => n.GetProperty("code").GetString() == "clock_drift");
        var sets = seed.RootElement.GetProperty("rule_sets").EnumerateArray().ToList();
        string? Value(string set, string key)
        {
            var s = sets.FirstOrDefault(x => x.GetProperty("name").GetString() == set);
            if (s.ValueKind != JsonValueKind.Object) return null;
            var v = s.GetProperty("values").EnumerateArray().FirstOrDefault(x => x.GetProperty("key").GetString() == key);
            if (v.ValueKind != JsonValueKind.Object) return null;
            foreach (var k in new[] { "number", "text", "bool" })
                if (v.TryGetProperty(k, out var e)) return e.ToString();
            return string.Empty;
        }

        Assert.Equal("5", Value("platform.clock", "clock.tolerance_seconds"));
        Assert.Equal("60", Value("platform.clock", "clock.check_interval_minutes"));
        Assert.Equal("none", Value("platform.clock", "clock.provider"));
        Assert.Equal("60", Value("mobile.offline", "offline.status_staleness_minutes"));
    }

    [Fact] // V4 / spec 4: ReleaseRecordJobs and ClockHealthJobs exist in Hosting and are called by the per-organization cycle (red until R7)
    public void R7_GivenHosting_WhenRead_ThenJobsRegistered()
    {
        var hosting = Path.Combine(Src, "Wrenchwell.Hosting");
        var all = string.Join("\n", SourceFiles(hosting, "*.cs").Select(File.ReadAllText));
        var cycle = File.ReadAllText(Path.Combine(hosting, "OrganizationJobs.cs"));
        foreach (var job in new[] { "ReleaseRecordJobs", "ClockHealthJobs" })
        {
            Assert.Matches($@"class\s+{job}\b", all);
            Assert.Contains(job, cycle, StringComparison.Ordinal);
        }
    }

    [Theory] // V4 / spec 4: the seams live in the named Contracts assemblies (red until R7)
    [InlineData("Wrenchwell.Modules.Platform.Contracts", "ITimeSourceProvider", "ReadAsync")]
    [InlineData("Wrenchwell.Modules.Platform.Contracts", "IUpgradeLogReader", null)]
    [InlineData("Wrenchwell.Modules.Config.Contracts", "IPackSwitchBlocker", "FindAsync")]
    [InlineData("Wrenchwell.Modules.Reporting.Contracts", "IPacketItemFinder", null)]
    public void R7_GivenContracts_WhenReflected_ThenSeamExists(string assembly, string name, string? method)
    {
        var t = TypesOf(assembly).FirstOrDefault(x => x.IsInterface && x.Name == name);
        Assert.True(t is not null, $"{name} in {assembly}");
        if (method is not null) Assert.NotNull(t!.GetMethod(method));
        if (name == "IPackSwitchBlocker")
            Assert.Equal([typeof(string), typeof(Guid?), typeof(CancellationToken)], t!.GetMethod("FindAsync")!.GetParameters().Select(p => p.ParameterType).ToArray());
    }

    private static readonly Regex Egress = new(@"\b(HttpClient|IHttpClientFactory|Socket|TcpClient|UdpClient|NtpClient|Dns\.|WebRequest|HttpWebRequest)\b");

    public static List<string> EgressFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => Egress.IsMatch(StripComments(f.Text))).Select(f => f.File)];

    [Fact] // V4 / O6 / PEN-51-AC3: no file of the clock code (ClockHealthJobs, ITimeSourceProvider and its implementations) references HttpClient, a socket or an NTP client (red until the files exist)
    public void PEN51_GivenClockCode_WhenScanned_ThenNoEgress()
    {
        var files = SourceFiles(Src, "*.cs").Select(f => (File: Path.GetRelativePath(Src, f), Text: File.ReadAllText(f)))
            .Where(f => Regex.IsMatch(f.Text, @"\bclass\s+ClockHealthJobs\b|\binterface\s+ITimeSourceProvider\b|:\s*[^{]*\bITimeSourceProvider\b")).ToList();
        Assert.True(files.Count >= 3, $"the clock code is found: ClockHealthJobs, ITimeSourceProvider, the null and fake providers (found {files.Count})");
        var bad = EgressFindings(files);
        Assert.True(bad.Count == 0, "egress in the clock code: " + string.Join(", ", bad));
    }

    [Fact] // V4 control: a planted provider with HttpClient is named; a clean one is not
    public void PEN51_Control_GivenPlantedProvider_WhenScanned_ThenNamed()
    {
        Assert.Equal(["p.cs"], EgressFindings([("p.cs", "class P : ITimeSourceProvider { HttpClient c; }")]));
        Assert.Empty(EgressFindings([("p.cs", "class P : ITimeSourceProvider { /* HttpClient never */ }")]));
    }

    private static readonly Regex SignatureWrite = new(
        @"(?is)(Set<\s*(Record)?Signature\s*>\s*\(\s*\)\s*\.\s*(Add|Update|Remove)|\b(db|context)\.(Add|Update|Remove)\s*\(\s*new\s+(Record)?Signature\b|(INSERT\s+INTO|UPDATE|DELETE\s+FROM)\s+app\.(record_)?signature\b)");

    public static List<string> SwitchPathFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => SignatureWrite.IsMatch(StripComments(f.Text))).Select(f => f.File)];

    [Fact] // V4 / PEN-52-AC6 (RS signatures): PackSwitchService and every IPackSwitchBlocker implementation write no row of app.signature or app.record_signature (red until the blockers exist)
    public void PEN52_AC6_GivenSwitchPath_WhenScanned_ThenNoSignatureWrite()
    {
        var files = SourceFiles(Src, "*.cs").Select(f => (File: Path.GetRelativePath(Src, f), Text: File.ReadAllText(f)))
            .Where(f => f.File.EndsWith("PackSwitchService.cs", StringComparison.Ordinal) || Regex.IsMatch(f.Text, @"class\s+\w+[^{]*:\s*[^{]*\bIPackSwitchBlocker\b")).ToList();
        Assert.True(files.Count >= 2, $"PackSwitchService and at least one IPackSwitchBlocker implementation (found {files.Count})");
        var bad = SwitchPathFindings(files);
        Assert.True(bad.Count == 0, "the switch path writes a signature table: " + string.Join(", ", bad));
    }

    [Fact] // V4 control: planted writes are named; a read is not
    public void PEN52_Control_GivenPlantedWrites_WhenScanned_ThenNamed()
    {
        Assert.Equal(["a.cs"], SwitchPathFindings([("a.cs", "db.Set<RecordSignature>().Add(x);")]));
        Assert.Equal(["b.cs"], SwitchPathFindings([("b.cs", "\"UPDATE app.signature SET state = 'x'\"")]));
        Assert.Empty(SwitchPathFindings([("c.cs", "await db.Set<RecordSignature>().AnyAsync(s => s.PackRecordId == id);")]));
    }

    public static List<string> AiWriterFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => Regex.IsMatch(StripComments(f.Text),
                @"CoverSheetBuilder|ExportProtectionService|ReleaseRecordJobs|InstallCheckService|ClockHealthJobs|IPackSwitchBlocker|HoldStatusReader|packet_required_item|export_protection|release_record|install_check_result|clock_check"))
            .Select(f => f.File)];

    [Fact] // V4 / D30, O6: the AI and Automation modules never reference an R7 writer or table
    public void R7_GivenAiAndAutomation_WhenScanned_ThenNoWritePath()
    {
        var dirs = Directory.GetDirectories(Src, "Wrenchwell.Modules.*").Where(d => Regex.IsMatch(Path.GetFileName(d), @"\.(Automation|Ai|AI)(\.|$)")).ToList();
        Assert.NotEmpty(dirs);
        var bad = AiWriterFindings(dirs.SelectMany(d => SourceFiles(d, "*.cs")).Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))));
        Assert.True(bad.Count == 0, "AI or automation reaching an R7 writer: " + string.Join(", ", bad));
    }

    [Fact] // V4 control
    public void R7_Control_GivenPlantedAiFile_WhenScanned_ThenNamed()
    {
        Assert.Equal(["a.cs"], AiWriterFindings([("a.cs", "class X { ExportProtectionService s; }")]));
        Assert.Empty(AiWriterFindings([("a.cs", "class X { }")]));
    }

    public const string Footer = "This cover lists items found, not found and past their date in the records at the time shown. It is a list of facts. It is not a statement that any requirement is met.";

    private static readonly Regex Claim = new(@"(?i)\b(compliant|compliance achieved|passed|approved|certified as meeting)\b");

    /// <summary>The string literals of <paramref name="code"/> that carry a claim word (comments removed).</summary>
    public static List<string> ClaimFindings(string code) =>
        [.. Regex.Matches(StripComments(code), "\"(?:[^\"\\\\]|\\\\.)*\"").Select(m => m.Value).Where(s => Claim.IsMatch(s))];

    [Fact] // PEN-48-AC3 / O6: the cover strings (every file declaring CoverSheetBuilder or a cover string class) carry no claim word and the fixed footer text is present (red until R7)
    public void PEN48_AC3_GivenCoverStrings_WhenScanned_ThenNoClaimAndFooter()
    {
        var files = SourceFiles(Src, "*.cs").Where(f => Regex.IsMatch(File.ReadAllText(f), @"\bclass\s+(CoverSheetBuilder|Cover\w*Strings?)\b")).ToList();
        Assert.True(files.Count >= 1, "CoverSheetBuilder exists (Wrenchwell.Modules.Reporting)");
        var text = string.Join("\n", files.Select(File.ReadAllText));
        var bad = ClaimFindings(text);
        Assert.True(bad.Count == 0, "claim words in the cover strings: " + string.Join(", ", bad));
        Assert.Contains(Footer, text, StringComparison.Ordinal);
    }

    [Fact] // PEN-48-AC3 negative control: an injected "Compliant" string is found; the footer and the status words present, missing, expired are not claims
    public void PEN48_AC3_Control_GivenInjectedClaim_WhenScanned_ThenFound()
    {
        Assert.Equal(["\"Compliant\""], ClaimFindings("class CoverSheetBuilder { string s = \"Compliant\"; }"));
        Assert.Empty(ClaimFindings($"class CoverSheetBuilder {{ string f = \"{Footer}\"; string[] w = [\"present\", \"missing\", \"expired\"]; }}"));
    }

    [Theory] // V4 / PEN-49 design (RS export): the protected-download request names are secret names of the audit writer, so a body that reaches an audit payload is redacted
    [InlineData("passphrase")]
    [InlineData("keyB64")]
    [InlineData("key_b64")]
    public void PEN49_GivenRequestNames_WhenAuditWriterAsked_ThenSecret(string name)
    {
        var writer = TypesOf("Wrenchwell.Modules.Audit").FirstOrDefault(t => t.Name == "AuditWriter");
        Assert.True(writer is not null, "AuditWriter");
        var m = writer!.GetMethod("IsSecretName", BindingFlags.Public | BindingFlags.Static);
        Assert.True((bool)m!.Invoke(null, [name])!, $"{name} is a secret name");
    }

    private static IReadOnlyList<string> MigrationAttributeIds() =>
        [.. Regex.Matches(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")), @"\[Migration\(""([^""]+)""\)\]").Select(m => m.Groups[1].Value)];

    public static List<string> MigrationListFindings(IEnumerable<string> listed, IEnumerable<string> attributes)
    {
        var a = attributes.ToHashSet(StringComparer.Ordinal);
        var l = listed.ToHashSet(StringComparer.Ordinal);
        return [.. a.Except(l).Select(x => "not listed: " + x), .. l.Except(a).Select(x => "not a migration: " + x)];
    }

    [Fact] // PEN-50-AC6 / SAF-50b: release-record.json is embedded in the Api (and named by the Worker project); its migration_list equals the [Migration] ids and its version equals the build's informational version (red until R7)
    public void PEN50_AC6_GivenEmbeddedReleaseRecord_WhenRead_ThenMigrationListAndVersionMatchBuild()
    {
        var api = Assembly.Load(new AssemblyName("Wrenchwell.Api"));
        var name = api.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("release-record.json", StringComparison.Ordinal));
        Assert.True(name is not null, "release-record.json is an embedded resource of Wrenchwell.Api");
        using var s = api.GetManifestResourceStream(name!)!;
        using var doc = JsonDocument.Parse(s);
        var listed = doc.RootElement.GetProperty("migration_list").EnumerateArray().Select(e => e.GetString()!).ToList();
        var f = MigrationListFindings(listed, MigrationAttributeIds());
        Assert.True(f.Count == 0, string.Join("; ", f));
        var info = api.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty;
        Assert.Equal(info.Split('+')[0], doc.RootElement.GetProperty("version").GetString());
        Assert.Contains("release-record.json", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Worker", "Wrenchwell.Worker.csproj")), StringComparison.Ordinal);
    }

    [Fact] // PEN-50-AC6 negative control: a list missing one [Migration] id is reported; the full list is clean
    public void PEN50_AC6_Control_GivenListMissingAnId_WhenCompared_ThenReported()
    {
        var ids = MigrationAttributeIds();
        Assert.True(ids.Count >= 90, $"the [Migration] ids are read ({ids.Count})");
        Assert.Equal(["not listed: " + ids[^1]], MigrationListFindings(ids.Take(ids.Count - 1), ids));
        Assert.Empty(MigrationListFindings(ids, ids));
    }

    // ============================================================================ routes

    private static readonly Lazy<bool> TestDb = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name") ?? throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env first.");
        if (!run.EndsWith("_test", StringComparison.Ordinal)) Environment.SetEnvironmentVariable("WW_Db__Name", run.Trim() + "_test");
        return true;
    });

    private static async Task<List<RouteEndpoint>> EndpointsAsync()
    {
        _ = TestDb.Value;
        await using var factory = new WebApplicationFactory<Program>();
        return [.. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()];
    }

    private static string Norm(string route) => Regex.Replace(route.TrimEnd('/'), @"\{[^}]+\}", "{}");

    private static List<RouteEndpoint> Hits(List<RouteEndpoint> all, string method, string route) =>
        [.. all.Where(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Contains(method))];

    public static TheoryData<string, string, string, string> NewRoutes() => new()
    {
        { "GET", "/api/v1/packet-required-items", "reports", "view" },
        { "POST", "/api/v1/exports/{}/protected-file", "records", "export" },
        { "GET", "/api/v1/about/install-checks", "configuration", "view" },
        { "GET", "/api/v1/about/install-checks/{}", "configuration", "view" },
        { "POST", "/api/v1/about/install-check", "configuration", "administer" },
        { "GET", "/api/v1/platform/clock-health", "configuration", "view" },
        { "GET", "/api/v1/platform/clock-health/checks/{}", "configuration", "view" },
        { "POST", "/api/v1/platform/clock-health/check", "configuration", "administer" },
        { "PUT", "/api/v1/platform/clock-health/settings", "configuration", "administer" },
        { "GET", "/api/v1/packs/{}/switch-blockers", "configuration", "view" },
        { "GET", "/api/v1/hold-status", "assets", "view" },
        { "GET", "/api/v1/assets/{}/hold-status", "assets", "view" },
        { "GET", "/api/v1/locations/{}/hold-status", "assets", "view" },
        { "PUT", "/api/v1/hold-status/settings", "configuration", "administer" },
    };

    [Theory] // routes (R7Support T3 to T8): each exists once and names its area and verb (red until R7)
    [MemberData(nameof(NewRoutes))]
    public async Task R7_GivenNewRoute_WhenEnumerated_ThenRequiresAreaAndVerb(string method, string route, string area, string verb)
    {
        var hit = Hits(await EndpointsAsync(), method, route);
        Assert.True(hit.Count == 1, $"{method} {route}: exactly one endpoint, found {hit.Count}");
        var p = hit[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(p is not null, $"{method} {route}: carries .Requires(area, verb)");
        Assert.Equal((area, verb), (p!.Area, p.Action));
    }

    [Fact] // PEN-50 (spec 5): GET /about/releases exists once and is .SignedIn()
    public async Task PEN50_GivenReleasesRoute_WhenEnumerated_ThenSignedIn()
    {
        var hit = Hits(await EndpointsAsync(), "GET", "/api/v1/about/releases");
        Assert.True(hit.Count == 1, $"GET /about/releases: exactly one endpoint, found {hit.Count}");
        Assert.True(hit[0].Metadata.GetMetadata<RequireSignedInAttribute>() is not null || hit[0].Metadata.GetMetadata<RequirePermissionAttribute>() is not null, "signed in");
    }

    public static TheoryData<string> R6CreateRoutes() =>
    [
        "/api/v1/assets/{}/couplings", "/api/v1/checklists/limit-sets", "/api/v1/inventory/part-checks", "/api/v1/records/{}/{}/timed-plans",
        "/api/v1/records/{}/{}/timed-plans/{}/entries", "/api/v1/records/{}/{}/timed-plans/{}/entries/addendum",
    ];

    [Theory] // R7 FIRST ITEM (orchestrator ruling): each R6 create route carries the RequiresOperationId metadata (red until the fix)
    [MemberData(nameof(R6CreateRoutes))]
    public async Task R7OPID_GivenR6CreateRoute_WhenEnumerated_ThenRequiresOperationId(string route)
    {
        var hit = Hits(await EndpointsAsync(), "POST", route);
        Assert.True(hit.Count == 1, $"POST {route}: exactly one endpoint, found {hit.Count}");
        Assert.True(hit[0].Metadata.Any(m => m.GetType().Name == "RequiresOperationIdAttribute"), $"POST {route} carries .RequiresOperationId()");
    }

    [Fact] // R7 FIRST ITEM control (green guard): an R5 create already on the pattern (POST /holds) carries the metadata, so the scan can pass
    public async Task R7OPID_Control_GivenR5HoldsRoute_WhenEnumerated_ThenMetadataFound()
    {
        var hit = Hits(await EndpointsAsync(), "POST", "/api/v1/holds");
        Assert.Single(hit);
        Assert.Contains(hit[0].Metadata, m => m.GetType().Name == "RequiresOperationIdAttribute");
    }

    // ============================================================================ V5: AM docs

    private static string RowOf(string file, string id) =>
        Doc("docs", "requirements", "modules", file).Split('\n').FirstOrDefault(l => l.StartsWith($"| {id} |", StringComparison.Ordinal)) ?? string.Empty;

    private static string Log => Doc("docs", "requirements", "run9-amendment-log.md");

    private const string Plt12Before = "**Pack switches** per organization or site: Safety, Food, Regulated records, Fleet, HVAC and refrigerant, Healthcare (D9, WOM-52)";
    private const string Rpt17Before = "**Audit packet**: one action bundles an asset, vehicle, permit or work order with its history, audit trail, certificates and attachments in readable and electronic form";

    [Fact] // AM-09-AC2: the PLT-12 row (Module H) and entries/PLT-12.md contain "pending signatures", "open holds" and "PEN-52"; the entry stays Closed with a "Run 9 amendment (AM-09)" section; one dated AM-09 log row (red until written)
    public void AM09_AC2_GivenDocs_WhenRead_ThenBlockWordingApplied()
    {
        var entry = Doc("docs", "requirements", "entries", "PLT-12.md");
        var f = Run9RoundR5Tests.AmFindings(RowOf("cmms-business-requirements-H-platform.md", "PLT-12"), entry, Log, "AM-09",
            ["pending signatures", "open holds", "PEN-52", "open permits", "never deletes or hides retained records"], ["pending signatures", "open holds", "PEN-52", "## Run 9 amendment (AM-09)"],
            Plt12Before);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // AM-23-AC2: the RPT-17 row (Module G) and entries/RPT-17.md contain "cover sheet", "pack-defined list of required items" and "PEN-48"; the entry keeps "complete packet for one record in under one minute", stays Closed, gains the "Run 9 amendment (AM-23)" section; one dated AM-23 log row (red until written)
    public void AM23_AC2_GivenDocs_WhenRead_ThenCoverWordingAppliedAndTimeLimitKept()
    {
        var entry = Doc("docs", "requirements", "entries", "RPT-17.md");
        var f = Run9RoundR5Tests.AmFindings(RowOf("cmms-business-requirements-G-reporting-and-kpis.md", "RPT-17"), entry, Log, "AM-23",
            ["cover sheet", "pack-defined list of required items", "PEN-48", "no compliance claim"], ["cover sheet", "pack-defined list of required items", "PEN-48", "## Run 9 amendment (AM-23)"],
            Rpt17Before);
        if (!entry.Contains("complete packet for one record in under one minute", StringComparison.OrdinalIgnoreCase)) f.Add("RPT-17.md lost the one-minute acceptance");
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    private const string IndexOldRow = "| F. Optional packs | **Not drafted yet.** Candidates are in `Regulations\\analysis\\` | L1 to L7; SAF-01 to 10; FDA-01 to 10; FLT-01 to 07; REF-01 to 10; HCF-01 to 05 | 49 candidates | (after Phase 1a starts) | DF (later) |";

    public static List<string> IndexFindings(string index)
    {
        var f = new List<string>();
        var row = index.Split('\n').FirstOrDefault(l => l.StartsWith("| F. Optional packs |", StringComparison.Ordinal)) ?? string.Empty;
        foreach (var m in new[] { "L1 to L7 (the lockout candidates, now SAF- in the Safety pack)", "P1 to P6 and FDA-01 to FDA-06 (the regulated electronic records candidates, now REC- in the Regulated records pack, F3)", "REF-01 to 10 (now the pack rows listed in F5)" })
        {
            if (!row.Contains(m, StringComparison.Ordinal)) f.Add($"the Module F row lacks \"{m}\"");
        }

        if (!index.Contains("The old label L1 to L7 in the earlier index row for Module F was wrong.", StringComparison.Ordinal)) f.Add("the crosswalk note is missing");
        return f;
    }

    [Fact] // AM-25-AC1: the repo index Module F row names L1 to L7 as the lockout candidates, P1 to P6 and FDA-01 to FDA-06 as the regulated records candidates and REF-01 to REF-10 as the F5 pack rows; the crosswalk note exists; one dated AM-25 log row (red until written)
    public void AM25_AC1_GivenIndex_WhenRead_ThenCorrectedLabels()
    {
        var f = IndexFindings(Doc("docs", "requirements", "cmms-requirements-index.md"));
        var row = Log.Split('\n').FirstOrDefault(l => l.StartsWith("| AM-25 |", StringComparison.Ordinal));
        if (row is null || !Regex.IsMatch(row, @"\d{4}-\d{2}-\d{2}")) f.Add("no dated AM-25 row in the amendment log");
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // AM-09 / AM-23 / AM-25 negative controls: the old PLT-12 row, the old RPT-17 row and the old index line 20 each fail their scans
    public void R7_AmControls_GivenOldTexts_WhenScanned_ThenFindings()
    {
        Assert.Contains("module row lacks \"pending signatures\"", Run9RoundR5Tests.AmFindings($"| PLT-12 | {Plt12Before} | Must (1a) |", "status: Closed", "| AM-09 | 2026-11-15 |", "AM-09",
            ["pending signatures"], [], Plt12Before));
        Assert.Contains("module row lacks \"cover sheet\"", Run9RoundR5Tests.AmFindings($"| RPT-17 | {Rpt17Before} | Should |", "status: Closed", "| AM-23 | 2026-11-15 |", "AM-23",
            ["cover sheet"], [], Rpt17Before));
        Assert.NotEmpty(IndexFindings(IndexOldRow));
    }

    private static string KbFile(string name) =>
        KbPath(name);

    private static string KbPath(string name)
    {
        var root = Environment.GetEnvironmentVariable("WW_KB_ROOT");
        var path = string.IsNullOrEmpty(root) ? string.Empty : Path.Combine(root, "Business_Requirements", name);
        if (!File.Exists(path)) Assert.Skip("The private requirements source is not available; set WW_KB_ROOT to run this check.");
        return path;
    }

    public static List<string> MissingIds(IEnumerable<string> ids, string text) =>
        [.. ids.Where(id => !Regex.IsMatch(text, $@"(?<![A-Za-z0-9-]){Regex.Escape(id)}(?![0-9])"))];

    [Fact] // AM-25-AC2 (green guard of the sources, with the REF-99 negative control): L1, L7, P1, P6, FDA-01, FDA-06, REF-01 and REF-10 are found in the pack files F1, F2, F3 and F5; a fake REF-99 is reported missing
    public void AM25_AC2_GivenPackFiles_WhenIdsLookedUp_ThenAllFoundAndFakeMissing()
    {
        var text = string.Join("\n", new[] { "F1-safety-pack", "F2-food-pack", "F3-regulated-records-pack", "F5-hvac-refrigerant-pack" }
            .Select(n => File.ReadAllText(KbFile($"cmms-business-requirements-{n}.md"))));
        Assert.Empty(MissingIds(["L1", "L7", "P1", "P6", "FDA-01", "FDA-06", "REF-01", "REF-10"], text));
        Assert.Equal(["REF-99"], MissingIds(["REF-01", "REF-99"], text));
    }
}
