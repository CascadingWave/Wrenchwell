using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 round R3 (onboarding finish and CSV polish, ONB-R7-1 to ONB-R7-8) structural checks, red first (qa11). Reached through source
/// text, JSON, SQL text and reflection BY NAME so this file compiles before the round exists. Gate 3: the new migrations are M079 (users
/// CHECK widening re-added from the latest list, import_batch.column_map jsonb) and M080 (app.report_export_request); the checks below find
/// the migration by what it does and assert the lock file carries M079 and M080 entries. Comments are stripped before matching, so a rule
/// explained in a comment but missing in code fails. Every scanner carries a control proving it can fail.
/// </summary>
public sealed class Run7RoundR3Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string StripCs(string cs) => Regex.Replace(Regex.Replace(cs, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"//[^\n]*", string.Empty);

    private static string StripSql(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    private static IEnumerable<string> CsFiles(string dir) =>
        Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(d => d is "bin" or "obj"))
            : [];

    private static IEnumerable<string> Migrations() => Directory.GetFiles(SqlDir, "M*.sql").Order(StringComparer.Ordinal);

    // ============================================================================ events (DB-2, Gate 3)

    public static TheoryData<string> NewEvents() => new(
        "imports.batch.mapped", "catalog.assetclass.library_added", "labels.location.printed", "assets.export.created", "locations.export.created",
        "catalog.assetclass.export_created", "reporting.export.queued", "reporting.export.downloaded", "reporting.export.expired");

    private static readonly string[] Assemblies =
    [
        "Wrenchwell.Api", "Wrenchwell.Hosting", "Wrenchwell.SharedKernel", "Wrenchwell.Modules.Imports", "Wrenchwell.Modules.Imports.Contracts", "Wrenchwell.Modules.Catalog",
        "Wrenchwell.Modules.Catalog.Contracts", "Wrenchwell.Modules.Labels", "Wrenchwell.Modules.Labels.Contracts", "Wrenchwell.Modules.Assets", "Wrenchwell.Modules.Assets.Contracts",
        "Wrenchwell.Modules.Locations", "Wrenchwell.Modules.Locations.Contracts", "Wrenchwell.Modules.Reporting", "Wrenchwell.Modules.Reporting.Contracts",
        "Wrenchwell.Modules.Identity", "Wrenchwell.Modules.Identity.Contracts", "Wrenchwell.Modules.Scheduling", "Wrenchwell.Modules.Scheduling.Contracts",
    ];

    private static readonly Lazy<HashSet<string>> ConstStrings = new(() =>
    {
        _ = typeof(Program);
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in Assemblies)
        {
            Type[] types;
            try
            {
                types = Assembly.Load(name).GetTypes();
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.Where(t => t is not null).Cast<Type>()];
            }

            foreach (var t in types)
            foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)))
                set.Add((string)f.GetRawConstantValue()!);
        }

        return set;
    });

    [Theory] // DB-2 / Gate 3 (red): each new R3 audit event is a string constant in a module constants class and is listed in docs/audit/event-catalog.md
    [MemberData(nameof(NewEvents))]
    public void ONB_R7_Events_GivenNewEvent_WhenScanned_ThenConstantAndCatalogued(string name)
    {
        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        Assert.True(ConstStrings.Value.Contains(name), $"{name}: a string constant in a module constants class");
        Assert.True(catalog.Contains($"`{name}`", StringComparison.Ordinal), $"{name}: listed in docs/audit/event-catalog.md");
    }

    [Fact] // control: the constant scan is real (an existing event is found, an invented one is not)
    public void Control_GivenConstantScan_WhenProbed_ThenFindsExistingOnly()
    {
        Assert.Contains("reporting.export.created", ConstStrings.Value);
        Assert.DoesNotContain("qa.r3.no_such_event", ConstStrings.Value);
    }

    // ============================================================================ endpoints (every new route .Requires)

    private static readonly Lazy<bool> TestDb = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name") ?? throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh first.");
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

    public static TheoryData<string, string> NewRoutes() => new()
    {
        { "GET", "/api/v1/asset-classes/library" },
        { "POST", "/api/v1/asset-classes/library/add" },
        { "POST", "/api/v1/labels/locations/preview" },
        { "POST", "/api/v1/labels/locations/print" },
        { "GET", "/api/v1/onboarding/first-steps" },
        { "GET", "/api/v1/assets/export.csv" },
        { "GET", "/api/v1/locations/export.csv" },
        { "GET", "/api/v1/asset-classes/export.csv" },
        { "GET", "/api/v1/scheduling/pm/import/{}/error-file" },
        { "POST", "/api/v1/reports/exports" },
        { "GET", "/api/v1/reports/exports" },
        { "GET", "/api/v1/reports/exports/{}" },
        { "GET", "/api/v1/reports/exports/{}/file" },
        { "POST", "/api/v1/reports/exports/{}/cancel" },
    };

    [Theory] // Gate 3 (red): every new R3 endpoint exists and carries an access marker (.Requires), the EndpointMetadataTests rule
    [MemberData(nameof(NewRoutes))]
    public async Task ONB_R7_Routes_GivenNewEndpoint_WhenEnumerated_ThenExistsAndRequires(string method, string route)
    {
        var endpoints = await EndpointsAsync();
        var hit = endpoints.Where(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && Methods(e).Contains(method, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.True(hit.Count == 1, $"{method} {route}: exactly one endpoint, found {hit.Count}");
        Assert.True(EndpointMetadataTests.HasAccessMarker(hit[0]), $"{method} {route}: carries .Requires (an access marker)");
    }

    // ============================================================================ M079 / M080, catalog, isolation coverage

    private static Dictionary<string, string> LockEntries()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        return doc.RootElement.GetProperty("migrations").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.Ordinal);
    }

    [Theory] // Gate 3 (red): migrations.lock.json carries the M079 and M080 entries, and each is registered in Migrations.cs
    [InlineData("079")]
    [InlineData("080")]
    public void ONB_R7_Migrations_GivenLockFile_WhenRead_ThenM079AndM080Locked(string n)
    {
        var key = LockEntries().Keys.SingleOrDefault(k => k.StartsWith($"Wrenchwell.Data.Migrations.Sql.M{n}_", StringComparison.Ordinal));
        Assert.True(key is not null, $"migrations.lock.json has an M{n} entry");
        Assert.Matches($@"\[Migration\(""\d{{11}}{n}_M{n}_\w+""\)\]", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")));
    }

    private static string? MigrationDoing(string pattern) => Migrations().LastOrDefault(f => Regex.IsMatch(StripSql(File.ReadAllText(f)), pattern));

    [Fact] // ONB-R7-8 / Gate 3 (red): the migration creating app.report_export_request forces RLS on it, keys it (org_id, id), checks UUIDv7 ids, grants no DELETE on it, is additive and locked
    public void ONB_R7_8_GivenMigration_WhenRead_ThenTableForceRlsKeyUuid7NoDelete()
    {
        var file = MigrationDoing(@"(?i)CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?app\.report_export_request\b");
        Assert.True(file is not null, "a migration creates app.report_export_request");
        var sql = StripSql(File.ReadAllText(file!));
        Assert.Matches(@"(?i)ALTER\s+TABLE\s+app\.report_export_request\s+FORCE\s+ROW\s+LEVEL\s+SECURITY", sql);
        Assert.Matches(@"(?is)CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?app\.report_export_request\b.*?PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\)", sql);
        Assert.Matches(@"(?is)CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?app\.report_export_request\b.*?uuid_extract_version\(\s*id\s*\)\s*=\s*7", sql);
        Assert.DoesNotMatch(@"(?is)GRANT[^;]*\bDELETE\b[^;]*\bapp\.report_export_request\b", sql);
        Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN)\b|\bRENAME\s+(COLUMN|TO)\b", sql);
        Assert.Contains("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(file), LockEntries().Keys);
    }

    [Fact] // ONB-R7-1 / ONB-R7-5 (red): a migration adds app.import_batch.column_map jsonb (nullable), and the LAST migration defining the import target_kind CHECK lists users plus the twelve kinds; the seed's import template kinds equal that list
    public void ONB_R7_1_5_GivenMigrations_WhenRead_ThenColumnMapAndUsersKindAndSeedEqualsCheck()
    {
        var map = MigrationDoing(@"(?is)ALTER\s+TABLE\s+app\.import_batch\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?column_map\s+jsonb\b");
        Assert.True(map is not null, "a migration adds app.import_batch.column_map jsonb");
        Assert.DoesNotMatch(@"(?is)column_map\s+jsonb\s+NOT\s+NULL", StripSql(File.ReadAllText(map!)));

        var last = Migrations().Select(f => StripSql(File.ReadAllText(f))).Where(s => Regex.IsMatch(s, @"(?is)import_template.{0,400}target_kind\s+IN\s*\(")).Last();
        var list = Regex.Matches(last, @"(?is)target_kind\s+IN\s*\(([^)]*)\)").Last().Groups[1].Value;
        var kinds = Regex.Matches(list, "'([a-z_]+)'").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();
        Assert.Contains("users", kinds);
        foreach (var k in new[] { "asset_classes", "locations", "assets", "meters", "meter_readings", "asset_hierarchy", "work_orders", "parts", "stock_levels", "vendors", "kpi_targets", "report_budgets" })
            Assert.Contains(k, kinds);

        using var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var seeded = seed.RootElement.GetProperty("import_templates").EnumerateArray().Select(t => t.GetProperty("kind").GetString()!).Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(kinds, seeded);
    }

    [Fact] // ONB-R7-1 / ONB-R7-8 (red): the seed carries the users template (spec 5.1 columns), the imports.users rule set (max_rows 200, daily_max 2000), the reporting.export export_retention_days value and the report_export retention record type
    public void ONB_R7_Seed_GivenSystemSeed_WhenRead_ThenUsersTemplateRulesAndRecordType()
    {
        var text = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json"));
        using var seed = JsonDocument.Parse(text);
        var users = seed.RootElement.GetProperty("import_templates").EnumerateArray().SingleOrDefault(t => t.GetProperty("kind").GetString() == "users");
        Assert.True(users.ValueKind == JsonValueKind.Object, "a users import template row in the seed");
        var cols = users.GetProperty("columns").EnumerateArray().Select(c => c[0].GetString()).ToArray();
        Assert.Equal(new[] { "external_key", "full_name", "email", "employee_number", "role", "all_sites", "sites", "primary_site" }, cols);
        Assert.DoesNotContain(cols, c => c is not null && Regex.IsMatch(c, "(?i)password|token|link|status"));

        var sets = seed.RootElement.GetProperty("rule_sets").EnumerateArray().ToList();
        var usersSet = sets.FirstOrDefault(s => s.TryGetProperty("name", out var n) && n.GetString() == "imports.users");
        Assert.True(usersSet.ValueKind == JsonValueKind.Object, "an imports.users rule set");
        var values = usersSet.GetProperty("values").EnumerateArray().ToDictionary(v => v.GetProperty("key").GetString()!, v => v.GetProperty("number").GetDecimal());
        Assert.Equal(200m, values["max_rows"]);
        Assert.Equal(2000m, values["daily_max"]);
        Assert.Matches("\"key\"\\s*:\\s*\"export_retention_days\"", text);
        Assert.Contains(seed.RootElement.GetProperty("record_types").EnumerateArray(), r => r.GetProperty("code").GetString() == "report_export");
    }

    [Fact] // ONB-R7-8 / BR-37 (red): SchemaCatalogExtras lists app.report_export_request (org_id not null, FORCE RLS)
    public void ONB_R7_8_GivenSchemaCatalogExtras_WhenRead_ThenNewTableListed()
    {
        var fact = SchemaCatalogExtras.Tables.SingleOrDefault(t => t.Schema == "app" && t.Table == "report_export_request");
        Assert.True(fact is not null, "SchemaCatalogExtras lists app.report_export_request");
        Assert.True(fact!.HasOrgId && fact.OrgIdNotNull, "org_id not null");
        Assert.Contains("FORCE", fact.Rls, StringComparison.Ordinal);
    }

    [Fact] // ONB-R7-8-AC7 / BR-37: a Run 7 integration class with "Isolation" in its name names report_export_request and carries NC1_ and NC2_
    public void ONB_R7_8_GivenRun7IsolationClasses_WhenScanned_ThenNewTableCovered()
    {
        var dir = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Run7");
        var covered = Directory.GetFiles(dir, "*.cs").Select(File.ReadAllText)
            .Any(t => Regex.IsMatch(t, @"\bclass\s+\w*Isolation\w*\b") && t.Contains("NC1_", StringComparison.Ordinal) && t.Contains("NC2_", StringComparison.Ordinal)
                && t.Contains("\"report_export_request\"", StringComparison.Ordinal));
        Assert.True(covered, "an Isolation class covers report_export_request with NC1_ and NC2_");
    }

    // ============================================================================ ONB-R7-5 single writer of column_map

    private static readonly Regex ColumnMapWrite = new(@"\bColumnMap\s*=(?!=)|column_map\s*=(?!=)|SET\s+column_map\b", RegexOptions.IgnoreCase);

    [Fact] // ONB-R7-5-AC5 (red): exactly ONE source file in backend/src writes column_map (the upload in ImportService); no endpoint writes it
    public void ONB_R7_5_AC5_GivenSources_WhenScanned_ThenSingleWriterOfColumnMap()
    {
        var writers = CsFiles(Src)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Generated{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => ColumnMapWrite.IsMatch(StripCs(File.ReadAllText(f)))).Select(f => Path.GetRelativePath(Src, f)).ToList();
        Assert.True(writers.Count == 1, "exactly one writer of column_map: " + string.Join(", ", writers));
        Assert.EndsWith(Path.Combine("Wrenchwell.Modules.Imports", "ImportService.cs"), writers[0], StringComparison.Ordinal);
        Assert.DoesNotContain(writers, w => w.StartsWith("Wrenchwell.Api", StringComparison.Ordinal));
    }

    [Fact] // control: the writer pattern finds an object-initializer write and ignores a read or a property declaration
    public void Control_GivenColumnMapPattern_WhenProbed_ThenWritesOnly()
    {
        Assert.Matches(ColumnMapWrite, "var b = new ImportBatch { ColumnMap = json };");
        Assert.DoesNotMatch(ColumnMapWrite, "public string? ColumnMap { get; set; }");
        Assert.DoesNotMatch(ColumnMapWrite, "if (b.ColumnMap == null) return;");
    }

    // ============================================================================ ONB-R7-7-AC6 one refusal shape

    private static readonly Regex OldSizeText = new(@"ValidationException\(\s*""file""\s*,\s*\$?""[^""]*(\bKB\b|limit is|takes at most|rows;)", RegexOptions.IgnoreCase);

    public static TheoryData<string, string> ImportPaths() => new()
    {
        { "Wrenchwell.Modules.Imports", "ImportService.cs" },
        { "Wrenchwell.Modules.Scheduling", "PmScheduleImport.cs" },
    };

    [Theory] // ONB-R7-7-AC6 (red): neither import path answers a size limit with ValidationException("file", ...) any more (both go through the one refusal helper: 422 with code and errors.file)
    [MemberData(nameof(ImportPaths))]
    public void ONB_R7_7_AC6_GivenImportPath_WhenScanned_ThenNoValidationExceptionSizeText(string project, string file)
    {
        var s = StripCs(File.ReadAllText(Path.Combine(Src, project, file)));
        var hits = OldSizeText.Matches(s).Select(m => m.Value).ToList();
        Assert.True(hits.Count == 0, $"{file}: size refusals still thrown as ValidationException(\"file\", ...): " + string.Join(" | ", hits));
        Assert.Contains("import_too_large", ImportCodesOf(s), StringComparer.Ordinal);
    }

    private static IEnumerable<string> ImportCodesOf(string s) =>
        Regex.IsMatch(s, @"ImportErrors\.TooLarge|""import_too_large""|ImportLimit\w*\.|LimitProblem\w*\.|SizeRefusal\w*\.") ? ["import_too_large"] : [];

    [Fact] // control: the old-shape scanner flags the Run 6 PM text and the framework byte text
    public void Control_GivenOldSizeText_WhenProbed_ThenFlagged()
    {
        Assert.Matches(OldSizeText, "throw new ValidationException(\"file\", $\"The file has {records.Count} rows; one import takes at most {max} rows.\");");
        Assert.Matches(OldSizeText, "throw new ValidationException(\"file\", $\"The file is {content.Length / 1024} KB; the limit is {maxBytes / 1024} KB.\");");
        Assert.DoesNotMatch(OldSizeText, "throw new ValidationException(\"file\", \"Choose the CSV file.\");");
    }

    // ============================================================================ ONB-R7-6-AC6 no buffered CSV

    private static readonly Regex ExportCsvMap = new(@"Map(Get|Post)\(\s*""[^""]*export\.csv""(?<body>.*?)\.Requires\(", RegexOptions.Singleline);

    private static List<string> Buffered(string source) =>
        [.. ExportCsvMap.Matches(StripCs(source)).Where(m => m.Groups["body"].Value.Contains("Results.File(", StringComparison.Ordinal) || !m.Groups["body"].Value.Contains("CsvStreamResult", StringComparison.Ordinal))
            .Select(m => m.Value.Length > 120 ? m.Value[..120] : m.Value)];

    [Fact] // ONB-R7-6-AC6 (red): the assets, locations and asset classes export.csv routes exist in Api/Endpoints and every export.csv mapping returns CsvStreamResult (never a buffered Results.File)
    public void ONB_R7_6_AC6_GivenEndpointSources_WhenScanned_ThenExportCsvStreamed()
    {
        var files = CsFiles(Path.Combine(Src, "Wrenchwell.Api", "Endpoints")).ToList();
        var mappings = files.Sum(f => ExportCsvMap.Matches(StripCs(File.ReadAllText(f))).Count);
        Assert.True(mappings >= 3, $"the three new export.csv routes are mapped in Api/Endpoints (found {mappings} export.csv mappings)");
        var assetsFile = StripCs(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Api", "Endpoints", "AssetEndpoints.cs")))
                         + StripCs(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Api", "Endpoints", "LocationEndpoints.cs")));
        Assert.True(ExportCsvMap.Matches(assetsFile).Count + files.Where(f => !f.EndsWith("AssetEndpoints.cs", StringComparison.Ordinal) && !f.EndsWith("LocationEndpoints.cs", StringComparison.Ordinal))
            .Sum(f => Regex.Matches(StripCs(File.ReadAllText(f)), @"""/(assets|locations|asset-classes)/export\.csv""").Count) >= 3, "assets, locations and asset classes export.csv routes");

        var bad = files.SelectMany(f => Buffered(File.ReadAllText(f)).Select(b => Path.GetFileName(f) + ": " + b)).ToList();
        Assert.True(bad.Count == 0, "export.csv mappings not streamed: " + string.Join(" | ", bad));
    }

    [Fact] // control: a buffered export.csv fixture is flagged, a streamed one is not
    public void Control_GivenBufferedFixture_WhenScanned_ThenFlagged()
    {
        Assert.Single(Buffered("g.MapGet(\"/export.csv\", async (Svc s) => Results.File(await s.BytesAsync(), \"text/csv\")).Requires(Areas.Assets, Actions.Export);"));
        Assert.Empty(Buffered("g.MapGet(\"/export.csv\", async (Svc s) => new CsvStreamResult(await s.StreamAsync(), \"text/csv\")).Requires(Areas.Assets, Actions.Export);"));
    }

    // ============================================================================ ONB-R7-2-AC7 class library data

    private static string LibraryPath => Path.Combine(Src, "Wrenchwell.Modules.Catalog", "ClassLibrary.json");

    [Fact] // ONB-R7-2-AC7 (red): ClassLibrary.json exists, is an embedded resource of the catalog module, codes are unique, names are unique after normalisation, entries hold only the five declared properties, about 40 entries in 8 groups, and every naming convention passes the placeholder rules
    public void ONB_R7_2_AC7_GivenClassLibrary_WhenRead_ThenValid()
    {
        Assert.True(File.Exists(LibraryPath), "Modules.Catalog/ClassLibrary.json exists");
        var csproj = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Catalog", "Wrenchwell.Modules.Catalog.csproj"));
        Assert.Matches(@"EmbeddedResource\s+Include=""[^""]*ClassLibrary\.json""", csproj);

        using var doc = JsonDocument.Parse(File.ReadAllText(LibraryPath));
        Assert.True(doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number, "a version number");
        var entries = doc.RootElement.GetProperty("entries").EnumerateArray().ToList();
        Assert.InRange(entries.Count, 30, 60);
        string[] allowed = ["code", "name", "group", "description", "naming_convention"];
        var problems = new List<string>();
        foreach (var e in entries)
        {
            var extra = e.EnumerateObject().Select(p => p.Name).Where(n => !allowed.Contains(n)).ToList();
            if (extra.Count > 0) problems.Add($"{e}: undeclared properties {string.Join(", ", extra)}");
            if (e.TryGetProperty("naming_convention", out var nc) && nc.ValueKind == JsonValueKind.String
                && Wrenchwell.Modules.Catalog.NamingPattern.Parse(nc.GetString()!, []) is { Error: { } err })
                problems.Add($"{e.GetProperty("code").GetString()}: naming convention refused: {err}");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
        var codes = entries.Select(e => e.GetProperty("code").GetString()!).ToList();
        Assert.Equal(codes.Count, codes.Distinct(StringComparer.Ordinal).Count());
        var names = entries.Select(e => e.GetProperty("name").GetString()!.Trim().ToLowerInvariant()).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(8, entries.Select(e => e.GetProperty("group").GetString()).Distinct(StringComparer.Ordinal).Count());
    }
}
