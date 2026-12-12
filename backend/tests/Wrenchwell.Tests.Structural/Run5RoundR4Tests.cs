using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 5 round R4 structural checks (r4_design.md, binding; CO-R5-1, CO-R5-3 AC7 registry and consistency parts): written before the code,
/// so new code is reached through SQL text, source text, JSON and reflection BY NAME; this file compiles today and fails red until R4 exists.
/// 1. The R4 migrations (M064 and later): count_sheet, count_line, calibration_record, calibration_point FORCE RLS with ww_tenant_isolation,
///    REVOKE from PUBLIC, no DELETE grant, tg_reject_delete, PK leading with org_id, UUIDv7 id; the state CHECKs; the period-key unique; the
///    calibration seal trigger; the widened import_template / reminder_log / work_order source CHECKs; no floating point.
/// 2. Isolation classes: every Run 5 table is named by a Run 5 integration class with "Isolation" in its name that carries NC1_ and NC2_ controls.
/// 3. Verbs in all four places (Areas/AreaActions, system-seed.json, TenantProvisioning Definitions and AllAreas, UpgradeAreas).
/// 4. Audit registry: every InventoryEvents / PurchasingEvents name is written by product code, and Later holds only names the Run 5
///    decision register defers.
/// 5. No double or float declaration in the Inventory and Purchasing modules (casts for TimeSpan arithmetic are not declarations).
/// 6. Rule-governed literals: the count and calibration services carry [RuleGoverned] and no threshold literal (RuleGovernedLiteralTests.Scan).
/// 7. Endpoints: every endpoint carries an access marker; the R4 routes exist with Requires(area, verb); every mutating R4 route carries the
///    operation-id marker.
/// 8. Jobs: InventoryCountPlanJob and InventoryBalanceCheckJob exist; the balance check never writes a balance.
/// 9. Retention: system-seed.json record_types register every Run 5 table, purge only for stock_reservation (K239).
/// 10. SchemaCatalogExtras and the lock file carry the R4 tables and migrations.
/// </summary>
public sealed class Run5RoundR4Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string SeedPath => Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] R4Tables = ["count_sheet", "count_line", "calibration_record", "calibration_point"];

    public static TheoryData<string> Tables() => new(R4Tables);

    /// <summary>Every Run 5 table except the job heartbeat (reorder_heartbeat) and the derived balance (stock_balance) for the retention registry (K239).</summary>
    private static readonly string[] RetainedTables =
    [
        "unit_of_measure", "part", "part_supplier_number", "part_uom_conversion", "part_storeroom_setting", "part_cost", "stock_location", "stock_transaction",
        "stock_reservation", "part_alternate", "part_class_suitability", "part_attachment", "stock_transfer", "stock_transfer_line", "part_line_review",
        "vendor", "vendor_contact", "vendor_insurance_certificate", "part_vendor", "part_price", "requisition", "requisition_line", "requisition_decision",
        "purchase_order", "purchase_order_line", "purchase_order_revision", "purchase_order_send_record", "po_receipt", "po_receipt_line",
        "count_sheet", "count_line", "calibration_record", "calibration_point",
    ];

    // ------------------------------------------------------------------------------------------- helpers

    private static string StripSqlComments(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    private static string StripCsComments(string cs) => Regex.Replace(Regex.Replace(cs, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"//[^\n]*", string.Empty);

    private static int MigrationNo(string file) => int.Parse(Regex.Match(Path.GetFileName(file), @"^M(\d+)_").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The R4 migrations (M064 and later) as one text.</summary>
    private static string R4Sql
    {
        get
        {
            var files = Directory.Exists(SqlDir) ? Directory.GetFiles(SqlDir, "M*.sql").Where(f => Regex.IsMatch(Path.GetFileName(f), @"^M\d+_") && MigrationNo(f) >= 64).OrderBy(f => f, StringComparer.Ordinal).ToList() : [];
            Assert.True(files.Count >= 1, "an R4 migration (M064 or later) exists under Migrations/Sql");
            return string.Join("\n", files.Select(f => StripSqlComments(File.ReadAllText(f).Replace("\r\n", "\n", StringComparison.Ordinal))));
        }
    }

    /// <summary>Every Run 5 migration (M059 and later) as one text.</summary>
    private static string Run5Sql =>
        string.Join("\n", Directory.GetFiles(SqlDir, "M*.sql").Where(f => Regex.IsMatch(Path.GetFileName(f), @"^M\d+_") && MigrationNo(f) >= 59 && MigrationNo(f) <= 68) // Run 6 K292: the Run 5 range only (M059-M068); Run 6 tables have their own coverage test
            .Select(f => StripSqlComments(File.ReadAllText(f).Replace("\r\n", "\n", StringComparison.Ordinal))));

    private static string TableBlock(string sql, string table)
    {
        var m = Regex.Match(sql, @"CREATE TABLE app\." + table + @" \((.*?)\n\);", RegexOptions.Singleline);
        Assert.True(m.Success, $"an R4 migration creates app.{table}");
        return m.Groups[1].Value;
    }

    private static List<string> SourceFiles(string root) =>
        !Directory.Exists(root)
            ? []
            : Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase) || s.Equals("obj", StringComparison.OrdinalIgnoreCase))).ToList();

    private static Type? FindType(string name, params string[] assemblies)
    {
        _ = typeof(Program);
        foreach (var asm in assemblies)
        {
            try
            {
                var t = Assembly.Load(asm).GetTypes().FirstOrDefault(x => x.Name == name);
                if (t is not null) return t;
            }
            catch (FileNotFoundException)
            {
            }
            catch (ReflectionTypeLoadException)
            {
            }
        }

        return null;
    }

    private static (string Field, string Value)[] Consts(Type t) =>
        [.. t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
            .Select(f => (f.Name, (string)f.GetRawConstantValue()!))];

    // ============================================================================ 1. R4 SQL

    [Theory] // CO-1-AC8 / section 1: each R4 table ENABLE + FORCE RLS with the ww_tenant_isolation policy, REVOKE from PUBLIC
    [MemberData(nameof(Tables))]
    public void CO1_AC8_GivenR4Sql_WhenTableRead_ThenForceRlsAndTenantPolicy(string table)
    {
        var sql = R4Sql;
        _ = TableBlock(sql, table);
        Assert.Matches(@"ALTER TABLE app\." + table + @" ENABLE ROW LEVEL SECURITY;", sql);
        Assert.Matches(@"ALTER TABLE app\." + table + @" FORCE ROW LEVEL SECURITY;", sql);
        Assert.Matches(@"CREATE POLICY ww_tenant_isolation ON app\." + table + @" AS PERMISSIVE FOR ALL TO ww_app USING \(org_id = NULLIF\(current_setting\('app\.org_id', true\), ''\)::uuid\) WITH CHECK \(org_id = NULLIF\(current_setting\('app\.org_id', true\), ''\)::uuid\);", sql);
        Assert.Matches(@"REVOKE ALL ON app\." + table + @" FROM PUBLIC;", sql);
    }

    [Theory] // INV-01-AC7 / section 1: no DELETE, TRUNCATE or ALL grant on an R4 table; tg_reject_delete; PK leads with org_id; UUIDv7 id
    [MemberData(nameof(Tables))]
    public void Section1_GivenR4Sql_WhenGrantsAndKeysRead_ThenNoDeleteAndOrgLeadingKey(string table)
    {
        var sql = R4Sql;
        var grants = Regex.Matches(sql, @"GRANT ([A-Z, ]+) ON (?:TABLE )?app\." + table + @" TO ww_app;").Select(m => m.Groups[1].Value).ToList();
        Assert.True(grants.Count >= 1, $"app.{table} is granted to ww_app");
        Assert.All(grants, g => Assert.DoesNotMatch(@"\b(DELETE|TRUNCATE|ALL)\b", g));
        Assert.Matches(@"CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app\." + table + @"\b", sql);
        var block = TableBlock(sql, table);
        var inline = Regex.Match(block, @"PRIMARY KEY \(([^)]*)\)");
        var pk = inline.Success ? inline.Groups[1].Value : Regex.Match(sql, @"ALTER TABLE app\." + table + @" ADD CONSTRAINT \w+ PRIMARY KEY \(([^)]*)\)").Groups[1].Value;
        Assert.StartsWith("org_id,", pk.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Matches(@"(?m)^\s*id uuid CHECK \(uuid_extract_version\(id\) = 7\)", block);
    }

    [Fact] // INV-28 / K232: count_sheet states equal CN1-CN8, tiers A B C adhoc, one sheet per (storeroom, tier, period key); count_line keeps rounds and quantities in numeric(18,4)
    public void INV28_GivenR4Sql_WhenCountTablesRead_ThenStatesTiersAndPeriodUnique()
    {
        var sql = R4Sql;
        var sheet = TableBlock(sql, "count_sheet");
        Assert.Matches(@"'planned'\s*,\s*'in_progress'\s*,\s*'submitted'\s*,\s*'approved'\s*,\s*'rejected'\s*,\s*'posted'\s*,\s*'cancelled'", sheet);
        Assert.Matches(@"'A'\s*,\s*'B'\s*,\s*'C'\s*,\s*'adhoc'", sheet);
        Assert.Matches(@"UNIQUE \(\s*org_id,\s*storeroom_id,\s*tier,\s*period_key\s*\)", sql);
        var line = TableBlock(sql, "count_line");
        Assert.Matches(@"snapshot_quantity numeric\(18,\s?4\)", line);
        Assert.Matches(@"(?m)^\s*round smallint", line);
    }

    [Fact] // INV-30-AC3 / K227: calibration_record result pass|fail|adjusted and state draft|approved; a BEFORE UPDATE trigger seals approved records and their points (calibration_sealed)
    public void INV30_AC3_GivenR4Sql_WhenCalibrationRead_ThenResultStatesAndSealTriggers()
    {
        var sql = R4Sql;
        var rec = TableBlock(sql, "calibration_record");
        Assert.Matches(@"'pass'\s*,\s*'fail'\s*,\s*'adjusted'", rec);
        Assert.Matches(@"'draft'\s*,\s*'approved'", rec);
        Assert.Matches(@"CREATE TRIGGER \w+ BEFORE UPDATE[^;]*ON app\.calibration_record\b", sql);
        Assert.Matches(@"CREATE TRIGGER \w+ BEFORE (INSERT OR )?UPDATE[^;]*ON app\.calibration_point\b", sql);
        Assert.Contains("calibration_sealed", sql, StringComparison.Ordinal);
        Assert.Matches(@"as_found_value numeric\(18,\s?6\)", TableBlock(sql, "calibration_point"));
    }

    [Fact] // K233 / K236 / K229: the import target kinds gain parts, stock_levels, vendors; reminder item types gain stock_lot, calibration_record; work order sources gain calibration
    public void K233_GivenR4Sql_WhenWideningsRead_ThenNewKindsSourcesAndItemTypes()
    {
        var sql = R4Sql;
        string Check(string name)
        {
            var m = Regex.Match(sql, @"ADD CONSTRAINT " + name + @" CHECK \((.*?)\)\s*(NOT VALID)?;", RegexOptions.Singleline);
            Assert.True(m.Success, $"{name} is re-added in an R4 migration");
            return m.Groups[1].Value;
        }

        var kinds = Check("import_template_target_kind_check");
        Assert.All(new[] { "'parts'", "'stock_levels'", "'vendors'", "'assets'" }, k => Assert.Contains(k, kinds, StringComparison.Ordinal));
        var items = Check("reminder_log_item_type_check");
        Assert.All(new[] { "'stock_lot'", "'calibration_record'", "'vendor_insurance_certificate'" }, k => Assert.Contains(k, items, StringComparison.Ordinal));
        var sources = Check("work_order_source_check");
        Assert.All(new[] { "'calibration'", "'manual'", "'pm'" }, k => Assert.Contains(k, sources, StringComparison.Ordinal));
    }

    [Fact] // INV-01-AC6 / CO-1-AC5: the R4 migrations use no double precision, real or float type; detector control: numeric(18,4) is present
    public void INV01_AC6_GivenR4Sql_WhenScanned_ThenNoFloatingPointSqlType()
    {
        var sql = R4Sql;
        Assert.DoesNotMatch(new Regex(@"\b(double precision|real|float4|float8|float)\b", RegexOptions.IgnoreCase), Regex.Replace(sql, "'[^']*'", "''"));
        Assert.Matches(@"numeric\(18,\s?4\)", sql);
    }

    // ============================================================================ 2. isolation classes

    [Fact] // CO-1-AC8 / CO-3-AC7: every Run 5 table is named in a Run 5 isolation class ("Isolation" in the class name) that carries NC1_ and NC2_ negative controls
    public void CO1_AC8_GivenRun5Tables_WhenIsolationClassesScanned_ThenEveryTableCoveredWithControls()
    {
        var tables = Regex.Matches(Run5Sql, @"CREATE TABLE app\.([a-z_]+) \(").Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();
        Assert.True(tables.Count >= 30, $"the Run 5 tables were read ({tables.Count})");
        var dir = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Run5");
        var classes = Directory.GetFiles(dir, "*.cs").Select(File.ReadAllText)
            .Where(t => Regex.IsMatch(t, @"\bclass\s+\w*Isolation\w*\b") && t.Contains("NC1_", StringComparison.Ordinal) && t.Contains("NC2_", StringComparison.Ordinal)).ToList();
        Assert.True(classes.Count >= 4, $"the Run 5 isolation classes exist ({classes.Count})");

        var uncovered = tables.Where(t => !classes.Any(c => c.Contains('"' + t + '"', StringComparison.Ordinal))).ToList();
        Assert.True(uncovered.Count == 0, "Run 5 tables without an isolation class: " + string.Join(", ", uncovered));
    }

    // ============================================================================ 3. verbs in all four places

    private static readonly Dictionary<string, string[]> Verbs = new(StringComparer.Ordinal)
    {
        ["inventory"] = ["view", "create", "edit", "receive", "issue", "adjust", "transfer", "count", "override", "import", "export", "administer"],
        ["purchasing"] = ["view", "create", "edit", "approve", "order", "receive", "import", "export", "administer"],
    };

    [Fact] // CO-1-AC1: inventory and purchasing verbs in Areas / AreaActions, system-seed.json area_actions, TenantProvisioning Definitions + AllAreas, and UpgradeAreas
    public void CO1_AC1_GivenVerbs_WhenFourPlacesRead_ThenEveryVerbEverywhere()
    {
        var areas = FindType("Areas", "Wrenchwell.Modules.Access.Contracts");
        Assert.True(areas is not null, "Areas exists");
        var areaValues = Consts(areas!).Select(c => c.Value).ToList();
        Assert.Contains("inventory", areaValues);
        Assert.Contains("purchasing", areaValues);

        using var seed = JsonDocument.Parse(File.ReadAllText(SeedPath));
        var areaActions = seed.RootElement.GetProperty("area_actions");
        foreach (var (area, verbs) in Verbs)
        {
            var seeded = areaActions.GetProperty(area).EnumerateArray().Select(e => e.GetString()!).ToList();
            Assert.All(verbs, v => Assert.Contains(v, seeded));
        }

        var provisioning = StripCsComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Tenancy", "TenantProvisioning.cs")));
        var allAreas = Regex.Match(provisioning, @"AllAreas\(\)\s*=>(.*?);", RegexOptions.Singleline).Groups[1].Value;
        var upgrade = Regex.Match(provisioning, @"UpgradeAreas\s*=\s*\[(.*?)\];", RegexOptions.Singleline).Groups[1].Value;
        foreach (var a in new[] { "A.Inventory", "A.Purchasing" })
        {
            Assert.Contains(a, allAreas, StringComparison.Ordinal);
            Assert.Contains(a, upgrade, StringComparison.Ordinal);
            Assert.Matches(@"\(" + Regex.Escape(a) + @",\s*\[", provisioning);
        }
    }

    // ============================================================================ 4. audit registry

    private static List<(string Path, string Text)> ProductSources() =>
        SourceFiles(Src).Select(f => (Path: f, Text: File.ReadAllText(f))).ToList();

    [Theory] // CO-3-AC7 / A1: every InventoryEvents and PurchasingEvents name outside Later is written by product code (Events.Field) outside the constants class
    [InlineData("InventoryEvents", "Wrenchwell.Modules.Inventory.Contracts")]
    [InlineData("PurchasingEvents", "Wrenchwell.Modules.Purchasing.Contracts")]
    public void CO3_AC7_GivenEventClass_WhenSourceScanned_ThenEveryNameWritten(string cls, string assembly)
    {
        var t = FindType(cls, assembly);
        Assert.True(t is not null, $"{cls} exists");
        var later = (t!.GetField("Later", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as IEnumerable<string>)?.ToList() ?? [];
        var files = ProductSources().Where(f => !Regex.IsMatch(f.Text, @"\bclass\s+" + cls + @"\b")).ToList();

        var unused = Consts(t).Where(c => !later.Contains(c.Value) && !files.Any(f => Regex.IsMatch(f.Text, @"\b" + cls + @"\." + c.Field + @"\b"))).Select(c => c.Value).ToList();
        Assert.True(unused.Count == 0, $"{cls} names never written by product code: " + string.Join(", ", unused));
    }

    [Theory] // CO-3-AC7 (registry): Later holds only names the Run 5 decision register defers; the R4 names (counts, calibration, imports, opening, aging) are out of Later
    [InlineData("InventoryEvents", "Wrenchwell.Modules.Inventory.Contracts")]
    [InlineData("PurchasingEvents", "Wrenchwell.Modules.Purchasing.Contracts")]
    public void CO3_AC7_GivenLater_WhenRead_ThenOnlyRegisterDeferredNames(string cls, string assembly)
    {
        var t = FindType(cls, assembly);
        Assert.True(t is not null, $"{cls} exists");
        var later = (t!.GetField("Later", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as IEnumerable<string>)?.ToList() ?? [];
        var register = File.ReadAllText(Path.Combine(RepoRoot, "docs", "requirements", "run5-decision-register.md"));

        var undeferred = later.Where(n => !register.Contains(n, StringComparison.Ordinal)).ToList();
        Assert.True(undeferred.Count == 0, $"{cls}.Later names without a deferral in the register: " + string.Join(", ", undeferred));
        string[] r4 =
        [
            "inventory.count.planned", "inventory.count.started", "inventory.count.submitted", "inventory.count.approved", "inventory.count.rejected",
            "inventory.count.posted", "inventory.count.cancelled", "inventory.count.variance_approved", "inventory.calibration.recorded",
            "inventory.calibration.approved", "inventory.import.committed", "inventory.stock.opened", "inventory.reservation.flagged_aged", "purchasing.import.committed",
        ];
        Assert.Empty(later.Intersect(r4));
    }

    // ============================================================================ 5. no floating point in the parts modules

    private static readonly Regex FloatDeclaration = new(@"\b(double|float|Single|Double)\??\s+[A-Za-z_]\w*\s*(=|;|,|\)|\{)", RegexOptions.Compiled);

    [Fact] // INV-01-AC6 / D3: the Inventory and Purchasing modules declare no double or float (field, property, local or parameter); casts are allowed
    public void INV01_AC6_GivenPartsModules_WhenScanned_ThenNoFloatDeclarations()
    {
        var files = new[] { "Wrenchwell.Modules.Inventory", "Wrenchwell.Modules.Inventory.Contracts", "Wrenchwell.Modules.Purchasing", "Wrenchwell.Modules.Purchasing.Contracts" }
            .SelectMany(p => SourceFiles(Path.Combine(Src, p))).ToList();
        Assert.True(files.Count >= 10, "the parts modules were read");
        var hits = files.SelectMany(f => FloatDeclaration.Matches(Regex.Replace(StripCsComments(File.ReadAllText(f)), "\"[^\"\\n]*\"", "\"\"")).Select(m => $"{Path.GetRelativePath(Src, f)}: {m.Value}")).ToList();
        Assert.True(hits.Count == 0, "float declarations in the parts modules: " + string.Join("; ", hits));
    }

    [Theory] // detector control for the float scan
    [InlineData("decimal qty = 1m;", 0)]
    [InlineData("var d = TimeSpan.FromMinutes((double)minutes);", 0)]
    [InlineData("double rate = 0.1;", 1)]
    [InlineData("public float? Factor { get; set; }", 1)]
    public void INV01_AC6_GivenProbe_WhenScanned_ThenFlagged(string source, int expected) => Assert.Equal(expected, FloatDeclaration.Matches(source).Count);

    // ============================================================================ 6. rule-governed literals

    [Fact] // PLT-37 AC5 / INV-28 / INV-30: the count and calibration services take thresholds from rule data: at least one [RuleGoverned] member and no threshold literal
    public void PLT37_AC5_GivenCountAndCalibrationServices_WhenScanned_ThenRuleGovernedWithoutLiterals()
    {
        var files = SourceFiles(Path.Combine(Src, "Wrenchwell.Modules.Inventory"))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"\bclass\s+\w*(Count|Calibration)\w*")).ToList();
        Assert.True(files.Count >= 2, $"the count and calibration services exist ({files.Count})");
        var marked = 0;
        var findings = new List<string>();
        foreach (var f in files)
        {
            var (found, members) = RuleGovernedLiteralTests.Scan(File.ReadAllText(f), Path.GetRelativePath(Src, f));
            marked += members;
            findings.AddRange(found.Select(x => $"{x.File}:{x.Line} {x.Member} {x.Literal}"));
        }

        Assert.True(marked >= 1, "a count or calibration member is marked [RuleGoverned]");
        Assert.True(findings.Count == 0, "threshold literals in rule-governed members: " + string.Join("; ", findings));
    }

    // ============================================================================ 7. endpoints

    private static readonly Lazy<string> TestDbName = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name");
        if (string.IsNullOrWhiteSpace(run)) throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh before running the tests.");
        if (run.Trim().EndsWith("_test", StringComparison.Ordinal)) return run.Trim();
        var test = run.Trim() + "_test";
        Environment.SetEnvironmentVariable("WW_Db__Name", test);
        return test;
    });

    private static async Task<List<RouteEndpoint>> EndpointsAsync()
    {
        _ = TestDbName.Value;
        await using var factory = new WebApplicationFactory<Program>();
        return factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
    }

    private static string Raw(RouteEndpoint e) => e.RoutePattern.RawText ?? string.Empty;

    private static bool Is(RouteEndpoint e, string method) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) ?? false;

    private static bool HasOperationIdMarker(Endpoint e) =>
        e.Metadata.Any(m => m is not null && (m.GetType().Name.Contains("OperationId", StringComparison.Ordinal) || m.GetType().Name.Contains("ClientOperation", StringComparison.Ordinal)));

    private const string P = @"/\{[A-Za-z]+(:guid)?\}";

    public static TheoryData<string, string, string, string> R4Routes()
    {
        var d = new TheoryData<string, string, string, string>();
        foreach (var a in new[] { "start", "submit", "approve", "reject", "recount", "post", "cancel" }) d.Add("POST", "^/api/v1/inventory/counts" + P + "/" + a + "$", "inventory", "count");
        d.Add("POST", "^/api/v1/inventory/counts$", "inventory", "count");
        d.Add("PUT", "^/api/v1/inventory/counts" + P + "/lines" + P + "$", "inventory", "count");
        d.Add("POST", "^/api/v1/inventory/calibration$", "inventory", "create");
        d.Add("POST", "^/api/v1/inventory/calibration" + P + "/approve$", "inventory", "edit");
        d.Add("GET", "^/api/v1/inventory/calibration$", "inventory", "view");
        d.Add("GET", "^/api/v1/inventory/consistency$", "inventory", "administer");
        foreach (var e in new[] { "parts", "stock", "ledger", "counts", "calibration" }) d.Add("GET", "^/api/v1/inventory/" + e + "/export\\.csv$", "inventory", "export");
        foreach (var e in new[] { "vendors", "orders", "requisitions", "receipts" }) d.Add("GET", "^/api/v1/purchasing/" + e + "/export\\.csv$", "purchasing", "export");
        d.Add("PUT", "^/api/v1/inventory/parts" + P + "/storerooms" + P + "/reorder$", "inventory", "edit");
        d.Add("PUT", "^/api/v1/purchasing/vendors" + P + "/contacts" + P + "$", "purchasing", "edit");
        d.Add("PUT", "^/api/v1/assets" + P + "/measuring-instrument$", "assets", "edit");
        return d;
    }

    [Theory] // section 5: each R4 route exists once, is not public and carries Requires(area, verb); a mutating one carries the operation-id marker
    [MemberData(nameof(R4Routes))]
    public async Task Section5_GivenApiHost_WhenR4RouteEnumerated_ThenExistsOnceWithPermissionAndMarker(string method, string pattern, string area, string action)
    {
        var e = (await EndpointsAsync()).Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();

        Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count}: {string.Join(", ", e.Select(Raw))})");
        Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
        var perm = e[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(perm is not null, $"{method} {pattern} carries Requires({area}, {action})");
        Assert.Equal((area, action), (perm!.Area, perm.Action));
        if (method != "GET") Assert.True(HasOperationIdMarker(e[0]), $"{method} {pattern} carries the operation-id marker");
    }

    [Fact] // CO-1-AC3: every mapped endpoint (R4 included) carries Requires, RequireSignedIn or an explicit public marker
    public async Task CO1_AC3_GivenApiHost_WhenEndpointsEnumerated_ThenEveryEndpointGated()
    {
        var ungated = (await EndpointsAsync()).Where(e => !EndpointMetadataTests.HasAccessMarker(e)).Select(Raw).ToList();
        Assert.True(ungated.Count == 0, "endpoints without an access marker: " + string.Join(", ", ungated));
    }

    // ============================================================================ 8. jobs

    [Fact] // K232 / K235: InventoryCountPlanJob and InventoryBalanceCheckJob exist; the balance check never writes a balance (no UPDATE of stock_balance, no OnHand assignment)
    public void K235_GivenJobSources_WhenScanned_ThenJobsExistAndBalanceCheckNeverWrites()
    {
        var files = ProductSources().Select(f => (f.Path, Text: StripCsComments(f.Text))).ToList();
        Assert.Contains(files, f => Regex.IsMatch(f.Text, @"\bclass\s+InventoryCountPlanJobs?\b"));
        var check = files.Where(f => Regex.IsMatch(f.Text, @"\bclass\s+InventoryBalanceCheckJobs?\b")).ToList();
        Assert.Single(check);
        Assert.DoesNotMatch(@"(?i)UPDATE\s+app\.stock_balance", check[0].Text);
        Assert.DoesNotMatch(@"\.OnHand\s*[+\-]?=(?!=)", check[0].Text);
    }

    // ============================================================================ 9. retention registry

    [Fact] // K239 / INV s.21 / PUR s.15: system-seed.json record_types register every Run 5 table; purge only for stock_reservation
    public void K239_GivenSystemSeed_WhenRecordTypesRead_ThenRun5TablesRegistered()
    {
        using var seed = JsonDocument.Parse(File.ReadAllText(SeedPath));
        var types = seed.RootElement.GetProperty("record_types").EnumerateArray().ToList();
        static string Table(JsonElement e) => (e.TryGetProperty("table", out var t) ? t.GetString() ?? string.Empty : string.Empty).Replace("app.", string.Empty, StringComparison.Ordinal);
        static bool Purge(JsonElement e) => e.TryGetProperty("purge", out var p) && p.ValueKind == JsonValueKind.True;

        var missing = RetainedTables.Where(t => !types.Any(e => Table(e) == t)).ToList();
        Assert.True(missing.Count == 0, "Run 5 tables missing from record_types: " + string.Join(", ", missing));
        Assert.Equal(["stock_reservation"], types.Where(e => RetainedTables.Contains(Table(e)) && Purge(e)).Select(Table).Distinct().ToList());
    }

    // ============================================================================ 10. catalog and lock file

    [Theory] // CO-1-AC8 (G1, NC-4): SchemaCatalogExtras lists every R4 table with an M06x group and a non-null org_id
    [MemberData(nameof(Tables))]
    public void CO1_AC8_GivenSchemaCatalogExtras_WhenRead_ThenR4TableListed(string table)
    {
        var fact = SchemaCatalogExtras.Tables.SingleOrDefault(t => t.Schema == "app" && t.Table == table);
        Assert.True(fact is not null, $"SchemaCatalogExtras lists app.{table}");
        Assert.Matches(@"^M06[4-9]$", fact!.Group);
        Assert.True(fact.HasOrgId && fact.OrgIdNotNull, $"app.{table} carries a non-null org_id");
    }

    [Fact] // CO-1-AC10: migrations.lock.json and Migrations.cs carry every R4 migration file
    public void CO1_AC10_GivenLockFile_WhenRead_ThenR4MigrationsListed()
    {
        var files = Directory.GetFiles(SqlDir, "M*.sql").Select(Path.GetFileName).Where(f => Regex.IsMatch(f!, @"^M\d+_") && MigrationNo(f!) >= 64).ToList();
        Assert.True(files.Count >= 1, "an R4 migration exists");
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        var keys = doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name).ToList();
        var migrations = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs"));
        foreach (var f in files)
        {
            Assert.Contains("Wrenchwell.Data.Migrations.Sql." + f, keys);
            Assert.Contains("_" + Path.GetFileNameWithoutExtension(f) + "\")]", migrations, StringComparison.Ordinal);
        }
    }
}
