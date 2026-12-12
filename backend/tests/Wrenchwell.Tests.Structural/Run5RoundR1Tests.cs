using Microsoft.AspNetCore.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 5 round R1a structural checks (INV-01, INV-06, INV-08..INV-12, CO-R5-1; build contract Runs/Run5/work/dev_scratch/r1_design.md, binding).
/// Written before the code: everything new is reached through SQL text, source text, JSON and reflection BY NAME (Areas.Inventory,
/// Actions.Receive, InventoryEvents ...), so this file compiles today and fails red until the round exists.
/// 1. M059/M060 SQL: every new table FORCE RLS, ww_tenant_isolation, no DELETE grant, primary key leading with org_id, UUIDv7 CHECK on id;
///    stock_transaction SELECT, INSERT only with an update-reject trigger; stock_balance SELECT only; permission_action_check = the 27 earlier
///    verbs (M046) + receive, issue, adjust, transfer, count, order (33); numbering CHECK = every M056 kind + the 7 new kinds; M060 bom FK.
/// 2. Areas inventory and purchasing in all four places (CO-1-AC1): Areas / Actions / AreaActions (reflection), system-seed.json,
///    TenantProvisioning source (AllAreas, UpgradeAreas, Storeroom baseline), the CHECK (1.).
/// 3. Audit registry (contract 6, coordinator ruling 2026-11-07: inventory.settings.updated replaced by inventory.settings.drafted and
///    inventory.settings.approved): InventoryEvents constants are inventory.entity.transition, lower snake, unique; each R1 name is used
///    outside the constants class. Names of later rounds (R2-R4) are allowed in the class but not checked for use here.
/// 4. No double/float in the Inventory/Purchasing modules and no double precision/real/float in M059/M060 (INV-01-AC6, CO-1-AC5).
/// 5. Routes (contract 4): each contract route exists once with Requires(area, verb); stock-changing POST routes carry an operation-id
///    marker (endpoint metadata whose type name contains "OperationId" or "ClientOperation" - QA assumption, the Developer names it);
///    no DELETE route under /inventory or /parts.
/// 6. ModuleReferenceTests hold for Inventory and Inventory.Contracts; SchemaCatalogExtras lists every new table (M059); the lock file lists M059/M060.
/// </summary>
public sealed class Run5RoundR1Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static readonly string[] M059Tables =
    [
        "unit_of_measure", "part", "part_uom_conversion", "part_supplier_number", "stock_location", "part_storeroom_setting", "part_cost",
        "stock_transaction", "stock_balance", "stock_reservation",
    ];

    public static TheoryData<string> Tables() => new(M059Tables);

    private static readonly string[] NewVerbs = ["receive", "issue", "adjust", "transfer", "count", "order"];

    private static readonly string[] NewNumbering = ["requisition", "purchase_order", "receipt", "count_sheet", "transfer", "part_code", "bin_code"];

    private static readonly string[] InventoryVerbs = ["view", "create", "edit", "receive", "issue", "adjust", "transfer", "count", "override", "import", "export", "administer"];

    private static readonly string[] PurchasingVerbs = ["view", "create", "edit", "approve", "order", "receive", "import", "export", "administer"];

    /// <summary>Contract 6 names written in R1 (with the coordinator's settings ruling). Only these are checked for use.</summary>
    private static readonly string[] R1Events =
    [
        "inventory.unit.created", "inventory.unit.updated", "inventory.conversion.added", "inventory.part.created", "inventory.part.updated",
        "inventory.part.retired", "inventory.part.reactivated", "inventory.part.criticality_overridden", "inventory.location.created",
        "inventory.location.updated", "inventory.location.closed", "inventory.stock.received", "inventory.stock.adjusted", "inventory.stock.scrapped",
        "inventory.stock.reversed", "inventory.stock.override", "inventory.export.created", "inventory.settings.drafted", "inventory.settings.approved",
    ];

    // ------------------------------------------------------------------------------------------- helpers

    private static string StripSqlComments(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    private static string ReadMigration(string prefix)
    {
        var file = Directory.Exists(SqlDir) ? Directory.GetFiles(SqlDir, prefix + "_*.sql").SingleOrDefault() : null;
        Assert.True(file is not null, $"{prefix} migration exists under Migrations/Sql");
        return File.ReadAllText(file!).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static string M059 => StripSqlComments(ReadMigration("M059"));

    private static string M060 => StripSqlComments(ReadMigration("M060"));

    private static string TableBlock(string sql, string table)
    {
        var m = Regex.Match(sql, @"CREATE TABLE app\." + table + @" \((.*?)\n\);", RegexOptions.Singleline);
        Assert.True(m.Success, $"M059 creates app.{table}");
        return m.Groups[1].Value;
    }

    private static string[] Quoted(string list) => [.. Regex.Matches(list, "'([a-z_]+)'").Select(m => m.Groups[1].Value)];

    private static string[] CheckList(string sql, string constraint, string column)
    {
        var all = Regex.Matches(sql, constraint + @"\s+CHECK\s*\(\s*" + column + @"\s+IN\s*\((.*?)\)\s*\)", RegexOptions.Singleline);
        Assert.True(all.Count > 0, $"{constraint} is (re)added");
        return Quoted(all[^1].Groups[1].Value);
    }

    private static List<string> SourceFiles(string root) =>
        !Directory.Exists(root)
            ? []
            : Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Any(s => s.Equals("bin", StringComparison.OrdinalIgnoreCase) || s.Equals("obj", StringComparison.OrdinalIgnoreCase))).ToList();

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    private static string? ConstValue(Type t, string name) =>
        t.GetField(name, BindingFlags.Public | BindingFlags.Static) is { IsLiteral: true } f ? (string?)f.GetRawConstantValue() : null;

    // ============================================================================ 1. M059 / M060 SQL

    [Theory] // CO-1-AC8 / contract 1: each new table ENABLE + FORCE RLS with the ww_tenant_isolation policy (M039 text), REVOKE from PUBLIC
    [MemberData(nameof(Tables))]
    public void CO1_AC8_GivenM059_WhenTableRead_ThenForceRlsAndTenantPolicy(string table)
    {
        var sql = M059;
        _ = TableBlock(sql, table);
        Assert.Matches(@"ALTER TABLE app\." + table + @" ENABLE ROW LEVEL SECURITY;", sql);
        Assert.Matches(@"ALTER TABLE app\." + table + @" FORCE ROW LEVEL SECURITY;", sql);
        Assert.Matches(@"CREATE POLICY ww_tenant_isolation ON app\." + table + @" AS PERMISSIVE FOR ALL TO ww_app USING \(org_id = NULLIF\(current_setting\('app\.org_id', true\), ''\)::uuid\) WITH CHECK \(org_id = NULLIF\(current_setting\('app\.org_id', true\), ''\)::uuid\);", sql);
        Assert.Matches(@"REVOKE ALL ON app\." + table + @" FROM PUBLIC;", sql);
    }

    [Theory] // INV-01-AC7 / contract 1: no DELETE (nor TRUNCATE) is granted on any new table; a delete trigger rejects a role that bypasses the grants
    [MemberData(nameof(Tables))]
    public void INV01_AC7_GivenM059_WhenGrantsRead_ThenNoDeleteGrant(string table)
    {
        var sql = M059;
        var grants = Regex.Matches(sql, @"GRANT ([A-Z, ]+) ON (?:TABLE )?app\." + table + @" TO ww_app;").Select(m => m.Groups[1].Value).ToList();
        Assert.True(grants.Count >= 1, $"app.{table} is granted to ww_app");
        Assert.All(grants, g => Assert.DoesNotMatch(@"\b(DELETE|TRUNCATE|ALL)\b", g));
        Assert.Matches(@"CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app\." + table + @"\b", sql);
    }

    [Theory] // contract 1: composite primary key leading with org_id (org_id, id) or the natural key (part_cost, stock_balance); an id column is UUIDv7-checked
    [MemberData(nameof(Tables))]
    public void Contract1_GivenM059_WhenTableRead_ThenPrimaryKeyLeadsWithOrgIdAndIdIsUuidV7(string table)
    {
        var sql = M059;
        var block = TableBlock(sql, table);
        var pk = Regex.Match(block, @"PRIMARY KEY \(([^)]*)\)").Success
            ? Regex.Match(block, @"PRIMARY KEY \(([^)]*)\)").Groups[1].Value
            : Regex.Match(sql, @"ALTER TABLE app\." + table + @" ADD CONSTRAINT \w+ PRIMARY KEY \(([^)]*)\)").Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(pk), $"app.{table} has a primary key");
        Assert.StartsWith("org_id,", pk.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Matches(@"(?m)^\s*org_id uuid NOT NULL", block);

        var hasId = Regex.IsMatch(block, @"(?m)^\s*id uuid\b");
        if (table is not ("part_cost" or "stock_balance")) Assert.True(hasId, $"app.{table} has an id column");
        if (hasId) Assert.Matches(@"(?m)^\s*id uuid CHECK \(uuid_extract_version\(id\) = 7\)", block);
    }

    [Fact] // INV-11-AC4: stock_transaction is append-only: ww_app SELECT, INSERT only; an UPDATE is rejected by a trigger (tg_reject_update, WW001); no updated_at/row_version column
    public void INV11_AC4_GivenM059_WhenLedgerRead_ThenSelectInsertOnlyAndUpdateRejected()
    {
        var sql = M059;
        var grants = Regex.Matches(sql, @"GRANT ([A-Z, ]+) ON (?:TABLE )?app\.stock_transaction TO ww_app;").Select(m => m.Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal)).ToList();
        Assert.Equal(["SELECT,INSERT"], grants);
        Assert.Matches(@"CREATE TRIGGER \w+ BEFORE UPDATE ON app\.stock_transaction\b", sql);
        Assert.Matches(@"CREATE TRIGGER tg_reject_truncate BEFORE TRUNCATE ON app\.stock_transaction\b", sql);
        var block = TableBlock(sql, "stock_transaction");
        Assert.DoesNotMatch(@"(?m)^\s*(row_version|updated_at|updated_by)\b", block);
        Assert.Matches(@"idempotency_key text", block);
        // INV-11-AC9: the actor kind CHECK has no 'ai'
        Assert.Contains("'human','import','rule','system','sync'", Regex.Replace(block, @"\s", string.Empty), StringComparison.Ordinal);
        Assert.DoesNotContain("'ai'", block, StringComparison.Ordinal);
    }

    [Fact] // INV-11-AC4 / I-2: stock_balance is a projection written only by the ledger trigger: ww_app SELECT only
    public void INV11_AC4_GivenM059_WhenBalanceRead_ThenSelectOnly()
    {
        var grants = Regex.Matches(M059, @"GRANT ([A-Z, ]+) ON (?:TABLE )?app\.stock_balance TO ww_app;").Select(m => m.Groups[1].Value.Trim()).ToList();
        Assert.Equal(["SELECT"], grants);
        Assert.Matches(@"AFTER INSERT ON app\.stock_transaction", M059);
        Assert.Matches(@"SECURITY DEFINER", M059);
        Assert.Matches(@"WW010", M059);
    }

    [Fact] // CO-1-AC1: permission_action_check is re-added with the 27 earlier verbs (M046) plus receive, issue, adjust, transfer, count, order (33)
    public void CO1_AC1_GivenM059_WhenPermissionCheckRead_ThenEarlierVerbsPlusSixNew()
    {
        var earlier = CheckList(StripSqlComments(ReadMigration("M046")), "permission_action_check", "action");
        Assert.Equal(27, earlier.Length); // detector control

        var now = CheckList(M059, "permission_action_check", "action");
        Assert.All(earlier, v => Assert.Contains(v, now));
        Assert.All(NewVerbs, v => Assert.Contains(v, now));
        Assert.Equal(33, now.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact] // CO-1-AC4: numbering_sequence_applies_to_check keeps every M056 kind and adds the 7 Run 5 kinds
    public void CO1_AC4_GivenM059_WhenNumberingCheckRead_ThenEveryEarlierKindPlusSevenNew()
    {
        var earlier = CheckList(StripSqlComments(ReadMigration("M056")), "numbering_sequence_applies_to_check", "applies_to");
        Assert.Contains("project", earlier); // detector control

        var now = CheckList(M059, "numbering_sequence_applies_to_check", "applies_to");
        Assert.All(earlier, v => Assert.Contains(v, now));
        Assert.All(NewNumbering, v => Assert.Contains(v, now));
    }

    [Fact] // INV-06-AC3: M060 adds the composite FK (org_id, part_id) from asset_bom_line to part; the work order part line gains its part, bin and issue columns
    public void INV06_AC3_GivenM060_WhenRead_ThenBomLineHasCompositePartForeignKey()
    {
        var sql = M060;
        Assert.Matches(@"ALTER TABLE app\.asset_bom_line\s+ADD CONSTRAINT fk_asset_bom_line_part FOREIGN KEY \(org_id, part_id\) REFERENCES app\.part ?\(org_id, id\)", sql);
        Assert.Matches(@"ALTER TABLE app\.work_order_part_line", sql);
        Assert.Matches(@"part_id uuid", sql);
        Assert.Matches(@"ALTER TABLE app\.pm_part_line", sql);
        Assert.Matches(@"measuring_instrument boolean NOT NULL DEFAULT false", sql);
    }

    // ============================================================================ 2. four places (CO-1-AC1)

    [Fact] // CO-1-AC1 place 1: Areas.Inventory/Purchasing and the six Actions constants exist; AreaActions.Of lists the 12 and 9 verbs
    public void CO1_AC1_GivenAccessContracts_WhenReflected_ThenAreasActionsAndAreaActions()
    {
        Assert.True(ConstValue(typeof(Areas), "Inventory") == "inventory", "AccessContracts: Areas.Inventory = \"inventory\"");
        Assert.True(ConstValue(typeof(Areas), "Purchasing") == "purchasing", "AccessContracts: Areas.Purchasing = \"purchasing\"");
        foreach (var v in NewVerbs)
        {
            var name = char.ToUpperInvariant(v[0]) + v[1..];
            Assert.True(ConstValue(typeof(Actions), name) == v, $"AccessContracts: Actions.{name} = \"{v}\"");
        }

        Assert.Equal(InventoryVerbs.Order(StringComparer.Ordinal), AreaActions.Of("inventory").Order(StringComparer.Ordinal));
        Assert.Equal(PurchasingVerbs.Order(StringComparer.Ordinal), AreaActions.Of("purchasing").Order(StringComparer.Ordinal));
    }

    [Fact] // CO-1-AC1 place 2: system-seed.json permission_areas, area_actions (same lists) and sensitive_actions (inventory.override, inventory.adjust, purchasing.approve)
    public void CO1_AC1_GivenSystemSeed_WhenRead_ThenAreasActionsAndSensitive()
    {
        using var doc = Seed();
        var root = doc.RootElement;
        var areas = root.GetProperty("permission_areas").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.True(areas.Contains("inventory") && areas.Contains("purchasing"), "system-seed.json permission_areas lists inventory and purchasing");
        var aa = root.GetProperty("area_actions");
        Assert.True(aa.TryGetProperty("inventory", out var inv), "system-seed.json area_actions.inventory");
        Assert.True(aa.TryGetProperty("purchasing", out var pur), "system-seed.json area_actions.purchasing");
        Assert.Equal(InventoryVerbs.Order(StringComparer.Ordinal), inv.EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal));
        Assert.Equal(PurchasingVerbs.Order(StringComparer.Ordinal), pur.EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal));

        // the seed lists sensitive verbs (bare) today; an area-qualified entry is accepted as well
        var sensitive = root.GetProperty("sensitive_actions").EnumerateArray().Select(x => x.GetString()!).ToList();
        foreach (var key in new[] { "inventory.override", "inventory.adjust", "purchasing.approve" })
        {
            Assert.True(sensitive.Contains(key) || sensitive.Contains(key.Split('.')[1]), $"system-seed.json sensitive_actions covers {key}");
        }
    }

    [Fact] // CO-1-AC1 place 3 / CO-1-AC2: TenantProvisioning AllAreas and UpgradeAreas name both areas; the Storeroom baseline holds both and no longer says parts arrive later
    public void CO1_AC1_GivenTenantProvisioning_WhenRead_ThenAreasInAllAreasUpgradeAreasAndStoreroom()
    {
        var src = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Tenancy", "TenantProvisioning.cs"));
        var all = Regex.Match(src, @"IEnumerable<string> AllAreas\(\)\s*=>[^;]+;", RegexOptions.Singleline).Value;
        var upgrade = Regex.Match(src, @"UpgradeAreas\s*=[^;]+;", RegexOptions.Singleline).Value;
        Assert.NotEmpty(all); // detector control
        Assert.NotEmpty(upgrade);
        foreach (var a in new[] { "A.Inventory", "A.Purchasing" })
        {
            Assert.True(all.Contains(a, StringComparison.Ordinal), $"TenantProvisioning AllAreas lists {a}");
            Assert.True(upgrade.Contains(a, StringComparison.Ordinal), $"TenantProvisioning UpgradeAreas lists {a}");
        }

        var storeroom = Regex.Match(src, @"\[BaselineRoles\.Storeroom\]\s*=\s*\((.*?)\),\s*\n\s*\[BaselineRoles\.", RegexOptions.Singleline).Groups[1].Value;
        Assert.NotEmpty(storeroom); // detector control
        Assert.Contains("A.Inventory", storeroom, StringComparison.Ordinal);
        Assert.Contains("A.Purchasing", storeroom, StringComparison.Ordinal);
        Assert.DoesNotContain("later", storeroom, StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ 3. audit registry (contract 6)

    private static Type? EventsType()
    {
        _ = typeof(Program);
        foreach (var asm in new[] { "Wrenchwell.Modules.Inventory.Contracts", "Wrenchwell.Modules.Inventory" })
        {
            try
            {
                var t = Assembly.Load(asm).GetTypes().FirstOrDefault(x => x.Name == "InventoryEvents");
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

    [Fact] // contract 6: InventoryEvents holds every R1 name; every constant is inventory.entity.transition (three segments, lower snake) and unique
    public void Contract6_GivenInventoryEvents_WhenReflected_ThenR1NamesPresentWellFormedUnique()
    {
        var t = EventsType();
        Assert.True(t is not null, "no InventoryEvents constants class yet (Wrenchwell.Modules.Inventory.Contracts)");
        var consts = Consts(t!);
        var values = consts.Select(c => c.Value).ToList();

        Assert.All(R1Events, n => Assert.Contains(n, values));
        Assert.DoesNotContain("inventory.settings.updated", values); // replaced by drafted/approved (coordinator ruling)
        Assert.All(values, v => Assert.Matches(@"^inventory\.[a-z]+(_[a-z]+)*\.[a-z]+(_[a-z]+)*$", v));
        Assert.Equal(values.Count, values.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact] // contract 6 (registry rule): every R1 name is written by product code - used (as InventoryEvents.Field) in a source file other than the constants class
    public void Contract6_GivenBackendSource_WhenScanned_ThenEveryR1EventIsUsedOutsideTheConstantsClass()
    {
        var t = EventsType();
        Assert.True(t is not null, "no InventoryEvents constants class yet");
        var consts = Consts(t!).Where(c => R1Events.Contains(c.Value)).ToList();
        var files = SourceFiles(Src).Select(f => (Path: f, Text: File.ReadAllText(f))).Where(f => !Regex.IsMatch(f.Text, @"\bclass\s+InventoryEvents\b")).ToList();

        var unused = consts.Where(c => !files.Any(f => Regex.IsMatch(f.Text, @"\bInventoryEvents\." + c.Field + @"\b"))).Select(c => c.Value).ToList();
        Assert.True(unused.Count == 0, "R1 audit names never written by product code: " + string.Join(", ", unused));

        // and no stray literal of an R1 name outside the constants class
        var strays = files.SelectMany(f => R1Events.Where(n => f.Text.Contains('"' + n + '"', StringComparison.Ordinal)).Select(n => $"{Path.GetRelativePath(Src, f.Path)}: {n}")).ToList();
        Assert.True(strays.Count == 0, "R1 audit literals outside InventoryEvents: " + string.Join("; ", strays));
    }

    // ============================================================================ 4. no floating point (INV-01-AC6, CO-1-AC5)

    [Fact] // INV-01-AC6 / CO-1-AC5: no double or float type in the Inventory and Purchasing module sources (quantities, factors and costs are decimal)
    public void INV01_AC6_GivenInventorySources_WhenScanned_ThenNoDoubleOrFloat()
    {
        var dirs = Directory.GetDirectories(Src, "Wrenchwell.Modules.Inventory*").Concat(Directory.GetDirectories(Src, "Wrenchwell.Modules.Purchasing*")).ToList();
        var files = dirs.SelectMany(SourceFiles).ToList();
        Assert.True(files.Count > 0, "the Inventory module sources exist"); // detector control

        var hits = new List<string>();
        foreach (var f in files)
        {
            var code = Regex.Replace(File.ReadAllText(f), @"//[^\n]*|/\*.*?\*/|""(?:\\.|[^""\\])*""", string.Empty, RegexOptions.Singleline);
            if (Regex.IsMatch(code, @"\b(double|float|Double|Single)\b")) hits.Add(Path.GetRelativePath(Src, f));
        }

        Assert.True(hits.Count == 0, "floating point type in: " + string.Join(", ", hits));
    }

    [Fact] // INV-01-AC6 / CO-1-AC5: M059 and M060 use no double precision, real or float column/cast
    public void INV01_AC6_GivenM059M060_WhenScanned_ThenNoFloatingPointSqlType()
    {
        foreach (var (name, sql) in new[] { ("M059", M059), ("M060", M060) })
        {
            var noStrings = Regex.Replace(sql, "'[^']*'", "''");
            Assert.True(!Regex.IsMatch(noStrings, @"\b(double precision|real|float4|float8|float)\b", RegexOptions.IgnoreCase), $"{name} uses a floating point type");
        }

        Assert.Matches(@"numeric\(18,\s?4\)", M059); // detector control
    }

    [Fact] // detector control for the float scan: the regex flags a double field and ignores one in a comment
    public void INV01_AC6_GivenSample_WhenScanned_ThenDetectorWorks()
    {
        static bool Flags(string s) => Regex.IsMatch(Regex.Replace(s, @"//[^\n]*|/\*.*?\*/|""(?:\\.|[^""\\])*""", string.Empty, RegexOptions.Singleline), @"\b(double|float|Double|Single)\b");
        Assert.True(Flags("public double Qty { get; set; }"));
        Assert.False(Flags("// a double check\npublic decimal Qty { get; set; }"));
    }

    // ============================================================================ 5. routes (contract 4)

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

    private const string Param = @"/\{[A-Za-z]+(:guid)?\}";
    private const string I = "^/api/v1/inventory";
    private const string Pt = "^/api/v1/parts";

    public static TheoryData<string, string, string, string> Routes => new()
    {
        { "GET", I + "/units$", "inventory", "view" },
        { "POST", I + "/units$", "inventory", "administer" },
        { "GET", Pt + "$", "inventory", "view" },
        { "POST", Pt + "$", "inventory", "create" },
        { "GET", Pt + Param + "$", "inventory", "view" },
        { "PUT", Pt + Param + "$", "inventory", "edit" },
        { "POST", Pt + Param + "/transition$", "inventory", "edit" },
        { "POST", Pt + Param + "/criticality$", "inventory", "edit" },
        { "POST", Pt + Param + "/conversions$", "inventory", "edit" },
        { "POST", Pt + Param + "/supplier-numbers$", "inventory", "edit" },
        { "PUT", Pt + Param + "/storerooms" + Param + "$", "inventory", "edit" },
        { "GET", I + "/locations$", "inventory", "view" },
        { "POST", I + "/locations$", "inventory", "create" },
        { "PUT", I + "/locations" + Param + "$", "inventory", "edit" },
        { "POST", I + "/locations" + Param + "/close$", "inventory", "edit" },
        { "POST", I + "/locations" + Param + "/make-default$", "inventory", "edit" },
        { "GET", I + "/transactions$", "inventory", "view" },
        { "POST", I + "/stock/receive$", "inventory", "receive" },
        { "POST", I + "/stock/adjust$", "inventory", "adjust" },
        { "POST", I + "/stock/scrap$", "inventory", "adjust" },
        { "POST", I + "/transactions" + Param + "/reverse$", "inventory", "adjust" },
        { "GET", I + "/reports/negative-overrides$", "inventory", "view" },
        { "GET", I + @"/reports/negative-overrides\.csv$", "inventory", "export" },
        { "GET", I + "/settings$", "inventory", "view" },
        { "PUT", I + "/settings$", "inventory", "administer" },
        { "POST", I + "/settings/drafts" + Param + "/approve$", "inventory", "administer" },
        { "GET", I + "/scan/resolve$", "inventory", "view" },
        { "POST", I + "/labels$", "inventory", "view" },
        { "POST", "^/api/v1/assets" + Param + "/bom" + Param + "/link$", "assets", "edit" },
    };

    [Theory] // CO-1-AC3 / contract 4: each R1 route exists once, is not public and carries Requires(area, verb)
    [MemberData(nameof(Routes))]
    public async Task CO1_AC3_GivenApiHost_WhenRouteEnumerated_ThenExistsOnceWithContractPermission(string method, string pattern, string area, string action)
    {
        var endpoints = await EndpointsAsync();
        var e = endpoints.Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();

        Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count}: {string.Join(", ", e.Select(Raw))})");
        Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
        Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        var perm = e[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(perm is not null, $"{method} {pattern} carries Requires({area}, {action})");
        Assert.Equal(area, perm!.Area);
        Assert.Equal(action, perm.Action);
    }

    private static bool HasOperationIdMarker(Endpoint e) =>
        e.Metadata.Any(m => m is not null && (m.GetType().Name.Contains("OperationId", StringComparison.Ordinal) || m.GetType().Name.Contains("ClientOperation", StringComparison.Ordinal)));

    [Fact] // contract 4: every stock-changing POST (under /inventory/stock and /inventory/transactions/{id}/reverse) carries the operation-id marker (missing header -> 400 operation_id_required); control: a read route does not
    public async Task Contract4_GivenApiHost_WhenStockRoutesEnumerated_ThenOperationIdMarkerOnEach()
    {
        var endpoints = await EndpointsAsync();
        var stock = endpoints.Where(x => Is(x, "POST") && (Regex.IsMatch(Raw(x), I + "/stock/") || Regex.IsMatch(Raw(x), I + "/transactions" + Param + "/reverse$"))).ToList();

        Assert.True(stock.Count >= 4, $"receive, adjust, scrap and reverse exist ({string.Join(", ", stock.Select(Raw))})");
        var missing = stock.Where(x => !HasOperationIdMarker(x)).Select(Raw).ToList();
        Assert.True(missing.Count == 0, "stock routes without the operation-id marker: " + string.Join(", ", missing));
        var reads = endpoints.Where(x => Is(x, "GET") && Regex.IsMatch(Raw(x), I + "/transactions$")).ToList();
        Assert.All(reads, r => Assert.False(HasOperationIdMarker(r), "a read route needs no operation id"));
    }

    [Fact] // INV-01-AC7 / INV-11-AC4: no DELETE route under /inventory or /parts (retire, close and reverse only); detector control: the routes exist
    public async Task INV01_AC7_GivenApiHost_WhenInventoryRoutesEnumerated_ThenNoDelete()
    {
        var endpoints = (await EndpointsAsync()).Where(x => Regex.IsMatch(Raw(x), "^/api/v1/(inventory|parts)(/|$)")).ToList();
        Assert.NotEmpty(endpoints);
        Assert.DoesNotContain(endpoints, x => Is(x, "DELETE"));
        Assert.All(endpoints, x => Assert.True(EndpointMetadataTests.HasAccessMarker(x), $"{Raw(x)} carries an access marker"));
    }

    // ============================================================================ 6. modules, catalog, lock file

    [Fact] // O10 / CO-R5-1: the Inventory module and its Contracts exist and reference only SharedKernel, Data, own Contracts and other *.Contracts
    public void O10_GivenInventoryProjects_WhenReferencesRead_ThenOnlyKernelDataAndContracts()
    {
        var projects = ModuleReferenceTests.ModuleProjects().Where(p => p.Project.StartsWith("Wrenchwell.Modules.Inventory", StringComparison.Ordinal)
            || p.Project.StartsWith("Wrenchwell.Modules.Purchasing", StringComparison.Ordinal)).ToList();
        Assert.Contains(projects, p => p.Project == "Wrenchwell.Modules.Inventory");
        Assert.Contains(projects, p => p.Project == "Wrenchwell.Modules.Inventory.Contracts");
        Assert.Empty(projects.SelectMany(p => ModuleReferenceTests.Violations(p.Project, File.ReadAllText(p.Path))));
    }

    [Theory] // CO-1-AC8 (G1, NC-4): SchemaCatalogExtras lists every M059 table with its migration group and org_id
    [MemberData(nameof(Tables))]
    public void CO1_AC8_GivenSchemaCatalogExtras_WhenRead_ThenNewTableListed(string table)
    {
        var fact = SchemaCatalogExtras.Tables.SingleOrDefault(t => t.Schema == "app" && t.Table == table);
        Assert.True(fact is not null, $"SchemaCatalogExtras lists app.{table}");
        Assert.Equal("M059", fact!.Group);
        Assert.True(fact.HasOrgId && fact.OrgIdNotNull, $"app.{table} carries a non-null org_id");
    }

    [Fact] // CO-1-AC10: migrations.lock.json lists M059 and M060 (MigrationLockTests then guards their hashes); Migrations.cs carries the two classes
    public void CO1_AC10_GivenLockFile_WhenRead_ThenM059AndM060Listed()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        var keys = doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("Wrenchwell.Data.Migrations.Sql.M059_InventoryCore.sql", keys);
        Assert.Contains("Wrenchwell.Data.Migrations.Sql.M060_InventoryLinks.sql", keys);

        var migrations = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs"));
        Assert.Contains("[Migration(\"20261107000059_M059_InventoryCore\")]", migrations, StringComparison.Ordinal);
        Assert.Contains("[Migration(\"20261107000060_M060_InventoryLinks\")]", migrations, StringComparison.Ordinal);
    }
}
