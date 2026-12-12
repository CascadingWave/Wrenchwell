using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 9 round R4 (people, roles, access and pack flags: PEN-29 to PEN-33, PEN-39, PEN-40, AM-04, AM-10, AM-14; forks K526 to K531)
/// structural checks, red first (QA). Every scanner has a planted control proving it can fail; the R3 matchers are reused
/// (Run9RoundR3Tests.EventFindings, TableFindings, DocFindings). QA decisions (each lives here once):
/// U1. Events (spec 7): the 20 names are string constants of some Contracts class, each backticked in docs/audit/event-catalog.md; the
///     uncatalogued existing qualification.warning_overridden (SAF-R9-42, two segments, kept as built) is catalogued and a constant too.
/// U2. Migrations: R4 adds migrations from M097 (D29 reserves M084 to M099; M096 is the R3-FIX migration); each registered, locked and
///     additive. Table and column checks read the concatenated SQL of every migration from M097 on.
/// U3. Tables: qualification_requirement, visibility_rule, location_pack_flag (new) follow the conventions, have a record type (purge false)
///     and a SchemaCatalogExtras row; app.external_account (R3) gains the external_read columns additively (K526); app.qualification gains
///     the nine D13 columns; platform.pack_flag_definition gains applies_to; the custom-field CHECKs gain stock_location (K530); the
///     reminder_log item type gains qualification (K529).
/// U4. Routes (spec 5, K530; QA adds GET /qualification-requirements/{id} for the detail screen): 24 routes carry .Requires(area, verb).
/// U5. Single writer (PEN-39-AC4): every source file that inserts or updates app.asset_pack_flag or app.location_pack_flag calls
///     ProtectedAttributeGuard.EnsurePerson; the guard (SharedKernel) refuses every ActorKind but User (table-driven, new kinds refused).
/// U6. Seams (K531, D14, D13): IRecordVisibility in Access.Contracts, IQualificationScopeRevisionPort and a *QualificationGate interface in
///     Identity.Contracts; Locations references Config.Contracts; the four touched module projects reference only allowed Contracts.
/// U7. AM doc scans read the repo module rows, the entries and docs/requirements/run9-amendment-log.md, with planted-old-text controls built
///     from the CURRENT repo rows (the R3 T7 pattern).
/// </summary>
public sealed class Run9RoundR4Tests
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

    // ============================================================================ U1: events

    public static TheoryData<string> R4Events() =>
    [
        "identity.qualification.ended", "identity.qualification.retraining_flagged", "identity.qualification.retraining_cleared",
        "identity.qualificationrequirement.created", "identity.qualificationrequirement.updated", "identity.qualificationrequirement.retired",
        "identity.qualificationrequirement.enforcement_changed", "identity.qualification.signing_warning_overridden", "identity.qualification.signing_blocked",
        "access.visibilityrule.created", "access.visibilityrule.updated", "access.visibilityrule.retired", "identity.externalaccount.created",
        "identity.externalaccount.extended", "identity.externalaccount.expired", "assets.packflag.refused", "locations.location.fields_updated",
        "locations.packflag.set", "locations.packflag.cleared", "locations.packflag.refused",
    ];

    private static readonly Lazy<HashSet<string>> ContractConsts = new(() =>
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.GetFiles(AppContext.BaseDirectory, "Wrenchwell.*.Contracts.dll"))
        {
            Assembly asm;
            try
            {
                asm = Assembly.Load(new AssemblyName(Path.GetFileNameWithoutExtension(f)));
            }
            catch (FileNotFoundException)
            {
                continue;
            }

            foreach (var t in TypesOf(asm))
            {
                foreach (var fld in t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(x => x.IsLiteral && x.FieldType == typeof(string)))
                {
                    set.Add((string)fld.GetRawConstantValue()!);
                }
            }
        }

        return set;
    });

    private static Type[] TypesOf(Assembly asm)
    {
        try
        {
            return asm.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return [.. e.Types.OfType<Type>()];
        }
    }

    [Theory] // spec 7 / RS audit: each of the 20 R4 events is a constant of a Contracts class and backticked in the event catalog (red until R4)
    [MemberData(nameof(R4Events))]
    public void R4_Events_GivenNewEvent_WhenScanned_ThenConstantAndCatalogued(string name)
    {
        var f = Run9RoundR3Tests.EventFindings(name, ContractConsts.Value, Catalog);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // SAF-R9-42: the existing qualification.warning_overridden (Qualifications.cs, two segments, kept as built) is a Contracts constant and backticked in the catalog
    public void SAF_R9_42_GivenWarningOverridden_WhenScanned_ThenConstantAndCatalogued()
    {
        Assert.Contains("qualification.warning_overridden", ContractConsts.Value);
        Assert.Contains("`qualification.warning_overridden`", Catalog, StringComparison.Ordinal);
    }

    [Fact] // U1 control: a planted unknown name is reported twice; an existing catalogued constant (identity.signonlyaccount.created) passes
    public void R4_Events_Control_GivenPlantedNames_WhenScanned_ThenReported()
    {
        Assert.True(ContractConsts.Value.Count > 200, "the Contracts constants are read");
        var f = Run9RoundR3Tests.EventFindings("identity.qa.no_such_event", ContractConsts.Value, Catalog);
        Assert.Contains("identity.qa.no_such_event is not a constant of a Contracts class", f);
        Assert.Contains("identity.qa.no_such_event is not backticked in docs/audit/event-catalog.md", f);
        Assert.Empty(Run9RoundR3Tests.EventFindings("identity.signonlyaccount.created", ContractConsts.Value, Catalog));
    }

    [Fact] // spec 7: the three external-account events join the admin-change highlight list (AuditServices.cs)
    public void PEN33_GivenHighlightList_WhenRead_ThenExternalAccountEventsListed()
    {
        var text = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Audit", "AuditServices.cs")));
        foreach (var e in new[] { "created", "extended", "expired" })
            Assert.True(text.Contains($"\"identity.externalaccount.{e}\"", StringComparison.Ordinal) || Regex.IsMatch(text, $@"ExternalAccount\w*\.{e}\b", RegexOptions.IgnoreCase),
                $"AuditServices.cs highlights identity.externalaccount.{e}");
    }

    // ============================================================================ U2: migrations

    private static Dictionary<string, string> LockEntries()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        return doc.RootElement.GetProperty("migrations").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.Ordinal);
    }

    private static List<string> R4Files() =>
        [.. Directory.GetFiles(SqlDir, "M*.sql").Where(f => int.TryParse(Path.GetFileName(f)[1..4], out var n) && n >= 97 && n <= 99).Order(StringComparer.Ordinal)];

    private static string R4Sql()
    {
        var files = R4Files();
        Assert.True(files.Count > 0, "Migrations/Sql has R4 migrations from M097 on");
        return string.Join("\n", files.Select(f => StripSql(File.ReadAllText(f))));
    }

    [Fact] // U2: every migration from M097 is registered in Migrations.cs and the lock file and is additive (no DROP TABLE or COLUMN, no RENAME) (red until R4)
    public void R4_GivenMigrationsFromM097_WhenRead_ThenRegisteredLockedAndAdditive()
    {
        var files = R4Files();
        Assert.True(files.Count > 0, "R4 migrations from M097 exist");
        var migrations = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs"));
        var locks = LockEntries();
        foreach (var file in files)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var n = int.Parse(name[1..4], System.Globalization.CultureInfo.InvariantCulture);
            Assert.Matches($@"\[Migration\(""\d{{8}}0000{n:00}_{Regex.Escape(name)}""\)\]", migrations);
            Assert.True(locks.ContainsKey("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(file)), $"migrations.lock.json has {name}");
            Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN)\b|\bRENAME\s+(COLUMN|TO)\b", StripSql(File.ReadAllText(file)));
        }
    }

    // ============================================================================ U3: tables and columns

    public static TheoryData<string> NewTables() => ["qualification_requirement", "visibility_rule", "location_pack_flag"];

    [Theory] // spec 2.1 / conventions: each of the three new tables follows the org-owned table conventions (red until R4)
    [MemberData(nameof(NewTables))]
    public void R4_GivenNewTable_WhenRead_ThenForceRlsKeyUuid7NoDelete(string table)
    {
        var f = Run9RoundR3Tests.TableFindings(R4Sql(), table);
        Assert.True(f.Count == 0, $"app.{table}: " + string.Join("; ", f));
    }

    [Theory] // spec 7 / RS retention: a record type (purge false) and a SchemaCatalogExtras row for each new table; no exemption row (spec 7: none exempted)
    [MemberData(nameof(NewTables))]
    public void R4_GivenNewTable_WhenRegistrationRead_ThenRecordTypeAndCatalogRow(string table)
    {
        using var seed = Seed();
        var hit = seed.RootElement.GetProperty("record_types").EnumerateArray().Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == "app." + table).ToList();
        Assert.True(hit.Count == 1, $"system-seed.json has one record type for app.{table} (found {hit.Count})");
        Assert.False(hit[0].GetProperty("purge").GetBoolean(), $"{table}: purge false");
        // QA fix of the own red test (Run 9 R4): spec 7 "none exempted" concerns the registration exemptions (the part before "## Audit coverage
        // exemptions"); an audit coverage row (REL-R7-3-AC4, a table audited through another entity) is allowed and must name the audited events
        var doc = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "table-registration.md")).Replace("\r\n", "\n", StringComparison.Ordinal);
        var split = doc.IndexOf("## Audit coverage exemptions", StringComparison.Ordinal);
        Assert.True(split > 0, "detector control: table-registration.md has the audit coverage section");
        Assert.DoesNotContain($"| `app.{table}` |", doc[..split], StringComparison.Ordinal);
        var coverage = doc[split..].Split('\n').Where(l => l.StartsWith($"| `app.{table}` |", StringComparison.Ordinal)).ToList();
        if (table == "location_pack_flag")
        {
            foreach (var row in coverage)
            {
                Assert.Contains("locations.packflag.set", row, StringComparison.Ordinal);
                Assert.Contains("locations.packflag.cleared", row, StringComparison.Ordinal);
            }
        }
        Assert.Matches($@"new\(""app"",\s*""{table}""", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")));
    }

    public static List<string> ColumnFindings(string sql)
    {
        var f = new List<string>();
        foreach (var c in new[] { "scope_kind", "scope_ref_id", "scope_revision", "role_code", "basis", "attestations", "assessor_user_id", "ended_on", "retraining_for_revision" })
        {
            if (!Regex.IsMatch(sql, $@"(?is)ALTER\s+TABLE\s+app\.qualification\s+[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{c}\b")) f.Add($"app.qualification.{c}");
        }

        foreach (var c in new[] { "ck_qualification_scope_complete", "ck_qualification_ended_after_issued" })
        {
            if (!sql.Contains(c, StringComparison.Ordinal)) f.Add(c);
        }

        if (!Regex.IsMatch(sql, @"(?is)ALTER\s+TABLE\s+platform\.pack_flag_definition\s+[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?applies_to\s+text[^;]*NOT\s+NULL[^;]*DEFAULT\s+'asset'")) f.Add("pack_flag_definition.applies_to");
        foreach (var c in new[] { "role_id", "site_ids", "record_type_codes", "date_from", "date_to" })
        {
            if (!Regex.IsMatch(sql, $@"(?is)ALTER\s+TABLE\s+app\.external_account\s+[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{c}\b")) f.Add($"app.external_account.{c}");
        }

        if (!Regex.IsMatch(sql, @"(?is)custom_field_definition[^;]*CHECK[^;]*'stock_location'")) f.Add("custom_field_definition.applies_to stock_location");
        if (!Regex.IsMatch(sql, @"(?is)custom_field_value[^;]*CHECK[^;]*'stock_location'")) f.Add("custom_field_value.record_type stock_location");
        if (!Regex.IsMatch(sql, @"(?is)reminder_log[^;]*CHECK[^;]*'qualification'")) f.Add("reminder_log.item_type qualification (K529)");
        return f;
    }

    [Fact] // spec 2.2 / D13 / K526 / K529 / K530: the R4 migrations add the qualification columns and CHECKs, applies_to, the external_read columns, the stock_location custom-field widening and the reminder item type (red until R4)
    public void R4_GivenR4Sql_WhenRead_ThenAdditiveColumnsAndChecks()
    {
        var f = ColumnFindings(R4Sql());
        Assert.True(f.Count == 0, "missing: " + string.Join("; ", f));
    }

    [Fact] // U3 control: an empty migration reports every column; the matcher sees an ALTER TABLE ... ADD COLUMN
    public void R4_Control_GivenPlantedSql_WhenMatched_ThenFindings()
    {
        Assert.Contains("app.qualification.ended_on", ColumnFindings(string.Empty));
        Assert.Contains("pack_flag_definition.applies_to", ColumnFindings(string.Empty));
        Assert.DoesNotContain("app.qualification.ended_on", ColumnFindings("ALTER TABLE app.qualification ADD COLUMN ended_on date;"));
        Assert.DoesNotContain("pack_flag_definition.applies_to", ColumnFindings("ALTER TABLE platform.pack_flag_definition ADD COLUMN applies_to text NOT NULL DEFAULT 'asset';"));
    }

    [Fact] // K526 / D36: no table named external_auditor or sign_only_account; no CHECK names external_auditor (the kind is external_read)
    public void K526_GivenR4Sql_WhenRead_ThenOneTableKindExternalRead()
    {
        var sql = R4Sql();
        Assert.DoesNotMatch(@"(?i)CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?app\.(external_auditor|sign_only_account)\b", sql);
        Assert.DoesNotContain("external_auditor", sql, StringComparison.Ordinal);
        Assert.Contains("external_read", File.ReadAllText(Directory.GetFiles(SqlDir, "M095_*.sql").Single()), StringComparison.Ordinal); // detector control: the R3 kind CHECK
    }

    [Fact] // spec 2.2 / PK11 / spec 7: system-seed.json carries the rule key external_account.max_lifetime_days = 14 in platform.identity_defaults, the notification type and template qualification_retraining_needed (red until R4)
    public void R4_GivenSeed_WhenRead_ThenRuleKeyAndRetrainingNotice()
    {
        using var seed = Seed();
        var root = seed.RootElement;
        var key = root.GetProperty("rule_sets").EnumerateArray().Where(r => r.GetProperty("name").GetString() == "platform.identity_defaults")
            .SelectMany(r => r.GetProperty("values").EnumerateArray()).Where(v => v.GetProperty("key").GetString() == "external_account.max_lifetime_days").ToList();
        Assert.True(key.Count >= 1, "platform.identity_defaults has external_account.max_lifetime_days");
        Assert.Equal(14m, key[^1].GetProperty("number").GetDecimal());
        Assert.Contains(root.GetProperty("notification_types").EnumerateArray(), t => t.GetProperty("code").GetString() == "qualification_retraining_needed");
        Assert.Contains(root.GetProperty("notification_templates").EnumerateArray(), t => t.GetProperty("type").GetString() == "qualification_retraining_needed");
    }

    // ============================================================================ U4: routes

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

    public static TheoryData<string, string, string, string> NewRoutes() => new()
    {
        { "POST", "/api/v1/qualifications/{}/end", "qualifications", "edit" },
        { "GET", "/api/v1/qualifications/by-scope", "qualifications", "view" },
        { "GET", "/api/v1/qualification-requirements", "qualifications", "view" },
        { "GET", "/api/v1/qualification-requirements/{}", "qualifications", "view" },
        { "POST", "/api/v1/qualification-requirements", "qualifications", "administer" },
        { "PUT", "/api/v1/qualification-requirements/{}", "qualifications", "administer" },
        { "POST", "/api/v1/qualification-requirements/{}/retire", "qualifications", "administer" },
        { "GET", "/api/v1/work-orders/{}/qualification-requirements", "work_orders", "view" },
        { "GET", "/api/v1/visibility-rules", "roles", "view" },
        { "POST", "/api/v1/visibility-rules", "roles", "administer" },
        { "PUT", "/api/v1/visibility-rules/{}", "roles", "administer" },
        { "POST", "/api/v1/visibility-rules/{}/retire", "roles", "administer" },
        { "GET", "/api/v1/external-accounts", "users", "view" },
        { "GET", "/api/v1/external-accounts/{}", "users", "view" },
        { "POST", "/api/v1/external-accounts", "users", "administer" },
        { "POST", "/api/v1/external-accounts/{}/extend", "users", "administer" },
        { "GET", "/api/v1/locations/{}/fields", "locations", "view" },
        { "PUT", "/api/v1/locations/{}/fields", "locations", "edit" },
        { "POST", "/api/v1/locations/{}/flags", "locations", "edit" },
        { "POST", "/api/v1/locations/{}/flags/{}/clear", "locations", "edit" },
        { "GET", "/api/v1/stock-locations/{}/fields", "inventory", "view" },
        { "PUT", "/api/v1/stock-locations/{}/fields", "inventory", "edit" },
        { "POST", "/api/v1/stock-locations/{}/flags", "inventory", "edit" },
        { "POST", "/api/v1/stock-locations/{}/flags/{}/clear", "inventory", "edit" },
    };

    [Theory] // spec 5 (K530; QA detail route): each new R4 route exists once and carries .Requires(area, verb) (red until R4)
    [MemberData(nameof(NewRoutes))]
    public async Task R4_GivenNewRoute_WhenEnumerated_ThenRequiresAreaAndVerb(string method, string route, string area, string verb)
    {
        var hit = (await EndpointsAsync()).Where(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && Methods(e).Contains(method, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.True(hit.Count == 1, $"{method} {route}: exactly one endpoint, found {hit.Count}");
        var p = hit[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(p is not null, $"{method} {route}: carries .Requires(area, verb)");
        Assert.Equal(area, p!.Area);
        Assert.Equal(verb, p.Action);
    }

    [Fact] // K530: qualification create keeps qualifications.create (the existing route is not re-permissioned)
    public async Task K530_GivenQualificationCreate_WhenEnumerated_ThenStillQualificationsCreate()
    {
        var hit = (await EndpointsAsync()).Single(e => Norm(e.RoutePattern.RawText ?? string.Empty) == "/api/v1/users/{}/qualifications" && Methods(e).Contains("POST"));
        var p = hit.Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.Equal(("qualifications", "create"), (p?.Area, p?.Action));
    }

    [Fact] // PEN-33 / D10 (no anonymous links): no route under the R4 prefixes is public; every one names a permission
    public async Task PEN33_GivenR4Routes_WhenEnumerated_ThenNonePublic()
    {
        var prefixes = new[] { "/api/v1/qualification-requirements", "/api/v1/visibility-rules", "/api/v1/external-accounts", "/api/v1/stock-locations" };
        var scoped = (await EndpointsAsync()).Where(e => prefixes.Any(p => (e.RoutePattern.RawText ?? string.Empty).StartsWith(p, StringComparison.Ordinal))
                                                        || Regex.IsMatch(e.RoutePattern.RawText ?? string.Empty, @"^/api/v1/locations/\{[^}]+\}/(fields|flags)")).ToList();
        Assert.True(scoped.Count >= 18, $"the R4 routes exist ({scoped.Count})");
        var open = scoped.Where(e => e.Metadata.GetMetadata<RequirePermissionAttribute>() is null).Select(e => e.RoutePattern.RawText).ToList();
        Assert.True(open.Count == 0, "routes without a permission: " + string.Join(", ", open));
    }

    // ============================================================================ U5: single writer and the person guard

    private static readonly Regex FlagWriters = new(
        @"(?i)(INSERT\s+INTO|UPDATE)\s+app\.(asset|location)_pack_flag\b|Set<(AssetPackFlag|LocationPackFlag)>\(\)\s*\.\s*(Add|Update|AddRange)\b|\bnew\s+(AssetPackFlag|LocationPackFlag)\s*(\{|\(|\r?\n)|\.(AssetPackFlags|LocationPackFlags)\s*\.\s*Add\(",
        RegexOptions.Compiled);

    public static List<string> WriterFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => FlagWriters.IsMatch(StripComments(f.Text)) && !StripComments(f.Text).Contains("ProtectedAttributeGuard.EnsurePerson", StringComparison.Ordinal)).Select(f => f.File)];

    [Fact] // PEN-39-AC4: the only code writing app.asset_pack_flag and app.location_pack_flag calls ProtectedAttributeGuard.EnsurePerson (red until R4: AssetService writes without it); the failing file is named
    public void PEN39_AC4_GivenSourceTree_WhenScanningFlagWriters_ThenOnlyGuardedServices()
    {
        var files = SourceFiles(Src, "*.cs").Where(f => !f.Contains(Path.Combine("Wrenchwell.Data", "Migrations"), StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))).ToList();
        var writers = files.Where(f => FlagWriters.IsMatch(StripComments(f.Item2))).ToList();
        Assert.True(writers.Count >= 1, $"detector control: the flag writers are found ({writers.Count})");
        var unguarded = WriterFindings(files);
        Assert.True(unguarded.Count == 0, "flag writers without ProtectedAttributeGuard.EnsurePerson: " + string.Join(", ", unguarded));
        var sql = SourceFiles(Src, "*.sql").Where(f => !f.Contains(Path.Combine("Wrenchwell.Data", "Migrations"), StringComparison.Ordinal)).Where(f => FlagWriters.IsMatch(File.ReadAllText(f))).ToList();
        Assert.True(sql.Count == 0, "SQL writers of the flag tables outside migrations: " + string.Join(", ", sql));
    }

    [Fact] // U5 control: a planted import template or rule action that adds a flag is named; with the guard it is not; a comment does not count
    public void PEN39_AC4_Control_GivenPlantedWriters_WhenScanned_ThenNamed()
    {
        Assert.Equal(["Imports/AssetImportTemplates.cs"], WriterFindings([("Imports/AssetImportTemplates.cs", "db.Add(new AssetPackFlag { OrgId = o });")]));
        Assert.Equal(["Automation/FlagAction.cs"], WriterFindings([("Automation/FlagAction.cs", "await db.Database.ExecuteSqlRawAsync(\"INSERT INTO app.location_pack_flag (id) VALUES (1)\");")]));
        Assert.Empty(WriterFindings([("Assets/AssetService.cs", "ProtectedAttributeGuard.EnsurePerson(actor); db.Set<AssetPackFlag>().Add(row);")]));
        Assert.Equal(["c.cs"], WriterFindings([("c.cs", "// ProtectedAttributeGuard.EnsurePerson\nvar f = new LocationPackFlag\n{ Id = id };")]));
    }

    private static MethodInfo GuardMethod()
    {
        var type = typeof(ActorKind).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ProtectedAttributeGuard");
        Assert.True(type is not null, "SharedKernel has ProtectedAttributeGuard (PEN-39 design)");
        var m = type!.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(x => x.Name == "EnsurePerson" && x.GetParameters().Length == 1);
        Assert.True(m is not null, "ProtectedAttributeGuard.EnsurePerson(actor) is a public static method");
        return m!;
    }

    private static Exception? Guard(MethodInfo m, ActorKind kind)
    {
        var p = m.GetParameters()[0].ParameterType;
        object arg = p == typeof(ActorKind) ? kind : p == typeof(ActorContext) ? new ActorContext { ActorKind = kind, ActorId = Guid.CreateVersion7(), ActorName = "QA " + kind } : throw new InvalidOperationException($"EnsurePerson takes {p.Name}");
        try
        {
            m.Invoke(null, [arg]);
            return null;
        }
        catch (TargetInvocationException e)
        {
            return e.InnerException;
        }
    }

    [Fact] // PEN-39-AC2 design (table-driven, RS identity): EnsurePerson lets a person through and refuses every other ActorKind (and an undefined future value) with 403 protected_attribute_person_only "Pack flags can only be set or cleared by a person."
    public void PEN39_AC2_GivenEveryActorKind_WhenGuarded_ThenOnlyPersonPasses()
    {
        var m = GuardMethod();
        Assert.Null(Guard(m, ActorKind.User));
        foreach (var kind in Enum.GetValues<ActorKind>().Where(k => k != ActorKind.User).Append((ActorKind)99))
        {
            var ex = Guard(m, kind);
            Assert.True(ex is CodedException { Status: 403 } c && c.Code == "protected_attribute_person_only" && c.Message.Contains("Pack flags can only be set or cleared by a person.", StringComparison.Ordinal),
                $"{kind}: {ex?.GetType().Name} {ex?.Message}");
        }
    }

    // ============================================================================ U6: grants pinned and seams

    private static Dictionary<string, Dictionary<string, HashSet<string>>> Definitions()
    {
        var field = typeof(Wrenchwell.Modules.Tenancy.TenantProvisioning).GetField("Definitions", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("TenantProvisioning.Definitions not found");
        var result = new Dictionary<string, Dictionary<string, HashSet<string>>>(StringComparer.Ordinal);
        foreach (DictionaryEntry e in (IDictionary)field.GetValue(null)!)
        {
            var def = (ITuple)e.Value!;
            var areas = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var g in (IEnumerable)def[1]!)
            {
                var grant = (ITuple)g!;
                var area = (string)grant[0]!;
                if (!areas.TryGetValue(area, out var set)) areas[area] = set = new HashSet<string>(StringComparer.Ordinal);
                foreach (var a in (IEnumerable<string>)grant[1]!) set.Add(a);
            }

            result[(string)e.Key] = areas;
        }

        return result;
    }

    public static List<string> GrantFindings(Dictionary<string, HashSet<string>> role)
    {
        string[] pinned = ["assets.view", "checklists.execute", "comments.view", "meters.create", "meters.view", "requests.create", "requests.view"];
        var held = role.SelectMany(kv => kv.Value.Select(v => kv.Key + "." + v)).ToHashSet(StringComparer.Ordinal);
        return [.. held.Except(pinned).Order(StringComparer.Ordinal).Select(g => $"added grant {g}"), .. pinned.Except(held).Select(g => $"missing grant {g}")];
    }

    [Fact] // PEN-31-AC6: the baseline Operator and Driver role holds exactly assets.view, meters.view and create, requests.view and create, comments.view, checklists.execute; an added grant fails with the grant named
    public void PEN31_AC6_GivenOperatorAndDriverBaseline_WhenRead_ThenExactlyPinned()
    {
        var f = GrantFindings(Definitions()[BaselineRoles.OperatorDriver]);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // PEN-31-AC6 control: a planted export grant is named; a missing grant is named
    public void PEN31_AC6_Control_GivenPlantedGrants_WhenChecked_ThenNamed()
    {
        var role = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["assets"] = ["view", "export"], ["meters"] = ["view", "create"], ["requests"] = ["view", "create"], ["comments"] = ["view"],
        };
        var f = GrantFindings(role);
        Assert.Contains("added grant assets.export", f);
        Assert.Contains("missing grant checklists.execute", f);
    }

    private static Type? ContractType(string assembly, Func<Type, bool> match)
    {
        Assembly asm;
        try
        {
            asm = Assembly.Load(new AssemblyName(assembly));
        }
        catch (FileNotFoundException)
        {
            return null;
        }

        return TypesOf(asm).FirstOrDefault(match);
    }

    [Theory] // K531 / D14 / D13: the gate and port interfaces live in the callee's Contracts (red until R4)
    [InlineData("Wrenchwell.Modules.Access.Contracts", "IRecordVisibility")]
    [InlineData("Wrenchwell.Modules.Identity.Contracts", "IQualificationScopeRevisionPort")]
    [InlineData("Wrenchwell.Modules.Identity.Contracts", "*QualificationGate")]
    public void K531_GivenContracts_WhenLoaded_ThenSeamInterfaceExists(string assembly, string name)
    {
        var t = ContractType(assembly, x => x.IsInterface && (name.StartsWith('*') ? x.Name.EndsWith(name[1..], StringComparison.Ordinal) : x.Name == name));
        Assert.True(t is not null, $"{assembly} declares the interface {name}");
    }

    [Fact] // K531 (SAF-R9-41): Locations references Config.Contracts (custom-field validation) and never Config; Identity, Access, Locations and Work reference only allowed projects (the O10 rule)
    public void K531_GivenTouchedModules_WhenReferencesRead_ThenOnlyContracts()
    {
        var projects = ModuleReferenceTests.ModuleProjects().ToDictionary(p => p.Project, p => p.Path);
        var locations = File.ReadAllText(projects["Wrenchwell.Modules.Locations"]);
        Assert.Contains("Wrenchwell.Modules.Config.Contracts", locations, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"Wrenchwell\.Modules\.Config[\\/]Wrenchwell\.Modules\.Config\.csproj", locations);
        foreach (var name in new[] { "Wrenchwell.Modules.Identity", "Wrenchwell.Modules.Access", "Wrenchwell.Modules.Locations", "Wrenchwell.Modules.Work" })
            Assert.Empty(ModuleReferenceTests.Violations(name, File.ReadAllText(projects[name])));
    }

    // ============================================================================ U7: AM doc scans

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

    private static string Row(string moduleText, string id)
    {
        var rows = Rows(moduleText, id);
        return rows.Count == 1 ? rows[0] : $"<{rows.Count} rows of {id}>";
    }

    private static string LogRows(string log, string am) => string.Join("\n", Rows(log, am));

    private static string Section(string entry, string heading)
    {
        var t = N(entry);
        var i = t.IndexOf(heading, StringComparison.Ordinal);
        return i < 0 ? string.Empty : t[i..];
    }

    // ---- AM-04 (PLT-18)
    private const string Plt18Original = "**Qualification record** on each person (D6) and teams or groups for assignment and permissions";
    private const string Am04After = "A record can carry a scope (a document and revision, a procedure and revision, an asset class), a role (authorized, affected, other), structured basis values, attestation ticks, an assessor, and an ended date (PEN-29). An asset class, work order template, checklist or permit template can name the qualification types it needs (PEN-30).";

    public static List<Run9RoundR3Tests.DocUnit> Am04Units(string h, string plt18, string log) =>
    [
        new("PLT-18 row", Row(h, "PLT-18"), [Plt18Original, Am04After, "AM-04"], []),
        new("PLT-18.md Run 9 amendment", Section(plt18, "Run 9 amendment"), ["Run 9 amendment", "PEN-29", "PEN-30"], []),
        new("log AM-04 row", LogRows(log, "AM-04"), ["PLT-18", "before:", "after:"], []),
    ];

    [Fact] // AM-04-AC1: the PLT-18 row carries the scope/role/basis/attestation/assessor/ended and requirement-mapping sentence and keeps the original; PLT-18.md has a "Run 9 amendment" section naming PEN-29 and PEN-30; the log has a dated AM-04 row (red until written)
    public void AM04_AC1_GivenPlt18_WhenScanned_ThenAmendedWording()
    {
        var f = Run9RoundR3Tests.DocFindings(Am04Units(Module("cmms-business-requirements-H-platform.md"), Entry("PLT-18"), AmLog));
        Assert.True(f.Count == 0, "AM-04 wording: " + string.Join("; ", f));
    }

    // ---- AM-10 (WOM-41)
    private const string Am10Scope = "scope as stated in PEN-31: submits requests, completes operator-level checks and driver vehicle inspection reports, sees the out-of-service or hold status of the assets it runs, acknowledges a review of a hold; cannot execute work orders or see costs; still to be confirmed with a practitioner";
    private const string Am10Naming = "In the product this baseline role is named Operator and Driver; the word Operator alone means platform staff.";
    private const string Am10Old = "exact scope to be confirmed";

    public static List<Run9RoundR3Tests.DocUnit> Am10Units(string core, string wom41, string log) =>
    [
        new("WOM-41 row", Row(core, "WOM-41"), ["**Operator**", Am10Scope, "Custom roles are a later extension."], [Am10Old]),
        new("WOM-41.md Run 9 amendment", Section(wom41, "Run 9 amendment"), ["Run 9 amendment", "PEN-31", Am10Naming], []),
        new("log AM-10 row", LogRows(log, "AM-10"), ["WOM-41", "before:", "after:"], []),
    ];

    [Fact] // AM-10-AC1: the WOM-41 row lists Operator with the PEN-31 scope and "still to be confirmed with a practitioner", without "exact scope to be confirmed"; WOM-41.md has a "Run 9 amendment" section with the naming clarification; the log has the AM-10 row (red until written)
    public void AM10_AC1_GivenWom41_WhenScanned_ThenAmendedWording()
    {
        var f = Run9RoundR3Tests.DocFindings(Am10Units(Module("cmms-business-requirements.md"), Entry("WOM-41"), AmLog));
        Assert.True(f.Count == 0, "AM-10 wording: " + string.Join("; ", f));
    }

    // ---- AM-14 (AST-12)
    private const string Ast12List = "Optional **pack flags** on an asset: process-critical equipment, life-safety equipment, food-contact equipment, lockout required, permit required, authorized-repair only";
    private const string Am14Priority = "Should (**Must when the matching pack is switched on**, PEN-39)";
    private const string Am14Protected = "Protected like AST-11: AI and imports never change a pack flag";

    public static List<Run9RoundR3Tests.DocUnit> Am14Units(string c, string ast12, string phase, string log) =>
    [
        new("AST-12 row", Row(c, "AST-12"), [Ast12List, Am14Priority, Am14Protected], []),
        new("AST-12.md Run 9 amendment", Section(ast12, "Run 9 amendment"), ["Run 9 amendment", "PEN-39", "Must when the matching pack is switched on"], []),
        new("AST-12 phase row", Row(phase, "AST-12"), ["Must when the matching pack is switched on"], []),
        new("log AM-14 row", LogRows(log, "AM-14"), ["AST-12", "before:", "after:"], []),
    ];

    [Fact] // AM-14-AC1: the AST-12 row carries the conditional priority and the protected sentence and keeps the flag list; AST-12.md has a "Run 9 amendment" section; the phase-assignment row matches; the log has the AM-14 row (red until written)
    public void AM14_AC1_GivenAst12_WhenScanned_ThenConditionalPriority()
    {
        var f = Run9RoundR3Tests.DocFindings(Am14Units(Module("cmms-business-requirements-C-assets-and-locations.md"), Entry("AST-12"), Doc("docs", "requirements", "cmms-phase-assignment.md"), AmLog));
        Assert.True(f.Count == 0, "AM-14 wording: " + string.Join("; ", f));
    }

    [Fact] // U7 controls: the planted OLD texts (the current repo rows, entries without the amendment, a log without the R4 rows) fail every R4 AM scan; planted amended texts pass
    public void AM_R4_Control_GivenPlantedOldTexts_WhenScanned_ThenFail()
    {
        const string oldLog = "| AM-05 | PLT-13 | before: x | after: y | z | R3 |";
        var oldH = $"| PLT-18 | {Plt18Original} | Must (1a) | DEC D6; CMP 1/4 (Fiix certification tracking) | none |";
        const string oldCore = "| WOM-41 | Baseline roles: Requester, Technician, Planner/Scheduler, Supervisor/Approver, Storeroom, Administrator, Read-only/Auditor, with permission per action. Custom roles are a later extension. | Must | INF | Detailed in Module H |";
        var oldC = $"| AST-12 | {Ast12List} | Should | REG | Content by pack in Module F |";
        const string oldPhase = "| AST-12 | Optional pack flags on an asset: process-critical equipment, life-safety equipment, food-contac... | Should | 1a-S | S1 |";
        Assert.Contains($"PLT-18 row lacks \"{Am04After}\"", Run9RoundR3Tests.DocFindings(Am04Units(oldH, "## Requirement\nPLT-18", oldLog)));
        Assert.Contains("log AM-04 row lacks \"PLT-18\"", Run9RoundR3Tests.DocFindings(Am04Units(oldH, string.Empty, oldLog)));
        Assert.Contains($"WOM-41 row lacks \"{Am10Scope}\"", Run9RoundR3Tests.DocFindings(Am10Units(oldCore, "## Requirement", oldLog)));
        Assert.Contains($"WOM-41 row still has \"{Am10Old}\"", Run9RoundR3Tests.DocFindings(Am10Units("| WOM-41 | **Operator** (exact scope to be confirmed with a practitioner) |", string.Empty, oldLog)));
        Assert.Contains($"AST-12 row lacks \"{Am14Priority}\"", Run9RoundR3Tests.DocFindings(Am14Units(oldC, string.Empty, oldPhase, oldLog)));
        Assert.Contains("AST-12 phase row lacks \"Must when the matching pack is switched on\"", Run9RoundR3Tests.DocFindings(Am14Units(oldC, string.Empty, oldPhase, oldLog)));

        var newC = $"| AST-12 | {Ast12List}. {Am14Protected} (PR03 7.9, AST-08) | {Am14Priority} | REG | Content by pack in Module F |";
        var newPhase = "| AST-12 | Optional pack flags ... | Should (Must when the matching pack is switched on, PEN-39) | 1a-S | S1 |";
        const string newEntry = "## Run 9 amendment\nPEN-39: priority Must when the matching pack is switched on.";
        const string newLog = "| AM-14 | AST-12 | before: \"Should\" | after: \"Should (Must when the matching pack is switched on, PEN-39)\" | x | R4 |";
        Assert.Empty(Run9RoundR3Tests.DocFindings(Am14Units(newC, newEntry, newPhase, newLog)));
    }

    // ============================================================================ K624 disclosure

    [Fact] // K528 / K624 (D40): the amended asset-template test carries the disclosure comment, not a silent loosening
    public void K624_GivenAmendedImportTemplateTest_WhenRead_ThenDisclosed()
    {
        const string note = "Run 9 R4 (disclosed amendment, register K624): D40 imports never set the safety-critical flag";
        Assert.Contains(note, File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Imports", "ImportTests.cs")), StringComparison.Ordinal);
    }
}
