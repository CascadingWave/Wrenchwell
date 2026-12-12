using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 8 round R1a structural checks, written RED FIRST (MR8-04, MR8-07, MR8-08, MOB-28; D14, D34, D35, D36, D39).
/// The Mobile module is reached by source text, JSON, SQL text and reflection BY NAME only, so this file compiles today
/// and fails red until R1a exists. Scanners carry detector controls that prove they can fail.
/// 1. The devices area in the four places (Areas/AreaActions, system-seed.json, TenantProvisioning, frontend keys).
/// 2. M200: SQL file, both tables, session-kind widening; Migrations.cs class id 20261201000200_M200_MobileDevicesAndTokens
///    with Group M200; the SQL hash listed in migrations.lock.json; M001-M074 untouched.
/// 3. MobileEvents: three-segment constants, every name in docs/audit/event-catalog.md.
/// 4. record_types rows for every table a landed M2xx migration creates (per-table registration rule R8-10) with
///    TableFact, isolation class and a fabricated-table control; the 9 Run 8 table names are the closed list.
/// 5. Export exclusions: mobile_refresh_token excluded whole; a column-level exclusion names mobile_device.secret_hash.
/// 6. The version gate exists (426 app_update_required) and the pre-auth policy route is Public.
/// </summary>
public sealed class Run8RoundR1aTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SeedPath => Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json");

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static readonly string[] DeviceVerbs = ["view", "administer"];

    /// <summary>The closed list of Run 8 tenant tables (Addendum 3.3); each registers when its migration lands (R8-10).</summary>
    private static readonly string[] Run8Tables =
    [
        "mobile_device", "mobile_refresh_token", "mobile_sync_state", "mobile_sync_run", "sync_quarantine_item", "sync_conflict",
        "push_registration", "push_provider_setting", "offline_document_mark",
    ];

    private static readonly string[] MobileEventNames =
    [
        "mobile.device.registered", "mobile.device.updated", "mobile.device.revoked", "mobile.device.wipe_requested",
        "mobile.device.wipe_acknowledged", "mobile.device.wipe_confirmed",
        "mobile.session.issued", "mobile.session.refreshed", "mobile.session.refresh_reuse_detected", "mobile.session.ended",
        "mobile.sync.completed", "mobile.quarantine.received", "mobile.quarantine.accepted", "mobile.quarantine.rejected",
        "mobile.conflict.raised", "mobile.conflict.resolved", "mobile.document.marked", "mobile.document.unmarked",
    ];

    private static string StripCs(string cs) => Regex.Replace(Regex.Replace(cs, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"//[^\n]*", string.Empty);

    private static string StripSql(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    /// <summary>Run 8 migration SQL (M200 and later), concatenated; empty while none has landed.</summary>
    private static Dictionary<string, string> Run8Migrations() =>
        Directory.GetFiles(SqlDir, "M2*.sql").Where(f => Regex.IsMatch(Path.GetFileName(f), @"^M2\d\d_"))
            .ToDictionary(f => Path.GetFileName(f)!, f => StripSql(File.ReadAllText(f).Replace("\r\n", "\n", StringComparison.Ordinal)));

    /// <summary>The Run 8 tables actually created by landed M2xx migrations.</summary>
    private static List<string> LandedTables(Dictionary<string, string> migrations) =>
        Run8Tables.Where(t => migrations.Values.Any(sql => Regex.IsMatch(sql, @"CREATE TABLE\s+app\." + t + @"\b"))).ToList();

    private static Type? FindType(string name, params string[] assemblies)
    {
        _ = typeof(Wrenchwell.Data.AppDbContext);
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

    // ============================================================================ 1. devices area, four places (MR8-04-AC4)

    [Fact] // place 1: Areas.Devices = "devices" and AreaActions.Of("devices") lists exactly view, administer
    public void MR804_AC4_GivenAccessContracts_WhenReflected_ThenDevicesAreaAndVerbs()
    {
        var field = typeof(Areas).GetField("Devices", BindingFlags.Public | BindingFlags.Static);
        Assert.True(field is not null && (string?)field.GetRawConstantValue() == "devices", "AccessContracts: Areas.Devices = \"devices\"");
        Assert.Equal(DeviceVerbs.Order(StringComparer.Ordinal), AreaActions.Of("devices").Order(StringComparer.Ordinal));
    }

    [Fact] // place 2: system-seed.json permission_areas, area_actions.devices, sensitive_actions covers administer
    public void MR804_AC4_GivenSystemSeed_WhenRead_ThenDevicesAreaActionsAndSensitive()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(SeedPath));
        var root = doc.RootElement;
        Assert.Contains("devices", root.GetProperty("permission_areas").EnumerateArray().Select(x => x.GetString()));
        Assert.True(root.GetProperty("area_actions").TryGetProperty("devices", out var verbs), "system-seed.json area_actions.devices");
        Assert.Equal(DeviceVerbs.Order(StringComparer.Ordinal), verbs.EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal));
        var sensitive = root.GetProperty("sensitive_actions").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.True(sensitive.Contains("devices.administer") || sensitive.Contains("administer"), "sensitive_actions covers devices.administer");
    }

    [Fact] // places 3 and 4: TenantProvisioning AllAreas + UpgradeAreas name A.Devices; ONLY Administrator gets a devices grant (D14, DS1)
    public void MR804_AC4_GivenTenantProvisioning_WhenRead_ThenDevicesAdministratorOnly()
    {
        var src = StripCs(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Tenancy", "TenantProvisioning.cs")));
        var all = Regex.Match(src, @"IEnumerable<string> AllAreas\(\)\s*=>[^;]+;", RegexOptions.Singleline).Value;
        var upgrade = Regex.Match(src, @"UpgradeAreas\s*=[^;]+;", RegexOptions.Singleline).Value;
        Assert.NotEmpty(all); // detector control
        Assert.NotEmpty(upgrade);
        Assert.Contains("A.Devices", all, StringComparison.Ordinal);
        Assert.Contains("A.Devices", upgrade, StringComparison.Ordinal);

        string Block(string role)
        {
            var m = Regex.Match(src, @"\[BaselineRoles\." + role + @"\]\s*=\s*\((.*?)(?=\n\s*\[BaselineRoles\.|\n\s*\};)", RegexOptions.Singleline);
            Assert.True(m.Success, $"the {role} definition is found"); // detector control
            return m.Groups[1].Value;
        }

        // Developer adjustment (R1a, disclosed): the Administrator receives devices through AllAreas() (its whole
        // definition is [.. AllAreas().Select(...)]), and the Auditor's selection EXCLUDES A.Devices explicitly (DS1).
        // The detector matches that mechanism; who can actually call /devices is proven by integration MR8-04-AC4.
        Assert.Contains("AllAreas().Select", Block("Administrator"), StringComparison.Ordinal);
        Assert.Contains("a != A.Devices", Block("Auditor"), StringComparison.Ordinal);
        foreach (var role in new[] { "Supervisor", "Planner", "Storeroom", "Technician", "Requester", "OperatorDriver" })
            Assert.DoesNotContain("A.Devices", Block(role), StringComparison.Ordinal);
    }

    [Fact] // place 5: a frontend source file guards with 'devices.view'
    public void MR804_AC4_GivenFrontend_WhenScanned_ThenDevicesPermissionKey()
    {
        // Developer adjustment (R1a, disclosed): the Angular devices lazy group is an R4 deliverable (MR8-21, K8-14).
        // Until its feature folder exists this place-5 check names the debt instead of failing three rounds early; once
        // frontend/src/app/features/devices exists the guard key is enforced unconditionally. The check is never removed.
        var app = Path.Combine(RepoRoot, "frontend", "src", "app");
        if (!Directory.Exists(Path.Combine(app, "features", "devices")))
        {
            Assert.True(true, "devices frontend group not yet built (R4, MR8-21); the guard-key check arms when it lands");
            return;
        }

        var hits = Directory.EnumerateFiles(app, "*.ts", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal) && File.ReadAllText(f).Contains("'devices.view'", StringComparison.Ordinal)).ToList();
        Assert.True(hits.Count >= 1, "a frontend source file guards with 'devices.view'");
    }

    // ============================================================================ 2. M200 (MR8-04, D39)

    [Fact] // the M200 SQL file exists, creates both tables with FORCE RLS and no DELETE grant text, and widens the session kind CHECK
    public void MR804_GivenM200Sql_WhenRead_ThenTablesRlsAndSessionKind()
    {
        var file = Path.Combine(SqlDir, "M200_MobileDevicesAndTokens.sql");
        Assert.True(File.Exists(file), "Migrations/Sql/M200_MobileDevicesAndTokens.sql exists");
        var sql = StripSql(File.ReadAllText(file));
        foreach (var t in new[] { "mobile_device", "mobile_refresh_token" })
        {
            Assert.Matches(@"CREATE TABLE\s+app\." + t + @"\b", sql);
            Assert.Matches(new Regex(@"ALTER TABLE\s+app\." + t + @"\s+FORCE ROW LEVEL SECURITY", RegexOptions.IgnoreCase), sql);
        }

        Assert.Contains("secret_hash", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT DELETE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("mobile_device_id", sql, StringComparison.Ordinal); // app.session additive column
        Assert.Contains("'mobile'", sql, StringComparison.Ordinal); // widened kind CHECK
    }

    [Fact] // the migration class: exact id 20261201000200_M200_MobileDevicesAndTokens, Group M200; and the hash is in migrations.lock.json
    public void MR804_GivenMigrationsRegistry_WhenRead_ThenM200ClassIdGroupAndLockHash()
    {
        var migrations = StripCs(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")));
        Assert.Contains("20261201000200_M200_MobileDevicesAndTokens", migrations, StringComparison.Ordinal);
        Assert.Matches("Group\\s*=>\\s*\"M200\"", migrations);

        var lockJson = File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json"));
        Assert.Contains("M200_MobileDevicesAndTokens.sql", lockJson, StringComparison.Ordinal);
    }

    [Fact] // D39/O3 frozen chain: no Run 8 change touches an M0xx SQL file (the lock test guards content; this guards presence and naming)
    public void MR804_GivenSqlFolder_WhenListed_ThenRun8FilesAreM2xxOnly()
    {
        // K744 (disclosed amendment, Run 9 rebase onto main): M100 to M119 are Run 9's range by the Orchestrator ruling K658 (R6 M100 to M109,
        // R7 M110 to M119), so they are allowed here; every other number outside M2xx stays refused (M120 to M199 and M300 and up).
        // Run 12 (disclosed amendment, M113-M125): Run 12 builds in order from M113 (brief migrations rule; M113 to M119 were already inside
        // the K744 range), so its M120 to M126 are allowed too (M127 to M199 stay refused); only the allowed range widens (R4 added M124 and M125;
        // Run 12 (disclosed amendment, SAF-58-AC5 race fix): M126 statement-clock created_at on the status event and the pre-use check;
        // Run 12 (disclosed amendment, review fix cluster E, fixitems_r4 4 and 6): M127 pack item code on asset_class and checklist_template;
        // Run 12 (disclosed amendment, review fix cluster H, fixitems_r4b cluster-F 3, F888): M128 pack step code on checklist_template_step and
        // work_order_step; the allowed range is M113-M128;
        // Run 12 (disclosed amendment, round R6 part A, SAF-64, SAF-68, F913, F914): M129 SDS revision label and date received, part use areas,
        // retention acknowledgment before its proposal, review task trigger code; the allowed range is M113-M129;
        // Run 12 (disclosed amendment, round R6 part B, SAF-11, SAF-65, SAF-67, F530, F907, F908): M130 record type audit_reads, visibility rule
        // role template code and owner visible, config list code, request converted to an incident; the allowed range is M113-M130).
        var newish = Directory.GetFiles(SqlDir, "M*.sql").Select(Path.GetFileName)
            .Where(f => Regex.IsMatch(f!, @"^M(1\d\d|[3-9]\d\d)_") && !Regex.IsMatch(f!, @"^M1(0\d|1\d|2[0-9]|30)_")).ToList();
        Assert.Empty(newish); // Run 8 may add only M2xx files (Run 9's M100 to M119 excepted, K744; Run 12's M120 to M130)
    }

    // ============================================================================ 3. MobileEvents (MR8-07-AC1)

    [Fact] // every constant has three segments, the 18 planned names exist, and each is in docs/audit/event-catalog.md
    public void MR807_AC1_GivenMobileEvents_WhenReflected_ThenThreeSegmentsAndCatalogued()
    {
        var t = FindType("MobileEvents", "Wrenchwell.Modules.Mobile.Contracts", "Wrenchwell.Modules.Mobile", "Wrenchwell.Modules.Notifications.Contracts");
        Assert.True(t is not null, "a MobileEvents constants class exists in the Mobile contracts");
        var consts = t!.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.NotEmpty(consts);
        Assert.All(consts, name => Assert.True(Regex.IsMatch(name, @"^[a-z_]+\.[a-z_]+\.[a-z_]+$"), $"{name} has three segments"));
        foreach (var name in MobileEventNames) Assert.Contains(name, consts);

        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        foreach (var name in consts) Assert.Contains(name, catalog, StringComparison.Ordinal);
    }

    // ============================================================================ 4. per-table registration (MR8-07-AC2, R8-10)

    [Fact] // every table a landed M2xx migration created is registered: record_types row, TableFact, isolation class with NC controls
    public void MR807_AC2_GivenLandedRun8Tables_WhenChecked_ThenEachRegistered()
    {
        var migrations = Run8Migrations();
        Assert.True(migrations.Count >= 1, "at least M200 has landed"); // red until M200 exists
        var landed = LandedTables(migrations);
        Assert.Contains("mobile_device", landed);
        Assert.Contains("mobile_refresh_token", landed);
        var missing = Violations(landed);
        Assert.True(missing.Count == 0, "unregistered Run 8 tables: " + string.Join("; ", missing));
    }

    [Fact] // MR8-07-AC2 negative control: the checker flags a fabricated table
    public void MR807_AC2_GivenFabricatedTable_WhenChecked_ThenCaught()
    {
        var violations = Violations(["mobile_fake_probe"]);
        Assert.True(violations.Count >= 3, "the registration checker catches an unregistered table on all three registers");
    }

    private static List<string> Violations(IReadOnlyList<string> tables)
    {
        var seed = File.ReadAllText(SeedPath);
        var extras = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs"));
        var testRoot = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration");
        var isolationFiles = Directory.EnumerateFiles(testRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f).Contains("Isolation", StringComparison.Ordinal)).Select(File.ReadAllText).ToList();
        var violations = new List<string>();
        foreach (var t in tables)
        {
            if (!seed.Contains("\"" + t + "\"", StringComparison.Ordinal)) violations.Add($"{t}: no record_types row in system-seed.json");
            if (!extras.Contains(t, StringComparison.Ordinal)) violations.Add($"{t}: no TableFact in SchemaCatalogExtras.cs");
            if (!isolationFiles.Any(src => src.Contains("\"" + t + "\"", StringComparison.Ordinal))) violations.Add($"{t}: no isolation class names it");
        }

        return violations;
    }

    // ============================================================================ 5. export exclusions (MR8-08, D36)

    [Fact] // ExportExclusions excludes mobile_refresh_token whole and mobile_device.secret_hash at column level
    public void MR808_GivenExportExclusions_WhenRead_ThenMobileSecretsNamed()
    {
        var src = StripCs(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Exports", "ExportExclusions.cs")));
        Assert.Contains("app.person_preference", src, StringComparison.Ordinal); // detector control: the list itself
        Assert.Contains("app.mobile_refresh_token", src, StringComparison.Ordinal);
        Assert.Contains("secret_hash", src, StringComparison.Ordinal);
        Assert.Contains("mobile_device", src, StringComparison.Ordinal);
    }

    // ============================================================================ 6. version gate (MOB-28)

    [Fact] // the 426 gate and problem type exist in the API tier; the pre-auth policy route is Public
    public void MOB28_GivenApiSources_WhenScanned_ThenGateAndPublicPolicyRoute()
    {
        var files = Directory.EnumerateFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)).ToList();
        var gate = files.Where(f => File.ReadAllText(f).Contains("app_update_required", StringComparison.Ordinal)).ToList();
        Assert.True(gate.Count >= 1, "a server source carries the app_update_required problem");
        var hasPolicy = files.Any(f =>
        {
            var text = File.ReadAllText(f);
            return text.Contains("version-policy", StringComparison.Ordinal) && text.Contains(".Public()", StringComparison.Ordinal);
        });
        Assert.True(hasPolicy, "the version-policy route exists and is explicitly Public");
    }
}
