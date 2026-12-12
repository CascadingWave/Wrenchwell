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
/// Run 5 round R2a structural checks (r2_design.md, binding): written before the code, so everything new is reached through SQL text, source
/// text and reflection BY NAME; this file compiles today and fails red until the round exists.
/// 1. M061_InventoryContext.sql: each new table (part_alternate, part_class_suitability, part_attachment, stock_transfer, stock_transfer_line,
///    part_line_review) ENABLE + FORCE RLS with ww_tenant_isolation, REVOKE from PUBLIC, no DELETE/TRUNCATE grant, tg_reject_delete, primary key
///    leading with org_id, UUIDv7 id; part_line_review SELECT, INSERT only (A1, append-only); the pair and bin CHECKs; the part line and PM part
///    line columns; no floating point.
/// 2. Audit registry: every ExecutionEvents constant is workorders.entity.transition (three segments, lower snake) and the R2 part line names
///    exist; the R2 InventoryEvents names are written by product code outside the constants class.
/// 3. Routes: each R2 route exists once with Requires(area, verb); every stock-changing part line route and transfer ship/receive/cancel carries
///    the operation-id marker (the R1 QA assumption: endpoint metadata whose type name contains "OperationId" or "ClientOperation").
/// 4. The parts port: at most one IPmPartsEvents implementation outside the Contracts project besides NoPmPartsEvents, and it lives in
///    Wrenchwell.Modules.Inventory (the registration test itself is Run4RoundR4Tests, amended by the Developer, and the R2PmPartsTests host test).
/// 5. SchemaCatalogExtras lists the M061 tables; the lock file and Migrations.cs carry M061.
/// </summary>
public sealed class Run5RoundR2Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static readonly string[] M061Tables =
    [
        "part_alternate", "part_class_suitability", "part_attachment", "stock_transfer", "stock_transfer_line", "part_line_review",
    ];

    public static TheoryData<string> Tables() => new(M061Tables);

    private static readonly string[] R2PartLineEvents =
    [
        "workorders.partline.reserved", "workorders.partline.issued", "workorders.partline.returned", "workorders.partline.substituted",
    ];

    /// <summary>The R2 InventoryEvents names (contract sections 3-7) that product code must write.</summary>
    private static readonly string[] R2InventoryEvents =
    [
        "inventory.stock.issued", "inventory.stock.returned", "inventory.stock.substituted",
        "inventory.reservation.created", "inventory.reservation.fulfilled", "inventory.reservation.released",
        "inventory.alternate.added", "inventory.alternate.approved", "inventory.alternate.removed",
        "inventory.suitability.set", "inventory.suitability.cleared", "inventory.attachment.added", "inventory.attachment.removed",
        "inventory.transfer.created", "inventory.transfer.shipped", "inventory.transfer.received", "inventory.transfer.cancelled",
        "inventory.review.linked", "inventory.review.created", "inventory.review.dismissed", "inventory.review.decided",
    ];

    // ------------------------------------------------------------------------------------------- helpers

    private static string StripSqlComments(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    private static string M061
    {
        get
        {
            var file = Directory.Exists(SqlDir) ? Directory.GetFiles(SqlDir, "M061_*.sql").SingleOrDefault() : null;
            Assert.True(file is not null, "M061 migration exists under Migrations/Sql");
            return StripSqlComments(File.ReadAllText(file!).Replace("\r\n", "\n", StringComparison.Ordinal));
        }
    }

    private static string TableBlock(string sql, string table)
    {
        var m = Regex.Match(sql, @"CREATE TABLE app\." + table + @" \((.*?)\n\);", RegexOptions.Singleline);
        Assert.True(m.Success, $"M061 creates app.{table}");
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

    // ============================================================================ 1. M061 SQL

    [Theory] // CO-1-AC8 / section 1: each M061 table ENABLE + FORCE RLS with the ww_tenant_isolation policy, REVOKE from PUBLIC
    [MemberData(nameof(Tables))]
    public void CO1_AC8_GivenM061_WhenTableRead_ThenForceRlsAndTenantPolicy(string table)
    {
        var sql = M061;
        _ = TableBlock(sql, table);
        Assert.Matches(@"ALTER TABLE app\." + table + @" ENABLE ROW LEVEL SECURITY;", sql);
        Assert.Matches(@"ALTER TABLE app\." + table + @" FORCE ROW LEVEL SECURITY;", sql);
        Assert.Matches(@"CREATE POLICY ww_tenant_isolation ON app\." + table + @" AS PERMISSIVE FOR ALL TO ww_app USING \(org_id = NULLIF\(current_setting\('app\.org_id', true\), ''\)::uuid\) WITH CHECK \(org_id = NULLIF\(current_setting\('app\.org_id', true\), ''\)::uuid\);", sql);
        Assert.Matches(@"REVOKE ALL ON app\." + table + @" FROM PUBLIC;", sql);
    }

    [Theory] // INV-01-AC7 / section 1: no DELETE (nor TRUNCATE, nor ALL) is granted on any M061 table; tg_reject_delete stops a role that bypasses the grants
    [MemberData(nameof(Tables))]
    public void INV01_AC7_GivenM061_WhenGrantsRead_ThenNoDeleteGrant(string table)
    {
        var sql = M061;
        var grants = Regex.Matches(sql, @"GRANT ([A-Z, ]+) ON (?:TABLE )?app\." + table + @" TO ww_app;").Select(m => m.Groups[1].Value).ToList();
        Assert.True(grants.Count >= 1, $"app.{table} is granted to ww_app");
        Assert.All(grants, g => Assert.DoesNotMatch(@"\b(DELETE|TRUNCATE|ALL)\b", g));
        Assert.Matches(@"CREATE TRIGGER tg_reject_delete BEFORE DELETE ON app\." + table + @"\b", sql);
    }

    [Theory] // section 1: composite primary key leading with org_id; the id column is UUIDv7-checked
    [MemberData(nameof(Tables))]
    public void Section1_GivenM061_WhenTableRead_ThenPrimaryKeyLeadsWithOrgIdAndIdIsUuidV7(string table)
    {
        var sql = M061;
        var block = TableBlock(sql, table);
        var inline = Regex.Match(block, @"PRIMARY KEY \(([^)]*)\)");
        var pk = inline.Success ? inline.Groups[1].Value : Regex.Match(sql, @"ALTER TABLE app\." + table + @" ADD CONSTRAINT \w+ PRIMARY KEY \(([^)]*)\)").Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(pk), $"app.{table} has a primary key");
        Assert.StartsWith("org_id,", pk.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Matches(@"(?m)^\s*org_id uuid NOT NULL", block);
        Assert.Matches(@"(?m)^\s*id uuid CHECK \(uuid_extract_version\(id\) = 7\)", block);
    }

    [Fact] // A1 / section 1: part_line_review is append-only: ww_app SELECT, INSERT only; no updated_at / row_version column
    public void A1_GivenM061_WhenPartLineReviewRead_ThenSelectInsertOnly()
    {
        var sql = M061;
        var grants = Regex.Matches(sql, @"GRANT ([A-Z, ]+) ON (?:TABLE )?app\.part_line_review TO ww_app;").Select(m => m.Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal)).ToList();
        Assert.Equal(["SELECT,INSERT"], grants);
        var block = TableBlock(sql, "part_line_review");
        Assert.DoesNotMatch(@"(?m)^\s*(row_version|updated_at|updated_by)\b", block);
        Assert.Matches(@"'linked'\s*,\s*'created'\s*,\s*'dismissed'", block);
    }

    [Fact] // section 1: part_alternate refuses a part as its own alternate, limits direction to one_way|both, and keeps one live row per unordered pair (least/greatest partial unique)
    public void Section1_GivenM061_WhenAlternateRead_ThenSelfCheckDirectionAndUnorderedUnique()
    {
        var sql = M061;
        var block = TableBlock(sql, "part_alternate");
        Assert.Matches(@"part_id\s*<>\s*alternate_part_id", sql);
        Assert.Matches(@"'one_way'\s*,\s*'both'", block);
        Assert.Matches(@"UNIQUE INDEX \w+ ON app\.part_alternate \(\s*org_id,\s*least\(part_id,\s*alternate_part_id\),\s*greatest\(part_id,\s*alternate_part_id\)\)\s*WHERE removed_at IS NULL", sql);
    }

    [Fact] // section 1: stock_transfer_line refuses the same bin both ends; quantity_shipped > 0; stock_transfer state is draft|in_transit|received|cancelled
    public void Section1_GivenM061_WhenTransferRead_ThenBinCheckQuantityAndStates()
    {
        var sql = M061;
        Assert.Matches(@"from_bin_id\s*<>\s*to_bin_id", sql);
        Assert.Matches(@"quantity_shipped numeric\(18,\s?4\)[^\n]*> 0", TableBlock(sql, "stock_transfer_line"));
        Assert.Matches(@"'draft'\s*,\s*'in_transit'\s*,\s*'received'\s*,\s*'cancelled'", TableBlock(sql, "stock_transfer"));
    }

    [Fact] // section 1: work_order_part_line gains unit_id, storeroom_id, reserve_requested, substitution and review columns (review_state none|open|linked|created|dismissed, default none) and line_cost_usd; pm_part_line gains unit_id
    public void Section1_GivenM061_WhenPartLineColumnsRead_ThenAdded()
    {
        var sql = M061;
        foreach (var col in new[] { "unit_id", "storeroom_id", "reserve_requested", "substitution_reason", "substitution_approved_by", "review_state", "review_decided_by", "review_reason", "line_cost_usd" })
            Assert.Matches(@"ALTER TABLE app\.work_order_part_line ADD COLUMN " + col + @"\b", sql);
        Assert.Matches(@"ALTER TABLE app\.work_order_part_line ADD COLUMN review_state text[^;]*DEFAULT 'none'", sql);
        Assert.Matches(@"'none'\s*,\s*'open'\s*,\s*'linked'\s*,\s*'created'\s*,\s*'dismissed'", sql);
        Assert.Matches(@"ALTER TABLE app\.pm_part_line ADD COLUMN unit_id\b", sql);
    }

    [Fact] // INV-01-AC6 / CO-1-AC5: M061 uses no double precision, real or float type; detector control: numeric(18,4) is present
    public void INV01_AC6_GivenM061_WhenScanned_ThenNoFloatingPointSqlType()
    {
        var noStrings = Regex.Replace(M061, "'[^']*'", "''");
        Assert.DoesNotMatch(new Regex(@"\b(double precision|real|float4|float8|float)\b", RegexOptions.IgnoreCase), noStrings);
        Assert.Matches(@"numeric\(18,\s?4\)", M061);
    }

    // ============================================================================ 2. audit registry

    [Fact] // section 3: every ExecutionEvents constant is workorders.entity.transition (three segments, lower snake) and unique; the R2 part line names exist
    public void Section3_GivenExecutionEvents_WhenReflected_ThenThreeSegmentsAndR2NamesPresent()
    {
        var t = FindType("ExecutionEvents", "Wrenchwell.Modules.Work.Contracts");
        Assert.True(t is not null, "ExecutionEvents exists (Wrenchwell.Modules.Work.Contracts)");
        var values = Consts(t!).Select(c => c.Value).ToList();

        Assert.All(R2PartLineEvents, n => Assert.Contains(n, values));
        Assert.All(values, v => Assert.Matches(@"^workorders\.[a-z]+(_[a-z]+)*\.[a-z]+(_[a-z]+)*$", v));
        Assert.Equal(values.Count, values.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact] // registry rule: every R2 InventoryEvents name is a constant AND is written by product code (InventoryEvents.Field) outside the constants class; no stray literal of an R2 name
    public void Section3_GivenBackendSource_WhenScanned_ThenEveryR2InventoryEventIsUsed()
    {
        var t = FindType("InventoryEvents", "Wrenchwell.Modules.Inventory.Contracts", "Wrenchwell.Modules.Inventory");
        Assert.True(t is not null, "InventoryEvents exists");
        var consts = Consts(t!).Where(c => R2InventoryEvents.Contains(c.Value)).ToList();
        Assert.Equal(R2InventoryEvents.Length, consts.Count);
        var files = SourceFiles(Src).Select(f => (Path: f, Text: File.ReadAllText(f))).Where(f => !Regex.IsMatch(f.Text, @"\bclass\s+InventoryEvents\b")).ToList();

        var unused = consts.Where(c => !files.Any(f => Regex.IsMatch(f.Text, @"\bInventoryEvents\." + c.Field + @"\b"))).Select(c => c.Value).ToList();
        Assert.True(unused.Count == 0, "R2 audit names never written by product code: " + string.Join(", ", unused));
        var strays = files.SelectMany(f => R2InventoryEvents.Where(n => f.Text.Contains('"' + n + '"', StringComparison.Ordinal)).Select(n => $"{Path.GetRelativePath(Src, f.Path)}: {n}")).ToList();
        Assert.True(strays.Count == 0, "R2 audit literals outside InventoryEvents: " + string.Join("; ", strays));
    }

    // ============================================================================ 3. routes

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

    private const string Param = @"/\{[A-Za-z]+(:guid)?\}";
    private const string Wo = "^/api/v1/work-orders" + Param + "/part-lines" + Param;
    private const string Pt = "^/api/v1/parts" + Param;
    private const string Rv = "^/api/v1/inventory/review";
    private const string Tr = "^/api/v1/inventory/transfers";

    private static readonly string[] PartLineActions = ["reserve", "unreserve", "issue", "return", "substitute", "not-used"];

    public static TheoryData<string, string, string, string> Routes()
    {
        var d = new TheoryData<string, string, string, string>();
        foreach (var a in PartLineActions) d.Add("POST", Wo + "/" + a + "$", "work_orders", "view"); // Developer correction: the part-line routes keep the Run 3 gate (view) and the service checks execute OR edit at the order site (a Planner reserves with edit; contract section 3)
        d.Add("GET", Rv + "$", "inventory", "edit");
        d.Add("POST", Rv + Param + "/link$", "inventory", "edit");
        d.Add("POST", Rv + Param + "/dismiss$", "inventory", "edit");
        d.Add("POST", Pt + "/alternates$", "inventory", "edit");
        d.Add("POST", Pt + "/alternates" + Param + "/approve$", "inventory", "edit");
        d.Add("POST", Pt + "/alternates" + Param + "/remove$", "inventory", "edit");
        d.Add("PUT", Pt + "/suitability$", "inventory", "edit");
        d.Add("POST", Pt + "/suitability" + Param + "/clear$", "inventory", "edit");
        d.Add("POST", Pt + "/attachments$", "inventory", "edit");
        d.Add("POST", Pt + "/attachments" + Param + "/remove$", "inventory", "edit");
        d.Add("GET", Pt + "/attachments" + Param + "/content$", "inventory", "view");
        d.Add("POST", Tr + "$", "inventory", "transfer");
        d.Add("POST", Tr + Param + "/ship$", "inventory", "transfer");
        d.Add("POST", Tr + Param + "/receive$", "inventory", "transfer");
        d.Add("POST", Tr + Param + "/cancel$", "inventory", "transfer");
        return d;
    }

    [Theory] // section 3, 4, 7: each R2 route exists once, is not public and carries Requires(area, verb)
    [MemberData(nameof(Routes))]
    public async Task Section3_GivenApiHost_WhenR2RouteEnumerated_ThenExistsOnceWithContractPermission(string method, string pattern, string area, string action)
    {
        var e = (await EndpointsAsync()).Where(x => Regex.IsMatch(Raw(x), pattern) && Is(x, method)).ToList();

        Assert.True(e.Count == 1, $"{method} {pattern} exists once ({e.Count}: {string.Join(", ", e.Select(Raw))})");
        Assert.Null(e[0].Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
        Assert.True(EndpointMetadataTests.HasAccessMarker(e[0]), $"{method} {pattern} carries an access marker");
        var perm = e[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(perm is not null, $"{method} {pattern} carries Requires({area}, {action})");
        Assert.Equal(area, perm!.Area);
        Assert.Equal(action, perm.Action);
    }

    [Fact] // section 3 / 7: every stock-changing part line route (reserve, unreserve, issue, return, substitute, not-used) and transfer ship/receive/cancel carries the operation-id marker; control: GET part-lines does not
    public async Task Section3_GivenApiHost_WhenStockChangingRoutesEnumerated_ThenOperationIdMarkerOnEach()
    {
        var endpoints = await EndpointsAsync();
        var stock = endpoints.Where(x => Is(x, "POST") && (Regex.IsMatch(Raw(x), Wo + "/(" + string.Join("|", PartLineActions) + ")$")
            || Regex.IsMatch(Raw(x), Tr + Param + "/(ship|receive|cancel)$"))).ToList();

        Assert.True(stock.Count == PartLineActions.Length + 3, $"the stock-changing routes exist ({string.Join(", ", stock.Select(Raw))})");
        var missing = stock.Where(x => !HasOperationIdMarker(x)).Select(Raw).ToList();
        Assert.True(missing.Count == 0, "stock-changing routes without the operation-id marker: " + string.Join(", ", missing));
        var reads = endpoints.Where(x => Is(x, "GET") && Regex.IsMatch(Raw(x), "^/api/v1/work-orders" + Param + "/part-lines$")).ToList();
        Assert.NotEmpty(reads);
        Assert.All(reads, r => Assert.False(HasOperationIdMarker(r), "a read route needs no operation id"));
    }

    [Fact] // INV-01-AC7: still no DELETE route under /inventory or /parts after R2 (remove, clear and cancel are POSTs)
    public async Task INV01_AC7_GivenApiHost_WhenR2RoutesEnumerated_ThenNoDelete()
    {
        var endpoints = (await EndpointsAsync()).Where(x => Regex.IsMatch(Raw(x), "^/api/v1/(inventory|parts)(/|$)")).ToList();
        Assert.Contains(endpoints, x => Regex.IsMatch(Raw(x), Tr)); // detector control: the R2 routes exist
        Assert.DoesNotContain(endpoints, x => Is(x, "DELETE"));
    }

    // ============================================================================ 4. the parts port

    private static readonly Regex PartsPortImpl = new(@"\b(?:class|record)\s+(\w+)\b[^{;]*:\s*[^{;]*\b(?:[\w.]+\.)?IPmPartsEvents\b", RegexOptions.Compiled);

    [Fact] // section 5: outside the Scheduling.Contracts project, IPmPartsEvents is implemented by NoPmPartsEvents and at most ONE other class, InventoryPmPartsEvents in Wrenchwell.Modules.Inventory
    public void Section5_GivenSources_WhenScannedForPartsPortImplementations_ThenOnlyTheInventoryAdapterBesidesTheNoOp()
    {
        static string ProjectOf(string f) => Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        var hits = SourceFiles(Src).Where(f => !ProjectOf(f).EndsWith(".Contracts", StringComparison.Ordinal))
            .SelectMany(f => PartsPortImpl.Matches(File.ReadAllText(f)).Select(m => (Name: m.Groups[1].Value, Project: ProjectOf(f))))
            .ToList();
        Assert.Contains(hits, h => h.Name == "NoPmPartsEvents" || h.Name == "InventoryPmPartsEvents"); // detector control

        var others = hits.Where(h => h.Name != "NoPmPartsEvents").ToList();
        Assert.True(others.Count == 1, "one real parts adapter: " + string.Join(", ", others.Select(o => $"{o.Project}/{o.Name}")));
        Assert.Equal(("InventoryPmPartsEvents", "Wrenchwell.Modules.Inventory"), (others[0].Name, others[0].Project));
    }

    [Theory] // detector control for the parts port scan
    [InlineData("public sealed class InventoryPmPartsEvents(AppDbContext db) : IPmPartsEvents { }", 1)]
    [InlineData("sealed class X : Base, Wrenchwell.Modules.Scheduling.Contracts.IPmPartsEvents { }", 1)]
    [InlineData("class Y { IPmPartsEvents parts; }", 0)]
    public void Section5_GivenProbeSource_WhenScanned_ThenFlagged(string source, int expected) => Assert.Equal(expected, PartsPortImpl.Matches(source).Count);

    // ============================================================================ 5. catalog and lock file

    [Theory] // CO-1-AC8 (G1, NC-4): SchemaCatalogExtras lists every M061 table with its migration group and a non-null org_id
    [MemberData(nameof(Tables))]
    public void CO1_AC8_GivenSchemaCatalogExtras_WhenRead_ThenM061TableListed(string table)
    {
        var fact = SchemaCatalogExtras.Tables.SingleOrDefault(t => t.Schema == "app" && t.Table == table);
        Assert.True(fact is not null, $"SchemaCatalogExtras lists app.{table}");
        Assert.Equal("M061", fact!.Group);
        Assert.True(fact.HasOrgId && fact.OrgIdNotNull, $"app.{table} carries a non-null org_id");
    }

    [Fact] // CO-1-AC10: migrations.lock.json lists M061 and Migrations.cs carries its class
    public void CO1_AC10_GivenLockFile_WhenRead_ThenM061Listed()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        var keys = doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("Wrenchwell.Data.Migrations.Sql.M061_InventoryContext.sql", keys);
        var migrations = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs"));
        Assert.Contains("[Migration(\"20261107000061_M061_InventoryContext\")]", migrations, StringComparison.Ordinal);
    }
}
