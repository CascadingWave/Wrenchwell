using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 9 round R2 (records, retention, corrections: PEN-13 to PEN-18, AM-11, AM-12, AM-15, AM-16, AM-17, AM-21) structural checks, red first
/// (QA). Every scanner has a planted control proving it can fail. QA decisions (each lives here once):
/// S1. Events (spec 7 with K515, K516): the 17 names are string constants of PackRecordEvents (Retention.Contracts; the floor and the anchored
///     stamp may instead live in a RetentionEvents class there), AttributeEvents (Assets.Contracts, K516), InventoryEvents.PackPosted and
///     SiteCalendarEvents.TimeZoneCorrected ("scheduling.sitetimezone.corrected", K515), each backticked in docs/audit/event-catalog.md.
///     Classes are found by name so the project compiles before they exist.
/// S2. Migrations M089 to M093 (spec 2.1 to 2.5, one per part A to E), each registered in Migrations.cs and the lock file, additive. The table
///     checks read the concatenated SQL of every migration from M089 on (the Developer may order the parts differently).
/// S3. Routes (spec 5, K514, K525): the 19 new routes carry .Requires(area, verb); POST /pack-records and POST /inventory/stock/issue carry
///     .RequiresOperationId(). QA reading (spec-accuracy finding): no generic stock issue route exists today; the typed issue of PEN-18-AC1 is
///     read as a new POST /inventory/stock/issue (inventory.issue).
/// S4. "No literal type code in the pack addenda rule": in the pack record service files (Wrenchwell.Modules.Retention, PackRecord*.cs), no
///     string literal that is a registered record type code (system-seed record_types) or starts with "test_pack" is compared (==, !=, case,
///     is); the files use IRecordSeal.
/// S5. Audit rows follow the longest covered record (PEN-15-AC6): no source file (backend/src *.cs, *.sql) contains DELETE FROM audit.audit_event,
///     DROP TABLE audit, or DETACH PARTITION unless it also calls rules.audit_covered_until; the function is created by a migration from M089 on.
/// S6. AM doc scans read the repo module rows, the whole entry files and the one Run 9 log docs/requirements/run9-amendment-log.md (the
///     entries name "run9-amendment-changelog.md"; the R1 tests and the trigger spec use run9-amendment-log.md: QA follows the existing log,
///     spec-accuracy finding). "Earlier text unchanged" = a fragment of the CURRENT repo row and entry is still present (the repo rows differ
///     from the K "before" text in formatting).
/// S7. pack_records area in the five places (K525, conventions 5): Areas constant, AreaActions, system-seed permission_areas and area_actions,
///     TenantProvisioning grants (Administrator all five verbs; Supervisor, Planner and Auditor view; Technician, Operator, Storeroom and
///     Requester none) and UpgradeAreas.
/// </summary>
public sealed class Run9RoundR2Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string StripSql(string sql) => Regex.Replace(sql.Replace("\r\n", "\n", StringComparison.Ordinal), @"--[^\n]*", string.Empty);

    private static readonly string[] Excluded = ["bin", "obj"];

    private static IEnumerable<string> SourceFiles(params string[] patterns) =>
        patterns.SelectMany(p => Directory.EnumerateFiles(Src, p, SearchOption.AllDirectories))
            .Where(f => !Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    private static string Catalog => File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));

    private static List<string> Consts(Type t) =>
        [.. t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!)];

    private static Type? TypeIn(string assembly, string name)
    {
        var asm = Assembly.Load(new AssemblyName(assembly));
        return asm.GetTypes().FirstOrDefault(t => t.Name == name);
    }

    // ============================================================================ S1: events

    public static TheoryData<string, string> R2Events() => new()
    {
        { "records.packrecord.created", "PackRecordEvents" },
        { "records.packrecord.updated", "PackRecordEvents" },
        { "records.packrecord.status_changed", "PackRecordEvents" },
        { "records.packrecord.closed", "PackRecordEvents" },
        { "records.packrecord.reopened", "PackRecordEvents" },
        { "records.packaddendum.added", "PackRecordEvents" },
        { "records.packsignature.signed", "PackRecordEvents" },
        { "records.signaturelevel.set", "PackRecordEvents" },
        { "records.signaturelevel.proposed", "PackRecordEvents" },
        { "records.signaturelevel.approved", "PackRecordEvents" },
        { "records.retentionfloor.acknowledged", "PackRecordEvents|RetentionEvents" },
        { "records.retentionstamp.anchored", "PackRecordEvents|RetentionEvents" },
        { "records.attribute.changed", "AttributeEvents" },
        { "records.attribute.corrected", "AttributeEvents" },
        { "records.attribute.recomputed", "AttributeEvents" },
        { "scheduling.sitetimezone.corrected", "SiteCalendarEvents" },
        { "inventory.stock.packposted", "InventoryEvents" },
    };

    private static readonly Dictionary<string, string> AssemblyOf = new(StringComparer.Ordinal)
    {
        ["PackRecordEvents"] = "Wrenchwell.Modules.Retention.Contracts",
        ["RetentionEvents"] = "Wrenchwell.Modules.Retention.Contracts",
        ["AttributeEvents"] = "Wrenchwell.Modules.Assets.Contracts",
        ["SiteCalendarEvents"] = "Wrenchwell.Modules.Tenancy.Contracts",
        ["InventoryEvents"] = "Wrenchwell.Modules.Inventory.Contracts",
    };

    /// <summary>The event-catalog scan (S1): the name is a three-segment lower-case name, a constant of one of the classes, and backticked in the catalog.</summary>
    public static List<string> EventFindings(string name, IReadOnlyDictionary<string, List<string>> constsByClass, string[] classes, string catalog)
    {
        var f = new List<string>();
        if (!Regex.IsMatch(name, @"^[a-z]+\.[a-z]+(_[a-z]+)*\.[a-z]+(_[a-z]+)*$")) f.Add($"{name} is not module.entity.transition");
        if (!classes.Any(c => constsByClass.TryGetValue(c, out var v) && v.Contains(name))) f.Add($"{name} is not a constant of {string.Join(" or ", classes)}");
        if (!catalog.Contains($"`{name}`", StringComparison.Ordinal)) f.Add($"{name} is not backticked in docs/audit/event-catalog.md");
        return f;
    }

    [Theory] // spec 7 (K515, K516) / RS audit: each R2 event is a constant of its class and backticked in the event catalog (red until R2)
    [MemberData(nameof(R2Events))]
    public void R2_Events_GivenNewEvent_WhenScanned_ThenConstantAndCatalogued(string name, string classes)
    {
        var names = classes.Split('|');
        var consts = names.ToDictionary(c => c, c => TypeIn(AssemblyOf[c], c) is { } t ? Consts(t) : [], StringComparer.Ordinal);
        var f = EventFindings(name, consts, names, Catalog);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // S1 control: an invented name is reported (not a constant, not catalogued); a catalogued constant of a planted class passes; the Run 4 zone name is still catalogued
    public void R2_Events_Control_GivenPlantedNames_WhenScanned_ThenReported()
    {
        var planted = new Dictionary<string, List<string>> { ["PackRecordEvents"] = ["records.packrecord.created"] };
        var f = EventFindings("records.qa.no_such_event", planted, ["PackRecordEvents"], "`records.packrecord.created`");
        Assert.Contains("records.qa.no_such_event is not a constant of PackRecordEvents", f);
        Assert.Contains("records.qa.no_such_event is not backticked in docs/audit/event-catalog.md", f);
        Assert.Empty(EventFindings("records.packrecord.created", planted, ["PackRecordEvents"], "| `records.packrecord.created` |"));
        Assert.Contains("Bad.Name is not module.entity.transition", EventFindings("Bad.Name", planted, ["PackRecordEvents"], string.Empty));
        Assert.Contains("`scheduling.sitetimezone.changed`", Catalog, StringComparison.Ordinal);
        Assert.Contains(SiteCalendarEvents.TimeZoneChanged, Consts(typeof(SiteCalendarEvents)));
    }

    [Fact] // K516 / K515: AttributeEvents lives in Assets.Contracts with exactly the three records.attribute.* names; SiteCalendarEvents has TimeZoneCorrected = scheduling.sitetimezone.corrected (red until R2)
    public void R2_Events_GivenNewClasses_WhenRead_ThenNamedAsForked()
    {
        var attr = TypeIn("Wrenchwell.Modules.Assets.Contracts", "AttributeEvents");
        Assert.True(attr is not null, "Wrenchwell.Modules.Assets.Contracts has a class AttributeEvents (K516)");
        Assert.Equal(["records.attribute.changed", "records.attribute.corrected", "records.attribute.recomputed"], Consts(attr!).Order(StringComparer.Ordinal).ToArray());
        var corrected = typeof(SiteCalendarEvents).GetField("TimeZoneCorrected", BindingFlags.Public | BindingFlags.Static);
        Assert.True(corrected is not null, "SiteCalendarEvents.TimeZoneCorrected exists (K515)");
        Assert.Equal("scheduling.sitetimezone.corrected", (string)corrected!.GetRawConstantValue()!);
    }

    // ============================================================================ S2: migrations M089 to M093

    private static Dictionary<string, string> LockEntries()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        return doc.RootElement.GetProperty("migrations").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.Ordinal);
    }

    private static string? MigrationFile(int n) => Directory.GetFiles(SqlDir, $"M{n:000}_*.sql").SingleOrDefault();

    /// <summary>The comment-free SQL of every migration from M089 on (S2).</summary>
    private static string R2Sql()
    {
        var files = Directory.GetFiles(SqlDir, "M*.sql").Where(f => int.TryParse(Path.GetFileName(f)[1..4], out var n) && n >= 89).Order(StringComparer.Ordinal).ToList();
        Assert.True(files.Count > 0, "Migrations/Sql has migrations from M089 on (R2)");
        return string.Join("\n", files.Select(f => StripSql(File.ReadAllText(f))));
    }

    [Theory] // S2: M089 (A pack records), M090 (B floor and anchors), M091 (C signature level), M092 (D attributes, zone kinds), M093 (E pack transaction types): one file each, registered in Migrations.cs and the lock file, additive (no DROP TABLE or COLUMN, no RENAME)
    [InlineData(89)]
    [InlineData(90)]
    [InlineData(91)]
    [InlineData(92)]
    [InlineData(93)]
    public void R2_GivenMigration_WhenRead_ThenRegisteredLockedAndAdditive(int n)
    {
        var file = MigrationFile(n);
        Assert.True(file is not null, $"Migrations/Sql/M{n:000}_*.sql exists (one file)");
        var name = Path.GetFileNameWithoutExtension(file!);
        Assert.Matches($@"\[Migration\(""\d{{8}}0000{n:00}_{Regex.Escape(name)}""\)\]", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")));
        Assert.True(LockEntries().ContainsKey("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(file)), $"migrations.lock.json has the M{n:000} entry");
        Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN)\b|\bRENAME\s+(COLUMN|TO)\b", StripSql(File.ReadAllText(file!)));
    }

    /// <summary>The conventions of a new org-owned table (spec 2): org_id NOT NULL, UUIDv7 CHECK, key (org_id, id), RLS enabled and forced with ww_tenant_isolation, PUBLIC revoked, no DELETE grant.</summary>
    public static List<string> TableFindings(string sql, string schema, string table)
    {
        var f = new List<string>();
        var q = $@"{schema}\.{table}";
        var m = Regex.Match(sql, $@"(?is)CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?{q}\s*\(.*?\);");
        if (!m.Success) return [$"no CREATE TABLE {schema}.{table}"];
        var create = m.Value;
        if (!Regex.IsMatch(create, @"(?i)org_id\s+uuid\s+NOT\s+NULL")) f.Add("org_id uuid NOT NULL");
        if (!Regex.IsMatch(create, @"(?i)uuid_extract_version\(\s*id\s*\)\s*=\s*7")) f.Add("UUIDv7 CHECK");
        if (!Regex.IsMatch(sql, $@"(?is)(CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?{q}\s*\(.*?PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\))|(ALTER\s+TABLE\s+{q}\s+ADD\s+CONSTRAINT\s+\w+\s+PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\))")) f.Add("PRIMARY KEY (org_id, id)");
        if (!Regex.IsMatch(sql, $@"(?i)ALTER\s+TABLE\s+{q}\s+ENABLE\s+ROW\s+LEVEL\s+SECURITY")) f.Add("ENABLE RLS");
        if (!Regex.IsMatch(sql, $@"(?i)ALTER\s+TABLE\s+{q}\s+FORCE\s+ROW\s+LEVEL\s+SECURITY")) f.Add("FORCE RLS");
        if (!Regex.IsMatch(sql, $@"(?is)CREATE\s+POLICY\s+ww_tenant_isolation\s+ON\s+{q}\b")) f.Add("policy ww_tenant_isolation");
        if (!Regex.IsMatch(sql, $@"(?i)REVOKE\s+ALL\s+ON\s+(TABLE\s+)?{q}\s+FROM\s+PUBLIC")) f.Add("REVOKE ALL FROM PUBLIC");
        if (Regex.IsMatch(sql, $@"(?is)GRANT\s[^;]*\bDELETE\b[^;]*\b{q}\b")) f.Add("a DELETE grant");
        return f;
    }

    [Theory] // spec 2 / conventions: each of the 8 new tables follows the org-owned table conventions
    [InlineData("app", "pack_record")]
    [InlineData("app", "pack_record_addendum")]
    [InlineData("app", "record_signature")]
    [InlineData("rules", "retention_acknowledgment")]
    [InlineData("app", "record_type_signature_level")]
    [InlineData("app", "attribute_definition")]
    [InlineData("app", "attribute_value_history")]
    [InlineData("app", "pack_transaction_type")]
    public void R2_GivenNewTable_WhenRead_ThenForceRlsKeyUuid7NoDelete(string schema, string table)
    {
        var f = TableFindings(R2Sql(), schema, table);
        Assert.True(f.Count == 0, $"{schema}.{table}: " + string.Join("; ", f));
    }

    [Fact] // S2 control: the table matcher reports a planted table without RLS and with a DELETE grant, in either schema
    public void R2_Control_GivenPlantedTable_WhenMatched_ThenFindings()
    {
        const string planted = "CREATE TABLE rules.retention_acknowledgment (org_id uuid NOT NULL, id uuid NOT NULL, PRIMARY KEY (org_id, id));\nGRANT SELECT, INSERT, DELETE ON rules.retention_acknowledgment TO ww_app;";
        var f = TableFindings(planted, "rules", "retention_acknowledgment");
        Assert.Contains("FORCE RLS", f);
        Assert.Contains("a DELETE grant", f);
        Assert.Contains("UUIDv7 CHECK", f);
        Assert.Equal(["no CREATE TABLE app.retention_acknowledgment"], TableFindings(planted, "app", "retention_acknowledgment"));
    }

    [Fact] // spec 2.1 (PEN-13, D9, K520): rules.record_type gains fields_schema, status_list, signature_level, pack_code; record_signature has the human actor CHECK, the part11 method CHECK, a 32-byte hash, hash_alg default sha256-jcs, and an INSERT trigger refusing a signer other than the creating person; the addendum table is append-only
    public void R2_A_GivenPackRecordMigration_WhenRead_ThenCatalogColumnsAndSignatureBackstops()
    {
        var sql = R2Sql();
        foreach (var col in new[] { "fields_schema", "status_list", "signature_level", "pack_code" })
            Assert.Matches($@"(?is)ALTER\s+TABLE\s+rules\.record_type\b[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{col}\b", sql);
        foreach (var col in new[] { "record_version", "sealed_regulated", "closed_at", "closed_by", "fields", "asset_id", "location_node_id" })
            Assert.Matches($@"(?is)CREATE\s+TABLE\s+app\.pack_record\s*\([^;]*\b{col}\b", sql);
        Assert.Matches(@"(?is)actor_kind\s*=\s*'human'", sql);
        Assert.Matches(@"(?is)ck_record_signature_part11_method\b[^;]*credential_and_second_factor", sql);
        Assert.Matches(@"(?is)CREATE\s+TABLE\s+app\.record_signature\s*\([^;]*octet_length\s*\(\s*record_hash\s*\)\s*=\s*32", sql);
        Assert.Matches(@"(?is)CREATE\s+TABLE\s+app\.record_signature\s*\([^;]*hash_alg\s+text\s+(NOT\s+NULL\s+)?DEFAULT\s+'sha256-jcs'", sql);
        Assert.Matches(@"(?is)CREATE\s+TRIGGER\s+\w+\s+BEFORE\s+INSERT\s+ON\s+app\.record_signature\b", sql);
        Assert.Matches(@"(?is)signer_user_id\s*(<>|IS\s+DISTINCT\s+FROM)\s*NEW\.created_by|NEW\.signer_user_id\s*(<>|IS\s+DISTINCT\s+FROM)\s*NEW\.created_by", sql);
        Assert.Matches(@"(?is)CREATE\s+UNIQUE\s+INDEX\s+\w+\s+ON\s+app\.pack_record_addendum\s*(USING\s+\w+\s*)?\(\s*org_id\s*,\s*pack_record_id\s*,\s*seq\s*\)|UNIQUE\s*\(\s*org_id\s*,\s*pack_record_id\s*,\s*seq\s*\)", sql);
    }

    [Fact] // spec 2.2 (PEN-15, PEN-16, D20): retention_policy gains the floor and anchor columns with their CHECKs; rules.audit_covered_until exists; the monotonic stamp trigger is not replaced
    public void R2_B_GivenRetentionMigration_WhenRead_ThenFloorAnchorColumnsAndCoveredFunction()
    {
        var sql = R2Sql();
        foreach (var col in new[] { "source_floor_value", "source_floor_unit", "anchor_event_b", "anchor_link_relation", "anchor_link_relation_b" })
            Assert.Matches($@"(?is)ALTER\s+TABLE\s+rules\.retention_policy\b[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{col}\b", sql);
        Assert.Matches(@"(?is)CHECK\s*\([^;]*source_floor_value[^;]*'pack_default'", sql);
        Assert.Matches(@"(?is)CHECK\s*\([^;]*'linked_record_event'[^;]*anchor_link_relation", sql);
        Assert.Matches(@"(?is)CHECK\s*\([^;]*'later_of'[^;]*anchor_event_b", sql);
        Assert.Matches(@"(?is)CREATE\s+(OR\s+REPLACE\s+)?FUNCTION\s+rules\.audit_covered_until\s*\(", sql);
        Assert.DoesNotMatch(@"(?is)(CREATE\s+(OR\s+REPLACE\s+)?FUNCTION|DROP\s+(FUNCTION|TRIGGER))\s+[^;]*tg_retention_stamp_monotonic", sql);
        Assert.Matches(@"(?is)CREATE\s+UNIQUE\s+INDEX\s+\w+\s+ON\s+rules\.retention_acknowledgment\s*(USING\s+\w+\s*)?\(\s*org_id\s*,\s*policy_id\s*\)|UNIQUE\s*\(\s*org_id\s*,\s*policy_id\s*\)", sql);
    }

    [Fact] // spec 2.3 / 2.4 / 2.5 (PEN-14, PEN-17, PEN-18, D22): level unique per type and date; attribute history unique supersedes_id; site_timezone_history.edit_kind; stock_transaction.pack_transaction_type_id with the check trigger replaced by CREATE OR REPLACE (M067 pattern)
    public void R2_CDE_GivenLevelAttributeAndStockMigrations_WhenRead_ThenKeysAndReplacedCheck()
    {
        var sql = R2Sql();
        Assert.Matches(@"(?is)(UNIQUE\s*\(|CREATE\s+UNIQUE\s+INDEX\s+\w+\s+ON\s+app\.record_type_signature_level\s*(USING\s+\w+\s*)?\()\s*org_id\s*,\s*record_type_id\s*,\s*effective_from\s*\)", sql);
        Assert.Matches(@"(?is)(UNIQUE\s*\(|CREATE\s+UNIQUE\s+INDEX\s+\w+\s+ON\s+app\.attribute_value_history\s*(USING\s+\w+\s*)?\()\s*org_id\s*,\s*supersedes_id\s*\)", sql);
        Assert.Matches(@"(?is)ALTER\s+TABLE\s+app\.site_timezone_history\b[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?edit_kind\s+text\s+NOT\s+NULL\s+DEFAULT\s+'changed'", sql);
        Assert.Matches(@"(?is)ALTER\s+TABLE\s+app\.stock_transaction\b[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?pack_transaction_type_id\s+uuid", sql);
        Assert.Matches(@"(?is)CREATE\s+OR\s+REPLACE\s+FUNCTION\s+app\.tg_stock_transaction_check\s*\(", sql);
        Assert.Matches(@"(?is)ck_stock_transaction_pack_reversal", sql);
        Assert.DoesNotMatch(@"(?is)DROP\s+CONSTRAINT\s+(IF\s+EXISTS\s+)?ck_stock_transaction_sign\b", sql); // D22: the sign rule is not touched
    }

    // ============================================================================ registration: record types, exemptions

    [Theory] // spec 7 / RS retention: 6 new record types (purge false) in system-seed.json; 2 reference-data exemption rows in docs/audit/table-registration.md
    [InlineData("app.pack_record", true, null)]
    [InlineData("app.pack_record_addendum", true, "pack_record")]
    [InlineData("app.record_signature", true, "pack_record")]
    [InlineData("app.record_type_signature_level", true, null)]
    [InlineData("rules.retention_acknowledgment", true, null)]
    [InlineData("app.attribute_value_history", true, null)]
    [InlineData("app.attribute_definition", false, null)]
    [InlineData("app.pack_transaction_type", false, null)]
    public void R2_GivenNewTable_WhenRegistrationRead_ThenRecordTypeOrExemption(string table, bool recordType, string? follows)
    {
        using var seed = Seed();
        var hit = seed.RootElement.GetProperty("record_types").EnumerateArray().Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == table).ToList();
        var exemption = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "table-registration.md")).Contains($"| `{table}` |", StringComparison.Ordinal);
        if (recordType)
        {
            Assert.True(hit.Count == 1, $"system-seed.json has one record type for {table} (found {hit.Count})");
            Assert.False(hit[0].GetProperty("purge").GetBoolean(), $"{table}: purge false");
            if (follows is not null) Assert.Equal(follows, hit[0].TryGetProperty("follows", out var fo) ? fo.GetString() : null);
            Assert.False(exemption, $"{table}: not also an exemption");
        }
        else
        {
            Assert.Empty(hit);
            Assert.True(exemption, $"docs/audit/table-registration.md has an exemption row for {table}");
        }
    }

    [Fact] // K511 / spec 7: pack types register through the loader, never the system seed: no seeded record type is a test_pack type or carries pack_code; the regulated children of a pack record are regulated
    public void R2_GivenSystemSeed_WhenRead_ThenNoPackTypeSeeded()
    {
        using var seed = Seed();
        var types = seed.RootElement.GetProperty("record_types").EnumerateArray().ToList();
        Assert.True(types.Count > 100, "control: the seed's record types are read");
        Assert.DoesNotContain(types, t => (t.GetProperty("code").GetString() ?? string.Empty).StartsWith("test_pack", StringComparison.Ordinal));
        Assert.DoesNotContain(types, t => t.TryGetProperty("pack_code", out _));
        foreach (var code in new[] { "pack_record_addendum", "record_signature" })
        {
            var t = types.SingleOrDefault(x => x.GetProperty("code").GetString() == code);
            Assert.True(t.ValueKind == JsonValueKind.Object, $"seed has record type {code}");
            Assert.True(t.TryGetProperty("regulated", out var r) && r.GetBoolean(), $"{code}: regulated true");
        }
    }

    // ============================================================================ S3: routes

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

    private static IEnumerable<string> Methods(Endpoint e) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [];

    private const string PackRecordsArea = "pack_records";

    public static TheoryData<string, string, string, string> NewRoutes() => new()
    {
        { "GET", "/api/v1/pack-records/types", PackRecordsArea, Actions.View },
        { "POST", "/api/v1/pack-records", PackRecordsArea, Actions.Create },
        { "GET", "/api/v1/pack-records", PackRecordsArea, Actions.View },
        { "GET", "/api/v1/pack-records/{}", PackRecordsArea, Actions.View },
        { "PATCH", "/api/v1/pack-records/{}", PackRecordsArea, Actions.Edit },
        { "POST", "/api/v1/pack-records/{}/status", PackRecordsArea, Actions.Edit },
        { "POST", "/api/v1/pack-records/{}/sign", PackRecordsArea, Actions.Sign },
        { "POST", "/api/v1/pack-records/{}/reopen", PackRecordsArea, Actions.Administer },
        { "POST", "/api/v1/pack-records/{}/addenda", PackRecordsArea, Actions.Edit },
        { "GET", "/api/v1/pack-records/{}/effective", PackRecordsArea, Actions.View },
        { "GET", "/api/v1/records/record-types/{}/signature-levels", Areas.Records, Actions.View },
        { "POST", "/api/v1/records/record-types/{}/signature-levels", Areas.Records, Actions.Administer },
        { "POST", "/api/v1/records/record-types/{}/signature-levels/{}/approve", Areas.Records, Actions.Approve },
        { "GET", "/api/v1/records/retention/acknowledgments", Areas.Records, Actions.View },
        { "GET", "/api/v1/records/retention/acknowledgments/{}", Areas.Records, Actions.View }, // QA reading: PEN-15-AC5 reads one acknowledgment by id (not in the spec 5 table)
        { "GET", "/api/v1/records/retention/pending-anchors", Areas.Records, Actions.View },
        { "GET", "/api/v1/assets/{}/attributes", Areas.Assets, Actions.View },
        { "GET", "/api/v1/assets/{}/attributes/{}/history", Areas.Assets, Actions.View },
        { "POST", "/api/v1/assets/{}/attributes/{}", Areas.Assets, Actions.Edit },
        { "GET", "/api/v1/inventory/transaction-types", "inventory", Actions.View },
        { "POST", "/api/v1/inventory/stock/issue", "inventory", Actions.Issue },
    };

    [Theory] // spec 5 / K514 / K525 / S3: each new R2 route exists once and carries .Requires(area, verb)
    [MemberData(nameof(NewRoutes))]
    public async Task R2_GivenNewRoute_WhenEnumerated_ThenRequiresAreaAndVerb(string method, string route, string area, string verb)
    {
        var hit = (await EndpointsAsync()).Where(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && Methods(e).Contains(method, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.True(hit.Count == 1, $"{method} {route}: exactly one endpoint, found {hit.Count}");
        var p = hit[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(p is not null, $"{method} {route}: carries .Requires(area, verb)");
        Assert.Equal(area, p!.Area);
        Assert.Equal(verb, p.Action);
    }

    [Theory] // spec 5: the create and the typed stock issue require X-Client-Operation-Id (idempotent retries, PEN-13-AC9, PEN-18-AC5)
    [InlineData("/api/v1/pack-records")]
    [InlineData("/api/v1/inventory/stock/issue")]
    public async Task R2_GivenCreateRoute_WhenEnumerated_ThenRequiresOperationId(string route)
    {
        var hit = (await EndpointsAsync()).SingleOrDefault(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && Methods(e).Contains("POST"));
        Assert.True(hit is not null, $"POST {route} exists");
        Assert.True(hit!.Metadata.Any(m => m.GetType().Name == "RequiresOperationIdAttribute"), $"POST {route} carries .RequiresOperationId()");
    }

    [Fact] // K525 / S3: every route under /api/v1/pack-records requires the pack_records area (never the retention area records); detector control: endpoints are enumerated
    public async Task R2_GivenAllPackRecordRoutes_WhenEnumerated_ThenAllInPackRecordsArea()
    {
        var endpoints = await EndpointsAsync();
        Assert.True(endpoints.Count > 100, "the API endpoints are enumerated");
        var pr = endpoints.Where(e => (e.RoutePattern.RawText ?? string.Empty).StartsWith("/api/v1/pack-records", StringComparison.Ordinal)).ToList();
        Assert.True(pr.Count >= 10, $"the pack-records routes exist ({pr.Count})");
        var wrong = pr.Where(e => e.Metadata.GetMetadata<RequirePermissionAttribute>()?.Area != PackRecordsArea).Select(e => e.RoutePattern.RawText).ToList();
        Assert.True(wrong.Count == 0, "pack-records routes outside the pack_records area: " + string.Join(", ", wrong));
    }

    // ============================================================================ S7: pack_records area in the five places

    private static readonly Dictionary<string, string[]> ExpectedGrants = new(StringComparer.Ordinal)
    {
        [BaselineRoles.Administrator] = ["administer", "create", "edit", "sign", "view"],
        [BaselineRoles.Supervisor] = ["view"],
        [BaselineRoles.Planner] = ["view"],
        [BaselineRoles.Auditor] = ["view"],
        [BaselineRoles.Technician] = [],
        [BaselineRoles.OperatorDriver] = [],
        [BaselineRoles.Storeroom] = [],
        [BaselineRoles.Requester] = [],
    };

    /// <summary>The baseline grants of one area per role, read from TenantProvisioning.Definitions (internal; reflection).</summary>
    public static Dictionary<string, string[]> GrantsOf(string area)
    {
        var t = Assembly.Load(new AssemblyName("Wrenchwell.Modules.Tenancy")).GetTypes().Single(x => x.Name == "TenantProvisioning");
        var defs = (IDictionary)t.GetField("Definitions", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (DictionaryEntry e in defs)
        {
            var grants = (Array)e.Value!.GetType().GetField("Item2")!.GetValue(e.Value)!;
            var verbs = new List<string>();
            foreach (var g in grants)
            {
                if ((string)g!.GetType().GetField("Item1")!.GetValue(g)! != area) continue;
                verbs.AddRange((string[])g.GetType().GetField("Item2")!.GetValue(g)!);
            }

            result[(string)e.Key] = [.. verbs.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        }

        return result;
    }

    [Fact] // K525 / D38 (five places): Areas has "pack_records"; AreaActions lists view, create, edit, sign, administer; system-seed permission_areas and area_actions carry it; TenantProvisioning grants Administrator all, Supervisor/Planner/Auditor view, Technician none; UpgradeAreas carries it
    public void R2_GivenAccessRegistry_WhenRead_ThenPackRecordsAreaInFivePlaces()
    {
        var field = typeof(Areas).GetFields(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(f => f.IsLiteral && (string?)f.GetRawConstantValue() == PackRecordsArea);
        Assert.True(field is not null, "Areas has the constant \"pack_records\"");
        // Run 12 (disclosed amendment, F591): pack_records gains approve (S22, F506), a template-only verb no baseline role holds (F537)
        Assert.Equal(["administer", "approve", "create", "edit", "sign", "view"], AreaActions.Of(PackRecordsArea).Order(StringComparer.Ordinal).ToArray());
        using var seed = Seed();
        Assert.Contains(PackRecordsArea, seed.RootElement.GetProperty("permission_areas").EnumerateArray().Select(a => a.GetString()));
        Assert.True(seed.RootElement.GetProperty("area_actions").TryGetProperty(PackRecordsArea, out var acts), "area_actions lists pack_records");
        Assert.Equal(["administer", "approve", "create", "edit", "sign", "view"], acts.EnumerateArray().Select(a => a.GetString()!).Order(StringComparer.Ordinal).ToArray()); // Run 12 (disclosed amendment, F591)

        var grants = GrantsOf(PackRecordsArea);
        foreach (var (role, verbs) in ExpectedGrants) Assert.True(grants.TryGetValue(role, out var got) && got.SequenceEqual(verbs), $"{role}: pack_records grants [{string.Join(",", verbs)}], got [{string.Join(",", grants.GetValueOrDefault(role) ?? [])}]");
        var t = Assembly.Load(new AssemblyName("Wrenchwell.Modules.Tenancy")).GetTypes().Single(x => x.Name == "TenantProvisioning");
        var upgrade = (string[])t.GetField("UpgradeAreas", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        Assert.Contains(PackRecordsArea, upgrade);
        Assert.DoesNotContain(Actions.Sign, GrantsOf(Areas.Records).GetValueOrDefault(BaselineRoles.Technician) ?? []); // K525: no new grants on the retention area
    }

    [Fact] // S7 control: the grant reader reads a known area (reviews: Supervisor view, create, approve; Technician none)
    public void R2_Control_GivenKnownArea_WhenGrantsRead_ThenMatchesDefinitions()
    {
        var g = GrantsOf(Areas.Reviews);
        Assert.Equal(["approve", "create", "view"], g[BaselineRoles.Supervisor]);
        Assert.Empty(g[BaselineRoles.Technician]);
        Assert.Equal(["administer", "approve", "create", "view"], g[BaselineRoles.Administrator]);
    }

    // ============================================================================ S4: no literal type code in the pack addenda rule

    private static HashSet<string> SeededTypeCodes()
    {
        using var seed = Seed();
        return [.. seed.RootElement.GetProperty("record_types").EnumerateArray().Select(t => t.GetProperty("code").GetString()!)];
    }

    /// <summary>S4: string literals compared (==, !=, case, is) in <paramref name="source"/> that are record type codes or start with "test_pack".</summary>
    public static List<string> LiteralTypeComparisons(string source, ISet<string> codes)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        bool IsCode(LiteralExpressionSyntax l) => l.IsKind(SyntaxKind.StringLiteralExpression) && (codes.Contains(l.Token.ValueText) || l.Token.ValueText.StartsWith("test_pack", StringComparison.Ordinal));
        var found = new List<string>();
        foreach (var b in root.DescendantNodes().OfType<BinaryExpressionSyntax>().Where(b => b.IsKind(SyntaxKind.EqualsExpression) || b.IsKind(SyntaxKind.NotEqualsExpression)))
            found.AddRange(new[] { b.Left, b.Right }.OfType<LiteralExpressionSyntax>().Where(IsCode).Select(l => l.Token.ValueText));
        found.AddRange(root.DescendantNodes().OfType<CaseSwitchLabelSyntax>().Select(c => c.Value).OfType<LiteralExpressionSyntax>().Where(IsCode).Select(l => l.Token.ValueText));
        found.AddRange(root.DescendantNodes().OfType<ConstantPatternSyntax>().Select(c => c.Expression).OfType<LiteralExpressionSyntax>().Where(IsCode).Select(l => l.Token.ValueText));
        found.AddRange(root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(i => i.Expression is MemberAccessExpressionSyntax m && m.Name.Identifier.ValueText is "Equals")
            .SelectMany(i => i.ArgumentList.Arguments.Select(a => a.Expression).OfType<LiteralExpressionSyntax>()).Where(IsCode).Select(l => l.Token.ValueText));
        return found;
    }

    [Fact] // PEN-13 test notes / AM-21 / S4: the pack record service (Retention module, PackRecord*.cs) decides addenda-only from IRecordSeal and compares no literal record type code (red until R2: the files do not exist)
    public void PEN13_GivenPackRecordService_WhenScanned_ThenNoLiteralTypeCodeAndUsesRecordSeal()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Modules.Retention");
        var files = Directory.EnumerateFiles(dir, "PackRecord*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).ToList();
        Assert.True(files.Count > 0, "Wrenchwell.Modules.Retention has PackRecord*.cs (PackRecordService, spec 4)");
        var all = string.Join("\n", files.Select(File.ReadAllText));
        Assert.Contains("IRecordSeal", StripComments(all), StringComparison.Ordinal);
        var codes = SeededTypeCodes();
        var hits = files.SelectMany(f => LiteralTypeComparisons(File.ReadAllText(f), codes).Select(c => $"{Path.GetFileName(f)}: \"{c}\"")).ToList();
        Assert.True(hits.Count == 0, "literal record type codes compared in the pack record service: " + string.Join(", ", hits));
        var seal = TypeIn("Wrenchwell.Modules.Retention.Contracts", "IRecordSeal");
        Assert.True(seal is { IsInterface: true }, "Retention.Contracts has the interface IRecordSeal");
    }

    [Fact] // S4 control: a planted literal comparison of a seeded code, a test_pack code in a case label and an is-pattern are reported; a code read from data and an event name are not
    public void PEN13_Control_GivenPlantedLiteralComparisons_WhenScanned_ThenReported()
    {
        const string planted = """
            class P {
              bool A(string code) => code == "test_pack_corrective_action";
              bool B(string code) { switch (code) { case "work_order": return true; default: return false; } }
              bool C(string code) => code is "pack_record";
              bool D(string code, string fromCatalog) => code == fromCatalog;
              string E => "records.packrecord.closed";
            }
            """;
        var hits = LiteralTypeComparisons(planted, new HashSet<string>(StringComparer.Ordinal) { "work_order", "pack_record" });
        Assert.Equal(["test_pack_corrective_action", "work_order", "pack_record"], hits);
        Assert.True(SeededTypeCodes().Contains("work_order"), "control: the seeded codes are read");
    }

    [Fact] // spec 4 (PEN-13, PEN-14): the signing ceremony is reached through ISigningCeremony (Work.Contracts) and the level through IRecordTypeSignatureLevel (Retention.Contracts); the anchor resolver is IRetentionAnchorResolver (Retention.Contracts)
    public void R2_GivenContracts_WhenRead_ThenSeamInterfacesExist()
    {
        foreach (var (asm, name) in new[] { ("Wrenchwell.Modules.Work.Contracts", "ISigningCeremony"), ("Wrenchwell.Modules.Retention.Contracts", "IRecordTypeSignatureLevel"),
                     ("Wrenchwell.Modules.Retention.Contracts", "IRetentionAnchorResolver"), ("Wrenchwell.Modules.Retention.Contracts", "IRecordSeal") })
        {
            var t = TypeIn(asm, name);
            Assert.True(t is { IsInterface: true }, $"{asm} has the interface {name}");
        }
    }

    // ============================================================================ S5: audit rows follow the longest covered record

    /// <summary>S5: files whose text deletes or drops audit data without calling rules.audit_covered_until.</summary>
    public static List<string> AuditDeleteFindings(IEnumerable<(string Name, string Text)> files)
    {
        var bad = new Regex(@"(?i)DELETE\s+FROM\s+audit\.audit_event|DROP\s+TABLE\s+(IF\s+EXISTS\s+)?audit\.|DETACH\s+PARTITION");
        return [.. files.Where(f => bad.IsMatch(RepartitionExempt(f)) && !f.Text.Contains("audit_covered_until", StringComparison.Ordinal)).Select(f => f.Name)];
    }

    // Run 17 R2 (F1927, disclosed existing-test amendment; FX17-20, F1912, RS tamper resistance): the ONE exception is the guard-preserving
    // repartition command: in the file named AuditDefaultRepartition.cs, and only when that same file ATTACHes the detached table again, the text
    // "DETACH PARTITION audit.audit_event_default" is not a finding (no row is deleted: the default is detached and attached for its months in one
    // transaction). Any other detach, any DROP TABLE audit.* and any DELETE FROM audit.audit_event in that file are still findings.
    private static string RepartitionExempt((string Name, string Text) f) =>
        Path.GetFileName(f.Name.Replace('\\', '/')) == "AuditDefaultRepartition.cs" && Regex.IsMatch(f.Text, @"(?i)ATTACH\s+PARTITION\s+audit\.")
            ? Regex.Replace(f.Text, @"(?i)DETACH\s+PARTITION\s+audit\.audit_event_default\b", string.Empty)
            : f.Text;

    [Fact] // Run 17 R2 (F1927) controls: the repartition exception is narrow: a file of that name that does not ATTACH, or that detaches another
    // partition, or that drops an audit table, is still a finding; the same text in a file of another name is a finding
    public void F1927_GivenRepartitionException_WhenOtherAuditDeletesPlanted_ThenStillFindings()
    {
        const string ok = "ALTER TABLE audit.audit_event DETACH PARTITION audit.audit_event_default; ALTER TABLE audit.audit_event ATTACH PARTITION audit.audit_event_2091_01 FOR VALUES FROM ('2091-01-01') TO ('2091-02-01');";
        Assert.Empty(AuditDeleteFindings([(@"Wrenchwell.Data\Setup\AuditDefaultRepartition.cs", ok)]));
        Assert.Equal(["x/AuditDefaultRepartition.cs"], AuditDeleteFindings([("x/AuditDefaultRepartition.cs", "ALTER TABLE audit.audit_event DETACH PARTITION audit.audit_event_default;")]));
        Assert.Equal(["y/AuditDefaultRepartition.cs"], AuditDeleteFindings([("y/AuditDefaultRepartition.cs", ok + " ALTER TABLE audit.audit_event DETACH PARTITION audit.audit_event_2026_10;")]));
        Assert.Equal(["z/AuditDefaultRepartition.cs"], AuditDeleteFindings([("z/AuditDefaultRepartition.cs", ok + " DROP TABLE audit.audit_event_2091_01;")]));
        Assert.Equal(["Other.cs"], AuditDeleteFindings([("Other.cs", ok)]));
    }

    [Fact] // PEN-15-AC6 / S5: no source file deletes audit rows, drops an audit table or detaches an audit partition outside the callers of rules.audit_covered_until (green until violated; the control proves it can fail)
    public void PEN15_AC6_GivenSourceTree_WhenScanningAuditDeletes_ThenOnlyCoveredCallers()
    {
        var files = SourceFiles("*.cs", "*.sql").Select(f => (Path.GetRelativePath(Src, f), StripComments(File.ReadAllText(f)))).ToList();
        Assert.True(files.Count > 500, $"control: the source tree is read ({files.Count} files)");
        var f = AuditDeleteFindings(files);
        Assert.True(f.Count == 0, "audit delete or partition drop outside rules.audit_covered_until callers: " + string.Join(", ", f));
    }

    [Fact] // PEN-15-AC6 control: planted audit deletes are reported unless the file calls rules.audit_covered_until
    public void PEN15_AC6_Control_GivenPlantedAuditDeletes_WhenScanned_ThenReported()
    {
        var f = AuditDeleteFindings([
            ("a.sql", "DELETE FROM audit.audit_event WHERE org_id = $1;"),
            ("b.sql", "ALTER TABLE audit.audit_event DETACH PARTITION audit.audit_event_2020_01;"),
            ("c.cs", "var sql = \"DROP TABLE IF EXISTS audit.audit_event_2020_01\";"),
            ("d.sql", "DELETE FROM audit.audit_event e WHERE rules.audit_covered_until(e.org_id, e.entity_id) < current_date;"),
            ("e.sql", "DELETE FROM app.scratch;"),
        ]);
        Assert.Equal(["a.sql", "b.sql", "c.cs"], f);
    }

    [Fact] // PEN-15-AC6: audit_event stays purge false in the seed (and the refusal text "cannot be purged" is the purge-policy refusal of a non-purgeable type)
    public void PEN15_AC6_GivenSeed_WhenRead_ThenAuditEventNotPurgeable()
    {
        using var seed = Seed();
        var audit = seed.RootElement.GetProperty("record_types").EnumerateArray().Single(t => t.GetProperty("code").GetString() == "audit_event");
        Assert.False(audit.GetProperty("purge").GetBoolean());
        Assert.Contains("cannot be purged", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Retention", "RetentionService.cs")), StringComparison.Ordinal);
    }

    // ============================================================================ S6: AM doc scans (AM-11, AM-12, AM-15, AM-16, AM-17, AM-21)

    private static string N(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string Doc(params string[] parts)
    {
        var p = Path.Combine([RepoRoot, .. parts]);
        Assert.True(File.Exists(p), $"{string.Join('/', parts)} exists");
        return File.ReadAllText(p);
    }

    private static string Module(string file) => Doc("docs", "requirements", "modules", file);

    private static string Entry(string id) => Doc("docs", "requirements", "entries", id + ".md");

    private static string AmLog => Doc("docs", "requirements", "run9-amendment-log.md");

    private static List<string> Rows(string text, string id) => [.. N(text).Split('\n').Where(l => l.TrimStart().StartsWith($"| {id} |", StringComparison.Ordinal))];

    /// <summary>One text the scan reads (a module row, an entry, a log row) with what it must and must not contain.</summary>
    public sealed record DocUnit(string Name, string Text, string[] Must, string[] MustNot, bool IgnoreCase = false);

    public static List<string> DocFindings(IEnumerable<DocUnit> units)
    {
        var f = new List<string>();
        foreach (var u in units)
        {
            var cmp = u.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            f.AddRange(u.Must.Where(m => !u.Text.Contains(m, cmp)).Select(m => $"{u.Name} lacks \"{m}\""));
            f.AddRange(u.MustNot.Where(m => u.Text.Contains(m, cmp)).Select(m => $"{u.Name} still has \"{m}\""));
        }

        return f;
    }

    private static string Row(string moduleText, string id)
    {
        var rows = Rows(moduleText, id);
        return rows.Count == 1 ? rows[0] : $"<{rows.Count} rows of {id}>";
    }

    private static string LogRow(string log, string am) => string.Join("\n", Rows(log, am));

    // ---- AM-11 (WOM-49, PLT-23)
    private const string Wom49Original = "Retention setting per record type";
    private const string Plt23Original = "**Retention engine** (WOM-49): retention per record type, legal hold, no user delete inside retention, default after expiry is keep";

    public static List<DocUnit> Am11Units(string core, string h, string wom49, string plt23, string log) =>
    [
        new("WOM-49 row", Row(core, "WOM-49"), ["retention anchors", "PEN-16", "source floor", "PEN-15", "stamped after it", Wom49Original], [], true),
        new("WOM-49.md", wom49, ["retention anchors", "PEN-16", "source floor", "PEN-15", "stamped after it", Wom49Original, "Amended by AM-11 (Run 9)"], [], true),
        new("PLT-23 row", Row(h, "PLT-23"), ["retention anchors", "PEN-16", Plt23Original], [], true),
        new("PLT-23.md", plt23, ["retention anchors", "PEN-16", Plt23Original], [], true),
        new("log AM-11 row", LogRow(log, "AM-11"), ["WOM-49", "PLT-23", "PEN-15", "PEN-16"], []),
    ];

    [Fact] // AM-11-AC1: WOM-49 and PLT-23 (rows and entries) carry "retention anchors" and PEN-16; WOM-49 carries "source floor", PEN-15 and "stamped after it"; the original text stays; the log has the AM-11 row (red until the amendment is written)
    public void AM11_AC1_GivenWom49AndPlt23_WhenScanned_ThenAmendedWording()
    {
        var f = DocFindings(Am11Units(Module("cmms-business-requirements.md"), Module("cmms-business-requirements-H-platform.md"), Entry("WOM-49"), Entry("PLT-23"), AmLog));
        Assert.True(f.Count == 0, "AM-11 wording: " + string.Join("; ", f));
    }

    // ---- AM-12 (PLT-37)
    private const string Plt37Original = "**Pack content as data**: inspection templates, deadline clocks, retention defaults and thresholds carry a version, a source citation and effective dates, and can be updated without a code release";
    private static readonly string[] Am12Ids = ["record types", "PEN-13", "PEN-15", "PEN-20", "PEN-30", "PEN-48"];

    public static List<DocUnit> Am12Units(string h, string plt37, string log) =>
    [
        new("PLT-37 row", Row(h, "PLT-37"), [.. Am12Ids, Plt37Original], []),
        new("PLT-37.md", plt37, [.. Am12Ids, Plt37Original], []),
        new("log AM-12 row", LogRow(log, "AM-12"), ["PLT-37", "PEN-13", "PEN-15"], []),
    ];

    [Fact] // AM-12-AC1: PLT-37 (row and entry) names record types and PEN-13, 15, 20, 30, 48; the original sentence is unchanged; the log has the AM-12 row; a missing id fails
    public void AM12_AC1_GivenPlt37_WhenScanned_ThenAmendedWording()
    {
        var f = DocFindings(Am12Units(Module("cmms-business-requirements-H-platform.md"), Entry("PLT-37"), AmLog));
        Assert.True(f.Count == 0, "AM-12 wording: " + string.Join("; ", f));
    }

    // ---- AM-15 (AST-15)
    private const string Ast15Original = "Asset statuses: in service, out of service (reason required, WOM-47), standby, retired, disposed.";

    public static List<DocUnit> Am15Units(string c, string ast15, string log) =>
    [
        new("AST-15 row", Row(c, "AST-15"), ["mothballed", "since", "own retire event", "PK7", "PEN-38", Ast15Original], [], true),
        new("AST-15.md", ast15, ["mothballed", "since", "own retire event", "PK7", "PEN-38", Ast15Original], [], true),
        new("log AM-15 row", LogRow(log, "AM-15"), ["AST-15", "PEN-38"], []),
    ];

    [Fact] // AM-15-AC2: AST-15 (row and entry) says mothballed, standby since, own retire event, PK7; the original text stays; the AM-15 log row names PEN-38; while PEN-38 is not Resolved the AM-15 entry stays Open
    public void AM15_AC2_GivenAst15_WhenScanned_ThenAmendedWordingAndGate()
    {
        var f = DocFindings(Am15Units(Module("cmms-business-requirements-C-assets-and-locations.md"), Entry("AST-15"), AmLog));
        Assert.True(f.Count == 0, "AM-15 wording: " + string.Join("; ", f));
        var pen38 = Regex.Match(Entry("PEN-38"), @"(?m)^status:\s*(\S+)").Groups[1].Value;
        var am15 = Regex.Match(Entry("AM-15"), @"(?m)^status:\s*(\S+)").Groups[1].Value;
        if (pen38 is not ("Resolved" or "Closed")) Assert.Equal("Open", am15);
    }

    // ---- AM-16 (AST-01, PLN-09)
    private const string Ast01Original = "A **location tree** (site, building, floor or area, room; depth set by the licensee)";
    private const string Pln09RowOriginal = "Site **time zones** stored with each site; schedules and due times respect them";
    private const string Pln09EntryOriginal = "Site time zones stored with each site (AST-01); schedules and due times respect them";

    public static List<DocUnit> Am16Units(string c, string b, string ast01, string pln09, string log) =>
    [
        new("AST-01 row", Row(c, "AST-01"), ["effective-dated", "PEN-17", Ast01Original], []),
        new("AST-01.md", ast01, ["effective-dated", "PEN-17", Ast01Original, "built in Run 4 (M046)"], []),
        new("PLN-09 row", Row(b, "PLN-09"), ["effective-dated", "PEN-17", Pln09RowOriginal], []),
        new("PLN-09.md", pln09, ["effective-dated", "PEN-17", Pln09EntryOriginal, "built in Run 4 (M046)"], []),
        new("log AM-16 row", LogRow(log, "AM-16"), ["AST-01", "PLN-09", "PEN-17"], []),
    ];

    [Fact] // AM-16-AC2: AST-01 and PLN-09 (rows and entries) say "effective-dated" and PEN-17; the entries say "built in Run 4 (M046)"; the original text stays; the log has the AM-16 row
    public void AM16_AC2_GivenAst01AndPln09_WhenScanned_ThenAmendedWording()
    {
        var f = DocFindings(Am16Units(Module("cmms-business-requirements-C-assets-and-locations.md"), Module("cmms-business-requirements-B-pm-and-scheduling.md"),
            Entry("AST-01"), Entry("PLN-09"), AmLog));
        Assert.True(f.Count == 0, "AM-16 wording: " + string.Join("; ", f));
    }

    // ---- AM-17 (INV-11, INV-01)
    private const string Inv11Original = "Quantity changes only through **transactions**: receive, reserve, issue, return, scrap, adjust, transfer, count.";
    private const string Inv01RowOriginal = "A **parts master**: part number, description, manufacturer";

    public static List<DocUnit> Am17Units(string d, string inv11, string inv01, string log) =>
    [
        new("INV-11 row", Row(d, "INV-11"), ["PEN-18", "a reversal is a new linked transaction, never an edit", Inv11Original, "no direct quantity edit"], []),
        new("INV-11.md", inv11, ["PEN-18", "PEN-08", "a reversal is a new linked transaction, never an edit", Inv11Original, "no direct quantity edit"], []),
        new("INV-01 row", Row(d, "INV-01"), ["PEN-08", "exact decimals", Inv01RowOriginal], []),
        new("INV-01.md", inv01, ["PEN-18", "PEN-08", "exact decimals"], []),
        new("log AM-17 row", LogRow(log, "AM-17"), ["INV-11", "INV-01", "PEN-18", "PEN-08"], []),
    ];

    [Fact] // AM-17-AC2: INV-11 and INV-01 (rows and entries) carry the added clauses with PEN-18 and PEN-08; INV-11 keeps "no direct quantity edit"; the original text stays; the log has the AM-17 row
    public void AM17_AC2_GivenInv11AndInv01_WhenScanned_ThenAmendedWording()
    {
        var f = DocFindings(Am17Units(Module("cmms-business-requirements-D-parts-inventory-purchasing.md"), Entry("INV-11"), Entry("INV-01"), AmLog));
        Assert.True(f.Count == 0, "AM-17 wording: " + string.Join("; ", f));
    }

    // ---- AM-21 (WOM-30)
    private const string Wom30Original = "A Closed work order is locked. Corrections are dated addenda with a reason.";
    private const string Am21Old = "a pack marks regulated";
    private const string Am21New = "registered under PEN-13";

    public static List<DocUnit> Am21Units(string core, string wom30, string log) =>
    [
        new("WOM-30 row", Row(core, "WOM-30"), [Am21New, Wom30Original], [Am21Old]),
        new("WOM-30.md", wom30, [Am21New, "Amended by AM-21 (Run 9)"], [Am21Old]),
        new("log AM-21 row", LogRow(log, "AM-21"), [Am21Old, Am21New, "WOM-30"], []),
    ];

    [Fact] // AM-21-AC2: WOM-30 (row and entry) says "registered under PEN-13" and no longer "a pack marks regulated" (only the log row quotes the before text); the original row text stays; the log has the AM-21 row
    public void AM21_AC2_GivenWom30_WhenScanned_ThenAmendedWording()
    {
        var f = DocFindings(Am21Units(Module("cmms-business-requirements.md"), Entry("WOM-30"), AmLog));
        Assert.True(f.Count == 0, "AM-21 wording: " + string.Join("; ", f));
    }

    [Fact] // S6 controls: the planted OLD texts (the current repo rows, entries and a log without the R2 rows) fail every AM scan; planted amended texts pass
    public void AM_R2_Control_GivenPlantedOldTexts_WhenScanned_ThenFail()
    {
        const string oldLog = "| AM-03 | PMS-05 | before: x | after: y | z | R1 |";
        const string oldCore = $"| WOM-49 | **{Wom49Original}** with legal hold. | Must | x | none |\n| WOM-30 | {Wom30Original} | Must | x | none |";
        const string oldH = $"| PLT-23 | {Plt23Original} | Must | x | none |\n| PLT-37 | {Plt37Original} | Must | x | none |";
        Assert.Contains("WOM-49 row lacks \"source floor\"", DocFindings(Am11Units(oldCore, oldH, $"## Requirement\n{Wom49Original}", $"## Requirement\n{Plt23Original}", oldLog)));
        Assert.Contains("log AM-11 row lacks \"PEN-16\"", DocFindings(Am11Units(oldCore, oldH, string.Empty, string.Empty, oldLog)));
        Assert.Contains("PLT-37 row lacks \"PEN-48\"", DocFindings(Am12Units(oldH, Plt37Original, oldLog)));
        Assert.Contains("AST-15 row lacks \"mothballed\"", DocFindings(Am15Units($"| AST-15 | {Ast15Original} | Must | x | none |", Ast15Original, oldLog)));
        Assert.Contains("AST-01 row lacks \"effective-dated\"", DocFindings(Am16Units($"| AST-01 | {Ast01Original} | Must | x | x |", $"| PLN-09 | {Pln09RowOriginal} | Must | x | x |", Ast01Original, Pln09EntryOriginal, oldLog)));
        Assert.Contains("INV-11 row lacks \"PEN-18\"", DocFindings(Am17Units($"| INV-11 | {Inv11Original} no direct quantity edit | Must | x | x |\n| INV-01 | {Inv01RowOriginal} | Must | x | x |", Inv11Original, string.Empty, oldLog)));
        var wom30Entry = "Closed work orders at a regulated closeout level (and any record type a pack marks regulated) accept addenda only and cannot be reopened.";
        var am21 = DocFindings(Am21Units(oldCore, wom30Entry, oldLog));
        Assert.Contains("WOM-30.md still has \"a pack marks regulated\"", am21);
        Assert.Contains("WOM-30 row lacks \"registered under PEN-13\"", am21);

        // amended planted texts pass
        var newWom30Row = $"| WOM-30 | {Wom30Original} **Closed work orders at a regulated closeout level (and any record type registered under PEN-13 and marked regulated) accept addenda only and cannot be reopened.** | Must | x | none |";
        var newLog = "| AM-21 | WOM-30 | before: \"(and any record type a pack marks regulated)\" | after: \"(and any record type registered under PEN-13 and marked regulated)\" | x | R2 |";
        Assert.Empty(DocFindings(Am21Units(newWom30Row, "... registered under PEN-13 and marked regulated ... Amended by AM-21 (Run 9); mechanism built by PEN-13", newLog)));
        var newPlt37 = $"{Plt37Original}. Pack content as data also covers record types (PEN-13), slots (PEN-20), floors (PEN-15), packets (PEN-48) and qualifications (PEN-30).";
        Assert.Empty(DocFindings(Am12Units($"| PLT-37 | {newPlt37} | Must | x | none |", newPlt37, "| AM-12 | PLT-37 | PEN-13 PEN-15 |")));
    }
}
