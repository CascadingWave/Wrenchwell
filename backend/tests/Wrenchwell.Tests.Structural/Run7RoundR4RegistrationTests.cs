using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 round R4, REL-R7-3 (qa15): every table of the live migrated test database is accounted for, either by a retention
/// record type in system-seed.json (record_types, key "table"; a follower is a record type with "follows") or by a row of the
/// written exemption list docs/audit/table-registration.md (one of five reason classes). The table list comes from
/// pg_class / pg_namespace of the migrated test database (relkind r and p; partitions counted once under their parent), not
/// from a hand list. The database is WW_Db__Name + "_test" (as the integration suite); it is bootstrapped and migrated with
/// the idempotent migration-applying path, never dropped here. Every check is one pure function with a negative control.
/// </summary>
public sealed class Run7RoundR4RegistrationTests(ITestOutputHelper output)
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SeedPath => Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Data", "Seed", "system-seed.json");

    private static string ExemptionPath => Path.Combine(RepoRoot, "docs", "audit", "table-registration.md");

    private static string CatalogPath => Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md");

    private static readonly string[] Schemas = ["app", "platform", "audit", "rules", "reporting"];

    public static readonly string[] ReasonClasses =
        ["reference data", "derived or cache", "append-only ledger kept forever", "join row of a registered parent", "operational scratch"];

    public sealed record RecordType(string Code, string Table, string? Follows);

    public sealed record Exemption(string Table, string ReasonClass, string Reason, int Line);

    public sealed record AuditExemption(string Table, string Reason, int Line);

    // ============================================================================ database (live schema)

    private static readonly Lazy<Task<DatabaseOptions>> Migrated = new(async () =>
    {
        var db = TestDb();
        await DatabaseSetup.BootstrapAsync(db, createDatabase: true);
        await DatabaseSetup.MigrateAsync(db);
        await DatabaseSetup.EnsureAuditPartitionsAsync(db, 3);
        return db;
    });

    private static string Env(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v.Trim() : throw new InvalidOperationException($"{name} is not set. Source the run's env first.");

    /// <summary>The run-scoped test database (WW_Db__Name + "_test"), the same name rule as the integration suite.</summary>
    private static DatabaseOptions TestDb()
    {
        var run = Env("WW_Db__Name");
        var name = run.EndsWith("_test", StringComparison.Ordinal) ? run : run + "_test";
        if (name.Length > 63 || !name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))
        {
            throw new InvalidOperationException("The test database name must be lower-case letters, digits and underscores, at most 63 characters.");
        }

        return new DatabaseOptions
        {
            Host = Environment.GetEnvironmentVariable("WW_Db__Host") ?? "127.0.0.1",
            Port = int.TryParse(Environment.GetEnvironmentVariable("WW_Db__Port"), out var p) ? p : 5432,
            Name = name,
            OwnerPasswordFile = Env("WW_Db__OwnerPasswordFile"),
            AppPasswordFile = Env("WW_Db__AppPasswordFile"),
            OperatorPasswordFile = Env("WW_Db__OperatorPasswordFile"),
            SuperPasswordFile = Env("WW_Db__SuperPasswordFile"),
        };
    }

    private static async Task<NpgsqlConnection> OwnerAsync()
    {
        var db = await Migrated.Value;
        var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.OwnerConnectionString("wrenchwell-structural-r4")) { Pooling = false }.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private const string TableSql = """
        SELECT n.nspname || '.' || c.relname
        FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p') AND NOT c.relispartition AND n.nspname = ANY(@s)
        ORDER BY 1
        """;

    private static async Task<List<string>> TablesAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, IEnumerable<string> schemas)
    {
        await using var cmd = new NpgsqlCommand(TableSql, conn, tx);
        cmd.Parameters.AddWithValue("s", schemas.ToArray());
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<string>();
        while (await r.ReadAsync()) list.Add(r.GetString(0));
        return list;
    }

    private static async Task<List<string>> LiveTablesAsync()
    {
        await using var conn = await OwnerAsync();
        return await TablesAsync(conn, null, Schemas);
    }

    // ============================================================================ sources (seed, exemption list, catalog)

    public static List<RecordType> SeedRecordTypes()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(SeedPath));
        return [.. doc.RootElement.GetProperty("record_types").EnumerateArray().Select(e => new RecordType(
            e.GetProperty("code").GetString()!,
            e.GetProperty("table").GetString()!,
            e.TryGetProperty("follows", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null))];
    }

    private static readonly Regex TableName = new(@"^[a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*$", RegexOptions.CultureInvariant);

    /// <summary>The table rows of one "## heading" section of a markdown file: (line number, cells without backticks).</summary>
    public static List<(int Line, string[] Cells)> SectionRows(string[] lines, string heading)
    {
        var rows = new List<(int, string[])>();
        var inSection = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.StartsWith("## ", StringComparison.Ordinal))
            {
                inSection = l.Trim().Equals("## " + heading, StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inSection || !l.TrimStart().StartsWith('|')) continue;
            var cells = l.Trim().Trim('|').Split('|').Select(c => c.Trim().Replace("`", string.Empty, StringComparison.Ordinal)).ToArray();
            if (cells.Length == 0 || !TableName.IsMatch(cells[0])) continue; // header and separator rows
            rows.Add((i + 1, cells));
        }

        return rows;
    }

    public static List<Exemption> Exemptions(string[] lines) =>
        [.. SectionRows(lines, "Table exemptions").Select(r => new Exemption(r.Cells[0], r.Cells.ElementAtOrDefault(1) ?? string.Empty, r.Cells.ElementAtOrDefault(2) ?? string.Empty, r.Line))];

    public static List<AuditExemption> AuditExemptions(string[] lines) =>
        [.. SectionRows(lines, "Audit coverage exemptions").Select(r => new AuditExemption(r.Cells[0], r.Cells.ElementAtOrDefault(1) ?? string.Empty, r.Line))];

    private static string[] ExemptionLines() => File.Exists(ExemptionPath) ? File.ReadAllLines(ExemptionPath) : [];

    // ============================================================================ the registration check (AC1, AC2, AC3)

    /// <summary>
    /// Every problem of the registration of <paramref name="liveTables"/>: a table with neither a record type nor an exemption,
    /// a table with both, an exemption or record type naming a missing table (dangling), a bad reason class or an empty reason,
    /// a duplicate exemption, a follower naming an unknown parent code.
    /// </summary>
    public static List<string> RegistrationProblems(IReadOnlyCollection<string> liveTables, IReadOnlyList<RecordType> recordTypes, IReadOnlyList<Exemption> exemptions)
    {
        var problems = new List<string>();
        var live = liveTables.ToHashSet(StringComparer.Ordinal);
        var byTable = recordTypes.GroupBy(r => r.Table, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var codes = recordTypes.Select(r => r.Code).ToHashSet(StringComparer.Ordinal);
        var exempt = new Dictionary<string, Exemption>(StringComparer.Ordinal);

        foreach (var e in exemptions)
        {
            if (!exempt.TryAdd(e.Table, e)) problems.Add($"duplicate exemption: {e.Table} (line {e.Line}) is listed more than once");
            if (!ReasonClasses.Contains(e.ReasonClass, StringComparer.Ordinal))
                problems.Add($"bad reason class: {e.Table} (line {e.Line}) has '{e.ReasonClass}', expected one of: {string.Join(", ", ReasonClasses)}");
            if (e.Reason.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 3) problems.Add($"no written reason: {e.Table} (line {e.Line})");
            if (!live.Contains(e.Table)) problems.Add($"dangling exemption: {e.Table} (line {e.Line}) names a table that does not exist");
        }

        foreach (var r in recordTypes)
        {
            if (!live.Contains(r.Table)) problems.Add($"dangling record type: '{r.Code}' names {r.Table}, which does not exist");
            if (r.Follows is not null && !codes.Contains(r.Follows)) problems.Add($"follower '{r.Code}' ({r.Table}) follows unknown record type '{r.Follows}'");
        }

        foreach (var t in liveTables.Order(StringComparer.Ordinal))
        {
            var registered = byTable.TryGetValue(t, out var rts);
            var exempted = exempt.ContainsKey(t);
            if (!registered && !exempted) problems.Add($"unregistered table: {t} has no record type in system-seed.json and no row in docs/audit/table-registration.md");
            if (registered && exempted) problems.Add($"double registration: {t} has record type '{rts![0].Code}' and an exemption row (line {exempt[t].Line}); keep one");
        }

        return problems;
    }

    [Fact] // REL-R7-3-AC1 negative control: a fixture table in a scratch schema (own transaction, rolled back) is reported by name
    public async Task REL_R7_3_AC1_GivenFixtureTableInScratchSchema_WhenChecked_ThenReportedByName()
    {
        var schema = "qa_r4_scratch_" + Guid.NewGuid().ToString("N")[..12];
        await using var conn = await OwnerAsync();
        await using var tx = await conn.BeginTransactionAsync();
        try
        {
            await using (var cmd = new NpgsqlCommand($"CREATE SCHEMA {schema}; CREATE TABLE {schema}.fixture_unregistered (id integer PRIMARY KEY)", conn, tx))
            {
                await cmd.ExecuteNonQueryAsync();
            }

            var tables = await TablesAsync(conn, tx, [.. Schemas, schema]);
            Assert.Contains($"{schema}.fixture_unregistered", tables);
            var problems = RegistrationProblems(tables, SeedRecordTypes(), Exemptions(ExemptionLines()));
            Assert.Contains(problems, p => p.StartsWith("unregistered table: " + schema + ".fixture_unregistered ", StringComparison.Ordinal));
        }
        finally
        {
            await tx.RollbackAsync();
        }

        // the rollback removed the fixture: the real schema list does not see it
        Assert.DoesNotContain(await LiveTablesAsync(), t => t.StartsWith(schema + ".", StringComparison.Ordinal));
    }

    [Fact] // REL-R7-3-AC1/AC2: every live table has a record type or a written exemption; the counts add up to the schema's table count
    public async Task REL_R7_3_AC2_GivenLiveSchema_WhenEveryTableChecked_ThenRegisteredOrExempt()
    {
        var tables = await LiveTablesAsync();
        var recordTypes = SeedRecordTypes();
        var exemptions = Exemptions(ExemptionLines());
        var registered = tables.Count(t => recordTypes.Any(r => r.Table == t));
        var exempt = tables.Count(t => exemptions.Any(e => e.Table == t));
        var followers = tables.Count(t => recordTypes.Any(r => r.Table == t && r.Follows is not null));
        var problems = RegistrationProblems(tables, recordTypes, exemptions).Where(p => !p.StartsWith("dangling", StringComparison.Ordinal)).ToList();

        output.WriteLine($"REL-R7-3 tables={tables.Count} (schemas {string.Join(", ", Schemas)}; partitions counted under their parent)");
        output.WriteLine($"REL-R7-3 registered={registered} (of which followers={followers}) exempt={exempt} unaccounted={tables.Count(t => !recordTypes.Any(r => r.Table == t) && !exemptions.Any(e => e.Table == t))}");
        foreach (var c in ReasonClasses) output.WriteLine($"REL-R7-3 exempt as '{c}': {exemptions.Count(e => e.ReasonClass == c && tables.Contains(e.Table))}");
        foreach (var p in problems) output.WriteLine("REL-R7-3 " + p);

        Assert.True(File.Exists(ExemptionPath), "docs/audit/table-registration.md (the exemption list) is committed");
        Assert.True(tables.Count > 200, $"the live schema lists {tables.Count} tables; expected the migrated schema (over 200)");
        Assert.True(problems.Count == 0, $"{problems.Count} registration problem(s):\n" + string.Join("\n", problems));
        Assert.Equal(tables.Count, registered + exempt);
    }

    [Fact] // REL-R7-3-AC3: no exemption row or record type names a missing table (plus the control: fixture dangling entries are reported)
    public async Task REL_R7_3_AC3_GivenRegistrations_WhenCompared_ThenNoDanglingEntry()
    {
        var tables = await LiveTablesAsync();
        var recordTypes = SeedRecordTypes();
        var exemptions = Exemptions(ExemptionLines());

        // control: an exemption naming a dropped table, and a record type naming a missing table, are each reported naming the entry
        var fixture = RegistrationProblems(tables,
            [.. recordTypes, new RecordType("qa_r4_missing", "app.qa_r4_no_such_table", null)],
            [.. exemptions, new Exemption("app.qa_r4_dropped_table", "operational scratch", "fixture row for the negative control", 9999)]);
        Assert.Contains(fixture, p => p == "dangling exemption: app.qa_r4_dropped_table (line 9999) names a table that does not exist");
        Assert.Contains(fixture, p => p == "dangling record type: 'qa_r4_missing' names app.qa_r4_no_such_table, which does not exist");

        var dangling = RegistrationProblems(tables, recordTypes, exemptions)
            .Where(p => p.StartsWith("dangling", StringComparison.Ordinal) || p.StartsWith("follower", StringComparison.Ordinal)).ToList();
        foreach (var p in dangling) output.WriteLine("REL-R7-3 " + p);
        Assert.True(dangling.Count == 0, string.Join("\n", dangling));
    }

    // ============================================================================ audit coverage (AC4)

    /// <summary>
    /// Entity tokens of the catalog: every entity type named in an Entity column or an "(entity `x`)" heading, every event's
    /// middle segment, and every "module.entity" prefix of an event name.
    /// </summary>
    public static HashSet<string> CatalogTokens(string catalog)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(catalog, @"entity `([a-z_]+)`")) tokens.Add(m.Groups[1].Value);
        foreach (var line in catalog.Split('\n'))
        {
            if (!line.TrimStart().StartsWith("| `", StringComparison.Ordinal)) continue;
            foreach (var cell in line.Trim().Trim('|').Split('|').Skip(1))
            {
                var m = Regex.Match(cell.Trim(), @"^`([a-z_]+)`");
                if (m.Success) tokens.Add(m.Groups[1].Value);
            }
        }

        foreach (Match m in Regex.Matches(catalog, @"`([a-z_]+)\.([a-z_]+)\.([a-z_]+)`"))
        {
            tokens.Add(m.Groups[2].Value);
            tokens.Add(m.Groups[1].Value + "." + m.Groups[2].Value);
        }

        return tokens;
    }

    /// <summary>The entity-type to table mapping where the catalog's entity segment differs from the table and code names.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> EntityMap = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["app.work_request"] = ["requests.request"],
        // Developer R4 (disclosed edit): the code's entity types for these tables (found by docs helper dc2 in the AuditEntry calls)
        ["app.inspection_instance"] = ["inspection"],
        ["app.inspection_preuse_check"] = ["inspection"],
        ["app.person_availability"] = ["scheduling.availability"],
        ["app.automation_rule"] = ["automation.rule"],
        ["app.automation_run"] = ["automation.run"],
        ["app.reminder_log"] = ["scheduling.reminder"],
        ["app.purchase_order"] = ["purchasing.order"],
        ["app.po_receipt"] = ["purchasing.receipt"],
        ["app.requisition"] = ["purchasing.requisition"],
        ["app.vendor"] = ["purchasing.vendor"],
        ["app.part_price"] = ["purchasing.price"],
        ["app.part"] = ["inventory.part"],
        ["app.stock_transaction"] = ["inventory.stock"],
        ["app.stock_balance"] = ["inventory.stock"],
        ["app.stock_location"] = ["inventory.location"],
        ["app.stock_reservation"] = ["inventory.reservation"],
        ["app.stock_transfer"] = ["inventory.transfer"],
        ["app.count_sheet"] = ["inventory.count"],
        ["app.calibration_record"] = ["inventory.calibration"],
        ["app.unit_of_measure"] = ["inventory.unit"],
        ["app.reorder_heartbeat"] = ["inventory.reorder"],
        ["app.background_job_record"] = ["reporting.packet"],
        ["app.report_export_request"] = ["reporting.export"],
        ["app.report_delivery"] = ["reporting.delivery"],
        ["app.pm_instance"] = ["scheduling.pminstance"],
        ["app.schedule_freeze"] = ["scheduling.schedulefreeze"],
    };

    private static IEnumerable<string> Candidates(RecordType r)
    {
        var shortName = r.Table[(r.Table.IndexOf('.') + 1)..];
        yield return shortName;
        yield return shortName.Replace("_", string.Empty, StringComparison.Ordinal);
        yield return r.Code;
        yield return r.Code.Replace("_", string.Empty, StringComparison.Ordinal);
        if (EntityMap.TryGetValue(r.Table, out var mapped))
            foreach (var m in mapped) yield return m;
    }

    /// <summary>Business-record tables (those with a record type) not written by any catalog event and not exempted with a reason.</summary>
    public static List<string> AuditCoverageProblems(IReadOnlyList<RecordType> recordTypes, ISet<string> tokens, IReadOnlyList<AuditExemption> exemptions, out int covered, out int byParent)
    {
        var problems = new List<string>();
        var byCode = recordTypes.GroupBy(r => r.Code, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var tables = recordTypes.Select(r => r.Table).ToHashSet(StringComparer.Ordinal);
        var exempt = exemptions.ToDictionary(e => e.Table, StringComparer.Ordinal);
        foreach (var e in exemptions)
        {
            if (!tables.Contains(e.Table)) problems.Add($"dangling audit exemption: {e.Table} (line {e.Line}) is not a table with a record type");
            if (e.Reason.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 3) problems.Add($"audit exemption without a written reason: {e.Table} (line {e.Line})");
        }

        bool Direct(RecordType r) => Candidates(r).Any(tokens.Contains);
        bool Covered(RecordType r, int depth) =>
            Direct(r) || exempt.ContainsKey(r.Table) || (depth < 5 && r.Follows is not null && byCode.TryGetValue(r.Follows, out var parent) && Covered(parent, depth + 1));

        covered = 0;
        byParent = 0;
        foreach (var r in recordTypes)
        {
            if (Direct(r) || exempt.ContainsKey(r.Table))
            {
                covered++;
                continue;
            }

            if (Covered(r, 0))
            {
                covered++;
                byParent++;
                continue;
            }

            problems.Add($"no audit event: {r.Table} (record type '{r.Code}'{(r.Follows is null ? string.Empty : $", follows '{r.Follows}'")}) is written by no event of docs/audit/event-catalog.md and has no audit coverage exemption");
        }

        return problems;
    }

    [Fact] // REL-R7-3-AC4: each business-record table is written by at least one catalog event, or an exemption row states why
    public void REL_R7_3_AC4_GivenEventCatalog_WhenBusinessTablesChecked_ThenEachWrittenByAnEventOrExempt()
    {
        var tokens = CatalogTokens(File.ReadAllText(CatalogPath));
        var recordTypes = SeedRecordTypes();
        var exemptions = AuditExemptions(ExemptionLines());

        // control: the token scan is real (work orders are covered) and a fixture table without events is reported
        Assert.Contains("work_order", tokens);
        Assert.Contains("purchasing.order", tokens);
        var control = AuditCoverageProblems([new RecordType("qa_r4_silent", "app.qa_r4_silent_table", null), new RecordType("work_order", "app.work_order", null)], tokens, [], out _, out _);
        Assert.Single(control);
        Assert.StartsWith("no audit event: app.qa_r4_silent_table ", control[0], StringComparison.Ordinal);

        var problems = AuditCoverageProblems(recordTypes, tokens, exemptions, out var covered, out var byParent);
        output.WriteLine($"REL-R7-3-AC4 business tables={recordTypes.Count} covered={covered} (by parent={byParent}, by exemption={exemptions.Count}) uncovered={recordTypes.Count - covered}");
        foreach (var p in problems) output.WriteLine("REL-R7-3-AC4 " + p);
        Assert.True(problems.Count == 0, $"{problems.Count} audit coverage problem(s):\n" + string.Join("\n", problems));
    }

    // ============================================================================ AC5 (new Run 7 table and column)

    [Fact] // REL-R7-3-AC5: app.report_export_request is registered as record type report_export (row kept); the file expires after 30 days; column_map needs no registration
    public async Task REL_R7_3_AC5_GivenRun7Tables_WhenChecked_ThenReportExportRegisteredAndColumnMapNeedsNone()
    {
        var recordTypes = SeedRecordTypes();
        var rt = Assert.Single(recordTypes, r => r.Table == "app.report_export_request");
        Assert.Equal("report_export", rt.Code);
        Assert.Null(rt.Follows);

        using var doc = JsonDocument.Parse(File.ReadAllText(SeedPath));
        var entry = doc.RootElement.GetProperty("record_types").EnumerateArray().Single(e => e.GetProperty("code").GetString() == "report_export");
        Assert.False(entry.GetProperty("purge").GetBoolean(), "the report export request row is kept (purge false); only the file expires");
        var days = doc.RootElement.GetProperty("rule_sets").EnumerateArray()
            .Where(s => s.GetProperty("name").GetString() == "reporting.export")
            .SelectMany(s => s.GetProperty("values").EnumerateArray())
            .Single(v => v.GetProperty("key").GetString() == "export_retention_days");
        Assert.Equal(30m, days.GetProperty("number").GetDecimal());

        var tables = await LiveTablesAsync();
        Assert.Contains("app.report_export_request", tables);
        await using var conn = await OwnerAsync();
        await using var cmd = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = to_regclass('app.import_batch') AND attname = 'column_map' AND attnum > 0 AND NOT attisdropped)", conn);
        Assert.True((bool)(await cmd.ExecuteScalarAsync())!, "app.import_batch.column_map exists (a column of a registered table needs no registration)");
        Assert.Contains(recordTypes, r => r.Table == "app.import_batch");
        Assert.DoesNotContain(Exemptions(ExemptionLines()), e => e.Table == "app.report_export_request");
    }
}
