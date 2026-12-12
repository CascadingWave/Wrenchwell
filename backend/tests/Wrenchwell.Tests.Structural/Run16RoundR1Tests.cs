using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 16 round R1 (INV-14, 14a, 14b, 14c: FIFO costing as an organization setting; Functional Spec R1 sections 3, 4.7, 5, 6, 10, 11; ruling
/// F1801) structural checks, red first (QA). Missing files make a test FAIL with a message. Every scanner has a planted control. QA seams:
/// T1. Tables: each of app.costing_cutover, app.part_cost_layer, app.part_cost_layer_consumption is created by exactly one migration with a
///     composite primary key (org_id, id), FORCE ROW LEVEL SECURITY and no DELETE grant to ww_app; part_cost_layer carries tg_bump_row_version
///     (the only mutable one) and its rules trigger; costing_cutover is unique per (org_id, draft_rule_set_id); app.part_valuation is a
///     security_invoker view. app.part_cost gains fifo_cutover_id, next_layer_seq, uncovered_qty, last_layer_unit_cost_usd and NO layer_open_*
///     counter (F1801); app.stock_transaction gains costing_method.
/// T2. Registration: Migrations.cs classes and migrations.lock.json lines for M284 to M288; a SchemaCatalogExtras row (org_id, FORCE RLS) per
///     table; a system-seed record type per table (purge false; layers and consumptions follow part by part_id).
/// T3. No rewrite path (INV-14b-AC3, spec 4.7): outside StockLedger.cs and FifoCosting.cs no C# of backend/src sets UnitCostUsd of a
///     PartCostLayer, PartCostLayerConsumption or StockTransaction (object initializer, a member assignment on a variable of those types, or
///     ExecuteUpdate SetProperty), and no raw SQL updates unit_cost_usd of their tables anywhere.
/// T4. Event: "inventory.costing.cutover" is a const of InventoryEvents (three segments; in its All list when the class has one) and a
///     backticked row of docs/audit/event-catalog.md.
/// T5. Routes: GET /inventory/costing/cutovers and GET /inventory/parts/{id}/cost-layers are mapped and carry .Requires.
/// </summary>
public sealed class Run16RoundR1Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] Excluded = ["bin", "obj", "Generated", "Migrations"];

    private static readonly string[] NewTables = ["costing_cutover", "part_cost_layer", "part_cost_layer_consumption"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string StripSql(string sql) => Regex.Replace(sql.Replace("\r\n", "\n", StringComparison.Ordinal), @"--[^\n]*", string.Empty);

    private static List<(string Name, string Text)> Migrations() =>
        [.. Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M*.sql").Select(f => (Path.GetFileName(f), StripSql(File.ReadAllText(f))))];

    private static List<(string File, string Text)> CsFiles() =>
        [.. Directory.EnumerateFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)))
            .Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f)))];

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    // ============================================================================ T1 tables

    private static string CreatingMigration(string table)
    {
        var m = Migrations().Where(f => Regex.IsMatch(f.Text, $@"CREATE TABLE app\.{table}\s*\(")).ToList();
        Assert.True(m.Count == 1, $"exactly one migration creates app.{table} (found {m.Count}: {string.Join(", ", m.Select(x => x.Name))})");
        return m[0].Text;
    }

    public static TheoryData<string> Tables() => new() { "costing_cutover", "part_cost_layer", "part_cost_layer_consumption" };

    [Theory] // spec 3.1, 3.3, 3.4 / T1: composite key (org_id, id), FORCE RLS with the tenant policy, no DELETE grant to ww_app, the delete and truncate refusals
    [MemberData(nameof(Tables))]
    public void INV14_GivenNewTable_WhenMigrationRead_ThenCompositeKeyForceRlsNoDelete(string table)
    {
        var t = CreatingMigration(table);
        Assert.Matches($@"(?i)ALTER TABLE app\.{table} ADD CONSTRAINT \w+ PRIMARY KEY \(\s*org_id\s*,\s*id\s*\)", t);
        Assert.Matches($@"(?i)ALTER TABLE app\.{table}\s+FORCE ROW LEVEL SECURITY", t);
        Assert.Matches($@"(?i)CREATE POLICY ww_tenant_isolation ON app\.{table}\b", t);
        Assert.DoesNotMatch($@"(?i)GRANT[^;]*\bDELETE\b[^;]*ON\s+(TABLE\s+)?app\.{table}\b", t);
        Assert.Matches($@"(?i)GRANT\s+SELECT\s*,\s*INSERT\b[^;]*ON\s+(TABLE\s+)?app\.{table}\s+TO\s+ww_app", t);
        Assert.Matches($@"(?i)CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app\.{table}\b", t);
        Assert.Matches($@"(?i)CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app\.{table}\b", t);
    }

    [Fact] // spec 3.3 / T1: the only mutable new table (part_cost_layer) has the row-version trigger and the rules trigger refusing other column changes (WW001); the append-only ones refuse UPDATE and grant none
    public void INV14a_GivenLayerTables_WhenMigrationRead_ThenRowVersionAndAppendOnly()
    {
        var layer = CreatingMigration("part_cost_layer");
        Assert.Matches(@"(?i)CREATE TRIGGER tg_bump_row_version BEFORE UPDATE ON app\.part_cost_layer\b", layer);
        Assert.Matches(@"(?i)row_version integer", layer);
        Assert.Contains("WW001", layer, StringComparison.Ordinal);
        Assert.Matches(@"(?i)BEFORE UPDATE ON app\.part_cost_layer FOR EACH ROW EXECUTE FUNCTION app\.tg_part_cost_layer_\w+", layer);
        foreach (var table in new[] { "costing_cutover", "part_cost_layer_consumption" })
        {
            var t = CreatingMigration(table);
            Assert.DoesNotMatch($@"(?i)GRANT[^;]*\bUPDATE\b[^;]*ON\s+(TABLE\s+)?app\.{table}\b", t);
            Assert.Matches($@"(?i)CREATE TRIGGER tg_reject_update BEFORE UPDATE ON app\.{table}\b", t);
        }
    }

    [Fact] // spec 9.4 / T1: one cut-over per approved draft (unique org_id, draft_rule_set_id) and the method change check
    public void INV14_GivenCutoverTable_WhenRead_ThenUniquePerDraft()
    {
        var t = CreatingMigration("costing_cutover");
        Assert.Matches(@"(?i)UNIQUE\s*\(\s*org_id\s*,\s*draft_rule_set_id\s*\)", t);
        Assert.Matches(@"(?i)CHECK\s*\(\s*method\s*<>\s*previous_method\s*\)", t);
    }

    [Fact] // spec 3.2, 3.5, 3.6 / F1801: part_cost gains the four FIFO columns and NO layer_open_* counter; stock_transaction gains costing_method; part_valuation is a security_invoker view granted to ww_app
    public void INV14_GivenAlteredTablesAndView_WhenMigrationsRead_ThenColumnsAndSecurityInvokerView()
    {
        var all = string.Join("\n", Migrations().Where(m => string.CompareOrdinal(m.Name, "M284") >= 0).Select(m => m.Text));
        foreach (var col in new[] { "fifo_cutover_id", "next_layer_seq", "uncovered_qty", "last_layer_unit_cost_usd" })
            Assert.Matches($@"(?is)ALTER TABLE app\.part_cost\b[^;]*ADD COLUMN\s+(IF NOT EXISTS\s+)?{col}\b", all);
        Assert.DoesNotMatch(@"(?i)\blayer_open_(qty|value_usd)\b|\blayer_unpriced_qty\b", all);
        Assert.Matches(@"(?is)ALTER TABLE app\.stock_transaction\b[^;]*ADD COLUMN\s+(IF NOT EXISTS\s+)?costing_method\b", all);
        Assert.Matches(@"(?is)CREATE (OR REPLACE )?VIEW app\.part_valuation\s+WITH\s*\(\s*security_invoker\s*=\s*(true|on)\s*\)", all);
        Assert.Matches(@"(?i)GRANT SELECT ON (TABLE )?app\.part_valuation TO ww_app", all);
        Assert.DoesNotMatch(@"(?i)SECURITY DEFINER", string.Join("\n", Migrations().Where(m => Regex.IsMatch(m.Name, "^M28[4-9]_")).Select(m => m.Text)));
    }

    // ============================================================================ T2 registration

    public static TheoryData<string> R1Migrations() => new() { "M284", "M285", "M286", "M287", "M288" };

    [Theory] // spec 10 / T2: M284 to M288 are Migrations.cs classes (Group) and migrations.lock.json lines
    [MemberData(nameof(R1Migrations))]
    public void Migrations_GivenR1Group_WhenLockAndMigrationsRead_ThenRegistered(string group)
    {
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        Assert.Matches(new Regex($@"Group\s*=>\s*""{group}"""), migrations);
        Assert.Matches(new Regex($@"\[Migration\(""2026\d{{4}}000{group[1..]}_{group}_\w+""\)\]"), migrations);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject(), p => p.Name.StartsWith($"Wrenchwell.Data.Migrations.Sql.{group}_", StringComparison.Ordinal));
    }

    [Theory] // spec 3.7 / T2: each new table is a SchemaCatalogExtras row of its migration group (org_id, FORCE RLS) and a system-seed record type (purge false)
    [MemberData(nameof(Tables))]
    public void INV14_GivenNewTable_WhenCatalogAndSeedRead_ThenRegistered(string table)
    {
        var extras = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")) ?? string.Empty;
        Assert.Matches(new Regex($@"new\(\s*""app""\s*,\s*""{table}""\s*,\s*""M28[4-8]""\s*,\s*true\s*,\s*true"), extras);
        using var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var hit = seed.RootElement.GetProperty("record_types").EnumerateArray()
            .Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == $"app.{table}").ToList();
        Assert.True(hit.Count == 1, $"one system-seed record type on app.{table}, found {hit.Count}");
        Assert.Equal(table, hit[0].GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.False, hit[0].GetProperty("purge").ValueKind);
        if (table != "costing_cutover")
        {
            Assert.Equal("part", hit[0].GetProperty("follows").GetString());
            Assert.Equal("part_id", hit[0].GetProperty("follows_column").GetString());
        }
    }

    // ============================================================================ T3 no rewrite path of unit_cost_usd

    private static readonly string[] CostTypes = ["PartCostLayer", "PartCostLayerConsumption", "StockTransaction"];

    private static readonly string[] AllowedWriters = ["StockLedger.cs", "FifoCosting.cs"];

    /// <summary>The text between the first '{' at or after <paramref name="start"/> and its matching '}'.</summary>
    private static string Block(string text, int start)
    {
        var open = text.IndexOf('{', start);
        if (open < 0) return string.Empty;
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[open..(i + 1)];
        }

        return text[open..];
    }

    private static readonly Regex NewCostRow = new(@"\bnew\s+(PartCostLayerConsumption|PartCostLayer|StockTransaction)\s*(\(\s*\))?\s*\{", RegexOptions.Compiled);

    private static readonly Regex RawSqlUpdate = new(@"(?is)UPDATE\s+app\.(part_cost_layer_consumption|part_cost_layer|stock_transaction)\b[^;""]*?\bunit_cost_usd\s*=", RegexOptions.Compiled);

    /// <summary>T3 findings: "file: what" for every unit cost writer of the three types outside the allowed files (raw SQL anywhere).</summary>
    public static List<string> UnitCostWriterFindings(IEnumerable<(string File, string Text)> files)
    {
        var findings = new List<string>();
        foreach (var (file, raw) in files)
        {
            var text = StripComments(raw);
            var name = Path.GetFileName(file);
            if (RawSqlUpdate.IsMatch(text)) findings.Add($"{file}: raw SQL UPDATE of unit_cost_usd");
            if (AllowedWriters.Contains(name, StringComparer.Ordinal)) continue;
            foreach (Match m in NewCostRow.Matches(text))
                if (Regex.IsMatch(Block(text, m.Index), @"\bUnitCostUsd\s*=(?!=)")) findings.Add($"{file}: new {m.Groups[1].Value} {{ UnitCostUsd = ... }}");
            // variables of the three types: declared with the type, or bound from Set<T>() / FindAsync on Set<T>
            var vars = new HashSet<string>(StringComparer.Ordinal);
            foreach (var type in CostTypes)
            {
                foreach (Match d in Regex.Matches(text, $@"\b{type}\??\s+(\w+)\s*[=;,)]")) vars.Add(d.Groups[1].Value);
                foreach (Match d in Regex.Matches(text, $@"\bvar\s+(\w+)\s*=\s*(await\s+)?[^;]*?\bSet<{type}>\(\)[^;]*;")) vars.Add(d.Groups[1].Value);
                foreach (Match d in Regex.Matches(text, $@"\bforeach\s*\(\s*var\s+(\w+)\s+in\s+[^)]*\bSet<{type}>\(\)")) vars.Add(d.Groups[1].Value);
                if (Regex.IsMatch(text, $@"Set<{type}>\(\)[^;]*ExecuteUpdate(Async)?\([^;]*SetProperty\(\s*\w+\s*=>\s*\w+\.UnitCostUsd\b"))
                    findings.Add($"{file}: ExecuteUpdate SetProperty UnitCostUsd on {type}");
            }

            foreach (var v in vars)
                if (Regex.IsMatch(text, $@"\b{Regex.Escape(v)}\.UnitCostUsd\s*=(?!=)")) findings.Add($"{file}: {v}.UnitCostUsd = ...");
        }

        return findings;
    }

    [Fact] // INV-14b-AC3 / spec 4.7 / T3: no code outside StockLedger / FifoCosting sets the unit cost of a layer, a consumption or a ledger row; no raw SQL rewrites it
    public void INV14b_AC3_GivenSourceTree_WhenUnitCostWritersScanned_ThenOnlyLedgerCreation()
    {
        var files = CsFiles();
        Assert.Contains(files, f => f.File.EndsWith("StockLedger.cs", StringComparison.Ordinal)); // detector control: the ledger is scanned
        var findings = UnitCostWriterFindings(files);
        Assert.True(findings.Count == 0, "unit cost writers outside StockLedger/FifoCosting: " + string.Join("; ", findings));
    }

    [Fact] // T3 control: planted writers are found (initializer, tracked entity, ExecuteUpdate, raw SQL); the allowed files and other types' UnitCostUsd (work order line, transfer line) are not
    public void INV14b_AC3_Control_GivenPlantedWriters_WhenScanned_ThenFlagged()
    {
        Assert.Single(UnitCostWriterFindings([("Svc/A.cs", "var l = new PartCostLayer\n{\n Id = id, UnitCostUsd = 9m,\n};")]));
        Assert.Single(UnitCostWriterFindings([("Svc/B.cs", "var t = await db.Set<StockTransaction>().SingleAsync(x => x.Id == id, ct);\n t.UnitCostUsd = 1m;")]));
        Assert.Single(UnitCostWriterFindings([("Svc/C.cs", "foreach (var k in db.Set<PartCostLayerConsumption>().Where(x => true)) { k.UnitCostUsd = 0m; }")]));
        Assert.Single(UnitCostWriterFindings([("Svc/D.cs", "await db.Set<PartCostLayer>().Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.UnitCostUsd, 2m), ct);")]));
        Assert.Single(UnitCostWriterFindings([("Svc/E.cs", "await db.Database.ExecuteSqlRawAsync(\"UPDATE app.part_cost_layer SET unit_cost_usd = 3 WHERE id = {0}\", id);")]));
        Assert.Single(UnitCostWriterFindings([("Wrenchwell.Modules.Inventory/StockLedger.cs", "db.Database.ExecuteSqlRaw(\"UPDATE app.stock_transaction SET unit_cost_usd = 1\");")]));
        Assert.Empty(UnitCostWriterFindings([("Wrenchwell.Modules.Inventory/FifoCosting.cs", "var l = new PartCostLayer { UnitCostUsd = c };")]));
        Assert.Empty(UnitCostWriterFindings([("Work/W.cs", "line.UnitCostUsd = StockMath.RoundHalfAway(c, 2);")]));
        Assert.Empty(UnitCostWriterFindings([("Inv/T.cs", "l.UnitCostUsd = await db.Set<StockTransaction>().Where(x => x.Id == p).Select(x => x.UnitCostUsd).SingleAsync(ct);")]));
        Assert.Empty(UnitCostWriterFindings([("Inv/R.cs", "var cost = await db.Set<StockTransaction>().Where(t => t.Id == of).Select(t => t.UnitCostUsd).SingleOrDefaultAsync(ct);")]));
        Assert.Empty(UnitCostWriterFindings([("Inv/X.cs", "// t.UnitCostUsd = 1; on a StockTransaction t\n var n = 1;")]));
    }

    // ============================================================================ T4 event

    [Fact] // spec 6 / T4: inventory.costing.cutover is a const of InventoryEvents with three segments (in All when the class has one) and a catalog row
    public void INV14_GivenEventRegistry_WhenRead_ThenCutoverEventRegisteredAndCatalogued()
    {
        var type = typeof(Wrenchwell.Modules.Inventory.Contracts.InventoryEvents);
        var consts = type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Contains("inventory.costing.cutover", consts);
        Assert.Equal(3, "inventory.costing.cutover".Split('.').Length);
        Assert.All(consts, c => Assert.Equal(3, c.Split('.').Length));
        var all = type.GetField("All", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) ?? type.GetProperty("All", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        if (all is IEnumerable<string> list) Assert.Contains("inventory.costing.cutover", list);
        var later = type.GetField("Later", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as IEnumerable<string> ?? [];
        Assert.DoesNotContain("inventory.costing.cutover", later); // written by R1 code, not a later round
        var catalog = ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty;
        Assert.Contains("`inventory.costing.cutover`", catalog, StringComparison.Ordinal);
        var written = CsFiles().Any(f => !f.File.Contains("Contracts", StringComparison.Ordinal) && Regex.IsMatch(StripComments(f.Text), @"InventoryEvents\.CostingCutover\b"));
        Assert.True(written, "InventoryEvents.CostingCutover is written by product code (the approval)");
    }

    // ============================================================================ T5 routes

    private static readonly Regex CutoversRoute = new(@"Map(Get)\(\s*""/inventory/costing/cutovers""", RegexOptions.Compiled);
    private static readonly Regex LayersRoute = new(@"Map(Get)\(\s*""/inventory/parts/\{\w+(:guid)?\}/cost-layers""", RegexOptions.Compiled);

    /// <summary>The statement of a route mapping: from the match to the first ';' at nesting depth 0.</summary>
    private static string Statement(string text, int start)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is '(' or '{') depth++;
            else if (ch is ')' or '}') depth--;
            else if (ch == ';' && depth <= 0) return text[start..i];
        }

        return text[start..];
    }

    public static List<string> RouteFindings(string text, Regex route)
    {
        var hits = route.Matches(text).ToList();
        if (hits.Count == 0) return ["not mapped"];
        return [.. hits.Select(m => Statement(text, m.Index)).Where(s => !s.Contains(".Requires(", StringComparison.Ordinal)).Select(_ => "mapped without .Requires")];
    }

    [Fact] // spec 5 / T5: both new GET routes are mapped in the Api endpoints and carry .Requires (no .Public)
    public void INV14_GivenEndpoints_WhenScanned_ThenNewRoutesRequirePermission()
    {
        var api = string.Join("\n", Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Api"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).Select(f => StripComments(File.ReadAllText(f))));
        Assert.Equal([], RouteFindings(api, CutoversRoute));
        Assert.Equal([], RouteFindings(api, LayersRoute));
        Assert.DoesNotMatch(@"/inventory/(costing/cutovers|parts/\{\w+(:guid)?\}/cost-layers)""[^;]*\.Public\(", api);
    }

    [Fact] // T5 control: a planted mapping without .Requires is reported, one with it is not, an absent one is "not mapped"
    public void INV14_Control_GivenPlantedRoutes_WhenScanned_ThenReported()
    {
        Assert.Equal(["mapped without .Requires"], RouteFindings("""api.MapGet("/inventory/costing/cutovers", async (Svc s, CancellationToken ct) => Results.Ok(await s.ListAsync(ct)));""", CutoversRoute));
        Assert.Empty(RouteFindings("""api.MapGet("/inventory/parts/{id:guid}/cost-layers", async (Guid id, Svc s, CancellationToken ct) => Results.Ok(await s.GetAsync(id, ct))).Requires(Areas.Inventory, Actions.View);""", LayersRoute));
        Assert.Equal(["not mapped"], RouteFindings("api.MapGet(\"/inventory/settings\", h).Requires(a, b);", CutoversRoute));
    }
}
